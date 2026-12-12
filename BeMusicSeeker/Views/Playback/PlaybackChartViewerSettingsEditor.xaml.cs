#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>配置表示欄の選択欄に並べる、元鍵番号の配置の一項目です。</summary>
/// <param name="Keys">左から順の元鍵番号です。</param>
/// <param name="IsColored">鍵番号で色分けして表示するかです。</param>
public sealed record PlaybackKeyChoice(IReadOnlyList<int> Keys, bool IsColored)
{
    /// <summary>表示・保存と同じ書式の数列を返します。</summary>
    /// <remarks>選択欄は、項目の自動化名とキー入力による項目の検索にこの文字列を使います。</remarks>
    public override string ToString() => PlaybackChartViewerSideSettings.FormatSequence([.. Keys]);
}

/// <summary>再生設定のポップアップで、内蔵プレイヤーの表示設定を一項目ずつ確定します。</summary>
public partial class PlaybackChartViewerSettingsEditor : UserControl
{
    private static readonly PlaybackChartViewerArrangement[] ArrangementChoices =
    [
        PlaybackChartViewerArrangement.Normal, PlaybackChartViewerArrangement.Mirror, PlaybackChartViewerArrangement.Random,
        PlaybackChartViewerArrangement.RotationalRandom, PlaybackChartViewerArrangement.Random2356,
        PlaybackChartViewerArrangement.Split1P, PlaybackChartViewerArrangement.Split2P, PlaybackChartViewerArrangement.Numeric,
    ];

    private readonly List<Action<PlaybackViewerPreferences>> updateFields = [];
    private readonly List<Action> updateSides = [];
    private bool updating;
    private PlaybackViewerPlayback? playback;
    private PlaybackChartViewerPlacement? placement;

