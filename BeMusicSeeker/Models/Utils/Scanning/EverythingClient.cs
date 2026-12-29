using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace BeMusicSeeker.Models.Utils;

/// <summary>Everythingへの接続・送受信・応答の検査の失敗です。呼出元は結果の失敗理由へ変換し、管理側の走査を選べます。</summary>
/// <param name="reason"><c>everything_</c> で始まる安定した識別子。利用者のファイル名は含めません。</param>
internal sealed class EverythingQueryException(string reason, Exception innerException = null)
    : Exception(reason, innerException)
{
    /// <summary>診断と失敗理由に使う識別子。</summary>
    internal string Reason => Message;
}

/// <summary>名前付きパイプを開いた結果です。</summary>
internal enum EverythingPipeOpenStatus
{
    /// <summary>接続した。</summary>
    Opened,

    /// <summary>その名前のパイプが存在しない。別の候補へ進める唯一の結果です。</summary>
    NotFound,

    /// <summary>パイプは存在するが、空いている接続口がない。</summary>
    Busy
}

/// <summary>パイプを開く処理と、その待機です。接続先の選び方は持ちません。</summary>
internal interface IEverythingPipeTransport
{
    /// <summary>指定した名前のパイプを一度だけ開きます。拒否など、不在と使用中以外の失敗は <see cref="EverythingQueryException"/> です。</summary>
    /// <param name="pipeName"><c>\\.\PIPE\</c> を除いた名前。</param>
    /// <param name="stream">接続したときのストリーム。呼出元が破棄します。</param>
    EverythingPipeOpenStatus TryOpen(string pipeName, out Stream stream);

