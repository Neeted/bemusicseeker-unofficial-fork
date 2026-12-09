using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.ViewModels;
using Ribbit.Logging;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Views;

public partial class PlaybackPanelView : UserControl
{
    private const double CompactPanelHeight = 110d;
    private const double ExpandedPanelHeight = 286d;
    private static readonly bool SupportsUbmplaySurface =
        !Environment.OSVersion.IsLaterOrEqual(OperatingSystemExt.WindowsProductName.WindowsServer2012);
    public static readonly DependencyProperty OverlayVisibilityProperty = DependencyProperty.Register(nameof(OverlayVisibility), typeof(Visibility), typeof(PlaybackPanelView), new PropertyMetadata(Visibility.Collapsed));
    public static readonly DependencyProperty EffectivePlayerPanelStateProperty = DependencyProperty.Register(nameof(EffectivePlayerPanelState), typeof(PlayerPanelState), typeof(PlaybackPanelView), new PropertyMetadata(PlayerPanelState.TITLE_LARGE));
    public static readonly DependencyProperty SettingsCommandProperty = DependencyProperty.Register(nameof(SettingsCommand), typeof(ICommand), typeof(PlaybackPanelView), new PropertyMetadata(null));
    private readonly PlaybackPreviousButtonGesture previousButtonGesture = new();
    private readonly Func<Dispatcher, IPreviousButtonTimer> createPreviousButtonTimer;
    private IPreviousButtonTimer gridBMSPlayerControlsPreviousButtonClickTimer;
    /// <summary>シークのドラッグの開始を伝えた再生パネル。ドラッグ中だけ保持します。</summary>
    private PlaybackPanelViewModel seekDragPlaybackPanel;
    private PlaybackPanelViewModel subscribedPlaybackPanel;
    private PropertyChangedEventHandler subscribedPropertyChangedHandler;
    private EventHandler subscribedPlaybackStartingHandler;
    private EventHandler subscribedPlaybackStartedHandler;
    private Storyboard activePanelStateTransition;
    private bool? appliedCompactPanelState;
    private double appliedPanelHeight;
    private long playbackPanelSubscriptionVersion;
    private BitmapSource externalPanelImage;
    private bool isClosingOrClosed;

    /// <summary>同じUI Dispatcher上の500msタイマーで前曲ボタンを判定するパネルを作成します。</summary>
    public PlaybackPanelView() : this(dispatcher => new PreviousButtonDispatcherTimer(dispatcher))
    {
    }

    /// <summary>前曲ボタンの時計だけを差し替え、接続期間ごとの停止・購読解除を検証できるパネルを作成します。</summary>
    /// <param name="createPreviousButtonTimer">ViewのDispatcherを受け取り、停止状態の新しいタイマーを返すファクトリー。</param>
    internal PlaybackPanelView(Func<Dispatcher, IPreviousButtonTimer> createPreviousButtonTimer)
    {
        this.createPreviousButtonTimer = createPreviousButtonTimer ?? throw new ArgumentNullException(nameof(createPreviousButtonTimer));
        InitializeComponent();
        chartViewerSurface.RenderFailed += ChartViewerRenderFailed;
        viewerDensitySurface.RenderFailed += DensityViewerRenderFailed;
        viewerBgaSurface.IsVisibleChanged += ViewerBgaVisibilityChanged;
        DataContextChanged += PlaybackPanelDataContextChanged;
        Loaded += PlaybackPanelLoaded;
        Unloaded += PlaybackPanelUnloaded;
        IsVisibleChanged += ViewerVisibilityChanged;
    }

    private void PlayerSettingsButtonClicked(object sender, RoutedEventArgs e)
    {
        if (playerSettingsPopup.IsOpen)
        {
            playerSettingsPopup.IsOpen = false;
            return;
        }

        // 開くときにだけ接続し、未使用の設定コマンドを画面表示だけで生成しない。
        playerSettingsPopup.DataContext = DataContext;
        playerSettingsPopup.IsOpen = true;
    }

