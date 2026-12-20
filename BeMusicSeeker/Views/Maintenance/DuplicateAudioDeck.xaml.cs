#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Strings = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Views;

/// <summary>上段の素材と下段の曲で同じ操作を使うA/B再生・波形部品です。</summary>
public partial class DuplicateAudioDeck : UserControl
{
    private int mode;
    private bool applyingPosition;
    private bool resettingLevel;
    private bool isChart;

    /// <summary>共通の波形切替と再生位置を一つの比較面に接続します。</summary>
    public DuplicateAudioDeck()
    {
        InitializeComponent();
        separate.IsChecked = true;
        separate.Checked += (_, _) => ChangeMode(0);
        overlay.Checked += (_, _) => ChangeMode(1);
        difference.Checked += (_, _) => ChangeMode(2);
        level.Checked += LevelChanged;
        level.Unchecked += LevelChanged;
        seek.ValueChanged += (_, _) =>
        {
            if (!applyingPosition) { PositionChanged?.Invoke(seek.Value); }
            UpdateCursor();
        };
        playA.Click += (_, _) => PlayRequested?.Invoke(false);
        playB.Click += (_, _) => PlayRequested?.Invoke(true);
        pause.Click += (_, _) => PauseRequested?.Invoke();
        SetChartMode(false);
        ShowPair(null);
    }

    /// <summary>再生ボタンを仮想整理した曲用の表示へ切り替えます。</summary>
    public bool ChartMode
    {
        get => isChart;
        set => SetChartMode(value);
    }

    /// <summary>比較の再生位置（両側で共通の秒）です。</summary>
    internal double Position => seek.Value;

    /// <summary>現在表示する準備結果。</summary>
    internal DuplicateAudioPreviewPair? Pair { get; private set; }

    internal event Action<bool>? PlayRequested;
    internal event Action? PauseRequested;
    internal event Action<double>? PositionChanged;
    internal event Action? ListeningGainChanged;

    internal float GetGain(bool sideB)
    {
        DuplicateAudioWaveforms? waves = Pair?.Waves;
        if (waves == null) { return 1; }
        return level.IsChecked == true && waves.ListeningLevelMatch is { } gains
            ? waves.OutputGain * (sideB ? gains.B : gains.A) : waves.OutputGain;
    }

    internal void SetPosition(double seconds)
    {
        applyingPosition = true;
        try { seek.Value = seconds; }
        finally { applyingPosition = false; }
        UpdateCursor();
    }

    /// <summary>直近の操作に限る失敗を、成立済みの比較とは別にこの試聴欄に表示します。</summary>
    internal void SetActionError(string message) => actionError.Text = message;

    internal void ShowPair(DuplicateAudioPreviewPair? pair, double position = 0)
    {
        Pair = pair;
        SetActionError(string.Empty);
        if (pair == null || mode == 2 && pair.Waves.Difference == null || mode == 1 && (pair.Waves.A == null || pair.Waves.B == null))
        {
            separate.IsChecked = true;
        }
        // ペアの表示を初期化しても、解放前の試聴には音量変更を通知しません。
        resettingLevel = true;
        try { level.IsChecked = false; }
        finally { resettingLevel = false; }
        applyingPosition = true;
        try { seek.Maximum = Math.Max(pair?.Waves.Duration ?? 0, 0.001); }
        finally { applyingPosition = false; }
        SetPosition(position);
        ChangeMode(mode);
        Refresh(playing: false, busy: false);
    }

    /// <summary>試聴・比較の操作を更新します。素材の準備を曲の終了まで待っているときは、A/Bボタンから先に読み込んで試聴できます。</summary>
    internal void Refresh(bool playing, bool busy, bool canPrepareForPlayback = false)
    {
        playA.IsEnabled = !busy && (canPrepareForPlayback || Pair?.A.Audio?.FrameCount > 0);
        playB.IsEnabled = !busy && (canPrepareForPlayback || Pair?.B.Audio?.FrameCount > 0);
        pause.IsEnabled = !busy && playing;
        seek.IsEnabled = !busy && Pair?.Waves.Duration > 0;
        overlay.IsEnabled = Pair?.Waves is { A: not null, B: not null };
        difference.IsEnabled = Pair?.Waves.Difference != null;
        level.IsEnabled = !busy && Pair?.Waves.ListeningLevelMatch != null;
    }

    private void LevelChanged(object sender, RoutedEventArgs args)
    {
        if (!resettingLevel) { ListeningGainChanged?.Invoke(); }
    }

    private void SetChartMode(bool value)
    {
        isChart = value;
        BindButton(playA, value ? nameof(Strings.AudioInspectionKeepA) : nameof(Strings.AudioInspectionListenA));
        BindButton(playB, value ? nameof(Strings.AudioInspectionKeepB) : nameof(Strings.AudioInspectionListenB));
    }

    private static void BindButton(Button button, string name) => button.SetBinding(ContentControl.ContentProperty,
        new Binding("Resources." + name) { Source = ResourceService.Current, Mode = BindingMode.OneWay });

    private void ChangeMode(int next)
    {
        mode = next;
        wave.SetPlot(Pair?.Waves, mode);
        wave.SetPosition(Position);
        if (Pair?.Waves is not { } waves) { waveHint.Text = string.Empty; return; }
        string hint = string.Format(CultureInfo.CurrentCulture, Strings.AudioInspectionWaveHint, waves.Scale);
        if (waves.Difference == null) { hint += " " + Strings.AudioInspectionUnavailable; }
        else if (mode == 2 && waves.Residual is { Resampled: true }) { hint += " " + Strings.AudioInspectionResampled; }
        waveHint.Text = hint;
    }

    private void UpdateCursor()
    {
        clock.Text = Clock(Position) + " / " + Clock(Pair?.Waves.Duration ?? 0);
        wave.SetPosition(Position);
    }

    internal static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return (time.TotalMinutes >= 60 ? time.ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture));
    }
}
