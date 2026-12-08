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
    private readonly List<Action<PlaybackChartViewerSettings>> updateFields = [];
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
        AddToggle(ShowMeasureNumbers, chart => chart.ShowMeasureNumbers, (chart, value) => chart with { ShowMeasureNumbers = value });
        AddToggle(ShowBpm, chart => chart.ShowBpm, (chart, value) => chart with { ShowBpm = value });
        AddToggle(ShowScroll, chart => chart.ShowScroll, (chart, value) => chart with { ShowScroll = value });
        AddToggle(ShowStop, chart => chart.ShowStop, (chart, value) => chart with { ShowStop = value });
        AddToggle(ShowInvisible, chart => chart.ShowInvisible, (chart, value) => chart with { ShowInvisible = value });
        DataContextChanged += (_, _) => RefreshFields();
    }

    private void AddNumber(TextBox input, Func<PlaybackChartViewerSettings, double> read,
        Func<PlaybackChartViewerSettings, double, PlaybackChartViewerSettings> edit)
    {
        void UpdateText(PlaybackChartViewerSettings chart) => input.Text = read(chart).ToString(CultureInfo.CurrentCulture);
        updateFields.Add(UpdateText);
        void CommitNumber()
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value))
            {
                panel.CommitViewerPreferences(preferences with { Chart = edit(preferences.Chart, value) });
            }
            UpdateText(panel.ViewerPreferences.Chart);
        }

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

    private void AddToggle(CheckBox input, Func<PlaybackChartViewerSettings, bool> read,
        Func<PlaybackChartViewerSettings, bool, PlaybackChartViewerSettings> edit)
    {
        updateFields.Add(chart => input.IsChecked = read(chart));
        RoutedEventHandler commit = (_, _) =>
        {
            if (updating || DataContext is not PlaybackPanelViewModel panel || input.IsChecked is not bool isChecked) { return; }
            PlaybackViewerPreferences preferences = panel.ViewerPreferences;
            panel.CommitViewerPreferences(preferences with { Chart = edit(preferences.Chart, isChecked) });
            updating = true;
            input.IsChecked = read(panel.ViewerPreferences.Chart);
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
        foreach (Action<PlaybackChartViewerSettings> update in updateFields)
        {
            update(preferences.Chart);
        }
        updating = false;
    }
}
