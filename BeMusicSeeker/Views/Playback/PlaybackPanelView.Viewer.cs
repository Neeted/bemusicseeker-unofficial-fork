#nullable enable
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;
using Ribbit.Logging;

namespace BeMusicSeeker.Views;

public partial class PlaybackPanelView
{
    private const double DensityHeight = 32;
    private const string SeekChromeOpacityKey = "App.Canonical.SliderChromeOpacity";
    private const double ControlsHeight = 30;
    private const double MinimumChartHeight = 80;
    private const double ReservedLibraryHeight = 160;

    /// <summary>譜面の配置で一覧に必要な高さを引く前の、メイン画面の利用可能高を受け取ります。</summary>
    public static readonly DependencyProperty ViewerAvailableHeightProperty = DependencyProperty.Register(
        nameof(ViewerAvailableHeight), typeof(double), typeof(PlaybackPanelView),
        new PropertyMetadata(double.PositiveInfinity, ViewerAvailableHeightChanged));

    /// <summary>譜面面の拡大に使える高さを、配置元から指定します。</summary>
    public double ViewerAvailableHeight
    {
        get => (double)GetValue(ViewerAvailableHeightProperty);
        set => SetValue(ViewerAvailableHeightProperty, value);
    }

    private PlaybackViewerPlayback? viewerPlayback;
    private PlaybackSkinMode viewerSkinMode = PlaybackSkinMode.Keys7;
    private PlaybackViewerPreparationResult? viewerResult;
    private PlaybackViewerPreparation? viewerPreparation;
    private bool chartViewerRenderFailed;
    private Window? viewerWindow;
    private bool viewerFrameSubscribed;
    private TimeSpan? viewerFrameTime;