    /// <summary>使用中のパイプに空きが出るか、指定時間が過ぎるまで待ちます。空きの有無は次の <see cref="TryOpen"/> で判定します。</summary>
    void WaitForAvailability(string pipeName, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>すべての候補が存在しなかった後、次に確かめるまで待ちます。</summary>
    void Delay(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>
/// Everything 1.5への問い合わせの入口です。走査ごとに <see cref="CreateSession"/> で一つのセッションを作ります。
/// </summary>
/// <param name="transport">パイプを開く処理。本番の構成だけが実パイプを渡します。</param>
/// <param name="timeProvider">使用中の待機を数える時計。</param>
internal sealed class EverythingClient(IEverythingPipeTransport transport, TimeProvider timeProvider)
{
    private readonly IEverythingPipeTransport transport = transport ?? throw new ArgumentNullException(nameof(transport));

    private readonly TimeProvider timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>実行中のEverythingへ名前付きパイプで接続するクライアントを作ります。</summary>
    internal static EverythingClient CreateForNamedPipes() => new(new EverythingNamedPipeTransport(), TimeProvider.System);

    /// <summary>接続先をまだ選んでいないセッションを作ります。選択は他のセッションへ引き継ぎません。</summary>
    internal EverythingSession CreateSession() => new(transport, timeProvider);
}

/// <summary>一つの検索の要求と、受信した行の受取り先です。</summary>
/// <param name="searchText">検索式。</param>
/// <param name="folders">フォルダの検索なら <see langword="true"/>。検索式の種別と一致させます。</param>
/// <param name="includeLastWriteTime">更新日時も受け取るか。</param>
/// <param name="onRow">一行ごとに、その検索のスレッドで呼びます。行のメモリは呼出しの間だけ有効です。</param>
internal sealed class EverythingQuery(string searchText, bool folders, bool includeLastWriteTime, EverythingRowHandler onRow)
{
    internal string SearchText { get; } = searchText;

    internal bool Folders { get; } = folders;

    internal bool IncludeLastWriteTime { get; } = includeLastWriteTime;

    internal EverythingRowHandler OnRow { get; } = onRow ?? throw new ArgumentNullException(nameof(onRow));

    /// <summary>受信した行の数。検索が成功した後に読みます。</summary>
    internal ulong HitCount { get; set; }

    /// <summary>接続の開始から、応答の先頭が届くまでの時間。</summary>
    internal long FirstResponseMs { get; set; }

    /// <summary>接続の開始から、最終フレームを確認するまでの時間。</summary>
    internal long ElapsedMs { get; set; }
}

/// <summary>
/// 一回の走査・列挙・重複探索の間、同じEverythingへ問い合わせます。
/// </summary>
/// <remarks>
/// 最初に開けたパイプ名を固定し、以後の検索はその名前だけを開きます。途中で別の名前へ進むと、別の索引の結果が一つの走査に混ざるためです。
/// </remarks>
internal sealed class EverythingSession(IEverythingPipeTransport transport, TimeProvider timeProvider)
{
    private const int MaximumSelectionRounds = 20;

    private static readonly TimeSpan selectionRetryDelay = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan busyTimeout = TimeSpan.FromSeconds(30);

    private readonly Lock selectionSync = new();

    private string selectedPipeName;

    private ExceptionDispatchInfo selectionFailure;

    /// <summary>
    /// 検索を並列に実行し、すべてが成功したときだけ戻ります。
    /// </summary>
    /// <remarks>
    /// 一つが失敗したら他の送受信を取り消し、全検索の終端を待って接続を破棄してから、失敗を一つ送出します。
    /// 呼出元は <see cref="EverythingQueryException"/> だけを代替の走査へ変換するため、それ以外の例外があれば、発生順によらず優先します。
    /// なければ最初の <see cref="EverythingQueryException"/> です。
    /// 受取り先は途中までの行を受け取っている場合があるため、失敗時は呼出元がその内容を捨てます。
    /// </remarks>
    internal void Execute(params EverythingQuery[] queries)
    {
        using var cancellation = new CancellationTokenSource();
        var streams = new Stream[queries.Length];
        ExceptionDispatchInfo queryFailure = null;
        ExceptionDispatchInfo otherFailure = null;

        void Run(int index)
        {
            try
            {
                EverythingQuery query = queries[index];
                var stopwatch = Stopwatch.StartNew();
                Stream stream = streams[index] = Open(cancellation.Token);
                EverythingProtocol.Execute(stream, query, stopwatch, cancellation.Token);
                query.ElapsedMs = stopwatch.ElapsedMilliseconds;
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token)
            {
                // 取消は失敗を記録した後にだけ通知するため、原因は別の検索が記録している。
            }
            catch (EverythingQueryException ex)
            {
                Interlocked.CompareExchange(ref queryFailure, ExceptionDispatchInfo.Capture(ex), null);
                cancellation.Cancel();
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref otherFailure, ExceptionDispatchInfo.Capture(ex), null);
                cancellation.Cancel();
            }
        }

        var tasks = new Task[queries.Length];
        for (int i = 0; i < queries.Length; i++)
        {
            int index = i;
            tasks[i] = Task.Factory.StartNew(() => Run(index), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        Task.WaitAll(tasks);
        foreach (Stream stream in streams)
        {
            stream?.Dispose();
        }
        (otherFailure ?? queryFailure)?.Throw();
    }

    private Stream Open(CancellationToken cancellationToken)
    {
        lock (selectionSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            selectionFailure?.Throw();
            if (selectedPipeName == null)
            {
                try
                {
                    return SelectAndOpen(cancellationToken);
                }
                catch (EverythingQueryException ex)
                {
                    // 選択を待っている他の検索が、同じ探索を最初から繰り返さないように残す。
                    selectionFailure = ExceptionDispatchInfo.Capture(ex);
                    throw;
                }
            }
        }
        return TryOpen(selectedPipeName, cancellationToken)
            ?? throw new EverythingQueryException("everything_pipe_disappeared");
    }

    private Stream SelectAndOpen(CancellationToken cancellationToken)
    {
        using var process = Process.GetCurrentProcess();
        string[] candidates = GetCandidatePipeNames(process.SessionId);
        for (int round = 1; ; round++)
        {
            foreach (string candidate in candidates)
            {
                if (TryOpen(candidate, cancellationToken) is Stream stream)
                {
                    selectedPipeName = candidate;
                    return stream;
                }
            }
            if (round == MaximumSelectionRounds)
            {
                throw new EverythingQueryException("everything_not_running");
            }
            transport.Delay(selectionRetryDelay, cancellationToken);
        }
    }

    /// <summary>無名のインスタンス、1.5aの順に、現在のセッション付きの名前を従来名より先に試します。</summary>
    internal static string[] GetCandidatePipeNames(int sessionId) =>
    [
        "Everything IPC Session " + sessionId,
        "Everything IPC",
        "Everything IPC Session " + sessionId + " (1.5a)",
        "Everything IPC (1.5a)"
    ];

    /// <summary>パイプを開きます。使用中なら通算30秒まで空きを待ち、存在しなければ <see langword="null"/> を返します。</summary>
    private Stream TryOpen(string pipeName, CancellationToken cancellationToken)
    {
        long started = timeProvider.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (transport.TryOpen(pipeName, out Stream stream))
            {
                case EverythingPipeOpenStatus.Opened:
                    return stream;
                case EverythingPipeOpenStatus.NotFound:
                    return null;
            }
            TimeSpan remaining = busyTimeout - timeProvider.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                throw new EverythingQueryException("everything_pipe_busy");
            }
            transport.WaitForAvailability(pipeName, remaining, cancellationToken);
        }
    }
}
