#nullable enable
using System;
using System.Collections.Generic;

namespace Ribbit.BMS;

/// <summary>描画に使う物理レーン配置です。</summary>
internal enum PlaybackLaneMode
{
    Unsupported,
    Beat5,
    Beat7,
    Beat10,
    Beat14,
    Popn5,
    Popn9,
    Keyboard24,
    Keyboard48,
}

/// <summary>同じレーンで描き分けるノーツの種類です。</summary>
internal enum PlaybackNoteKind
{
    Normal,
    Long,
    Charge,
    HellCharge,
    Mine,
    Invisible,
}

/// <summary>拍と曲内時刻を対応付ける譜面上の点です。停止位置の時刻は停止前です。</summary>
internal readonly record struct PlaybackDisplayPoint(double Beat, TimeSpan Time);

/// <summary>物理レーンの配置です。短いノーツと終端のないLNは始点と終点が同じです。</summary>
/// <param name="Lane">モードにおける bmson の x に対応するレーン番号です。</param>
/// <param name="Kind">描画上のノーツ種別です。</param>
/// <param name="Start">判定の始点です。</param>
/// <param name="End">LNの終点です。</param>
internal readonly record struct PlaybackDisplayNote(int Lane, PlaybackNoteKind Kind, PlaybackDisplayPoint Start, PlaybackDisplayPoint End)
{
    /// <summary>BMSとbmsonが共有するロングノーツ種別の値を変換します。</summary>
    internal static PlaybackNoteKind GetLongKind(int value) => value switch
    {
        2 => PlaybackNoteKind.Charge,
        3 => PlaybackNoteKind.HellCharge,
        _ => PlaybackNoteKind.Long,
    };
}

/// <summary>元譜面の小節番号と小節の始点です。</summary>
internal readonly record struct PlaybackMeasureLine(int Number, PlaybackDisplayPoint Position);

/// <summary>拍位置に結び付く表示制御の種類です。</summary>
internal enum PlaybackDisplayControlKind
{
    Bpm,
    Stop,
    Scroll,
}

/// <summary>拍位置でのBPM、秒単位の停止時間、またはSCROLL倍率です。</summary>
internal readonly record struct PlaybackDisplayControl(PlaybackDisplayPoint Position, PlaybackDisplayControlKind Kind, double Value);

/// <summary>時刻間で補間する明示SPEED点です。BPM・STOP・SCROLLの制御や注記とは独立です。</summary>
internal readonly record struct PlaybackDisplaySpeed(PlaybackDisplayPoint Position, double Value);

/// <summary>同じ譜面と時計から得た表示用データです。小節線と制御は拍順で、同じ位置では順序を維持します。</summary>
internal sealed record PlaybackDisplayData(
    PlaybackLaneMode Mode,
    double InitialBpm,
    double MainBpm,
    IReadOnlyList<PlaybackDisplayNote> Notes,
    IReadOnlyList<PlaybackMeasureLine> Measures,
    IReadOnlyList<PlaybackDisplayControl> Controls)
{
    /// <summary>BMS系の譜面から作成したデータです。標準時計だけではbmsonと区別できません。</summary>
    internal bool IsBms { get; init; }

    /// <summary>対応レーンを持ち、BMS標準時計の演奏と速度線を切り替えられる譜面です。</summary>
    internal bool SupportsDrawStyle => IsBms && Lr2Clock == null && Mode != PlaybackLaneMode.Unsupported;

    /// <summary>明示SPEED点を拍順に保持します。末尾の打点より後にある補間先も曲長を変えません。</summary>
    internal IReadOnlyList<PlaybackDisplaySpeed> Speeds { get; init; } = [];

    /// <summary>各SCROLLを元の分数から1/960拍単位に切り下げ、その位置で標準時計を読んだ点です。合成入力では省略できます。</summary>
    internal IReadOnlyList<PlaybackDisplayPoint> BmzScrollPositions { get; init; } = [];

    /// <summary>譜面の制御とノーツによる末端です。復号による延長は表示の準備時に受け取ります。</summary>
    internal TimeSpan Duration { get; init; } = TimeSpan.MaxValue;

    /// <summary>LR2互換で採用した再生時計です。標準BMSとbmsonではnullです。</summary>
    internal Lr2PlaybackClock? Lr2Clock { get; init; }
}