    private static void ViewerAvailableHeightChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is PlaybackPanelView { IsLoaded: true, subscribedPlaybackPanel: { } panel } view
            && view.gridInternalPlayerHost.Visibility == Visibility.Visible)
        {
            view.ApplyViewerPresentation(panel, compact: false, useTransitions: true);
        }
    }

    private void ApplyViewerPresentation(PlaybackPanelViewModel? panel, bool compact, bool useTransitions)
    {
        PlaybackViewerPreferences preferences = panel?.ViewerPreferences ?? PlaybackViewerPreferences.Default;
        PlaybackViewerPlayback? current = panel?.ViewerPlayback;
        // 採用済みの同じ再生から高さと描画を決める。曲間は直前の枠を保ち、編集専用の選択を参照しない。
        if (current is not null)
        {
            // 非対応の再生は描画せず、通知枠の寸法だけを7KEYSから取る。エディターには実配置のまま渡す。
            viewerSkinMode = PlaybackViewerSkins.For(current.Placement.Mode) ?? PlaybackSkinMode.Keys7;
        }

        bool hasInternalChart = panel is { SupportsAbsoluteSeek: true, HasNowPlayingChart: true };
        bool showChart = hasInternalChart && !compact && EffectivePlayerPanelState == PlayerPanelSurface.PlayerSurface;
        bool showBga = showChart && preferences.ShowBga;
        bool showSeekBar = panel is { ShowSeekBar: true };
        bool useDensity = panel is { HasAcceptedViewerSession: true } && preferences.SeekDisplay == PlaybackViewerSeekDisplay.Density;
        if (!showChart) { chartViewerRenderFailed = false; }
        gridInternalPlayerHost.Visibility = showChart ? Visibility.Visible : Visibility.Collapsed;
        viewerLayout.SetArrangement(preferences.BgaAspect == PlaybackViewerBgaAspect.Widescreen ? 16d / 9 : 1,
            preferences.BgaPosition == PlaybackViewerBgaPosition.Left);
        viewerOuterBackground.Opacity = 1 - preferences.OuterBackgroundTransparency / 100;
        viewerBgaSurface.Visibility = showBga ? Visibility.Visible : Visibility.Collapsed;
        if (showSeekBar)
        {
            // 曲長のBindingと操作可否は別経路で届くため、入力を受け付ける前に同じ世代の上限を反映します。
            sliderPlayer.GetBindingExpression(RangeBase.MaximumProperty)?.UpdateTarget();
        }
        // Sliderと密度面を同じ表示更新で切り替え、見えている操作領域を一つに保ちます。
        sliderPlayer.Visibility = showSeekBar ? Visibility.Visible : useDensity ? Visibility.Hidden : Visibility.Collapsed;
        viewerDensitySurface.ShowSpeedLines = preferences.ShowSpeedLines;
        sliderPlayer.IsEnabled = showSeekBar;
        if (!showSeekBar) { UpdatePracticeLoopAdorner(null); }
        if (useDensity != (viewerDensitySurface.Visibility == Visibility.Visible))
        {
            viewerDensitySurface.Visibility = useDensity ? Visibility.Visible : Visibility.Collapsed;
            if (useDensity)
            {
                sliderPlayer.Resources[SeekChromeOpacityKey] = 0d;
            }
            else
            {
                sliderPlayer.Resources.Remove(SeekChromeOpacityKey);
            }
        }

        double densityHeight = useDensity ? DensityHeight : 0;
        sliderPlayer.Height = useDensity ? DensityHeight : double.NaN;
        if (useDensity) { AlignSeekTrack(); }
        else { sliderPlayer.Margin = new Thickness(0, -7, 0, -5); }
        gridBMSPlayerControls.Height = ControlsHeight + densityHeight;
        gridBMSPlayerControls.MaxHeight = gridBMSPlayerControls.Height;
        double height = compact ? CompactPanelHeight : ExpandedPanelHeight;
        if (showChart)
        {
            double available = Math.Max(MinimumChartHeight, ViewerAvailableHeight - ReservedLibraryHeight - ControlsHeight - densityHeight);
            height = Math.Min(preferences.Skins[viewerSkinMode].ViewHeight, available) + ControlsHeight;
        }

        ApplyPlaybackPanelVisualState(compact, height + densityHeight, useTransitions);
        RefreshViewerData(current);
    }

    private bool WantsViewerData => gridInternalPlayerHost.Visibility == Visibility.Visible
        || viewerDensitySurface.Visibility == Visibility.Visible;

    private bool CanRenderViewer => IsLoaded && IsVisible && !isClosingOrClosed
        && viewerWindow?.WindowState != WindowState.Minimized;

    private void RefreshViewerData(PlaybackViewerPlayback? current)
    {
        if (!ReferenceEquals(viewerPlayback, current))
        {
            ClearNativePlayback();
            nativeViewerFailed = false;
            viewerPlayback = current;
            viewerResult = null;
            chartViewerRenderFailed = false;
            viewerDensitySurface.SetPosition(TimeSpan.Zero, TimeSpan.Zero);
        }

        bool needsData = current is not null && WantsViewerData;
        if (viewerPreparation is { } active && (!needsData || !ReferenceEquals(active.Playback, current)))
        {
            active.Cancel();
            viewerResult = null;
        }

        if (current is not null && needsData && viewerPreparation is null && viewerResult is null
            && subscribedPlaybackPanel?.TryStartViewerPreparation(current) is { } preparation)
        {
            viewerPreparation = preparation;
            AdoptViewerDataAsync(preparation).ObserveFault("PlaybackPanel.AdoptViewerData");
        }

        RefreshViewerPlacement();
        bool showDensity = viewerDensitySurface.Visibility == Visibility.Visible && subscribedPlaybackPanel is { ShowSeekBar: true };
        viewerDensitySurface.Data = showDensity
            ? viewerResult?.Chart?.Density : null;
        if (!showDensity)
        {
            viewerDensitySurface.SetPosition(TimeSpan.Zero, TimeSpan.Zero);
        }
        else if (CanRenderViewer && viewerDensitySurface.IsVisible && current is not null)
        {
            viewerDensitySurface.SetPosition(current.GetPosition().Position, current.Duration);
        }
        UpdateViewerNotices();
        UpdateViewerOutput();
    }

    private void RefreshViewerPresentation() =>
        ApplyViewerPresentation(subscribedPlaybackPanel, EffectivePlayerPanelState == PlayerPanelSurface.CompactImage, useTransitions: true);

    private void RefreshViewerPlacement()
    {
        PlaybackChartViewerPlacement? placement = viewerPlayback?.Placement;
        // 次回用の譜面解釈ではなく、今の音声が採用した譜面と時計で選択可否を決める。
        // 索引がまだなくても決まり、画像・小型表示中に準備を始める必要はない。
        bool canChooseDrawStyle = viewerPlayback is null || (viewerPlayback.Chart.Bms is { Lr2Clock: null }
            && placement is { Mode: not PlaybackLaneMode.Unsupported });
        viewerSettingsEditor.SetPlayback(viewerPlayback, placement, canChooseDrawStyle);

        bool visible = gridInternalPlayerHost.Visibility == Visibility.Visible;
        PlaybackChartViewerData? data = visible ? viewerResult?.Chart : null;
        PlaybackChartViewerSettings settings = subscribedPlaybackPanel?.ViewerPreferences.Resolve(viewerSkinMode) ?? PlaybackChartViewerSettings.Default;
        if (!canChooseDrawStyle) { settings = settings with { DrawStyle = PlaybackChartViewerDrawStyle.Standard }; }
        viewerDensitySurface.DrawStyle = settings.DrawStyle;
        bool betweenSongs = visible && placement is null && subscribedPlaybackPanel is { HasAcceptedViewerSession: true };
        try { chartViewerSurface.SetPresentation(data, settings, visible ? placement : null, betweenSongs); }
        catch (Exception failure)
        {
            chartViewerSurface.SetPresentation(null, settings, null);
            ChartViewerRenderFailed(failure);
        }
        RequestNativeViewerScene();
    }

    private void UpdateViewerNotices()
    {
        bool showChart = gridInternalPlayerHost.Visibility == Visibility.Visible;
        bool preparationFailed = viewerResult is { ChartReady: true, Chart: null };
        bool chartFailed = preparationFailed || chartViewerRenderFailed || nativeViewerFailed;
        chartViewerSurface.Visibility = chartFailed ? Visibility.Hidden : Visibility.Visible;
        viewerUnsupportedNotice.Visibility = showChart && !chartFailed && viewerResult?.Chart is { IsSupported: false }
            ? Visibility.Visible : Visibility.Collapsed;
        viewerFailureNotice.Visibility = showChart && chartFailed ? Visibility.Visible : Visibility.Collapsed;
        viewerDensityFailureNotice.Visibility = viewerDensitySurface.Visibility == Visibility.Visible && subscribedPlaybackPanel is { ShowSeekBar: true }
            && (preparationFailed || viewerDensitySurface.BarsRenderFailed) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChartViewerRenderFailed(Exception failure)
    {
        if (chartViewerRenderFailed) { return; }
        chartViewerRenderFailed = true;
        ReportViewerFailure(failure, "chart");
        UpdateViewerNotices();
        RequestNativeViewerScene();
    }

    private void DensityViewerRenderFailed(Exception failure)
    {
        ReportViewerFailure(failure, "density");
        UpdateViewerNotices();
    }

    private static void ReportViewerFailure(Exception failure, string stage)
    {
        try { NLogWrapper.FileLogger?.Warn(failure, "playback_viewer failed stage=" + stage); }
        catch (Exception) { }
    }

    private async Task AdoptViewerDataAsync(PlaybackViewerPreparation preparation)
    {
        try
        {
            PlaybackViewerPreparationResult first = await preparation.First.ConfigureAwait(false);
            if (!preparation.Work.IsCompleted && !preparation.Cancelled)
            {
                await Dispatcher.InvokeAsync(() => Adopt(first, false), DispatcherPriority.DataBind);
            }
            PlaybackViewerPreparationResult? result = await preparation.Work.ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => Adopt(result, true), DispatcherPriority.DataBind);

            void Adopt(PlaybackViewerPreparationResult? result, bool completed)
            {
                if (completed) { viewerPreparation = null; }
                // 取消中の処理が実際に終わってから、その時点の曲に必要な作業を始めます。
                if (result is not null && !preparation.Cancelled
                    && WantsViewerData && ReferenceEquals(preparation.Playback, subscribedPlaybackPanel?.ViewerPlayback)
                    && ReferenceEquals(preparation.Playback, viewerPlayback))
                {
                    viewerResult = result;
                }
                if (ReferenceEquals(viewerPlayback, subscribedPlaybackPanel?.ViewerPlayback))
                {
                    RefreshViewerData(viewerPlayback);
                }
                else
                {
                    RefreshViewerPresentation();
                }
            }
        }
        catch (OperationCanceledException) when (Dispatcher.HasShutdownStarted)
        {
            // Dispatcherの終了時は、既に資源を回収した結果の配送だけが省略されます。
        }
    }

    private void SetViewerWindow(Window? window)
    {
        if (!ReferenceEquals(viewerWindow, window))
        {
            viewerWindow?.StateChanged -= ViewerWindowStateChanged;
            viewerWindow = window;
            viewerWindow?.StateChanged += ViewerWindowStateChanged;
        }
        UpdateViewerOutput();
    }

    private void ViewerWindowStateChanged(object? sender, EventArgs e) => UpdateViewerOutput();

    private void ViewerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateViewerOutput();

    private void DensityViewerVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateViewerFrameSubscription();

    private void UpdateViewerOutput()
    {
        UpdateNativeViewerVisibility();
        UpdateViewerFrameSubscription();
    }

    private void UpdateViewerFrameSubscription()
    {
        bool needed = CanRenderViewer && viewerPlayback is not null && viewerDensitySurface.IsVisible
            && subscribedPlaybackPanel is { ShowSeekBar: true };
        if (viewerFrameSubscribed == needed) { return; }
        viewerFrameSubscribed = needed;
        viewerFrameTime = null;
        if (needed) { CompositionTarget.Rendering += RenderViewerFrame; }
        else { CompositionTarget.Rendering -= RenderViewerFrame; }
    }

    private void RenderViewerFrame(object? sender, EventArgs e)
    {
        if (!viewerFrameSubscribed || e is not RenderingEventArgs frame || viewerFrameTime == frame.RenderingTime)
        {
            return;
        }
        viewerFrameTime = frame.RenderingTime;

        PlaybackPanelViewModel? panel = subscribedPlaybackPanel;
        PlaybackViewerPlayback? current = panel?.ViewerPlayback;
        if (!ReferenceEquals(current, viewerPlayback))
        {
            // 新しい高さ・配置・密度位置を同時に反映する。ここでもう一度時計を読まない。
            RefreshViewerPresentation();
            return;
        }
        if (current is null) { return; }

        if (viewerDensitySurface.IsVisible && panel is { ShowSeekBar: true })
        {
            viewerDensitySurface.SetPosition(current.GetPosition().Position, current.Duration);
        }
    }

    private void SeekBarLayoutUpdated(object? sender, EventArgs e)
    {
        if (viewerDensitySurface.Visibility == Visibility.Visible) { AlignSeekTrack(); }
    }

    private void AlignSeekTrack()
    {
        if (sliderPlayer.Template?.FindName("PART_Track", sliderPlayer) is not Track { Thumb: { } thumb }) { return; }

        // WPFの操作範囲はThumbの中心間です。入力用のThumbを保って上下限だけを密度面の端に合わせます。
        double halfThumb = thumb.ActualWidth / 2;
        var margin = new Thickness(-halfThumb, 0, -halfThumb, 0);
        if (sliderPlayer.Margin != margin)
        {
            sliderPlayer.Margin = margin;
            practiceLoopAdorner?.InvalidateVisual();
        }
    }
}
