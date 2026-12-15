#nullable enable
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

public partial class PlaybackPanelView
{
    private static readonly DependencyPropertyDescriptor BackgroundSourceProperty =
        DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image));

    private ViewerLayerCache viewerBackground;
    private ViewerLayerCache viewerInfo;
    private ViewerLayerCache viewerNotice;
    private PlaybackViewerScene? nativeViewerScene;
    private DispatcherOperation? nativeViewerUpdate;
    private Task? nativeViewerClose;
    private BlurEffect? subscribedViewerBlurEffect;
    private Action<Exception>? nativeChartFailed;
    private bool nativeViewerFailed;
    private bool nativeViewerNeedsLayout;
    private PlaybackPanelViewModel.BgaDisplay? viewerBgaDisplay;
    private Func<PlaybackClockFrame, PlaybackBgaFrames>? readViewerBga;

    /// <summary>現在のシーンの提示成功時に、採用した時計と提示時刻を描画スレッドから通知します。</summary>
    internal event Action<PlaybackViewerScene, PlaybackClockFrame, PlaybackViewerFrameTiming>? ViewerFramePresented;

    /// <summary>現在表示中の大型面の実バッファを、提示成功時に取得します。非表示の面では失敗を返します。</summary>
    internal Task<BitmapSource> CaptureViewerFrameAsync()
    {
        Dispatcher.VerifyAccess();
        if (CanShowNativeViewer && !nativeViewerFailed
            && gridInternalPlayerHost.IsArrangeValid && viewerLayout.IsArrangeValid)
        {
            UpdateNativeViewerScene();
            return viewerHwndHost.CaptureAsync();
        }
        return Task.FromException<BitmapSource>(new InvalidOperationException("再生面を提示していません。"));
    }

    /// <summary>
    /// 現在の接続で大型再生面の受付を閉じ、切離し済みの処理を含む描画資源の回収を待てるようにします。
    /// 次回Loadedまでは再始動せず、同じ接続の再要求には同じ終端を返します。
    /// </summary>
    internal Task CloseNativeViewerAsync()
    {
        Dispatcher.VerifyAccess();
        if (nativeViewerClose is { } closing) { return closing; }
        HideNativeViewer();
        return nativeViewerClose = viewerHwndHost.DisconnectAsync();
    }

    /// <summary>移動先のDPIでWPFの固定層を採り直し、子ウィンドウに渡します。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RequestNativeViewerScene();
    }

    private bool CanKeepNativeViewer => nativeViewerClose is null && CanRenderViewer
        && gridInternalPlayerHost is { IsVisible: true }
        && OverlayVisibility != Visibility.Visible
        && subscribedPlaybackPanel is { HasAcceptedViewerSession: true };

    private bool CanShowNativeViewer => CanKeepNativeViewer
        && ReferenceEquals(viewerPlayback, subscribedPlaybackPanel?.ViewerPlayback);

    private void InitializeNativeViewer()
    {
        gridInternalPlayerHost.IsVisibleChanged += ViewerHostVisibilityChanged;
        gridInternalPlayerHost.SizeChanged += ViewerVisualChanged;
        gridBMSPlayerImage.SizeChanged += ViewerVisualChanged;
        viewerInfoText.SizeChanged += ViewerVisualChanged;
        viewerLayout.BoundsChanged += RequestNativeViewerScene;
        viewerBgaSurface.IsVisibleChanged += ViewerBgaVisibilityChanged;
        viewerInfoText.IsVisibleChanged += ViewerLayerVisibilityChanged;
        sliderPlayer.IsKeyboardFocusedChanged += SeekKeyboardFocusChanged;
        viewerHwndHost.Failed += NativeViewerPresenterFailed;
        viewerHwndHost.Presented += (scene, clock, timing) => ViewerFramePresented?.Invoke(scene, clock, timing);
    }

    private void ConnectNativeViewer()
    {
        if (subscribedViewerBlurEffect is not null) { return; }
        BlurEffect blurEffect = GetPlayerImageBlurEffect();
        blurEffect.Changed += ViewerVisualChanged;
        subscribedViewerBlurEffect = blurEffect;
        nativeViewerClose = null;
        gridInternalPlayerHost.LayoutUpdated += ViewerLayoutUpdated;
        BackgroundSourceProperty.AddValueChanged(gridBMSPlayerImage, ViewerVisualChanged);
    }

    private void DisconnectNativeViewer()
    {
        if (subscribedViewerBlurEffect is { } blurEffect)
        {
            subscribedViewerBlurEffect = null;
            blurEffect.Changed -= ViewerVisualChanged;
            gridInternalPlayerHost.LayoutUpdated -= ViewerLayoutUpdated;
            BackgroundSourceProperty.RemoveValueChanged(gridBMSPlayerImage, ViewerVisualChanged);
        }
        CloseNativeViewerAsync().ObserveFault("PlaybackViewer.Disconnect");
        ResetNativeViewer();
        viewerBackground = default;
        viewerInfo = default;
        viewerNotice = default;
    }

    private static void ViewerOverlayVisibilityChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is PlaybackPanelView { IsLoaded: true } view) { view.UpdateNativeViewerVisibility(); }
    }

    private void ViewerHostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateNativeViewerVisibility();

    private void ViewerBgaVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!viewerBgaSurface.IsVisible) { ClearViewerBga(); }
        RequestNativeViewerScene();
    }

    private void ViewerLayoutUpdated(object? sender, EventArgs e)
    {
        if (nativeViewerNeedsLayout) { RequestNativeViewerScene(); }
        RequestNativeSeekOverlay();
    }

    private void ViewerVisualChanged(object? sender, EventArgs e) => RequestNativeViewerScene();

    private void ViewerLayerBindingUpdated(object sender, DataTransferEventArgs e) => RequestNativeViewerScene();

    private void ViewerLayerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RequestNativeViewerScene();

    private void UpdateNativeViewerVisibility()
    {
        if (CanKeepNativeViewer)
        {
            RequestNativeViewerScene();
        }
        else
        {
            ResetNativeViewer();
        }
    }

    private void ResetNativeViewer()
    {
        HideNativeViewer();
        if (!nativeViewerFailed) { return; }
        nativeViewerFailed = false;
        UpdateViewerNotices();
    }

    private void HideNativeViewer()
    {
        nativeViewerUpdate?.Abort();
        nativeViewerUpdate = null;
        nativeViewerNeedsLayout = false;
        ClearNativePlayback();
        if (nativeViewerScene is not null)
        {
            nativeViewerScene = null;
            viewerHwndHost.SetScene(null);
        }
    }

    // 曲替えでは子面を隠さず、同じスワップチェーンで準備中の黒枠へ移る。
    private void ClearNativePlayback()
    {
        nativeSeekUpdate?.Abort();
        nativeSeekUpdate = null;
        nativeSeekOverlay = null;
        seekAdornerLayer = null;
        ObserveSeekTime(null);
        capturedSeekState = null;
        nativeChartFailed = null;
        ClearViewerBga();
    }

    private void ClearViewerBga()
    {
        viewerBgaDisplay?.Close();
        viewerBgaDisplay = null;
        readViewerBga = null;
    }

    private void RequestNativeViewerScene()
    {
        if (!CanShowNativeViewer || nativeViewerFailed || nativeViewerUpdate is not null) { return; }
        // Binding・Layout・実HWNDの配置を反映した同じ状態から各層を取得します。
        nativeViewerUpdate = Dispatcher.InvokeAsync(() =>
        {
            nativeViewerUpdate = null;
            if (CanShowNativeViewer && !nativeViewerFailed) { UpdateNativeViewerScene(); }
        }, DispatcherPriority.Loaded);
    }

    private void UpdateNativeViewerScene()
    {
        PlaybackViewerPlayback? playback = viewerPlayback;
        if (subscribedPlaybackPanel is not { } panel) { return; }
        TextBlock noticeElement = viewerFailureNotice.IsVisible ? viewerFailureNotice : viewerUnsupportedNotice;
        double backgroundOpacity = 1 - viewerOuterBackground.Opacity;
        ImageSource? backgroundSource = backgroundOpacity > 0 ? gridBMSPlayerImage.Source : null;
        nativeViewerNeedsLayout = !IsViewerLayoutReady(gridInternalPlayerHost) || !IsViewerLayoutReady(viewerLayout)
            || (backgroundSource is not null && !IsViewerLayoutReady(gridBMSPlayerImage))
            || (viewerInfoText.IsVisible && !IsViewerLayoutReady(viewerInfoText))
            || (noticeElement.IsVisible && !IsViewerLayoutReady(noticeElement));
        if (nativeViewerNeedsLayout) { return; }

        Size size = gridInternalPlayerHost.RenderSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            HideNativeViewer();
            return;
        }

        try
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(gridInternalPlayerHost);
            var viewport = new Rect(size);
            Rect chartBounds = ViewerBounds(viewerChartFrame);
            Rect bgaBounds = viewerBgaSurface.IsVisible ? ViewerBounds(viewerBgaSurface) : Rect.Empty;
            if (playback is not null && bgaBounds.Width > 0 && bgaBounds.Height > 0 && viewerResult?.Bga is { HasEvents: true } timeline)
            {
                if (viewerBgaDisplay is null)
                {
                    viewerBgaDisplay = panel.OpenBgaDisplay(playback, timeline);
                    if (viewerBgaDisplay is { } display) { readViewerBga = display.ReadFrames; }
                }
            }
            else
            {
                ClearViewerBga();
            }

            PlaybackViewerLayer background = backgroundSource is { } source
                ? viewerBackground.Get(gridBMSPlayerImage, source, ViewerBounds(gridBMSPlayerImage), viewport, dpi,
                    GetPlayerImageBlurEffect().Radius, coverViewport: true)
                : default;
            // 自然終了後の次候補照合中は、WPFの曲長と再生情報がまだ前曲を指すことがあります。
            PlaybackViewerLayer info = playback is not null && viewerInfoText.IsVisible
                ? viewerInfo.Get(viewerInfoText, viewerInfoText.Text, ViewerBounds(viewerInfoText), viewport, dpi)
                : default;
            PlaybackViewerLayer notice = noticeElement.IsVisible
                ? viewerNotice.Get(noticeElement, noticeElement.Text, ViewerBounds(noticeElement),
                    Rect.Intersect(chartBounds, viewport), dpi)
                : default;

            if (playback is not null)
            {
                nativeChartFailed ??= CreateNativeChartFailureHandler(playback);
                nativeSeekOverlay ??= new PlaybackViewerSeekOverlay();
                UpdateNativeSeekOverlay(nativeSeekOverlay);
            }
            PlaybackChartViewerData? data = chartViewerRenderFailed ? null : chartViewerSurface.Data;
            var next = new PlaybackViewerScene(size, dpi, chartBounds, bgaBounds, background, backgroundOpacity, info,
                notice, playback, data, chartViewerSurface.Settings, data is not null ? chartViewerSurface.Placement : null,
                chartViewerSurface.GreatLabel, chartViewerSurface.CoolLabel, readViewerBga, nativeChartFailed, nativeSeekOverlay);
            if (ReferenceEquals(playback, panel.ViewerPlayback) && nativeViewerScene != next)
            {
                nativeViewerScene = next;
                viewerHwndHost.SetScene(next);
            }
        }
        catch (Exception failure)
        {
            NativeViewerFailed(failure);
        }
    }

    private static bool IsViewerLayoutReady(UIElement element) => element.IsMeasureValid && element.IsArrangeValid;

    private Rect ViewerBounds(FrameworkElement element) =>
        element.TransformToVisual(gridInternalPlayerHost).TransformBounds(new Rect(element.RenderSize));

    private Action<Exception> CreateNativeChartFailureHandler(PlaybackViewerPlayback playback)
    {
        return Report;

        void Report(Exception failure)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (CanShowNativeViewer && ReferenceEquals(playback, viewerPlayback)
                    && nativeChartFailed == (Action<Exception>)Report)
                {
                    ChartViewerRenderFailed(failure);
                }
            }, DispatcherPriority.Normal);
        }
    }

    private void NativeViewerPresenterFailed(PlaybackViewerScene scene, Exception failure)
    {
        if (CanShowNativeViewer && ReferenceEquals(scene.Playback, viewerPlayback)
            && ReferenceEquals(scene.ChartFailed, nativeChartFailed))
        {
            NativeViewerFailed(failure);
        }
    }

    private void NativeViewerFailed(Exception failure)
    {
        nativeViewerFailed = true;
        HideNativeViewer();
        ReportViewerFailure(failure, "native");
        UpdateViewerNotices();
    }

    private struct ViewerLayerCache
    {
        private LayerState state;
        private PlaybackViewerLayer layer;

        /// <summary>WPFで確定した表示を切り出し、描画側へ渡せる凍結画像として再利用します。</summary>
        internal PlaybackViewerLayer Get(FrameworkElement visual, object content, Rect visualBounds, Rect viewport,
            DpiScale dpi, double blurRadius = 0, bool coverViewport = false)
        {
            Rect bounds = coverViewport ? viewport : Rect.Intersect(visualBounds, viewport);
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) { return default; }
            var next = new LayerState(visual, content, visualBounds, bounds, dpi, blurRadius);
            if (next == state) { return layer; }

            Rect aligned = AlignViewerPixels(bounds, dpi, out int width, out int height);
            DrawingGroup? contentDrawing = VisualTreeHelper.GetDrawing(visual);
            if (contentDrawing is null) { return default; }
            // WPFの描画命令は要素内の座標です。クリップと効果も含めて、採取領域の原点へ揃えます。
            var drawing = new DrawingVisual
            {
                Offset = new Vector(visualBounds.X - aligned.X, visualBounds.Y - aligned.Y),
                Clip = VisualTreeHelper.GetClip(visual),
                Effect = visual.Effect,
                Opacity = visual.Opacity,
            };
            using (DrawingContext context = drawing.RenderOpen())
            {
                context.DrawDrawing(contentDrawing);
            }
            var image = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            image.Render(drawing);
            image.Freeze();
            layer = new PlaybackViewerLayer(image, aligned);
            state = next;
            return layer;
        }

        private readonly record struct LayerState(FrameworkElement Visual, object Content, Rect VisualBounds,
            Rect Bounds, DpiScale Dpi, double BlurRadius);
    }

    private static Rect AlignViewerPixels(Rect bounds, DpiScale dpi, out int width, out int height)
    {
        int left = (int)Math.Floor(bounds.Left * dpi.DpiScaleX);
        int top = (int)Math.Floor(bounds.Top * dpi.DpiScaleY);
        width = (int)Math.Ceiling(bounds.Right * dpi.DpiScaleX) - left;
        height = (int)Math.Ceiling(bounds.Bottom * dpi.DpiScaleY) - top;
        return new Rect(left / dpi.DpiScaleX, top / dpi.DpiScaleY, width / dpi.DpiScaleX, height / dpi.DpiScaleY);
    }
}
