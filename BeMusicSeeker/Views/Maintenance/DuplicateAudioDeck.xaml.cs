#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;
using Strings = BeMusicSeeker.Properties.Resources;

namespace BeMusicSeeker.Views;

/// <summary>上段の素材と下段の曲で同じ操作を使うA/B再生・波形部品です。</summary>
public partial class DuplicateAudioDeck : UserControl
{
    private static readonly DependencyPropertyKey ActionErrorPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(ActionError), typeof(string), typeof(DuplicateAudioDeck),
            new PropertyMetadata(string.Empty));

    /// <summary><see cref="ActionError"/> を試聴欄と窓の要約にバインドするための依存関係プロパティです。</summary>
    public static readonly DependencyProperty ActionErrorProperty = ActionErrorPropertyKey.DependencyProperty;

    private int mode;
    private bool applyingPosition;
    private bool resettingLevel;
    private bool applyingSide;
    private bool isChart;
    private bool playing;
    private bool busy;
    private bool canPrepareForPlayback;
    private bool preparing;
    private bool seekDragging;
    private Func<string>? actionErrorMessage;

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
            if (applyingPosition) { return; }
            PositionChanged?.Invoke(seek.Value);
            UpdateCursor();
        };
        sideA.IsChecked = true;
        sideA.Checked += (_, _) => ChangeSide(false);
        sideB.Checked += (_, _) => ChangeSide(true);
        playPause.Click += (_, _) =>
        {
            playPause.IsChecked = playing;
            if (playing) { PauseRequested?.Invoke(); }
            else { PlayRequested?.Invoke(SideB); }
        };
        stop.Click += (_, _) => StopRequested?.Invoke();
        SetChartMode(false);
        ShowPair(null);
    }

    /// <summary>再生側の選択肢を仮想整理した曲用の表示へ切り替えます。</summary>
    public bool ChartMode
    {
        get => isChart;
        set => SetChartMode(value);
    }

    /// <summary>試聴欄に表示する操作エラーです。空なら窓の要約を表示できます。</summary>
    public string ActionError => (string)GetValue(ActionErrorProperty);

    /// <summary>比較の再生位置（両側で共通の秒）です。</summary>
    internal double Position => seek.Value;

    /// <summary>現在表示する準備結果。</summary>
    internal DuplicateAudioPreviewPair? Pair { get; private set; }

    /// <summary>選択した再生側。設定時は再生要求を通知せずに選択表示を同期します。</summary>
    internal bool SideB
    {
        get => sideB.IsChecked == true;
        set
        {
            applyingSide = true;
            try { (value ? sideB : sideA).IsChecked = true; }
            finally { applyingSide = false; }
            wave.SetSide(value);
            UpdateTransport();
        }
    }

    /// <summary>選択側の再生と、再生中の側の切替を要求します。</summary>
    internal event Action<bool>? PlayRequested;
    /// <summary>現在の再生位置を保って一時停止を要求します。</summary>
    internal event Action? PauseRequested;
    /// <summary>先頭へ戻す停止操作、または曲の準備の取消を要求します。</summary>
    internal event Action? StopRequested;
    internal event Action<double>? PositionChanged;
    /// <summary>マウスでシークを始めたことを通知します。再生中なら一時停止する契機です。</summary>
    internal event Action? SeekDragStarted;
    /// <summary>マウスでのシークを終えたことを一回だけ通知します。ドラッグで一時停止した試聴を再開する契機です。</summary>
    internal event Action? SeekDragCompleted;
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

    /// <summary>
    /// 直近の操作に限る失敗を、成立済みの比較とは別にこの試聴欄に表示します。
    /// 表示言語の変更で作り直せるよう、文言ではなく現在の言語で文言を作る関数を保持します。
    /// </summary>
    internal void SetActionError(Func<string> message)
    {
        actionErrorMessage = message;
        SetValue(ActionErrorPropertyKey, message());
    }

    /// <summary>試聴欄の操作エラーを消します。</summary>
    internal void ClearActionError()
    {
        actionErrorMessage = null;
        SetValue(ActionErrorPropertyKey, string.Empty);
    }

    /// <summary>操作エラーと波形の案内を現在の表示言語で作り直します。比較・位置・選択は変えません。</summary>
    internal void RefreshLanguage()
    {
        if (actionErrorMessage != null) { SetValue(ActionErrorPropertyKey, actionErrorMessage()); }
        UpdateWaveHint();
    }

    internal void ShowPair(DuplicateAudioPreviewPair? pair, double position = 0)
    {
        Pair = pair;
        ClearActionError();
        bool hasA = pair?.A.Audio?.FrameCount > 0;
        bool hasB = pair?.B.Audio?.FrameCount > 0;
        if (hasA != hasB) { SideB = hasB; }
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

    /// <summary>再生状態を表示し、選択側の位置と処理中の操作制限を操作部品に反映します。</summary>
    internal void Refresh(bool playing, bool busy, bool canPrepareForPlayback = false, bool preparing = false)
    {
        this.playing = playing;
        this.busy = busy;
        this.canPrepareForPlayback = canPrepareForPlayback;
        this.preparing = preparing;
        playPause.IsChecked = playing;
        UpdateTransport();
        UpdateSeekEnabled();
        overlay.IsEnabled = Pair?.Waves is { A: not null, B: not null };
        difference.IsEnabled = Pair?.Waves.Difference != null;
        level.IsEnabled = !busy && Pair?.Waves.ListeningLevelMatch != null;
    }

    // ドラッグ中の一時停止で処理中になっても、つまみの捕捉を失わないよう操作を続けさせます。
    private void UpdateSeekEnabled() => seek.IsEnabled = seekDragging || !busy && Pair?.Waves.Duration > 0;

    private void SeekMouseMove(object sender, MouseEventArgs args)
    {
        if (args.LeftButton == MouseButtonState.Pressed) { SeekDragFromPoint(args.GetPosition(seek)); }
    }

    private void SeekDragEnded(object sender, RoutedEventArgs args) => EndSeekDrag();

    /// <summary>マウスでのシークの一回の移動を反映し、最初の移動でドラッグの開始を通知します。</summary>
    /// <param name="position">シークのSliderを基準にしたポインター座標。</param>
    internal void SeekDragFromPoint(Point position)
    {
        if (!seek.IsEnabled || seek.Template?.FindName("PART_Track", seek) is not Track track) { return; }
        if (!seekDragging)
        {
            seekDragging = true;
            // 一時停止前の再生位置を先に確定させてから、ポインターの位置へ移します。
            SeekDragStarted?.Invoke();
        }
        // ValueFromPointは配置済みのつまみ中心を併用するため、連続入力でも同じ値の配置へ揃えます。
        track.UpdateLayout();
        double value = track.ValueFromPoint(seek.TranslatePoint(position, track));
        seek.SetCurrentValue(RangeBase.ValueProperty, Math.Clamp(value, seek.Minimum, seek.Maximum));
    }

    /// <summary>マウスでのシークの終了を一回だけ通知します。ボタンの解放・領域外・捕捉の喪失が重なっても、二回目以降は無視します。</summary>
    internal void EndSeekDrag()
    {
        if (!seekDragging) { return; }
        seekDragging = false;
        UpdateSeekEnabled();
        SeekDragCompleted?.Invoke();
    }

    private void UpdateTransport()
    {
        double durationA = DuplicateAudioWaveforms.Seconds(Pair?.A.Audio);
        double durationB = DuplicateAudioWaveforms.Seconds(Pair?.B.Audio);
        bool needsPreparation = canPrepareForPlayback && durationA == 0 && durationB == 0;
        bool inA = Position < durationA;
        bool inB = Position < durationB;
        sideA.IsEnabled = !busy && (needsPreparation || inA || !SideB && durationA > 0);
        sideB.IsEnabled = !busy && (needsPreparation || inB || SideB && durationB > 0);
        playPause.IsEnabled = !busy && (playing || needsPreparation || (SideB ? inB : inA));
        stop.IsEnabled = preparing || !busy && (playing || Position > 0);
    }

    private void ChangeSide(bool requested)
    {
        if (applyingSide) { return; }
        if (playing)
        {
            // 再生位置で切り替えられるかは出力側が判定するため、成功までは元の側を表示します。
            SideB = !requested;
            PlayRequested?.Invoke(requested);
        }
        else
        {
            wave.SetSide(requested);
            UpdateTransport();
        }
    }

    private void LevelChanged(object sender, RoutedEventArgs args)
    {
        if (!resettingLevel) { ListeningGainChanged?.Invoke(); }
    }

    private void SetChartMode(bool value)
    {
        isChart = value;
        BindButton(sideA, value ? nameof(Strings.AudioInspectionKeepA) : nameof(Strings.AudioInspectionListenA));
        BindButton(sideB, value ? nameof(Strings.AudioInspectionKeepB) : nameof(Strings.AudioInspectionListenB));
    }

    private static void BindButton(RadioButton button, string name) => button.SetBinding(ContentControl.ContentProperty,
        new Binding("Resources." + name) { Source = ResourceService.Current, Mode = BindingMode.OneWay });

    private void ChangeMode(int next)
    {
        mode = next;
        wave.SetPlot(Pair?.Waves, mode);
        wave.SetPosition(Position);
        ToolTipService.SetIsEnabled(waveBox, Pair != null);
        UpdateWaveHint();
    }

    private void UpdateWaveHint()
    {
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
        UpdateTransport();
    }

    internal static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return (time.TotalMinutes >= 60 ? time.ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture)
            : time.ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture));
    }
}
