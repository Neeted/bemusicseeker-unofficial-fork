#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Ribbit.BMS;
using Ribbit.Logging;
using SharpGen.Runtime;
using D2D = Vortice.Direct2D1;
using Dxgi = Vortice.DXGI;

namespace BeMusicSeeker.Views;

/// <summary>提示に成功した一回の、描画・提出・表示時刻選択の観測です。</summary>
/// <param name="DrawStarted">描画開始直前の実QPC。</param>
/// <param name="PresentCompleted">DXGIへの提示成功直後の実QPC。</param>
/// <param name="ClockQpc">提示側が選んだ実QPC。時計を注入した場合も、注入時刻に対応づけず提示側の値を収録します。</param>
/// <param name="Predicted">安定している統計から次のリフレッシュを見積もった回なら真。</param>
/// <param name="DeviceIdentity">同じデバイスとスワップチェーンで提示した期間を識別します。</param>
internal readonly record struct PlaybackViewerFrameTiming(long DrawStarted, long PresentCompleted, long ClockQpc, bool Predicted, object DeviceIdentity);

/// <summary>
/// 大型内蔵再生面の最新の表示要求を、専用スレッドで既存の子ウィンドウへ提示します。
/// ウィンドウ自体の配置・可視性・破棄はUI側が所有します。
/// </summary>
internal sealed partial class PlaybackViewerPresenter
{
    private const int InactiveCheckMilliseconds = 100;
    private readonly nint hwnd;
    private readonly Action<PlaybackViewerScene, Exception> failed;
    private readonly Action<PlaybackViewerScene, PlaybackClockFrame, PlaybackViewerFrameTiming> presented;
    private readonly Lock gate = new();
    private readonly AutoResetEvent changed = new(false);
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Submission? requested;
    private long visibilityRevision;
    private bool stopping;

    /// <summary>
    /// 子ウィンドウ専用の描画スレッドを起動します。失敗と提示のコールバックは描画スレッドで呼びます。
    /// 提示の観測には画面へ渡した時計と、描画・提出・表示時刻選択の実QPCを含めます。
    /// </summary>
    internal PlaybackViewerPresenter(nint hwnd, Action<PlaybackViewerScene, Exception> failed,
        Action<PlaybackViewerScene, PlaybackClockFrame, PlaybackViewerFrameTiming> presented)
    {
        this.hwnd = hwnd;
        this.failed = failed;
        this.presented = presented;
        var thread = new Thread(Run) { IsBackground = true, Name = "Playback viewer" };
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch
        {
            changed.Dispose();
            throw;
        }
    }

    /// <summary>最新の表示要求一件を受け付けます。nullになれば描画を休止し、対象のGPU資源を解放します。</summary>
    internal void SetScene(PlaybackViewerScene? scene)
    {
        lock (gate)
        {
            if (stopping || ReferenceEquals(requested?.Scene, scene))
            {
                return;
            }

            requested?.CancelCaptures();
            if (scene is null)
            {
                visibilityRevision++;
            }
            Volatile.Write(ref requested, scene is null ? null : new Submission(scene, visibilityRevision));
            changed.Set();
        }
    }

    /// <summary>中断を直ちに通知し、描画スレッドがGPU資源と待機ハンドルを回収した時点で完了します。</summary>
    internal Task StopAsync()
    {
        lock (gate)
        {
            if (!stopping)
            {
                Volatile.Write(ref stopping, true);
                requested?.CancelCaptures();
                Volatile.Write(ref requested, null);
                changed.Set();
            }
            return stopped.Task;
        }
    }

    /// <summary>受付中の表示要求で次に描画・提示したフレームを、凍結済みの物理画素画像として取得します。</summary>
    internal Task<BitmapSource> CaptureAsync()
    {
        lock (gate)
        {
            if (requested is not { } current)
            {
                return Task.FromException<BitmapSource>(new InvalidOperationException("再生面を提示していません。"));
            }

            var completion = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
            current.Captures.Add(completion);
            return completion.Task;
        }
    }

