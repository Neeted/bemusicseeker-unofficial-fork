using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Livet.Commands;
using Ribbit.BMS;
using Ribbit.Math;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>同じ再生設定ポップアップで数値・方式・密度を続けて確定します。旧ファイルの既定、無効値・未確定・同値の保存抑止、実保存失敗からの表示復帰と全表示の既定復帰を検査します。</summary>
    [TestMethod]
    public void ViewerSettingsInOpenPopupCommitRestoreAndRejectInvalidText()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        string savedCopy = workspace.GetPath("settings-before-failure.config");
        Settings values = TestSettingsFactory.OpenSettings(path);
        values.uBMplayVolume = 27;
        values.Save();

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            using IDisposable culture = TestCultureScope.UseCulture("fr-FR");
            List<Exception> failures = [];
            PlaybackPanelViewModel panel = CreateViewerPanel(new FakeBmsPlayer(), new SettingsPlaybackSettingsStore(() => values),
                reportSettingsSaveFailure: failures.Add);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var settingsButton = (Button)view.FindName("playerSettingsButton");
                Click(settingsButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var widthField = (PlaybackViewerNumberInput)editor.FindName("KeyWidth");
                TextBox width = widthField.TextEditor;
                var increaseWidth = (Button)widthField.FindName("IncreaseButton");
                var decreaseWidth = (Button)widthField.FindName("DecreaseButton");
                var mode = (ComboBox)editor.FindName("ViewerMode");
                var seek = (ComboBox)editor.FindName("SeekDisplay");
                var timing = (ComboBox)editor.FindName("BmsTimingMode");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");

                Assert.AreEqual("22", width.Text);
                Assert.AreEqual(0, mode.SelectedIndex);
                Assert.AreEqual(1, seek.SelectedIndex);
                Assert.AreEqual(0, timing.SelectedIndex);

                string fractional = 21.5.ToString(CultureInfo.CurrentCulture);
                width.Text = fractional;
                Assert.AreEqual(22d, surface.Settings.KeyWidth);
                PressKey(width, Key.Enter);
                mode.SelectedIndex = 1;
                seek.SelectedIndex = 1;
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(21.5, surface.Settings.KeyWidth);
                Assert.AreEqual(PlaybackChartViewerMode.Time, surface.Settings.Mode);
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);

                width.Text = "65";
                Click(decreaseWidth);
                Assert.AreEqual("65", width.Text, "範囲外の入力は、候補が範囲内でも増減では確定しません。");
                PressKey(width, Key.Enter);
                Assert.AreEqual(fractional, width.Text);
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);

                width.Text = "64";
                Click(increaseWidth);
                Assert.AreEqual("64", width.Text, "範囲を超える増加では編集中の文字列を保ちます。");
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);
                width.Text = "invalid";
                Assert.IsTrue(PressKey(width, Key.Down));
                Assert.AreEqual("invalid", width.Text);
                width.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, width));
                Assert.AreEqual(fractional, width.Text, "通常の離脱時は従来の表示値へ戻します。");

                Assert.IsTrue(PressKey(width, Key.Up));
                Assert.AreEqual("22,5", width.Text);
                AssertViewerSettingsFromDisk(path, 22.5, PlaybackChartViewerMode.Time, density: true);
                var unfocusedWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                Assert.IsFalse(width.IsKeyboardFocused);
                width.RaiseEvent(unfocusedWheel);
                Assert.IsFalse(unfocusedWheel.Handled);
                Assert.AreEqual("22,5", width.Text);
                Assert.IsTrue(widthField.ApplyWheel(editorHasFocus: true, delta: -240));
                Assert.AreEqual(fractional, width.Text, "ホイール一操作を1の減少として扱います。");
                AssertViewerSettingsFromDisk(path, 21.5, PlaybackChartViewerMode.Time, density: true);

                File.Move(path, savedCopy);
                Directory.CreateDirectory(path);
                try
                {
                    width.Text = fractional;
                    PressKey(width, Key.Enter);
                    Assert.IsEmpty(failures);
                    width.Text = "31";
                    Click(increaseWidth);
                    Assert.HasCount(1, failures);
                    Assert.AreEqual(fractional, width.Text);
                    Assert.AreEqual(21.5, surface.Settings.KeyWidth);
                    timing.SelectedIndex = 1;
                    Assert.HasCount(2, failures);
                    Assert.AreEqual(0, timing.SelectedIndex);
                    Assert.AreEqual(BmsPlaybackTimingMode.Standard, values.InternalBmsPlaybackTimingMode);
                    Assert.IsTrue(popup.IsOpen);
                }
                finally
                {
                    Directory.Delete(path);
                    File.Move(savedCopy, path);
                }

                Assert.IsTrue(PressKey(width, Key.Up));
                Click(settingsButton);
                Assert.IsFalse(popup.IsOpen);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Click(settingsButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("22,5", width.Text, "再度開くと直前の保存値を読み込みます。");
                timing.SelectedIndex = 1;
                seek.SelectedIndex = 0;
                AssertViewerSettingsFromDisk(path, 22.5, PlaybackChartViewerMode.Time, density: false);
                Click((Button)editor.FindName("ResetViewer"));
                Assert.AreEqual(1, timing.SelectedIndex);
                Assert.AreEqual(1, seek.SelectedIndex);
                Assert.AreEqual(BmsPlaybackTimingMode.Lr2, TestSettingsFactory.OpenSettings(path).InternalBmsPlaybackTimingMode);
                AssertViewerSettingsFromDisk(path, 22, PlaybackChartViewerMode.Game, density: true);
                Assert.AreEqual(22d, surface.Settings.KeyWidth);
                Assert.IsTrue(popup.IsOpen);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>標準シークの小型・画像面で、索引なしにReadyのDP・PMSを設定欄へ反映します。実配置の数値指定への引継ぎ、保存障害時の維持、次曲で使用する鍵数、停止時の空表示を確認します。</summary>
    /// <remarks>実Popupの操作から、実設定ファイルと表示欄の対応を確認します。再抽選と描画の対応は表示面を使う別のケースで確認します。</remarks>
    [TestMethod]
    public void ViewerSettingsFollowTheAdoptedChartWithoutPreparingHiddenSurfaces()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string settingsPath = workspace.GetPath("user.config");
        string savedCopy = workspace.GetPath("settings-before-arrangement-failure.config");
        string dp = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "double.bms", 120, 0);
        string pms = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "popn.pms", 120, 0);
        int preparations = 0;
        PlaybackChart TestChart(string path, string hint, PlaybackLaneMode mode) => CreateChart(path, hint, _ =>
        {
            Interlocked.Increment(ref preparations);
            return ChartDisplay(mode);
        }, hint);
        PlaybackChart first = TestChart(dp, "beat-14k", PlaybackLaneMode.Beat14);
        PlaybackChart second = TestChart(pms, "popn-9k", PlaybackLaneMode.Popn9);
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        Settings values = TestSettingsFactory.OpenSettings(settingsPath);
        values.SinglePlayMode = true;
        values.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            path => string.Equals(path, dp, StringComparison.OrdinalIgnoreCase) ? first : second);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new SettingsPlaybackSettingsStore(() => values);
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                UseDensity = false,
                Chart = PlaybackChartViewerSettings.Default with
                {
                    Left = new() { Arrangement = PlaybackChartViewerArrangement.Mirror, Keys7 = "2345671", Keys9 = "234567891" },
                    Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom, Keys7 = "7654321" },
                },
            });
            List<Exception> failures = [];
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings,
                [ChartTestValues.Empty() with { Path = dp }, ChartTestValues.Empty() with { Path = pms }], failures.Add);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                Click((Button)view.FindName("playerSettingsButton"));
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var left = (TextBox)editor.FindName("LeftSequence");
                var right = (TextBox)editor.FindName("RightSequence");
                var leftArrangement = (ComboBox)editor.FindName("LeftArrangement");
                var rightArrangement = (ComboBox)editor.FindName("RightArrangement");
                var rightReroll = (Button)editor.FindName("RightReroll");
                bool Visible(string name) => ((FrameworkElement)editor.FindName(name)).IsVisible;
                PlaybackChartViewerSettings StoredChart() =>
                    new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(settingsPath)).LoadViewerPreferences().Chart;
                void CheckSettings(string? leftSequence, string? rightSequence, bool scratchWidth)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen);
                    Assert.IsFalse(((FrameworkElement)view.FindName("gridInternalPlayerHost")).IsVisible);
                    Assert.IsFalse(((FrameworkElement)view.FindName("viewerDensitySurface")).IsVisible);
                    Assert.AreEqual(rightSequence != null, Visible("FlipDouble"));
                    Assert.AreEqual(rightSequence != null, Visible("RightArrangementRow"));
                    Assert.AreEqual(leftSequence != null, left.IsVisible);
                    Assert.AreEqual(rightSequence != null, right.IsVisible);
                    Assert.AreEqual(leftSequence ?? "", left.Text);
                    Assert.AreEqual(rightSequence ?? "", right.Text);
                    Assert.AreEqual(scratchWidth, Visible("ScratchWidthRow"));
                    Assert.AreEqual(leftSequence is null, Visible("ScratchOnRight"));
                }

                CheckSettings(null, null, true);
                leftArrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                Assert.IsFalse(Visible("LeftReroll"));
                Assert.AreEqual("2345671", StoredChart().Left.Keys7);
                leftArrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Mirror;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "hidden-viewer-dp-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(first, panel.ViewerPlayback?.Chart);

                leftArrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                string firstRight = right.Text;
                CheckSettings("7654321", firstRight, true);
                Assert.AreEqual(7, firstRight.Length);
                Assert.IsTrue(right.IsReadOnly);
                Assert.IsTrue(rightReroll.IsEnabled);
                Assert.IsFalse(left.IsReadOnly);
                Assert.AreEqual("7654321", StoredChart().Left.Keys7);

                string rerolledRight;
                File.Move(settingsPath, savedCopy);
                Directory.CreateDirectory(settingsPath);
                try
                {
                    right.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, right));
                    Click(rightReroll);
                    rerolledRight = right.Text;
                    Assert.AreNotEqual(firstRight, rerolledRight);
                    Assert.IsEmpty(failures, "自動配置の離脱と再抽選は保存しません。");
                    rightArrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                    Assert.HasCount(1, failures);
                    Assert.AreEqual((int)PlaybackChartViewerArrangement.RotationalRandom, rightArrangement.SelectedIndex);
                    Assert.IsTrue(right.IsReadOnly);
                    CheckSettings("7654321", rerolledRight, true);
                }
                finally
                {
                    Directory.Delete(settingsPath);
                    File.Move(savedCopy, settingsPath);
                }

                rightArrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                Assert.IsFalse(right.IsReadOnly);
                CheckSettings("7654321", rerolledRight, true);
                Assert.AreEqual(rerolledRight, StoredChart().Right.Keys7);
                panel.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(1), "hidden-viewer-pms-ready");
                Assert.AreSame(second, panel.ViewerPlayback?.Chart);
                CheckSettings("234567891", null, false);
                Assert.AreEqual("7654321", StoredChart().Left.Keys7);
                Assert.AreEqual(rerolledRight, StoredChart().Right.Keys7);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.HandleStopButton(), "hidden-viewer-stop");
                CheckSettings(null, null, true);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
        Assert.AreEqual(0, Volatile.Read(ref preparations));
    }

    /// <summary>自動配置の数列は読み取り専用で選択・コピーでき、再抽選後の列を描画と数値指定へ引き継ぎます。数値指定の確定・棄却、行き先の鍵色、レーン外の短線も検査します。</summary>
    /// <remarks>実Popup操作と実描画の対応を確認します。再抽選の許容集合と片側の更新はCoreで検査します。</remarks>
    [TestMethod]
    public void ViewerCommitsNumericArrangementAndDrawsOutsideEventLines()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "arrangement.bms", 120, 0);
        File.AppendAllText(path, """

            #BPM01 150
            #SCROLL01 2
            #STOP01 48
            #00011:0000010000000000
            #00012:0000000100000000
            #00013:0001000000000000
            #00014:0000000001000000
            #00015:0000000000010000
            #00018:0000000000000100
            #00019:0000000000000001
            #00113:01
            #00108:01
            #001SC:01
            #00109:01
            #00411:01
            """);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                ShowBga = false,
                Chart = PlaybackChartViewerSettings.Default with
                {
                    Mode = PlaybackChartViewerMode.Time,
                    TimePixelsPerSecond = 80,
                    ViewHeight = 256,
                    NoteThickness = 1,
                    EventLineThickness = 8,
                },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 700 };
            var window = new Window { Content = view, Width = 800, Height = 650, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-arrangement-start");
                AwaitSurfaceData(surface);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-arrangement-pause");
                Assert.IsTrue(panel.IsPaused);
                Assert.AreEqual(256d, surface.ActualHeight, 0.01);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var arrangement = (ComboBox)editor.FindName("LeftArrangement");
                var sequence = (TextBox)editor.FindName("LeftSequence");
                var reroll = (Button)editor.FindName("LeftReroll");
                arrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Random;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(sequence.IsReadOnly);
                Assert.IsTrue(reroll.IsVisible);
                string first = sequence.Text;
                sequence.SelectAll();
                Assert.AreEqual(first, sequence.SelectedText);
                Assert.IsTrue(ApplicationCommands.Copy.CanExecute(null, sequence));

                PlaybackViewerPreferences beforeReroll = settings.LoadViewerPreferences();
                Click(reroll);
                string second = sequence.Text;
                Assert.AreNotEqual(first, second);
                Assert.AreEqual(beforeReroll, settings.LoadViewerPreferences());

                int moved = Enumerable.Range(0, first.Length).First(column => first[column] != second[column]);
                int key = second[moved] - '1';
                double[] noteSeconds = [0.5, 0.75, 0.25, 1, 1.25, 1.5, 1.75];
                int[] columnOffsets = [45, 69, 88, 112, 131, 155, 174];
                double chartLeft = (surface.ActualWidth - 198) / 2;
                Color color = moved % 2 == 0 ? Color.FromRgb(0xbe, 0xbe, 0xbe) : Color.FromRgb(0x50, 0x74, 0xfe);
                Seek(noteSeconds[key] - 0.125);
                AwaitViewerObservation(window, () => GeometryRects(surface, color).Any(rectangle =>
                    Math.Abs(rectangle.X - (chartLeft + columnOffsets[moved])) < 0.05 && Math.Abs(rectangle.Bottom - 246) < 0.05
                    && Math.Abs(rectangle.Width - (moved % 2 == 0 ? 22 : 17)) < 0.05 && Math.Abs(rectangle.Height - 1) < 0.05),
                    "viewer-reroll-drawn-key");

                // 正規の実配置を保存する場合も、既定値を表示するだけでなく確定値を記録します。
                arrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                Assert.AreEqual(second, sequence.Text);
                Assert.AreEqual(second, surface.Settings.Left.Keys7);
                Assert.IsFalse(sequence.IsReadOnly);
                arrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Normal;
                arrangement.SelectedIndex = (int)PlaybackChartViewerArrangement.Numeric;
                Assert.AreEqual("1234567", sequence.Text);
                Assert.AreEqual("1234567", surface.Settings.Left.Keys7);
                sequence.Text = "3157246";
                PressKey(sequence, Key.Enter);
                Assert.AreEqual("3157246", surface.Settings.Left.Keys7);
                sequence.Text = "3157244";
                sequence.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, sequence));
                Assert.AreEqual("3157246", sequence.Text);
                sequence.Text = "1357246";
                sequence.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, sequence));
                Assert.AreEqual("1357246", surface.Settings.Left.Keys7);
                popup.IsOpen = false;

                Seek(0.125);
                AwaitViewerObservation(window, () => GeometryRects(surface, Color.FromRgb(0x50, 0x74, 0xfe)).Any(rectangle =>
                    Math.Abs(rectangle.X - (chartLeft + 69)) < 0.05 && Math.Abs(rectangle.Bottom - 246) < 0.05
                    && Math.Abs(rectangle.Width - 17) < 0.05 && Math.Abs(rectangle.Height - 1) < 0.05), "viewer-numeric-second-key");

                Seek(2.075);
                AwaitViewerObservation(window, () =>
                    GeometryRects(surface, Colors.Lime).Any(rectangle => Math.Abs(rectangle.Left - (chartLeft + 198)) < 0.05
                        && Math.Abs(rectangle.Top - 254) < 0.05 && Math.Abs(rectangle.Height - 8) < 0.05)
                    && GeometryRects(surface, Colors.Yellow).Any(rectangle => Math.Abs(rectangle.Right - chartLeft) < 0.05
                        && Math.Abs(rectangle.Top - 254) < 0.05 && Math.Abs(rectangle.Height - 8) < 0.05)
                    && GeometryRects(surface, Colors.Magenta).Any(rectangle => Math.Abs(rectangle.Right - chartLeft) < 0.05
                        && Math.Abs(rectangle.Top - 254) < 0.05 && Math.Abs(rectangle.Height - 8) < 0.05),
                    "viewer-outside-partial-event-lines");
                Assert.IsFalse(GeometryRects(surface, Color.FromRgb(0x50, 0x74, 0xfe))
                    .Any(rectangle => Math.Abs(rectangle.Height - 1) < 0.05));
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }

            void Seek(double seconds)
            {
                var slider = (Slider)view.FindName("sliderPlayer");
                slider.ApplyTemplate();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                double thumbWidth = track.Thumb.ActualWidth;
                double x = thumbWidth / 2 + (track.ActualWidth - thumbWidth) * seconds / slider.Maximum;
                view.SeekFromPoint(track.TranslatePoint(new Point(x, track.ActualHeight / 2), slider));
            }
        });
    }

    /// <summary>全体設定と再生設定が別の入口で、実Popupのスキンだけが通常時にスクロールすることを確認します。狭い場合も末尾へ移動でき、開き直すと先頭から操作できます。</summary>
    [TestMethod]
    public void ViewerPopupScrollsChartSettingsAndKeepsPlaybackControlsVisible()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "practice-popup.bms", 30, 4);
        File.AppendAllText(path, "#00111:0001\n");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { PlayerVolume = 30 };
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            int applicationSettingRequests = 0;
            var view = new PlaybackPanelView
            {
                DataContext = panel,
                SettingsCommand = new ViewModelCommand(() => applicationSettingRequests++)
            };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var playbackSettings = (Button)view.FindName("playerSettingsButton");
                Button applicationSettings = ((StackPanel)playbackSettings.Parent).Children.OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "OpenSettings");
                Assert.AreEqual("gear", applicationSettings.Content);
                Assert.AreEqual(20d, applicationSettings.FontSize);
                Assert.AreEqual("PlaybackSettings", AutomationProperties.GetAutomationId(playbackSettings));
                Assert.AreEqual(25d, playbackSettings.ActualWidth);
                Assert.AreEqual(25d, playbackSettings.ActualHeight);
                Assert.AreEqual(17d, playbackSettings.FontSize);
                var glyphs = (Grid)playbackSettings.Content;
                Assert.AreEqual("setup", glyphs.Children.OfType<TextBlock>().Single().Text);
                System.Windows.Shapes.Path arrow = glyphs.Children.OfType<System.Windows.Shapes.Path>().Single();
                Assert.AreEqual(6d, arrow.ActualWidth, 0.01);
                Assert.AreEqual(5d, arrow.ActualHeight, 0.01);
                Assert.AreEqual(new Thickness(13, 0, 0, 0), arrow.Margin);
                Assert.AreEqual(83.1384, arrow.Data.Bounds.Width, 0.01);
                Assert.AreEqual(72d, arrow.Data.Bounds.Height, 0.01);
                Assert.IsTrue(arrow.Data.FillContains(new Point(57.5692, 80)));
                Assert.IsFalse(arrow.Data.FillContains(new Point(24, 80)));
                Assert.AreEqual(playbackSettings.Foreground, arrow.Fill);

                ((IInvokeProvider)new ButtonAutomationPeer(applicationSettings)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(1, applicationSettingRequests);
                Assert.IsFalse(popup.IsOpen);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "playback-settings-start");
                // 選曲完了前に予約された曲長とシーク操作の通知を、画面の入力欄へ反映します。
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var practiceTime = TimeSpan.FromSeconds(1);
                var seekSlider = (Slider)view.FindName("sliderPlayer");
                Assert.IsNotNull(panel.ViewerPlayback, "内蔵プレイヤーがReadyになった曲を採用します。");
                Assert.IsTrue(panel.IsPlaying, "採用した曲を再生します。");
                Assert.IsGreaterThan(practiceTime, panel.CurrentlyPlayingDuration, "A点を設定できる曲長を取得します。");
                Assert.IsTrue(seekSlider.IsVisible, "実シークバーを表示します。");
                Assert.IsTrue(seekSlider.IsEnabled, "実シークバーの入力を受け付けます。");
                Assert.IsGreaterThan(practiceTime.TotalSeconds, seekSlider.Maximum, "実シークバーに曲長を反映します。");
                panel.TogglePause();
                Assert.IsTrue(panel.IsPaused);
                panel.CurrentlyPlayingTime = practiceTime;
                Assert.AreEqual(practiceTime, panel.CurrentlyPlayingTime, "A点の基準時刻へのシークが受理されます。");

                var frame = (Border)popup.Child;
                Assert.IsTrue(double.IsFinite(frame.MaxHeight));
                // ネイティブのPopupを小さく保ちながら、枠内の論理座標では広い配置を実測します。
                frame.SetCurrentValue(FrameworkElement.MaxHeightProperty, 1200d);
                frame.LayoutTransform = new ScaleTransform(0.25d, 0.25d);
                Click(playbackSettings);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(1, applicationSettingRequests);
                var outer = (ScrollViewer)view.FindName("playerSettingsScroll");
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var skin = (ScrollViewer)editor.FindName("SkinSettingsScroll");
                var skinItems = (StackPanel)skin.Content;
                ScrollContentPresenter outerViewport = GetViewport(outer);
                ScrollContentPresenter skinViewport = GetViewport(skin);
                Assert.AreEqual(Visibility.Collapsed, outer.ComputedVerticalScrollBarVisibility);
                Assert.AreEqual(Visibility.Collapsed, outer.ComputedHorizontalScrollBarVisibility);
                Assert.AreEqual(Visibility.Visible, skin.ComputedVerticalScrollBarVisibility);
                Assert.AreEqual(Visibility.Collapsed, skin.ComputedHorizontalScrollBarVisibility);
                Assert.AreEqual(230d, skin.ActualHeight, 0.05);
                var bar = (ScrollBar)skin.Template.FindName("PART_VerticalScrollBar", skin);
                Rect barBounds = BoundsIn(bar, frame);
                Assert.AreEqual(frame.ActualWidth - frame.BorderThickness.Right, barBounds.Right, 0.05);
                Assert.AreEqual(16d, barBounds.Width, 0.05);
                Assert.IsLessThanOrEqualTo(barBounds.Left + 0.05, BoundsIn(skinItems, frame).Right,
                    "スキン項目が右端のバーに重なりません。");

                static ScrollContentPresenter GetViewport(ScrollViewer viewer) =>
                    (ScrollContentPresenter)viewer.Template.FindName("PART_ScrollContentPresenter", viewer);

                static Rect BoundsIn(FrameworkElement element, Visual parent) =>
                    element.TransformToAncestor(parent).TransformBounds(new Rect(element.RenderSize));

                static void AssertInView(FrameworkElement element, FrameworkElement region)
                {
                    Rect bounds = BoundsIn(element, region);
                    Assert.IsTrue(element.IsVisible && bounds.Height > 0, element.Name);
                    Assert.IsGreaterThanOrEqualTo(-0.05d, bounds.Top, element.Name);
                    Assert.IsLessThanOrEqualTo(region.ActualHeight + 0.05, bounds.Bottom, element.Name);
                }

                static void Wheel(UIElement element, int delta)
                {
                    var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                    {
                        RoutedEvent = Mouse.PreviewMouseWheelEvent,
                    };
                    element.RaiseEvent(wheel);
                    if (!wheel.Handled)
                    {
                        wheel.RoutedEvent = Mouse.MouseWheelEvent;
                        element.RaiseEvent(wheel);
                    }

                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }

                var volume = (Slider)view.FindName("playerVolumeSlider");
                var setA = (Button)view.FindName("playerPracticeSetAButton");
                var setB = (Button)view.FindName("playerPracticeSetBButton");
                var previous = (Button)view.FindName("playerPracticePreviousMeasureButton");
                var next = (Button)view.FindName("playerPracticeNextMeasureButton");
                Control[] playbackControls =
                [
                    volume, setA, setB, previous, next,
                    (CheckBox)view.FindName("playerPracticeLoopCheckBox"),
                    (CheckBox)view.FindName("playerRepeatCheckBox"),
                    (CheckBox)view.FindName("playerFolderSkipCheckBox"),
                    (CheckBox)view.FindName("playerSinglePlayCheckBox")
                ];
                Assert.IsTrue(setA.IsEnabled, "A点を設定できます。");
                Assert.IsTrue(setB.IsEnabled, "B点を設定できます。");
                Assert.IsTrue(previous.IsEnabled, "前の小節へ移動できます。");
                Assert.IsTrue(next.IsEnabled, "次の小節へ移動できます。");
                foreach (string name in new[] { "ViewerMode", "SeekDisplay", "BmsTimingMode", "BgaAspectRatio" })
                {
                    var combo = (ComboBox)editor.FindName(name);
                    var row = (DockPanel)combo.Parent;
                    Label label = row.Children.OfType<Label>().Single();
                    Point labelRight = label.TranslatePoint(new Point(label.ActualWidth, 0), row);
                    Assert.AreEqual(8d, combo.TranslatePoint(new Point(), row).X - labelRight.X, 0.05, name);
                    Assert.AreSame(combo, label.Target);
                    AssertInView(combo, outerViewport);
                }

                var title = (TextBlock)editor.FindName("ViewerTitle");
                var viewerMode = (ComboBox)editor.FindName("ViewerMode");
                var scratch = (CheckBox)editor.FindName("ScratchOnRight");
                var arrangement = (ComboBox)editor.FindName("LeftArrangement");
                var skinTitle = (TextBlock)editor.FindName("SkinTitle");
                var first = (PlaybackViewerNumberInput)editor.FindName("KeyWidth");
                var glow = (CheckBox)editor.FindName("ShowHitGlow");
                var reset = (Button)editor.FindName("ResetViewer");
                FrameworkElement[] ordered =
                [
                    playbackControls[^1], title, viewerMode, scratch, arrangement, skinTitle, skin, reset,
                ];
                for (int i = 1; i < ordered.Length; i++)
                {
                    Assert.IsLessThanOrEqualTo(BoundsIn(ordered[i], frame).Top + 0.05, BoundsIn(ordered[i - 1], frame).Bottom,
                        ordered[i].Name);
                }

                FrameworkElement[] fixedItems = [.. playbackControls, title, viewerMode, arrangement, skinTitle, reset];
                double[] fixedTops = fixedItems.Select(item => BoundsIn(item, frame).Top).ToArray();
                foreach (FrameworkElement item in fixedItems)
                {
                    Assert.IsFalse(skin.IsAncestorOf(item), item.Name);
                    AssertInView(item, outerViewport);
                }

                Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(frame));
                Assert.IsTrue(reset.Focusable && reset.IsTabStop);
                AssertInView(first, skinViewport);
                Assert.IsGreaterThan(skinViewport.ActualHeight, BoundsIn(glow, skinViewport).Top);
                skin.ScrollToBottom();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertInView(glow, skinViewport);
                for (int i = 0; i < fixedItems.Length; i++)
                {
                    AssertInView(fixedItems[i], outerViewport);
                    Assert.AreEqual(fixedTops[i], BoundsIn(fixedItems[i], frame).Top, 0.05, fixedItems[i].Name);
                }

                Slider.IncreaseSmall.Execute(null, volume);
                Assert.AreEqual(31, settings.PlayerVolume);
                ((IInvokeProvider)new ButtonAutomationPeer(setA)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(practiceTime, panel.LoopStart);

                // 固定部には実際に表示された高さを割り当て、スキンだけを縮めます。
                double fixedHeight = frame.ActualHeight - skin.ActualHeight;
                frame.SetCurrentValue(FrameworkElement.MaxHeightProperty, fixedHeight + 120d);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(120d, skin.ActualHeight, 0.05);
                Assert.AreEqual(0d, outer.ScrollableHeight, 0.05);
                AssertInView(volume, outerViewport);
                AssertInView(reset, outerViewport);

                frame.ClearValue(FrameworkElement.LayoutTransformProperty);
                frame.SetCurrentValue(FrameworkElement.MaxHeightProperty, 240d);
                frame.SetCurrentValue(FrameworkElement.MinWidthProperty, 0d);
                frame.SetCurrentValue(FrameworkElement.MaxWidthProperty, 172d);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(Visibility.Visible, outer.ComputedVerticalScrollBarVisibility);
                Assert.AreEqual(Visibility.Visible, outer.ComputedHorizontalScrollBarVisibility);
                var numberField = (PlaybackViewerNumberInput)editor.FindName("BeatPixelsPerBeat");
                TextBox input = numberField.TextEditor;
                Assert.IsTrue(input.Focusable && input.IsTabStop);
                skin.ScrollToTop();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // 非アクティブのWindowではキーボードフォーカスが使うWPFの表示要求を発行します。
                input.BringIntoView();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsGreaterThan(0d, skin.VerticalOffset);
                Assert.IsGreaterThan(0d, outer.VerticalOffset);
                AssertInView(input, skinViewport);
                AssertInView(input, outerViewport);
                Rect inputBounds = BoundsIn(input, outerViewport);
                Assert.IsGreaterThanOrEqualTo(-0.05d, inputBounds.Left);
                Assert.IsLessThanOrEqualTo(outerViewport.ActualWidth + 0.05, inputBounds.Right);
                Assert.IsTrue(PressKey(input, Key.Up));
                Assert.AreEqual(65d, settings.LoadViewerPreferences().Chart.BeatPixelsPerBeat);

                skin.ScrollToBottom();
                double nearBottom = outer.ScrollableHeight - 12d;
                outer.ScrollToVerticalOffset(nearBottom);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertInView(glow, outerViewport);
                Wheel(glow, -120);
                Assert.IsGreaterThan(nearBottom, outer.VerticalOffset, "スキンの末端ではホイールで外側を移動できます。");
                reset.BringIntoView();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertInView(reset, outerViewport);

                Click(playbackSettings);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Click(playbackSettings);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(0d, outer.VerticalOffset, 0.05);
                Assert.AreEqual(0d, outer.HorizontalOffset, 0.05);
                Assert.AreEqual(0d, skin.VerticalOffset, 0.05);
                AssertInView(volume, outerViewport);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>19の欄で共通の上下ボタンが選んだ項目だけを増減し、編集欄の枠内に収まることを実Popupで確認します。</summary>
    [TestMethod]
    public void ViewerNumberButtonsChangeEachChartAndBackgroundSetting()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        Settings values = TestSettingsFactory.OpenSettings(path);
        PlaybackChartViewerSettings initial = PlaybackChartViewerSettings.Default;
        (string Name, PlaybackChartViewerSettings Expected, bool DecreaseFirst)[] edits =
        [
            ("KeyWidth", initial with { KeyWidth = 23 }, false),
            ("BlackKeyWidth", initial with { BlackKeyWidth = 18 }, false),
            ("ScratchWidth", initial with { ScratchWidth = 42 }, false),
            ("NoteWidthPercent", initial with { NoteWidthPercent = 99 }, true),
            ("NoteThickness", initial with { NoteThickness = 5 }, false),
            ("LaneLineThickness", initial with { LaneLineThickness = 3 }, false),
            ("MeasureLineThickness", initial with { MeasureLineThickness = 2 }, false),
            ("EventLineThickness", initial with { EventLineThickness = 2 }, false),
            ("JudgmentLineThickness", initial with { JudgmentLineThickness = 5 }, false),
            ("ViewHeight", initial with { ViewHeight = 322 }, false),
            ("JudgmentPercent", initial with { JudgmentPercent = 99 }, true),
            ("GameTravelMilliseconds", initial with { GameTravelMilliseconds = 501 }, false),
            ("TimePixelsPerSecond", initial with { TimePixelsPerSecond = 257 }, false),
            ("BeatPixelsPerBeat", initial with { BeatPixelsPerBeat = 65 }, false),
            ("BeatDoubleGap", initial with { BeatDoubleGap = 43 }, false),
            ("BombDiameter", initial with { BombDiameter = 101 }, false),
            ("KeyBeamLength", initial with { KeyBeamLength = 256 }, false),
            ("JudgmentOffsetY", initial with { JudgmentOffsetY = 1 }, false),
            ("JudgmentScalePercent", initial with { JudgmentScalePercent = 101 }, false),
        ];
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            PlaybackPanelViewModel panel = CreateViewerPanel(new FakeBmsPlayer(), new SettingsPlaybackSettingsStore(() => values));
            var view = new PlaybackPanelView { DataContext = panel };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var skin = (ScrollViewer)editor.FindName("SkinSettingsScroll");
                foreach ((string? name, PlaybackChartViewerSettings? expected, bool decreaseFirst) in edits)
                {
                    var field = (PlaybackViewerNumberInput)editor.FindName(name);
                    Assert.IsTrue(skin.IsAncestorOf(field), name);
                    var increase = (Button)field.FindName("IncreaseButton");
                    var decrease = (Button)field.FindName("DecreaseButton");
                    TextBox input = field.TextEditor;
                    Assert.AreSame(input, ((DockPanel)field.Parent).Children.OfType<Label>().Single().Target);
                    foreach (Button button in new[] { increase, decrease })
                    {
                        Point start = button.TranslatePoint(new Point(), input);
                        Assert.IsFalse(button.Focusable || button.IsTabStop, name);
                        Assert.IsGreaterThan(0, button.ActualHeight, name);
                        // スクロール領域を経由する座標変換の浮動小数点誤差を許容します。
                        const double inset = 2 - 1e-8;
                        Assert.IsGreaterThanOrEqualTo(inset, start.X, name);
                        Assert.IsGreaterThanOrEqualTo(inset, start.Y, name);
                        Assert.IsLessThanOrEqualTo(input.ActualWidth - inset, start.X + button.ActualWidth, name);
                        Assert.IsLessThanOrEqualTo(input.ActualHeight - inset, start.Y + button.ActualHeight, name);
                        Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)), name);
                    }

                    Click(decreaseFirst ? decrease : increase);
                    Assert.AreEqual(expected, ReadSavedChart(), name);
                    Click(decreaseFirst ? increase : decrease);
                    Assert.AreEqual(initial, ReadSavedChart(), name);
                }

                foreach ((string name, string invalid) in new[]
                {
                    ("BeatDoubleGap", "-1"),
                    ("BombDiameter", "0"),
                    ("KeyBeamLength", "1081"),
                    ("JudgmentOffsetY", "-1081"),
                    ("JudgmentScalePercent", "24"),
                })
                {
                    var field = (PlaybackViewerNumberInput)editor.FindName(name);
                    field.TextEditor.Text = invalid;
                    PressKey(field.TextEditor, Key.Enter);
                    Assert.AreEqual(initial, ReadSavedChart(), name);
                    Assert.AreNotEqual(invalid, field.TextEditor.Text, name);
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });

        PlaybackChartViewerSettings ReadSavedChart() =>
            new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences().Chart;
    }

    /// <summary>Readyを通過した実パネルは祖先の非表示・最小化・切離しの間に時計を読まず、各復帰後の赤線を現在位置へ進めます。</summary>
    [TestMethod]
    public void ViewerReadsTheClockOnlyDuringVisibleConnection()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "visible.bms", 120, 0);
        PlaybackChart chart = CreateChart(path, "visible", _ => ChartDisplay(PlaybackLaneMode.Beat7));
        var clock = new ManualPlaybackTimestamp();
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult()
        };
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            int displayReads = 0;
            var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
                autoPlayerFactory: _ => new ViewerClockPlayer(chart, () =>
                {
                    if (dispatcher.CheckAccess()) { displayReads++; }
                    return clock.Read();
                }));
            PlaybackPanelViewModel panel = CreateViewerPanel(player, new InMemoryPlaybackSettingsStore { SinglePlay = true },
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 400 };
            var container = new Grid { Children = { view } };
            var window = new Window { Content = container, Width = 760, Height = 540, ShowInTaskbar = false, ShowActivated = false };
            // 最小化した窓と同じDispatcherで、実Renderingの境界を引き続き観測します。
            var presentation = new Window { Width = 120, Height = 80, Content = new Border { Background = Brushes.Black } };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = dispatcher;
                scope.ShowAndWaitForContentRendered(presentation);
                scope.ShowAndWaitForContentRendered(window);
                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-visibility-ready");
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");
                AwaitViewerObservation(window, () => density.IsVisible && displayReads > 0, "viewer-visible-clock");
                AssertDensityPositionLine(window, slider, density, playback, 0d);

                container.Visibility = Visibility.Collapsed;
                AssertNoClockRead("viewer-ancestor-hidden");
                container.Visibility = Visibility.Visible;
                AssertDensityPositionLine(window, slider, density, playback, 4d);

                window.WindowState = WindowState.Minimized;
                AssertNoClockRead("viewer-minimized");
                window.WindowState = WindowState.Normal;
                AwaitViewerObservation(window, () => window.WindowState == WindowState.Normal && density.IsVisible,
                    "viewer-window-restored");
                AssertDensityPositionLine(window, slider, density, playback, 8d);

                container.Children.Remove(view);
                AwaitViewerObservation(presentation, () => !view.IsLoaded, "viewer-unloaded");
                AssertNoClockRead("viewer-disconnected");
                container.Children.Add(view);
                AwaitViewerObservation(window, () => view.IsLoaded && density.IsVisible, "viewer-reconnected");
                Assert.AreSame(playback, panel.ViewerPlayback);
                AssertDensityPositionLine(window, slider, density, playback, 12d);
            }
            finally
            {
                ClosePanel(panel, view, previousDispatcher);
            }

            void AssertNoClockRead(string stage)
            {
                int before = displayReads;
                clock.Advance(TimeSpan.FromSeconds(4));
                AwaitViewerObservation(presentation, () => true, stage);
                Assert.AreEqual(before, displayReads, stage);
            }
        });
    }

    /// <summary>画像面のままでは索引を作らず、同じ入力を同じラッパーで開始し直しても旧世代の遅い結果を採用しません。索引準備中も現曲の時計と実Trackで密度シークを使えます。索引到着後は大小どちらでも同秒内の別位置と音の余白へシークできます。</summary>
    /// <remarks>出力だけを置換します。Ready、実BMSAutoPlayerの時計、画面の描画・Track・二方向Bindingは製品経路です。索引の完了順を採用譜面のデータ生成で制御します。</remarks>
    [TestMethod]
    public void ViewerAdoptsOnlyReadyGenerationAndSharesTheDensityTrack()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "same.bms", 120, 0);
        var oldPrepareEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondOutputReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondOutputObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNew = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart first = CreateChart(path, "first", token =>
        {
            oldPrepareEntered.TrySetResult(token);
            try
            {
                releaseOld.Task.GetAwaiter().GetResult();
                return ChartDisplay(PlaybackLaneMode.Beat5);
            }
            finally { oldPrepareEnded.TrySetResult(); }
        }, modeHint: "beat-5k");
        PlaybackChart second = CreateChart(path, "second", _ =>
        {
            newPrepareEntered.TrySetResult();
            try
            {
                releaseNew.Task.GetAwaiter().GetResult();
                return ChartDisplay(PlaybackLaneMode.Beat7);
            }
            finally { newPrepareEnded.TrySetResult(); }
        });
        int starts = 0;
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () =>
            {
                if (Volatile.Read(ref starts) == 1)
                {
                    outputObserved.TrySetResult();
                    return outputReady.Task;
                }

                secondOutputObserved.TrySetResult();
                return secondOutputReady.Task;
            },
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(Interlocked.Increment(ref starts) == 1 ? first : second));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            Task start = Task.CompletedTask;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                var host = (FrameworkElement)view.FindName("gridInternalPlayerHost");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");

                var controls = (DockPanel)slider.Parent;
                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(slider.IsVisible || density.IsVisible);
                Assert.AreEqual(30d, controls.ActualHeight);

                start = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(outputObserved.Task, start, "viewer-first-before-ready"), "viewer-first-before-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(slider.IsVisible || slider.IsEnabled);
                Assert.IsTrue(density.IsVisible);
                Assert.AreEqual(62d, controls.ActualHeight);
                Assert.AreEqual(32d, density.ActualHeight);
                Assert.IsNull(density.Data);
                AssertDensityBackgroundWithoutBars(density, hasPosition: false);
                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = false });
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsFalse(oldPrepareEntered.Task.IsCompleted);
                outputReady.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-first-ready");
                PlaybackViewerPlayback? previous = panel.ViewerPlayback;
                Assert.IsNotNull(previous);
                Assert.AreSame(first, previous.Chart);
                Assert.IsFalse(host.IsVisible);
                Assert.IsFalse(oldPrepareEntered.Task.IsCompleted);

                Click(face);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEntered.Task, "viewer-previous-preparation");
                Assert.IsTrue(host.IsVisible);
                Assert.IsNull(surface.Data);
                Assert.IsTrue(panel.IsPlaying, "譜面準備の終端を音声開始から待たない。");

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-pause-before-restart");
                AwaitViewerObservation(window, () => slider.IsVisible && density.IsVisible, "viewer-before-restart");
                Assert.IsTrue(panel.IsPaused);
                Assert.IsNull(density.Data);
                const double previousSeconds = 28.25;
                SeekOnDensityAndAssertPosition(window, view, slider, density, previous, previousSeconds);
                AssertDensityBackgroundWithoutBars(density);

                start = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(secondOutputObserved.Task, start, "viewer-second-before-ready"), "viewer-second-before-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(slider.IsVisible || slider.IsEnabled);
                Assert.IsTrue(density.IsVisible);
                Assert.AreEqual(62d, controls.ActualHeight);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                AssertDensityBackgroundWithoutBars(density, hasPosition: false);
                var bga = (PlaybackBgaSurface)view.FindName("viewerBgaSurface");
                Assert.IsTrue(host.IsVisible && surface.IsVisible && bga.IsVisible);
                Assert.AreEqual(366d, surface.ActualWidth, 1d, "準備中の7鍵幅には白鍵4本・黒鍵3本・皿と境界、左右の注記欄を含みます。");
                RenderTargetBitmap pending = RenderPlaybackWindow(window);
                AssertPixel(pending, surface.TranslatePoint(new Point(16, 16), window), Colors.Black);
                AssertPixel(pending, bga.TranslatePoint(new Point(16, 16), window), Colors.Black);
                secondOutputReady.SetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-same-file-next-generation");
                PlaybackViewerPlayback? current = panel.ViewerPlayback;
                Assert.IsNotNull(current);
                Assert.AreSame(second, current.Chart);
                Assert.AreNotEqual(previous.Generation, current.Generation);
                Assert.IsNull(surface.Data);
                Assert.IsTrue(oldPrepareEntered.Task.Result.IsCancellationRequested);
                Assert.IsFalse(newPrepareEntered.Task.IsCompleted);
                releaseOld.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEntered.Task, "viewer-new-preparation-after-cancel");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-pause");
                Assert.IsTrue(panel.IsPaused);
                AwaitViewerObservation(window, () => slider.IsVisible && density.IsVisible, "viewer-new-density-before-index");
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                double newSeconds = current.CurrentTime.TotalSeconds;
                Assert.IsGreaterThan(1d, Math.Abs(previousSeconds - newSeconds));
                AssertDensityPositionLine(window, slider, density, current, newSeconds);
                SeekOnDensityAndAssertPosition(window, view, slider, density, current, 3.75);
                AssertDensityBackgroundWithoutBars(density);

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = false });
                releaseNew.TrySetResult();
                AwaitSurfaceData(surface);
                Assert.AreEqual(PlaybackLaneMode.Beat7, surface.Data?.LaneMode);
                Assert.AreEqual(160d, host.ActualHeight, 1d, "一覧と操作帯に可用高を残す。");

                Assert.IsTrue(panel.IsPaused);
                AwaitViewerObservation(window, () => slider.IsVisible && slider.Maximum == 40d, "viewer-paused-seek");
                Assert.IsTrue(slider.IsVisible);
                Assert.AreEqual(40d, slider.Maximum);

                slider.ApplyTemplate();
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                var thumbChrome = (System.Windows.Shapes.Ellipse)track.Thumb.Template.FindName("ThumbChrome", track.Thumb);
                Border Rail(RepeatButton button) => (Border)button.Template.FindName("RailChrome", button);
                Border played = Rail(track.DecreaseRepeatButton);
                Border remaining = Rail(track.IncreaseRepeatButton);
                Point SeekPoint(double seconds) => DensitySeekPoint(slider, track, seconds, current.Duration.TotalSeconds);

                const double sampleSeconds = 13.125;
                void AssertSeekChrome(bool standard)
                {
                    Assert.AreSame(track, slider.Template.FindName("PART_Track", slider));
                    Assert.AreEqual(standard ? 1d : 0d, thumbChrome.Opacity);
                    Assert.AreEqual(standard ? 1d : 0d, played.Opacity);
                    Assert.AreEqual(standard ? 1d : 0d, remaining.Opacity);
                    Point InWindow(double seconds) => slider.TranslatePoint(SeekPoint(seconds), window);
                    RenderTargetBitmap frame = RenderPlaybackWindow(window);
                    AssertPixel(frame, InWindow(8), standard ? ((SolidColorBrush)played.Background).Color : Colors.Black);
                    AssertPixel(frame, InWindow(28), standard ? ((SolidColorBrush)remaining.Background).Color : Colors.Black);
                    AssertPixel(frame, InWindow(sampleSeconds), standard ? ((SolidColorBrush)thumbChrome.Fill).Color : Colors.Red);
                }
                view.SeekFromPoint(SeekPoint(sampleSeconds));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertSeekChrome(standard: true);

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(density.IsVisible);
                Assert.AreEqual(32d, density.ActualHeight, 0.05);
                Assert.IsNotNull(density.Data);
                Assert.AreEqual(62d, controls.ActualHeight);

                SeekOnDensityAndAssertPosition(window, view, slider, density, current, 0);
                SeekOnDensityAndAssertPosition(window, view, slider, density, current, 40);
                SeekOnDensityAndAssertPosition(window, view, slider, density, current, sampleSeconds);
                AssertSeekChrome(standard: false);

                Assert.AreEqual(controls.ActualWidth, density.ActualWidth, 0.05);
                Point densityOrigin = density.TranslatePoint(new Point(), slider);
                Assert.AreEqual(SeekPoint(0).X, densityOrigin.X, 0.05);
                Assert.AreEqual(SeekPoint(40).X, densityOrigin.X + density.ActualWidth, 0.05);
                void AssertDensityHitsSlider()
                {
                    foreach (double x in new[] { 1d, density.ActualWidth / 2, density.ActualWidth - 1 })
                    {
                        foreach (double y in new[] { 1d, 16d, 31d })
                        {
                            Point point = density.TranslatePoint(new Point(x, y), window);
                            var hit = window.InputHitTest(point) as Visual;
                            Assert.IsTrue(hit == slider || (hit != null && slider.IsAncestorOf(hit)),
                                $"密度バーの ({x}, {y}) の入力先は {hit?.GetType().Name} です。シークのSliderまたはその子要素を期待します。");
                        }
                    }
                }
                AssertDensityHitsSlider();
                view.SeekFromPoint(SeekPoint(1.125));
                Assert.AreEqual(1.125, current.CurrentTime.TotalSeconds, 0.0001);
                view.SeekDragFromPoint(SeekPoint(1.875));
                view.EndSeekDrag();
                Assert.AreEqual(1.875, current.CurrentTime.TotalSeconds, 0.0001);
                Slider.IncreaseSmall.Execute(null, slider);
                Assert.IsTrue(current.CurrentTime.TotalSeconds > 1.875);
                view.SeekFromPoint(SeekPoint(39.75));
                Assert.AreEqual(39.75, current.CurrentTime.TotalSeconds, 0.0001);
                Assert.IsTrue(panel.IsPaused);

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = false });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                view.SeekFromPoint(SeekPoint(sampleSeconds));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(density.IsVisible);
                AssertSeekChrome(standard: true);

                panel.CommitViewerPreferences(panel.ViewerPreferences with { UseDensity = true });
                panel.ToggleCompactPanel();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(host.IsVisible);
                Assert.IsTrue(density.IsVisible);
                AssertDensityHitsSlider();
                Assert.IsTrue(panel.PlayerPanelState.HasFlag(PlayerPanelState.BMS_PLAYER));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "viewer-stop");
                AwaitViewerObservation(window, () => !slider.IsVisible && !density.IsVisible, "viewer-stopped-seek");
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                Assert.AreEqual(30d, controls.ActualHeight);
            }
            finally
            {
                outputReady.TrySetResult();
                secondOutputReady.TrySetResult();
                releaseOld.TrySetResult();
                releaseNew.TrySetResult();
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-start-cleanup");
                    if (oldPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEnded.Task, "viewer-old-test-gate-cleanup"); }
                    if (newPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEnded.Task, "viewer-new-test-gate-cleanup"); }
                }
                finally { ClosePanel(panel, view, previousDispatcher); }
            }
        });
    }

    /// <summary>
    /// 設定を標準へ変えても、LR2の現曲の小節移動・A/B・折返し・先頭シークには現曲の時計を使います。
    /// 折返しで小節とコンボを復元し、新規開始で譜面と密度を標準へ切り替えます。
    /// </summary>
    /// <remarks>実ロードと無音出力で開始し、実パネルへ接続された譜面面と密度面から、異なる開始の時計を混ぜる誤りを検出します。</remarks>
    [TestMethod]
    public void ViewerAndDensityKeepTheCurrentTimingUntilANewStart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("timing.bms");
        // BPM25の1小節9.6秒を96等分し、0.5秒に未定義STOP、1秒に鍵を置きます。
        // LR2では50msだけ時計が戻ります。末尾の配置は操作中の自然終了を防ぎます。
        string TimingRow(int slot) => string.Concat(Enumerable.Range(0, 96).Select(index => index == slot ? "01" : "00"));
        File.WriteAllText(path, "#PLAYER 1\n#TITLE timing\n#BPM 25\n"
            + $"#00009:{TimingRow(5)}\n#00011:{TimingRow(10)}\n"
            + "#00111:01\n#00211:01\n#01011:01\n");
        Settings values = TestSettingsFactory.OpenSettings(workspace.GetPath("user.config"));
        values.InternalBmsPlaybackTimingMode = BmsPlaybackTimingMode.Lr2;
        values.PlayerPanelState = PlayerPanelState.BMS_PLAYER;
        values.SinglePlayMode = true;
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), new NullOutputPlaybackRuntime());

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new SettingsPlaybackSettingsStore(() => values);
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                UseDensity = true,
                Chart = PlaybackChartViewerSettings.Default with
                {
                    Mode = PlaybackChartViewerMode.Time,
                    TimePixelsPerSecond = 80,
                    JudgmentPercent = 75,
                    Left = new() { Arrangement = PlaybackChartViewerArrangement.Random },
                },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");

                PlaybackViewerPlayback lr2 = StartPausedAndWaitForData("viewer-timing-lr2");
                Seek(0.5);
                Assert.AreEqual(0.5, lr2.CurrentTime.TotalSeconds, 0.0001);
                AssertViewerClock(lr2.CurrentTime, 0.95, notesInFirstSecond: 1, notesInSecondSecond: 0);
                double laneX = ObserveLr2Note(lr2.CurrentTime);

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var timing = (ComboBox)editor.FindName("BmsTimingMode");
                Assert.AreEqual(1, timing.SelectedIndex);
                timing.SetCurrentValue(Selector.SelectedIndexProperty, 0);
                Assert.AreEqual(BmsPlaybackTimingMode.Standard, TestSettingsFactory.OpenSettings(workspace.GetPath("user.config")).InternalBmsPlaybackTimingMode);
                Assert.AreSame(lr2, panel.ViewerPlayback);
                var firstMeasure = TimeSpan.FromSeconds(9.55);
                var secondMeasure = TimeSpan.FromSeconds(19.15);
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(firstMeasure, lr2.CurrentTime);
                InvokePracticeButton("playerPracticeSetAButton");
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(secondMeasure, lr2.CurrentTime);
                InvokePracticeButton("playerPracticeSetBButton");
                InvokePracticeButton("playerPracticePreviousMeasureButton");
                Assert.AreEqual(firstMeasure, lr2.CurrentTime);
                Assert.AreEqual<TimeSpan?>(firstMeasure, panel.LoopStart);
                Assert.AreEqual<TimeSpan?>(secondMeasure, panel.LoopEnd);

                var loop = (CheckBox)view.FindName("playerPracticeLoopCheckBox");
                ((IToggleProvider)new ToggleButtonAutomationPeer(loop)).Toggle();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                InvokePracticeButton("playerPracticeNextMeasureButton");
                Assert.AreEqual(secondMeasure, lr2.CurrentTime);
                Assert.IsTrue(panel.IsPaused && panel.IsPracticeLoopEnabled);
                AwaitStatistics(measure: 2, combo: 3);
                popup.IsOpen = false;

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-resume");
                AwaitStatistics(measure: 1, combo: 2);
                Assert.IsTrue(panel.IsPlaying && panel.IsPracticeLoopEnabled);
                Assert.IsTrue(lr2.CurrentTime >= firstMeasure && lr2.CurrentTime < secondMeasure);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-timing-pause-after-resume");
                Seek(0);
                Assert.IsTrue(panel.IsPaused);
                Assert.AreSame(lr2, panel.ViewerPlayback);
                Assert.AreEqual(TimeSpan.Zero, lr2.CurrentTime);
                AssertViewerClock(lr2.CurrentTime, 0.95, notesInFirstSecond: 1, notesInSecondSecond: 0);

                Assert.AreEqual(laneX, ObserveLr2Note(lr2.CurrentTime), 0.05);
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(surface.IsVisible);
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(lr2, panel.ViewerPlayback);
                Assert.AreEqual(laneX, ObserveLr2Note(lr2.CurrentTime), 0.05);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), "viewer-timing-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                PlaybackViewerPlayback standard = StartPausedAndWaitForData("viewer-timing-standard");
                Assert.AreNotEqual(lr2.Generation, standard.Generation);
                Seek(0);
                Assert.AreEqual(TimeSpan.Zero, standard.CurrentTime);
                AssertViewerClock(standard.CurrentTime, 1, notesInFirstSecond: 0, notesInSecondSecond: 1);

                PlaybackViewerPlayback StartPausedAndWaitForData(string stage)
                {
                    var receipt = new PlaybackInputReceipt();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(receipt), stage + "-start");
                    Assert.IsNull(receipt.Failure, receipt.Failure?.ToString());
                    Assert.IsNotNull(receipt.ActionTask);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(receipt.ActionTask, stage + "-action");
                    PlaybackStartReceipt? start = receipt.Start;
                    Assert.IsNotNull(start);
                    Assert.IsTrue(start.Ready.IsCompletedSuccessfully);
                    PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                    Assert.IsNotNull(playback);
                    Assert.AreEqual(start.Generation, playback.Generation);
                    Assert.IsTrue(panel.IsPlaying);

                    // 索引やレイアウトの観測を待つ前に一時停止し、実時計の経過を検査に持ち込みません。
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), stage + "-pause");
                    Assert.IsTrue(panel.IsPaused);
                    var adopted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void ObserveLayout(object? sender, EventArgs args)
                    {
                        if (surface.Data is not null && density.Data is not null && ReferenceEquals(playback, panel.ViewerPlayback))
                        {
                            adopted.TrySetResult();
                        }
                    }

                    surface.LayoutUpdated += ObserveLayout;
                    try
                    {
                        ObserveLayout(surface, EventArgs.Empty);
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                            TestUiDispatcherHost.AwaitNotificationAsync(adopted.Task, start.Completion, stage + "-index"),
                            stage + "-index");
                    }
                    finally { surface.LayoutUpdated -= ObserveLayout; }
                    return playback;
                }

                void InvokePracticeButton(string name)
                {
                    var button = (Button)view.FindName(name);
                    ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }

                void AwaitStatistics(int measure, int combo)
                {
                    var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (panel.CurrentlyPlayingMeasure == measure && panel.CurrentlyPlayingCombo == combo)
                        {
                            observed.TrySetResult();
                        }
                    }

                    panel.PropertyChanged += Observe;
                    try
                    {
                        if (panel.CurrentlyPlayingMeasure == measure && panel.CurrentlyPlayingCombo == combo) { return; }
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(observed.Task, "viewer-loop-measure-and-combo");
                    }
                    finally { panel.PropertyChanged -= Observe; }
                }

                void Seek(double seconds)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    slider.ApplyTemplate();
                    var track = (Track)slider.Template.FindName("PART_Track", slider);
                    double thumbWidth = track.Thumb.ActualWidth;
                    double x = thumbWidth / 2 + (track.ActualWidth - thumbWidth) * seconds / slider.Maximum;
                    view.SeekFromPoint(track.TranslatePoint(new Point(x, track.ActualHeight / 2), slider));
                }

                double ObserveLr2Note(TimeSpan position)
                {
                    Rect? head = null;
                    AwaitViewerObservation(window, () =>
                    {
                        double bottom = surface.ActualHeight * 0.75 - (0.95 - position.TotalSeconds) * 80;
                        head = GeometryRects(surface, Color.FromRgb(0xbe, 0xbe, 0xbe))
                            .Concat(GeometryRects(surface, Color.FromRgb(0x50, 0x74, 0xfe)))
                            .Where(rectangle => Math.Abs(rectangle.Bottom - bottom) < 0.05 && Math.Abs(rectangle.Height - 4) < 0.05)
                            .Select(rectangle => (Rect?)rectangle).FirstOrDefault();
                        return head.HasValue;
                    }, "viewer-random-lane");
                    return head.GetValueOrDefault().X;
                }

                void AssertViewerClock(TimeSpan position, double expectedNoteTime, int notesInFirstSecond, int notesInSecondSecond)
                {
                    Assert.IsTrue(surface.IsVisible && density.IsVisible);
                    PlaybackChartViewerData? data = surface.Data;
                    PlaybackChartViewerDensity? densityData = density.Data;
                    Assert.IsNotNull(data);
                    Assert.IsNotNull(densityData);
                    var frame = new PlaybackChartViewerFrame();
                    data.Collect(position, surface.ActualHeight, 1, surface.Settings, frame);
                    PlaybackChartViewerMarkAt key = frame.Marks.Single(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal);
                    Assert.AreEqual(expectedNoteTime, key.Key.Time.TotalSeconds, 0.0000001);
                    var twoSeconds = TimeSpan.FromSeconds(2);
                    Assert.AreEqual(notesInFirstSecond, densityData.GetColumn(twoSeconds, 0, 2).Keys);
                    Assert.AreEqual(notesInSecondSecond, densityData.GetColumn(twoSeconds, 1, 2).Keys);
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>表示索引の準備に失敗しても、失敗通知と黒い背景・実時計の赤線を表示し、一時停止した曲を引き続きシークできます。</summary>
    [TestMethod]
    public void ViewerDensityKeepsSeekPositionAfterPreparationFails()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "density-prepare-failure.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart chart = CreateChart(path, "density prepare failure",
            _ => throw new InvalidOperationException("テスト用の索引準備失敗"));
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "density-prepare-failure-ready");
                var slider = (Slider)view.FindName("sliderPlayer");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var notice = (TextBlock)view.FindName("viewerDensityFailureNotice");
                AwaitViewerObservation(window, () => notice.IsVisible && slider.IsVisible && density.IsVisible, "density-prepare-failure-notice");
                Assert.IsFalse(string.IsNullOrWhiteSpace(notice.Text));
                Assert.IsNull(density.Data);
                Assert.IsTrue(panel.IsPlaying);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "density-prepare-failure-pause");
                Assert.IsTrue(panel.IsPaused);
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);

                SeekOnDensityAndAssertPosition(window, view, slider, density, playback, 7.375);
                AssertDensityBackgroundWithoutBars(density);
                foreach (string theme in new[] { AppThemeService.Light, AppThemeService.Frost, AppThemeService.Sepia })
                {
                    window.Resources = new ResourceDictionary
                    {
                        Source = new Uri($"/BeMusicSeeker;component/Themes/{theme}.xaml", UriKind.Relative),
                    };
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreSame(window.Resources["App.TextBrush"], notice.FindResource("App.TextBrush"), theme);
                    Assert.IsTrue(notice.IsVisible);
                    Assert.AreEqual(Colors.White, ((SolidColorBrush)notice.Foreground).Color, theme);
                    Rect noticeBounds = notice.TransformToAncestor(window).TransformBounds(new Rect(notice.RenderSize));
                    Rect densityBounds = density.TransformToAncestor(window).TransformBounds(new Rect(density.RenderSize));
                    var sample = Rect.Intersect(noticeBounds, densityBounds);
                    Assert.IsFalse(sample.IsEmpty, theme);
                    int left = (int)Math.Ceiling(sample.Left);
                    int top = (int)Math.Ceiling(sample.Top);
                    int width = (int)Math.Floor(sample.Right) - left;
                    int height = (int)Math.Floor(sample.Bottom) - top;
                    byte[] pixels = new byte[width * height * 4];
                    RenderPlaybackWindow(window).CopyPixels(new Int32Rect(left, top, width, height), pixels, width * 4, 0);
                    Assert.IsTrue(Enumerable.Range(0, width * height).Any(pixel =>
                        pixels[pixel * 4] >= 225 && pixels[pixel * 4 + 1] >= 225 && pixels[pixel * 4 + 2] >= 225),
                        $"黒い密度背景に明るい文字の画素を描きます。テーマ={theme}。");
                }
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>配置未対応を表示しても再生は継続し、自然終了でプレイヤー面の旧通知と索引を失効させます。</summary>
    [TestMethod]
    public void ViewerUnsupportedModeStaysLocalAndClearsOnNaturalEnd()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "unsupported.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart chart = CreateChart(path, "unsupported", _ => ChartDisplay(PlaybackLaneMode.Unsupported), modeHint: "unsupported");
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-unsupported-start");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var notice = (TextBlock)view.FindName("viewerUnsupportedNotice");
                var slider = (Slider)view.FindName("sliderPlayer");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                AwaitSurfaceData(surface);
                AwaitViewerObservation(window, () => slider.IsVisible && density.IsVisible, "viewer-natural-end-before-stop");
                Assert.IsTrue(notice.IsVisible);
                Assert.IsFalse(string.IsNullOrWhiteSpace(notice.Text));
                Assert.IsTrue(panel.IsPlaying);

                var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnCurrentChart(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(PlaybackPanelViewModel.NowPlayingChart) && !panel.HasNowPlayingChart)
                    {
                        ended.TrySetResult();
                    }
                }
                panel.PropertyChanged += OnCurrentChart;
                try
                {
                    panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(40);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(ended.Task, "viewer-natural-end");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                finally { panel.PropertyChanged -= OnCurrentChart; }

                AwaitViewerObservation(window, () => !notice.IsVisible && !slider.IsVisible && !density.IsVisible, "viewer-natural-end-hide-seek");
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.AreEqual(30d, ((DockPanel)slider.Parent).ActualHeight);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, panel.PlayerPanelState);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>実内蔵の自然終了で旧曲の図・A・Bと操作を解除します。候補の照合と内蔵同士の置換中は黒帯を保ち、次曲または同じ曲のReadyでシークを再開します。候補なし・単曲停止・外部指定・置換故障では帯を閉じます。</summary>
    [TestMethod]
    [DataRow(false, "next")]
    [DataRow(true, "next")]
    [DataRow(true, "repeat")]
    [DataRow(true, "replacement")]
    [DataRow(true, "replacement-failure")]
    [DataRow(true, "none")]
    [DataRow(true, "single")]
    [DataRow(true, "external")]
    public void ViewerSeekUsesOnlyTheReadyGenerationAcrossNaturalEnd(bool useDensity, string continuation)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "ending.bms", 120, 4);
        File.AppendAllText(firstPath, "#00111:01\n");
        string secondPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "next.bms", 20, 4);
        ChartFile first = ChartTestValues.Empty() with { Path = firstPath };
        ChartFile second = ChartTestValues.Empty() with { Path = secondPath };
        var rows = new MainChartListViewModel { Rows = new List<object> { first } };
        var queue = new GatedNaturalNextQueue(new MainChartListPlaybackQueue(rows));
        bool replacePlayer = continuation is "replacement" or "replacement-failure";
        bool selectNext = replacePlayer || continuation == "next";
        var replacementCloseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReplacementClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacementFailure = new InvalidOperationException("旧内蔵プレイヤーの終了に失敗しました。");
        int blockReplacementClose = replacePlayer ? 1 : 0;
        int outputs = 0;
        var nextOutputRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNextOutput = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () =>
            {
                if (Interlocked.Increment(ref outputs) != 2) { return Task.CompletedTask; }
                nextOutputRequested.TrySetResult();
                return releaseNextOutput.Task;
            },
        };
        var player = new ViewerPanelPlayer(new RecordingPlayerSettingsGateway(), runtime, path => PlaybackChart.Load(path), async () =>
        {
            if (Interlocked.Exchange(ref blockReplacementClose, 0) == 0) { return; }
            replacementCloseEntered.TrySetResult();
            await releaseReplacementClose.Task.ConfigureAwait(false);
            if (continuation == "replacement-failure") { throw replacementFailure; }
        });

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore();
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = useDensity });
            var externalStarter = new RecordingExternalProgramStarter();
            var dialogs = new FakePlaybackDialogService();
            var panel = new PlaybackPanelViewModel(player, new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                queue, settings, dialogs, _ => Assert.Fail("入力譜面の準備に失敗しました。"),
                new ChartFileOperationSynchronizer(), externalProgramLaunchGateway: externalStarter.Gateway);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var slider = (Slider)view.FindName("sliderPlayer");
            var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
            var controls = (DockPanel)slider.Parent;
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var nextStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool densityHiddenDuringTransition = false;
            double firstDensityHeight = 0;
            double firstControlsHeight = 0;
            double? maximumWhenSeekResumes = null;

            void OnPanelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PlaybackPanelViewModel.NowPlayingChart) && !panel.HasNowPlayingChart)
                {
                    stopped.TrySetResult();
                }
            }

            void OnPlaybackStarted(object? sender, EventArgs e) => nextStarted.TrySetResult();

            void OnBandVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                if (e.NewValue is false) { densityHiddenDuringTransition = true; }
            }

            void OnSeekEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
            {
                if (e.NewValue is true) { maximumWhenSeekResumes ??= slider.Maximum; }
            }

            void AssertSeekPresentation(bool enabled, bool bandVisible, string stage)
            {
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(enabled, slider.IsVisible, $"{stage}のSliderの可視状態");
                Assert.AreEqual(enabled, slider.IsEnabled, $"{stage}のSliderの操作可否");
                Assert.AreEqual(bandVisible, density.IsVisible, $"{stage}の密度帯の可視状態");
            }

            void AssertBandHeight(string stage)
            {
                Assert.AreEqual(firstDensityHeight, density.ActualHeight, $"{stage}の密度帯の実測高");
                Assert.AreEqual(firstControlsHeight, controls.ActualHeight, $"{stage}の操作帯の実測高");
            }

            void AssertBlankBand(string stage)
            {
                AwaitViewerObservation(window, () => true, stage);
                AssertDensityBackgroundWithoutBars(density, hasPosition: false);
                AssertBandHeight(stage);
            }

            void AssertStopped(string stage)
            {
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(stopped.Task, stage);
                Assert.IsFalse(panel.HasNowPlayingChart, $"{stage}の現在曲");
                AssertSeekPresentation(enabled: false, bandVisible: false, stage);
            }

            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "natural-seek-first-ready");
                PlaybackViewerPlayback? firstPlayback = panel.ViewerPlayback;
                Assert.IsNotNull(firstPlayback);
                AssertSeekPresentation(enabled: true, useDensity, "初曲のReady後");
                Assert.IsTrue(panel.IsPlaying);
                panel.TogglePause();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(slider.IsVisible && panel.IsPaused);
                Assert.AreEqual(useDensity, density.IsVisible);
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                view.SeekFromPoint(DensitySeekPoint(slider, track, 1.25, firstPlayback.Duration.TotalSeconds));
                Assert.AreEqual(1.25, firstPlayback.CurrentTime.TotalSeconds, 0.0001);
                panel.SetLoopStartCommand.Execute();
                view.SeekFromPoint(DensitySeekPoint(slider, track, 2.25, firstPlayback.Duration.TotalSeconds));
                panel.SetLoopEndCommand.Execute();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var layer = AdornerLayer.GetAdornerLayer(slider);
                Assert.IsNotNull(layer);
                Assert.IsTrue(panel.CanToggleLoop);
                Assert.HasCount(1, (layer.GetAdorners(slider) ?? []).OfType<PlaybackLoopAdorner>().ToArray());
                Assert.IsTrue(panel.IsPaused);
                if (useDensity)
                {
                    AwaitViewerObservation(window, () => GeometryRects(density, Colors.DodgerBlue).Any(), "natural-seek-first-density");
                    AssertDensityPositionLine(window, slider, density, firstPlayback, 2.25);
                    firstDensityHeight = density.ActualHeight;
                    firstControlsHeight = controls.ActualHeight;
                    density.IsVisibleChanged += OnBandVisibilityChanged;
                }

                // 最初の開始後に次候補を変更し、自然終了が候補を判断する一回だけ制御します。
                panel.PropertyChanged += OnPanelPropertyChanged;
                panel.PlaybackStarted += OnPlaybackStarted;
                if (selectNext) { rows.Rows = new List<object> { first, second }; }
                if (replacePlayer)
                {
                    ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(PlaybackPlayerKind.Internal,
                        () => new ViewerPanelPlayer(new RecordingPlayerSettingsGateway(), runtime, path => PlaybackChart.Load(path)),
                        supportsBmson: true, allowsTemporaryInstall: true);
                }
                panel.SinglePlayMode = continuation is "repeat" or "single";
                panel.RepeatPlayMode = continuation == "repeat";
                if (continuation == "external")
                {
                    Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate arguments, out _));
                    panel.UseExternalProgramForNextPlayback(new(PlaybackPlayerKind.Custom, workspace.GetPath("external.exe"), arguments));
                    Assert.IsTrue(density.IsVisible);
                    panel.TogglePause();
                    panel.CurrentlyPlayingTime = firstPlayback.Duration;
                    AssertStopped("外部指定での自然終了後");
                    Assert.IsEmpty(externalStarter.Starts);
                    return;
                }
                queue.BlockNextLookup();
                panel.TogglePause();
                panel.CurrentlyPlayingTime = firstPlayback.Duration;
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(queue.Entered, "natural-seek-next-lookup");
                Assert.IsNull(panel.ViewerPlayback);
                Assert.AreEqual(firstPath, panel.NowPlayingChart?.Path);
                Assert.IsTrue(panel.IsPlaying && panel.CanSeekToPosition);
                Assert.AreEqual(firstPlayback.Duration, panel.CurrentlyPlayingDuration);
                bool reserveBand = useDensity && continuation != "single";
                AssertSeekPresentation(enabled: false, reserveBand, "自然終了後の候補探索中");
                Assert.IsNull(density.Data, "自然終了後の候補探索中の密度データ");
                if (reserveBand) { AssertBlankBand("natural-seek-before-next-chart-drawing"); }
                Assert.IsFalse(panel.CanSetLoopPoint || panel.CanToggleLoop || panel.CanSeekPreviousMeasure || panel.CanSeekNextMeasure);
                Assert.IsNull(panel.LoopStart);
                Assert.IsNull(panel.LoopEnd);
                Assert.IsFalse((layer.GetAdorners(slider) ?? []).OfType<PlaybackLoopAdorner>().Any());
                double previousValue = slider.Value;
                view.SeekFromPoint(new Point(10, 9));
                view.SeekDragFromPoint(new Point(10, 9));
                view.EndSeekDrag();
                Assert.AreEqual(previousValue, slider.Value);
                panel.CurrentlyPlayingTime = TimeSpan.FromSeconds(1);
                panel.SetLoopStartCommand.Execute();
                Assert.IsNull(panel.LoopStart);
                Assert.IsTrue(panel.IsPlaying);

                queue.ReleaseLookup();
                if (continuation is "none" or "single")
                {
                    AssertStopped("候補なしまたは単曲指定での自然終了後");
                    return;
                }

                if (replacePlayer)
                {
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(replacementCloseEntered.Task, "natural-seek-replacement-close");
                    AssertSeekPresentation(enabled: false, useDensity, "内蔵プレイヤーの置換待ち");
                    Assert.IsNull(density.Data, "内蔵プレイヤーの置換待ちの密度データ");
                    Assert.IsFalse(nextOutputRequested.Task.IsCompleted);
                    AssertBlankBand("natural-seek-replacement-drawing");
                    releaseReplacementClose.TrySetResult();
                    if (continuation == "replacement-failure")
                    {
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(dialogs.WaitForPlaybackFailureAsync(), "natural-seek-replacement-failure");
                        Assert.AreSame(replacementFailure, dialogs.LastPlaybackFailure);
                        AssertSeekPresentation(enabled: false, bandVisible: false, "内蔵プレイヤーの置換失敗後");
                        Assert.IsFalse(nextOutputRequested.Task.IsCompleted);
                        return;
                    }
                }

                string nextPath = continuation == "repeat" ? firstPath : secondPath;
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(nextOutputRequested.Task, "natural-seek-next-preparing");
                Assert.AreEqual(nextPath, panel.NowPlayingChart?.Path, "次曲のReady前の採用譜面");
                Assert.IsNull(panel.ViewerPlayback, "次曲のReady前の再生世代");
                AssertSeekPresentation(enabled: false, useDensity, "次曲のReady前");
                if (useDensity) { AssertBlankBand("natural-seek-next-before-ready-drawing"); }
                Task playbackFailed = dialogs.WaitForPlaybackFailureAsync();
                slider.IsEnabledChanged += OnSeekEnabledChanged;
                releaseNextOutput.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(Task.WhenAny(nextStarted.Task, playbackFailed), "natural-seek-next-started");
                Assert.IsNull(dialogs.LastPlaybackFailure, dialogs.LastPlaybackFailure?.ToString());
                PlaybackViewerPlayback? nextPlayback = panel.ViewerPlayback;
                Assert.IsNotNull(nextPlayback, "次曲のReady後の採用世代");
                Assert.AreEqual(nextPath, nextPlayback.Chart.Path, "次曲のReady後の採用譜面");
                AssertSeekPresentation(enabled: true, useDensity, "次曲のReady後");
                Assert.AreEqual(nextPlayback.Duration, panel.CurrentlyPlayingDuration, "次曲のReady後の表示モデルの曲長");
                Assert.AreEqual<double?>(nextPlayback.Duration.TotalSeconds, maximumWhenSeekResumes, "入力が有効になった時点のシーク終点");
                Assert.AreEqual(nextPlayback.Duration.TotalSeconds, slider.Maximum, "次曲のReady後のシーク終点");
                Assert.AreNotEqual(firstPlayback.Generation, nextPlayback.Generation);
                if (selectNext) { Assert.IsTrue(nextPlayback.Duration > firstPlayback.Duration); }
                Assert.IsNull(panel.LoopStart);
                Assert.IsNull(panel.LoopEnd);
                panel.TogglePause();
                double seekSeconds = selectNext ? 48 : 2.5;
                Point seekPoint;
                if (selectNext)
                {
                    // 別曲は60秒です。実Trackの8割を指定し、旧曲の40秒を越える位置に届くことを確かめます。
                    double halfThumb = track.Thumb.ActualWidth / 2;
                    double travel = track.ActualWidth - 2 * halfThumb;
                    seekPoint = track.TranslatePoint(new Point(halfThumb + travel * 0.8, track.ActualHeight / 2), slider);
                }
                else
                {
                    seekPoint = DensitySeekPoint(slider, track, seekSeconds, nextPlayback.Duration.TotalSeconds);
                }
                if (useDensity)
                {
                    Assert.IsFalse(densityHiddenDuringTransition);
                    AssertBandHeight("次曲のReady後");
                    var hit = window.InputHitTest(slider.TranslatePoint(seekPoint, window)) as Visual;
                    Assert.IsTrue(hit == slider || (hit != null && slider.IsAncestorOf(hit)), "密度表示の位置から実シーク入力に届きます。");
                }
                view.SeekFromPoint(seekPoint);
                Assert.AreEqual(seekSeconds, nextPlayback.CurrentTime.TotalSeconds, 0.0001);
                if (useDensity) { AssertDensityPositionLine(window, slider, density, nextPlayback, seekSeconds); }
                Assert.IsTrue(slider.IsVisible && panel.IsPaused);
            }
            finally
            {
                panel.PlaybackStarted -= OnPlaybackStarted;
                panel.PropertyChanged -= OnPanelPropertyChanged;
                slider.IsEnabledChanged -= OnSeekEnabledChanged;
                density.IsVisibleChanged -= OnBandVisibilityChanged;
                queue.ReleaseLookup();
                releaseReplacementClose.TrySetResult();
                releaseNextOutput.TrySetResult();
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private sealed class GatedNaturalNextQueue(IPlaybackChartQueue backingQueue) : IPlaybackChartQueue
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int blockNextLookup;

        internal Task Entered => entered.Task;

        internal void BlockNextLookup() => Interlocked.Exchange(ref blockNextLookup, 1);

        internal void ReleaseLookup() => release.TrySetResult();

        public int Count => backingQueue.Count;

        public int SelectedIndex
        {
            get => backingQueue.SelectedIndex;
            set => backingQueue.SelectedIndex = value;
        }

        public object GetRow(int index) => backingQueue.GetRow(index);

        public PlaybackQueueItem CapturePlaybackItem(int index, object? expectedRow = null) =>
            backingQueue.CapturePlaybackItem(index, expectedRow);

        public int IndexOfPlaybackItem(object locator, ChartFile chart)
        {
            if (Interlocked.Exchange(ref blockNextLookup, 0) != 0)
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }

            return backingQueue.IndexOfPlaybackItem(locator, chart);
        }
    }

    /// <summary>表示索引の準備中に停止または終了を受理し、取消後の旧結果を捨てます。終了は音声解放後も索引の実終端まで非同期に待ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerStoppingOrShuttingDownCancelsPendingPreparation(bool shutdown)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "pending.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PlaybackChart chart = CreateChart(path, "pending", token =>
        {
            entered.TrySetResult(token);
            release.Task.GetAwaiter().GetResult();
            return ChartDisplay(PlaybackLaneMode.Beat7);
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new ViewerShutdownProbePlayer(new SettingsPlayerSettingsGateway(() => values), runtime, chart);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            Task<Task>? closing = null;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-pending-start");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(entered.Task, "viewer-pending-prepare");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                Assert.IsTrue(surface.IsVisible && density.IsVisible);
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                PlaybackViewerPreparation? preparation = panel.TryStartViewerPreparation(playback);
                Assert.IsNotNull(preparation);

                if (shutdown)
                {
                    panel.BeginShutdown();
                    Assert.IsTrue(entered.Task.Result.IsCancellationRequested);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(player.CloseAudioAsync(), "viewer-pending-audio-closed");
                }
                else
                {
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(view.RequestStopPlayback(), "viewer-pending-stop");
                    Assert.IsTrue(entered.Task.Result.IsCancellationRequested);
                    Assert.IsFalse(panel.HasNowPlayingChart);
                    panel.BeginShutdown();
                }

                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);

                // 音声解放を済ませ、workerからの呼出しの復帰と終了Taskの終端を別に観測します。
                closing = Task.Factory.StartNew(panel.CloseForShutdown, CancellationToken.None,
                    TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing, "viewer-shutdown-returned-task");
                Assert.IsFalse(closing.Result.IsCompleted, "索引の実終端まで終了を完了しません。");
                release.TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing.Unwrap(), "viewer-shutdown-joined-preparation");
                Assert.IsTrue(preparation.Work.IsCompletedSuccessfully);
                Assert.IsNull(preparation.Work.Result);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
            }
            finally
            {
                release.TrySetResult();
                ClosePanel(panel, view, previousDispatcher, closing?.Unwrap());
            }
        });
    }

    /// <summary>画像面は大型題名を、内蔵譜面と外部プレイヤーは操作帯に現在曲の題名・字幕・作者を表示します。外部へ移ると旧索引と内蔵用シークを消し、保存した表示要求を保ちます。</summary>
    [TestMethod]
    public void ViewerReleasesInternalDisplayWhenTheExternalPlayerTakesOver()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "external-switch.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        int prepared = 0;
        PlaybackChart chart = CreateChart(path, "external-switch", _ =>
        {
            Interlocked.Increment(ref prepared);
            return ChartDisplay(PlaybackLaneMode.Beat7);
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart));
        var gateway = new RecordingExternalPlayerProcessGateway();
        gateway.Session.KeepRunning = true;
        gateway.Session.MainWindowHandle = new ExternalWindowHandle(new IntPtr(21));
        BMIIDXView2015 external = CreateBmiPlayer(workspace.RootDirectory, gateway);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            ChartFile file = ChartTestValues.Empty() with { Path = path, RawTitle = "題名", Subtitle = "字幕", Artist = "作者" };
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, file);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 800, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                panel.AttachWindowHost(new RecordingExternalPlayerWindowHost(new ExternalWindowHandle(view.PlayerHostHandle)));
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-switch-internal-start");
                var host = (FrameworkElement)view.FindName("gridInternalPlayerHost");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                AwaitSurfaceData(surface);
                Assert.IsTrue(host.IsVisible && density.IsVisible);
                Assert.IsNotNull(density.Data);
                Assert.AreEqual(1, Volatile.Read(ref prepared));

                var bandTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle2");
                var largeTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle");
                var subtitle = (TextBlock)view.FindName("gridBMSPlayerControlsSubtitle");
                var artist = (TextBlock)view.FindName("gridBMSPlayerControlsArtist");
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                void AssertTitleInBand()
                {
                    Assert.IsTrue(bandTitle.IsVisible && bandTitle.ActualWidth > 0);
                    Assert.AreEqual("題名 字幕 / 作者", bandTitle.Text);
                    Assert.IsFalse(largeTitle.IsVisible);
                }
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertTitleInBand();
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(host.IsVisible || bandTitle.IsVisible);
                Assert.IsTrue(largeTitle.IsVisible && subtitle.IsVisible && artist.IsVisible);
                Assert.AreEqual("題名", largeTitle.Text);
                Assert.AreEqual("字幕", subtitle.Text);
                Assert.AreEqual("作者", artist.Text);
                Click(face);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(host.IsVisible);
                AssertTitleInBand();

                ((ISettingsDialogPlaybackRuntimePort)panel).UsePlayerForNextPlayback(PlaybackPlayerKind.BmiIdxView,
                    () => external, supportsBmson: false, allowsTemporaryInstall: false);
                Assert.AreEqual(PlaybackPlayerKind.Internal, panel.ControlsPlayerKind);
                Assert.IsNotNull(surface.Data);
                var externalReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnExternalStarted(object? sender, EventArgs args)
                {
                    if (panel.UsesBmiIdxView && gateway.Session.Started && panel.IsPlaybackReady) { externalReady.TrySetResult(); }
                }
                panel.PlaybackStarted += OnExternalStarted;
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-switch-external-start");
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(externalReady.Task, "viewer-switch-external-ready");
                }
                finally { panel.PlaybackStarted -= OnExternalStarted; }
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(PlaybackPlayerKind.BmiIdxView, panel.ControlsPlayerKind);
                Assert.AreEqual(path, panel.NowPlayingChart?.Path);
                Assert.IsTrue(gateway.Session.Started && panel.IsPlaying);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, panel.PlayerPanelState);
                Assert.AreEqual(PlayerPanelState.BMS_PLAYER, view.EffectivePlayerPanelState);
                Assert.IsTrue(panel.ViewerPreferences.UseDensity);
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsFalse(host.IsVisible || density.IsVisible);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                Assert.AreEqual(1, Volatile.Read(ref prepared));
                Assert.IsFalse(((Slider)view.FindName("sliderPlayer")).IsVisible);
                Assert.IsTrue(((FrameworkElement)view.FindName("externalPlayerHost")).IsVisible);
                AssertTitleInBand();
                Assert.IsTrue(((Button)view.FindName("buttonBMSPlayerControlsPlayStopButton")).IsEnabled);
                var forward = (Button)view.FindName("buttonBMSPlayerControlsFastForwardButton");
                if (!forward.IsEnabled)
                {
                    var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
                    {
                        if (args.NewValue is true) { enabled.TrySetResult(); }
                    }
                    forward.IsEnabledChanged += OnEnabledChanged;
                    try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(enabled.Task, "viewer-switch-external-fast-forward"); }
                    finally { forward.IsEnabledChanged -= OnEnabledChanged; }
                }
                Assert.IsTrue(forward.IsEnabled);
            }
            finally
            {
                gateway.Session.KeepRunning = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>採用済み譜面の速度を色と対数の高さで描き、赤い進行線をその上に重ねます。</summary>
    /// <remarks>譜面解析、現在の時計、Popupのチェック、実SliderとWPF描画を通します。</remarks>
    [TestMethod]
    public void ViewerDrawsEffectiveSpeedLinesUnderThePosition()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("density-speeds.bmson");
        File.WriteAllText(path, """
            {"info":{"init_bpm":120,"resolution":240},"lines":[{"y":0},{"y":3840}],
             "bpm_events":[{"y":960,"bpm":240},{"y":2400,"bpm":180},{"y":3120,"bpm":3125}],
             "scroll_events":[{"y":480,"rate":0.5},{"y":960,"rate":1},{"y":1440,"rate":0},{"y":1920,"rate":1.5},
                              {"y":2400,"rate":1},{"y":3120,"rate":0.0384}],
             "sound_channels":[{"name":"a.wav","notes":[
               {"x":1,"y":0},{"x":2,"y":60},{"x":3,"y":120},{"x":4,"y":180},{"x":1,"y":3600}]}]}
            """);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(PlaybackChart.Load(path)));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.BMS_PLAYER };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { UseDensity = true });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var slider = (Slider)view.FindName("sliderPlayer");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-speed-start");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-speed-pause");
                AwaitSurfaceData(surface);
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                SeekOnDensityAndAssertPosition(window, view, slider, density, playback, 0.5);

                GeometryDrawing[] SpeedLines() => VisualTreeHelper.GetDrawing(density)?.Children.OfType<DrawingGroup>()
                    .SelectMany(group => group.Children.OfType<GeometryDrawing>())
                    .Where(drawing => drawing.Brush is SolidColorBrush { Color: var color }
                        && (color == Colors.Lime || color == Colors.Blue || color == Colors.Yellow || color == Colors.Magenta || color == Colors.Red))
                    .ToArray() ?? [];

                AwaitViewerObservation(window, () => SpeedLines().Length == 7, "viewer-speed-lines");
                var expected = new (double Start, double End, double Y, Color Color)[]
                {
                    (0, 1, 15.5, Colors.Lime), (1, 2, 31d * 4 / 6, Colors.Blue),
                    (2, 2.5, 31d * 2 / 6, Colors.Yellow), (2.5, 3, 31, Colors.Magenta),
                    (3, 3.5, 31 * (3 - Math.Log2(3)) / 6, Colors.Red),
                    (3.5, 4.5, 31 * (3 - Math.Log2(1.5)) / 6, Colors.Yellow),
                    (4.5, 40, 15.5, Colors.Lime),
                };
                double scale = density.ActualWidth / playback.Duration.TotalSeconds;
                GeometryDrawing[] lines = SpeedLines();
                for (int i = 0; i < expected.Length; i++)
                {
                    (double start, double end, double y, Color color) = expected[i];
                    Assert.AreEqual(color, ((SolidColorBrush)lines[i].Brush).Color);
                    Assert.AreEqual(start * scale, lines[i].Bounds.Left, 0.05);
                    Assert.AreEqual(end * scale, lines[i].Bounds.Right, 0.05);
                    Assert.AreEqual(y, lines[i].Bounds.Top, 0.05);
                    Assert.AreEqual(1d, lines[i].Bounds.Height, 0.05);
                }
                AssertPixel(RenderPlaybackWindow(window), density.TranslatePoint(new Point(0.5 * scale, 16), window), Colors.Red);

                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                ((IToggleProvider)new CheckBoxAutomationPeer((CheckBox)editor.FindName("viewerShowSpeedLines"))).Toggle();
                AwaitViewerObservation(window, () => SpeedLines().Length == 0, "viewer-speed-lines-hidden");
                Assert.IsFalse(panel.ViewerPreferences.ShowSpeedLines);
                Assert.IsTrue(slider.IsEnabled);
                AssertDensityPositionLine(window, slider, density, playback, 0.5);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static PlaybackPanelViewModel CreateViewerPanel(IBMSPlayer player, IPlaybackSettingsStore settings,
        ChartFile? file = null, Action<Exception>? reportSettingsSaveFailure = null)
        => CreateViewerPanel(player, settings, file is null ? [] : [file], reportSettingsSaveFailure);

    private static PlaybackPanelViewModel CreateViewerPanel(IBMSPlayer player, IPlaybackSettingsStore settings,
        List<object> files, Action<Exception>? reportSettingsSaveFailure = null)
    {
        var rows = new MainChartListViewModel { Rows = files };
        return new PlaybackPanelViewModel(player, new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
            new MainChartListPlaybackQueue(rows), settings, new FakePlaybackDialogService(),
            _ => Assert.Fail("入力譜面の準備に失敗しました。"), new ChartFileOperationSynchronizer(), reportSettingsSaveFailure);
    }

    private static void AssertViewerSettingsFromDisk(string path, double width, PlaybackChartViewerMode mode, bool density)
    {
        Settings values = TestSettingsFactory.OpenSettings(path);
        PlaybackViewerPreferences read = new SettingsPlaybackSettingsStore(() => values).LoadViewerPreferences();
        Assert.AreEqual(width, read.Chart.KeyWidth);
        Assert.AreEqual(mode, read.Chart.Mode);
        Assert.AreEqual(density, read.UseDensity);
        Assert.AreEqual(27, values.uBMplayVolume);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static bool PressKey(TextBox input, Key key)
    {
        var source = PresentationSource.FromVisual(input);
        Assert.IsNotNull(source, "表示済みポップアップの入力コントロールを使う。");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(args);
        return args.Handled;
    }

    private static Point DensitySeekPoint(Slider slider, Track track, double seconds, double durationSeconds)
    {
        double halfThumb = track.Thumb.ActualWidth / 2;
        double travel = track.ActualWidth - track.Thumb.ActualWidth;
        return track.TranslatePoint(new Point(halfThumb + travel * seconds / durationSeconds, track.ActualHeight / 2), slider);
    }

    private static void SeekOnDensityAndAssertPosition(Window window, PlaybackPanelView view, Slider slider,
        PlaybackChartViewerDensitySurface density, PlaybackViewerPlayback playback, double seconds)
    {
        var track = (Track)slider.Template.FindName("PART_Track", slider);
        Point seekPoint = DensitySeekPoint(slider, track, seconds, playback.Duration.TotalSeconds);
        var hit = window.InputHitTest(slider.TranslatePoint(seekPoint, window)) as Visual;
        Assert.IsTrue(hit == slider || (hit != null && slider.IsAncestorOf(hit)), "密度表示の位置から実シーク入力に届きます。");
        view.SeekFromPoint(seekPoint);
        Assert.AreEqual(seconds, playback.CurrentTime.TotalSeconds, 0.0001);
        AssertDensityPositionLine(window, slider, density, playback, seconds);
    }

    private static void AssertDensityPositionLine(Window window, Slider slider, PlaybackChartViewerDensitySurface density,
        PlaybackViewerPlayback playback, double seconds)
    {
        var track = (Track)slider.Template.FindName("PART_Track", slider);
        Point seekPoint = DensitySeekPoint(slider, track, seconds, playback.Duration.TotalSeconds);
        double expectedLeft = Math.Clamp(slider.TranslatePoint(seekPoint, density).X - 1.5, 0, density.ActualWidth - 3);
        GeometryDrawing? FindLine() => VisualTreeHelper.GetDrawing(density)?.Children.OfType<GeometryDrawing>()
            .SingleOrDefault(drawing => drawing.Brush is SolidColorBrush { Color: var color } && color == Colors.Red);

        AwaitViewerObservation(window, () => FindLine() is { } drawing && Math.Abs(expectedLeft - drawing.Bounds.Left) < 0.05,
            "density-position-line");
        GeometryDrawing? line = FindLine();
        Assert.IsNotNull(line);
        Assert.AreEqual(3d, line.Bounds.Width, 0.05);
        Assert.AreEqual(expectedLeft, line.Bounds.Left, 0.05);
        Assert.AreEqual(density.ActualHeight, line.Bounds.Height, 0.05);
    }

    private static void AssertDensityBackgroundWithoutBars(PlaybackChartViewerDensitySurface density, bool hasPosition = true)
    {
        DrawingCollection drawings = VisualTreeHelper.GetDrawing(density).Children;
        Assert.HasCount(hasPosition ? 2 : 1, drawings);
        var background = (GeometryDrawing)drawings[0];
        Assert.AreEqual(Colors.Black, ((SolidColorBrush)background.Brush).Color);
        Assert.AreEqual(new Rect(density.RenderSize), background.Bounds);
    }

    private static IEnumerable<Rect> GeometryRects(Visual surface, Color color)
    {
        foreach ((Drawing drawing, Matrix transform) in ViewerDrawings(surface))
        {
            if (drawing is GeometryDrawing { Brush: SolidColorBrush brush, Geometry: RectangleGeometry rectangle } && brush.Color == color)
            {
                yield return new MatrixTransform(transform).TransformBounds(rectangle.Rect);
            }
        }
    }

    private static RenderTargetBitmap RenderPlaybackWindow(Window window)
    {
        const double dpi = 96d;
        var frame = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight),
            dpi, dpi, PixelFormats.Pbgra32);
        frame.Render(window);
        return frame;
    }

    private static void AssertPixel(RenderTargetBitmap frame, Point point, Color expected)
    {
        byte[] pixel = new byte[4];
        frame.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
        CollectionAssert.AreEqual(new byte[] { expected.B, expected.G, expected.R, expected.A }, pixel,
            $"期待色 {expected}、描画BGRA={Convert.ToHexString(pixel)}、採取座標 {point}。");
    }

    private static void AwaitSurfaceData(PlaybackChartViewerSurface surface)
    {
        if (surface.Data is not null) { return; }
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(object? sender, EventArgs e)
        {
            if (surface.Data is not null) { rendered.TrySetResult(); }
        }
        CompositionTarget.Rendering += OnFrame;
        try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(rendered.Task, "viewer-current-data"); }
        finally { CompositionTarget.Rendering -= OnFrame; }
    }

    private static void ClosePanel(PlaybackPanelViewModel panel, PlaybackPanelView view, Dispatcher previousDispatcher, Task? closing = null)
    {
        try
        {
            panel.BeginShutdown();
            TestUiDispatcherHost.AwaitTaskOnDispatcher(closing ?? panel.CloseForShutdown(), "viewer-shutdown");
        }
        finally
        {
            try { view.DisposePlayerHost(); }
            finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
        }
    }

    private static PlaybackChart CreateChart(string path, string name, Func<CancellationToken, PlaybackDisplayData> display, string modeHint = "beat-7k")
    {
        Fraction bpm = new(120, 1);
        return new PlaybackChart(path, name, name, "", "", "", "", bpm, bpm, bpm, 100, modeHint,
            PlaybackTime.FromTimeSpan(TimeSpan.FromSeconds(2)), [], [], [], [], createDisplayData: display);
    }

    private static PlaybackDisplayData ChartDisplay(PlaybackLaneMode mode)
    {
        var point = new PlaybackDisplayPoint(1, TimeSpan.FromSeconds(0.5));
        return new PlaybackDisplayData(mode, 120, 120, [new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, point, point)], [], []);
    }

    private sealed class ViewerShutdownProbePlayer(IPlayerSettingsGateway settings, IAudioPlaybackRuntime runtime, PlaybackChart chart)
        : InternalBMSAutoPlayerSoundOnly(settings, runtime, autoPlayerFactory: _ => new ViewerClockPlayer(chart)), INextSongPreloadPlayer
    {
        private Task? audioClose;

        // 実音声を解放したTaskを共有し、終了Taskが索引だけを待つ状態を順序立てて検査します。
        internal Task CloseAudioAsync() => audioClose ??= base.CloseAsync();

        Task INextSongPreloadPlayer.CloseAsync() => CloseAudioAsync();
    }

    private sealed class ViewerPanelPlayer(IPlayerSettingsGateway settings, IAudioPlaybackRuntime runtime, Func<string, PlaybackChart> loadChart,
        Func<Task>? beforeClose = null)
        : InternalBMSAutoPlayerSoundOnly(settings, runtime,
            autoPlayerFactory: path => new ViewerClockPlayer(loadChart(path))), INextSongPreloadPlayer
    {
        // 音声出力を置換したケースの先読みでは、実デバイスの音声セッションを取得しません。
        Task INextSongPreloadPlayer.PrepareNextAsync(NextSongPreloadInput input, Action<Exception> onFailure) => Task.CompletedTask;

        async Task INextSongPreloadPlayer.CloseAsync()
        {
            if (beforeClose is not null) { await beforeClose().ConfigureAwait(false); }
            await base.CloseAsync().ConfigureAwait(false);
        }
    }

    private sealed class ViewerClockPlayer(PlaybackChart chart, Func<long>? getTimestamp = null)
        : BMSAutoPlayer(chart, new BassMixerSourceNativeBoundary(), getTimestamp)
    {
        public override void LoadResources() => MusicDuration = TimeSpan.FromSeconds(40);

        protected override void OnPlaybackStarting()
        {
        }
    }
}
