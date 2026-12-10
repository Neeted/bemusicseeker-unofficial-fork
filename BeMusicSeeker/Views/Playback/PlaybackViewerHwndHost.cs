#nullable enable
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models.Utils;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>UIスレッド所有の入力透過子ウィンドウと、その提示処理の寿命を管理します。</summary>
public sealed class PlaybackViewerHwndHost : HwndHost
{
    private const int ChildStyle = 0x40000000;
    private const int ClipSiblingsStyle = 0x04000000;
    private const int DisabledStyle = 0x08000000;
    private const int NonClientHitTest = 0x0084;
    private const int NonClientDestroy = 0x0082;
    private const int MouseActivate = 0x0021;
    private const int EraseBackground = 0x0014;
    private const int Paint = 0x000F;
    private const int HitTransparent = -1;
    private const int DoNotActivate = 3;
    private volatile PlaybackViewerScene? scene;
    private PlaybackViewerPresenter? presenter;
    private Task presenterRelease = Task.CompletedTask;
    private Int32Rect? appliedClip;

    /// <summary>提示を継続できない接続の障害をUIスレッドへ配送します。</summary>
    internal event Action<PlaybackViewerScene, Exception>? Failed;

    /// <summary>現在のシーンを提示したときに、採用した時計と提示時刻を描画スレッドで通知します。</summary>
    internal event Action<PlaybackViewerScene, PlaybackClockFrame, PlaybackViewerFrameTiming>? Presented;

    /// <summary>確定した表示を適用します。nullの場合は提示を休止しWPFの面を見せます。</summary>
    internal void SetScene(PlaybackViewerScene? next)
    {
        scene = next;
        Visibility = next is null ? Visibility.Hidden : Visibility.Visible;
        if (next is null) { presenter?.SetScene(null); }
        else
        {
            // HWNDとWPFのDPI・寸法を揃えてから描画側へ渡します。
            UpdateWindowPos();
            ApplyScene();
        }
    }

    /// <summary>表示を切り離し、描画資源の終了を非同期で開始します。再接続時は新しい提示処理を使います。</summary>
    internal Task DisconnectAsync()
    {
        SetScene(null);
        StopPresenter();
        return presenterRelease;
    }

    /// <summary>提示可能なシーンの次の実バッファを要求します。</summary>
    internal Task<BitmapSource> CaptureAsync() => scene is not null && presenter is { } active
        ? active.CaptureAsync()
        : Task.FromException<BitmapSource>(new InvalidOperationException("再生面を提示していません。"));

    /// <summary>親のUIスレッドに、フォーカスを持たない提示専用の子ウィンドウを作成します。</summary>
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // 別スレッドが行うドロップ先の探索でも親の入力を遮りません。
        nint window = CreateWindowEx(0, "STATIC", null, ChildStyle | ClipSiblingsStyle | DisabledStyle,
            0, 0, 0, 0, hwndParent.Handle, 0, 0, 0);
        if (window == 0) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
        return new HandleRef(this, window);
    }

    /// <summary>提示の停止を通知してから、UIスレッドで子ウィンドウを破棄します。</summary>
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        StopPresenter();
        if (!DestroyWindow(hwnd.Handle)) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
    }

    /// <summary>再生面を論理枠いっぱいに配置し、外枠と交差する部分だけを物理画素で切ります。</summary>
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        nint window = Handle;
        if (window == 0 || !GetWindowRect(window, out WindowRect child)) { return; }

        Int32Rect? clip = null;
        if (Window.GetWindow(this)?.FindName("windowChromeFrame") is Border { IsVisible: true } frame)
        {
            Rect inner = WindowChromeFrameBounds.GetInnerScreenBounds(frame);
            int width = child.Right - child.Left;
            int height = child.Bottom - child.Top;
            int left = Math.Clamp((int)(inner.Left - child.Left), 0, width);
            int top = Math.Clamp((int)(inner.Top - child.Top), 0, height);
            int right = Math.Clamp((int)(inner.Right - child.Left), left, width);
            int bottom = Math.Clamp((int)(inner.Bottom - child.Top), top, height);
            if (left != 0 || top != 0 || right != width || bottom != height)
            {
                clip = new Int32Rect(left, top, right - left, bottom - top);
            }
        }
        if (appliedClip != clip)
        {
            ApplyClip(window, clip);
            appliedClip = clip;
        }
    }

    /// <summary>入力を同一スレッドの親へ通し、DXGIが所有する画面をGDIで上書きしません。</summary>
    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case NonClientHitTest:
                handled = true;
                return HitTransparent;
            case MouseActivate:
                handled = true;
                return DoNotActivate;
            case EraseBackground:
                handled = true;
                return 1;
            case Paint:
                ValidateRect(hwnd, 0);
                handled = true;
                return 0;
            case NonClientDestroy:
                // 親が先に破棄する場合も、旧HWNDへの描画を停止します。
                StopPresenter();
                appliedClip = null;
                break;
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    private void ApplyScene()
    {
        if (scene is not { } next || Handle == 0 || !presenterRelease.IsCompleted) { return; }
        if (presenter is null)
        {
            PlaybackViewerPresenter? started = null;
            started = new PlaybackViewerPresenter(Handle,
                (failedScene, failure) => Dispatcher.InvokeAsync(
                    () => PresenterFailed(started, failedScene, failure), DispatcherPriority.Normal),
                (presentedScene, clock, timing) =>
                {
                    if (ReferenceEquals(scene, presentedScene))
                    {
                        Presented?.Invoke(presentedScene, clock, timing);
                    }
                });
            presenter = started;
        }
        presenter.SetScene(next);
    }

    private void PresenterFailed(PlaybackViewerPresenter? source, PlaybackViewerScene failedScene, Exception failure)
    {
        if (source is null || !ReferenceEquals(source, presenter)) { return; }
        StopPresenter();
        // 別曲または再表示へ切り替わった場合は、資源回収後に最新シーンを接続します。
        if (scene is { } current && ReferenceEquals(current.Playback, failedScene.Playback)
            && ReferenceEquals(current.ChartFailed, failedScene.ChartFailed))
        {
            Failed?.Invoke(failedScene, failure);
        }
    }

    private void StopPresenter()
    {
        if (presenter is not { } active) { return; }
        presenter = null;
        presenterRelease = active.StopAsync();
        presenterRelease.ObserveFault("PlaybackViewer.Stop");
        ResumeAfterPresenterReleaseAsync(presenterRelease).ObserveFault("PlaybackViewer.ResumeAfterRelease");
    }

    private async Task ResumeAfterPresenterReleaseAsync(Task release)
    {
        await release.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(release, presenterRelease) || scene is not { } next) { return; }
                try { ApplyScene(); }
                catch (Exception failure) { Failed?.Invoke(next, failure); }
            }, DispatcherPriority.Render);
        }
        catch (OperationCanceledException) when (Dispatcher.HasShutdownStarted)
        {
            // 描画資源の回収は完了済みです。
        }
    }

    private static void ApplyClip(nint window, Int32Rect? clip)
    {
        nint region = 0;
        if (clip is { } bounds)
        {
            region = CreateRectRgn(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height);
            if (region == 0) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
        }
        if (SetWindowRgn(window, region, true) == 0)
        {
            // 成功時はウィンドウが領域を所有します。
            int error = Marshal.GetLastWin32Error();
            if (region != 0) { DeleteObject(region); }
            throw new Win32Exception(error);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(int exStyle, string className, string? name, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WindowRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ValidateRect(nint window, nint rectangle);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
