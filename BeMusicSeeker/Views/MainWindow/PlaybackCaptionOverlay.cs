#nullable enable
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Ribbit.Windows;

namespace BeMusicSeeker.Views;

/// <summary>大型再生中だけ、既存キャプションの外観を同じ位置の入力透過ウィンドウに描画します。</summary>
internal sealed class PlaybackCaptionOverlay
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint WsExTopmost = 0x00000008;
    private const int GwlExStyle = -20;
    private const uint GwHwndPrev = 3;
    private static readonly nint HwndNotTopmost = -2;

    private static readonly DependencyPropertyDescriptor OverlayVisibilityDescriptor =
        DependencyPropertyDescriptor.FromProperty(PlaybackPanelView.OverlayVisibilityProperty, typeof(PlaybackPanelView));

    private readonly MainWindow owner;
    private readonly PlaybackPanelView playbackPanel;
    private readonly FrameworkElement presenter;
    private readonly FrameworkElement buttons;
    private readonly Border chromeFrame;
    private HwndSource? projection;
    private readonly VisualBrush brush;
    private DispatcherOperation? refresh;

    /// <summary>所有者のUIスレッドで、再生面、元のボタン、ウィンドウ枠の配置と寿命を接続します。</summary>
    internal PlaybackCaptionOverlay(
        MainWindow owner, PlaybackPanelView playbackPanel, FrameworkElement presenter,
        FrameworkElement buttons, Border chromeFrame)
    {
        this.owner = owner;
        this.playbackPanel = playbackPanel;
        this.presenter = presenter;
        this.buttons = buttons;
        this.chromeFrame = chromeFrame;
        brush = new VisualBrush(buttons)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill
        };

        owner.LocationChanged += OnGeometryChanged;
        owner.SizeChanged += OnGeometryChanged;
        owner.StateChanged += OnEligibilityChanged;
        owner.DpiChanged += OnDpiChanged;
        owner.Closed += OnOwnerClosed;
        presenter.Loaded += OnEligibilityChanged;
        presenter.Unloaded += OnPresenterUnloaded;
        presenter.IsVisibleChanged += OnVisibilityChanged;
        presenter.SizeChanged += OnGeometryChanged;
        playbackPanel.gridInternalPlayerHost.IsVisibleChanged += OnVisibilityChanged;
        OverlayVisibilityDescriptor.AddValueChanged(playbackPanel, OnEligibilityChanged);
    }

    private bool CanShow => owner.IsVisible && owner.WindowState != WindowState.Minimized
        && presenter.IsLoaded && presenter.IsVisible
        && playbackPanel.gridInternalPlayerHost.IsVisible && playbackPanel.OverlayVisibility != Visibility.Visible;

    private void OnGeometryChanged(object? sender, EventArgs e) => QueueRefresh();

    private void OnDpiChanged(object sender, DpiChangedEventArgs e) => QueueRefresh();

    private void OnProjectionDpiChanged(object sender, HwndDpiChangedEventArgs e) => QueueRefresh();

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => OnEligibilityChanged(sender, EventArgs.Empty);

    private void OnEligibilityChanged(object? sender, EventArgs e)
    {
        if (CanShow) { QueueRefresh(); }
        else { RemoveProjection(); }
    }

    private void OnPresenterUnloaded(object sender, RoutedEventArgs e) => RemoveProjection();

    private void QueueRefresh()
    {
        if (CanShow && refresh == null)
        {
            // 最大化時の枠マージンと、両方の HWND の DPI による再配置が済んだ位置を読みます。
            refresh = presenter.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateProjection));
        }
    }

    private void UpdateProjection()
    {
        refresh = null;
        if (!CanShow || PresentationSource.FromVisual(owner) is not HwndSource ownerSource)
        {
            RemoveProjection();
            return;
        }

        Size size = presenter.RenderSize;
        Point origin = presenter.PointToScreen(new Point());
        Point end = presenter.PointToScreen(new Point(size.Width, size.Height));
        var bounds = Rect.Intersect(new Rect(origin, end), WindowChromeFrameBounds.GetInnerScreenBounds(chromeFrame));
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            RemoveProjection();
            return;
        }

        int x = (int)bounds.X;
        int y = (int)bounds.Y;
        int width = (int)bounds.Width;
        int height = (int)bounds.Height;
        try
        {
            bool created = projection == null;
            HwndSource source = projection ?? CreateProjection(ownerSource.Handle, x, y, width, height);
            if (!GetWindowRect(source.Handle, out NativeRect current))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            if (created || current.Left != x || current.Top != y || current.Right != x + width || current.Bottom != y + height)
            {
                SetProjectionPosition(ownerSource.Handle, source.Handle, x, y, width, height, created);
            }

            // 描画元の全体を等倍で写し、元の 1 DIP の枠に当たる画素だけを別 HWND の外へ出します。
            Matrix fromDevice = source.CompositionTarget.TransformFromDevice;
            brush.Viewbox = new Rect(buttons.RenderSize);
            brush.Viewport = Rect.Transform(new Rect(new Point(origin.X - x, origin.Y - y), new Point(end.X - x, end.Y - y)), fromDevice);

            // 元ボタンを入力・UIAの経路に残し、通常時は上辺と右辺で WindowChrome のリサイズを優先します。
            presenter.Opacity = 0;
            Thickness resize = WindowChrome.GetWindowChrome(owner).ResizeBorderThickness;
            Rect hitBounds = new(0, resize.Top, Math.Max(0, size.Width - resize.Right), Math.Max(0, size.Height - resize.Top));
            if (owner.WindowState == WindowState.Normal)
            {
                if (presenter.Clip is not RectangleGeometry clip || clip.Rect != hitBounds)
                {
                    presenter.Clip = new RectangleGeometry(hitBounds);
                }
            }
            else
            {
                presenter.Clip = null;
            }
        }
        catch
        {
            RemoveProjection();
            throw;
        }
    }

    private static void SetProjectionPosition(nint ownerHandle, nint handle, int x, int y, int width, int height, bool created)
    {
        nint insertAfter = 0;
        Win32API.SetWindowPosFlags flags = Win32API.SetWindowPosFlags.DoNotActivate | Win32API.SetWindowPosFlags.DoNotChangeOwnerZOrder
            | Win32API.SetWindowPosFlags.IgnoreZOrder;
        if (created)
        {
            flags |= Win32API.SetWindowPosFlags.ShowWindow;
            // 初回だけ所有者の直上へ置き、所有者より手前にある別ウィンドウを覆わないようにします。
            nint aboveOwner = GetWindow(ownerHandle, GwHwndPrev);
            if (aboveOwner != handle)
            {
                flags &= ~Win32API.SetWindowPosFlags.IgnoreZOrder;
                insertAfter = aboveOwner == 0 || (Win32API.GetWindowLong(aboveOwner, GwlExStyle) & WsExTopmost) != 0
                    ? HwndNotTopmost
                    : aboveOwner;
            }
        }
        if (!Win32API.SetWindowPos(handle, insertAfter, x, y, width, height, flags))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    private HwndSource CreateProjection(nint ownerHandle, int x, int y, int width, int height)
    {
        var parameters = new HwndSourceParameters(nameof(PlaybackCaptionOverlay))
        {
            ParentWindow = ownerHandle,
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExTransparent | WsExToolWindow | WsExNoActivate,
            UsesPerPixelTransparency = true,
            TreatAsInputRoot = false,
            AcquireHwndFocusInMenuMode = false
        };
        parameters.SetPosition(x, y);
        parameters.SetSize(width, height);

        var source = new HwndSource(parameters);
        projection = source;
        source.DpiChanged += OnProjectionDpiChanged;
        source.RootVisual = new Border { Background = brush, IsHitTestVisible = false };
        return source;
    }

    private void RemoveProjection()
    {
        refresh?.Abort();
        refresh = null;
        if (projection is not { } source) { return; }

        projection = null;
        source.DpiChanged -= OnProjectionDpiChanged;
        source.Dispose();
        presenter.Clip = null;
        presenter.Opacity = 1;
    }

    private void OnOwnerClosed(object? sender, EventArgs e)
    {
        owner.LocationChanged -= OnGeometryChanged;
        owner.SizeChanged -= OnGeometryChanged;
        owner.StateChanged -= OnEligibilityChanged;
        owner.DpiChanged -= OnDpiChanged;
        owner.Closed -= OnOwnerClosed;
        presenter.Loaded -= OnEligibilityChanged;
        presenter.Unloaded -= OnPresenterUnloaded;
        presenter.IsVisibleChanged -= OnVisibilityChanged;
        presenter.SizeChanged -= OnGeometryChanged;
        playbackPanel.gridInternalPlayerHost.IsVisibleChanged -= OnVisibilityChanged;
        OverlayVisibilityDescriptor.RemoveValueChanged(playbackPanel, OnEligibilityChanged);
        RemoveProjection();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint relation);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
}
