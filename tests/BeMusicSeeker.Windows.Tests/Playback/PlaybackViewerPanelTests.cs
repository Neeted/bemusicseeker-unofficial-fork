using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
using Resources = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>再生前の実ポップアップで描画方式とスキン別のカバーを含む設定を確定します。0.1%の増減、無効値の棄却、保存失敗と再表示、選択スキンだけの初期化を検査します。</summary>
    /// <remarks>
    /// 日本語・フランス語の実ポップアップで、三項目の自然幅・間隔・文字の可読性と、小数入力を確認します。
    /// 譜面ビューア以降の各行とスキン欄の行の左右端が共通操作の行と揃い、共通操作の行の左右の余白が等しいことも確認し、行や項目の右側に余白を重ねる誤りを検出します。
    /// 未選曲で正規から数値指定に切り替えると保存順が戻り、数列欄とタイルがEnterの確定や保存失敗に揃って追随します。
    /// 閉じている間に設定画面の入口で変えた描画方式を、開き直した設定欄が表示することも確認します。
    /// 増減ボタンと未フォーカスのホイールはイベントで、上下キーの増減と対象外入力の非消費はキーと修飾を明示して確認します。
    /// 実キーボードからのキー・修飾の受渡しとフォーカス中のホイールは、共通入力欄の静的レビューへ分担します。
    /// </remarks>
    [TestMethod]
    public void ViewerSettingsInOpenPopupCommitRestoreAndRejectInvalidText()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        string savedCopy = workspace.GetPath("settings-before-failure.config");
        Settings values = TestSettingsFactory.OpenSettings(path);
        values.uBMplayVolume = 27;
        values.InternalBmsPlaybackTimingMode = BmsPlaybackTimingMode.Standard;
        values.Save();
        var settings = new SettingsPlaybackSettingsStore(() => values);
        PlaybackChartViewerSettingsEditor? openedEditor = null;
        var seededSkins = new PlaybackViewerSkins
        {
            Keys5 = new() { KeyWidth = 35 },
            Keys7 = new() { KeyWidth = 24 },
            Keys9 = PlaybackViewerSkin.PopnDefault with { LiftDip = 34 },
            Keys10 = new() { NoteThickness = 11 },
            Keys14 = new() { ViewHeight = 199 },
            Keys24 = new() { KeyWidth = 31 },
            Keys48 = new() { BlackKeyWidth = 17.5 },
        };
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            Skins = seededSkins,
            Chart = new() { Right = new() { Arrangement = PlaybackChartViewerArrangement.Normal, Keys7 = "3157246" } },
        });

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            using IDisposable culture = TestCultureScope.UseCulture("fr-FR");
            string previousLanguage = ResourceService.Current.DisplayCulture.Name;
            List<Exception> failures = [];
            PlaybackPanelViewModel panel = CreateViewerPanel(new FakeBmsPlayer(), settings, reportSettingsSaveFailure: failures.Add);
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 570, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var settingsButton = (Button)view.FindName("playerSettingsButton");
                ResourceService.Current.ChangeCulture("ja-JP");
                Click(settingsButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                AssertViewerRows(view, editor);
                ResourceService.Current.ChangeCulture("fr-FR");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertViewerRows(view, editor);
                openedEditor = editor;
                var widthField = (PlaybackViewerNumberInput)editor.FindName("KeyWidth");
                TextBox width = widthField.TextEditor;
                var increaseWidth = (Button)widthField.FindName("IncreaseButton");
                var decreaseWidth = (Button)widthField.FindName("DecreaseButton");
                var mode = (ComboBox)editor.FindName("ViewerMode");
                var seek = (ComboBox)editor.FindName("SeekDisplay");
                var timing = (ComboBox)editor.FindName("BmsTimingMode");
                var drawStyle = (ComboBox)editor.FindName("ViewerDrawStyle");
                var coverField = (PlaybackViewerNumberInput)editor.FindName("CoverPercent");
                TextBox cover = coverField.TextEditor;
                var increaseCover = (Button)coverField.FindName("IncreaseButton");
                var skinMode = (ComboBox)editor.FindName("SkinMode");
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var travelMilliseconds = (PlaybackViewerNumberInput)editor.FindName("GameTravelMilliseconds");
                var greenNumber = (PlaybackViewerNumberInput)editor.FindName("GreenNumber");

                double previousWidth = surface.Settings.Skin.KeyWidth;
                string fractional = 21.5.ToString(CultureInfo.CurrentCulture);
                width.Text = fractional;
                Assert.AreEqual(previousWidth, surface.Settings.Skin.KeyWidth);
                PressKey(width, Key.Enter);
                SelectChoice(mode, Resources.Playback_viewer_time);
                SelectChoice(seek, Resources.Playback_viewer_density);
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(21.5, surface.Settings.Skin.KeyWidth);
                Assert.AreEqual(PlaybackChartViewerMode.Time, surface.Settings.Mode);
                PlaybackViewerPreferences saved = ReadSavedPreferences();
                Assert.AreEqual(21.5, saved.Skins.Keys7.KeyWidth);
                Assert.AreEqual(PlaybackChartViewerMode.Time, saved.Chart.Mode);
                Assert.AreEqual(PlaybackViewerSeekDisplay.Density, saved.SeekDisplay);

                Click(increaseWidth);
                Assert.AreEqual(22.5, ReadSavedPreferences().Skins.Keys7.KeyWidth);
                Click(decreaseWidth);
                Assert.AreEqual(21.5, ReadSavedPreferences().Skins.Keys7.KeyWidth);

                SelectChoice(drawStyle, Resources.Playback_viewer_draw_style_bmz);
                Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, surface.Settings.DrawStyle);
                Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, ReadSavedPreferences().Chart.DrawStyle);
                Assert.AreEqual(Resources.Playback_viewer_draw_style, new ComboBoxAutomationPeer(drawStyle).GetName());
                Assert.AreEqual(Resources.Playback_viewer_cover, new TextBoxAutomationPeer(cover).GetName());
                Assert.AreEqual("0,0", cover.Text);
                cover.Text = "99,9";
                Assert.AreEqual(0, ReadSavedPreferences().Skins.Keys7.CoverPermille, "直接入力は確定時だけ保存する。");
                Assert.IsTrue(PressKey(cover, Key.Enter));
                Assert.AreEqual(999, ReadSavedPreferences().Skins.Keys7.CoverPermille);
                Click(increaseCover);
                Assert.AreEqual("100,0", cover.Text);
                Assert.AreEqual(1000, surface.Settings.Skin.CoverPermille);
                Click(increaseCover);
                Assert.AreEqual("100,0", cover.Text);
                Assert.AreEqual(1000, ReadSavedPreferences().Skins.Keys7.CoverPermille);
                Assert.IsTrue(coverField.HandleStepKey(Key.Down, ModifierKeys.None));
                Assert.AreEqual("99,9", cover.Text);
                Assert.AreEqual(999, ReadSavedPreferences().Skins.Keys7.CoverPermille);
                foreach ((Key key, ModifierKeys modifiers) in new[] { (Key.Down, ModifierKeys.Shift), (Key.Left, ModifierKeys.None) })
                {
                    Assert.IsFalse(coverField.HandleStepKey(key, modifiers));
                    Assert.AreEqual("99,9", cover.Text);
                    Assert.AreEqual(999, ReadSavedPreferences().Skins.Keys7.CoverPermille);
                }
                foreach (string invalid in new[] { "100,1", "-0,1", "99,99", "99.9", "invalide" })
                {
                    cover.Text = invalid;
                    cover.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, cover));
                    Assert.AreEqual("99,9", cover.Text);
                    Assert.AreEqual(999, ReadSavedPreferences().Skins.Keys7.CoverPermille);
                }
                var coverWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                Assert.IsFalse(cover.IsKeyboardFocused);
                cover.RaiseEvent(coverWheel);
                Assert.IsFalse(coverWheel.Handled);
                Assert.AreEqual("99,9", cover.Text);

                SelectChoice(skinMode, "9KEYS");
                Assert.AreEqual("0,0", cover.Text);
                cover.Text = "12,3";
                PressKey(cover, Key.Enter);
                Assert.AreEqual(123, ReadSavedPreferences().Skins.Keys9.CoverPermille);
                Assert.AreEqual(999, surface.Settings.Skin.CoverPermille, "別枠の編集を現在の7KEYSへ適用しない。");
                SelectChoice(skinMode, "7KEYS");
                Assert.AreEqual("99,9", cover.Text);

                var showKeyBeam = (CheckBox)editor.FindName("ShowKeyBeam");
                ((IToggleProvider)new CheckBoxAutomationPeer(showKeyBeam)).Toggle();
                Assert.IsFalse(surface.Settings.Skin.ShowKeyBeam);
                Assert.IsFalse(ReadSavedPreferences().Skins.Keys7.ShowKeyBeam);

                width.Text = "65";
                Click(decreaseWidth);
                Assert.AreEqual(21.5, ReadSavedPreferences().Skins.Keys7.KeyWidth, "入力値が範囲外なら、減算後の64が範囲内でも保存しません。");

                width.Text = "invalid";
                Assert.IsTrue(widthField.HandleStepKey(Key.Down, ModifierKeys.None));
                Assert.AreEqual("invalid", width.Text);
                width.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, width));
                Assert.AreEqual(fractional, width.Text, "通常の離脱時は従来の表示値へ戻します。");
                Assert.AreEqual(21.5, ReadSavedPreferences().Skins.Keys7.KeyWidth);

                var unfocusedWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                Assert.IsFalse(width.IsKeyboardFocused);
                width.RaiseEvent(unfocusedWheel);
                Assert.IsFalse(unfocusedWheel.Handled);
                Assert.AreEqual(fractional, width.Text);

                var time = (PlaybackViewerNumberInput)editor.FindName("TimePixelsPerSecond");
                var beat = (PlaybackViewerNumberInput)editor.FindName("BeatPixelsPerBeat");
                var fixedArea = (StackPanel)editor.FindName("ViewerSettingsFields");
                var skinTitle = (TextBlock)editor.FindName("SkinTitle");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                double speedTop = time.TranslatePoint(new Point(), fixedArea).Y;
                Assert.IsTrue(speedTop > 0 && speedTop + time.ActualHeight <= skinTitle.TranslatePoint(new Point(), fixedArea).Y);
                CheckSpeedRow(time);
                time.TextEditor.Text = "185,5";
                PressKey(time.TextEditor, Key.Enter);
                SelectChoice(mode, Resources.Playback_viewer_beat);
                CheckSpeedRow(beat);
                beat.TextEditor.Text = "99";
                PressKey(beat.TextEditor, Key.Enter);
                SelectChoice(mode, Resources.Playback_viewer_game);
                CheckSpeedRow(travelMilliseconds);
                Assert.AreEqual(185.5, ReadSavedPreferences().Chart.TimePixelsPerSecond);
                Assert.AreEqual(99d, ReadSavedPreferences().Chart.BeatPixelsPerBeat);
                AssertTravelTimeAndGreenNumber();
                travelMilliseconds.TextEditor.Text = "625";
                PressKey(travelMilliseconds.TextEditor, Key.Enter);

                void CheckSpeedRow(PlaybackViewerNumberInput shown)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(speedTop, shown.TranslatePoint(new Point(), fixedArea).Y, 1);
                    Assert.AreEqual(shown == travelMilliseconds, travelMilliseconds.IsVisible);
                    Assert.AreEqual(shown == travelMilliseconds, greenNumber.IsVisible);
                    Assert.AreEqual(shown == time, time.IsVisible);
                    Assert.AreEqual(shown == beat, beat.IsVisible);
                }

                AssertAccessibleNames();

                // 未選曲の正規から数値指定に切り替えると、その側の保存順が戻る。Enterの確定は両欄に届く。
                SelectChoice((ComboBox)editor.FindName("RightArrangement"), Resources.Playback_viewer_arrangement_numeric);
                var preplayRight = (TextBox)editor.FindName("RightSequence");
                var preplayOrder = (PlaybackKeyOrderEditor)editor.FindName("RightOrder");
                Assert.IsTrue(preplayRight.IsVisible && !preplayRight.IsReadOnly);
                Assert.AreEqual("3157246", ReadSavedPreferences().Chart.Right.Keys7);
                Assert.AreEqual("3157246", preplayRight.Text);
                Assert.AreEqual("3157246", DisplayedSequence(preplayOrder));
                preplayRight.Text = "7654321";
                PressKey(preplayRight, Key.Enter);
                Assert.AreEqual("7654321", ReadSavedPreferences().Chart.Right.Keys7);
                Assert.AreEqual("7654321", preplayRight.Text);
                Assert.AreEqual("7654321", DisplayedSequence(preplayOrder));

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
                    Assert.AreEqual(21.5, surface.Settings.Skin.KeyWidth);
                    SelectChoice(timing, Resources.Settings_playback_bms_timing_lr2);
                    Assert.HasCount(2, failures);
                    Assert.AreEqual(BmsPlaybackTimingMode.Standard, values.InternalBmsPlaybackTimingMode);
                    preplayRight.Text = "2456137";
                    PressKey(preplayRight, Key.Enter);
                    Assert.HasCount(3, failures);
                    Assert.AreEqual("7654321", preplayRight.Text);
                    Assert.AreEqual("7654321", DisplayedSequence(preplayOrder));
                    Assert.IsTrue(preplayOrder.HandleKeyDown(Key.End, ModifierKeys.Control));
                    Assert.HasCount(4, failures);
                    Assert.AreEqual("7654321", preplayRight.Text);
                    Assert.AreEqual("7654321", DisplayedSequence(preplayOrder), "タイル操作の保存に失敗しても確定順に戻します。");
                    Assert.AreEqual("7654321", panel.ViewerPreferences.Chart.Right.Keys7);
                    Assert.IsTrue(popup.IsOpen);
                }
                finally
                {
                    Directory.Delete(path);
                    File.Move(savedCopy, path);
                }

                Assert.AreEqual("7654321", ReadSavedPreferences().Chart.Right.Keys7);
                Assert.IsTrue(widthField.HandleStepKey(Key.Up, ModifierKeys.None));
                Click(settingsButton);
                Assert.IsFalse(popup.IsOpen);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // 閉じている間に設定画面の入口で描画方式を変えると、開き直した設定欄はその確定値を表示する（E6）。
                ((ISettingsDialogPlaybackRuntimePort)panel).CommitViewerDrawStyle(PlaybackChartViewerDrawStyle.OpenLr2);
                Click(settingsButton);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("22,5", width.Text, "再度開くと直前の保存値を読み込みます。");
                Assert.AreEqual("99,9", cover.Text);
                Assert.AreEqual(Resources.Playback_viewer_draw_style_open_lr2, ((ComboBoxItem)drawStyle.SelectedItem).Content);
                SelectChoice(timing, Resources.Settings_playback_bms_timing_lr2);
                SelectChoice(seek, Resources.Playback_viewer_standard);
                // スキン初期化の対象外となる共通設定を変えておく。
                SelectChoice((ComboBox)editor.FindName("BgaAspectRatio"), "16:9");
                SelectChoice((ComboBox)editor.FindName("BgaPosition"), Resources.Playback_viewer_position_left);
                SelectChoice((ComboBox)editor.FindName("Playside"), "2P");
                SelectChoice((ComboBox)editor.FindName("LeftArrangement"), "SPLIT(1P)");
                SelectChoice((ComboBox)editor.FindName("RightArrangement"), "RANDOM(2356)");
                PlaybackViewerPreferences changedBeforeReset = ReadSavedPreferences();
                Assert.AreEqual(PlaybackViewerBgaAspect.Widescreen, changedBeforeReset.BgaAspect);
                Assert.AreEqual(PlaybackViewerBgaPosition.Left, changedBeforeReset.BgaPosition);
                Assert.AreEqual(PlaybackChartViewerPlayside.P2, changedBeforeReset.Chart.Playside);
                Assert.AreEqual(PlaybackChartViewerArrangement.Split1P, changedBeforeReset.Chart.Left.Arrangement);
                Assert.AreEqual(PlaybackChartViewerArrangement.Random2356, changedBeforeReset.Chart.Right.Arrangement);
                PlaybackViewerSkin editedKeys7 = seededSkins.Keys7 with { KeyWidth = 22.5, ShowKeyBeam = false, CoverPermille = 999 };
                PlaybackViewerSkin editedKeys9 = seededSkins.Keys9 with { CoverPermille = 123 };
                Assert.AreEqual(seededSkins with { Keys7 = editedKeys7, Keys9 = editedKeys9 }, changedBeforeReset.Skins);
                Click((Button)editor.FindName("ResetViewer"));
                Settings reloaded = TestSettingsFactory.OpenSettings(path);
                Assert.AreEqual(BmsPlaybackTimingMode.Lr2, reloaded.InternalBmsPlaybackTimingMode);
                Assert.AreEqual(27, reloaded.uBMplayVolume);
                PlaybackViewerSkins resetSkins = seededSkins with { Keys7 = PlaybackViewerSkin.Default, Keys9 = editedKeys9 };
                Assert.AreEqual(changedBeforeReset with { Skins = resetSkins }, ReadSavedPreferences());
                Assert.AreEqual("0,0", cover.Text);
                Assert.AreEqual(PlaybackChartViewerSettings.Default.Skin.KeyWidth, surface.Settings.Skin.KeyWidth);
                Assert.AreEqual("625", travelMilliseconds.TextEditor.Text, "スキンの初期化で演奏設定は変えません。");
                Assert.AreEqual("375", greenNumber.TextEditor.Text);
                Assert.IsTrue(popup.IsOpen);
            }
            finally
            {
                popup.IsOpen = false;
                try { ClosePanel(panel, view, previousDispatcher); }
                finally { ResourceService.Current.ChangeCulture(previousLanguage); }
            }
        });

        PlaybackViewerPreferences ReadSavedPreferences() =>
            new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences();

        void AssertTravelTimeAndGreenNumber() => AssertTravelTimeAndGreenNumberCore(openedEditor!, ReadSavedPreferences);

        void AssertAccessibleNames()
        {
            // 緑数字の欄の名前は、フォーカスを受ける内部の入力欄に現在の言語の表示リソースで付き、
            // 判定スキンの選択欄はチェックボックスを見出しとし、チェックでは有効状態を変えない（E2）。
            var greenField = (PlaybackViewerNumberInput)openedEditor!.FindName("GreenNumber");
            Assert.IsTrue(greenField.TextEditor.Focusable);
            Assert.AreEqual(Resources.Playback_viewer_green_number, AutomationProperties.GetName(greenField.TextEditor));
            Assert.AreEqual(Resources.Playback_viewer_green_number, new TextBoxAutomationPeer(greenField.TextEditor).GetName());
            var judgmentText = (CheckBox)openedEditor.FindName("ShowJudgmentText");
            var judgmentSkin = (ComboBox)openedEditor.FindName("JudgmentSkin");
            Assert.AreSame(judgmentText, AutomationProperties.GetLabeledBy(judgmentSkin));
            bool wasEnabled = judgmentSkin.IsEnabled;
            Assert.IsTrue(wasEnabled);
            ((IToggleProvider)new CheckBoxAutomationPeer(judgmentText)).Toggle();
            Assert.AreEqual(wasEnabled, judgmentSkin.IsEnabled);
            Assert.IsFalse(ReadSavedPreferences().Skins.Keys7.ShowJudgmentText);
            ((IToggleProvider)new CheckBoxAutomationPeer(judgmentText)).Toggle();
        }
    }

    private static void AssertViewerRows(PlaybackPanelView view, PlaybackChartViewerSettingsEditor editor)
    {
        AssertViewerRowsAlignWithCommonRow(view, editor);
        FrameworkElement Item(string name)
        {
            var input = (FrameworkElement)editor.FindName(name);
            return input is CheckBox ? input : (FrameworkElement)VisualTreeHelper.GetParent(input);
        }

        // 先に変更前から自然幅だった判定線の行を照合して、同じ判定基準を各設定に適用します。
        AssertNaturalSettingsRow(Item("JudgmentLineThickness"), Item("MeasureLineThickness"), Item("MeasureLineOpacity"));
        AssertNaturalSettingsRow(Item("ViewerMode"), Item("BmsTimingMode"), Item("ViewerDrawStyle"));
        AssertNaturalSettingsRow(Item("viewerShowBga"), Item("BgaAspectRatio"), Item("BgaPosition"));
        AssertNaturalSettingsRow(Item("ViewHeight"), Item("CoverPercent"), Item("LiftDip"));
        AssertNaturalSettingsRow(Item("ScratchWidth"), Item("KeyWidth"), Item("BlackKeyWidth"));
    }

    /// <summary>
    /// 譜面ビューア以降の各行（項目の行、配置の左右、スキン欄のスクロール内の行）の左右端が、共通操作のInfoの行の左右端と揃い、
    /// 共通操作の行の左右の余白が等しいことを表明します。行や項目の右側に余白を重ねて右端が内側へずれる誤りを検出します。
    /// スキン編集先と初期化は、外側の10 DIPと列間の8 DIPを除いた幅を二等分します。
    /// </summary>
    private static void AssertViewerRowsAlignWithCommonRow(PlaybackPanelView view, PlaybackChartViewerSettingsEditor editor)
    {
        var content = (Border)view.FindName("playerSettingsContent");
        var info = (FrameworkElement)view.FindName("playerInfoButton");
        double pixel = 1 / VisualTreeHelper.GetDpi(content).DpiScaleX;
        string culture = ResourceService.Current.DisplayCulture.Name;
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
        Assert.IsTrue(info.IsVisible, "前提: 内蔵方式ではInfoの行を表示します。");
        Rect reference = Bounds(info);
        double inner = content.ActualWidth - content.BorderThickness.Left - content.BorderThickness.Right;
        Assert.AreEqual(reference.Left - content.BorderThickness.Left, content.ActualWidth - content.BorderThickness.Right - reference.Right, pixel,
            culture + ": 共通操作の行の左右の余白は等しい。");
        Assert.IsLessThan(inner, reference.Width);

        Rect skinMode = Bounds((FrameworkElement)editor.FindName("SkinMode"));
        Rect reset = Bounds((FrameworkElement)editor.FindName("ResetViewer"));
        Rect editorBounds = Bounds(editor);
        Assert.AreEqual(10d, skinMode.Left - editorBounds.Left, pixel, culture + ": スキン編集先の左余白");
        Assert.AreEqual(10d, editorBounds.Right - reset.Right, pixel, culture + ": 初期化の右余白");
        Assert.AreEqual(8d, reset.Left - skinMode.Right, pixel, culture + ": スキン編集先と初期化の間隔");
        Assert.AreEqual(skinMode.Width, reset.Width, pixel, culture + ": スキン編集先と初期化の等幅");

        var rows = new List<FrameworkElement>();
        void Collect(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                if (child is PlaybackSettingsItemRow { IsVisible: true } row) { rows.Add(row); }
                else { Collect(child); }
            }
        }

        Collect(editor);
        Assert.IsTrue(rows.Any(row => editor.SkinSettingsItems.IsAncestorOf(row)), "前提: スキン欄の行も対象にします。");
        rows.Add((FrameworkElement)editor.FindName("LeftArrangementSide"));
        var right = (FrameworkElement)editor.FindName("RightArrangementSide");
        foreach (FrameworkElement row in rows)
        {
            Rect bounds = Bounds(row);
            string condition = $"{culture}: {row.Name} ({bounds})";
            Assert.AreEqual(reference.Left, bounds.Left, pixel, condition + " の左端");
            if (row.Name != "LeftArrangementSide")
            {
                Assert.AreEqual(reference.Right, bounds.Right, pixel, condition + " の右端");
            }
        }

        if (right.IsVisible)
        {
            Assert.AreEqual(reference.Right, Bounds(right).Right, pixel, culture + ": 右の配置の右端");
        }
    }

    /// <summary>外側のバーが重ならない実パネルで、スキン欄の右10 DIPだけが入力を取り、そのすぐ左の入力欄を操作できることを確認します。</summary>
    private static void AssertSkinScrollBarInputArea(PlaybackPanelView view, string context)
    {
        var content = (Border)view.FindName("playerSettingsContent");
        var outer = (ScrollViewer)view.FindName("playerSettingsScroll");
        var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
        ScrollViewer skin = editor.SkinSettingsScroll;
        var bar = (ScrollBar)skin.Template.FindName("PART_VerticalScrollBar", skin);
        var outerBar = (ScrollBar)outer.Template.FindName("PART_VerticalScrollBar", outer);
        Assert.IsTrue(bar.IsVisible && !outerBar.IsVisible, context + ": スキン欄のバーだけが操作できます。");
        var input = (FrameworkElement)editor.FindName("LiftDip");
        double right = content.ActualWidth - content.BorderThickness.Right;
        Point edge = input.TranslatePoint(new Point(input.ActualWidth, input.ActualHeight / 2), content);
        Assert.AreEqual(right - 10, edge.X, 1 / VisualTreeHelper.GetDpi(content).DpiScaleX, context + ": 行の右余白");
        AssertVerticalBarChrome(bar, () =>
        {
            Assert.IsTrue(InputReaches(content, new Point(right - 9, edge.Y), bar), context + ": 右端10 DIPの内側はバーに届きます。");
            Assert.IsTrue(InputReaches(content, new Point(right - 11, edge.Y), input), context + ": 拡大背景が重なる2 DIPも、入力は隣の欄に届きます。");
        });
    }

    /// <summary>高さ制限で表示した共通バーはスキン欄と同じ外観で、右16 DIPで入力を受けます。</summary>
    private static void AssertSkinScrollBarMatchesCommonBar(PlaybackPanelView view)
    {
        var outer = (ScrollViewer)view.FindName("playerSettingsScroll");
        var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
        ScrollViewer skin = editor.SkinSettingsScroll;
        var bar = (ScrollBar)skin.Template.FindName("PART_VerticalScrollBar", skin);
        var common = (ScrollBar)outer.Template.FindName("PART_VerticalScrollBar", outer);
        Assert.IsTrue(bar.IsVisible && common.IsVisible);
        Assert.AreSame(common.Template, bar.Template, "両方のバーに同じホバー・キャプチャの描画条件を使います。");
        AssertVerticalBarChrome(common, () =>
        {
            Point Inside(double distance) => common.TranslatePoint(new Point(common.ActualWidth - distance, common.ActualHeight / 2), outer);
            Assert.IsTrue(InputReaches(outer, Inside(15), common));
            Assert.IsFalse(InputReaches(outer, Inside(17), common));
        });
    }

    private static bool InputReaches(FrameworkElement surface, Point point, Visual target)
        => surface.InputHitTest(point) is Visual hit && (ReferenceEquals(target, hit) || target.IsAncestorOf(hit));

    /// <summary>共通テンプレートの通常寸法と拡大寸法を実際に配置し、外観のクリップと入力先を別々に確かめます。</summary>
    private static void AssertVerticalBarChrome(ScrollBar bar, Action assertInput)
    {
        var background = (Border)bar.Template.FindName("TrackChrome", bar);
        Thumb thumb = ((Track)bar.Template.FindName("PART_Track", bar)).Thumb;
        var thumbChrome = (Border)thumb.Template.FindName("ThumbChrome", thumb);
        double pixel = 1 / VisualTreeHelper.GetDpi(bar).DpiScaleX;
        CheckGeometry(7, 3);
        assertInput();

        // 画面外の共有ホストではOSのホバーやキャプチャを要求せず、共通トリガーが与える拡大寸法で検査する。
        try
        {
            background.Width = 12;
            background.Opacity = 0.35;
            thumbChrome.Width = 8;
            bar.UpdateLayout();
            CheckGeometry(12, 8);
            Point leftEdge = new(bar.ActualWidth - 11, bar.ActualHeight / 2);
            bool paints = false;
            VisualTreeHelper.HitTest(bar, null, result =>
            {
                // 入力を無効にした装飾も含む描画ジオメトリで、左端2 DIPが祖先に切られていないことを判定する。
                paints |= ReferenceEquals(result.VisualHit, background);
                return paints ? HitTestResultBehavior.Stop : HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(leftEdge));
            Assert.IsTrue(paints, "拡大した背景は、右端から11 DIPの位置にも描かれます。");
            assertInput();
        }
        finally
        {
            background.ClearValue(FrameworkElement.WidthProperty);
            background.ClearValue(UIElement.OpacityProperty);
            thumbChrome.ClearValue(FrameworkElement.WidthProperty);
            bar.UpdateLayout();
        }

        void CheckGeometry(double trackWidth, double thumbWidth)
        {
            Rect trackBounds = BoundsWithin(background, bar);
            Rect thumbBounds = BoundsWithin(thumbChrome, bar);
            Assert.AreEqual(bar.ActualWidth, trackBounds.Right, pixel, "背景の右端");
            Assert.AreEqual(trackWidth, trackBounds.Width, pixel, "背景の幅");
            Assert.AreEqual(bar.ActualWidth - 2, thumbBounds.Right, pixel, "つまみの右余白");
            Assert.AreEqual(thumbWidth, thumbBounds.Width, pixel, "つまみの幅");
        }
    }

    private static void AssertNaturalSettingsRow(params FrameworkElement[] items)
    {
        const double minimumGap = 8;
        var row = (FrameworkElement)VisualTreeHelper.GetParent(items[0]);
        double pixel = 1 / VisualTreeHelper.GetDpi(row).DpiScaleX;
        string condition = $"{ResourceService.Current.DisplayCulture.Name}: {string.Join(" / ", items.Select(ItemName))}";
        Rect[] bounds = items.Select(item =>
        {
            Assert.AreSame(row, VisualTreeHelper.GetParent(item), condition);
            Assert.IsTrue(item.IsVisible && item.ActualWidth > 0, condition);
            Assert.AreEqual(item.DesiredSize.Width, item.ActualWidth, pixel, condition + " の自然幅");
            if (item is not DockPanel cell) { return BoundsWithin(item, row); }

            Label label = cell.Children.OfType<Label>().Single(child => child.IsVisible);
            AssertTextFits(label, label, (string)label.Content);
            FrameworkElement input = cell.Children.OfType<FrameworkElement>().Single(child => child is not Label);
            Assert.IsTrue(input.IsVisible && input.ActualWidth > 0, condition);
            if (input is ComboBox combo)
            {
                var caption = (ContentPresenter)combo.Template.FindName("SelectionContent", combo);
                AssertTextFits(combo, caption, (string)((ComboBoxItem)combo.SelectedItem).Content);
            }

            Rect span = BoundsWithin(label, row);
            span.Union(BoundsWithin(input, row));
            return span;
        }).ToArray();

        Assert.AreEqual(0, bounds[0].Left, pixel, condition);
        Assert.AreEqual(row.ActualWidth, bounds[2].Right, pixel, condition);
        double leftGap = bounds[1].Left - bounds[0].Right;
        double rightGap = bounds[2].Left - bounds[1].Right;
        Assert.IsTrue(leftGap >= minimumGap - pixel && rightGap >= minimumGap - pixel, condition + " の最小間隔");
        Assert.AreEqual(leftGap, rightGap, pixel, condition + " の左右の間隔");
        double centerY = (bounds[0].Top + bounds[0].Bottom) / 2;
        Assert.IsTrue(bounds.All(bound => Math.Abs((bound.Top + bound.Bottom) / 2 - centerY) <= pixel), condition + " は一行");
        Assert.AreEqual(items.Sum(item => item.DesiredSize.Width) + 2 * minimumGap,
            row.DesiredSize.Width - row.Margin.Left - row.Margin.Right, pixel, condition + " の必要幅");

        static string ItemName(FrameworkElement item) => item is DockPanel cell
            ? cell.Children.OfType<Label>().Single(child => child.IsVisible).Content?.ToString() ?? ""
            : ((ContentControl)item).Content?.ToString() ?? "";

        void AssertTextFits(Control format, FrameworkElement visible, string text)
        {
            var measured = new FormattedText(text, ResourceService.Current.DisplayCulture, format.FlowDirection,
                new Typeface(format.FontFamily, format.FontStyle, format.FontWeight, format.FontStretch),
                format.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(visible).PixelsPerDip);
            Assert.IsTrue(visible.ActualWidth + pixel >= measured.Width, $"表示に必要な幅が足りません: {text}");
        }
    }

    private static Rect BoundsWithin(FrameworkElement item, FrameworkElement row) =>
        new(item.TranslatePoint(new Point(), row), item.RenderSize);

    /// <summary>
    /// 可視項目だけを、行の幅を項目数で等分した同じ幅の列に一行で置くことを表明します。
    /// ボタンは列の幅いっぱいに広げ、チェックボックスはチェック枠を列の左端から置きます。非表示の項目の列は残しません。
    /// </summary>
    private static void AssertUniformSettingsRow(params FrameworkElement[] items)
    {
        var row = (FrameworkElement)VisualTreeHelper.GetParent(items[0]);
        double pixel = 1 / VisualTreeHelper.GetDpi(row).DpiScaleX;
        string condition = $"{ResourceService.Current.DisplayCulture.Name}: {string.Join(" / ", items.Select(item => item.Name))}";
        int visibleCount = LogicalTreeHelper.GetChildren(row).OfType<UIElement>().Count(child => child.Visibility != Visibility.Collapsed);
        Assert.AreEqual(items.Length, visibleCount, condition + " の可視項目数");
        double column = row.ActualWidth / items.Length;
        double centerY = double.NaN;
        for (int index = 0; index < items.Length; index++)
        {
            FrameworkElement item = items[index];
            Assert.AreSame(row, VisualTreeHelper.GetParent(item), condition);
            Assert.IsTrue(item.IsVisible && item.ActualWidth > 0, condition);
            Rect slot = LayoutInformation.GetLayoutSlot(item);
            Assert.AreEqual(index * column, slot.Left, pixel, $"{condition} #{index} の列の位置");
            Assert.AreEqual(column, slot.Width, pixel, $"{condition} #{index} の列の幅");
            Assert.IsLessThanOrEqualTo(slot.Width + pixel, item.DesiredSize.Width, $"{condition} #{index} は列に収まる");
            Rect bounds = BoundsWithin(item, row);
            if (item is Button)
            {
                Assert.AreEqual(slot.Width - item.Margin.Left - item.Margin.Right, item.ActualWidth, pixel, $"{condition} #{index} のボタンは列の幅に広がる");
            }
            else if (item is CheckBox checkBox)
            {
                var mark = (FrameworkElement)checkBox.Template.FindName("CheckChrome", checkBox);
                Assert.AreEqual(slot.Left + item.Margin.Left, mark.TranslatePoint(new Point(), row).X, pixel, $"{condition} #{index} のチェック枠は列の左端");
            }

            double itemCenterY = (bounds.Top + bounds.Bottom) / 2;
            if (double.IsNaN(centerY)) { centerY = itemCenterY; }
            Assert.AreEqual(centerY, itemCenterY, pixel, condition + " は一行");
        }
    }

    private static void AssertCompactedSettingsRow(params FrameworkElement[] items)
    {
        var row = (FrameworkElement)VisualTreeHelper.GetParent(items[0]);
        double pixel = 1 / VisualTreeHelper.GetDpi(row).DpiScaleX;
        Assert.IsTrue(items.All(item => item.IsVisible && item.ActualWidth > 0));
        Assert.AreEqual(0, BoundsWithin(items[0], row).Left, pixel, "先頭に非表示の枠を残さない。");
        Assert.AreEqual(row.ActualWidth, BoundsWithin(items[^1], row).Right, pixel, "末尾に非表示の枠を残さない。");
        if (items.Length == 2)
        {
            Assert.AreEqual(items[0].ActualWidth, items[1].ActualWidth, pixel, "二項目は同じ幅の列に置く。");
            Assert.AreEqual(8, BoundsWithin(items[1], row).Left - BoundsWithin(items[0], row).Right, pixel, "二項目の列の間だけを8 DIP空ける。");
        }
    }

    /// <summary>ノーツ表示時間(ms)と緑数字の確定・上下操作・相互追随を、小数の書式が異なる文化圏で確認します（B2〜B5）。</summary>
    private static void AssertTravelTimeAndGreenNumberCore(PlaybackChartViewerSettingsEditor editor, Func<PlaybackViewerPreferences> readSaved)
    {
        var travel = (PlaybackViewerNumberInput)editor.FindName("GameTravelMilliseconds");
        var green = (PlaybackViewerNumberInput)editor.FindName("GreenNumber");
        TextBox travelText = travel.TextEditor;
        TextBox greenText = green.TextEditor;
        var increase = (Button)green.FindName("IncreaseButton");
        var decrease = (Button)green.FindName("DecreaseButton");
        double Saved() => readSaved().Chart.GameTravelMilliseconds;
        string Format(double value) => value.ToString(CultureInfo.CurrentCulture);

        Assert.AreEqual(Format(500), travelText.Text);
        Assert.AreEqual("300", greenText.Text);

        // 緑数字の確定は、ミリ秒を小数第2位に丸めて保存し、ミリ秒欄の表示にも直ちに追随する。
        greenText.Text = "301";
        PressKey(greenText, Key.Enter);
        Assert.AreEqual(501.67, Saved());
        Assert.AreEqual(Format(501.67), travelText.Text);
        Assert.AreEqual("301", greenText.Text);
        greenText.Text = "300";
        greenText.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, greenText));
        Assert.AreEqual(500d, Saved());

        // ミリ秒欄の確定は、緑数字の表示にも直ちに追随する。表示から変えない確定では保存値を換算し直さない。
        travelText.Text = Format(500.3);
        PressKey(travelText, Key.Enter);
        Assert.AreEqual(500.3, Saved());
        Assert.AreEqual("300", greenText.Text);
        PressKey(greenText, Key.Enter);
        greenText.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, greenText));
        Assert.AreEqual(500.3, Saved(), "変更なしの確定では保存値を変えません。");

        // 範囲外・小数・無効な文字列は保存せず、直前の表示へ戻す。
        foreach (string invalid in new[] { "3001", "0", "-1", Format(300.5), "300x", "" })
        {
            greenText.Text = invalid;
            greenText.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, greenText));
            Assert.AreEqual(500.3, Saved(), invalid);
            Assert.AreEqual("300", greenText.Text, invalid);
        }

        // 上下操作は表示中の緑数字の前後を保存し、保存範囲を超える操作は何もしない。
        Click(increase);
        Assert.AreEqual(501.67, Saved());
        Assert.AreEqual("301", greenText.Text);
        Click(decrease);
        Assert.AreEqual(500d, Saved());
        Assert.AreEqual("300", greenText.Text);
        Assert.IsTrue(green.HandleStepKey(Key.Down, ModifierKeys.None));
        Assert.AreEqual(498.33, Saved());
        Assert.AreEqual("299", greenText.Text);
        Assert.IsTrue(green.HandleStepKey(Key.Up, ModifierKeys.None));
        Assert.AreEqual(500d, Saved());

        travelText.Text = Format(5000);
        PressKey(travelText, Key.Enter);
        Assert.AreEqual("3000", greenText.Text);
        Click(increase);
        Assert.AreEqual(5000d, Saved());
        travelText.Text = Format(4999);
        PressKey(travelText, Key.Enter);
        Assert.AreEqual("2999", greenText.Text);
        Click(increase);
        Assert.AreEqual(5000d, Saved());
        Assert.AreEqual("3000", greenText.Text);
        travelText.Text = Format(1);
        PressKey(travelText, Key.Enter);
        Assert.AreEqual("1", greenText.Text);
        Click(decrease);
        Assert.AreEqual(1d, Saved());
        Assert.AreEqual("1", greenText.Text);

        travelText.Text = Format(500);
        PressKey(travelText, Key.Enter);
        Assert.AreEqual(500d, Saved());
        Assert.AreEqual("300", greenText.Text);
    }

    private readonly record struct SettingsLayout(Rect Bounds, double Limit);

    /// <summary>停止中の内蔵・mBMplayを両方向に切り替えても再表示の寸法を保ち、uBMplayを含む共通操作は表示できる項目数に応じて余分な空きを作らないことを検査します。</summary>
    /// <remarks>
    /// 実ポップアップで、A・B・区間反復の行とREPEATの行は可視項目数で等分した同じ幅の列（ボタンは列の幅、チェックボックスは左詰め、非表示の列なし）、
    /// Info・Effect・1P/2Pの行は三項目の自然幅と均等な余白を測ります。ボタンの可否や区間反復そのものは既存の再生操作の検証に分担します。レガシープレイヤーは起動しません。
    /// </remarks>
    [TestMethod]
    public void PlayerSettingsReopenAtTheCurrentPlayersInitialSizeAndPosition()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--play {filePath}", out ExternalProgramArgumentTemplate arguments, out _));
        var external = new ExternalPlaybackProgram(PlaybackPlayerKind.Mbmplay, workspace.GetPath("mBMplay.exe"), arguments);
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            var window = new Window { Content = new Grid(), Width = 760, Height = 570, ShowInTaskbar = false };
            scope.ShowAndWaitForContentRendered(window);
            double pixel = 1d / VisualTreeHelper.GetDpi(window).DpiScaleY;
            (SettingsLayout First, SettingsLayout Second) firstInternal = MeasureBoth(startInternal: true);
            (SettingsLayout First, SettingsLayout Second) firstExternal = MeasureBoth(startInternal: false);
            Assert.IsTrue(firstInternal.First.Bounds.Height > firstExternal.First.Bounds.Height + pixel);
            AssertSame(firstInternal.First, firstExternal.Second, "mBMplayから内蔵");
            AssertSame(firstExternal.First, firstInternal.Second, "内蔵からmBMplay");

            void AssertSame(SettingsLayout expected, SettingsLayout actual, string context)
            {
                Assert.AreEqual(expected.Bounds.Height, actual.Bounds.Height, pixel, context);
                Assert.AreEqual(expected.Bounds.Width, actual.Bounds.Width, pixel, context);
                Assert.AreEqual(expected.Bounds.Top, actual.Bounds.Top, pixel, context);
                Assert.AreEqual(expected.Bounds.Left, actual.Bounds.Left, pixel, context);
                Assert.AreEqual(expected.Limit, actual.Limit, pixel, context);
            }

            (SettingsLayout First, SettingsLayout Second) MeasureBoth(bool startInternal)
            {
                Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
                PlaybackPanelViewModel panel = CreateViewerPanel(new FakeBmsPlayer(), new InMemoryPlaybackSettingsStore { PlayerPanelState = PlayerPanelState.TITLE_SMALL });
                ISettingsDialogPlaybackRuntimePort runtime = panel;
                var view = new PlaybackPanelView { DataContext = panel };
                var popup = (Popup)view.FindName("playerSettingsPopup");
                var button = (Button)view.FindName("playerSettingsButton");
                var content = (Border)view.FindName("playerSettingsContent");
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                try
                {
                    Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                    window.Content = view;
                    scope.TrackPopup(popup);
                    PlaybackPlayerKind first = startInternal ? PlaybackPlayerKind.Internal : PlaybackPlayerKind.Mbmplay;
                    PlaybackPlayerKind second = startInternal ? PlaybackPlayerKind.Mbmplay : PlaybackPlayerKind.Internal;
                    (SettingsLayout, SettingsLayout) result = (OpenAndClose(first), OpenAndClose(second));
                    if (startInternal) { OpenAndClose(PlaybackPlayerKind.Ubmplay); }
                    return result;
                }
                finally
                {
                    popup.IsOpen = false;
                    window.Content = null;
                    ClosePanel(panel, view, previousDispatcher);
                }

                SettingsLayout OpenAndClose(PlaybackPlayerKind kind)
                {
                    if (kind == PlaybackPlayerKind.Mbmplay)
                    {
                        runtime.UseExternalProgramForNextPlayback(external);
                    }
                    else
                    {
                        runtime.UsePlayerForNextPlayback(kind, () => new FakeBmsPlayer(), supportsBmson: kind == PlaybackPlayerKind.Internal);
                    }

                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Click(button);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen);
                    Assert.AreEqual(kind == PlaybackPlayerKind.Internal, editor.IsVisible);
                    AssertCommonRows(kind);
                    var bounds = new Rect(new Point(popup.HorizontalOffset, popup.VerticalOffset), content.RenderSize);
                    double limit = content.MaxHeight;
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnClosed(object? sender, EventArgs e) => closed.TrySetResult();
                    popup.Closed += OnClosed;
                    try
                    {
                        Click(button);
                        TestUiDispatcherHost.AwaitPresentationOnDispatcher(closed.Task, "player-settings-closed");
                    }
                    finally { popup.Closed -= OnClosed; }
                    return new SettingsLayout(bounds, limit);
                }

                void AssertCommonRows(PlaybackPlayerKind kind)
                {
                    FrameworkElement Field(string name) => (FrameworkElement)view.FindName(name);

                    FrameworkElement info = Field("playerInfoButton");
                    FrameworkElement effect = Field("playerEffectButton");
                    FrameworkElement playside = Field("playerPlaysideButton");
                    FrameworkElement repeat = Field("playerRepeatCheckBox");
                    FrameworkElement folder = Field("playerFolderSkipCheckBox");
                    FrameworkElement single = Field("playerSinglePlayCheckBox");
                    if (kind == PlaybackPlayerKind.Ubmplay)
                    {
                        AssertNaturalSettingsRow(info, effect, playside);
                    }
                    else
                    {
                        Assert.IsFalse(effect.IsVisible || playside.IsVisible);
                        if (kind == PlaybackPlayerKind.Internal) { AssertCompactedSettingsRow(info); }
                    }

                    if (kind == PlaybackPlayerKind.Mbmplay)
                    {
                        Assert.IsFalse(single.IsVisible);
                        AssertUniformSettingsRow(repeat, folder);
                    }
                    else
                    {
                        AssertUniformSettingsRow(repeat, folder, single);
                    }

                    if (kind == PlaybackPlayerKind.Internal)
                    {
                        AssertUniformSettingsRow(Field("playerPracticeSetAButton"), Field("playerPracticeSetBButton"), Field("playerPracticeLoopCheckBox"));
                    }
                }
            }
        });
    }

    /// <summary>開いた直後の再生設定メニューで、スキン欄の上下とメニューの末尾に1行分以上の空白がないことを表明します。</summary>
    /// <remarks>
    /// 作業領域で高さが制限されない場合はスキン欄が行ピッチの6行分、制限される場合は6行分未満で作業領域に収まることも確認します。
    /// 最後に全要素を再計測して配置し直し、開いた直後の寸法と1物理画素以内で一致することで、古い計測結果が残っていないことを確かめます。
    /// </remarks>
    private static void AssertOpenedMenuLayout(PlaybackPanelView view, string context)
    {
        var content = (Border)view.FindName("playerSettingsContent");
        var scroll = (ScrollViewer)view.FindName("playerSettingsScroll");
        var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
        var title = (FrameworkElement)editor.FindName("SkinTitle");
        var reset = (FrameworkElement)editor.FindName("ResetViewer");
        var skinMode = (ComboBox)editor.FindName("SkinMode");
        ScrollViewer skin = editor.SkinSettingsScroll;
        var scrollContent = (FrameworkElement)scroll.Content;
        double pixel = 1d / VisualTreeHelper.GetDpi(content).DpiScaleY;

        double Top(FrameworkElement element) => element.TransformToAncestor(content).Transform(new Point()).Y;
        double[] Layout()
        {
            double pitch = Top((FrameworkElement)editor.SkinSettingsItems.Children[1]) - Top((FrameworkElement)editor.SkinSettingsItems.Children[0]);
            double skinTop = Top(skin);
            Assert.IsTrue(skinMode.ActualWidth > 0 && reset.ActualWidth > 0);
            Assert.IsTrue(skinMode.TranslatePoint(new Point(skinMode.ActualWidth, 0), content).X <= reset.TranslatePoint(new Point(), content).X);
            Assert.AreEqual(Top(skinMode), Top(reset), pixel);
            double upper = Top(skinMode) - (Top(title) + title.ActualHeight);
            double lower = skinTop - (Top(reset) + reset.ActualHeight);
            double trailing = Top(scrollContent) + scrollContent.ActualHeight - (skinTop + skin.ActualHeight);
            return [pitch, upper, lower, trailing, skin.ActualHeight, editor.ActualHeight, content.ActualHeight, scroll.ExtentHeight];
        }

        double[] opened = Layout();
        double rowPitch = opened[0];
        Assert.IsGreaterThan(0d, rowPitch, context);
        Assert.IsTrue(opened[1] >= -pixel && opened[1] < rowPitch, $"{context}: スキン欄の上の空白 {opened[1]}");
        Assert.IsTrue(opened[2] >= -pixel && opened[2] < rowPitch, $"{context}: 固定操作とスキン欄の間の空白 {opened[2]}");
        Assert.IsTrue(opened[3] < rowPitch, $"{context}: メニュー末尾の空白 {opened[3]}");
        Assert.IsLessThanOrEqualTo(6 * rowPitch + pixel, opened[4], $"{context}: スキン欄は6行分までです。");

        var button = (Button)view.FindName("playerSettingsButton");
        var source = (HwndSource)PresentationSource.FromVisual(button);
        double scale = source.CompositionTarget!.TransformToDevice.M11;
        Point center = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
        double workHeight = MonitorGeometry.WorkAreaAt(center).Height / scale;
        if (opened[6] < workHeight - pixel)
        {
            Assert.AreEqual(6 * rowPitch, opened[4], pixel, $"{context}: 作業領域に収まる間、スキン欄は6行分です。");
        }
        else
        {
            Assert.IsLessThanOrEqualTo(workHeight + pixel, opened[6], $"{context}: メニューは作業領域に収まります。");
            Assert.IsLessThan(6 * rowPitch, opened[4], $"{context}: 制限時のスキン欄は6行分未満です。");
        }

        foreach (UIElement element in Descendants(content).Prepend(content).OfType<UIElement>())
        {
            element.InvalidateMeasure();
            element.InvalidateArrange();
        }
        TestUiDispatcherHost.ProcessQueuedPresentation();
        double[] settled = Layout();
        for (int index = 0; index < opened.Length; index++)
        {
            Assert.AreEqual(settled[index], opened[index], pixel, $"{context}: 再計測で配置が変わります（項目 {index}）。");
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject descendant in Descendants(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static void SelectChoice(ComboBox choice, string content)
    {
        Assert.IsTrue(choice.IsEnabled, choice.Name);
        choice.SelectedItem = choice.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, content));
    }

    /// <summary>小型・画像面で索引を作らず、採用譜面に応じた側と鍵数の設定を表示します。再抽選した側の数列を数値指定に保存し、保存失敗時には再抽選結果を保ちます。</summary>
    /// <remarks>
    /// 鍵の配置計算と配置表示欄の状態判断はCoreで検査します。ここでは譜面面を開く前でも配置を切り替え、停止中にも同じポップアップで編集先に応じたノーツの外観を選べることを確認します。
    /// 方式を変えても配置表示欄の行は出入りせず、ポップアップの縦位置と上限を開いた時点から決め直さず、描画処理を重ねても振動しないことも確認します。
    /// 開いた後に再配置する誤りは、内容が作業領域に収まる間は上限の高さの変化として検出します。
    /// 初回に開いた直後と開き直した直後に、スキン欄の上下とメニューの末尾に空白がなく、作業領域で制限されない限りスキン欄が6行分で、
    /// 全要素を再計測しても配置が変わらないことを確認します。祖先が高さ制限前の計測結果を保ち、スキン欄が広い枠の中央に置かれる誤りを検出します。
    /// 作業領域の判定とは別に、開いた後に高さを制限し、内外のスクロールと固定部分の位置も確認します。
    /// スキン欄の縦バーは入力領域だけを内容の右余白と同じ幅に狭め、背景とつまみの見た目は外側のバーと同じであることを確認します。
    /// 抽選しない方式では再抽選ボタンを枠ごと隠すことを確認し、グレーアウトで代用する誤りを検出します。
    /// </remarks>
    [TestMethod]
    public void ViewerSettingsFollowTheAdoptedChartWithoutPreparingHiddenSurfaces()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string settingsPath = workspace.GetPath("user.config");
        string savedCopy = workspace.GetPath("settings-before-arrangement-failure.config");
        string dp = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "double.bms", 120, 0);
        string pms = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "popn.pms", 120, 0);
        bool preparedWhileHidden = false;
        PlaybackChart TestChart(string path, string hint, PlaybackLaneMode mode) => CreateChart(path, hint, _ =>
        {
            Volatile.Write(ref preparedWhileHidden, true);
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
        values.PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY;
        var settings = new SettingsPlaybackSettingsStore(() => values);
        settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
        {
            SeekDisplay = PlaybackViewerSeekDisplay.Standard,
            Chart = new()
            {
                Left = new() { Arrangement = PlaybackChartViewerArrangement.Mirror, Keys7 = "2345671", Keys9 = "234567891" },
                Right = new() { Arrangement = PlaybackChartViewerArrangement.Normal, Keys7 = "7654321" },
            },
        });
        var player = new ViewerPanelPlayer(new SettingsPlayerSettingsGateway(() => values), runtime,
            path => new ViewerClockPlayer(string.Equals(path, dp, StringComparison.OrdinalIgnoreCase) ? first : second));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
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
                var beatNotes = (ComboBox)editor.FindName("NoteSkin");
                var skinMode = (ComboBox)editor.FindName("SkinMode");
                TestUiDispatcherHost.ProcessQueuedPresentation();

                Assert.IsTrue(popup.IsOpen);
                Assert.IsTrue(beatNotes.IsVisible && beatNotes.IsEnabled);
                Assert.AreEqual("7KEYS", ((ComboBoxItem)skinMode.SelectedItem).Content);
                Assert.HasCount(4, beatNotes.Items);
                var content = (Border)view.FindName("playerSettingsContent");
                var fields = (FrameworkElement)editor.FindName("ViewerSettingsFields");
                (PlacementMode, double, Rect, double, double) Placement() => (popup.Placement,
                    popup.VerticalOffset, popup.PlacementRectangle, content.MaxWidth, content.MaxHeight);
                (PlacementMode, double, Rect, double, double) openedPlacement = Placement();
                double openedWidth = content.ActualWidth;
                double openedX = popup.HorizontalOffset;
                AssertOpenedMenuLayout(view, "初回に開いた直後");
                AssertSkinScrollBarInputArea(view, "初回に開いた直後");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "hidden-viewer-dp-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen && leftArrangement.IsVisible && rightArrangement.IsVisible);
                Assert.AreEqual("14KEYS", ((ComboBoxItem)skinMode.SelectedItem).Content);
                // 配置表示欄は常に表示し、方式に合わない内容は操作できない。抽選しない方式では再抽選ボタンを枠ごと隠す（D2・D7・B2）。
                var leftKeys = (PlaybackKeyArrangementView)editor.FindName("LeftKeys");
                var rightKeys = (PlaybackKeyArrangementView)editor.FindName("RightKeys");
                var rightRotation = (ComboBox)editor.FindName("RightRotation");
                Assert.IsFalse(left.IsVisible || right.IsVisible);
                Assert.IsTrue(leftKeys.IsVisible && rightKeys.IsVisible);
                Assert.AreEqual(Visibility.Collapsed, rightReroll.Visibility);
                var rightCell = (FrameworkElement)editor.FindName("RightArrangementCell");
                Assert.AreEqual(rightCell.TranslatePoint(default, editor).X, rightKeys.TranslatePoint(default, editor).X,
                    1d / VisualTreeHelper.GetDpi(rightCell).DpiScaleX, "隠した再抽選ボタンの枠を残しません。");
                double fieldsHeightBeforeRows = fields.DesiredSize.Height;

                SelectChoice(leftArrangement, Resources.Playback_viewer_arrangement_numeric);
                Assert.AreEqual("7654321", left.Text);
                Assert.AreEqual("7654321", ReadSavedChart().Left.Keys7);

                SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_rotational);
                Assert.IsTrue(left.IsVisible && rightRotation.IsVisible && rightRotation.IsEnabled && rightReroll.IsVisible && rightReroll.IsEnabled);
                // 数値欄・再抽選ボタン・数列欄・選択欄は、同じ画面の省スペースComboBoxと同じ高さ（1物理画素以内）。
                TestUiDispatcherHost.ProcessQueuedPresentation();
                TextBox numberInput = ((PlaybackViewerNumberInput)editor.FindName("KeyWidth")).TextEditor;
                double pixel = 1d / VisualTreeHelper.GetDpi(left).DpiScaleY;
                foreach (FrameworkElement field in new FrameworkElement[] { left, rightRotation, rightReroll, numberInput })
                {
                    Assert.AreEqual(leftArrangement.ActualHeight, field.ActualHeight, pixel, field.ToString());
                }

                // 方式を変えても行の出入りがなく、開いた時点の縦位置と上限は変わらず、描画処理を重ねても振動しない。
                // 横幅も開いた時点の上限に収まり、横スクロールバーを出さない。
                Assert.AreEqual(fieldsHeightBeforeRows, fields.DesiredSize.Height, 0.5, "方式を変えても設定部の高さは変わりません。");
                var settingsScroll = (ScrollViewer)view.FindName("playerSettingsScroll");
                // 幅に応じた横位置の補正は許し、同じ幅での移動や描画ごとの振動は検出する。
                double settledX = popup.HorizontalOffset;
                if (content.ActualWidth == openedWidth)
                {
                    Assert.AreEqual(openedX, settledX);
                }
                double settledHeight = content.ActualHeight;
                for (int pass = 0; pass < 3; pass++)
                {
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(openedPlacement, Placement());
                    Assert.AreEqual(settledX, popup.HorizontalOffset);
                    Assert.AreEqual(settledHeight, content.ActualHeight);
                }
                Assert.AreNotEqual(Visibility.Visible, settingsScroll.ComputedHorizontalScrollBarVisibility,
                    "横スクロールが不要な内容に横スクロールバーを出しません。");
                string firstRight = Join(rightRotation);
                Assert.AreEqual(7, firstRight.Length);

                string rerolledRight;
                File.Move(settingsPath, savedCopy);
                Directory.CreateDirectory(settingsPath);
                try
                {
                    SelectChoice(skinMode, "10KEYS");
                    Click(rightReroll);
                    Assert.AreEqual("10KEYS", ((ComboBoxItem)skinMode.SelectedItem).Content);
                    rerolledRight = Join(rightRotation);
                    Assert.AreNotEqual(firstRight, rerolledRight);
                    Assert.AreEqual("7654321", left.Text);
                    Assert.IsEmpty(failures, "再抽選では設定ファイルを更新しません。");

                    SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_numeric);
                    Assert.HasCount(1, failures);
                    Assert.AreEqual(Resources.Playback_viewer_arrangement_rotational,
                        ((ComboBoxItem)rightArrangement.SelectedItem).Content);
                    Assert.IsTrue(rightRotation.IsVisible && !right.IsVisible);
                    Assert.AreEqual(rerolledRight, Join(rightRotation));
                }
                finally
                {
                    Directory.Delete(settingsPath);
                    File.Move(savedCopy, settingsPath);
                }

                SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_numeric);
                Assert.IsTrue(right.IsVisible && !right.IsReadOnly);
                Assert.AreEqual(rerolledRight, right.Text);
                PlaybackChartViewerOptions saved = ReadSavedChart();
                Assert.AreEqual(PlaybackChartViewerArrangement.Numeric, saved.Right.Arrangement);
                Assert.AreEqual(rerolledRight, saved.Right.Keys7);
                Assert.AreEqual("7654321", saved.Left.Keys7);

                panel.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
                TestUiDispatcherHost.ProcessQueuedPresentation();
                numberInput.Text = "39";
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(1), "hidden-viewer-pms-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                numberInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, numberInput));
                Assert.AreEqual("36", numberInput.Text);
                Assert.AreEqual(22d, panel.ViewerPreferences.Skins.Keys10.KeyWidth);
                Assert.AreEqual(36d, panel.ViewerPreferences.Skins.Keys9.KeyWidth);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                // PMSの右側は鍵列がなく、左側の9鍵の保存済みの数列を表示して編集できる（D1・U5）。
                Assert.IsTrue(left.IsVisible && right.IsVisible);
                Assert.AreEqual("234567891", left.Text);
                Assert.AreEqual("123456789", right.Text);
                Assert.IsTrue(rightArrangement.IsEnabled && right.IsEnabled);
                Assert.IsTrue(beatNotes.IsVisible && beatNotes.IsEnabled);
                Assert.AreEqual("9KEYS", ((ComboBoxItem)skinMode.SelectedItem).Content);
                Assert.HasCount(9, beatNotes.Items);
                Assert.AreEqual(Resources.Playback_viewer_pop, ((ComboBoxItem)beatNotes.SelectedItem).Content);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.HandleStopButton(), "hidden-viewer-stop");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual("7654321", left.Text);
                Assert.AreEqual(rerolledRight, right.Text);
                Assert.AreEqual(fieldsHeightBeforeRows, fields.DesiredSize.Height, 0.5);

                // 閉じて開き直した直後も、同じ配置になる。
                Assert.IsTrue(popup.IsOpen);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(popup.IsOpen);
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                AssertOpenedMenuLayout(view, "開き直した直後");
                AssertSkinScrollBarInputArea(view, "開き直した直後");
                Assert.AreEqual("9KEYS", ((ComboBoxItem)skinMode.SelectedItem).Content);
                SelectChoice(beatNotes, Resources.Playback_viewer_pms_beat);
                Assert.AreEqual(PlaybackChartViewerNoteSkin.PmsBeat, panel.ViewerPreferences.Skins.Keys9.NoteSkin);

                // 高さが不足する作業領域を、外枠の上限を変えて再現する。内側の端でのみ外側へ送る。
                content.SetCurrentValue(FrameworkElement.MaxHeightProperty, 300d);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                ScrollViewer inner = editor.SkinSettingsScroll;
                Assert.IsTrue(content.ActualHeight <= 300 + pixel && inner.ActualHeight > 0);
                Assert.IsTrue(settingsScroll.ScrollableHeight > 0 && inner.ScrollableHeight > 0);
                AssertSkinScrollBarMatchesCommonBar(view);
                settingsScroll.ScrollToTop();
                inner.ScrollToTop();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                double fixedTop = skinMode.TranslatePoint(new Point(), content).Y;
                inner.ScrollToBottom();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(inner.ScrollableHeight, inner.VerticalOffset, pixel);
                Assert.AreEqual(fixedTop, skinMode.TranslatePoint(new Point(), content).Y, pixel);
                Assert.AreEqual(0, settingsScroll.VerticalOffset, pixel);
                editor.SkinSettingsItems.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                {
                    RoutedEvent = Mouse.MouseWheelEvent,
                });
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(settingsScroll.VerticalOffset > 0);
                settingsScroll.ScrollToBottom();
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(settingsScroll.ScrollableHeight, settingsScroll.VerticalOffset, pixel);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
        Assert.IsFalse(Volatile.Read(ref preparedWhileHidden));

        PlaybackChartViewerOptions ReadSavedChart() =>
            new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(settingsPath)).LoadViewerPreferences().Chart;

        static string Join(ComboBox choice) => string.Concat(((PlaybackKeyChoice)choice.SelectedItem).Keys);
    }

    /// <summary>数列配置の設定をEnterとフォーカス離脱で確定し、鍵が重複する入力は確定前の数列へ戻します。</summary>
    /// <remarks>SPのDP右ではMIRRORを数値指定に変えても右の保存順を維持します。入力・保存・タイル表示がずれる誤りを検出します。</remarks>
    [TestMethod]
    public void ViewerCommitsNumericArrangement()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "arrangement.bms", 120, 0);
        File.AppendAllText(path, "#00018:01\n");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                ShowBga = false,
                SeekDisplay = PlaybackViewerSeekDisplay.Standard,
                Chart = new()
                {
                    Left = new() { Arrangement = PlaybackChartViewerArrangement.Normal },
                    Right = new() { Arrangement = PlaybackChartViewerArrangement.Mirror, Keys7 = "3157246" },
                },
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 800, Height = 650, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-arrangement-start");
                Click((Button)view.FindName("playerSettingsButton"));
                TestUiDispatcherHost.ProcessQueuedPresentation();

                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var arrangement = (ComboBox)editor.FindName("LeftArrangement");
                var sequence = (TextBox)editor.FindName("LeftSequence");
                SelectChoice(arrangement, Resources.Playback_viewer_arrangement_numeric);
                Assert.IsTrue(sequence.IsVisible);
                sequence.Text = "3157246";
                PressKey(sequence, Key.Enter);
                Assert.AreEqual("3157246", surface.Settings.Left.Keys7);
                sequence.Text = "3157244";
                sequence.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, sequence));
                Assert.AreEqual("3157246", sequence.Text);
                Assert.AreEqual("3157246", DisplayedSequence((PlaybackKeyOrderEditor)editor.FindName("LeftOrder")));
                Assert.AreEqual("3157246", settings.LoadViewerPreferences().Chart.Left.Keys7);
                sequence.Text = "1357246";
                sequence.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, sequence));
                Assert.AreEqual("1357246", surface.Settings.Left.Keys7);

                // DP右はSP再生中も方式と数列を変更・保存でき、SPの表示は変わらない（D6）。
                var rightArrangement = (ComboBox)editor.FindName("RightArrangement");
                var rightSequence = (TextBox)editor.FindName("RightSequence");
                int[] leftKeys = surface.Placement!.SourceKeys(false).ToArray();
                Assert.IsTrue(rightArrangement.IsEnabled);
                SelectChoice(rightArrangement, Resources.Playback_viewer_arrangement_numeric);
                Assert.IsTrue(rightSequence.IsVisible && !rightSequence.IsReadOnly);
                var rightOrder = (PlaybackKeyOrderEditor)editor.FindName("RightOrder");
                Assert.AreEqual("3157246", settings.LoadViewerPreferences().Chart.Right.Keys7, "右に実配置のないMIRRORは保存順を上書きしません。");
                Assert.AreEqual("3157246", rightSequence.Text);
                Assert.AreEqual("3157246", DisplayedSequence(rightOrder));
                rightSequence.Text = "7654321";
                PressKey(rightSequence, Key.Enter);
                Assert.AreEqual("7654321", surface.Settings.Right.Keys7);
                Assert.AreEqual("7654321", settings.LoadViewerPreferences().Chart.Right.Keys7);
                Assert.AreEqual("7654321", rightSequence.Text);
                Assert.AreEqual("7654321", DisplayedSequence(rightOrder));
                Assert.IsTrue(surface.Placement.SourceKeys(true).IsEmpty);
                CollectionAssert.AreEqual(leftKeys, surface.Placement.SourceKeys(false).ToArray());
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>全体設定と再生設定の入口を区別し、再生設定ポップアップからスキン、速度線の表示、音量、A地点を変更できます。</summary>
    /// <remarks>実パネルの入口を確認します。7鍵譜面でbeat・PMSの選択が独立して表示設定と保存に届くことと、beatの外観を変えると表示中のノーツにも反映されることを確認します。</remarks>
    [TestMethod]
    public void ViewerPopupAppliesDisplayAndPlaybackSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "practice-popup.bms", 30, 4);
        File.AppendAllText(path, "#00118:0001\n");
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { PlayerVolume = 30, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with
            {
                SeekDisplay = PlaybackViewerSeekDisplay.Density,
                ShowSpeedLines = true,
            });
            PlaybackPanelViewModel panel = CreateViewerPanel(PlaybackPracticeTestSupport.CreatePlayer(), settings,
                ChartTestValues.Empty() with { Path = path });
            int applicationSettingRequests = 0;
            var view = new PlaybackPanelView
            {
                DataContext = panel,
                ViewerAvailableHeight = 400,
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

                ((IInvokeProvider)new ButtonAutomationPeer(applicationSettings)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(1, applicationSettingRequests);
                Assert.IsFalse(popup.IsOpen);

                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "playback-settings-ready");
                panel.TogglePause();
                // BPM 30の001小節後半にある打点が、まだ判定されずに見える位置で止めます。
                var pausedPosition = TimeSpan.FromSeconds(11.75);
                panel.CurrentlyPlayingTime = pausedPosition;
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                AwaitSurfaceData(surface);
                PlaybackChartViewerData? currentChart = surface.Data;
                Assert.AreEqual(PlaybackLaneMode.Beat7, currentChart?.LaneMode);
                Assert.IsTrue(surface.IsVisible);

                Click(playbackSettings);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual(1, applicationSettingRequests);

                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                PlaybackChartViewerSettings expected = surface.Settings;
                var before = new SkinPixels(AwaitViewerPixels(view, "viewer-before-note-skin"));
                Int32Rect chartArea = ViewerPixelBounds(view, surface);
                SelectSkin("NoteSkin", Resources.Playback_viewer_skin_light,
                    expected with { Skin = expected.Skin with { NoteSkin = PlaybackChartViewerNoteSkin.Light } });
                AwaitViewerPresentation(view, "viewer-after-note-skin", (scene, clock) =>
                    scene.Settings.Skin.NoteSkin == PlaybackChartViewerNoteSkin.Light && clock.Position == pausedPosition);
                var after = new SkinPixels(AwaitViewerPixels(view, "viewer-light-note-skin-pixels"));
                Assert.IsTrue(after.DiffersFrom(before, chartArea),
                    "同じ曲位置でDefaultからLightへ変更すると、表示中のノーツにも反映されます。");
                // 一時停止中の他枠の編集は保存するだけで、現在曲のレイアウトと画素を保つ。
                var skinMode = (ComboBox)editor.FindName("SkinMode");
                int saves = settings.ViewerCommitCount;
                double height = surface.ActualHeight;
                PlaybackChartViewerPlacement? placement = surface.Placement;
                SelectChoice(skinMode, "9KEYS");
                Assert.AreEqual(saves, settings.ViewerCommitCount);
                var judgments = (ComboBox)editor.FindName("JudgmentSkin");
                Assert.HasCount(1, judgments.Items);
                Assert.AreEqual(Resources.Playback_viewer_skin_default, ((ComboBoxItem)judgments.SelectedItem).Content);
                var longBeam = (CheckBox)editor.FindName("ShowLongKeyBeam");
                Assert.AreEqual(Visibility.Visible, longBeam.Visibility);
                Assert.IsFalse(longBeam.IsChecked);
                ((IToggleProvider)new CheckBoxAutomationPeer(longBeam)).Toggle();
                Assert.IsTrue(settings.LoadViewerPreferences().Skins.Keys9.ShowLongKeyBeam);
                var notes = (ComboBox)editor.FindName("NoteSkin");
                SelectChoice(notes, Resources.Playback_viewer_pms_skin_beat_light);
                TextBox input = ((PlaybackViewerNumberInput)editor.FindName("ViewHeight")).TextEditor;
                input.Text = "111";
                PressKey(input, Key.Enter);
                Assert.AreEqual(PlaybackChartViewerNoteSkin.Light, surface.Settings.Skin.NoteSkin);
                Assert.AreEqual(PlaybackChartViewerNoteSkin.Light, settings.LoadViewerPreferences().Skins.Keys9.NoteSkin);
                Assert.AreEqual(111d, settings.LoadViewerPreferences().Skins.Keys9.ViewHeight);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.AreEqual(height, surface.ActualHeight);
                Assert.AreSame(placement, surface.Placement);
                Assert.AreEqual(pausedPosition, panel.CurrentlyPlayingTime);
                Assert.IsFalse(new SkinPixels(AwaitViewerPixels(view, "viewer-other-slot")).DiffersFrom(after, chartArea));
                saves = settings.ViewerCommitCount;
                Click((Button)editor.FindName("ResetViewer"));
                Assert.AreEqual(saves + 1, settings.ViewerCommitCount);
                Assert.AreEqual(PlaybackViewerSkin.PopnDefault, settings.LoadViewerPreferences().Skins.Keys9);
                Assert.AreEqual(expected, surface.Settings);
                Assert.IsFalse(longBeam.IsChecked);
                SelectChoice(skinMode, "7KEYS");
                Assert.HasCount(5, judgments.Items);
                Assert.AreEqual(Visibility.Collapsed, longBeam.Visibility);

                SelectSkin("HitExplosionSkin", Resources.Playback_viewer_skin_standard,
                    expected with { Skin = expected.Skin with { HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard } });
                SelectSkin("HeldLongExplosionSkin", Resources.Playback_viewer_skin_none,
                    expected with { Skin = expected.Skin with { HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None } });
                SelectSkin("JudgmentSkin", Resources.Playback_viewer_skin_tricolor_static,
                    expected with { Skin = expected.Skin with { JudgmentSkin = PlaybackChartViewerJudgmentSkin.TricolorStatic } });
                SetNumber("LaneBackgroundIntensity", 0, expected with { Skin = expected.Skin with { LaneBackgroundIntensity = 0 } });
                SetNumber("LaneLineIntensity", 60, expected with { Skin = expected.Skin with { LaneLineIntensity = 60 } });

                SetNumber("ViewHeight", 111, expected with { Skin = expected.Skin with { ViewHeight = 111 } });
                SetNumber("LiftDip", 38, expected with { Skin = expected.Skin with { LiftDip = 38 } });
                SetNumber("GameTravelMilliseconds", 750, expected with { GameTravelMilliseconds = 750 });
                AwaitViewerPresentation(view, "viewer-paused-active-height", (scene, clock) =>
                    scene.Settings == expected && Math.Abs(scene.ChartBounds.Height - 111) < .5 && clock.Position == pausedPosition);
                Assert.AreEqual(111d, surface.ActualHeight, .5);
                Assert.AreSame(placement, surface.Placement);

                void SelectSkin(string name, string displayName, PlaybackChartViewerSettings changed)
                {
                    var choice = (ComboBox)editor.FindName(name);
                    Assert.IsTrue(choice.IsVisible && choice.IsEnabled);
                    choice.SelectedItem = choice.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, displayName));
                    AssertCurrentChartSettings(changed);
                }

                void SetNumber(string name, int value, PlaybackChartViewerSettings changed)
                {
                    TextBox input = ((PlaybackViewerNumberInput)editor.FindName(name)).TextEditor;
                    input.Text = value.ToString(CultureInfo.CurrentCulture);
                    input.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, input));
                    AssertCurrentChartSettings(changed);
                }

                void AssertCurrentChartSettings(PlaybackChartViewerSettings changed)
                {
                    Assert.AreSame(currentChart, surface.Data);
                    Assert.AreEqual(changed, surface.Settings);
                    Assert.AreEqual(changed, settings.LoadViewerPreferences().Resolve(PlaybackSkinMode.Keys7));
                    expected = changed;
                }

                var speedLines = (CheckBox)editor.FindName("viewerShowSpeedLines");
                ((IToggleProvider)new CheckBoxAutomationPeer(speedLines)).Toggle();
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                Assert.IsFalse(settings.LoadViewerPreferences().ShowSpeedLines);
                Assert.IsFalse(density.ShowSpeedLines);

                var volume = (Slider)view.FindName("playerVolumeSlider");
                var setA = (Button)view.FindName("playerPracticeSetAButton");
                AwaitViewerObservation(window, () => setA.IsEnabled, "playback-settings-practice-ready");
                Assert.IsTrue(volume.IsVisible && volume.IsEnabled && setA.IsVisible);
                Slider.IncreaseSmall.Execute(null, volume);
                Assert.AreEqual(31, settings.PlayerVolume);
                ((IInvokeProvider)new ButtonAutomationPeer(setA)).Invoke();
                TestUiDispatcherHost.ProcessQueuedBackground();
                Assert.AreEqual(pausedPosition, panel.LoopStart);
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>実パネルは祖先の非表示・最小化・切離しの間は再生時計の表示用読取りを止め、各復帰後に再開します。</summary>
    /// <remarks>祖先の非表示、最小化、切離しとその復帰で、WPFの密度とネイティブ提示それぞれが表示状態に追従します。</remarks>
    [TestMethod]
    public void ViewerReadsTheClockOnlyDuringVisibleConnection()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "visible.bms", 120, 0);
        PlaybackChart chart = CreateChart(path, "visible", _ => ChartDisplay(PlaybackLaneMode.Beat7));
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
                    return 0;
                }));
            PlaybackPanelViewModel panel = CreateViewerPanel(player, new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE },
                ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 400 };
            var hwndHost = (PlaybackViewerHwndHost)view.FindName("viewerHwndHost");
            var container = new Grid { Children = { view } };
            var window = new Window { Content = container, Width = 760, Height = 540, ShowInTaskbar = false, ShowActivated = false };
            // 最小化した窓と同じDispatcherで、実Renderingの境界を引き続き観測します。
            var presentation = new Window { Width = 120, Height = 80, Content = new Border() };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = dispatcher;
                scope.ShowAndWaitForContentRendered(presentation);
                scope.ShowAndWaitForContentRendered(window);
                panel.CommitViewerPreferences(panel.ViewerPreferences with { SeekDisplay = PlaybackViewerSeekDisplay.Density });
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-visibility-ready");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                AssertClockRead("viewer-visible-clock", displayReads);

                container.Visibility = Visibility.Collapsed;
                AssertNoClockRead("viewer-ancestor-hidden");
                container.Visibility = Visibility.Visible;
                AssertClockRead("viewer-ancestor-shown", displayReads);

                window.WindowState = WindowState.Minimized;
                AssertNoClockRead("viewer-minimized");
                // WindowState の設定中に再開した時計の読取りも数えるため、復元前に回数を控えます。
                int readsBeforeRestore = displayReads;
                window.WindowState = WindowState.Normal;
                AssertClockRead("viewer-window-restored", readsBeforeRestore);

                container.Children.Remove(view);
                AwaitViewerObservation(presentation, () => !view.IsLoaded, "viewer-unloaded");
                AssertNoClockRead("viewer-disconnected");
                container.Children.Add(view);
                AssertClockRead("viewer-reconnected", displayReads);

                void AssertClockRead(string stage, int before)
                {
                    AwaitViewerObservation(window, () => view.IsLoaded && density.IsVisible && displayReads > before, stage);
                    AwaitViewerPresentation(view, stage + "-native", (scene, _) => scene.Data is { IsSupported: true });
                }
            }
            finally
            {
                ClosePanel(panel, view, previousDispatcher);
            }

            void AssertNoClockRead(string stage)
            {
                int before = displayReads;
                AwaitViewerObservation(presentation, () => true, stage);
                Assert.AreEqual(before, displayReads, stage);
                AssertViewerCaptureUnavailable(view, hwndHost);
            }
        });
    }

    /// <summary>
    /// 同じ譜面を開始し直すと、Ready採用時だけ編集先を同期し、切替待ちや索引の完了では手動選択を変えません。
    /// Ready前はシークできず、古い索引は表示しません。Ready後は索引がまだなくても現在曲をシークできます。
    /// </summary>
    /// <remarks>音声出力の準備と譜面索引の完了順を制御し、実パネルの編集先、シーク入力と表示で確かめます。</remarks>
    [TestMethod]
    public void ViewerAdoptsOnlyReadyGenerationAndKeepsSeekAvailable()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "same.bms", 120, 0);
        var oldPrepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var outputObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNew = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newPrepareEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart first = CreateChart(path, "first", _ =>
        {
            oldPrepareEntered.TrySetResult();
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
        bool restarting = false;
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () =>
            {
                if (!Volatile.Read(ref restarting)) { return Task.CompletedTask; }
                outputObserved.TrySetResult();
                return outputReady.Task;
            },
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(Volatile.Read(ref restarting) ? second : first));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Density });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            Task start = Task.CompletedTask;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var surface = (PlaybackChartViewerSurface)view.FindName("chartViewerSurface");
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");

                start = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-first-ready");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEntered.Task, "viewer-previous-preparation");

                Click((Button)view.FindName("playerSettingsButton"));
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var skinMode = (ComboBox)editor.FindName("SkinMode");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertSkinMode("5KEYS", "最初の再生が採用した枠を選びます。");
                SelectChoice(skinMode, "10KEYS");

                Volatile.Write(ref restarting, true);
                start = panel.StartAtIndex(0);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(outputObserved.Task, start, "viewer-restart-before-ready"), "viewer-restart-before-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsFalse(slider.IsVisible || slider.IsEnabled);
                AssertSkinMode("10KEYS", "再開始のReadyを待つ間は手動選択を保ちます。");

                outputReady.TrySetResult();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-restart-ready");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertSkinMode("7KEYS", "同じパスでもReady採用時に新しい鍵数へ同期します。");
                SelectChoice(skinMode, "14KEYS");

                releaseOld.TrySetResult();
                // 新しい索引の開始通知は、失効した旧準備の終端が画面で処理された境界です。
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEntered.Task, "viewer-new-preparation-after-old");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                AssertSkinMode("14KEYS", "失効した旧準備が終わっても手動選択を保ちます。");
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "viewer-restart-pause");
                AwaitViewerObservation(window, () => slider.IsVisible && slider.IsEnabled && density.IsVisible, "viewer-restart-before-index");
                Assert.IsTrue(panel.IsPaused);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);

                // 索引準備中も、密度面の見える位置からシーク入力が届きます。
                Point center = density.TranslatePoint(new Point(density.ActualWidth / 2, density.ActualHeight / 2), slider);
                var hit = window.InputHitTest(slider.TranslatePoint(center, window)) as Visual;
                Assert.IsTrue(hit == slider || (hit != null && slider.IsAncestorOf(hit)));
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);
                TimeSpan positionBeforeSeek = playback.CurrentTime;
                view.SeekFromPoint(center);
                Assert.AreNotEqual(positionBeforeSeek, playback.CurrentTime);
                Assert.IsTrue(panel.IsPaused);

                releaseNew.TrySetResult();
                AwaitSurfaceData(surface);
                Assert.AreEqual(PlaybackLaneMode.Beat7, surface.Data?.LaneMode);
                AssertSkinMode("14KEYS", "新しい索引を表示しても手動選択を保ちます。");

                void AssertSkinMode(string expected, string stage)
                {
                    Assert.IsTrue(popup.IsOpen && skinMode.IsVisible, stage);
                    Assert.AreEqual(expected, (skinMode.SelectedItem as ComboBoxItem)?.Content as string, stage);
                }
            }
            finally
            {
                outputReady.TrySetResult();
                releaseOld.TrySetResult();
                releaseNew.TrySetResult();
                try
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(start, "viewer-start-cleanup");
                    if (oldPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(oldPrepareEnded.Task, "viewer-old-test-gate-cleanup"); }
                    if (newPrepareEntered.Task.IsCompleted) { TestUiDispatcherHost.AwaitPresentationOnDispatcher(newPrepareEnded.Task, "viewer-new-test-gate-cleanup"); }
                }
                finally
                {
                    try { popup.IsOpen = false; }
                    finally { ClosePanel(panel, view, previousDispatcher); }
                }
            }
        });
    }

    /// <summary>譜面解釈は次の開始時だけ採用し、標準時計のBMSだけで描画方式を直ちに変えます。時計・譜面・密度の索引やBGAを更新してしまう誤りを検出します。</summary>
    /// <remarks>実内蔵再生とシーク入力を通し、未定義STOPによる打鍵の秒境界と、SC・符号付きSPによる頭と速度線の表示を観測します。同じ7KEYSのbmsonは描画方式の対象にしません。</remarks>
    [TestMethod]
    public void ViewerAndDensityKeepTheCurrentTimingUntilANewStart()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = workspace.GetPath("timing.bms");
        string bmsonPath = workspace.GetPath("timing.bmson");
        string settingsPath = workspace.GetPath("user.config");
        // BPM25の1小節9.6秒を96等分。0.5秒の未定義STOPのあと、1秒に鍵を置く（LR2では0.95秒）。
        // 2秒でSCを2、SPを-1とする。0秒のSP 0.5をBMZ風では保ち、OpenLR2風では両方のSPを無視する。
        string Row(int slot, string id = "01", int otherSlot = -1, string otherId = "00") =>
            string.Concat(Enumerable.Range(0, 96).Select(index => index == slot ? id : index == otherSlot ? otherId : "00"));
        File.WriteAllText(chartPath, "#PLAYER 1\n#TITLE timing\n#BPM 25\n#WAV01 tone.wav\n#BMP01 frame.png\n#00004:01\n"
            + "#SCROLL01 2\n#SPEED01 -1\n#SPEED02 0.5\n"
            + $"#00009:{Row(5)}\n#00011:{Row(10)}\n#00018:{Row(21)}\n#000SC:{Row(20)}\n#000SP:{Row(20, otherSlot: 0, otherId: "02")}\n"
            + "#01011:01\n");
        File.WriteAllText(bmsonPath, """
            {
              "version": "1.0.0",
              "info": {"title":"timing bmson", "mode_hint":"beat-7k", "init_bpm":120, "resolution":240},
              "lines": [{"y":0}, {"y":960}],
              "sound_channels": [{"name":"tone.wav", "notes":[{"x":6, "y":240}, {"x":1, "y":4800}]}]
            }
            """);
        File.WriteAllBytes(workspace.GetPath("tone.wav"), ScheduledAudioFixture.BuildFloatWave(48000, Enumerable.Repeat(0.125f, 48000).ToArray()));
        Settings values = TestSettingsFactory.OpenSettings(settingsPath);
        values.InternalBmsPlaybackTimingMode = BmsPlaybackTimingMode.Lr2;
        values.PlayerPanelState = PlayerPanelState.TITLE_LARGE;
        values.SinglePlayMode = true;
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), new NullOutputPlaybackRuntime());

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            WriteBgaImage(workspace.GetPath("frame.png"), _ => Colors.Blue);
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new SettingsPlaybackSettingsStore(() => values);
            PlaybackViewerPreferences preferences = PlaybackViewerPreferences.Default;
            settings.CommitViewerPreferences(preferences.WithSkin(PlaybackSkinMode.Keys7,
                preferences.Skins.Keys7 with { LiftDip = 60, NoteSkin = PlaybackChartViewerNoteSkin.Simple, ShowKeyBeam = false }));
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings,
                [ChartTestValues.Empty() with { Path = chartPath }, ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = bmsonPath }]);
            var view = new PlaybackPanelView { DataContext = panel, ViewerAvailableHeight = 350 };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var popup = (Popup)view.FindName("playerSettingsPopup");
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                scope.TrackPopup(popup);
                var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
                var slider = (Slider)view.FindName("sliderPlayer");
                var editor = (PlaybackChartViewerSettingsEditor)view.FindName("viewerSettingsEditor");
                var timing = (ComboBox)editor.FindName("BmsTimingMode");
                var drawStyle = (ComboBox)editor.FindName("ViewerDrawStyle");

                PlaybackViewerPlayback lr2 = StartPausedWithDensity(0, "LR2風で開始");
                SetSeekPosition(slider, lr2, 0.5);
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) lr2Frame = AwaitStyle(lr2, PlaybackChartViewerDrawStyle.Standard, 0.5, "LR2風の時計");
                Assert.IsFalse(lr2Frame.Scene.Data?.SupportsDrawStyle);
                AssertFirstSecondKeys(1);
                OpenSettings();
                Assert.IsFalse(drawStyle.IsEnabled);
                SelectChoice(timing, Resources.Settings_playback_bms_timing_standard);
                Assert.AreEqual(BmsPlaybackTimingMode.Standard, TestSettingsFactory.OpenSettings(settingsPath).InternalBmsPlaybackTimingMode);
                Assert.IsFalse(drawStyle.IsEnabled, "次回の時計を変えても、今のLR2風では描画方式を選べない。");
                Assert.AreEqual(chartPath, panel.NowPlayingChart?.Path);
                Assert.IsTrue(panel.IsPaused);
                Assert.AreEqual(TimeSpan.FromSeconds(.5), panel.CurrentlyPlayingTime);
                AssertFirstSecondKeys(1);
                Stop("LR2風を終了");

                PlaybackViewerPlayback standard = StartPausedWithDensity(0, "標準の時計で開始");
                AssertFirstSecondKeys(0);
                SetSeekPosition(slider, standard, 2);
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) initial = AwaitStyle(standard, PlaybackChartViewerDrawStyle.Standard, 2, "標準の描画");
                PlaybackChart metadata = standard.Chart;
                TimeSpan duration = standard.Duration;
                Assert.IsTrue(initial.Scene.Data?.SupportsDrawStyle);
                CheckDrawing(initial.Scene, multiplier: -1, Colors.Magenta, "標準の描画");

                OpenSettings();
                Assert.IsTrue(drawStyle.IsEnabled);
                SelectChoice(timing, Resources.Settings_playback_bms_timing_lr2);
                Assert.AreEqual(BmsPlaybackTimingMode.Lr2, TestSettingsFactory.OpenSettings(settingsPath).InternalBmsPlaybackTimingMode);
                Assert.IsTrue(drawStyle.IsEnabled, "次回がLR2風でも、今の標準時計で選択できる。");
                ChangeDrawStyle(Resources.Playback_viewer_draw_style_open_lr2, PlaybackChartViewerDrawStyle.OpenLr2, 1, Colors.Red);
                ChangeDrawStyle(Resources.Playback_viewer_draw_style_bmz, PlaybackChartViewerDrawStyle.Bmz, .5, Colors.Lime);
                Stop("標準の時計を終了");

                PlaybackViewerPlayback nextLr2 = StartPausedWithDensity(0, "次回でLR2風を採用");
                SetSeekPosition(slider, nextLr2, 0.5);
                Assert.IsNotNull(nextLr2.Chart.Bms?.Lr2Clock);
                AssertFirstSecondKeys(1);
                Assert.IsFalse(AwaitStyle(nextLr2, PlaybackChartViewerDrawStyle.Standard, 0.5, "保存済みBMZ風をLR2風に適用しない").Scene.Data?.SupportsDrawStyle);
                OpenSettings();
                Assert.IsFalse(drawStyle.IsEnabled);
                Assert.AreEqual(Resources.Playback_viewer_draw_style_bmz, ((ComboBoxItem)drawStyle.SelectedItem).Content);
                Stop("LR2風の再開を終了");

                PlaybackViewerPlayback bmson = StartPausedWithDensity(1, "同じ7KEYSのbmsonで開始");
                SetSeekPosition(slider, bmson, 2);
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) bmsonFrame = AwaitStyle(bmson, PlaybackChartViewerDrawStyle.Standard, 2, "保存済みBMZ風をbmsonに適用しない");
                Assert.IsNull(bmson.Chart.Bms, "LR2風のBMSとは異なる入力で確認する。");
                Assert.AreEqual(PlaybackLaneMode.Beat7, bmsonFrame.Scene.Data?.LaneMode);
                Assert.IsFalse(bmsonFrame.Scene.Data?.SupportsDrawStyle);
                Assert.AreEqual(PlaybackChartViewerDrawStyle.Standard, density.DrawStyle);
                OpenSettings();
                Assert.IsFalse(drawStyle.IsEnabled);
                drawStyle.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                Assert.AreEqual(Resources.Playback_viewer_draw_style_bmz, ((ComboBoxItem)drawStyle.SelectedItem).Content);
                Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, new SettingsPlaybackSettingsStore(
                    () => TestSettingsFactory.OpenSettings(settingsPath)).LoadViewerPreferences().Chart.DrawStyle);

                void OpenSettings()
                {
                    Click((Button)view.FindName("playerSettingsButton"));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(popup.IsOpen);
                }

                void Stop(string stage)
                {
                    popup.IsOpen = false;
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestStopPlayback(), stage);
                }

                PlaybackViewerPlayback StartPausedWithDensity(int row, string stage)
                {
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(row), stage + " 開始");
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), stage + " 一時停止");
                    AwaitViewerObservation(window, () => panel.IsPaused && slider.IsVisible
                        && density.IsVisible && density.Data is not null, stage + " の密度索引");
                    return panel.ViewerPlayback ?? throw new AssertFailedException(stage + " の採用譜面がありません。");
                }

                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) AwaitStyle(
                    PlaybackViewerPlayback playback, PlaybackChartViewerDrawStyle style, double seconds, string stage) =>
                    AwaitViewerPresentation(view, stage, (scene, clock) => ReferenceEquals(scene.Playback, playback)
                        && scene.Data is not null && scene.Settings.DrawStyle == style && clock.Position == TimeSpan.FromSeconds(seconds)
                        && (playback.Chart.Bms is null || scene.ReadBga is not null));

                void AssertFirstSecondKeys(int expected)
                {
                    PlaybackChartViewerDensity? data = density.Data;
                    Assert.IsNotNull(data);
                    Assert.AreEqual(expected, data.GetColumn(TimeSpan.FromSeconds(2), 0, 2).Keys);
                }

                void ChangeDrawStyle(string choice, PlaybackChartViewerDrawStyle style, double multiplier, Color lineColor)
                {
                    SelectChoice(drawStyle, choice);
                    (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) next = AwaitStyle(standard, style, 2, choice);
                    Assert.AreSame(standard, panel.ViewerPlayback);
                    Assert.AreSame(metadata, standard.Chart);
                    Assert.AreEqual(duration, standard.Duration);
                    Assert.AreEqual(initial.Clock.Revision, next.Clock.Revision);
                    Assert.AreSame(initial.Scene.Data, next.Scene.Data);
                    Assert.AreSame(initial.Scene.Data?.Density, density.Data);
                    Assert.AreSame(initial.Scene.ReadBga, next.Scene.ReadBga);
                    Assert.AreEqual(initial.Scene.BgaBounds, next.Scene.BgaBounds);
                    Assert.AreSame(initial.Timing.DeviceIdentity, next.Timing.DeviceIdentity);
                    Assert.AreEqual(style, density.DrawStyle);
                    AssertFirstSecondKeys(0);
                    CheckDrawing(next.Scene, multiplier, lineColor, choice);
                }

                void CheckDrawing(PlaybackViewerScene scene, double multiplier, Color lineColor, string stage)
                {
                    // 基準BPMの0.1秒の拍差、SC=2、通過500ms。線位置を描画から逆算せず、頭の内側の行を読む。
                    double judge = scene.ChartBounds.Height - 60 - scene.Settings.Skin.LaneLineThickness;
                    double y = scene.ChartBounds.Top + judge * (1 - 0.4 * multiplier) - scene.Settings.Skin.NoteThickness / 2;
                    AwaitViewerPixels(view, stage + "のノーツ頭", image =>
                    {
                        int row = (int)(y * scene.Dpi.DpiScaleY);
                        int left = (int)Math.Ceiling(scene.ChartBounds.Left * scene.Dpi.DpiScaleX);
                        int width = (int)Math.Floor(scene.ChartBounds.Right * scene.Dpi.DpiScaleX) - left;
                        uint[] pixels = new uint[width];
                        image.CopyPixels(new Int32Rect(left, row, width, 1), pixels, width * sizeof(uint), 0);
                        return pixels.Any(pixel => (pixel & 0xffffff) == 0x5074fe);
                    });
                    double sample = 3 / standard.Duration.TotalSeconds * density.ActualWidth;
                    PlaybackChartViewerDensitySurfaceTests.Pixels pixels = PlaybackChartViewerDensitySurfaceTests.Capture(density);
                    Assert.IsTrue(pixels.HasColor(sample, lineColor),
                        $"{stage}の実効速度線: 期待色 {lineColor} / 実際 {pixels.ColorsInColumn(sample)} / 幅 {density.ActualWidth:F1}, 列 {sample:F1} DIP。");
                }
            }
            finally
            {
                popup.IsOpen = false;
                ClosePanel(panel, view, previousDispatcher);
            }
        });
    }

    /// <summary>表示索引の準備に失敗しても、失敗通知を表示し、一時停止した曲を引き続きシークできます。</summary>
    /// <remarks>索引の準備に故障を起こし、実パネルへの通知の配送と、表示後もSliderの入力が現曲の時計へ届くことを確認します。</remarks>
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
            autoPlayerFactory: _ => new ViewerClockPlayer(chart, () => 0));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE, PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Density });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "density-prepare-failure-ready");
                var slider = (Slider)view.FindName("sliderPlayer");
                var notice = (TextBlock)view.FindName("viewerDensityFailureNotice");
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsTrue(slider.IsVisible && slider.IsEnabled,
                    $"密度の準備に失敗してもシークできます。再生中={panel.IsPlaying}、曲長={panel.CurrentlyPlayingDuration}。");
                AwaitViewerNotice(notice, "density-prepare-failure-notice");
                Assert.IsTrue(panel.IsPlaying);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.RequestPlaybackFromPlayButton(), "density-prepare-failure-pause");
                Assert.IsTrue(panel.IsPaused);
                PlaybackViewerPlayback? playback = panel.ViewerPlayback;
                Assert.IsNotNull(playback);

                SetSeekPosition(slider, playback, 7.375);
                Assert.IsTrue(panel.IsPaused);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    /// <summary>配置未対応の通知は7鍵幅で表示します。再生は継続し、自然終了で通知が消えます。</summary>
    /// <remarks>未対応の譜面を実パネルで採用し、再生の終端通知が譜面面の表示へ反映されることを確認します。</remarks>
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
        var clock = new ManualPlaybackTimestamp();
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => values), runtime,
            autoPlayerFactory: _ => new ViewerClockPlayer(chart, clock.Read));

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Standard, ShowBga = false });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-unsupported-start");
                var notice = (TextBlock)view.FindName("viewerUnsupportedNotice");
                AwaitViewerNotice(notice, "viewer-unsupported-notice");
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) frame = AwaitViewerPresentation(view, "非対応の通知を提示", (scene, _) => scene.Notice.Image is not null);
                Assert.AreEqual(new SkinProbe(PlaybackLaneMode.Beat7, [], panel.ViewerPreferences.Resolve(PlaybackSkinMode.Keys7)).Width,
                    frame.Scene.ChartBounds.Width, 0.5);
                Assert.IsTrue(new SkinPixels(AwaitViewerPixels(view, "非対応の通知の画素"))
                    .HasLightText(ViewerPixelBounds(view, notice)));
                Assert.IsTrue(panel.IsPlaying);
                TimeSpan duration = panel.CurrentlyPlayingDuration;
                Assert.IsGreaterThan(TimeSpan.Zero, duration);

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
                    clock.Advance(duration);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(ended.Task, "viewer-natural-end");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
                finally { panel.PropertyChanged -= OnCurrentChart; }

                Assert.IsFalse(notice.IsVisible);
            }
            finally { ClosePanel(panel, view, previousDispatcher); }
        });
    }

    private static void AwaitViewerNotice(TextBlock notice, string stage)
    {
        if (!notice.IsVisible)
        {
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
            {
                if (args.NewValue is true) { shown.TrySetResult(); }
            }

            notice.IsVisibleChanged += OnVisibilityChanged;
            try { TestUiDispatcherHost.AwaitPresentationOnDispatcher(shown.Task, stage); }
            finally { notice.IsVisibleChanged -= OnVisibilityChanged; }
        }

        Assert.IsTrue(notice.IsVisible);
        Assert.IsFalse(string.IsNullOrWhiteSpace(notice.Text));
    }

    /// <summary>自然な曲替えでは旧曲の譜面とINFOを消し、密度を選んだ場合だけ帯を保ちます。次曲がReadyになってから新しい曲長でシークできます。</summary>
    /// <remarks>候補照合と出力準備を別々に保留し、実パネルの提示、シーク入力、密度面を観測します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ViewerSeekUsesOnlyTheReadyGenerationAcrossNaturalEnd(bool useDensity)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string firstPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "ending.bms", 120, 4);
        string secondPath = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "next.bms", 60, 4);
        ChartFile first = ChartTestValues.Empty() with { Path = firstPath };
        ChartFile second = ChartTestValues.Empty() with { Path = secondPath };
        var rows = new MainChartListViewModel { Rows = new List<object> { first } };
        var queue = new GatedNaturalNextQueue(new MainChartListPlaybackQueue(rows));
        var nextOutputRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNextOutput = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool holdNextOutput = false;
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = () =>
            {
                if (!Volatile.Read(ref holdNextOutput)) { return Task.CompletedTask; }
                nextOutputRequested.TrySetResult();
                return releaseNextOutput.Task;
            },
        };
        // 表示待ちの間は曲を進めず、曲末へのシークで自然終了を起こします。
        var player = new ViewerPanelPlayer(new RecordingPlayerSettingsGateway(), runtime, path =>
        {
            var chart = PlaybackChart.Load(path);
            return new ViewerClockPlayer(chart, () => 0, chart.Duration);
        });

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = false, RepeatPlay = false, FolderSkipPlay = false };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = useDensity ? PlaybackViewerSeekDisplay.Density : PlaybackViewerSeekDisplay.Standard });
            var panel = new PlaybackPanelViewModel(player, new WpfPlaybackUiDispatcher(new WpfUiScheduler(() => TestUiDispatcherHost.Dispatcher)),
                queue, settings, new FakePlaybackDialogService(), _ => Assert.Fail("入力譜面の準備に失敗しました。"),
                new ChartFileOperationSynchronizer());
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            var slider = (Slider)view.FindName("sliderPlayer");
            var density = (PlaybackChartViewerDensitySurface)view.FindName("viewerDensitySurface");
            bool bandHidden = false;
            void OnDensityVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
            {
                if (args.NewValue is false) { bandHidden = true; }
            }

            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "natural-seek-first-ready");
                PlaybackViewerPlayback? firstPlayback = panel.ViewerPlayback;
                Assert.IsNotNull(firstPlayback);
                AwaitViewerObservation(window, () => CanUseSeek(firstPlayback.Duration) && (!useDensity || density.Data is not null),
                    "natural-seek-first-visible");
                Click((Button)view.FindName("playerInfoButton"));
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) firstFrame = AwaitViewerPresentation(view, "natural-viewer-first-presented", (scene, _) =>
                    ReferenceEquals(scene.Playback, firstPlayback) && scene.Data is { IsSupported: true } && scene.Info.Image is not null);
                Point formerSeekPoint = new(slider.ActualWidth / 2, slider.ActualHeight / 2);
                if (useDensity) { density.IsVisibleChanged += OnDensityVisibilityChanged; }

                // 候補の照合と次曲の出力準備を別々に待たせ、その間の表示と入力を観測します。
                rows.Rows = new List<object> { first, second };
                Volatile.Write(ref holdNextOutput, true);
                queue.BlockNextLookup();
                panel.CurrentlyPlayingTime = firstPlayback.Duration;
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(queue.Entered, "natural-seek-next-lookup");
                Assert.AreEqual(firstPath, panel.NowPlayingChart?.Path);
                AssertSeekUnavailable("natural-seek-between-charts");
                AssertBlackPresentation("natural-viewer-during-candidate-lookup");
                double valueBeforeInput = slider.Value;
                view.SeekFromPoint(formerSeekPoint);
                Assert.AreEqual(valueBeforeInput, slider.Value);

                queue.ReleaseLookup();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(nextOutputRequested.Task, "natural-seek-next-output");
                AssertSeekUnavailable("natural-seek-next-before-ready");
                AssertBlackPresentation("natural-viewer-before-next-ready");
                releaseNextOutput.TrySetResult();

                AwaitViewerObservation(window, () => panel.ViewerPlayback is { } playback && playback.Chart.Path == secondPath
                    && CanUseSeek(playback.Duration), "natural-seek-next-ready");
                PlaybackViewerPlayback? nextPlayback = panel.ViewerPlayback;
                Assert.IsNotNull(nextPlayback);
                (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) nextFrame = AwaitViewerPresentation(view, "natural-viewer-next-presented", (scene, _) =>
                    ReferenceEquals(scene.Playback, nextPlayback) && scene.Data is { IsSupported: true });
                Assert.AreSame(firstFrame.Timing.DeviceIdentity, nextFrame.Timing.DeviceIdentity);
                Assert.IsFalse(bandHidden);
                Assert.IsGreaterThan(firstPlayback.Duration, nextPlayback.Duration);

                panel.TogglePause();
                AwaitViewerObservation(window, () => panel.IsPaused && CanUseSeek(nextPlayback.Duration), "natural-seek-next-paused");
                double seekTime = (firstPlayback.Duration.TotalSeconds + nextPlayback.Duration.TotalSeconds) / 2;
                SetSeekPosition(slider, nextPlayback, seekTime);

                void AssertSeekUnavailable(string stage) =>
                    AwaitViewerObservation(window, () => !slider.IsVisible && !slider.IsEnabled && density.IsVisible == useDensity
                        && density.Data is null, stage);

                void AssertBlackPresentation(string stage)
                {
                    (PlaybackViewerScene Scene, PlaybackClockFrame Clock, PlaybackViewerFrameTiming Timing) frame = AwaitViewerPresentation(view, stage, (scene, _) =>
                        scene.Playback is null && scene.Data is null && scene.ReadBga is null);
                    Assert.IsNull(frame.Scene.Info.Image, "黒枠の提示には旧曲のINFOを重ねません。");
                    Assert.AreEqual(firstFrame.Scene.ChartBounds.Width, frame.Scene.ChartBounds.Width, 0.5);
                    Assert.AreSame(firstFrame.Timing.DeviceIdentity, frame.Timing.DeviceIdentity);
                }

                bool CanUseSeek(TimeSpan duration) => slider.IsVisible && slider.IsEnabled && density.IsVisible == useDensity
                    && slider.Maximum == duration.TotalSeconds;
            }
            finally
            {
                density.IsVisibleChanged -= OnDensityVisibilityChanged;
                queue.ReleaseLookup();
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

    /// <summary>表示準備中の停止と終了は譜面とBGAを取り消し、旧結果を捨てます。終了は音声解放後も両方の実終端まで待ちます。</summary>
    /// <remarks>最後に残す抽出を切り替えて終了時の処理回収を確認し、実パネルで停止後の表示を観測します。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ViewerStoppingOrShuttingDownCancelsPendingPreparation(bool shutdown, bool waitForBga)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "pending.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bgaEntered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBga = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PlaybackChart chart = CreateChart(path, "pending", token =>
        {
            entered.TrySetResult(token);
            release.Task.GetAwaiter().GetResult();
            return ChartDisplay(PlaybackLaneMode.Beat7);
        }, createBgaTimeline: token =>
        {
            bgaEntered.TrySetResult(token);
            releaseBga.Task.GetAwaiter().GetResult();
            return PlaybackBgaTimeline.Empty;
        });
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
        };
        var player = new ViewerShutdownProbePlayer(new SettingsPlayerSettingsGateway(() => values), runtime, chart);

        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            Dispatcher previousDispatcher = Livet.DispatcherHelper.UIDispatcher;
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Density });
            PlaybackPanelViewModel panel = CreateViewerPanel(player, settings, ChartTestValues.Empty() with { Path = path });
            var view = new PlaybackPanelView { DataContext = panel };
            var window = new Window { Content = view, Width = 760, Height = 540, ShowInTaskbar = false };
            Task<Task>? closing = null;
            try
            {
                Livet.DispatcherHelper.UIDispatcher = Dispatcher.CurrentDispatcher;
                scope.ShowAndWaitForContentRendered(window);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(panel.StartAtIndex(0), "viewer-pending-start");
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(Task.WhenAll(entered.Task, bgaEntered.Task), "viewer-pending-prepare");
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
                    AssertCancelled();
                    TestUiDispatcherHost.AwaitTaskOnDispatcher(player.CloseAudioAsync(), "viewer-pending-audio-closed");
                }
                else
                {
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(view.RequestStopPlayback(), "viewer-pending-stop");
                    AssertCancelled();
                    Assert.IsFalse(panel.HasNowPlayingChart);
                    var slider = (Slider)view.FindName("sliderPlayer");
                    AwaitViewerObservation(window, () => !slider.IsVisible && !slider.IsEnabled && !density.IsVisible,
                        "viewer-pending-stop-hides-seek");
                    panel.BeginShutdown();
                }

                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);

                // 一方だけ実際に終え、回収されていない側だけが終了を止める状態にします。
                (waitForBga ? release : releaseBga).TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(preparation.First, "viewer-shutdown-one-preparation-ended");
                Assert.AreEqual(waitForBga, preparation.First.Result.ChartReady);
                Assert.IsFalse(preparation.Work.IsCompleted);

                // 音声解放を済ませ、workerからの呼出しの復帰と終了Taskの終端を別に観測します。
                closing = Task.Factory.StartNew(panel.CloseForShutdown, CancellationToken.None,
                    TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing, "viewer-shutdown-returned-task");
                Assert.IsFalse(closing.Result.IsCompleted, "表示準備の実終端まで終了を完了しません。");
                (waitForBga ? releaseBga : release).TrySetResult();
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(closing.Unwrap(), "viewer-shutdown-joined-preparation");
                Assert.IsTrue(preparation.Work.IsCompletedSuccessfully);
                Assert.IsNull(preparation.Work.Result);
                TestUiDispatcherHost.ProcessQueuedPresentation();
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);

                void AssertCancelled()
                {
                    Assert.IsTrue(entered.Task.Result.IsCancellationRequested);
                    Assert.IsTrue(bgaEntered.Task.Result.IsCancellationRequested);
                }
            }
            finally
            {
                release.TrySetResult();
                releaseBga.TrySetResult();
                ClosePanel(panel, view, previousDispatcher, closing?.Unwrap());
            }
        });
    }

    /// <summary>画像面は大型題名を、内蔵譜面と外部プレイヤーは操作帯に現在曲の題名・字幕・作者を表示します。外部へ移ると旧索引と内蔵用シークを消し、保存した表示要求を保ちます。</summary>
    /// <remarks>外部プロセスの受付は記録用の窓口で制御し、実パネルで外部ホストの表示と内蔵用操作の失効を確認します。</remarks>
    [TestMethod]
    public void ViewerReleasesInternalDisplayWhenTheExternalPlayerTakesOver()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = AudioContractFixture.WritePlaybackChart(workspace.RootDirectory, "external-switch.bms", 120, 0);
        Settings values = TestSettingsFactory.CreateIsolatedSettings();
        PlaybackChart chart = CreateChart(path, "external-switch", _ => ChartDisplay(PlaybackLaneMode.Beat7));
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
            var settings = new InMemoryPlaybackSettingsStore { SinglePlay = true, PlayerPanelState = PlayerPanelState.TITLE_LARGE };
            settings.CommitViewerPreferences(PlaybackViewerPreferences.Default with { SeekDisplay = PlaybackViewerSeekDisplay.Density });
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

                var bandTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle2");
                var largeTitle = (TextBlock)view.FindName("gridBMSPlayerControlsTitle");
                var subtitle = (TextBlock)view.FindName("gridBMSPlayerControlsSubtitle");
                var artist = (TextBlock)view.FindName("gridBMSPlayerControlsArtist");
                var face = (Button)view.FindName("buttonBMSPlayerControlsRotatePanelState");
                void AssertTitleInBand()
                {
                    Assert.IsTrue(bandTitle.IsVisible);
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
                Assert.AreEqual(PlayerPanelState.TITLE_LARGE, panel.PlayerPanelState);
                Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, panel.PlayerPanelExpandedView);
                Assert.AreEqual(PlayerPanelSurface.PlayerSurface, view.EffectivePlayerPanelState);
                Assert.AreEqual(PlaybackViewerSeekDisplay.Density, panel.ViewerPreferences.SeekDisplay);
                Assert.IsNull(panel.ViewerPlayback);
                Assert.IsFalse(host.IsVisible || density.IsVisible);
                Assert.IsNull(surface.Data);
                Assert.IsNull(density.Data);
                var slider = (Slider)view.FindName("sliderPlayer");
                Assert.IsFalse(slider.IsVisible || slider.IsEnabled);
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

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static bool PressKey(TextBox input, Key key)
    {
        var source = PresentationSource.FromVisual(input);
        Assert.IsNotNull(source, "表示済みポップアップの入力コントロールを使う。");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(args);
        return args.Handled;
    }

    private static void SetSeekPosition(Slider slider, PlaybackViewerPlayback playback, double seconds)
    {
        Assert.IsTrue(slider.IsVisible && slider.IsEnabled);
        slider.SetCurrentValue(Slider.ValueProperty, seconds);
        Assert.AreEqual(seconds, playback.CurrentTime.TotalSeconds, 0.0001);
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
            try
            {
                TestUiDispatcherHost.AwaitTaskOnDispatcher(view.CloseNativeViewerAsync(), "viewer-native-shutdown");
            }
            finally
            {
                try { view.DisposePlayerHost(); }
                finally { Livet.DispatcherHelper.UIDispatcher = previousDispatcher; }
            }
        }
    }

    private static PlaybackChart CreateChart(string path, string name, Func<CancellationToken, PlaybackDisplayData> display,
        string modeHint = "beat-7k", Func<CancellationToken, PlaybackBgaTimeline>? createBgaTimeline = null)
    {
        Fraction bpm = new(120, 1);
        return new PlaybackChart(path, name, name, "", "", "", "", bpm, bpm, bpm, 100, modeHint,
            PlaybackTime.FromTimeSpan(TimeSpan.FromSeconds(2)), [], [], [], [],
            createDisplayData: display, createBgaTimeline: createBgaTimeline);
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

    private sealed class ViewerPanelPlayer(IPlayerSettingsGateway settings, IAudioPlaybackRuntime runtime, Func<string, BMSAutoPlayer> createPlayer)
        : InternalBMSAutoPlayerSoundOnly(settings, runtime, autoPlayerFactory: createPlayer), INextSongPreloadPlayer
    {
        // 音声出力を置換したケースの先読みでは、実デバイスの音声セッションを取得しません。
        Task INextSongPreloadPlayer.PrepareNextAsync(NextSongPreloadInput input, Action<Exception> onFailure) => Task.CompletedTask;
    }

    private sealed class ViewerClockPlayer(PlaybackChart chart, Func<long>? getTimestamp = null, TimeSpan? musicDuration = null)
        : BMSAutoPlayer(chart, new BassMixerSourceNativeBoundary(), getTimestamp)
    {
        public override void LoadResources() => MusicDuration = musicDuration ?? TimeSpan.FromSeconds(40);

        protected override void OnPlaybackStarting()
        {
        }
    }
}