    private void Run()
    {
        Exception? terminalError = null;
        try
        {
            RunPresentationLoop();
        }
        catch (Exception error)
        {
            terminalError = error;
        }
        finally
        {
            lock (gate)
            {
                Volatile.Write(ref stopping, true);
                if (requested is { } current)
                {
                    current.CompleteCaptures(current.Captures.Count, null, terminalError);
                    Volatile.Write(ref requested, null);
                }
                changed.Dispose();
            }
            if (terminalError is not null)
            {
                stopped.TrySetException(terminalError);
            }
            else
            {
                stopped.TrySetResult();
            }
        }
    }

    private void RunPresentationLoop()
    {
        DeviceResources? resources = null;
        bool frameReady = false;
        bool presentationPaused = false;
        var recovery = new DeviceRecovery();
        long lastVisibilityRevision = 0;
        try
        {
            while (!Volatile.Read(ref stopping))
            {
                Submission? current = Volatile.Read(ref requested);
                if (current is null)
                {
                    resources?.Dispose();
                    resources = null;
                    frameReady = false;
                    presentationPaused = false;
                    recovery.Reset();
                    changed.WaitOne();
                    continue;
                }

                PlaybackViewerScene scene = current.Scene;
                PlaybackClockFrame clock;
                long clockQpc;
                bool predicted;
                long drawStarted;
                long presentCompleted;
                try
                {
                    if (resources is not null)
                    {
                        if (presentationPaused)
                        {
                            if (changed.WaitOne(InactiveCheckMilliseconds) || !resources.TestPresent())
                            {
                                continue;
                            }
                            presentationPaused = false;
                        }
                        if (!frameReady)
                        {
                            // 変更通知だけで起きた場合も、描画の前には必ずDXGIの合図が要ります。
                            frameReady = resources.WaitForFrame();
                            continue;
                        }
                    }

                    if (!GetClientRect(hwnd, out NativeRect rect))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                    if (rect.Width <= 0 || rect.Height <= 0)
                    {
                        resources?.ResetRefreshTiming();
                        CompleteCaptures(current, new InvalidOperationException("再生面の描画領域がありません。"));
                        changed.WaitOne(InactiveCheckMilliseconds);
                        continue;
                    }
                    if (resources is null)
                    {
                        resources = DeviceResources.Create(hwnd, changed, rect.Width, rect.Height, recovery.Driver);
                        continue;
                    }

                    resources.Resize(rect.Width, rect.Height, scene.Dpi);
                    if (lastVisibilityRevision != current.VisibilityRevision)
                    {
                        // 休止と復帰の通知が一回の待機中に続いても、休止前の統計を持ち越しません。
                        resources.ResetRefreshTiming();
                        lastVisibilityRevision = current.VisibilityRevision;
                    }
                    clockQpc = resources.GetPresentationTimestamp(hwnd, out predicted);
                    if (!IsCurrent(current))
                    {
                        continue;
                    }

                    clock = scene.Playback?.GetFrame(clockQpc) ?? new PlaybackClockFrame(TimeSpan.Zero);
                    drawStarted = resources.Draw(scene, clock);
                    int captureCount;
                    lock (gate)
                    {
                        if (!ReferenceEquals(requested, current))
                        {
                            continue;
                        }
                        captureCount = current.Captures.Count;
                    }

                    BitmapSource? image = captureCount == 0 ? null : ReadBack(resources, current, captureCount);
                    if (!IsCurrent(current))
                    {
                        // 提示を取りやめた場合は、DXGIから受け取った描画機会を次の要求へ引き継ぎます。
                        continue;
                    }
                    presentationPaused = !resources.Present(out presentCompleted);
                    recovery.ObservePresent(!presentationPaused);
                    frameReady = false;
                    if (presentationPaused)
                    {
                        continue;
                    }
                    if (image is not null)
                    {
                        lock (gate)
                        {
                            if (ReferenceEquals(requested, current))
                            {
                                current.CompleteCaptures(captureCount, image, null);
                            }
                        }
                    }
                }
                catch (Exception error)
                {
                    DeviceRecovery.FailureAction action = recovery.ObserveFailure(error, hasDevice: resources is not null);
                    resources?.Dispose();
                    resources = null;
                    frameReady = false;
                    presentationPaused = false;
                    switch (action)
                    {
                        case DeviceRecovery.FailureAction.TryWarpInitialization:
                            NLogWrapper.FileLogger?.Warn(error, "playback_viewer failed stage=hardware-initialization");
                            break;
                        case DeviceRecovery.FailureAction.RetryAfterLoss:
                            CompleteCaptures(current, error);
                            break;
                        case DeviceRecovery.FailureAction.NotifyFailure:
                            if (FailSubmission(current, error))
                            {
                                failed(scene, error);
                            }
                            recovery.Reset();
                            break;
                    }
                    continue;
                }

                if (IsCurrent(current))
                {
                    presented(scene, clock, new PlaybackViewerFrameTiming(drawStarted, presentCompleted, clockQpc, predicted, resources.Identity));
                }
            }
        }
        finally
        {
            resources?.Dispose();
        }
    }

