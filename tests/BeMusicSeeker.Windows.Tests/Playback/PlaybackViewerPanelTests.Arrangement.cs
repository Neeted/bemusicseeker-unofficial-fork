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
    /// <summary>配置表示欄の検査に使う、採用譜面の種類ごとの再生を持つ実パネルと再生設定です。</summary>
    private sealed record ArrangementFixture(
        PlaybackPanelViewModel Panel, PlaybackPanelView View, PlaybackChartViewerSettingsEditor Editor, Popup Popup,
        Func<PlaybackViewerPreferences> ReadSaved, Settings Settings, TestWindowPresentationScope Scope);

    private static void RunArrangementFixture(PlaybackLaneMode[] modes, PlaybackChartViewerOptions chartSettings, Action<ArrangementFixture> body,
        bool openSettings = true)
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
                rows.Select(chart => (object)(ChartTestValues.Empty() with { Path = chart.Path })).ToList());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                if (openSettings)
                {
                    Click((Button)view.FindName("playerSettingsButton"));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen);
                }
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                body(new ArrangementFixture(panel, view, editor, popup,
                    () =>
                    {
                        FlushSettings(values);
                        return new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(settingsPath)).LoadViewerPreferences();
                    }, values, scope));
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

    private static Border[] OrderTiles(PlaybackKeyOrderEditor editor) => ((Panel)editor.Content).Children.Cast<Border>().ToArray();

    private static string DisplayedSequence(PlaybackKeyOrderEditor editor) =>
        string.Concat(OrderTiles(editor).Select(tile => ((TextBlock)tile.Child).Text));

    private static Point TileCenter(Border tile, UIElement relativeTo) =>
        tile.TranslatePoint(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2), relativeTo);

    /// <summary>
    /// R-RANDOMとSPLITの選択欄を操作すると、現在曲のその側の配置だけが直ちに変わり、保存した方式・数列は変わりません（D3）。
    /// 選んだ配置は起動中だけ保持し、曲を替えても同じ側・鍵数の配置を保ちます。
    /// 数値指定へ切り替えると、鍵列がある側は表示中の配置を保存します（D5）。
    /// 曲を替えた後に古い再生へ届いた再抽選・選択・数列の要求と、再生前に作られて再生中に届いた要求は、新しい曲の配置を変えません（D4）。
    /// </summary>
    /// <remarks>再生ごとに抽選し直す誤りと、宛先を確かめずに再生前の要求を現在曲へ適用する誤りを検出します。</remarks>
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
            int[] keptLeft = KeysOf(fixture, false);
            StartRow(fixture, 1);
            PlaybackViewerPlayback current = fixture.Panel.ViewerPlayback!;
            Assert.AreNotSame(stale, current);
            CollectionAssert.AreEqual(keptLeft, KeysOf(fixture, false), "曲を替えても、同じ側・鍵数の配置を保ちます。");
            PlaybackChartViewerPlacement placement = current.Placement;
            fixture.Panel.RerollViewerArrangement(stale, false);
            fixture.Panel.SelectViewerArrangement(stale, false, PlaybackChartViewerPlacement.RotationChoices(7)[0]);
            fixture.Panel.CommitViewerArrangement(stale, false, PlaybackChartViewerArrangement.Mirror);
            fixture.Panel.CommitViewerSequence(stale, false, "7654321");
            fixture.Panel.RerollViewerArrangement(null, false);
            fixture.Panel.SelectViewerArrangement(null, false, PlaybackChartViewerPlacement.RotationChoices(7)[0]);
            fixture.Panel.CommitViewerArrangement(null, false, PlaybackChartViewerArrangement.Mirror);
            Assert.AreSame(placement, current.Placement);
            Assert.AreEqual(PlaybackChartViewerArrangement.RotationalRandom, fixture.Panel.ViewerPreferences.Chart.Left.Arrangement);
        });
    }

    /// <summary>
    /// RANDOM系の配置は、画面の左右と鍵数ごとに起動中だけ保持し、保存しません（A1～A7）。
    /// 再生前の設定欄は配置を表示して再抽選・選択でき、その配置を次の再生でそのまま使います。曲を替えても、別の鍵数の曲を挟んでも配置を保ちます。
    /// 方式を選び直すとその側の保持値を捨て、新しい方式の配置にします。鍵列のないSP中の右でも再抽選・選択でき、DPの再生でその配置を使います。
    /// 数値指定へ切り替えると、鍵列のない側でも表示中の保持値を保存します。
    /// </summary>
    /// <remarks>
    /// 再生ごとに抽選し直す誤り、再生前の設定欄を空欄・操作不可にする誤り、方式を変えても古い配置を持ち越す誤り、
    /// 保持値を設定ファイルへ保存する誤りを検出します。24鍵のRANDOMは24!通りあるため、捨てた後の配置の一致は偶然には起きません。
    /// </remarks>
    [TestMethod]
    public void ViewerAutomaticArrangementsPersistForTheSessionPerSideAndKeyCount()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Random },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7, PlaybackLaneMode.Beat7, PlaybackLaneMode.Keyboard24, PlaybackLaneMode.Beat14], chart, fixture =>
        {
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            Button leftReroll = Named<Button>(fixture, "LeftReroll");
            Button rightReroll = Named<Button>(fixture, "RightReroll");
            PlaybackKeyArrangementView leftKeys = Named<PlaybackKeyArrangementView>(fixture, "LeftKeys");
            ComboBox rightRotation = Named<ComboBox>(fixture, "RightRotation");
            int[] Shown() => [.. leftKeys.Keys!];
            int[] ShownRight() => [.. ((PlaybackKeyChoice)rightRotation.SelectedItem).Keys];

            // 再生前も配置を表示し、再抽選・選択できる。
            Assert.IsNull(fixture.Panel.ViewerPlayback);
            Assert.IsTrue(leftReroll.IsVisible && leftReroll.IsEnabled);
            int[] first = Shown();
            CollectionAssert.AreEquivalent(Enumerable.Range(1, 7).ToArray(), first);
            Click(leftReroll);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            int[] kept = Shown();
            CollectionAssert.AreNotEqual(first, kept, "再抽選は直前と異なる配置にします。");
            Assert.IsTrue(rightRotation.IsEnabled, "再生前もR-RANDOMの選択欄を操作できます。");
            int rightChoice = rightRotation.SelectedIndex == 3 ? 4 : 3;
            rightRotation.SelectedIndex = rightChoice;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            int[] rightSelected = ShownRight();
            Assert.AreEqual(saved, fixture.ReadSaved(), "再抽選と選択は保存しません。");

            StartRow(fixture, 0);
            CollectionAssert.AreEqual(kept, KeysOf(fixture, false), "再生前に表示した配置を再生で使います。");
            StartRow(fixture, 1);
            CollectionAssert.AreEqual(kept, KeysOf(fixture, false), "曲を替えても抽選し直しません。");
            StartRow(fixture, 2);
            int[] keyboard = KeysOf(fixture, false);
            Assert.HasCount(24, keyboard);
            StartRow(fixture, 0);
            CollectionAssert.AreEqual(kept, KeysOf(fixture, false), "別の鍵数の曲を挟んでも、7鍵の配置を保ちます。");
            StartRow(fixture, 3);
            CollectionAssert.AreEqual(kept, KeysOf(fixture, false));
            CollectionAssert.AreEqual(rightSelected, KeysOf(fixture, true), "再生前に選んだ右の配置をDPの再生で使います。");

            // 方式を選び直すと、その側の保持値を捨てる。反対側は保つ。
            StartRow(fixture, 2);
            CollectionAssert.AreEqual(keyboard, KeysOf(fixture, false));
            int[] rightBefore = ShownRight();
            ComboBox leftArrangement = Named<ComboBox>(fixture, "LeftArrangement");
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_mirror);
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_random);
            CollectionAssert.AreNotEqual(keyboard, KeysOf(fixture, false), "方式を選び直すと抽選し直します。");
            SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_rotational);
            int[] rotated = KeysOf(fixture, false);
            Assert.IsTrue(PlaybackChartViewerPlacement.RotationChoices(24).Any(choice => choice.AsSpan().SequenceEqual(rotated)),
                "RANDOMからR-RANDOMへ変えると、R-RANDOMの選択肢の配置になります。");
            CollectionAssert.AreEqual(rightBefore, ShownRight(), "反対側の保持値は保ちます。");

            // SP中の右（鍵列なし）でも再抽選でき、DPの再生でその配置を使う。
            StartRow(fixture, 0);
            Assert.IsTrue(KeysOf(fixture, true).Length == 0, "前提: SPの右には鍵列がありません。");
            Assert.IsTrue(rightReroll.IsVisible && rightReroll.IsEnabled);
            Click(rightReroll);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            int[] rightRerolled = ShownRight();
            CollectionAssert.AreNotEqual(rightSelected, rightRerolled);
            Assert.HasCount(7, rightRerolled);
            StartRow(fixture, 3);
            CollectionAssert.AreEqual(rightRerolled, KeysOf(fixture, true));

            // 鍵列のない側で数値指定へ切り替えると、表示中の保持値を保存する。
            StartRow(fixture, 0);
            SelectChoice(Named<ComboBox>(fixture, "RightArrangement"), Resources.Playback_viewer_arrangement_numeric);
            Assert.AreEqual(string.Concat(rightRerolled), fixture.ReadSaved().Chart.Right.Keys7);
            Assert.AreEqual(string.Concat(rightRerolled), Named<TextBox>(fixture, "RightSequence").Text);
        });
    }

    /// <summary>外部方式の設定を開いても左右の配置は未抽選のままです。開いたまま内蔵へ戻すと、初めて表示した両側の配置を数値指定へ引き継げます。</summary>
    /// <remarks>R-RANDOMでは正規・MIRRORにならないため、非表示中の抽選の有無を、乱数や内部の保持値を読まず保存順で識別します。</remarks>
    [TestMethod]
    public void ViewerExternalSettingsLeaveArrangementsUndrawnUntilTheEditorIsShown()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom, Keys7 = "1234567" },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom, Keys7 = "7654321" },
        };
        RunArrangementFixture([], chart, fixture =>
        {
            PlaybackPanelViewModel panel = fixture.Panel;
            var button = (Button)fixture.View.FindName("playerSettingsButton");
            ISettingsDialogPlaybackRuntimePort runtime = panel;
            Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--play {filePath}", out ExternalProgramArgumentTemplate arguments, out _));
            var external = new ExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, "mBMplay.exe", arguments);
            void UseInternal() => runtime.UsePlayerForNextPlayback(PlaybackPlayerKind.Internal, () => new FakeBmsPlayer(), supportsBmson: true);
            void OpenExternal()
            {
                runtime.UseExternalProgramForNextPlayback(external);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Click(button);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(fixture.Popup.IsOpen);
                Assert.IsFalse(fixture.Editor.IsVisible);
            }

            OpenExternal();
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClosed(object? sender, EventArgs args) => closed.TrySetResult();
            fixture.Popup.Closed += OnClosed;
            try
            {
                Click(button);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "外部方式の設定を閉じる");
            }
            finally { fixture.Popup.Closed -= OnClosed; }
            UseInternal();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsFalse(fixture.Popup.IsOpen);
            // 内蔵の設定を表示せず、設定欄と同じ切替入口で実際に書かれた数列を読む。
            panel.CommitViewerArrangement(null, false, PlaybackChartViewerArrangement.Numeric);
            panel.CommitViewerArrangement(null, true, PlaybackChartViewerArrangement.Numeric);
            Assert.AreEqual(chart.Left.Keys7, fixture.ReadSaved().Chart.Left.Keys7, "非表示中は左を抽選しません。");
            Assert.AreEqual(chart.Right.Keys7, fixture.ReadSaved().Chart.Right.Keys7, "非表示中は右を抽選しません。");

            panel.CommitViewerArrangement(null, false, PlaybackChartViewerArrangement.RotationalRandom);
            panel.CommitViewerArrangement(null, true, PlaybackChartViewerArrangement.RotationalRandom);
            OpenExternal();
            UseInternal();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsTrue(fixture.Popup.IsOpen && fixture.Editor.IsVisible);
            foreach (string side in new[] { "Left", "Right" })
            {
                ComboBox rotation = Named<ComboBox>(fixture, side + "Rotation");
                Assert.IsTrue(rotation.IsVisible && rotation.IsEnabled);
                var selected = rotation.SelectedItem as PlaybackKeyChoice;
                Assert.IsNotNull(selected, side + ": 表示に戻ったときに抽選した配置を選択します。");
                string shown = string.Concat(selected.Keys);
                Assert.AreNotEqual("1234567", shown);
                Assert.AreNotEqual("7654321", shown);
                SelectChoice(Named<ComboBox>(fixture, side + "Arrangement"), Resources.Playback_viewer_arrangement_numeric);
                Assert.AreEqual(shown, side == "Left" ? fixture.ReadSaved().Chart.Left.Keys7 : fixture.ReadSaved().Chart.Right.Keys7);
            }
        }, openSettings: false);
    }

    /// <summary>設定を閉じた音声のみのSPでは、Readyで使った左だけを抽選します。停止後の数値指定は左の実配置と右の保存順をそれぞれ引き継ぎます。</summary>
    [TestMethod]
    public void ViewerSoundOnlyReadyUsesOnlyThePlayedSideBeforeTheEditorIsShown()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom, Keys7 = "1234567" },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom, Keys7 = "7654321" },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7], chart, fixture =>
        {
            StartRow(fixture, 0);
            Assert.IsFalse(fixture.Popup.IsOpen);
            string played = string.Concat(KeysOf(fixture, false));
            Assert.AreNotEqual("1234567", played);
            Assert.AreNotEqual("7654321", played);
            Assert.IsEmpty(KeysOf(fixture, true));
            TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.Panel.HandleStopButton(), "音声のみのSPを停止");
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsNull(fixture.Panel.ViewerPlayback);
            fixture.Panel.CommitViewerArrangement(null, false, PlaybackChartViewerArrangement.Numeric);
            fixture.Panel.CommitViewerArrangement(null, true, PlaybackChartViewerArrangement.Numeric);
            Assert.AreEqual(played, fixture.ReadSaved().Chart.Left.Keys7);
            Assert.AreEqual(chart.Right.Keys7, fixture.ReadSaved().Chart.Right.Keys7);
        }, openSettings: false);
    }

    /// <summary>未確定の数列は、反対側の再抽選・R-RANDOM・SPLITや普通の画面更新で消えません。操作した側にだけ配置を反映し、数列の確定で初めて保存します。</summary>
    /// <remarks>再抽選は実ボタンのUIA Invoke、選択は実ComboBoxの選択変更から入り、論理フォーカスを保ちます。ComboBoxのUIA接続は選択欄自体のテストに分担します。</remarks>
    [TestMethod]
    [DataRow(false, "再抽選")]
    [DataRow(false, "R-RANDOM")]
    [DataRow(true, "SPLIT")]
    public void ViewerOtherSideChangesPreserveUncommittedSequence(bool editRight, string operation)
    {
        const string committed = "2345671", draft = "7654321";
        var numeric = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = committed };
        var automatic = new PlaybackChartViewerSideSettings
        {
            Arrangement = operation switch
            {
                "再抽選" => PlaybackChartViewerArrangement.Random,
                "R-RANDOM" => PlaybackChartViewerArrangement.RotationalRandom,
                "SPLIT" => PlaybackChartViewerArrangement.Split1P,
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            },
        };
        PlaybackChartViewerOptions chart = new() { Left = editRight ? automatic : numeric, Right = editRight ? numeric : automatic };
        RunArrangementFixture([PlaybackLaneMode.Beat14], chart, fixture =>
        {
            StartRow(fixture, 0);
            string edit = editRight ? "Right" : "Left", other = editRight ? "Left" : "Right";
            TextBox sequence = Named<TextBox>(fixture, edit + "Sequence");
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, edit + "Order");
            DependencyObject scope = FocusManager.GetFocusScope(sequence);
            FocusManager.SetFocusedElement(scope, sequence);
            sequence.Text = draft;
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            int[] otherBefore = KeysOf(fixture, !editRight);

            Assert.IsTrue(fixture.Popup.IsOpen && sequence.IsVisible);
            if (operation == "再抽選") { InvokeReroll(); }
            else { SelectOtherSide(); }
            TestUiDispatcherHost.ProcessQueuedPresentation();
            CollectionAssert.AreNotEqual(otherBefore, KeysOf(fixture, !editRight), "反対側の操作は実際の配置を変更します。");
            AssertDraft(operation);

            int[] otherAfter = KeysOf(fixture, !editRight);
            SelectChoice(Named<ComboBox>(fixture, "SkinMode"), "9KEYS");
            AssertDraft("スキンの編集先だけ変更");

            Assert.IsTrue(PressKey(sequence, Key.Enter));
            Assert.AreEqual(draft, sequence.Text);
            Assert.AreEqual(draft, DisplayedSequence(order));
            Assert.AreEqual(draft, string.Concat(KeysOf(fixture, editRight)));
            Assert.AreEqual(draft, (editRight ? fixture.ReadSaved().Chart.Right : fixture.ReadSaved().Chart.Left).Keys7);
            CollectionAssert.AreEqual(otherAfter, KeysOf(fixture, !editRight), "数列を確定しても反対側の配置は維持します。");

            void InvokeReroll()
            {
                var peer = new ButtonAutomationPeer(Named<Button>(fixture, other + "Reroll"));
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
            }

            void SelectOtherSide()
            {
                bool rotation = operation == "R-RANDOM";
                ComboBox choice = Named<ComboBox>(fixture, other + (rotation ? "Rotation" : "SplitFirst"));
                Assert.IsTrue(choice.IsVisible && choice.IsEnabled && !choice.IsDropDownOpen);
                Assert.AreSame(fixture.Panel, choice.DataContext);
                int target = choice.SelectedIndex == 0 ? 1 : 0;
                var option = (PlaybackKeyChoice)choice.Items[target];
                choice.SelectedIndex = target;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(target, choice.SelectedIndex);
                CollectionAssert.AreEqual(option.Keys.ToArray(), rotation ? KeysOf(fixture, !editRight) : KeysOf(fixture, !editRight)[..3]);
            }

            void AssertDraft(string stage)
            {
                Assert.AreSame(sequence, FocusManager.GetFocusedElement(scope), stage + ": 数列欄に論理フォーカスが残ります。");
                Assert.AreEqual(draft, sequence.Text, stage + ": 入力途中の文字を消しません。");
                Assert.AreEqual(committed, DisplayedSequence(order), stage + ": タイルは確定順のままです。");
                Assert.AreEqual(committed, string.Concat(KeysOf(fixture, editRight)), stage + ": 再生は確定順のままです。");
                Assert.AreEqual(saved, fixture.ReadSaved(), stage + ": 下書きは保存しません。");
            }
        });
    }

    /// <summary>
    /// 再抽選ボタンは、RANDOM・R-RANDOMの全鍵数と、7鍵のRANDOM(2356)・SPLITのときだけ表示します（B1）。
    /// それ以外の方式・鍵数では枠を残さずに隠し、隣の欄がセルの左端から始まります（B2）。
    /// </summary>
    /// <remarks>表示の可否の全組合せはCoreの再抽選の判定で確認し、ここでは設定欄への接続を代表的な鍵数で確認します。グレーアウトで代用する誤りと、隠しても枠を残す誤りを検出します。</remarks>
    [TestMethod]
    public void ViewerRerollButtonAppearsOnlyForRandomizableArrangements()
    {
        RunArrangementFixture([PlaybackLaneMode.Beat7, PlaybackLaneMode.Beat5, PlaybackLaneMode.Popn9, PlaybackLaneMode.Keyboard24], new(), fixture =>
        {
            Button reroll = Named<Button>(fixture, "LeftReroll");
            FrameworkElement cell = Named<FrameworkElement>(fixture, "LeftArrangementCell");
            ComboBox arrangement = Named<ComboBox>(fixture, "LeftArrangement");
            string[] all =
            [
                Resources.Playback_viewer_arrangement_normal, Resources.Playback_viewer_arrangement_mirror, Resources.Playback_viewer_arrangement_random,
                Resources.Playback_viewer_arrangement_rotational, "RANDOM(2356)", "SPLIT(1P)", "SPLIT(2P)", Resources.Playback_viewer_arrangement_numeric,
            ];
            foreach (int? row in new int?[] { null, 0, 1, 2, 3 })
            {
                if (row is { } index) { StartRow(fixture, index); }
                int count = PlaybackChartViewerPlacement.DisplayKeyCount(fixture.Panel.ViewerPlacement, false);
                foreach (string choice in all)
                {
                    SelectChoice(arrangement, choice);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    bool expected = choice == Resources.Playback_viewer_arrangement_random || choice == Resources.Playback_viewer_arrangement_rotational
                        || (count == 7 && (choice == "RANDOM(2356)" || choice.StartsWith("SPLIT", StringComparison.Ordinal)));
                    string context = $"{row}:{count}:{choice}";
                    if (expected)
                    {
                        Assert.IsTrue(reroll.IsVisible && reroll.IsEnabled, context);
                        continue;
                    }

                    Assert.AreEqual(Visibility.Collapsed, reroll.Visibility, context);
                    FrameworkElement next = new FrameworkElement?[]
                    {
                        Named<FrameworkElement>(fixture, "LeftNumeric"), Named<FrameworkElement>(fixture, "LeftKeys"),
                        Named<FrameworkElement>(fixture, "LeftRotation"), Named<FrameworkElement>(fixture, "LeftSplit"),
                    }.Single(element => element!.IsVisible)!;
                    double pixel = 1d / VisualTreeHelper.GetDpi(cell).DpiScaleX;
                    Assert.AreEqual(cell.TranslatePoint(default, fixture.Editor).X, next.TranslatePoint(default, fixture.Editor).X, pixel, context + ": 隠したボタンの枠を残しません。");
                }
            }
        });
    }

    /// <summary>
    /// 数値指定の並べ替え欄は、ドラッグで掴んだ鍵を離した位置へ挿入し、離した時点で保存して現在曲と数列欄へ反映します（C1・C2・C5）。
    /// 離すまでは保存値も現在曲も変えず、ドラッグ中のEscは元の並びに戻して保存しません（C3）。
    /// ←→は選択だけを動かし、Ctrl+←→は選んだ鍵を一つ移し、Ctrl+Home/Endは端へ移して、それぞれ一回ごとに保存します（C4）。
    /// 未確定の数列から最初に押した位置の鍵を、更新後の順序で移せます。24・48鍵では数列欄を下に置き、全タイルへ到達できます（C6）。
    /// </summary>
    /// <remarks>
    /// 物理的なマウス・修飾キーの入力は実機確認に分担し、本番の入力処理が呼ぶ明示的な入力の境界から操作します。
    /// ドロップを交換として扱う誤り、ドラッグ中に保存する誤り、取消で保存する誤り、キー操作で保存しない誤りを検出します。
    /// </remarks>
    [TestMethod]
    public void ViewerKeyOrderEditorInsertsOnDropAndCommitsEachKeyboardMove()
    {
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "1234567" },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7, PlaybackLaneMode.Keyboard24, PlaybackLaneMode.Keyboard48], chart, fixture =>
        {
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, "LeftOrder");
            TextBox sequence = Named<TextBox>(fixture, "LeftSequence");
            Point Center(int index) => TileCenter(OrderTiles(order)[index], order);
            // 非アクティブな実パネルでは、OSフォーカスやマウス捕捉ではなく、押下位置と論理フォーカスの移動を入力にする。
            void FocusOrder() => FocusManager.SetFocusedElement(FocusManager.GetFocusScope(order), order);
            double pixel = 1d / VisualTreeHelper.GetDpi(order).DpiScaleX;
            void AssertBeside(string context)
            {
                Rect orderBounds = order.TransformToAncestor(fixture.Editor).TransformBounds(new Rect(order.RenderSize));
                Rect sequenceBounds = sequence.TransformToAncestor(fixture.Editor).TransformBounds(new Rect(sequence.RenderSize));
                Assert.IsTrue(sequenceBounds.Left >= orderBounds.Right - pixel, context + ": 数列欄は並べ替え欄の右です。");
                Assert.IsTrue(sequenceBounds.Top < orderBounds.Bottom && orderBounds.Top < sequenceBounds.Bottom, context + ": 同じ行に並べます。");
            }

            Assert.IsTrue(order.IsVisible && sequence.IsVisible);
            AssertBeside("再生前");
            StartRow(fixture, 0);
            AssertBeside("7鍵");
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }, order.Order.ToArray());

            // ドラッグは挿入。離すまでは保存せず、現在曲も変えない。
            Assert.IsTrue(order.BeginDrag(Center(0), FocusOrder));
            order.DragTo((Center(4).X + Center(5).X) / 2);
            CollectionAssert.AreEqual(new[] { 2, 3, 4, 5, 1, 6, 7 }, order.Order.ToArray());
            Assert.AreEqual("1234567", fixture.ReadSaved().Chart.Left.Keys7);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }, KeysOf(fixture, false));
            order.CompleteDrag();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.AreEqual("2345167", fixture.ReadSaved().Chart.Left.Keys7);
            Assert.AreEqual("2345167", sequence.Text);
            CollectionAssert.AreEqual(new[] { 2, 3, 4, 5, 1, 6, 7 }, KeysOf(fixture, false));

            // 動かさずに離した場合と、Escで取り消した場合は保存しない。
            Assert.IsTrue(order.BeginDrag(Center(2), FocusOrder));
            order.CompleteDrag();
            Assert.IsTrue(order.BeginDrag(Center(0), FocusOrder));
            order.DragTo(Center(6).X + 100);
            Assert.IsTrue(order.IsDragging);
            Assert.IsTrue(order.HandleKeyDown(Key.Escape, ModifierKeys.None));
            Assert.IsFalse(order.IsDragging);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            CollectionAssert.AreEqual(new[] { 2, 3, 4, 5, 1, 6, 7 }, order.Order.ToArray());
            Assert.AreEqual("2345167", fixture.ReadSaved().Chart.Left.Keys7);

            // ←→は選択だけ、Ctrl付きは一回ごとに移して保存する。
            Assert.IsTrue(order.HandleKeyDown(Key.Home, ModifierKeys.None));
            Assert.IsTrue(order.HandleKeyDown(Key.Right, ModifierKeys.None));
            Assert.AreEqual(1, order.SelectedIndex);
            Assert.AreEqual("2345167", fixture.ReadSaved().Chart.Left.Keys7);
            (Key Key, string Expected)[] moves =
            [
                (Key.Right, "2435167"), (Key.Right, "2453167"), (Key.End, "2451673"), (Key.Home, "3245167"),
            ];
            foreach ((Key key, string expected) in moves)
            {
                Assert.IsTrue(order.HandleKeyDown(key, ModifierKeys.Control), key.ToString());
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(expected, fixture.ReadSaved().Chart.Left.Keys7, key.ToString());
                Assert.AreEqual(expected, sequence.Text, key.ToString());
                Assert.AreEqual(expected, string.Concat(KeysOf(fixture, false)), key.ToString());
                Assert.AreEqual(3, order.Order[order.SelectedIndex], "移した鍵を選んだままにします。");
            }

            // 2番目のタイルを初めて押すと数列欄がフォーカスを失い、旧順の2ではなく新順の6を掴む。
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(sequence), sequence);
            sequence.Text = "7654321";
            Point press = Center(1);
            double betweenFourthAndFifth = (Center(3).X + Center(4).X) / 2;
            Assert.AreEqual("3245167", fixture.ReadSaved().Chart.Left.Keys7, "入力中は保存しません。");
            Assert.IsTrue(order.BeginDrag(press, FocusOrder), "再配置を待たず最初の押下で掴めます。");
            Assert.AreEqual("7654321", fixture.ReadSaved().Chart.Left.Keys7, "フォーカス離脱はテキストだけを確定します。");
            Assert.AreEqual("7654321", DisplayedSequence(order));
            Assert.AreEqual(6, order.Order[order.SelectedIndex]);
            order.DragTo(betweenFourthAndFifth);
            Assert.AreEqual("7546321", DisplayedSequence(order));
            Assert.AreEqual("7654321", fixture.ReadSaved().Chart.Left.Keys7, "ドロップ前は移動を保存しません。");
            order.CompleteDrag();
            Assert.AreEqual("7546321", sequence.Text);
            Assert.AreEqual("7546321", fixture.ReadSaved().Chart.Left.Keys7);

            var scroll = (ScrollViewer)fixture.View.FindName("playerSettingsScroll");
            var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            void AssertHit(Border tile)
            {
                Point center = TileCenter(tile, scroll);
                IInputElement? hit = scroll.InputHitTest(center);
                Assert.IsTrue(tile.ActualWidth > 0 && tile.ActualHeight > 0 && hit is Visual visual
                    && (ReferenceEquals(visual, tile) || tile.IsAncestorOf(visual)), $"鍵 {((TextBlock)tile.Child).Text} の中央で押せます。");
            }
            void AssertKeyboard(PlaybackKeyOrderEditor keyboard, TextBox input)
            {
                Rect stackedOrder = keyboard.TransformToAncestor(fixture.Editor).TransformBounds(new Rect(keyboard.RenderSize));
                Rect stackedSequence = input.TransformToAncestor(fixture.Editor).TransformBounds(new Rect(input.RenderSize));
                Assert.IsTrue(stackedSequence.Top >= stackedOrder.Bottom - pixel, "数列欄を24個のタイルの下に置きます。");
                Border[] tiles = OrderTiles(keyboard);
                Assert.HasCount(24, tiles);
                foreach (Border tile in tiles)
                {
                    if (!new Rect(viewport.RenderSize).Contains(TileCenter(tile, viewport)))
                    {
                        tile.BringIntoView();
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                    }
                    AssertHit(tile);
                }
            }

            StartRow(fixture, 1);
            AssertKeyboard(order, sequence);
            StartRow(fixture, 2);
            SelectChoice(Named<ComboBox>(fixture, "RightArrangement"), Resources.Playback_viewer_arrangement_numeric);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            PlaybackKeyOrderEditor rightOrder = Named<PlaybackKeyOrderEditor>(fixture, "RightOrder");
            AssertKeyboard(order, sequence);
            AssertKeyboard(rightOrder, Named<TextBox>(fixture, "RightSequence"));

            // 画面幅の制限は既存の外側の横スクロールで補い、右端の鍵も実際に押せる。
            var content = (Border)fixture.View.FindName("playerSettingsContent");
            content.MaxWidth = Math.Max(content.MinWidth, rightOrder.ActualWidth / 2);
            TestUiDispatcherHost.ProcessQueuedPresentation();
            Assert.IsGreaterThan(0d, scroll.ScrollableWidth);
            scroll.ScrollToRightEnd();
            TestUiDispatcherHost.ProcessQueuedPresentation();
            AssertHit(OrderTiles(rightOrder)[^1]);
        });
    }

    /// <summary>ドラッグ中に同じ側の不正な数列をEnterで確定しようとしても、離したときのタイル順だけを一度保存し、数列欄と再生の配置もその順に揃えます。</summary>
    /// <remarks>実Popupに論理フォーカスと合成した入力を渡します。早期の保存・取消と、離したときに数列と並びが食い違う誤りを検出します。</remarks>
    [TestMethod]
    public void ViewerKeyOrderMouseUpCommitsDisplayedOrderAfterInvalidSameSideInput()
    {
        const string committed = "2345671";
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = committed },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat14], chart, fixture =>
        {
            StartRow(fixture, 0);
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, "LeftOrder");
            TextBox sequence = Named<TextBox>(fixture, "LeftSequence");
            DependencyObject scope = FocusManager.GetFocusScope(sequence);
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            int saves = 0;
            void OnPublished(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(Settings.PlaybackViewerPreferencesJson)) { saves++; }
            }

            fixture.Settings.PropertyChanged += OnPublished;
            try
            {
                Border[] tiles = OrderTiles(order);
                Assert.IsTrue(order.BeginDrag(TileCenter(tiles[0], order), () => FocusManager.SetFocusedElement(scope, order)));
                order.DragTo(TileCenter(tiles[^1], order).X + 1);
                FocusManager.SetFocusedElement(scope, sequence);
                Assert.AreSame(sequence, FocusManager.GetFocusedElement(scope));
                sequence.Text = "1123456";
                Assert.IsTrue(PressKey(sequence, Key.Enter));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(0, saves, "不正な数列の確定では、離す前に保存しません。");
                Assert.AreEqual(saved, fixture.ReadSaved());

                string atRelease = DisplayedSequence(order);
                CollectionAssert.AreEquivalent(committed.ToCharArray(), atRelease.ToCharArray());
                Assert.AreNotEqual(committed, atRelease, "離す直前も並べ替えたタイルを表示します。");
                var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                };
                order.RaiseEvent(release);
                Assert.IsTrue(release.Handled, "本番のマウス解放処理が入力を受け取ります。");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(1, saves, "離したときだけ保存します。");
                Assert.AreEqual(atRelease, fixture.ReadSaved().Chart.Left.Keys7);
                Assert.AreEqual(atRelease, DisplayedSequence(order));
                Assert.AreEqual(atRelease, sequence.Text);
                Assert.AreEqual(atRelease, string.Concat(KeysOf(fixture, false)));
            }
            finally { fixture.Settings.PropertyChanged -= OnPublished; }
        });
    }

    /// <summary>タイルを元の順へ戻して離すと、変更の保存なしで数列欄をその順へ揃えます。動かさず離しただけなら数列の下書きを残します。</summary>
    /// <remarks>保存済みの順と未指定の既定順を使い、離した後の表示と再生の一致、既定順の書込みや下書きの保存がないことを実Popupで確かめます。</remarks>
    [TestMethod]
    [DataRow(null, true)]
    [DataRow("2345671", true)]
    [DataRow("2345671", false)]
    public void ViewerKeyOrderMouseUpSynchronizesAfterDraggingBackButNotAfterClick(string? savedKeys, bool drag)
    {
        const string draft = "7654321";
        string original = savedKeys ?? "1234567";
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = savedKeys },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7], chart, fixture =>
        {
            StartRow(fixture, 0);
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, "LeftOrder");
            TextBox sequence = Named<TextBox>(fixture, "LeftSequence");
            DependencyObject scope = FocusManager.GetFocusScope(sequence);
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            Assert.AreEqual(savedKeys, saved.Chart.Left.Keys7);
            int saves = 0;
            void OnPublished(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(Settings.PlaybackViewerPreferencesJson)) { saves++; }
            }

            fixture.Settings.PropertyChanged += OnPublished;
            try
            {
                Border[] tiles = OrderTiles(order);
                Assert.IsTrue(order.BeginDrag(TileCenter(tiles[0], order), () => FocusManager.SetFocusedElement(scope, order)));
                if (drag)
                {
                    order.DragTo(TileCenter(tiles[^1], order).X + 1);
                    Assert.AreNotEqual(original, DisplayedSequence(order), "先頭の鍵をいったん移します。");
                }

                FocusManager.SetFocusedElement(scope, sequence);
                Assert.AreSame(sequence, FocusManager.GetFocusedElement(scope));
                sequence.Text = draft;
                if (drag) { order.DragTo(TileCenter(tiles[0], order).X - 1); }

                Assert.AreEqual(original, DisplayedSequence(order), "離す位置では元の並びです。");
                Assert.AreEqual(0, saves);
                var release = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                };
                order.RaiseEvent(release);
                Assert.IsTrue(release.Handled);
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.AreEqual(drag ? original : draft, sequence.Text, "並べ替えを終えたときだけ数列欄をタイル順へ揃えます。");
                Assert.AreEqual(original, DisplayedSequence(order));
                Assert.AreEqual(original, string.Concat(KeysOf(fixture, false)));
                Assert.AreEqual(0, saves, "並びに変更がないので保存しません。");
                Assert.AreEqual(saved, fixture.ReadSaved());
            }
            finally { fixture.Settings.PropertyChanged -= OnPublished; }
        });
    }

    /// <summary>ドラッグ中に別欄へフォーカスが移っても、Escは設定を閉じず、左右どちらのドラッグでも取り消します。旧ドラッグを離しても保存せず、ドラッグがなければEscで閉じます。</summary>
    /// <remarks>Tab移動後の論理フォーカスを置き、別欄から実Popupの親へEscを配送します。実OSのフォーカスや捕捉は使いません。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerEscapeCancelsKeyDragFromAnotherFieldBeforeClosingSettings(bool isRight)
    {
        const string committed = "2345671";
        var numeric = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = committed };
        RunArrangementFixture([PlaybackLaneMode.Beat14], new() { Left = numeric, Right = numeric }, fixture =>
        {
            StartRow(fixture, 0);
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, isRight ? "RightOrder" : "LeftOrder");
            TextBox otherField = Named<TextBox>(fixture, isRight ? "LeftSequence" : "RightSequence");
            DependencyObject scope = FocusManager.GetFocusScope(otherField);
            Border[] tiles = OrderTiles(order);
            Assert.IsTrue(order.BeginDrag(TileCenter(tiles[0], order), () => FocusManager.SetFocusedElement(scope, order)));
            order.DragTo(TileCenter(tiles[^1], order).X + 1);
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            Assert.AreNotEqual(committed, DisplayedSequence(order));
            FocusManager.SetFocusedElement(scope, otherField);
            Assert.AreSame(otherField, FocusManager.GetFocusedElement(scope));
            Assert.IsTrue(order.IsDragging, "Escの前は、別欄に移ってもドラッグ中です。");

            int commits = 0;
            void OnCommitted(int[] _) => commits++;
            order.OrderCommitted += OnCommitted;
            try
            {
                Assert.IsTrue(PressKey(otherField, Key.Escape));
                Assert.IsTrue(fixture.Popup.IsOpen, "最初のEscではドラッグだけを取り消します。");
                Assert.IsFalse(order.IsDragging);
                Assert.AreEqual(committed, DisplayedSequence(order));
                order.CompleteDrag();
                Assert.AreEqual(0, commits, "取り消したドラッグを離しても通知しません。");
                Assert.AreEqual(saved, fixture.ReadSaved());
                Assert.AreEqual(committed, string.Concat(KeysOf(fixture, isRight)));

                Assert.IsTrue(PressKey(otherField, Key.Escape));
                Assert.IsFalse(fixture.Popup.IsOpen, "ドラッグのないときのEscは設定を閉じます。");
            }
            finally { order.OrderCommitted -= OnCommitted; }
        });
    }

    /// <summary>ドラッグ中に24鍵のReady・停止・同じ鍵数の自然次曲を受け取ると、新しい数列とタイルに揃い、旧操作のEsc・離す・移動ドロップは保存しません。</summary>
    /// <remarks>本番の押下位置・移動・離す・キーの入力境界を使い、実タイル、設定ファイルの再読込み、設定の保存成功後の通知回数を照合します。</remarks>
    [TestMethod]
    public void ViewerKeyOrderCancelsAnOldDragOnReadyStopAndSameSizeNaturalNext()
    {
        int[] seven = [4, 1, 6, 2, 7, 5, 3];
        int[] keyboard = [.. Enumerable.Range(1, 24).Reverse()];
        string sevenText = string.Concat(seven), keyboardText = string.Join(" ", keyboard);
        PlaybackChartViewerOptions chart = new()
        {
            Left = new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = sevenText, Keys24 = keyboardText },
        };
        RunArrangementFixture([PlaybackLaneMode.Beat7, PlaybackLaneMode.Keyboard24, PlaybackLaneMode.Beat7, PlaybackLaneMode.Beat7], chart, fixture =>
        {
            PlaybackKeyOrderEditor order = Named<PlaybackKeyOrderEditor>(fixture, "LeftOrder");
            TextBox sequence = Named<TextBox>(fixture, "LeftSequence");
            PlaybackViewerPreferences saved = fixture.ReadSaved();
            int saves = 0;
            void OnPublished(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(Settings.PlaybackViewerPreferencesJson)) { saves++; }
            }
            void Press(bool move)
            {
                Border[] tiles = OrderTiles(order);
                Assert.IsTrue(order.BeginDrag(TileCenter(tiles[0], order),
                    () => FocusManager.SetFocusedElement(FocusManager.GetFocusScope(order), order)));
                if (move) { order.DragTo(TileCenter(tiles[^1], order).X + 1); }
                Assert.IsTrue(order.IsDragging);
            }
            void AssertTarget(int[] expected, string expectedText, string stage)
            {
                Assert.AreEqual(expectedText, sequence.Text, stage + ": 数列");
                CollectionAssert.AreEqual(expected.Select(key => key.ToString()).ToArray(),
                    OrderTiles(order).Select(tile => ((TextBlock)tile.Child).Text).ToArray(), stage + ": タイル");
                Assert.IsFalse(order.IsDragging, stage + ": 旧操作は終了しています。");
                Assert.AreEqual(saved, fixture.ReadSaved(), stage + ": 保存値");
                Assert.AreEqual(0, saves, stage + ": 保存回数");
            }

            fixture.Settings.PropertyChanged += OnPublished;
            try
            {
                StartRow(fixture, 0);
                Press(move: true);
                StartRow(fixture, 1);
                AssertTarget(keyboard, keyboardText, "24鍵Readyの直後");
                order.HandleKeyDown(Key.Escape, ModifierKeys.None);
                AssertTarget(keyboard, keyboardText, "旧Esc");

                Press(move: false);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(fixture.Panel.HandleStopButton(), "並べ替え中の停止");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertTarget(seven, sevenText, "停止の直後");
                order.CompleteDrag();
                AssertTarget(seven, sevenText, "旧押下を動かさず離す");

                fixture.Panel.SinglePlayMode = false;
                fixture.Panel.FolderSkipPlayMode = false;
                fixture.Panel.RepeatPlayMode = false;
                StartRow(fixture, 2);
                PlaybackViewerPlayback? old = fixture.Panel.ViewerPlayback;
                Assert.IsNotNull(old);
                Press(move: true);
                fixture.Panel.CurrentlyPlayingTime = old.Duration;
                AwaitViewerObservation(Window.GetWindow(fixture.View), () => fixture.Panel.ViewerPlayback is { } current
                    && !ReferenceEquals(old, current) && current.Placement.Mode == PlaybackLaneMode.Beat7, "並べ替え中の自然次曲Ready");
                AssertTarget(seven, sevenText, "同じ7鍵の次曲Ready直後");
                order.DragTo(TileCenter(OrderTiles(order)[^1], order).X + 1);
                order.CompleteDrag();
                AssertTarget(seven, sevenText, "旧ドラッグの続きで移動して離す");
            }
            finally { fixture.Settings.PropertyChanged -= OnPublished; }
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
    /// 鍵数とDPの取り違え、配置欄の重なり、プレイサイドとDP FLIPの切替誤り、PMSで皿幅の空枠が残る誤りを検出します。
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
                AssertCompactedSettingsRow((FrameworkElement)Named<FrameworkElement>(fixture, "KeyWidth").Parent,
                    (FrameworkElement)Named<FrameworkElement>(fixture, "BlackKeyWidth").Parent);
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
            // 合成した項目選択で ComboBox がマウスの捕捉を解くと、親の設定まで閉じることがあります。
            // 両方の鍵数を同じ画面で検証するため、親だけは fixture の終了時に明示的に閉じます。
            fixture.Popup.StaysOpen = true;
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
