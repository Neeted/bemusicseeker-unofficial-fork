#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Models;

/// <summary>一回の収集操作で取得済みHTMLを解析し、操作の終端で解析環境を回収します。</summary>
internal interface IPlaylistHtmlAnalysisSession : IAsyncDisposable
{
    /// <summary>一つの取得済み文書を実応答URIに基づいて解析します。</summary>
    Task<PlaylistHtmlAnalysisResult> ParseAsync(Uri uri, string text, CancellationToken token);
}

/// <summary>一つのHTML文書の解析結果です。</summary>
/// <param name="Page">解析結果。解析期限が切れた場合は <see langword="null"/>。</param>
/// <param name="Elapsed">解析完了または親が解析の期限切れを確定するまでの実測時間。</param>
internal readonly record struct PlaylistHtmlAnalysisResult(PlaylistCollectionPage? Page, TimeSpan Elapsed);

/// <summary>HTML解析の起動・通信・回収の故障を取得先の通信障害と区別して返します。</summary>
internal sealed class PlaylistHtmlAnalysisException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);

/// <summary>収集操作ごとに解析プロセスを所有し、応答を終えた子を次の要求に再利用します。</summary>
internal sealed class PlaylistHtmlAnalysisSession : IPlaylistHtmlAnalysisSession
{
    private static readonly TimeSpan AnalysisBudget = TimeSpan.FromSeconds(10);
    private readonly string executablePath;
    private readonly TimeProvider timeProvider;
    private readonly Func<ProcessStartInfo, Process> startProcess;
    private readonly ConcurrentStack<Child> idle = new();
    private bool disposed;

    /// <summary>製品の実行ファイルを使い、必要になった時点で専用プロセスを起動します。</summary>
    internal PlaylistHtmlAnalysisSession(string executablePath)
        : this(executablePath, TimeProvider.System, StartProcess) { }

    /// <summary>同じプロトコルを使い、時計と専用プロセスの起動を差し替えられるようにします。</summary>
    internal PlaylistHtmlAnalysisSession(string executablePath, TimeProvider timeProvider, Func<ProcessStartInfo, Process> startProcess)
    {
        this.executablePath = executablePath;
        this.timeProvider = timeProvider;
        this.startProcess = startProcess;
    }

    /// <summary>要求を一つの子に渡し、期限・取消時はその子と通信の終了を確認してから戻ります。</summary>
    public async Task<PlaylistHtmlAnalysisResult> ParseAsync(Uri uri, string text, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        Child child = idle.TryPop(out Child? available) ? available : await Task.Run(StartChildAsync).ConfigureAwait(false);
        Task<PlaylistCollectionPage>? exchange = null;
        TimeSpan? deadlineElapsed = null;
        try
        {
            if (!token.IsCancellationRequested)
            {
                child.Completion.Reset();
                exchange = RunPipeOperation(() => child.Exchange(uri, text));
                deadlineElapsed = await WaitForAnalysisAsync(child.Completion, exchange, token).ConfigureAwait(false);

                if (exchange.IsFaulted || (deadlineElapsed is null && exchange.IsCompleted && !token.IsCancellationRequested))
                {
                    PlaylistCollectionPage page = await exchange.ConfigureAwait(false);
                    TimeSpan elapsed = child.Completion.Read()
                        ?? throw new InvalidDataException("HTML analysis result arrived before its completion was recorded.");
                    if (elapsed <= AnalysisBudget)
                    {
                        idle.Push(child);
                        return new PlaylistHtmlAnalysisResult(page, elapsed);
                    }
                    deadlineElapsed = elapsed;
                }
            }
        }
        catch (Exception failure)
        {
            await child.CloseAsync(force: true, exchange, failure).ConfigureAwait(false);
            throw;
        }

        await child.CloseAsync(force: true, exchange).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new PlaylistHtmlAnalysisResult(null, deadlineElapsed
            ?? throw new InvalidOperationException("HTML analysis ended without a result or deadline."));
    }

    /// <summary>全要求の合流後、利用した子へEOFを送り、終了と通信資源の解放を確認します。</summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed) { return; }
        disposed = true;