    private void PlayerSettingsButtonIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && playerSettingsPopup != null)
        {
            playerSettingsPopup.IsOpen = false;
        }
    }

    private void PlayerSettingsPopupOpened(object sender, EventArgs e)
    {
        // HWND の破棄を待つ間に開き直した場合も、購読は一つに保つ。
        InputManager.Current.PreProcessInput -= PlayerSettingsPopupPreProcessInput;
        InputManager.Current.PreProcessInput += PlayerSettingsPopupPreProcessInput;
        playerSettingsScroll.LayoutUpdated -= FitSkinSettingsHeight;
        playerSettingsScroll.LayoutUpdated += FitSkinSettingsHeight;
        viewerSettingsEditor.SkinSettingsItems.MouseWheel -= PlayerSettingsSkinMouseWheel;
        viewerSettingsEditor.SkinSettingsItems.MouseWheel += PlayerSettingsSkinMouseWheel;
        playerSettingsScroll.ScrollToTop();
        playerSettingsScroll.ScrollToLeftEnd();
        viewerSettingsEditor.SkinSettingsScroll.ScrollToTop();
        playerSettingsContent.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void PlayerSettingsPopupClosed(object sender, EventArgs e)
    {
        InputManager.Current.PreProcessInput -= PlayerSettingsPopupPreProcessInput;
        playerSettingsScroll.LayoutUpdated -= FitSkinSettingsHeight;
        viewerSettingsEditor.SkinSettingsItems.MouseWheel -= PlayerSettingsSkinMouseWheel;
        CompletePlayerVolumeInput(playerVolumeSlider);
        playerSettingsPopup.DataContext = null;
    }

    private void FitSkinSettingsHeight(object sender, EventArgs e)
    {
        ScrollViewer skin = viewerSettingsEditor.SkinSettingsScroll;
        if (!skin.IsVisible)
        {
            return;
        }

        Thickness border = playerSettingsContent.BorderThickness;
        Thickness padding = playerSettingsContent.Padding;
        double height = playerSettingsContent.MaxHeight - border.Top - border.Bottom - padding.Top - padding.Bottom
            - playerSettingsScroll.Padding.Bottom;
        double fixedHeight = playerSettingsCommon.DesiredSize.Height
            + viewerSettingsEditor.ViewerSettingsFields.DesiredSize.Height
            + viewerSettingsEditor.ResetViewer.DesiredSize.Height;
        // 一項目を表示する高さを残し、それでも収まらない場合は外側のスクロールで到達できるようにします。
        skin.MaxHeight = Math.Clamp(height - fixedHeight, 32d, 230d);
    }

    private void PlayerSettingsSkinMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ScrollViewer skin = viewerSettingsEditor.SkinSettingsScroll;
        if (playerSettingsScroll.ScrollableHeight <= 0
            || (e.Delta < 0 ? skin.VerticalOffset < skin.ScrollableHeight : skin.VerticalOffset > 0))
        {
            return;
        }

        // WPFの内側のScrollViewerは端でもホイールを消費するため、外側で同じスクロール入力を処理します。
        e.Handled = true;
        playerSettingsScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = Mouse.MouseWheelEvent,
        });
    }

    private void PlayerSettingsPopupPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (!playerSettingsPopup.IsOpen
            || e.StagingItem.Input is not MouseButtonEventArgs { ChangedButton: MouseButton.Left } mouse
            || mouse.RoutedEvent != Mouse.PreviewMouseDownEvent
            || playerSettingsContent.IsMouseOver
            || !playerSettingsButton.IsVisible
            || playerSettingsButton.InputHitTest(mouse.GetPosition(playerSettingsButton)) == null)
        {
            return;
        }

        // Popup の捕捉が解除される前に再生設定ボタンへの押下を消費し、同じ入力で開き直すのを防ぐ。
        e.Cancel();
        playerSettingsPopup.IsOpen = false;
        playerSettingsButton.Focus();
    }

    private void PlayerSettingsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && playerSettingsPopup.IsOpen)
        {
            e.Handled = true;
            playerSettingsPopup.IsOpen = false;
            playerSettingsButton.Focus();
        }
    }

    private void PlayerVolumeDragCompleted(object sender, DragCompletedEventArgs e) => CompletePlayerVolumeInput(sender);
    private void PlayerVolumeMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => CompletePlayerVolumeInput(sender);
    private void PlayerVolumeLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CompletePlayerVolumeInput(sender);
    private void PlayerVolumeUnloaded(object sender, RoutedEventArgs e) => CompletePlayerVolumeInput(sender);

    private void PlayerVolumeKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        { CompletePlayerVolumeInput(sender); }
    }

    private static void CompletePlayerVolumeInput(object sender)
    {
        if (sender is Slider { DataContext: PlaybackPanelViewModel panel } slider)
        {
            slider.GetBindingExpression(Slider.ValueProperty)?.UpdateSource();
            panel.CompleteVolumeAdjustment();
            slider.GetBindingExpression(Slider.ValueProperty)?.UpdateTarget();
        }
    }

    public event RoutedEventHandler PlaybackStarting;
    public event RoutedEventHandler PlaybackStarted;
    public Visibility OverlayVisibility { get => (Visibility)GetValue(OverlayVisibilityProperty); set => SetValue(OverlayVisibilityProperty, value); }
    public PlayerPanelState EffectivePlayerPanelState { get => (PlayerPanelState)GetValue(EffectivePlayerPanelStateProperty); private set => SetValue(EffectivePlayerPanelStateProperty, value); }
    public ICommand SettingsCommand { get => (ICommand)GetValue(SettingsCommandProperty); set => SetValue(SettingsCommandProperty, value); }
    /// <summary>WPFへの接続時に生成される外部プレーヤーの親HWNDを返します。未接続時はゼロです。</summary>
    public IntPtr PlayerHostHandle => externalPlayerHost.Handle;

    /// <summary>外部プレーヤーの終了後、最終ウィンドウ終了時にUIスレッド上でホストを解放します。</summary>
    internal void DisposePlayerHost()
    {
        Dispatcher.VerifyAccess();
        externalPlayerHost.Dispose();
    }
    private PlaybackPanelViewModel PlaybackPanel => DataContext as PlaybackPanelViewModel ?? throw new InvalidOperationException("Playback panel DataContext is unavailable.");

    private void ApplyPanelImage()
    {
        // DataContextの契約違反は、任意画像の不足へ変換しません。
        PlaybackPanelViewModel playbackPanel = PlaybackPanel;
        if (playbackPanel.UseExternalPanelImage)
        {
            externalPanelImage ??= ReadOptionalArtwork(playbackPanel.StagefilePath, "external_panel");
            if (externalPanelImage != null)
            {
                gridBMSPlayerImage.Source = externalPanelImage;
                return;
            }
        }
        gridBMSPlayerImage.SetResourceReference(Image.SourceProperty, "Playback.DefaultImage");
    }

    private void ResetPanelImage() => externalPanelImage = null;

    private void PlaybackPanelLoaded(object sender, RoutedEventArgs e)
    {
        isClosingOrClosed = false;
        SetViewerWindow(Window.GetWindow(this));
        previousButtonGesture.Activate();
        ApplyPlaybackPanelDataContext(DataContext);
    }

    private void PlaybackPanelUnloaded(object sender, RoutedEventArgs e)
    {
        isClosingOrClosed = true;
        SetViewerWindow(null);
        playerSettingsPopup.IsOpen = false;
        EndSeekDrag();
        CancelPreviousButtonGesture();
        bool compact = subscribedPlaybackPanel?.PlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL) ?? false;
        SubscribePlaybackPanel(null);
        UpdatePracticeLoopAdorner(null);
        ApplyViewerPresentation(null, compact, useTransitions: false);
    }

    private void PlaybackPanelDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Popup は閉じるまで操作を始めた DataContext を保持し、その音量を確定する。
        playerSettingsPopup.IsOpen = false;
        // 終了は、替わった後のDataContextではなく、ドラッグの開始を伝えた再生パネルへ送ります。
        EndSeekDrag();
        if (IsLoaded)
        {
            CancelPreviousButtonGesture();
            previousButtonGesture.Activate();
            ApplyPlaybackPanelDataContext(e.NewValue);
        }
    }

    private void ApplyPlaybackPanelDataContext(object dataContext)
    {
        if (dataContext != null && dataContext is not PlaybackPanelViewModel)
        {
            throw new InvalidOperationException("Playback panel DataContext must be PlaybackPanelViewModel.");
        }
        var playbackPanel = dataContext as PlaybackPanelViewModel;
        SubscribePlaybackPanel(playbackPanel);
        UpdatePracticeLoopAdorner(playbackPanel);
        ApplyPlaybackPanelState(
            playbackPanel,
            playbackPanel?.PlayerPanelState ?? PlayerPanelState.TITLE_LARGE,
            useTransitions: false);
        ResetPanelImage();
        ApplyEmptyArtwork(showDefaultImage: dataContext != null);
        if (playbackPanel?.DisplayedChart != null)
        {
            RefreshArtwork(playbackPanel.DisplayedChart);
        }
    }

    private void SubscribePlaybackPanel(PlaybackPanelViewModel playbackPanel)
    {
        if (ReferenceEquals(subscribedPlaybackPanel, playbackPanel))
        {
            return;
        }
        if (subscribedPlaybackPanel != null)
        {
            ClearViewerBga();
            subscribedPlaybackPanel.PropertyChanged -= subscribedPropertyChangedHandler;
            subscribedPlaybackPanel.PlaybackStarting -= subscribedPlaybackStartingHandler;
            subscribedPlaybackPanel.PlaybackStarted -= subscribedPlaybackStartedHandler;
        }
        playbackPanelSubscriptionVersion++;
        subscribedPlaybackPanel = playbackPanel;
        subscribedPropertyChangedHandler = null;
        subscribedPlaybackStartingHandler = null;
        subscribedPlaybackStartedHandler = null;
        appliedCompactPanelState = null;
        if (subscribedPlaybackPanel != null)
        {
            long subscriptionVersion = playbackPanelSubscriptionVersion;
            subscribedPropertyChangedHandler = (sender, e) => PlaybackPanelPropertyChanged(
                playbackPanel,
                subscriptionVersion,
                sender,
                e);
            subscribedPlaybackStartingHandler = (sender, e) => PlaybackPanelPlaybackStarting(
                playbackPanel,
                subscriptionVersion,
                sender,
                e);
            subscribedPlaybackStartedHandler = (sender, e) => PlaybackPanelPlaybackStarted(
                playbackPanel,
                subscriptionVersion,
                sender,
                e);
            subscribedPlaybackPanel.PropertyChanged += subscribedPropertyChangedHandler;
            subscribedPlaybackPanel.PlaybackStarting += subscribedPlaybackStartingHandler;
            subscribedPlaybackPanel.PlaybackStarted += subscribedPlaybackStartedHandler;
        }
    }

    private void PlaybackPanelPlaybackStarting(
        PlaybackPanelViewModel expectedPanel,
        long subscriptionVersion,
        object sender,
        EventArgs e)
    {
        if (IsCurrentPlaybackPanelSubscription(expectedPanel, subscriptionVersion, sender))
        {
            PlaybackStarting?.Invoke(this, new RoutedEventArgs());
        }
    }

    private void PlaybackPanelPlaybackStarted(
        PlaybackPanelViewModel expectedPanel,
        long subscriptionVersion,
        object sender,
        EventArgs e)
    {
        if (IsCurrentPlaybackPanelSubscription(expectedPanel, subscriptionVersion, sender))
        {
            PlaybackStarted?.Invoke(this, new RoutedEventArgs());
        }
    }

    private void PlaybackPanelPropertyChanged(
        PlaybackPanelViewModel expectedPanel,
        long subscriptionVersion,
        object sender,
        PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.DataBind,
                new Action(() => PlaybackPanelPropertyChanged(
                    expectedPanel,
                    subscriptionVersion,
                    sender,
                    e)));
            return;
        }
        if (!IsCurrentPlaybackPanelSubscription(expectedPanel, subscriptionVersion, sender))
        {
            return;
        }
        if (e.PropertyName is nameof(PlaybackPanelViewModel.LoopStart)
            or nameof(PlaybackPanelViewModel.LoopEnd)
            or nameof(PlaybackPanelViewModel.IsPracticeLoopEnabled)
            or nameof(PlaybackPanelViewModel.CurrentlyPlayingDuration))
        {
            UpdatePracticeLoopAdorner(expectedPanel.ShowSeekBar ? expectedPanel : null);
        }
        if (e.PropertyName == nameof(PlaybackPanelViewModel.PlayerPanelState))
        {
            ApplyPlaybackPanelState(expectedPanel, expectedPanel.PlayerPanelState, useTransitions: true);
        }
        if (e.PropertyName == nameof(PlaybackPanelViewModel.UseExternalPanelImage)
            || e.PropertyName == nameof(PlaybackPanelViewModel.StagefilePath))
        {
            ResetPanelImage();
            RefreshArtwork(expectedPanel.DisplayedChart);
        }
        if (e.PropertyName == nameof(PlaybackPanelViewModel.DisplayedChart))
        {
            RefreshArtwork(expectedPanel.DisplayedChart);
        }
        if (e.PropertyName is nameof(PlaybackPanelViewModel.ControlsPlayerKind)
            or nameof(PlaybackPanelViewModel.NowPlayingChart)
            or nameof(PlaybackPanelViewModel.UsesUbMplay)
            or nameof(PlaybackPanelViewModel.UsesLr2Body)
            or nameof(PlaybackPanelViewModel.UsesBmiIdxView))
        {
            ApplyPlaybackPanelState(expectedPanel, expectedPanel.PlayerPanelState, useTransitions: true);
        }
        if (e.PropertyName == nameof(PlaybackPanelViewModel.ViewerPlayback))
        {
            EndSeekDrag();
            RefreshViewerData();
        }
        else if (e.PropertyName == nameof(PlaybackPanelViewModel.ViewerPlacement)
            && ReferenceEquals(viewerPlayback, expectedPanel.ViewerPlayback))
        {
            RefreshViewerPlacement();
        }
        if (e.PropertyName is nameof(PlaybackPanelViewModel.ViewerPreferences) or nameof(PlaybackPanelViewModel.ShowSeekBar)
            or nameof(PlaybackPanelViewModel.HasAcceptedViewerSession))
        {
            ApplyViewerPresentation(expectedPanel,
                EffectivePlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL), useTransitions: true);
        }
    }

    private bool IsCurrentPlaybackPanelSubscription(
        PlaybackPanelViewModel expectedPanel,
        long subscriptionVersion,
        object sender) =>
        IsLoaded
        && !isClosingOrClosed
        && subscriptionVersion == playbackPanelSubscriptionVersion
        && ReferenceEquals(expectedPanel, subscribedPlaybackPanel)
        && ReferenceEquals(sender, expectedPanel);

    private void ApplyPlaybackPanelState(
        PlaybackPanelViewModel playbackPanel,
        PlayerPanelState requestedState,
        bool useTransitions)
    {
        ApplySelectedSurface(playbackPanel, requestedState);
        ApplyViewerPresentation(playbackPanel,
            EffectivePlayerPanelState.HasFlag(PlayerPanelState.TITLE_SMALL), useTransitions);
    }

    private void ApplyPlaybackPanelVisualState(bool compact, double targetHeight, bool useTransitions)
    {
        bool compactChanged = appliedCompactPanelState != compact;
        if (useTransitions && !compactChanged && appliedPanelHeight == targetHeight)
        {
            return;
        }

        BlurEffect blurEffect = GetPlayerImageBlurEffect();
        double currentHeight = Height;
        double currentBlurRadius = blurEffect.Radius;
        Thickness currentTitleMargin = gridBMSPlayerTitlePanel.Margin;
        double currentBannerOpacity = gridBMSPlayerControlsBanner.Opacity;

        StopPlaybackPanelTransition(blurEffect);

        double targetBlurRadius = compact ? 20d : 0d;
        Thickness targetTitleMargin = compact ? new Thickness(0d, 0d, 0d, -40d) : new Thickness(0d);
        double targetBannerOpacity = compact ? 1d : 0d;
        Height = targetHeight;
        blurEffect.Radius = targetBlurRadius;
        gridBMSPlayerTitlePanel.Margin = targetTitleMargin;
        gridBMSPlayerControlsBanner.Opacity = targetBannerOpacity;
        gridBMSPlayerControlsTitle2.Opacity = 1d;
        appliedCompactPanelState = compact;
        appliedPanelHeight = targetHeight;

        if (!useTransitions || !compactChanged)
        {
            return;
        }

        var transition = new Storyboard { FillBehavior = FillBehavior.Stop };
        AddPlaybackPanelAnimation(
            transition,
            new DoubleAnimation(currentHeight, targetHeight, TimeSpan.FromSeconds(1d))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            },
            this,
            HeightProperty);
        var blurAnimation = new DoubleAnimation(currentBlurRadius, targetBlurRadius, TimeSpan.FromSeconds(1d))
        {
            FillBehavior = FillBehavior.Stop
        };
        AddPlaybackPanelAnimation(
            transition,
            new ThicknessAnimation(currentTitleMargin, targetTitleMargin, TimeSpan.FromSeconds(0.7d))
            {
                FillBehavior = FillBehavior.Stop
            },
            gridBMSPlayerTitlePanel,
            MarginProperty);
        Timeline bannerAnimation;
        if (compact)
        {
            var compactBannerAnimation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromSeconds(1.3d),
                FillBehavior = FillBehavior.Stop
            };
            compactBannerAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(currentBannerOpacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            compactBannerAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(currentBannerOpacity, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.8d))));
            compactBannerAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                targetBannerOpacity,
                KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.3d)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            bannerAnimation = compactBannerAnimation;
        }
        else
        {
            bannerAnimation = new DoubleAnimation(currentBannerOpacity, targetBannerOpacity, TimeSpan.FromSeconds(0.2d))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
        }
        AddPlaybackPanelAnimation(
            transition,
            bannerAnimation,
            gridBMSPlayerControlsBanner,
            OpacityProperty);
        if (compact)
        {
            var compactTitleAnimation = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromSeconds(1d),
                FillBehavior = FillBehavior.Stop
            };
            compactTitleAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            compactTitleAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.8d))));
            compactTitleAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(1d, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1d))));
            AddPlaybackPanelAnimation(
                transition,
                compactTitleAnimation,
                gridBMSPlayerControlsTitle2,
                OpacityProperty);
        }

        activePanelStateTransition = transition;
        transition.Completed += (_, _) => CompletePlaybackPanelTransition(transition);
        transition.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
        blurEffect.BeginAnimation(BlurEffect.RadiusProperty, blurAnimation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void AddPlaybackPanelAnimation(
        Storyboard storyboard,
        Timeline animation,
        DependencyObject target,
        DependencyProperty targetProperty)
    {
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, new PropertyPath(targetProperty));
        storyboard.Children.Add(animation);
    }

    private void CompletePlaybackPanelTransition(Storyboard transition)
    {
        if (!ReferenceEquals(activePanelStateTransition, transition))
        {
            return;
        }
        StopPlaybackPanelTransition(GetPlayerImageBlurEffect());
    }

    private void StopPlaybackPanelTransition(BlurEffect blurEffect)
    {
        activePanelStateTransition?.Remove(this);
        activePanelStateTransition = null;
        BeginAnimation(HeightProperty, null);
        blurEffect.BeginAnimation(BlurEffect.RadiusProperty, null);
        gridBMSPlayerTitlePanel.BeginAnimation(MarginProperty, null);
        gridBMSPlayerControlsBanner.BeginAnimation(OpacityProperty, null);
        gridBMSPlayerControlsTitle2.BeginAnimation(OpacityProperty, null);
    }

    private BlurEffect GetPlayerImageBlurEffect() =>
        gridBMSPlayerImage.Effect as BlurEffect
        ?? throw new InvalidOperationException("Playback panel image must use a BlurEffect.");

    /// <summary>現在の共通譜面だけから素材を表示し、欠落・破損時も前曲の画像を残しません。</summary>
    /// <remarks>任意の読取り・復号・診断の失敗は再生開始へ伝えず、同曲stageまたは空表示へ進みます。</remarks>
