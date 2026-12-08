#nullable enable
using System;

namespace BeMusicSeeker.Models;

/// <summary>譜面の縦方向を決める三つの表示方式です。</summary>
internal enum PlaybackChartViewerMode
{
    Game,
    Time,
    Beat,
}

/// <summary>音声の時計と独立した、全曲共通の表示設定です。</summary>
internal sealed record PlaybackChartViewerSettings
{
    /// <summary>保存値のない項目と既定値への復元に用いる設定です。</summary>
    internal static PlaybackChartViewerSettings Default { get; } = new();

    /// <summary>現在の表示方式です。</summary>
    public PlaybackChartViewerMode Mode { get; init; }

    /// <summary>鍵盤の内容幅です。</summary>
    public double KeyWidth { get; init; } = 15;

    /// <summary>皿またはホイールの内容幅です。</summary>
    public double ScratchWidth { get; init; } = 30;

    /// <summary>レーンの内容幅を基準とするノーツ幅の百分率です。</summary>
    public double NoteWidthPercent { get; init; } = 100;

    /// <summary>判定位置を下端とする頭の厚さです。</summary>
    public double NoteThickness { get; init; } = 4;

    /// <summary>レーンを区切る縦線の幅です。</summary>
    public double LaneLineThickness { get; init; } = 1;

    /// <summary>小節線と拍グリッドを引く基準幅です。</summary>
    public double MeasureLineThickness { get; init; } = 1;

    /// <summary>イベント位置を示す短線の厚さです。</summary>
    public double EventLineThickness { get; init; } = 1;

    /// <summary>判定線の厚さです。</summary>
    public double JudgmentLineThickness { get; init; } = 2;

    /// <summary>希望する譜面表示の高さです。</summary>
    public double ViewHeight { get; init; } = 256;

    /// <summary>表示高の上端から判定線までの百分率です。</summary>
    public double JudgmentPercent { get; init; } = 75;

    /// <summary>主BPM・等速で表示上端から判定線まで通過する時間です。</summary>
    public double GameTravelMilliseconds { get; init; } = 500;

    /// <summary>時間軸の一秒あたりのDIPです。</summary>
    public double TimePixelsPerSecond { get; init; } = 80;

    /// <summary>拍軸の一拍あたりのDIPです。</summary>
    public double BeatPixelsPerBeat { get; init; } = 32;

    /// <summary>小節線に番号を表示します。</summary>
    public bool ShowMeasureNumbers { get; init; } = true;

    /// <summary>BPM変化の印と注記を表示します。</summary>
    public bool ShowBpm { get; init; } = true;

    /// <summary>SCROLL変化の印と注記を表示します。</summary>
    public bool ShowScroll { get; init; } = true;

    /// <summary>STOPの印と注記を表示します。</summary>
    public bool ShowStop { get; init; } = true;

    /// <summary>不可視ノーツを表示します。</summary>
    public bool ShowInvisible { get; init; }

    /// <summary>保存値のうち列挙値・数値の範囲が無効な項目を既定値へ戻します。</summary>
    internal PlaybackChartViewerSettings Normalize() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : Default.Mode,
        KeyWidth = InRange(KeyWidth, 1, 64, Default.KeyWidth),
        ScratchWidth = InRange(ScratchWidth, 1, 64, Default.ScratchWidth),
        NoteWidthPercent = InRange(NoteWidthPercent, 10, 100, Default.NoteWidthPercent),
        NoteThickness = InRange(NoteThickness, 1, 32, Default.NoteThickness),
        LaneLineThickness = InRange(LaneLineThickness, 0, 16, Default.LaneLineThickness),
        MeasureLineThickness = InRange(MeasureLineThickness, 0, 16, Default.MeasureLineThickness),
        EventLineThickness = InRange(EventLineThickness, 0, 16, Default.EventLineThickness),
        JudgmentLineThickness = InRange(JudgmentLineThickness, 0, 16, Default.JudgmentLineThickness),
        ViewHeight = InRange(ViewHeight, 80, 1080, Default.ViewHeight),
        JudgmentPercent = InRange(JudgmentPercent, 5, 95, Default.JudgmentPercent),
        GameTravelMilliseconds = InRange(GameTravelMilliseconds, 1, 5000, Default.GameTravelMilliseconds),
        TimePixelsPerSecond = InRange(TimePixelsPerSecond, 1, 2160, Default.TimePixelsPerSecond),
        BeatPixelsPerBeat = InRange(BeatPixelsPerBeat, 1, 2160, Default.BeatPixelsPerBeat),
    };

    private static double InRange(double value, double min, double max, double defaultValue)
        => value >= min && value <= max ? value : defaultValue;
}
