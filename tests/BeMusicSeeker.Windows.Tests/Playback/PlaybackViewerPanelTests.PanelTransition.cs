using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    private const double CompactHeight = 110d;

    /// <summary>
    /// 内蔵プレイヤーの譜面面を表示している間の開閉は、アニメーションを使わず最初の観測で最終状態になり、
    /// 描画前の標本でも大きい高さのまま画像の題名面を見せるなどの中間状態を観測しません。
    /// </summary>
    /// <remarks>実の内蔵プレイヤーと実パネルで、高さ・ぼかし・題名の余白・バナーの不透明度の最終値と、そのプロパティへのアニメーションの有無を確認します。</remarks>
    [TestMethod]
    public void ChartSurfaceOpenAndCloseSwitchImmediatelyWithoutIntermediateStates()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "panel-immediate.bms", 120, 4);
        (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore
            {
                SinglePlay = true,
                PlayerPanelState = PlayerPanelState.TITLE_LARGE,
                PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER
            };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 600 };
            var window = new Window { Content = new AdornerDecorator { Child = view }, Width = 1000, Height = 640 };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "panel-immediate-start");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                var compact = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState2");

                AssertImmediate(compact, expectCompact: true);
                AssertImmediate(compact, expectCompact: false);
                AssertImmediate(compact, expectCompact: true);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }

            void AssertImmediate(Button toggle, bool expectCompact)
            {
                var samples = new List<PanelSample>();
                Click(toggle);
                var final = PanelSample.Read(view);
                samples.Add(final);
                var pending = new List<Task>();
                foreach (DispatcherPriority priority in new[] { DispatcherPriority.Input, DispatcherPriority.Loaded, DispatcherPriority.Render })
                {
                    pending.Add(view.Dispatcher.InvokeAsync(() => samples.Add(PanelSample.Read(view)), priority).Task);
                }
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(Task.WhenAll(pending), "panel-immediate-samples");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(final.Animated, "プレイヤー面を表示する開閉にアニメーションはありません。");
                Assert.AreEqual(expectCompact, final.Height == CompactHeight);
                Assert.AreEqual(expectCompact ? 20d : 0d, final.BlurRadius);
                Assert.AreEqual(expectCompact ? -40d : 0d, final.TitleMargin.Bottom);
                Assert.AreEqual(expectCompact ? 1d : 0d, final.BannerOpacity);
                Assert.AreEqual(expectCompact ? PlayerPanelSurface.CompactImage : PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                Assert.IsTrue(samples.Count >= 4, "描画前の標本を採取しています。");
                foreach (PanelSample sample in samples) { Assert.AreEqual(final, sample); }
            }
        });
    }

    /// <summary>
    /// 拡大時の表示が SOUND_ONLY で画像を表示する開閉は、再生中・停止中とも従来のアニメーションを使い、基本値は最終値です。
    /// BMS_PLAYER では、停止中で実効が画像の場合も、アニメーションを使わずに最終状態へ切り替えます。
    /// </summary>
    /// <remarks>停止中は内蔵の面を表示できないため、保存値が BMS_PLAYER でも実効は画像です。</remarks>
    [TestMethod]
    [DataRow(PlayerPanelExpandedView.SOUND_ONLY, true, true)]
    [DataRow(PlayerPanelExpandedView.SOUND_ONLY, false, true)]
    [DataRow(PlayerPanelExpandedView.BMS_PLAYER, false, false)]
    public void ImageSurfaceOpenAndCloseAnimateOnlyForSoundOnly(PlayerPanelExpandedView view, bool playing, bool expectAnimation)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "panel-animated.bms", 120, 4);
        (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore
            {
                SinglePlay = true,
                PlayerPanelState = PlayerPanelState.TITLE_LARGE,
                PlayerPanelExpandedView = view
            };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var panelView = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 600 };
            var window = new Window { Content = new AdornerDecorator { Child = panelView }, Width = 1000, Height = 640 };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                if (playing)
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panelView.RequestPlaybackFromPlayButton(), "panel-animated-start");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                Assert.AreEqual(PlayerPanelSurface.TitleImage, panelView.EffectivePlayerPanelState);
                var compact = (Button)panelView.FindName("buttonBMSPlayerControlsRotatePanelState2");

                Click(compact);
                var closed = PanelSample.Read(panelView);
                Assert.AreEqual(expectAnimation, closed.Animated, "閉じる操作のアニメーションは音声のみの表示だけで使います。");
                Assert.AreEqual(CompactHeight, panelView.ReadLocalValue(FrameworkElement.HeightProperty), "基本値は最終値です。");
                Click(compact);
                var opened = PanelSample.Read(panelView);
                Assert.AreEqual(expectAnimation, opened.Animated, "開く操作のアニメーションは音声のみの表示だけで使います。");
                Assert.AreNotEqual(CompactHeight, panelView.ReadLocalValue(FrameworkElement.HeightProperty));
            }
            finally { ClosePanel(panel, panelView, previousDispatcher); }
        });
    }

    /// <summary>
    /// 自動でパネルを開閉する設定がオンのとき、内蔵再生の準備完了で閉じていたパネルが開き、開閉ボタンで閉じて開き直すと再生が止まっても開いたままです。
    /// </summary>
    /// <remarks>実パネルの開閉ボタンを通し、ViewModel の自動開閉と画面の遷移の接続を確認します。</remarks>
    [TestMethod]
    public void AutomaticToggleOpensTheClosedPanelAndTheUserOwnsItAfterwards()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "panel-auto.bms", 120, 4);
        (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore
            {
                SinglePlay = true,
                PlayerPanelState = PlayerPanelState.TITLE_SMALL,
                PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY,
                AutoTogglePlayerPanel = true
            };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 600 };
            var window = new Window { Content = new AdornerDecorator { Child = view }, Width = 1000, Height = 640 };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                var compact = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState2");
                Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "panel-auto-start");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState, "準備完了で自動的に開きます。");
                Assert.AreEqual(PlayerPanelSurface.TitleImage, view.EffectivePlayerPanelState, "音声のみの表示です。");

                Click(compact);
                Click(compact);
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StopPlayback(), "panel-auto-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, settings.PlayerPanelState, "利用者が操作した一続きは、終わっても閉じません。");
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>
    /// 拡大時の表示が BMS_PLAYER で自動で開いた一続きが停止で終わると、譜面面が先に消えた後の自動の閉じる操作でも、
    /// アニメーションを使わずに最終状態へ切り替えます。
    /// </summary>
    /// <remarks>停止の通知と自動の閉じる操作を実パネルで受け、題名の移動や高さの段階的な変化が出ないことを確認します。</remarks>
    [TestMethod]
    public void AutomaticCloseAfterChartPlaybackSwitchesImmediately()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "panel-auto-close.bms", 120, 4);
        (InternalBMSAutoPlayerSoundOnly? player, PlaybackPracticeTestSupport.SeekClockPlayer _) = PlaybackPracticeTestSupport.CreateSeekPlayer(path);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore
            {
                SinglePlay = true,
                PlayerPanelState = PlayerPanelState.TITLE_SMALL,
                PlayerPanelExpandedView = PlayerPanelExpandedView.BMS_PLAYER,
                AutoTogglePlayerPanel = true
            };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 600 };
            var window = new Window { Content = new AdornerDecorator { Child = view }, Width = 1000, Height = 640 };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "panel-auto-close-start");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState, "自動で開いて譜面を表示します。");
                Assert.IsFalse(PanelSample.Read(view).Animated, "譜面を表示する自動の開く操作にアニメーションはありません。");

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StopPlayback(), "panel-auto-close-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var closed = PanelSample.Read(view);
                Assert.AreEqual(PlayerPanelSurface.CompactImage, view.EffectivePlayerPanelState, "一続きの終わりに自動で閉じます。");
                Assert.IsFalse(closed.Animated, "譜面の再生後の自動の閉じる操作にアニメーションはありません。");
                Assert.AreEqual(CompactHeight, closed.Height);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>開閉の遷移で変わり得る表示値の組です。値が等しければ、同じ状態を観測したことになります。</summary>
    private readonly record struct PanelSample(
        double Height, bool Animated, double BlurRadius, Thickness TitleMargin, double BannerOpacity, Visibility ChartHost, Visibility LargeTitle)
    {
        internal static PanelSample Read(PlaybackPanelView view)
        {
            var title = (FrameworkElement)view.FindName("gridBMSPlayerTitlePanel");
            var banner = (FrameworkElement)view.FindName("gridBMSPlayerControlsBanner");
            var blur = (BlurEffect)((UIElement)view.FindName("gridBMSPlayerImage")).Effect;
            // アニメーションの時計は最初の描画の刻みで有効になるため、時計の保持（HasAnimatedProperties）も併せて観測します。
            bool animated = view.HasAnimatedProperties || title.HasAnimatedProperties || banner.HasAnimatedProperties || blur.HasAnimatedProperties
                || DependencyPropertyHelper.GetValueSource(view, FrameworkElement.HeightProperty).IsAnimated
                || DependencyPropertyHelper.GetValueSource(title, FrameworkElement.MarginProperty).IsAnimated
                || DependencyPropertyHelper.GetValueSource(banner, UIElement.OpacityProperty).IsAnimated
                || DependencyPropertyHelper.GetValueSource(blur, BlurEffect.RadiusProperty).IsAnimated;
            return new PanelSample(view.Height, animated, blur.Radius, title.Margin, banner.Opacity,
                ((UIElement)view.FindName("gridInternalPlayerHost")).Visibility, ((UIElement)view.FindName("gridPlayerTitle")).Visibility);
        }
    }
}