    /// <summary>数値の入力と確定、即時に確定する選択肢を接続します。</summary>
    public PlaybackChartViewerSettingsEditor()
    {
        InitializeComponent();
        AddNumber(KeyWidth, chart => chart.KeyWidth, (chart, value) => chart with { KeyWidth = value });
        AddNumber(BlackKeyWidth, chart => chart.BlackKeyWidth, (chart, value) => chart with { BlackKeyWidth = value });
        AddNumber(ScratchWidth, chart => chart.ScratchWidth, (chart, value) => chart with { ScratchWidth = value });
        AddNumber(NoteWidthPercent, chart => chart.NoteWidthPercent, (chart, value) => chart with { NoteWidthPercent = value });
        AddNumber(NoteThickness, chart => chart.NoteThickness, (chart, value) => chart with { NoteThickness = value });
        AddNumber(LaneLineThickness, chart => chart.LaneLineThickness, (chart, value) => chart with { LaneLineThickness = value });
        AddNumber(LaneBackgroundIntensity, chart => chart.LaneBackgroundIntensity, (chart, value) => chart with { LaneBackgroundIntensity = value });
        AddNumber(LaneLineIntensity, chart => chart.LaneLineIntensity, (chart, value) => chart with { LaneLineIntensity = value });
        AddNumber(BeatDoubleGap, chart => chart.BeatDoubleGap, (chart, value) => chart with { BeatDoubleGap = value });
        AddNumber(BombDiameter, chart => chart.BombDiameter, (chart, value) => chart with { BombDiameter = value });
        AddNumber(KeyBeamLength, chart => chart.KeyBeamLength, (chart, value) => chart with { KeyBeamLength = value });
        AddNumber(JudgmentOffsetY, chart => chart.JudgmentOffsetY, (chart, value) => chart with { JudgmentOffsetY = value });
        AddNumber(JudgmentScalePercent, chart => chart.JudgmentScalePercent, (chart, value) => chart with { JudgmentScalePercent = value });
        AddNumber(MeasureLineThickness, chart => chart.MeasureLineThickness, (chart, value) => chart with { MeasureLineThickness = value });
        AddNumber(EventLineThickness, chart => chart.EventLineThickness, (chart, value) => chart with { EventLineThickness = value });
        AddNumber(JudgmentLineThickness, chart => chart.JudgmentLineThickness, (chart, value) => chart with { JudgmentLineThickness = value });
        AddNumber(ViewHeight, chart => chart.ViewHeight, (chart, value) => chart with { ViewHeight = value });
        AddNumber(JudgmentPercent, chart => chart.JudgmentPercent, (chart, value) => chart with { JudgmentPercent = value });
        AddNumber(GameTravelMilliseconds, chart => chart.GameTravelMilliseconds, (chart, value) => chart with { GameTravelMilliseconds = value });
        AddGreenNumber();
        AddNumber(TimePixelsPerSecond, chart => chart.TimePixelsPerSecond, (chart, value) => chart with { TimePixelsPerSecond = value });
        AddNumber(BeatPixelsPerBeat, chart => chart.BeatPixelsPerBeat, (chart, value) => chart with { BeatPixelsPerBeat = value });
        AddPreferenceNumber(OuterBackgroundTransparency, preferences => preferences.OuterBackgroundTransparency,
            (preferences, value) => preferences with { OuterBackgroundTransparency = value });
        AddToggle(viewerShowSpeedLines, preferences => preferences.ShowSpeedLines, (preferences, value) => preferences with { ShowSpeedLines = value });
        AddToggle(viewerShowBga, preferences => preferences.ShowBga, (preferences, value) => preferences with { ShowBga = value });
        AddChartToggle(ShowMeasureNumbers, chart => chart.ShowMeasureNumbers, (chart, value) => chart with { ShowMeasureNumbers = value });
        AddChartToggle(ShowBpm, chart => chart.ShowBpm, (chart, value) => chart with { ShowBpm = value });
        AddChartToggle(ShowScroll, chart => chart.ShowScroll, (chart, value) => chart with { ShowScroll = value });
        AddChartToggle(ShowStop, chart => chart.ShowStop, (chart, value) => chart with { ShowStop = value });
        AddChartToggle(ShowInvisible, chart => chart.ShowInvisible, (chart, value) => chart with { ShowInvisible = value });
        AddChartToggle(FlipDouble, chart => chart.FlipDouble, (chart, value) => chart with { FlipDouble = value });
        AddChartToggle(HighlightHeldLong, chart => chart.HighlightHeldLong, (chart, value) => chart with { HighlightHeldLong = value });
        AddChartToggle(ShowHitExplosion, chart => chart.ShowHitExplosion, (chart, value) => chart with { ShowHitExplosion = value });
        AddChartToggle(ShowKeyBeam, chart => chart.ShowKeyBeam, (chart, value) => chart with { ShowKeyBeam = value });
        AddChartToggle(ShowJudgmentText, chart => chart.ShowJudgmentText, (chart, value) => chart with { ShowJudgmentText = value });
        AddChartToggle(ShowHitGlow, chart => chart.ShowHitGlow, (chart, value) => chart with { ShowHitGlow = value });

        AddChoice(ViewerMode, [PlaybackChartViewerMode.Game, PlaybackChartViewerMode.Time, PlaybackChartViewerMode.Beat],
            preferences => preferences.Chart.Mode, (preferences, value) => preferences with { Chart = preferences.Chart with { Mode = value } });
        AddChoice(SeekDisplay, [PlaybackViewerSeekDisplay.Standard, PlaybackViewerSeekDisplay.Density],
            preferences => preferences.SeekDisplay, (preferences, value) => preferences with { SeekDisplay = value });
        AddChoice(BgaAspectRatio, [PlaybackViewerBgaAspect.Square, PlaybackViewerBgaAspect.Widescreen],
            preferences => preferences.BgaAspect, (preferences, value) => preferences with { BgaAspect = value });
        AddChoice(BgaPosition, [PlaybackViewerBgaPosition.Right, PlaybackViewerBgaPosition.Left],
            preferences => preferences.BgaPosition, (preferences, value) => preferences with { BgaPosition = value });
        AddChoice(ReferenceBpm,
            [PlaybackChartViewerReferenceBpm.Main, PlaybackChartViewerReferenceBpm.Start, PlaybackChartViewerReferenceBpm.Maximum,
                PlaybackChartViewerReferenceBpm.Minimum, PlaybackChartViewerReferenceBpm.Off],
            preferences => preferences.Chart.ReferenceBpm, (preferences, value) => preferences with { Chart = preferences.Chart with { ReferenceBpm = value } });
        AddChoice(Playside, [PlaybackChartViewerPlayside.P1, PlaybackChartViewerPlayside.P2],
            preferences => preferences.Chart.Playside, (preferences, value) => preferences with { Chart = preferences.Chart with { Playside = value } });
        AddChoice(NoteSkin,
            [PlaybackChartViewerNoteSkin.Default, PlaybackChartViewerNoteSkin.Simple, PlaybackChartViewerNoteSkin.Pastel, PlaybackChartViewerNoteSkin.Light],
            preferences => preferences.Chart.NoteSkin, (preferences, value) => preferences with { Chart = preferences.Chart with { NoteSkin = value } });
        AddChoice(PmsNoteSkin,
            [PlaybackChartViewerPmsNoteSkin.Default, PlaybackChartViewerPmsNoteSkin.Simple, PlaybackChartViewerPmsNoteSkin.BeatDefault,
                PlaybackChartViewerPmsNoteSkin.BeatSimple, PlaybackChartViewerPmsNoteSkin.BeatPastel, PlaybackChartViewerPmsNoteSkin.BeatLight],
            preferences => preferences.Chart.PmsNoteSkin, (preferences, value) => preferences with { Chart = preferences.Chart with { PmsNoteSkin = value } });
        AddChoice(HitExplosionSkin, [PlaybackChartViewerHitExplosionSkin.Standard, PlaybackChartViewerHitExplosionSkin.Ninth],
            preferences => preferences.Chart.HitExplosionSkin, (preferences, value) => preferences with { Chart = preferences.Chart with { HitExplosionSkin = value } });
        AddChoice(HeldLongExplosionSkin, [PlaybackChartViewerHeldLongExplosionSkin.None, PlaybackChartViewerHeldLongExplosionSkin.SmogStar],
            preferences => preferences.Chart.HeldLongExplosionSkin, (preferences, value) => preferences with { Chart = preferences.Chart with { HeldLongExplosionSkin = value } });
        AddChoice(JudgmentSkin,
            [PlaybackChartViewerJudgmentSkin.Standard, PlaybackChartViewerJudgmentSkin.Default, PlaybackChartViewerJudgmentSkin.DefaultStatic,
                PlaybackChartViewerJudgmentSkin.Tricolor, PlaybackChartViewerJudgmentSkin.TricolorStatic],
            preferences => preferences.Chart.JudgmentSkin, (preferences, value) => preferences with { Chart = preferences.Chart with { JudgmentSkin = value } });
        BmsTimingMode.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || BmsTimingMode.SelectedIndex < 0
                || !ReferenceEquals(args.OriginalSource, BmsTimingMode))
            {
                return;
            }

