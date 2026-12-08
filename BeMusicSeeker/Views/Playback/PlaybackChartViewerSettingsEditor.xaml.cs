#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>再生設定のポップアップで、内蔵プレイヤーの表示設定を一項目ずつ確定します。</summary>
public partial class PlaybackChartViewerSettingsEditor : UserControl
{
    private readonly List<Action<PlaybackViewerPreferences>> updateFields = [];
    private bool updating;

    /// <summary>数値の入力と確定、即時に確定する選択肢を接続します。</summary>
    public PlaybackChartViewerSettingsEditor()
    {
        InitializeComponent();
        AddNumber(KeyWidth, chart => chart.KeyWidth, (chart, value) => chart with { KeyWidth = value });
        AddNumber(ScratchWidth, chart => chart.ScratchWidth, (chart, value) => chart with { ScratchWidth = value });
        AddNumber(NoteWidthPercent, chart => chart.NoteWidthPercent, (chart, value) => chart with { NoteWidthPercent = value });
        AddNumber(NoteThickness, chart => chart.NoteThickness, (chart, value) => chart with { NoteThickness = value });
        AddNumber(LaneLineThickness, chart => chart.LaneLineThickness, (chart, value) => chart with { LaneLineThickness = value });
        AddNumber(MeasureLineThickness, chart => chart.MeasureLineThickness, (chart, value) => chart with { MeasureLineThickness = value });
        AddNumber(EventLineThickness, chart => chart.EventLineThickness, (chart, value) => chart with { EventLineThickness = value });
        AddNumber(JudgmentLineThickness, chart => chart.JudgmentLineThickness, (chart, value) => chart with { JudgmentLineThickness = value });
        AddNumber(ViewHeight, chart => chart.ViewHeight, (chart, value) => chart with { ViewHeight = value });
        AddNumber(JudgmentPercent, chart => chart.JudgmentPercent, (chart, value) => chart with { JudgmentPercent = value });
        AddNumber(GameTravelMilliseconds, chart => chart.GameTravelMilliseconds, (chart, value) => chart with { GameTravelMilliseconds = value });
        AddNumber(TimePixelsPerSecond, chart => chart.TimePixelsPerSecond, (chart, value) => chart with { TimePixelsPerSecond = value });
        AddNumber(BeatPixelsPerBeat, chart => chart.BeatPixelsPerBeat, (chart, value) => chart with { BeatPixelsPerBeat = value });
        AddToggle(viewerShowBga, preferences => preferences.ShowBga, (preferences, value) => preferences with { ShowBga = value });
        AddChartToggle(ShowMeasureNumbers, chart => chart.ShowMeasureNumbers, (chart, value) => chart with { ShowMeasureNumbers = value });
        AddChartToggle(ShowBpm, chart => chart.ShowBpm, (chart, value) => chart with { ShowBpm = value });
        AddChartToggle(ShowScroll, chart => chart.ShowScroll, (chart, value) => chart with { ShowScroll = value });
        AddChartToggle(ShowStop, chart => chart.ShowStop, (chart, value) => chart with { ShowStop = value });
        AddChartToggle(ShowInvisible, chart => chart.ShowInvisible, (chart, value) => chart with { ShowInvisible = value });
        DataContextChanged += (_, _) => RefreshFields();
    }

    private void AddNumber(PlaybackViewerNumberInput numberInput, Func<PlaybackChartViewerSettings, double> read,
        Func<PlaybackChartViewerSettings, double, PlaybackChartViewerSettings> edit)
    {
        TextBox input = numberInput.TextEditor;
        void UpdateText(PlaybackChartViewerSettings chart) => input.Text = read(chart).ToString(CultureInfo.CurrentCulture);
        updateFields.Add(preferences => UpdateText(preferences.Chart));
        bool TryReadNumber(out double value) =>
            double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

        void CommitNumber()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            if (TryReadNumber(out double value))
            {
                panel.CommitViewerPreferences(preferences with { Chart = edit(preferences.Chart, value) });
            }
            UpdateText(panel.ViewerPreferences.Chart);
        }

        numberInput.StepRequested += direction =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || !TryReadNumber(out double value))
            {
                return;
            }

            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            PlaybackChartViewerSettings chart = preferences.Chart;
            PlaybackChartViewerSettings entered = edit(chart, value);
            PlaybackChartViewerSettings candidate = edit(chart, value + direction);
            if (entered != entered.Normalize() || candidate != candidate.Normalize())
            {
                return;
            }

            panel.CommitViewerPreferences(preferences with { Chart = candidate });
            UpdateText(panel.ViewerPreferences.Chart);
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
        PlaybackViewerPreferences preferences = panel.ViewerPreferences;
        panel.CommitViewerPreferences(ReferenceEquals(choice, ViewerMode)
            ? preferences with { Chart = preferences.Chart with { Mode = (PlaybackChartViewerMode)choice.SelectedIndex } }
            : preferences with { UseDensity = choice.SelectedIndex == 1 });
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
        foreach (Action<PlaybackViewerPreferences> update in updateFields)
        {
            update(preferences);
        }
        updating = false;
    }
}