        var closing = new List<Task>();
        while (idle.TryPop(out Child? child)) { closing.Add(child.CloseAsync(force: false)); }
        var all = Task.WhenAll(closing);
        try { await all.ConfigureAwait(false); }
        catch (Exception failure)
        {
            throw new PlaylistHtmlAnalysisException("HTML analysis workers failed to shut down.", all.Exception ?? failure);
        }
    }

    private static Process StartProcess(ProcessStartInfo info)
        => Process.Start(info) ?? throw new InvalidOperationException("HTML analysis worker could not be started.");

    // Windowsの標準入出力は同期パイプです。終了通知と期限処理に使うスレッドプールを塞がずに待ちます。
    private static Task<T> RunPipeOperation<T>(Func<T> operation)
        => Task.Factory.StartNew(operation, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default);

    private async Task<Child> StartChildAsync()
    {
        string mapName = "BeMusicSeeker.PlaylistHtmlAnalysis." + Guid.NewGuid().ToString("N");
        var info = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(PlaylistHtmlAnalysisWorker.Switch);
        info.ArgumentList.Add(mapName);

        PlaylistHtmlAnalysisCompletion? completion = null;
        Child? child = null;
        try
        {
            completion = new PlaylistHtmlAnalysisCompletion(mapName, create: true);
            child = new Child(startProcess(info), completion);
            child.StartDiagnostics();
            return child;
        }
        catch (Exception failure)
        {
            if (child is not null)
            {
                await child.CloseAsync(force: true, failure: failure).ConfigureAwait(false);
            }
            else
            {
                try { completion?.Dispose(); }
                catch (Exception cleanupFailure) { failure = new AggregateException(failure, cleanupFailure); }
            }
            throw new PlaylistHtmlAnalysisException("HTML analysis worker failed to start.", failure);
        }
    }

    private async Task<TimeSpan?> WaitForAnalysisAsync(PlaylistHtmlAnalysisCompletion completion, Task exchange, CancellationToken token)
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration cancellation = token.UnsafeRegister(
            static state => ((TaskCompletionSource?)state)?.TrySetResult(), cancelled);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle startWait = ThreadPool.RegisterWaitForSingleObject(completion.Started,
            static (state, _) => ((TaskCompletionSource?)state)?.TrySetResult(), started, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            await Task.WhenAny(started.Task, exchange, cancelled.Task).ConfigureAwait(false);
            if (exchange.IsFaulted || cancelled.Task.IsCompleted) { return null; }
            if (exchange.IsCompleted && completion.Read() is null)
            {
                throw new InvalidDataException("HTML analysis result arrived before its completion was recorded.");
            }

            // 正常結果が先に届いた場合も開始通知を消費し、同じ子の次の要求に持ち越しません。
            await Task.WhenAny(started.Task, cancelled.Task).ConfigureAwait(false);
            if (exchange.IsCompleted || cancelled.Task.IsCompleted) { return null; }

            return await WaitForDeadlineAsync(completion, exchange, cancelled.Task).ConfigureAwait(false);
        }
        finally { startWait.Unregister(null); }
    }

    private async Task<TimeSpan?> WaitForDeadlineAsync(PlaylistHtmlAnalysisCompletion completion, Task exchange, Task cancelled)
    {
        long start = completion.ReadStart();
        TimeSpan elapsed = timeProvider.GetElapsedTime(start);
        while (true)
        {
            var deadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TimeSpan remaining = AnalysisBudget - elapsed;
            using ITimer? timer = remaining <= TimeSpan.Zero ? null : timeProvider.CreateTimer(
                static state => ((TaskCompletionSource?)state)?.TrySetResult(), deadline,
                TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
            if (timer is not null)
            {
                await Task.WhenAny(exchange, deadline.Task, cancelled).ConfigureAwait(false);
                if (exchange.IsCompleted || cancelled.IsCompleted) { return null; }
                elapsed = timeProvider.GetElapsedTime(start);
                if (elapsed < AnalysisBudget) { continue; }
            }

            TimeSpan? finished = completion.ClaimDeadline();
            if (finished is null || finished.Value > AnalysisBudget) { return finished ?? elapsed; }
            break;
        }

        // 転送が残っていても、期限までに解析を終えた実結果を回収します。
        await Task.WhenAny(exchange, cancelled).ConfigureAwait(false);
        return null;
    }

    private sealed class Child(Process process, PlaylistHtmlAnalysisCompletion completion)
    {
        private const int AbortedExitCode = 73;
        private const int AccessDenied = 5;
        private Task<string>? diagnostics;

        internal PlaylistHtmlAnalysisCompletion Completion { get; } = completion;

        internal void StartDiagnostics() => diagnostics = RunPipeOperation(process.StandardError.ReadToEnd);

        internal PlaylistCollectionPage Exchange(Uri uri, string text)
        {
            using var writer = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true);
            using var reader = new BinaryReader(process.StandardOutput.BaseStream, Encoding.UTF8, leaveOpen: true);
            PlaylistHtmlAnalysisProtocol.WriteRequest(writer, uri, text);
            return PlaylistHtmlAnalysisProtocol.ReadPage(reader);
        }

        internal async Task CloseAsync(bool force, Task? exchange = null, Exception? failure = null)
        {
            var faults = new List<Exception>();
            if (failure is not null) { faults.Add(failure); }

            if (!force)
            {
                // 協調終了のEOFはStreamWriterを所有する側から送ります。
                RecordFailure(() => process.StandardInput.Dispose(), faults);
                force = faults.Count != 0;
            }

            bool canJoin = true;
            bool stopped = false;
            if (force)
            {
                try { stopped = Stop(); }
                catch (Exception stopFailure)
                {
                    faults.Add(stopFailure);
                    canJoin = false;
                }
            }

            if (canJoin)
            {
                try
                {
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
                catch (Exception waitFailure)
                {
                    faults.Add(waitFailure);
                    canJoin = false;
                }
            }

            bool expectedPipeClose = false;
            if (canJoin)
            {
                int? exitCode = null;
                RecordFailure(() => exitCode = process.ExitCode, faults);
                expectedPipeClose = stopped && exitCode == AbortedExitCode;
                if (exchange is not null)
                {
                    try { await exchange.ConfigureAwait(false); }
                    catch (Exception exchangeFailure)
                    {
                        if (exchangeFailure != failure && !(expectedPipeClose && IsClosedPipe(exchangeFailure)))
                        {
                            faults.Add(exchangeFailure);
                        }
                    }
                }

                string error = string.Empty;
                if (diagnostics is not null)
                {
                    try { error = (await diagnostics.ConfigureAwait(false)).Trim(); }
                    catch (Exception diagnosticFailure) { faults.Add(diagnosticFailure); }
                }

                if (exitCode is int code && ((force ? !expectedPipeClose : code != 0) || error.Length != 0))
                {
                    faults.Add(new InvalidOperationException($"HTML analysis worker exit code {code}. {error}"));
                }
            }
            else
            {
                // OSが終了を確定できなかった場合は、未完了の同期パイプ読取りで故障報告を塞ぎません。
                ObserveFailure(exchange);
                ObserveFailure(diagnostics);
            }

            try { process.StandardInput.Dispose(); }
            catch (Exception inputFailure)
            {
                // 親が止めた子への未送信データは、破棄時の再フラッシュでも切断になります。
                // .NETのStreamWriterとFileStreamはフラッシュに失敗しても下位ストリームを閉じます。
                if (!expectedPipeClose || !IsClosedPipe(inputFailure)) { faults.Add(inputFailure); }
            }
            RecordFailure(() => process.StandardOutput.Dispose(), faults);
            RecordFailure(() => process.StandardError.Dispose(), faults);
            RecordFailure(process.Dispose, faults);
            RecordFailure(Completion.Dispose, faults);
            if (faults.Count != 0)
            {
                throw new PlaylistHtmlAnalysisException("HTML analysis worker failed.", faults.Count == 1 ? faults[0] : new AggregateException(faults));
            }
        }

        private bool Stop()
        {
            if (process.HasExited) { return false; }
            if (TerminateProcess(process.SafeHandle, AbortedExitCode)) { return true; }
            var failure = new Win32Exception(Marshal.GetLastPInvokeError());
            if (failure.NativeErrorCode != AccessDenied || !process.HasExited) { throw failure; }
            // 競合して先に終了した場合も、終了コードを回収し子自身の故障を報告します。
            return false;
        }

        private static void RecordFailure(Action operation, List<Exception> faults)
        {
            try { operation(); }
            catch (Exception failure) { faults.Add(failure); }
        }

        private static void ObserveFailure(Task? task)
        {
            if (task is null) { return; }
            _ = task.ContinueWith(completed => _ = completed.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static bool IsClosedPipe(Exception failure) => failure is EndOfStreamException
            or IOException { HResult: unchecked((int)0x8007006D) or unchecked((int)0x800700E8) or unchecked((int)0x800700E9) };

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(SafeProcessHandle process, int exitCode);
    }
}