            panel.CommitViewerBmsTimingMode(BmsTimingMode.SelectedIndex == 1 ? BmsPlaybackTimingMode.Lr2 : BmsPlaybackTimingMode.Standard);
            RefreshFields();
        };
        AddArrangement(LeftArrangement, isRight: false);
        AddArrangement(RightArrangement, isRight: true);
        AddSide(isRight: false, LeftArrangementCell, LeftReroll, LeftSequence, LeftKeys, LeftRotation, LeftSplit, LeftSplitFirst, LeftSplitSecond);
        AddSide(isRight: true, RightArrangementCell, RightReroll, RightSequence, RightKeys, RightRotation, RightSplit, RightSplitFirst, RightSplitSecond);
        DataContextChanged += (_, _) => RefreshFields();
    }

    /// <summary>スキン欄の一行分の高さです。外側のメニューが、スキン欄の高さを行数で決めるために使います。</summary>
    internal double SkinRowPitch
    {
        get
        {
            if (SkinSettingsItems.Children.Count == 0 || SkinSettingsItems.Children[0] is not FrameworkElement first) { return 0; }
            // DesiredSizeは行の余白を含む、実際の行ピッチです。
            return first.DesiredSize.Height;
        }
    }

    /// <summary>画面が採用した再生と、その描画にも使う確定済みの鍵配置を受け取ります。</summary>
    internal void SetPlayback(PlaybackViewerPlayback? current, PlaybackChartViewerPlacement? currentPlacement)
    {
        if (ReferenceEquals(playback, current) && ReferenceEquals(placement, currentPlacement)) { return; }
        playback = current;
        placement = currentPlacement;
        RefreshFields();
    }

    private void AddArrangement(ComboBox combo, bool isRight)
    {
        updateFields.Add(preferences =>
            combo.SelectedIndex = Array.IndexOf(ArrangementChoices, (isRight ? preferences.Chart.Right : preferences.Chart.Left).Arrangement));
        combo.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || combo.SelectedIndex < 0 || !ReferenceEquals(args.OriginalSource, combo))
            {
                return;
            }

            panel.CommitViewerArrangement(playback, isRight, ArrangementChoices[combo.SelectedIndex]);
            RefreshFields();
        };
    }

    private void AddSide(bool isRight, FrameworkElement cell, Button reroll, TextBox sequence, PlaybackKeyArrangementView keys,
        ComboBox rotation, StackPanel split, ComboBox first, ComboBox second)
    {
        var display = PlaybackChartViewerArrangementDisplay.Create(null, PlaybackChartViewerSettings.Default, isRight);
        updateSides.Add(() =>
        {
            if (DataContext is not PlaybackPanelViewModel panel) { return; }
            display = PlaybackChartViewerArrangementDisplay.Create(placement, panel.ViewerPreferences.Chart, isRight);
            PlaybackChartViewerArrangementContent content = display.Content;
            reroll.IsEnabled = display.CanReroll;
            sequence.Visibility = content == PlaybackChartViewerArrangementContent.Numeric ? Visibility.Visible : Visibility.Collapsed;
            keys.Visibility = content == PlaybackChartViewerArrangementContent.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
            rotation.Visibility = content == PlaybackChartViewerArrangementContent.Rotation ? Visibility.Visible : Visibility.Collapsed;
            split.Visibility = content == PlaybackChartViewerArrangementContent.Split ? Visibility.Visible : Visibility.Collapsed;
            sequence.Text = display.Sequence;
            keys.IsColored = display.IsColored;
            keys.Keys = display.Keys;
            SetChoices(rotation, display.RotationChoices, display.IsColored);
            rotation.IsEnabled = display.CanSelect;
            rotation.SelectedIndex = display.RotationIndex;
            SetChoices(first, display.FirstSplitChoices, display.IsColored);
            SetChoices(second, display.SecondSplitChoices, display.IsColored);
            first.IsEnabled = second.IsEnabled = display.CanSelect;
            first.SelectedIndex = display.FirstSplitIndex;
            second.SelectedIndex = display.SecondSplitIndex;
            string black = Properties.Resources.Playback_viewer_split_black;
            string white = Properties.Resources.Playback_viewer_split_white;
            AutomationProperties.SetName(first, display.FirstSplitIsBlack ? black : white);
            AutomationProperties.SetName(second, display.FirstSplitIsBlack ? white : black);
        });

        void CommitSequence()
        {
            if (updating || sequence.Visibility != Visibility.Visible || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            panel.CommitViewerSequence(playback, isRight, sequence.Text);
            updating = true;
            sequence.Text = PlaybackChartViewerArrangementDisplay.Create(placement, panel.ViewerPreferences.Chart, isRight).Sequence;
            updating = false;
        }

        sequence.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                CommitSequence();
            }
        };
        sequence.LostFocus += (_, _) => CommitSequence();
        sequence.LostKeyboardFocus += (_, _) => CommitSequence();
        reroll.Click += (_, _) =>
        {
            if (!updating && reroll.IsEnabled && playback is { } current && DataContext is PlaybackPanelViewModel panel)
            {
                panel.RerollViewerArrangement(current, isRight);
            }
        };
        rotation.SelectionChanged += (_, args) =>
        {
            if (updating || !ReferenceEquals(args.OriginalSource, rotation) || rotation.SelectedIndex < 0 || rotation.SelectedIndex >= display.RotationChoices.Count
                || playback is not { } current || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            panel.SelectViewerArrangement(current, isRight, display.RotationChoices[rotation.SelectedIndex]);
        };
        first.SelectionChanged += (_, args) => SelectSplit(args, first, firstSelect: true);
        second.SelectionChanged += (_, args) => SelectSplit(args, second, firstSelect: false);

        void SelectSplit(SelectionChangedEventArgs args, ComboBox choice, bool firstSelect)
        {
            IReadOnlyList<int[]> choices = firstSelect ? display.FirstSplitChoices : display.SecondSplitChoices;
            if (updating || !ReferenceEquals(args.OriginalSource, choice) || choice.SelectedIndex < 0 || choice.SelectedIndex >= choices.Count
                || playback is not { } current || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            int[] keys7 = display.WithSplitChoice(current.Placement.SourceKeys(isRight), firstSelect, choices[choice.SelectedIndex]);
            panel.SelectViewerArrangement(current, isRight, keys7);
        }
    }

    // 選択欄の項目は、鍵数と色分けが同じなら作り直さず、選択だけを更新する。
    private static void SetChoices(ComboBox combo, IReadOnlyList<int[]> choices, bool colored)
    {
        string signature = choices.Count == 0 ? "" : $"{choices.Count}:{colored}:{string.Join(',', choices[0])}:{string.Join(',', choices[^1])}";
        if ((combo.Tag as string ?? "") == signature) { return; }
        combo.Tag = signature;
        combo.ItemsSource = choices.Select(keys => new PlaybackKeyChoice(keys, colored)).ToList();
    }

    private void AddChoice<T>(ComboBox combo, T[] values, Func<PlaybackViewerPreferences, T> read,
        Func<PlaybackViewerPreferences, T, PlaybackViewerPreferences> edit) where T : struct, Enum
    {
        updateFields.Add(preferences => combo.SelectedIndex = Array.IndexOf(values, read(preferences)));
        combo.SelectionChanged += (_, args) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || combo.SelectedIndex < 0 || !ReferenceEquals(args.OriginalSource, combo))
            {
                return;
            }

            panel.CommitViewerPreferences(edit(panel.ViewerPreferences, values[combo.SelectedIndex]));
            RefreshFields();
        };
    }

    // 緑数字は保存せず、保存したミリ秒から表示する。確定した整数だけをミリ秒へ換算して保存する。
    private void AddGreenNumber()
    {
        TextBox input = GreenNumber.TextEditor;
        // 見える見出しを持たないため、フォーカスを受ける入力欄そのものに、表示言語へ追随する名前を付ける。
        input.SetBinding(AutomationProperties.NameProperty, new Binding($"{nameof(ResourceService.Resources)}.{nameof(Properties.Resources.Playback_viewer_green_number)}")
        {
            Source = ResourceService.Current,
            Mode = BindingMode.OneWay,
        });
        string shown = "";
        updateFields.Add(preferences =>
        {
            shown = PlaybackChartViewerGreenNumber.FromMilliseconds(preferences.Chart.GameTravelMilliseconds).ToString(CultureInfo.CurrentCulture);
            input.Text = shown;
        });

        bool TryReadGreen(out int value) => int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);

        void CommitGreen()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            // 表示から変えていない確定では、保存したミリ秒を換算し直さない。
            if (input.Text != shown && TryReadGreen(out int green)
                && PlaybackChartViewerGreenNumber.TryToMilliseconds(green, out double milliseconds))
            {
                PlaybackViewerPreferences preferences = panel.ViewerPreferences;
                panel.CommitViewerPreferences(preferences with { Chart = preferences.Chart with { GameTravelMilliseconds = milliseconds } });
            }

            ApplyFields(panel.ViewerPreferences);
        }

        GreenNumber.StepRequested += direction =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || !TryReadGreen(out int green)) { return; }
            if (PlaybackChartViewerGreenNumber.TryToMilliseconds(green + direction, out double milliseconds))
            {
                PlaybackViewerPreferences preferences = panel.ViewerPreferences;
                panel.CommitViewerPreferences(preferences with { Chart = preferences.Chart with { GameTravelMilliseconds = milliseconds } });
            }

            ApplyFields(panel.ViewerPreferences);
        };
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                CommitGreen();
            }
        };
        input.LostFocus += (_, _) => CommitGreen();
        input.LostKeyboardFocus += (_, _) => CommitGreen();
    }

    private void AddNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackChartViewerSettings, double> read,
        Func<PlaybackChartViewerSettings, double, PlaybackChartViewerSettings> edit)
        => AddPreferenceNumber(numberInput, preferences => read(preferences.Chart),
            (preferences, value) => preferences with { Chart = edit(preferences.Chart, value) });

    private void AddPreferenceNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackViewerPreferences, double> read,
        Func<PlaybackViewerPreferences, double, PlaybackViewerPreferences> edit)
    {
        TextBox input = numberInput.TextEditor;
        updateFields.Add(preferences => input.Text = read(preferences).ToString(CultureInfo.CurrentCulture));
        bool TryReadNumber(out double value) =>
            double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

        void CommitNumber()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            if (TryReadNumber(out double value))
            {
                panel.CommitViewerPreferences(edit(preferences, value));
            }
            // 同じ設定を別の形で見せる欄（ミリ秒と緑数字）も、直ちに保存値へ追随させる。
            ApplyFields(panel.ViewerPreferences);
        }

        numberInput.StepRequested += direction =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || !TryReadNumber(out double value))
            {
                return;
            }

            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            PlaybackViewerPreferences entered = edit(preferences, value);
            PlaybackViewerPreferences candidate = edit(preferences, value + direction);
            if (entered != entered.Normalize() || candidate != candidate.Normalize())
            {
                return;
            }

            panel.CommitViewerPreferences(candidate);
            ApplyFields(panel.ViewerPreferences);
        };
        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                CommitNumber();
            }
        };
        input.LostFocus += (_, _) => CommitNumber();
        input.LostKeyboardFocus += (_, _) => CommitNumber();
    }

    private void AddChartToggle(CheckBox input, Func<PlaybackChartViewerSettings, bool> read,
        Func<PlaybackChartViewerSettings, bool, PlaybackChartViewerSettings> edit)
    {
        AddToggle(input, preferences => read(preferences.Chart),
            (preferences, value) => preferences with { Chart = edit(preferences.Chart, value) });
    }

    private void AddToggle(CheckBox input, Func<PlaybackViewerPreferences, bool> read,
        Func<PlaybackViewerPreferences, bool, PlaybackViewerPreferences> edit)
    {
        updateFields.Add(preferences => input.IsChecked = read(preferences));
        RoutedEventHandler commit = (_, _) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || input.IsChecked is not bool isChecked) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            panel.CommitViewerPreferences(edit(preferences, isChecked));
            updating = true;
            input.IsChecked = read(panel.ViewerPreferences);
            updating = false;
        };
        input.Checked += commit;
        input.Unchecked += commit;
    }

    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PlaybackPanelViewModel panel) { return; }
        panel.CommitViewerPreferences(PlaybackViewerPreferences.Default);
        RefreshFields();
    }

    private void ApplyFields(PlaybackViewerPreferences preferences)
    {
        bool wasUpdating = updating;
        updating = true;
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        updating = wasUpdating;
    }

    private void RefreshFields()
    {
        if (DataContext is not PlaybackPanelViewModel panel) { return; }
        updating = true;
        PlaybackViewerPreferences preferences = panel.ViewerPreferences;
        BmsTimingMode.SelectedIndex = panel.ViewerBmsTimingMode == BmsPlaybackTimingMode.Lr2 ? 1 : 0;
        ArrangementSides.Columns = placement?.Mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48 ? 1 : 2;
        bool isDouble = PlaybackChartViewerPlacement.IsDouble(placement?.Mode ?? PlaybackLaneMode.Unsupported);
        FlipDouble.Visibility = isDouble ? Visibility.Visible : Visibility.Hidden;
        PlaysideCell.Visibility = isDouble ? Visibility.Hidden : Visibility.Visible;
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        foreach (Action update in updateSides)
        {
            update();
        }
        updating = false;
    }
}