#nullable enable annotations
    internal void RefreshArtwork(ChartFile? bmsFile)
    {
        if (DataContext != null)
        {
            _ = PlaybackPanel;
        }
        ClearArtwork();
        if (DataContext == null)
        {
            return;
        }
        if (bmsFile == null)
        {
            ApplyPanelImage();
            return;
        }

        BitmapSource stage = ReadChartArtwork(bmsFile, bmsFile.Stagefile, "stagefile");
        BitmapSource banner = ReadChartArtwork(bmsFile, bmsFile.Banner, "banner");
        if (stage != null) { gridBMSPlayerImage.Source = stage; }
        else { ApplyPanelImage(); }
        BitmapSource bannerImage = banner ?? stage;
        if (bannerImage != null)
        {
            try
            {
                gridBMSPlayerControlsBanner.Background = new ImageBrush(bannerImage)
                {
                    Stretch = banner == null ? Stretch.UniformToFill : Stretch.Fill
                };
            }
            catch (Exception ex)
            {
                // 同曲stageを使うbrush生成も任意です。二次失敗では背景なしを維持します。
                ReportArtworkFailure(ex, "banner_fallback", bmsFile.Path);
            }
        }
        gridBMSPlayerControlsBanner.BorderThickness = gridBMSPlayerControlsBanner.Background == null ? new Thickness(0) : new Thickness(1, 0, 1, 0);
    }
