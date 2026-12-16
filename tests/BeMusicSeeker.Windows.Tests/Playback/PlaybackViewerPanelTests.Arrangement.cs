using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Resources = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>配置表示欄の検査に使う、採用譜面の種類ごとの再生を持つ実パネルと開いた再生設定です。</summary>
    private sealed record ArrangementFixture(
        PlaybackPanelViewModel Panel, PlaybackPanelView View, PlaybackChartViewerSettingsEditor Editor, Popup Popup,
        Func<PlaybackViewerPreferences> ReadSaved, TestWindowPresentationScope Scope);

    private static void RunArrangementFixture(PlaybackLaneMode[] modes, PlaybackChartViewerOptions chartSettings, Action<ArrangementFixture> body)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string settingsPath = workspace.GetPath("user.config");
        var charts = new Dictionary<string, PlaybackChart>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<PlaybackChart>();
        for (int i = 0; i < modes.Length; i++)
        {
            PlaybackLaneMode mode = modes[i];
            string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, $"arrangement{i}.bms", 120, 0);
            PlaybackChart chart = CreateChart(path, mode.ToString(), _ => ChartDisplay(mode), ModeHint(mode));
            charts[path] = chart;
            rows.Add(chart);
        }

        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        Settings values = TestSettingsFactory.OpenSettings(settingsPath);
        values.SinglePlayMode = true;
        values.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
        values.PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY;
        var settings = new SettingsPlaybackSettingsStore(() => values);
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            Chart = chartSettings,
        });
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            path => new ViewerClockPlayer(charts[path]));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings,
                rows.Select(chart => (object)(ChartTestValues.Empty() with { Path = chart.Path })).ToList(), _ => { });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                body(new ArrangementFixture(panel, view, editor, popup,
                    () => new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(settingsPath)).LoadViewerPreferences(), scope));
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    private static string ModeHint(PlaybackLaneMode mode) => mode switch
    {
        PlaybackLaneMode.Beat5 => "beat-5k",
        PlaybackLaneMode.Beat7 => "beat-7k",
        PlaybackLaneMode.Beat10 => "beat-10k",
        PlaybackLaneMode.Beat14 => "beat-14k",
        PlaybackLaneMode.Popn5 => "popn-5k",
        PlaybackLaneMode.Popn9 => "popn-9k",
        PlaybackLaneMode.Keyboard24 => "keyboard-24k",
        PlaybackLaneMode.Keyboard48 => "keyboard-24k-double",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static void StartRow(ArrangementFixture fixture, int row)
    {
        TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.Panel.StartAtIndex(row), "arrangement-start-" + row);
        TestUiDispatcherHost.ProcessQueuedPresentation();
    }

    private static T Named<T>(ArrangementFixture fixture, string name) where T : class => (T)fixture.Editor.FindName(name);

    private static int[] KeysOf(ArrangementFixture fixture, bool isRight) => fixture.Panel.ViewerPlacement!.SourceKeys(isRight).ToArray();

    /// <summary>
    /// R-RANDOMとSPLITの選択欄を操作すると、その再生のその側の配置だけが直ちに変わり、保存した方式・数列は変わりません（D3）。
    /// 数値指定へ切り替えると、鍵列がある側は表示中の配置を保存します（D5）。
    /// 曲を替えた後に古い再生へ届いた再抽選・選択・数列の要求は、新しい曲の配置を変えません（D4）。
    /// </summary>
    [TestMethod]
    public void ViewerSelectionsChangeOnlyThePlaybackAndNumericSwitchStoresTheDisplayedKeys()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Split1P },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat14, PlaybackLaneMode.Beat7], chart, fixture =>
        {
            StartRow(fixture, 0);
            Assert.IsNotNull(fixture.Panel.ViewerPlayback, "playback");
            Assert.IsFalse(KeysOf(fixture, false).Length == 0, "left keys " + fixture.Panel.ViewerPlacement?.Mode);
            PlaybackViewerPreferences before = fixture.ReadSaved();
            ComboBox leftRotation = Named<ComboBox>(fixture, "LeftRotation");
            ComboBox rightFirst = Named<ComboBox>(fixture, "RightSplitFirst");
            ComboBox rightSecond = Named<ComboBox>(fixture, "RightSplitSecond");
            Assert.IsTrue(leftRotation.IsEnabled && rightFirst.IsEnabled && rightSecond.IsEnabled);
            Assert.HasCount(12, leftRotation.Items);
            Assert.HasCount(6, rightFirst.Items);
            Assert.HasCount(24, rightSecond.Items);

            int[] rightBefore = KeysOf(fixture, true);
            int target = leftRotation.SelectedIndex == 0 ? 1 : 0;
            leftRotation.SelectedIndex = target;
            int[] expectedLeft = [.. ((PlaybackKeyChoice)leftRotation.SelectedItem).Keys];
            CollectionAssert.AreEqual(expectedLeft, KeysOf(fixture, false));
            CollectionAssert.AreEqual(rightBefore, KeysOf(fixture, true));
            Assert.AreEqual(before, fixture.ReadSaved(), "選択欄の操作は保存値を変えません。");

            int[] leftBefore = KeysOf(fixture, false);
            int firstTarget = rightFirst.SelectedIndex == 0 ? 1 : 0;
            int secondTarget = rightSecond.SelectedIndex == 0 ? 1 : 0;
            rightFirst.SelectedIndex = firstTarget;
            int[] afterFirst = KeysOf(fixture, true);
            Assert.AreEqual(3, PlaybackChartViewerPlacement.SplitBlackChoices[firstTarget].Length);
            CollectionAssert.AreEqual(PlaybackChartViewerPlacement.SplitBlackChoices[firstTarget], afterFirst[..3]);
            rightSecond.SelectedIndex = secondTarget;
            int[] afterSecond = KeysOf(fixture, true);
            CollectionAssert.AreEqual(PlaybackChartViewerPlacement.SplitBlackChoices[firstTarget], afterSecond[..3]);
            CollectionAssert.AreEqual(PlaybackChartViewerPlacement.SplitWhiteChoices[secondTarget], afterSecond[3..]);
            CollectionAssert.AreEqual(leftBefore, KeysOf(fixture, false));
            Assert.AreEqual(before, fixture.ReadSaved());
            Assert.AreEqual(firstTarget, rightFirst.SelectedIndex);
            Assert.AreEqual(secondTarget, rightSecond.SelectedIndex);

            // 数値指定へ切り替えると、鍵列がある側は表示中の配置を保存する（D5）。
            ComboBox leftArrangement = Named<ComboBox>(fixture, "LeftArrangement");
            ComboBox rightArrangement = Named<ComboBox>(fixture, "RightArrangement");
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_numeric);
            Assert.AreEqual(string.Concat(expectedLeft), fixture.ReadSaved().Chart.Left.Keys7);
            SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_numeric);
            Assert.AreEqual(string.Concat(afterSecond), fixture.ReadSaved().Chart.Right.Keys7);

            foreach (string automatic in new[] { "RANDOM(2356)", "SPLIT(2P)", Resources.Playback_viewer_arrangement_rotational })
            {
                SelectChoice(rightArrangement, automatic);
                string shown = string.Concat(KeysOf(fixture, true));
                SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_numeric);
                Assert.AreEqual(shown, fixture.ReadSaved().Chart.Right.Keys7, automatic);
            }

            // 曲を替えた後に、古い再生へ届いた要求は新しい曲の配置を変えない（D4）。
            SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_rotational);
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_rotational);
            PlaybackViewerPlayback stale = fixture.Panel.ViewerPlayback!;
            StartRow(fixture, 1);
            PlaybackViewerPlayback current = fixture.Panel.ViewerPlayback!;
            Assert.AreNotSame(stale, current);
            PlaybackChartViewerPlacement placement = current.Placement;
            fixture.Panel.RerollViewerArrangement(stale, false);
            fixture.Panel.SelectViewerArrangement(stale, false, PlaybackChartViewerPlacement.RotationChoices(7)[0]);
            fixture.Panel.CommitViewerArrangement(stale, false, PlaybackChartViewerArrangement.Mirror);
            fixture.Panel.CommitViewerSequence(stale, false, "7654321");
            Assert.AreSame(placement, current.Placement);
            Assert.AreEqual(PlaybackChartViewerArrangement.RotationalRandom, fixture.Panel.ViewerPreferences.Chart.Left.Arrangement);
        });
    }

    /// <summary>
    /// beat 5・7鍵の読取り専用表示とR-RANDOM・SPLITの選択表示は、数字セルを位置ではなく鍵番号で色分けします（E1）。
    /// PMS・24鍵と数値指定の編集欄は通常の文字です。
    /// </summary>
    [TestMethod]
    public void ViewerArrangementDisplayColorsDigitsByKeyNumber()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Random2356 },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat14, PlaybackLaneMode.Beat5, PlaybackLaneMode.Popn9, PlaybackLaneMode.Keyboard24], chart, fixture =>
        {
            StartRow(fixture, 0);
            PlaybackKeyArrangementView leftKeys = Named<PlaybackKeyArrangementView>(fixture, "LeftKeys");
            AssertColored(leftKeys, 7);
            ComboBox rightRotation = Named<ComboBox>(fixture, "RightRotation");
            AssertColored(Descendants<PlaybackKeyArrangementView>(rightRotation).Single(), 7);

            ComboBox leftArrangement = Named<ComboBox>(fixture, "LeftArrangement");
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_mirror);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            AssertColored(leftKeys, 7);
            // SPLITの選択欄の名前は、現在の言語のリソースどおりに、黒鍵・白鍵が方式に応じて入れ替わる（E2）。
            ComboBox first = Named<ComboBox>(fixture, "LeftSplitFirst");
            ComboBox second = Named<ComboBox>(fixture, "LeftSplitSecond");
            SelectChoice(leftArrangement, "SPLIT(1P)");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(Resources.Playback_viewer_split_black, AutomationProperties.GetName(first));
            Assert.AreEqual(Resources.Playback_viewer_split_white, AutomationProperties.GetName(second));
            SelectChoice(leftArrangement, "SPLIT(2P)");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(Resources.Playback_viewer_split_white, AutomationProperties.GetName(first));
            Assert.AreEqual(Resources.Playback_viewer_split_black, AutomationProperties.GetName(second));
            foreach (ComboBox choice in new[] { first, second })
            {
                AssertColored(Descendants<PlaybackKeyArrangementView>(choice).Single(), null);
            }

            // 色付きの表示は、コピー命令で配置の数列全体を渡す。OSのクリップボードは使わず、命令が対象へ届いた時点で受け取る。
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_random);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            AssertColored(leftKeys, 7);
            string? copied = null;
            ExecutedRoutedEventHandler intercept = (_, args) =>
            {
                if (args.Command != ApplicationCommands.Copy) { return; }
                copied = ((PlaybackKeyArrangementView)args.OriginalSource).Sequence;
                args.Handled = true;
            };
            fixture.View.AddHandler(CommandManager.PreviewExecutedEvent, intercept);
            try
            {
                Assert.IsTrue(ApplicationCommands.Copy.CanExecute(null, leftKeys));
                ApplicationCommands.Copy.Execute(null, leftKeys);
            }
            finally
            {
                fixture.View.RemoveHandler(CommandManager.PreviewExecutedEvent, intercept);
            }
            Assert.AreEqual(string.Concat(KeysOf(fixture, false)), copied);

            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_mirror);
            StartRow(fixture, 1);
            AssertColored(leftKeys, 5);
            // PMSと24鍵は色なしで、選択してコピーできる読取り専用の入力欄です。
            foreach ((int row, string expected) in new[] { (2, "987654321"), (3, string.Join(' ', Enumerable.Range(1, 24).Reverse())) })
            {
                StartRow(fixture, row);
                var box = (TextBox)leftKeys.Content;
                Assert.IsTrue(box.IsReadOnly);
                box.SelectAll();
                Assert.AreEqual(expected, box.SelectedText);
                Assert.IsTrue(ApplicationCommands.Copy.CanExecute(null, box));
            }

            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_numeric);
            Assert.IsFalse(Named<PlaybackKeyArrangementView>(fixture, "LeftKeys").IsVisible, "数値指定は編集欄を使います。");
            Assert.IsTrue(Named<TextBox>(fixture, "LeftSequence").IsVisible);
        });

        static void AssertColored(PlaybackKeyArrangementView view, int? count)
        {
            Border[] cells = ((StackPanel)view.Content).Children.Cast<Border>().ToArray();
            if (count is int expected) { Assert.HasCount(expected, cells); }
            Assert.IsNotEmpty(cells);
            foreach (Border cell in cells)
            {
                var text = (TextBlock)cell.Child;
                bool black = int.Parse(text.Text) % 2 == 0;
                Assert.AreEqual(black ? Color.FromRgb(0x43, 0x74, 0xB9) : Color.FromRgb(0xDE, 0xDF, 0xE3), ((SolidColorBrush)cell.Background).Color, text.Text);
                Assert.AreEqual(black ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x30, 0x30, 0x30), ((SolidColorBrush)text.Foreground).Color, text.Text);
            }
        }
    }

    /// <summary>
    /// 数値指定の入力中に必要幅が増えると使える幅まで広がり、超えた分は横スクロールで末尾まで到達できます。
    /// 初回の幅に固定する誤りと、拡大後に内容が切れたままになる誤りを検出します。
    /// </summary>
    [TestMethod]
    public void ViewerSettingsExpandAndScrollForLongSequenceInput()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7], chart, fixture =>
        {
            StartRow(fixture, 0);
            var content = (Border)fixture.View.FindName("playerSettingsContent");
            var scroll = (ScrollViewer)fixture.View.FindName("playerSettingsScroll");
            TextBox sequence = Named<TextBox>(fixture, "LeftSequence");
            Assert.IsTrue(sequence.IsVisible && sequence.IsEnabled);
            double initial = content.ActualWidth;
            sequence.Text = new string('1', 2048);
            TestUiDispatcherHost.ProcessQueuedPresentation();

            Assert.IsGreaterThan(initial, content.ActualWidth);
            Assert.IsGreaterThan(0d, scroll.ScrollableWidth);
            scroll.ScrollToRightEnd();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual(scroll.ScrollableWidth, scroll.HorizontalOffset, 1d);
        });
    }

    /// <summary>
    /// 24鍵・48鍵だけ配置とDP右が縦に並び、停止すると横並びに戻ることを実パネルで確認します。
    /// 鍵数とDPの取り違え、配置欄の重なり、プレイサイドとDP FLIPの切替誤りや皿幅・DP右の無効化を検出します。
    /// 編集先は閉じている間の採用や同じ譜面の再開でも実モードに同期し、手動で変えても配置は変わりません。
    /// </summary>
    [TestMethod]
    public void ViewerSettingsStackArrangementsOnlyForKeyboardCharts()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Normal },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Normal },
        };
        PlaybackLaneMode[] modes = [PlaybackLaneMode.Beat7, PlaybackLaneMode.Beat14, PlaybackLaneMode.Popn9,
            PlaybackLaneMode.Beat5, PlaybackLaneMode.Beat10, PlaybackLaneMode.Popn5, PlaybackLaneMode.Keyboard24, PlaybackLaneMode.Keyboard48];
        string[] expected = ["7KEYS", "14KEYS", "9KEYS", "5KEYS", "10KEYS", "9KEYS", "24KEYS", "48KEYS"];
        RunArrangementFixture(modes, chart, fixture =>
        {
            AssertPlayOptionStates(fixture, PlaybackLaneMode.Unsupported, "再生前");
            for (int row = 0; row < modes.Length; row++)
            {
                var toggle = (Button)fixture.View.FindName("playerSettingsButton");
                if (modes[row] == PlaybackLaneMode.Popn5)
                {
                    Click(toggle);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsFalse(fixture.Popup.IsOpen);
                }
                StartRow(fixture, row);
                if (modes[row] == PlaybackLaneMode.Popn5)
                {
                    Click(toggle);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(fixture.Popup.IsOpen);
                }
                Assert.AreEqual(modes[row], fixture.Panel.ViewerPlacement?.Mode, "row " + row);
                AssertPlayOptionStates(fixture, modes[row], modes[row].ToString());
                ComboBox target = Named<ComboBox>(fixture, "SkinMode");
                Assert.AreEqual(expected[row], ((ComboBoxItem)target.SelectedItem).Content);
                PlaybackChartViewerPlacement? placement = fixture.Panel.ViewerPlacement;
                SelectChoice(target, "9KEYS");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreSame(placement, fixture.Panel.ViewerPlacement);
                Assert.IsFalse(Named<FrameworkElement>(fixture, "ScratchWidth").IsVisible);
                Assert.IsTrue(Named<FrameworkElement>(fixture, "FlashJudgmentLine").IsVisible);
                Assert.AreEqual(Resources.Playback_viewer_lower_width, Named<Label>(fixture, "KeyWidthPmsLabel").Content);
                Assert.AreEqual(Resources.Playback_viewer_upper_width, Named<Label>(fixture, "BlackKeyWidthPmsLabel").Content);
                Assert.AreEqual(((FrameworkElement)Named<FrameworkElement>(fixture, "KeyWidth").Parent).ActualWidth,
                    ((FrameworkElement)Named<FrameworkElement>(fixture, "BlackKeyWidth").Parent).ActualWidth, 1);
                SelectChoice(target, "7KEYS");
                if (row == 1)
                {
                    Assert.IsTrue(Named<CheckBox>(fixture, "FlipDouble").IsVisible);
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.Panel.HandleStopButton(), "arrangement-restart");
                    StartRow(fixture, row);
                    Assert.AreEqual(expected[row], ((ComboBoxItem)target.SelectedItem).Content);
                }
            }

            TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.Panel.HandleStopButton(), "arrangement-stop");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            AssertPlayOptionStates(fixture, PlaybackLaneMode.Unsupported, "停止後");
        });

        static void AssertPlayOptionStates(ArrangementFixture fixture, PlaybackLaneMode mode, string state)
        {
            Rect Bounds(string name)
            {
                FrameworkElement field = Named<FrameworkElement>(fixture, name);
                return new Rect(field.TranslatePoint(new Point(), fixture.Editor), field.RenderSize);
            }

            Rect left = Bounds("LeftArrangement");
            Rect right = Bounds("RightArrangement");
            if (mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48)
            {
                Assert.IsTrue(Bounds("LeftArrangementCell").Bottom <= right.Top && right.Left < left.Right, state);
            }
            else
            {
                Assert.IsTrue(left.Right <= right.Left && right.Top < left.Bottom, state);
            }

            bool isDouble = mode is PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14 or PlaybackLaneMode.Keyboard48;
            FrameworkElement playsideCell = Named<FrameworkElement>(fixture, "PlaysideCell");
            ComboBox playside = Named<ComboBox>(fixture, "Playside");
            CheckBox flipDouble = Named<CheckBox>(fixture, "FlipDouble");
            PlaybackViewerNumberInput scratchWidth = Named<PlaybackViewerNumberInput>(fixture, "ScratchWidth");
            if (isDouble)
            {
                Assert.AreEqual(Visibility.Hidden, playsideCell.Visibility, state);
                Assert.IsFalse(playside.IsVisible, state);
                Assert.IsTrue(flipDouble.IsVisible && flipDouble.IsEnabled, state);
            }
            else
            {
                Assert.IsTrue(playside.IsVisible && playside.IsEnabled, state);
                Assert.AreEqual(Visibility.Hidden, flipDouble.Visibility, state);
                Assert.IsFalse(flipDouble.IsVisible, state);
            }

            // 皿幅はPMSの編集時だけ行ごと畳み、他の枠では入力できる。
            bool pms = mode is PlaybackLaneMode.Popn5 or PlaybackLaneMode.Popn9;
            var scratchWidthRow = (FrameworkElement)scratchWidth.Parent;
            foreach (FrameworkElement element in new[] { scratchWidthRow, scratchWidth, scratchWidth.TextEditor })
            {
                Assert.AreEqual(!pms, element.IsVisible && element.IsEnabled, state + " " + element.GetType().Name);
            }

            foreach (string name in new[] { "RightArrangement", "RightArrangementCell" })
            {
                FrameworkElement element = Named<FrameworkElement>(fixture, name);
                Assert.IsTrue(element.IsVisible && element.IsEnabled, state + " " + name);
            }
        }
    }

    /// <summary>
    /// 色なし（PMS 9鍵・24鍵）のR-RANDOMの選択欄は、項目と選択表示に入力欄を持たず、マウスとUIオートメーションで項目を選べます。
    /// 選んだ項目がその再生のその側の配置になります。
    /// </summary>
    /// <remarks>
    /// 項目に読取り専用の入力欄を置くと、クリックが入力欄に奪われて選べず、ハイライトも覆われます。
    /// 開いたドロップダウンの項目の中央を当たり判定し、当たった要素が入力欄の中でないことと、そこへ届くマウスの押下・解放で選べることを確かめます。
    /// 合成した押下・解放は実入力のフォーカス移動と捕捉を再現しないため、入力欄が混入する誤りは、項目・選択表示の入力欄の有無と当たり判定で検出します。
    /// </remarks>
    [TestMethod]
    public void ViewerRotationChoicesWithoutColorsCanBeSelectedByMouseAndAutomation()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
        };
        RunArrangementFixture([PlaybackLaneMode.Popn9, PlaybackLaneMode.Keyboard24], chart, fixture =>
        {
            ComboBox rotation = Named<ComboBox>(fixture, "LeftRotation");
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            foreach ((int row, int keyCount) in new[] { (0, 9), (1, 24) })
            {
                StartRow(fixture, row);
                Assert.IsTrue(rotation.IsVisible && rotation.IsEnabled, "row " + row);
                Assert.HasCount(2 * (keyCount - 1), rotation.Items);
                PlaybackKeyArrangementView selectionView = Descendants<PlaybackKeyArrangementView>(rotation).Single();
                Assert.IsInstanceOfType<TextBlock>(selectionView.Content);
                Assert.IsEmpty(Descendants<TextBox>(selectionView).ToArray(), "選択表示に入力欄を置きません。");

                // マウス: 開いたドロップダウンの項目の中央へ届く押下・解放で選ぶ。
                var dropDown = (Popup)rotation.Template.FindName("PART_Popup", rotation);
                fixture.Scope.TrackPopup(dropDown);
                var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler onOpened = (_, _) => opened.TrySetResult();
                dropDown.Opened += onOpened;
                try
                {
                    rotation.IsDropDownOpen = true;
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(opened.Task, "rotation-dropdown-" + row);
                }
                finally
                {
                    dropDown.Opened -= onOpened;
                }

                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(rotation.IsDropDownOpen);
                ComboBoxItem target = Enumerable.Range(0, rotation.Items.Count)
                    .Where(index => index != rotation.SelectedIndex)
                    .Select(index => rotation.ItemContainerGenerator.ContainerFromIndex(index))
                    .OfType<ComboBoxItem>()
                    .First(item => item.IsVisible);
                int targetIndex = rotation.ItemContainerGenerator.IndexFromContainer(target);
                Assert.IsEmpty(Descendants<TextBox>(target).ToArray(), "項目に入力欄を置きません。");
                PlaybackKeyArrangementView itemView = Descendants<PlaybackKeyArrangementView>(target).Single();
                Assert.IsFalse(itemView.Focusable);
                Point center = itemView.TranslatePoint(new Point(itemView.ActualWidth / 2, itemView.ActualHeight / 2), target);
                DependencyObject? hit = VisualTreeHelper.HitTest(target, center)?.VisualHit;
                Assert.IsNotNull(hit, "項目の中央に当たる要素があります。");
                for (DependencyObject? node = hit; node is not null && !ReferenceEquals(node, target); node = VisualTreeHelper.GetParent(node))
                {
                    Assert.IsNotInstanceOfType<TextBoxBase>(node, "クリックを入力欄が受け取ります。");
                }

                UIElement pressed = hit as UIElement ?? Ancestor<UIElement>(hit);
                pressed.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
                pressed.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(targetIndex, rotation.SelectedIndex, "マウスで項目を選べます。");
                Assert.IsFalse(rotation.IsDropDownOpen);
                CollectionAssert.AreEqual(((PlaybackKeyChoice)rotation.Items[targetIndex]).Keys.ToArray(), KeysOf(fixture, false));

                // UIオートメーション: 項目の選択パターンで選ぶ。
                int automationIndex = targetIndex == 0 ? 1 : 0;
                var peer = (ComboBoxAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(rotation);
                AutomationPeer itemPeer = peer.GetChildren().OfType<SelectorItemAutomationPeer>()
                    .Single(child => ReferenceEquals(child.Item, rotation.Items[automationIndex]));
                // 項目の自動化名は、レコードの既定の文字列ではなく表示と同じ数列。
                int[] automationKeys = [.. ((PlaybackKeyChoice)rotation.Items[automationIndex]).Keys];
                Assert.AreEqual(keyCount > 9 ? string.Join(' ', automationKeys) : string.Concat(automationKeys), itemPeer.GetName());
                ((ISelectionItemProvider)itemPeer.GetPattern(PatternInterface.SelectionItem)).Select();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(automationIndex, rotation.SelectedIndex, "UIオートメーションで項目を選べます。");
                CollectionAssert.AreEqual(((PlaybackKeyChoice)rotation.Items[automationIndex]).Keys.ToArray(), KeysOf(fixture, false));
                Assert.AreEqual(saved, fixture.ReadSaved(), "選択欄の操作は保存値を変えません。");
            }
        });

        static T Ancestor<T>(DependencyObject node) where T : DependencyObject
        {
            for (DependencyObject? current = VisualTreeHelper.GetParent(node); current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is T match) { return match; }
            }

            throw new AssertFailedException("祖先に " + typeof(T).Name + " がありません。");
        }
    }

    /// <summary>Playside=P2で単独の皿・ホイールが右になり、設定欄の選択がその再生の譜面設定へ届きます（D9）。BGAの位置と縦横比は実パネルのBGAケースで確認します。</summary>
    [TestMethod]
    public void ViewerPlaysideMovesTheSinglePlayScratchToTheRight()
    {
        RunArrangementFixture([PlaybackLaneMode.Beat7], PlaybackChartViewerSettings.Default, fixture =>
        {
            StartRow(fixture, 0);
            double ScratchX()
            {
                var lanes = new PlaybackChartViewerLanes(fixture.Panel.ViewerPlacement!, fixture.Panel.ViewerPreferences.Resolve(PlaybackSkinMode.Keys7));
                PlaybackChartViewerLane scratch = lanes.Lanes.Single(lane => lane.Input == 8);
                return scratch.X;
            }

            double left = ScratchX();
            Assert.AreEqual(0d, left, 4, "P1では皿が左端のレーンです。");
            SelectChoice(Named<ComboBox>(fixture, "Playside"), "2P");
            Assert.AreEqual(PlaybackChartViewerPlayside.P2, fixture.ReadSaved().Chart.Playside);
            double right = ScratchX();
            Assert.IsGreaterThan(left, right, "P2では皿が右に移ります。");
            var lanes = new PlaybackChartViewerLanes(fixture.Panel.ViewerPlacement!, fixture.Panel.ViewerPreferences.Resolve(PlaybackSkinMode.Keys7));
            Assert.AreEqual(lanes.Lanes.Max(lane => lane.X), right, "P2では皿が右端のレーンです。");
            SelectChoice(Named<ComboBox>(fixture, "Playside"), "1P");
            Assert.AreEqual(left, ScratchX());
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) { yield return match; }
            foreach (T nested in Descendants<T>(child)) { yield return nested; }
        }
    }
}
