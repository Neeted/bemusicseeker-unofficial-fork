using System.IO;
using System.IO.Pipes;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 本番の接続処理を、テスト固有の名前の名前付きパイプで確かめます。実際のEverythingの名前は開きません。
/// 接続先の選択と応答の検査は、実パイプを使わない試験が担当します。
/// </summary>
[TestClass]
public sealed class EverythingPipeConnectionTests
{
    private readonly string pipeName = "BeMusicSeeker.Tests." + Guid.NewGuid().ToString("N");

    private readonly EverythingNamedPipeTransport transport = new();

    /// <summary>保証：不在と使用中を区別し、使用中の接続口が空いた後は接続できる。空かなければ指定時間で待機を終える。</summary>
    [TestMethod]
    public async Task Open_DistinguishesAbsentAndBusyPipes()
    {
        Assert.AreEqual(EverythingPipeOpenStatus.NotFound, transport.TryOpen(pipeName, out _));
        transport.WaitForAvailability(pipeName, TimeSpan.FromMilliseconds(1), CancellationToken.None);

        using NamedPipeServerStream server = CreateServer();
        Assert.AreEqual(EverythingPipeOpenStatus.Opened, transport.TryOpen(pipeName, out Stream first));
        await using Stream firstConnection = first;
        await server.WaitForConnectionAsync();
        Assert.AreEqual(EverythingPipeOpenStatus.Busy, transport.TryOpen(pipeName, out _));
        transport.WaitForAvailability(pipeName, TimeSpan.FromMilliseconds(1), CancellationToken.None);
        Assert.AreEqual(EverythingPipeOpenStatus.Busy, transport.TryOpen(pipeName, out _));

        await firstConnection.DisposeAsync();
        server.Disconnect();
        Task connection = server.WaitForConnectionAsync();
        transport.WaitForAvailability(pipeName, TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.AreEqual(EverythingPipeOpenStatus.Opened, transport.TryOpen(pipeName, out Stream second));
        await using Stream secondConnection = second;
        await connection;
    }

    /// <summary>
    /// 保証：本番の接続で要求を送り、分割して届く応答を最後まで読める。相手は検索が終わるまで接続を閉じない。
    /// 要求の欠落・破損、応答の途中で受信を終える誤り、最終の区切りの後に切断を待つ誤りを検出する。
    /// </summary>
    [TestMethod]
    public void Execute_ExchangesRequestAndFragmentedResponse()
    {
        byte[] expectedRequest = EverythingProtocol.CreateSearchRequest("q", includeLastWriteTime: false);
        byte[] request = new byte[expectedRequest.Length];
        List<string> paths = [];

        RunWithPeer(
            () => Search(row => paths.Add(EverythingText.DecodeToString(row.Path))),
            async (server, queryEnded) =>
            {
                await server.ReadExactlyAsync(request, queryEnded);
                byte[] body = new EverythingResponseBuilder { Items = [new("C:\\a.wav"u8.ToArray()), new("C:\\b.wav"u8.ToArray())] }.ToBody();
                await server.WriteAsync(EverythingResponseBuilder.FrameInParts(body, 11), CancellationToken.None);
                await Task.Delay(Timeout.Infinite, queryEnded).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            });

        CollectionAssert.AreEqual(expectedRequest, request);
        CollectionAssert.AreEqual(new[] { @"C:\a.wav", @"C:\b.wav" }, paths);
    }

    /// <summary>
    /// 保証：応答を待つ実際の受信へ取消が届き、相手が接続したまま何も送らなくても受信が取消として終わる。取消の後も接続は同じ状態で、続く受信ができる。
    /// 取消を無視して相手を待ち続ける誤りと、取消のために接続を閉じる誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task Read_CancellationEndsPendingIo()
    {
        using NamedPipeServerStream server = CreateServer();
        Assert.AreEqual(EverythingPipeOpenStatus.Opened, transport.TryOpen(pipeName, out Stream client));
        await using Stream stream = client;
        await server.WaitForConnectionAsync();
        using var cancellation = new CancellationTokenSource();
        byte[] buffer = new byte[8];
        Thread? readingThread = null;
        Task<bool> canceledReading = ConcurrencyProbe.StartDedicated(() =>
        {
            Volatile.Write(ref readingThread, Thread.CurrentThread);
            try
            {
                stream.ReadAsync(buffer, cancellation.Token).AsTask().GetAwaiter().GetResult();
                return false;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
        });
        List<Task> started = [canceledReading];
        try
        {
            // 受信は呼出しのスレッドで待つ。相手は何も送らないため、待機に入った時点で受信は未完了になっている。
            ConcurrencyProbe.WaitUntil(
                () => Volatile.Read(ref readingThread)?.ThreadState.HasFlag(ThreadState.WaitSleepJoin) == true,
                canceledReading,
                "受信が相手を待つ状態になる");

            await cancellation.CancelAsync();

            // 相手は接続を保ったまま送らないため、取消が届かない受信は終わらない。
            ConcurrencyProbe.AssertCompletesWhileHeld(canceledReading, "相手が接続したままの受信が取消で終わる");
            Assert.IsTrue(await canceledReading, "受信は取消として終わります。");
            Assert.IsTrue(server.IsConnected);

            // 受信領域のないパイプへの書込みは相手が読むまで終わらないため、受信と並行して進める。
            Task<int> nextReading = ConcurrencyProbe.StartDedicated(() => stream.ReadAsync(buffer).AsTask().GetAwaiter().GetResult());
            started.Add(nextReading);
            Task writing = server.WriteAsync("next"u8.ToArray()).AsTask();
            started.Add(writing);
            // 一方が失敗すると他方は終わらないため、先に終わった側の失敗を先に確かめる。
            await await Task.WhenAny(nextReading, writing);
            Assert.AreEqual(4, await nextReading);
            await writing;
            CollectionAssert.AreEqual("next"u8.ToArray(), buffer[..4]);
        }
        finally
        {
            // 相手を閉じると、残っている受信と送信も終わる。受信が終わるまで、使用中の接続と領域を破棄しない。
            await server.DisposeAsync();
            await Task.WhenAll(started).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>保証：応答の途中で相手が閉じたら、切断の失敗として終わる。途中までの行を成功にする誤りを検出する。</summary>
    [TestMethod]
    public void Execute_FailsWhenPeerClosesDuringResponse()
        => RunWithPeer(
            () =>
            {
                EverythingQueryException error = Assert.ThrowsExactly<EverythingQueryException>(() => Search(_ => { }));
                Assert.AreEqual("everything_response_truncated", error.Reason);
            },
            async (server, queryEnded) =>
            {
                await server.ReadExactlyAsync(new byte[EverythingProtocol.CreateSearchRequest("q", includeLastWriteTime: false).Length], queryEnded);
                byte[] response = new EverythingResponseBuilder { Items = [new("C:\\a.wav"u8.ToArray()), new("C:\\b.wav"u8.ToArray())] }.ToBody();
                await server.WriteAsync(EverythingResponseBuilder.FrameInParts(response, response.Length).AsMemory(0, response.Length), CancellationToken.None);
                server.WaitForPipeDrain();
            });

    /// <summary>
    /// 検索と相手の応答を並行して動かし、両方の終端を待って、双方の失敗をまとめて伝えます。
    /// 相手は処理を終えると成功・失敗のどちらでも接続を閉じるため、相手が失敗しても検索は届かない応答を待ち続けません。
    /// 検索が終われば、接続・要求・検索の終了を待つ相手を取消で終わらせます。
    /// </summary>
    /// <param name="query">検索と、その結果の表明。</param>
    /// <param name="respond">接続後の相手の処理。検索の終了で取り消されるトークンを、要求の受信などの待機に使います。</param>
    private void RunWithPeer(Action query, Func<NamedPipeServerStream, CancellationToken, Task> respond)
    {
        using var queryEnded = new CancellationTokenSource();
        NamedPipeServerStream server = CreateServer();
        var peer = Task.Run(async () =>
        {
            await using (server)
            {
                await server.WaitForConnectionAsync(queryEnded.Token);
                await respond(server, queryEnded.Token);
            }
        });
        Task querying = ConcurrencyProbe.StartDedicated(() =>
        {
            try
            {
                query();
            }
            finally
            {
                queryEnded.Cancel();
            }
        });
        Task.WaitAll(peer, querying);
    }

    private void Search(EverythingRowHandler onRow)
        => new EverythingClient(new RedirectingTransport(transport, pipeName), TimeProvider.System).CreateSession().Execute(
            new EverythingQuery("q", folders: false, includeLastWriteTime: false, onRow));

    private NamedPipeServerStream CreateServer()
        => new(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    /// <summary>どの候補名も、テスト固有のパイプとして開きます。</summary>
    private sealed class RedirectingTransport(EverythingNamedPipeTransport inner, string pipeName) : IEverythingPipeTransport
    {
        public EverythingPipeOpenStatus TryOpen(string requestedName, out Stream stream) => inner.TryOpen(pipeName, out stream);

        public void WaitForAvailability(string requestedName, TimeSpan timeout, CancellationToken cancellationToken)
            => inner.WaitForAvailability(pipeName, timeout, cancellationToken);

        public void Delay(TimeSpan delay, CancellationToken cancellationToken) => inner.Delay(delay, cancellationToken);
    }
}