#nullable restore annotations

    private static BitmapSource ReadChartArtwork(ChartFile chart, string relativePath, string material)
    {
        if (string.IsNullOrWhiteSpace(chart.Path) || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }
        string path = relativePath;
        try
        {
            path = Path.Combine(DirectoryExt.GetDirectoryNameSimple(chart.Path), relativePath);
            return ReadOptionalArtwork(path, material);
        }
        catch (Exception ex)
        {
            ReportArtworkFailure(ex, material, path);
            return null;
        }
    }

    private static BitmapSource ReadOptionalArtwork(string path, string material)
    {
        try
        {
            using var stream = new MemoryStream(LongPathFileSystem.ReadAllBytes(path));
            return new WriteableBitmap(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
        }
        catch (Exception ex)
        {
            // 素材は再生の必須入力ではありません。元pathと復号原因を診断し、現在曲のfallbackへ進みます。
            ReportArtworkFailure(ex, material, path);
            return null;
        }
    }

    private static void ReportArtworkFailure(Exception exception, string material, string path)
    {
        try
        {
            NLogWrapper.GetLogger(typeof(PlaybackPanelView)).Warn(exception, "playback_artwork failed material=" + material + " path=" + path);
        }
        catch (Exception)
        {
            // 任意診断の二次故障は素材不足や選曲・開始の結果を変えません。
        }
    }

    private void ClearArtwork()
    {
        gridBMSPlayerImage.Source = null;
        gridBMSPlayerControlsBanner.Background = null;
        gridBMSPlayerControlsBanner.BorderThickness = new Thickness(0);
    }

    private void ApplyEmptyArtwork(bool showDefaultImage)
    {
        ClearArtwork();
        if (showDefaultImage) { ApplyPanelImage(); }
    }
    private void ShowBmsPlayer() => RestoreVisibilityBinding(externalPlayerHost, Visibility.Visible);
    private void CollapseBmsPlayer() => RestoreVisibilityBinding(externalPlayerHost, Visibility.Collapsed);
    private static void RestoreVisibilityBinding(UIElement element, Visibility visibility)
    {
        if (element == null)
        {
            return;
        }

        MultiBinding binding = BindingOperations.GetMultiBindingExpression(element, UIElement.VisibilityProperty)?.ParentMultiBinding;
        element.Visibility = visibility;
        if (binding != null)
        {
            BindingOperations.SetBinding(element, UIElement.VisibilityProperty, binding);
        }
    }

    public void RestoreSelectedSurface() =>
        ApplyPlaybackPanelState(PlaybackPanel, PlaybackPanel.PlayerPanelState, useTransitions: true);

    public void EnsureSelectedSurfaceAvailable() => RestoreSelectedSurface();

    /// <summary>入力時の接続期間を捕捉し、受付後も同じ接続が生存する場合だけ面を選択します。</summary>
    internal Action CaptureBmsPlayerSurfaceRequest()
    {
        PlaybackPanelViewModel expectedPanel = PlaybackPanel;
        long subscriptionVersion = playbackPanelSubscriptionVersion;
        return () =>
        {
            if (IsCurrentPlaybackPanelSubscription(expectedPanel, subscriptionVersion, expectedPanel))
            {
                TrySelectBmsPlayerSurface();
            }
        };
    }

    public bool TrySelectBmsPlayerSurface() => PlaybackPanel.TrySelectPanelState(
        PlayerPanelState.BMS_PLAYER,
        IsExternalPlayerSurfaceAvailable(PlaybackPanel));

    private static bool IsInternalPlayerSurfaceAvailable(PlaybackPanelViewModel playbackPanel, PlayerPanelState requestedState) =>
        playbackPanel?.SupportsAbsoluteSeek == true
        && playbackPanel.HasNowPlayingChart
        && !requestedState.HasFlag(PlayerPanelState.TITLE_SMALL);

    private bool IsExternalPlayerSurfaceAvailable(PlaybackPanelViewModel playbackPanel) =>
        externalPlayerHost?.IsEnabled == true
        && playbackPanel?.HasAttachedWindowHost == true
        && (playbackPanel.UsesBmiIdxView || (SupportsUbmplaySurface && playbackPanel.UsesUbMplay));

    private void ApplySurfaceButtonAvailability(PlaybackPanelViewModel playbackPanel, bool bmsPlayerSurfaceAvailable)
    {
        // 停止中は次回の方式を表示する。面を選べるのは実際のプレイヤーとホストも対応している場合だけ。
        bool providesSurface = IsInternalPlayerSurfaceAvailable(playbackPanel, playbackPanel?.PlayerPanelState ?? default)
            || playbackPanel?.ControlsPlayerKind is PlaybackPlayerKind.BmiIdxView
            || (SupportsUbmplaySurface && playbackPanel?.ControlsPlayerKind is PlaybackPlayerKind.Ubmplay);
        buttonBMSPlayerControlsRotatePanelState.Visibility = providesSurface ? Visibility.Visible : Visibility.Collapsed;
        buttonBMSPlayerControlsRotatePanelState.IsEnabled = providesSurface && bmsPlayerSurfaceAvailable;
    }

    /// <summary>
    /// Resolves a requested panel state to a surface that can be materialized by this view.
    /// </summary>
    /// <param name="requestedState">State requested by the playback panel owner.</param>
    /// <param name="bmsPlayerSurfaceAvailable">Whether the BMS player surface is usable.</param>
    /// <returns>The requested state with unavailable BMS surface selection removed.</returns>
    internal static PlayerPanelState ResolveSurfaceState(
        PlayerPanelState requestedState,
        bool bmsPlayerSurfaceAvailable)
    {
        PlayerPanelState resolvedState = requestedState;
        if (resolvedState.HasFlag(PlayerPanelState.BMS_PLAYER) && !bmsPlayerSurfaceAvailable)
        {
            resolvedState &= ~PlayerPanelState.BMS_PLAYER;
        }
        return resolvedState;
    }

    private void ApplySelectedSurface(PlaybackPanelViewModel playbackPanel, PlayerPanelState state)
    {
        bool externalAvailable = IsExternalPlayerSurfaceAvailable(playbackPanel);
        bool bmsPlayerSurfaceAvailable = externalAvailable || IsInternalPlayerSurfaceAvailable(playbackPanel, state);
        ApplySurfaceButtonAvailability(playbackPanel, bmsPlayerSurfaceAvailable);
        PlayerPanelState resolvedState = ResolveSurfaceState(state, bmsPlayerSurfaceAvailable);
        EffectivePlayerPanelState = resolvedState;
        if (externalAvailable && resolvedState.HasFlag(PlayerPanelState.BMS_PLAYER))
        {
            ShowBmsPlayer();
        }
        else
        {
            CollapseBmsPlayer();
        }
    }
    private void gridBMSPlayerControlsRotatePanelStateButtonClicked(object sender = null, RoutedEventArgs e = null)
    {
        if (isClosingOrClosed || !buttonBMSPlayerControlsRotatePanelState.IsEnabled)
        {
            return;
        }

        PlaybackPanel.RotatePanelState(IsExternalPlayerSurfaceAvailable(PlaybackPanel)
            || IsInternalPlayerSurfaceAvailable(PlaybackPanel, PlaybackPanel.PlayerPanelState));
    }
    private void gridBMSPlayerControlsRotatePanelStateButtonClicked2(object sender, RoutedEventArgs e) => PlaybackPanel.ToggleCompactPanel();
    private void externalPlayerHostIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel playbackPanel)
        {
            ApplyPlaybackPanelState(playbackPanel, playbackPanel.PlayerPanelState, useTransitions: true);
        }
    }
    private void gridBMSPlayerControlsNextButtonClicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            RequestNextPlayback().ObserveFault("PlaybackPanelView.NextButton");
        }
    }


    /// <summary>
    /// 内蔵プレーヤーの「前の曲へ (Previous)」ボタンがクリックされた際のイベントハンドラ。
    /// ダブルクリック時は前の曲へ移動し、シングルクリック時は現在の曲を最初から再生し直します。
    /// </summary>
    private void gridBMSPlayerControlsPreviousButtonClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HandlePreviousButtonClick(e.ClickCount);
    }

    /// <summary>前曲ボタンのクリック回数を受け、単クリックの遅延判定または前曲への移動を開始します。</summary>
    internal void HandlePreviousButtonClick(int clickCount)
    {
        if (DataContext is not PlaybackPanelViewModel viewModel || !viewModel.CanNavigatePlayback)
        {
            return;
        }
        if (viewModel.UsesMbmplayNavigation)
        {
            StopPreviousButtonTimer();
            previousButtonGesture.HandleDelayElapsed();
            if (clickCount == 1) { viewModel.PreviousCommand.Execute(); }
            return;
        }
        PlaybackPreviousButtonAction action = previousButtonGesture.HandleClick(clickCount);
        if (action == PlaybackPreviousButtonAction.Previous)
        {
            StopPreviousButtonTimer();
            viewModel.PreviousCommand.Execute();
        }
        else
        {
            EnsurePreviousButtonTimer();
            gridBMSPlayerControlsPreviousButtonClickTimer.Start();
        }
    }

    private void gridBMSPlayerControlsPreviousButtonSingleClicked(object sender, EventArgs e)
    {
        StopPreviousButtonTimer();
        if (previousButtonGesture.HandleDelayElapsed() == PlaybackPreviousButtonAction.Restart
            && DataContext is PlaybackPanelViewModel { CanControlPlaybackSession: true, UsesMbmplayNavigation: false } viewModel)
        {
            viewModel.RestartCommand.Execute();
        }
    }

    private void EnsurePreviousButtonTimer()
    {
        if (gridBMSPlayerControlsPreviousButtonClickTimer != null)
        {
            return;
        }
        gridBMSPlayerControlsPreviousButtonClickTimer = createPreviousButtonTimer(Dispatcher);
        gridBMSPlayerControlsPreviousButtonClickTimer.Tick += gridBMSPlayerControlsPreviousButtonSingleClicked;
    }

    /// <summary>前曲ボタン専用の遅延通知。Viewが開始・停止と購読の寿命を所有します。</summary>
    internal interface IPreviousButtonTimer
    {
        /// <summary>遅延の経過を通知します。停止と購読解除は別の操作です。</summary>
        event EventHandler Tick;

        /// <summary>遅延通知を開始します。</summary>
        void Start();

        /// <summary>購読を保持したまま遅延通知を停止します。</summary>
        void Stop();
    }

    private sealed class PreviousButtonDispatcherTimer : IPreviousButtonTimer
    {
        private readonly DispatcherTimer timer;

        /// <summary>Viewと同じDispatcherへBackground優先度の500ms通知を接続します。</summary>
        internal PreviousButtonDispatcherTimer(Dispatcher dispatcher)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
        }

        public event EventHandler Tick
        {
            add => timer.Tick += value;
            remove => timer.Tick -= value;
        }

        public void Start() => timer.Start();
        public void Stop() => timer.Stop();
    }

    private void StopPreviousButtonTimer()
    {
        gridBMSPlayerControlsPreviousButtonClickTimer?.Stop();
    }

    private void CancelPreviousButtonGesture()
    {
        if (gridBMSPlayerControlsPreviousButtonClickTimer != null)
        {
            gridBMSPlayerControlsPreviousButtonClickTimer.Stop();
            gridBMSPlayerControlsPreviousButtonClickTimer.Tick -= gridBMSPlayerControlsPreviousButtonSingleClicked;
            gridBMSPlayerControlsPreviousButtonClickTimer = null;
        }
        previousButtonGesture.Deactivate();
    }

    /// <summary>
    /// 内蔵プレーヤーの「再生 (Play)」ボタンがクリックされた際のイベントハンドラ。
    /// 現在の再生状態が停止・一時停止であれば再生を再開または開始します。
    /// </summary>
    private void gridBMSPlayerControlsPlayStartButtonClicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel)
        {
            e.Handled = true;
            RequestPlaybackFromPlayButton().ObserveFault("PlaybackPanelView.PlayButton");
        }
    }

    /// <summary>再生ボタンの要求を現在のownerへ渡し、面選択は受付後に現在のView接続へ適用します。</summary>
    /// <returns>転送した再生要求の実終端。面要求のUI配送は別に進みます。</returns>
    /// <param name="receipt">当該入力だけの受取先。通常入力では省略し、再生・通知・停止の所有は変えません。</param>
    internal Task RequestPlaybackFromPlayButton(PlaybackInputReceipt receipt = null) => DataContext is PlaybackPanelViewModel viewModel
        ? viewModel.HandlePlayButton(CaptureBmsPlayerSurfaceRequest(), receipt)
        : Task.CompletedTask;

    /// <summary>次ボタンの通常workerへ当該入力の受取先を渡します。</summary>
    internal Task RequestNextPlayback(PlaybackInputReceipt receipt = null) => DataContext is PlaybackPanelViewModel panel
        ? panel.HandleNextButton(receipt) : Task.CompletedTask;

    /// <summary>停止ボタンの通常workerへ当該入力の受取先を渡します。</summary>
    internal Task RequestStopPlayback(PlaybackInputReceipt receipt = null) => DataContext is PlaybackPanelViewModel panel
        ? panel.HandleStopButton(receipt) : Task.CompletedTask;

    private void gridBMSPlayerControlsPlayStopButtonClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            RequestStopPlayback().ObserveFault("PlaybackPanelView.StopButton");
        }
    }

    private void gridBMSPlayerControlsFastForwardButtonClicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            viewModel.FastForwardStartCommand.Execute();
        }
    }

    private void gridBMSPlayerControlsFastForwardButtonReleased(object sender, MouseButtonEventArgs e)
    {
        var viewModel = DataContext as PlaybackPanelViewModel;
        viewModel?.FastForwardEndCommand.Execute();
    }

    private void gridBMSPlayerControlsFastForwardButtonReleased(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released)
        {
            return;
        }
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            viewModel.FastForwardEndCommand.Execute();
        }
    }

    private void gridBMSPlayerControlsFastBackwardButtonClicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            viewModel.FastBackwardStartCommand.Execute();
        }
    }

    private void gridBMSPlayerControlsFastBackwardButtonReleased(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            viewModel.FastBackwardEndCommand.Execute();
        }
    }

    private void gridBMSPlayerControlsFastBackwardButtonReleased(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released)
        {
            return;
        }
        if (DataContext is PlaybackPanelViewModel viewModel)
        {
            viewModel.FastBackwardEndCommand.Execute();
        }
    }

    private void gridBMSPlayerControlsShowInfoButtonClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PlaybackPanelViewModel { IsInfoAvailable: true } viewModel)
        {
            return;
        }
        if (viewModel.ControlsPlayerKind == PlaybackPlayerKind.Ubmplay)
        {
            viewModel.ShowInfoCommand.Execute();
        }
        else
        {
            gridPlayngBmsInfo.Visibility = ((gridPlayngBmsInfo.Visibility != Visibility.Hidden) ? Visibility.Hidden : Visibility.Visible);
        }
    }





    private void sliderPlayerMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        SeekDragFromPoint(e.GetPosition(sliderPlayer));
    }

    private void sliderPlayerSeekDragEnded(object sender, RoutedEventArgs e) => EndSeekDrag();

    /// <summary>シークのドラッグによる一回の移動を反映します。同じドラッグの最初の移動で、現在の再生パネルへドラッグの開始を伝えます。</summary>
    /// <param name="position">シークSliderを基準にしたポインター座標。</param>
    /// <remarks>開始を伝えた再生パネルを保持し、DataContextが替わっても同じ相手へ終了を伝えられるようにします。</remarks>
    internal void SeekDragFromPoint(Point position)
    {
        if (!sliderPlayer.IsEnabled || subscribedPlaybackPanel is not { ShowSeekBar: true } panel)
        {
            return;
        }
        if (seekDragPlaybackPanel == null)
        {
            seekDragPlaybackPanel = panel;
            panel.BeginSeekDrag();
        }
        SeekFromPoint(position);
    }

    /// <summary>シークのドラッグの終了を、開始を伝えた再生パネルへ一回だけ伝えます。ドラッグ中でなければ何もしません。</summary>
    /// <remarks>ボタンの解放、領域外への移動、マウスの捕捉の喪失、Unloaded、DataContextの変更が重なって届いても、二回目以降は無視します。</remarks>
    internal void EndSeekDrag()
    {
        PlaybackPanelViewModel playbackPanel = seekDragPlaybackPanel;
        seekDragPlaybackPanel = null;
        playbackPanel?.EndSeekDrag();
    }

    /// <summary>シークSlider相対の入力座標を実Trackとつまみの配置で再生時刻へ換算し、双方向Bindingを保って反映します。</summary>
    /// <param name="position">シークSliderを基準にしたポインター座標。</param>
    /// <remarks>範囲外はSliderの上下限へ丸めます。位置だけを変更し、再生状態の切替は<see cref="SeekDragFromPoint"/>と<see cref="EndSeekDrag"/>が担います。</remarks>
    internal void SeekFromPoint(Point position)
    {
        if (!sliderPlayer.IsEnabled || subscribedPlaybackPanel is not { ShowSeekBar: true }
            || sliderPlayer.Template?.FindName("PART_Track", sliderPlayer) is not Track track)
        {
            return;
        }
        // ValueFromPointは現在値と配置済みのつまみ中心を併用するため、連続入力でも同じ値の配置へ揃えます。
        track.UpdateLayout();
        Point trackPosition = sliderPlayer.TranslatePoint(position, track);
        double value = track.ValueFromPoint(trackPosition);
        sliderPlayer.SetCurrentValue(Slider.ValueProperty, Math.Clamp(value, sliderPlayer.Minimum, sliderPlayer.Maximum));
    }


}
