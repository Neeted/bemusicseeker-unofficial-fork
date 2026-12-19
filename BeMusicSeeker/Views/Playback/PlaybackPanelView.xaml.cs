using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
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

    /// <summary>同じ画面内の重ね合わせの表示状態を受け取ります。</summary>
    public static readonly DependencyProperty OverlayVisibilityProperty = DependencyProperty.Register(
        nameof(OverlayVisibility), typeof(Visibility), typeof(PlaybackPanelView), new PropertyMetadata(Visibility.Collapsed, PlaybackOcclusionChanged));
    /// <summary>独立したモーダル窓の表示状態を受け取ります。</summary>
    public static readonly DependencyProperty ModalWindowVisibilityProperty = DependencyProperty.Register(
        nameof(ModalWindowVisibility), typeof(Visibility), typeof(PlaybackPanelView), new PropertyMetadata(Visibility.Collapsed, PlaybackOcclusionChanged));
    public static readonly DependencyProperty EffectivePlayerPanelStateProperty = DependencyProperty.Register(nameof(EffectivePlayerPanelState), typeof(PlayerPanelSurface), typeof(PlaybackPanelView), new PropertyMetadata(PlayerPanelSurface.TitleImage));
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
    private PopupPlacement settingsPlacement;

    /// <summary>
    /// 左ボタンを押している間、再生面と操作帯の余白・表示文字からウィンドウを移動できます。
    /// 外部プレイヤーと操作部品には本来の入力を残します。
    /// </summary>
    internal bool CanStartWindowDrag(object originalSource, MouseButtonState leftButton)
        => leftButton == MouseButtonState.Pressed
            && (originalSource == gridBMSPlayerControls || originalSource == playerTimeTextBlock
                || originalSource == gridBMSPlayerControlsTitle2 || originalSource == gridBMSPlayerBody
                || originalSource is Visual visual && visual != externalPlayerHost && gridBMSPlayerBody.IsAncestorOf(visual));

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
        InitializeNativeViewer();
        viewerDensitySurface.RenderFailed += DensityViewerRenderFailed;
        viewerDensitySurface.IsVisibleChanged += DensityViewerVisibilityChanged;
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
        // 設定画面など他の入口で変わった確定値を、測定の前に表示へ反映する。
        viewerSettingsEditor.PrepareForOpening();
        playerSettingsLayout.PrepareOpening(PlacePlayerSettingsPopup);
        playerSettingsPopup.IsOpen = true;
    }

    /// <summary>
    /// 開くときの最初の計測で、再生設定ボタンのあるモニターの作業領域とパネルの自然な大きさから外形を決め、開く側と大きさの上限を固定します。
    /// </summary>
    /// <remarks>
    /// 内容幅が変わるときは、ボタンを隠さず作業領域に収まるよう横位置だけを調整します。上限を超えた分はパネル内でスクロールできます。
    /// </remarks>
    private void PlacePlayerSettingsPopup()
    {
        if (PresentationSource.FromVisual(playerSettingsButton) is not HwndSource source || source.CompositionTarget is null)
        {
            throw new InvalidOperationException("再生設定ボタンが表示面へ接続されていません。");
        }

        double scale = source.CompositionTarget.TransformToDevice.M11;
        Point topLeft = playerSettingsButton.PointToScreen(new Point(0, 0));
        Point bottomRight = playerSettingsButton.PointToScreen(new Point(playerSettingsButton.ActualWidth, playerSettingsButton.ActualHeight));
        var deviceAnchor = new Rect(topLeft, bottomRight);
        // ウィンドウが複数のモニターにまたがっても、ウィンドウ全体ではなくボタンの中心があるモニターを基準にする。
        Point deviceCenter = new(deviceAnchor.Left + deviceAnchor.Width / 2, deviceAnchor.Top + deviceAnchor.Height / 2);
        Rect workArea = ScaleFromDevice(MonitorGeometry.WorkAreaAt(deviceCenter), scale);
        Rect anchor = ScaleFromDevice(deviceAnchor, scale);

        // 縮小しない大きさを、作業領域を上限として測る。
        Size natural = MeasurePlayerSettings(workArea.Width, workArea.Height);
        PopupPlacement placement = PopupPlacementCalculator.Calculate(workArea, anchor, natural);
        for (int pass = 0; pass < 3 && placement.Available.Height < natural.Height - 0.5; pass++)
        {
            // 高さを制限すると縦スクロールバーの幅が加わるため、制限後の高さで測り直した幅で配置を決め直す。
            double limitedWidth = MeasurePlayerSettings(workArea.Width, placement.Available.Height).Width;
            if (limitedWidth <= natural.Width + 0.5)
            {
                break;
            }

            natural = new Size(limitedWidth, natural.Height);
            placement = PopupPlacementCalculator.Calculate(workArea, anchor, natural);
        }

        settingsPlacement = placement;
        playerSettingsContent.MaxWidth = placement.Available.Width;
        playerSettingsContent.MaxHeight = placement.Available.Height;
        playerSettingsPopup.HorizontalOffset = placement.BoundsForWidth(natural.Width).Left - anchor.Left;
        playerSettingsPopup.VerticalOffset = placement.Available.Top - anchor.Top;
    }

    private void PlayerSettingsContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && playerSettingsPopup.IsOpen)
        {
            playerSettingsPopup.HorizontalOffset = settingsPlacement.BoundsForWidth(e.NewSize.Width).Left - settingsPlacement.AnchorLeft;
        }
    }

    /// <summary>上限の大きさで再生設定の内容を測り、スキン欄の高さが安定した後の希望寸法を返します。</summary>
    private Size MeasurePlayerSettings(double maxWidth, double maxHeight)
    {
        var limit = new Size(maxWidth, maxHeight);
        playerSettingsContent.MaxWidth = maxWidth;
        playerSettingsContent.MaxHeight = maxHeight;
        // スキン欄の高さが外側の上限で決まるため、安定するまで繰り返す。
        for (int pass = 0; pass < 3; pass++)
        {
            playerSettingsContent.Measure(limit);
            if (viewerSettingsEditor.Visibility == Visibility.Visible)
            {
                ApplySkinSettingsHeight();
            }
        }

        playerSettingsContent.Measure(limit);
        return playerSettingsContent.DesiredSize;
    }

    private static Rect ScaleFromDevice(Rect device, double scale)
        => new(device.Left / scale, device.Top / scale, device.Width / scale, device.Height / scale);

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
        CompletePlayerVolumeInput(playerSettingsPopup);
        playerSettingsPopup.DataContext = null;
    }

    private void FitSkinSettingsHeight(object sender, EventArgs e)
    {
        if (viewerSettingsEditor.SkinSettingsScroll.IsVisible)
        {
            ApplySkinSettingsHeight();
        }
    }

    private const int SkinSettingsVisibleRows = 6;
    private const double DefaultSkinRowPitch = 26;

    private void ApplySkinSettingsHeight()
    {
        ScrollViewer skin = viewerSettingsEditor.SkinSettingsScroll;
        Thickness border = playerSettingsContent.BorderThickness;
        Thickness padding = playerSettingsContent.Padding;
        double height = playerSettingsContent.MaxHeight - border.Top - border.Bottom - padding.Top - padding.Bottom
            - playerSettingsScroll.Padding.Bottom;
        double fixedHeight = playerSettingsCommon.DesiredSize.Height
            + viewerSettingsEditor.ViewerSettingsFields.DesiredSize.Height;
        // スキン欄は行のピッチの6行分までとし、一項目を表示する高さを残してもなお収まらない場合は外側のスクロールで到達できるようにします。
        double pitch = viewerSettingsEditor.SkinRowPitch;
        double rowsHeight = SkinSettingsVisibleRows * (pitch > 0 ? pitch : DefaultSkinRowPitch);
        double maxHeight = Math.Clamp(height - fixedHeight, 32d, rowsHeight);
        if (skin.MaxHeight.Equals(maxHeight))
        {
            return;
        }

        skin.MaxHeight = maxHeight;
        // スキン欄の高さを変えた直後の再計測に新しい希望寸法を反映するため、外枠まで無効化する。
        for (DependencyObject node = skin; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement element)
            {
                element.InvalidateMeasure();
            }

            if (ReferenceEquals(node, playerSettingsContent))
            {
                break;
            }
        }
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
        if (e.Key != Key.Escape || !playerSettingsPopup.IsOpen) { return; }
        e.Handled = true;
        // Tabなどで別の欄へフォーカスが移っても、ドラッグ中のEscは設定を閉じずに並べ替えだけを取り消す。
        if (viewerSettingsEditor.TryCancelKeyOrderDrag()) { return; }
        playerSettingsPopup.IsOpen = false;
        playerSettingsButton.Focus();
    }

    private void PlayerVolumeInputCompleted(object sender, RoutedEventArgs e) => CompletePlayerVolumeInput(sender);

    private void PlayerVolumeKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
        { CompletePlayerVolumeInput(sender); }
    }

    private static void CompletePlayerVolumeInput(object sender)
    {
        if (sender is FrameworkElement { DataContext: PlaybackPanelViewModel panel })
        {
            // 操作中の候補は双方向Bindingで反映済みです。終端では設定の確定だけを要求します。
            panel.CompleteVolumeAdjustment();
            if (sender is Slider slider)
            {
                slider.GetBindingExpression(Slider.ValueProperty)?.UpdateTarget();
            }
        }
    }

    public event RoutedEventHandler PlaybackStarting;
    public event RoutedEventHandler PlaybackStarted;
    /// <summary>画面内に重ねて表示する間は、内蔵・外部とも子ウィンドウを隠します。</summary>
    public Visibility OverlayVisibility { get => (Visibility)GetValue(OverlayVisibilityProperty); set => SetValue(OverlayVisibilityProperty, value); }
    /// <summary>独立したモーダル窓の表示中は、埋め込み外部プレイヤーだけを隠します。</summary>
    public Visibility ModalWindowVisibility { get => (Visibility)GetValue(ModalWindowVisibilityProperty); set => SetValue(ModalWindowVisibilityProperty, value); }
    /// <summary>保存された開閉と拡大時の表示、プレイヤー面を表示できるかから決めた、実際の表示面です。</summary>
    public PlayerPanelSurface EffectivePlayerPanelState { get => (PlayerPanelSurface)GetValue(EffectivePlayerPanelStateProperty); private set => SetValue(EffectivePlayerPanelStateProperty, value); }
    public ICommand SettingsCommand { get => (ICommand)GetValue(SettingsCommandProperty); set => SetValue(SettingsCommandProperty, value); }
    /// <summary>WPFへの接続時に生成される外部プレーヤーの親HWNDを返します。未接続時はゼロです。</summary>
    public IntPtr PlayerHostHandle => externalPlayerHost.Handle;

    /// <summary>最終ウィンドウ終了時に、大型再生面と外部プレーヤーのホストをUIスレッドで解放します。</summary>
    internal void DisposePlayerHost()
    {
        Dispatcher.VerifyAccess();
        CloseNativeViewerAsync().ObserveFault("PlaybackViewer.Dispose");
        viewerHwndHost.Dispose();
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
        ConnectNativeViewer();
        SetViewerWindow(Window.GetWindow(this));
        previousButtonGesture.Activate();
        ApplyPlaybackPanelDataContext(DataContext);
    }

    private void PlaybackPanelUnloaded(object sender, RoutedEventArgs e)
    {
        isClosingOrClosed = true;
        DisconnectNativeViewer();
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
        ApplyPlaybackPanelState(playbackPanel, useTransitions: false);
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
        if (e.PropertyName is nameof(PlaybackPanelViewModel.PlayerPanelState)
            or nameof(PlaybackPanelViewModel.PlayerPanelExpandedView))
        {
            ApplyPlaybackPanelState(expectedPanel, useTransitions: true);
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
            ApplyPlaybackPanelState(expectedPanel, useTransitions: true);
        }
        if (e.PropertyName == nameof(PlaybackPanelViewModel.ViewerPlayback))
        {
            EndSeekDrag();
            RefreshViewerPresentation();
        }
        else if (e.PropertyName == nameof(PlaybackPanelViewModel.ViewerPlacement)
            && ReferenceEquals(viewerPlayback, expectedPanel.ViewerPlayback))
        {
            RefreshViewerPlacement();
        }
        if (e.PropertyName is nameof(PlaybackPanelViewModel.ViewerPreferences) or nameof(PlaybackPanelViewModel.ShowSeekBar)
            or nameof(PlaybackPanelViewModel.HasAcceptedViewerSession))
        {
            RefreshViewerPresentation();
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

    private void ApplyPlaybackPanelState(PlaybackPanelViewModel playbackPanel, bool useTransitions)
    {
        PlayerPanelSurface previous = EffectivePlayerPanelState;
        ApplySelectedSurface(playbackPanel);
        PlayerPanelSurface current = EffectivePlayerPanelState;
        // 拡大時の表示がBMSプレイヤーの開閉と、プレイヤー面を表示していた・表示する開閉は、アニメーションを使わずに
        // 最終状態へ切り替えます。再生の終了で譜面面が先に消えてから自動で閉じる場合も、題名の移動を見せません。
        bool animate = useTransitions
            && playbackPanel?.PlayerPanelExpandedView != PlayerPanelExpandedView.BMS_PLAYER
            && previous != PlayerPanelSurface.PlayerSurface
            && current != PlayerPanelSurface.PlayerSurface;
        ApplyViewerPresentation(playbackPanel, current == PlayerPanelSurface.CompactImage, animate);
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

    private static void PlaybackOcclusionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not PlaybackPanelView { IsLoaded: true } view || view.isClosingOrClosed) { return; }

        view.UpdateExternalPlayerVisibility(view.subscribedPlaybackPanel);
        if (e.Property == OverlayVisibilityProperty) { view.UpdateNativeViewerVisibility(); }
    }

    private void UpdateExternalPlayerVisibility(PlaybackPanelViewModel playbackPanel)
    {
        // 退避前の可視値ではなく、解除時点の選択・接続・再生対象から表示を決め直します。
        externalPlayerHost.Visibility = EffectivePlayerPanelState == PlayerPanelSurface.PlayerSurface
            && IsExternalPlayerSurfaceAvailable(playbackPanel)
            && playbackPanel.HasNowPlayingChart
            && OverlayVisibility != Visibility.Visible
            && ModalWindowVisibility != Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RestoreSelectedSurface() =>
        ApplyPlaybackPanelState(PlaybackPanel, useTransitions: true);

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
                RequestPlayerSurface();
            }
        };
    }

    /// <summary>外部プレイヤーの面を表示できるときだけ、再生パネルの面の要求を渡します。内蔵プレイヤーの開閉は変えません。</summary>
    public void RequestPlayerSurface() => PlaybackPanel.RequestExternalPlayerSurface(IsExternalPlayerSurfaceAvailable(PlaybackPanel));

    private static bool IsInternalPlayerSurfaceAvailable(PlaybackPanelViewModel playbackPanel) =>
        playbackPanel?.SupportsAbsoluteSeek == true
        && playbackPanel.HasNowPlayingChart;

    private bool IsExternalPlayerSurfaceAvailable(PlaybackPanelViewModel playbackPanel) =>
        externalPlayerHost?.IsEnabled == true
        && playbackPanel?.HasAttachedWindowHost == true
        && (playbackPanel.UsesBmiIdxView || (SupportsUbmplaySurface && playbackPanel.UsesUbMplay));

    private void ApplySurfaceButtonAvailability(PlaybackPanelViewModel playbackPanel, bool bmsPlayerSurfaceAvailable)
    {
        // 停止中は次回の方式を表示する。面を選べるのは実際のプレイヤーとホストも対応している場合だけ。
        bool providesSurface = IsInternalPlayerSurfaceAvailable(playbackPanel)
            || playbackPanel?.ControlsPlayerKind is PlaybackPlayerKind.BmiIdxView
            || (SupportsUbmplaySurface && playbackPanel?.ControlsPlayerKind is PlaybackPlayerKind.Ubmplay);
        buttonBMSPlayerControlsRotatePanelState.Visibility = providesSurface ? Visibility.Visible : Visibility.Collapsed;
        buttonBMSPlayerControlsRotatePanelState.IsEnabled = providesSurface && bmsPlayerSurfaceAvailable;
    }

    private void ApplySelectedSurface(PlaybackPanelViewModel playbackPanel)
    {
        bool externalAvailable = IsExternalPlayerSurfaceAvailable(playbackPanel);
        bool playerSurfaceAvailable = externalAvailable || IsInternalPlayerSurfaceAvailable(playbackPanel);
        ApplySurfaceButtonAvailability(playbackPanel, playerSurfaceAvailable);
        PlayerPanelSurface surface = PlayerPanelSurfaces.Resolve(
            playbackPanel?.PlayerPanelState ?? PlayerPanelState.TITLE_LARGE,
            playbackPanel?.PlayerPanelExpandedView ?? PlayerPanelExpandedView.SOUND_ONLY,
            playerSurfaceAvailable);
        EffectivePlayerPanelState = surface;
        UpdateExternalPlayerVisibility(playbackPanel);
    }
    private void gridBMSPlayerControlsRotatePanelStateButtonClicked(object sender = null, RoutedEventArgs e = null)
    {
        if (isClosingOrClosed || !buttonBMSPlayerControlsRotatePanelState.IsEnabled)
        {
            return;
        }

        PlaybackPanel.ToggleExpandedView();
    }
    private void gridBMSPlayerControlsRotatePanelStateButtonClicked2(object sender, RoutedEventArgs e) => PlaybackPanel.ToggleCompactPanel();
    private void externalPlayerHostIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (DataContext is PlaybackPanelViewModel playbackPanel)
        {
            ApplyPlaybackPanelState(playbackPanel, useTransitions: true);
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

#nullable enable

/// <summary>再生設定の内容がWPFのレイアウトに復帰してから、初回の配置に使う寸法を決めます。</summary>
public sealed class PlaybackSettingsLayout : Decorator
{
    private Action? prepare;

    /// <summary>開くたびに一度だけ、子を配置する前にその回の表示位置と寸法上限を決めます。</summary>
    internal void PrepareOpening(Action place)
    {
        prepare = place;
        InvalidateMeasure();
    }

    /// <summary>閉じたPopupでは計測が休止するため、表示時の最初の計測で子の制約を設定します。</summary>
    protected override Size MeasureOverride(Size constraint)
    {
        Action? place = prepare;
        prepare = null;
        place?.Invoke();
        return base.MeasureOverride(constraint);
    }
}