    private bool IsCurrent(Submission current) => ReferenceEquals(Volatile.Read(ref requested), current);

    private BitmapSource? ReadBack(DeviceResources resources, Submission current, int captureCount)
    {
        try
        {
            return resources.ReadBack();
        }
        catch (Exception error) when (!IsDeviceLoss(error))
        {
            lock (gate)
            {
                if (ReferenceEquals(requested, current))
                {
                    current.CompleteCaptures(captureCount, null, error);
                }
            }
            return null;
        }
    }

    private void CompleteCaptures(Submission current, Exception error)
    {
        lock (gate)
        {
            if (ReferenceEquals(requested, current))
            {
                current.CompleteCaptures(current.Captures.Count, null, error);
            }
        }
    }

    private bool FailSubmission(Submission current, Exception error)
    {
        lock (gate)
        {
            if (!ReferenceEquals(requested, current))
            {
                return false;
            }

            current.CompleteCaptures(current.Captures.Count, null, error);
            Volatile.Write(ref requested, null);
            return true;
        }
    }

    /// <summary>個別素材の同期エラーから、再生面全体のデバイス再生成が必要な失敗を識別します。</summary>
    internal static bool IsDeviceLoss(Exception error) => error is SharpGenException sharpGen
        && (sharpGen.ResultCode == Dxgi.ResultCode.DeviceRemoved || sharpGen.ResultCode == Dxgi.ResultCode.DeviceReset
            || sharpGen.ResultCode == D2D.ResultCode.RecreateTarget || sharpGen.ResultCode == Dxgi.ResultCode.DeviceHung
            || sharpGen.ResultCode == Dxgi.ResultCode.DriverInternalError);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out NativeRect rectangle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;

        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
    }

    // 同じシーン値が再設定されても、いったん取り下げた受付と画像取得の要求を混同しません。
    private sealed class Submission(PlaybackViewerScene scene, long visibilityRevision)
    {
        internal PlaybackViewerScene Scene { get; } = scene;
        internal long VisibilityRevision { get; } = visibilityRevision;
        internal List<TaskCompletionSource<BitmapSource>> Captures { get; } = [];

        internal void CancelCaptures() => CompleteCaptures(Captures.Count, null, null);

        internal void CompleteCaptures(int count, BitmapSource? image, Exception? error)
        {
            for (int i = 0; i < count; i++)
            {
                if (image is not null)
                {
                    Captures[i].TrySetResult(image);
                }
                else if (error is not null)
                {
                    Captures[i].TrySetException(error);
                }
                else
                {
                    Captures[i].TrySetCanceled();
                }
            }
            Captures.RemoveRange(0, count);
        }
    }
}
