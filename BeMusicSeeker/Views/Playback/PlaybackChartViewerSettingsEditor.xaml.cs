#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Ribbit.BMS;

namespace BeMusicSeeker.Views;

/// <summary>再生設定のポップアップで、内蔵プレイヤーの表示設定を一項目ずつ確定します。</summary>
public partial class PlaybackChartViewerSettingsEditor : UserControl
{
    // 表示順は保存済みの列挙値の順と異なります。
    private static readonly PlaybackChartViewerNoteSkin[] BeatNoteChoices =
        [PlaybackChartViewerNoteSkin.Default, PlaybackChartViewerNoteSkin.Simple, PlaybackChartViewerNoteSkin.Pastel, PlaybackChartViewerNoteSkin.Light];
    private readonly List<Action<PlaybackViewerPreferences>> updateFields = [];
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
        AddNumber(TimePixelsPerSecond, chart => chart.TimePixelsPerSecond, (chart, value) => chart with { TimePixelsPerSecond = value });
        AddNumber(BeatPixelsPerBeat, chart => chart.BeatPixelsPerBeat, (chart, value) => chart with { BeatPixelsPerBeat = value });
        AddPreferenceNumber(OuterBackgroundTransparency, preferences => preferences.OuterBackgroundTransparency,
            (preferences, value) => preferences with { OuterBackgroundTransparency = value });
        AddToggle(viewerShowSpeedLines, preferences => preferences.ShowSpeedLines, (preferences, value) => preferences with { ShowSpeedLines = value });
        AddToggle(viewerSwapBga, preferences => preferences.SwapBga, (preferences, value) => preferences with { SwapBga = value });
        AddToggle(viewerShowBga, preferences => preferences.ShowBga, (preferences, value) => preferences with { ShowBga = value });
        AddChartToggle(ShowMeasureNumbers, chart => chart.ShowMeasureNumbers, (chart, value) => chart with { ShowMeasureNumbers = value });
        AddChartToggle(ShowBpm, chart => chart.ShowBpm, (chart, value) => chart with { ShowBpm = value });
        AddChartToggle(ShowScroll, chart => chart.ShowScroll, (chart, value) => chart with { ShowScroll = value });
        AddChartToggle(ShowStop, chart => chart.ShowStop, (chart, value) => chart with { ShowStop = value });
        AddChartToggle(ShowInvisible, chart => chart.ShowInvisible, (chart, value) => chart with { ShowInvisible = value });
        AddChartToggle(ScratchOnRight, chart => chart.ScratchOnRight, (chart, value) => chart with { ScratchOnRight = value });
        AddChartToggle(FlipDouble, chart => chart.FlipDouble, (chart, value) => chart with { FlipDouble = value });
        AddChartToggle(HighlightHeldLong, chart => chart.HighlightHeldLong, (chart, value) => chart with { HighlightHeldLong = value });
        AddChartToggle(ShowHitExplosion, chart => chart.ShowHitExplosion, (chart, value) => chart with { ShowHitExplosion = value });
        AddChartToggle(ShowKeyBeam, chart => chart.ShowKeyBeam, (chart, value) => chart with { ShowKeyBeam = value });
        AddChartToggle(ShowJudgmentText, chart => chart.ShowJudgmentText, (chart, value) => chart with { ShowJudgmentText = value });
        AddChartToggle(ShowHitGlow, chart => chart.ShowHitGlow, (chart, value) => chart with { ShowHitGlow = value });
        AddSequence(LeftSequenceRow, LeftSequence, LeftReroll, isRight: false);
        AddSequence(RightSequenceRow, RightSequence, RightReroll, isRight: true);
        DataContextChanged += (_, _) => RefreshFields();
    }

    /// <summary>画面が採用した再生と、その描画にも使う確定済みの鍵配置を受け取ります。</summary>
    internal void SetPlayback(PlaybackViewerPlayback? current, PlaybackChartViewerPlacement? currentPlacement)
    {
        if (ReferenceEquals(playback, current) && ReferenceEquals(placement, currentPlacement)) { return; }
        playback = current;
        placement = currentPlacement;
        RefreshFields();
    }

    private void AddSequence(FrameworkElement row, TextBox input, Button reroll, bool isRight)
    {
        void UpdateSequence(PlaybackViewerPreferences preferences)
        {
            PlaybackChartViewerSideSettings side = isRight ? preferences.Chart.Right : preferences.Chart.Left;
            bool numeric = side.Arrangement == PlaybackChartViewerArrangement.Numeric;
            string text = numeric || side.UsesRandomArrangement ? placement?.Sequence(isRight) ?? "" : "";
            row.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            input.IsReadOnly = !numeric;
            input.Text = text;
            reroll.IsEnabled = side.UsesRandomArrangement && text.Length > 0;
            reroll.Visibility = reroll.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        }
        updateFields.Add(UpdateSequence);

        void CommitSequence()
        {
            if (updating || input.IsReadOnly || playback is not { } current || DataContext is not PlaybackPanelViewModel panel)
            {
                return;
            }

            panel.CommitViewerSequence(current, isRight, input.Text);
            UpdateSequence(panel.ViewerPreferences);
        }

        input.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && !input.IsReadOnly)
            {
                args.Handled = true;
                CommitSequence();
            }
        };
        input.LostFocus += (_, _) => CommitSequence();
        input.LostKeyboardFocus += (_, _) => CommitSequence();
        reroll.Click += (_, _) =>
        {
            if (!updating && reroll.IsEnabled && playback is { } current && DataContext is PlaybackPanelViewModel panel)
            {
                panel.RerollViewerArrangement(current, isRight);
            }
        };
    }

    private void AddNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackChartViewerSettings, double> read,
        Func<PlaybackChartViewerSettings, double, PlaybackChartViewerSettings> edit)
        => AddPreferenceNumber(numberInput, preferences => read(preferences.Chart),
            (preferences, value) => preferences with { Chart = edit(preferences.Chart, value) });

    private void AddPreferenceNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackViewerPreferences, double> read,
        Func<PlaybackViewerPreferences, double, PlaybackViewerPreferences> edit)
    {
        TextBox input = numberInput.TextEditor;
        void UpdateText(PlaybackViewerPreferences preferences) => input.Text = read(preferences).ToString(CultureInfo.CurrentCulture);
        updateFields.Add(UpdateText);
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
            UpdateText(panel.ViewerPreferences);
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
            UpdateText(panel.ViewerPreferences);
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

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || DataContext is not PlaybackPanelViewModel panel || sender is not ComboBox { SelectedIndex: >= 0 } choice
            || !ReferenceEquals(e.OriginalSource, choice))
        {
            return;
        }
        int selected = choice.SelectedIndex;
        if (ReferenceEquals(choice, BmsTimingMode))
        {
            panel.CommitViewerBmsTimingMode(selected == 1 ? BmsPlaybackTimingMode.Lr2 : BmsPlaybackTimingMode.Standard);
        }
        else if (ReferenceEquals(choice, LeftArrangement) || ReferenceEquals(choice, RightArrangement))
        {
            panel.CommitViewerArrangement(playback, ReferenceEquals(choice, RightArrangement), (PlaybackChartViewerArrangement)selected);
        }
        else
        {
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            PlaybackChartViewerSettings chart = preferences.Chart;
            PlaybackViewerPreferences candidate = choice.Name switch
            {
                nameof(SeekDisplay) => preferences with { UseDensity = selected == 1 },
                nameof(BgaAspectRatio) => preferences with { WidescreenBga = selected == 1 },
                nameof(ViewerMode) => preferences with { Chart = chart with { Mode = (PlaybackChartViewerMode)selected } },
                nameof(ReferenceBpm) => preferences with { Chart = chart with { ReferenceBpm = (PlaybackChartViewerReferenceBpm)selected } },
                nameof(NoteSkin) => preferences with { Chart = chart with { NoteSkin = BeatNoteChoices[selected] } },
                nameof(PmsNoteSkin) => preferences with { Chart = chart with { PmsNoteSkin = (PlaybackChartViewerPmsNoteSkin)selected } },
                nameof(HitExplosionSkin) => preferences with { Chart = chart with { HitExplosionSkin = (PlaybackChartViewerHitExplosionSkin)selected } },
                nameof(HeldLongExplosionSkin) => preferences with { Chart = chart with { HeldLongExplosionSkin = (PlaybackChartViewerHeldLongExplosionSkin)selected } },
                nameof(JudgmentSkin) => preferences with { Chart = chart with { JudgmentSkin = (PlaybackChartViewerJudgmentSkin)selected } },
                _ => preferences,
            };
            panel.CommitViewerPreferences(candidate);
        }
        RefreshFields();
    }

    private void ResetClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is not PlaybackPanelViewModel panel) { return; }
        panel.CommitViewerPreferences(PlaybackViewerPreferences.Default);
        RefreshFields();
    }

    private void RefreshFields()
    {
        if (DataContext is not PlaybackPanelViewModel panel) { return; }
        updating = true;
        PlaybackViewerPreferences preferences = panel.ViewerPreferences;
        ViewerMode.SelectedIndex = (int)preferences.Chart.Mode;
        SeekDisplay.SelectedIndex = preferences.UseDensity ? 1 : 0;
        BgaAspectRatio.SelectedIndex = preferences.WidescreenBga ? 1 : 0;
        BmsTimingMode.SelectedIndex = panel.ViewerBmsTimingMode == BmsPlaybackTimingMode.Lr2 ? 1 : 0;
        ReferenceBpm.SelectedIndex = (int)preferences.Chart.ReferenceBpm;
        NoteSkin.SelectedIndex = Array.IndexOf(BeatNoteChoices, preferences.Chart.NoteSkin);
        PmsNoteSkin.SelectedIndex = (int)preferences.Chart.PmsNoteSkin;
        HitExplosionSkin.SelectedIndex = (int)preferences.Chart.HitExplosionSkin;
        HeldLongExplosionSkin.SelectedIndex = (int)preferences.Chart.HeldLongExplosionSkin;
        JudgmentSkin.SelectedIndex = (int)preferences.Chart.JudgmentSkin;
        LeftArrangement.SelectedIndex = (int)preferences.Chart.Left.Arrangement;
        RightArrangement.SelectedIndex = (int)preferences.Chart.Right.Arrangement;
        PlaybackLaneMode mode = placement?.Mode ?? PlaybackLaneMode.Unsupported;
        bool isDouble = PlaybackChartViewerPlacement.IsDouble(mode);
        bool isPms = PlaybackChartViewerPlacement.IsPms(mode);
        RightArrangementRow.Visibility = isDouble ? Visibility.Visible : Visibility.Collapsed;
        FlipDouble.Visibility = RightArrangementRow.Visibility;
        ScratchOnRight.Visibility = playback is null || PlaybackChartViewerPlacement.SupportsScratchSide(mode)
            ? Visibility.Visible : Visibility.Collapsed;
        ScratchWidthRow.Visibility = isPms ? Visibility.Collapsed : Visibility.Visible;
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        updating = false;
    }
}
