#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace BeMusicSeeker.Models;

/// <summary>表示設定の列挙値を名前で保存し、数値の保存値は受理しない変換です。</summary>
/// <remarks>列挙の宣言順や数値を変えても、保存済みの設定の意味が変わらないようにします。</remarks>
internal sealed class PlaybackViewerEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(allowIntegerValues: false)
    where TEnum : struct, Enum;

/// <summary>譜面の縦方向を決める三つの表示方式です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerMode>))]
internal enum PlaybackChartViewerMode
{
    Game,
    Time,
    Beat,
}

/// <summary>標準時計のBMSで、音や判定時刻を変えずに演奏軸と密度帯へ適用する描画方式です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerDrawStyle>))]
internal enum PlaybackChartViewerDrawStyle
{
    Standard,
    OpenLr2,
    Bmz,
}

/// <summary>演奏の通過時間を換算するためのBPM基準です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerReferenceBpm>))]
internal enum PlaybackChartViewerReferenceBpm
{
    Main,
    Start,
    Maximum,
    Minimum,

    /// <summary>譜面のBPMを使わず、固定のBPM 150を基準にするHS-FIX OFF相当の選択です。</summary>
    /// <remarks>大量のSTOPで実際の進行を遅くした超高BPMの譜面では、譜面のBPMを基準にすると全ノーツが判定線へ潰れます。</remarks>
    Off,
}

/// <summary>画面の片側で採用する鍵盤の並び方です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerArrangement>))]
internal enum PlaybackChartViewerArrangement
{
    Normal,
    Mirror,
    Random,
    RotationalRandom,

    /// <summary>7鍵だけで、2・3・5・6番目に白鍵、1・4・7番目に黒鍵を並べ替えて置く自動配置です。</summary>
    Random2356,

    /// <summary>7鍵だけで、左の3鍵に黒鍵、右の4鍵に白鍵を並べ替えて置く自動配置です。</summary>
    Split1P,

    /// <summary>7鍵だけで、左の4鍵に白鍵、右の3鍵に黒鍵を並べ替えて置く自動配置です。</summary>
    Split2P,
    Numeric,
}

/// <summary>SPの単独の皿またはホイールを置く側です。P1は左、P2は右です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerPlayside>))]
internal enum PlaybackChartViewerPlayside
{
    P1,
    P2,
}

/// <summary>演奏時のカバーの外観です。PMSは既定の黒だけを使います。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerCoverSkin>))]
internal enum PlaybackChartViewerCoverSkin
{
    Default,
    Gray,
    Black,
}

/// <summary>各枠で選択するノーツ頭の外観です。beat系の4種は全枠、専用の5種は9KEYSだけで使えます。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerNoteSkin>))]
internal enum PlaybackChartViewerNoteSkin
{
    Simple,
    Default,
    Pastel,
    Light,
    Pop,
    PopStatic,
    PmsBeat,
    PmsBeatPulse,
    PmsSimple,
}

/// <summary>演奏表示で配送された判定点に描く通常ボムです。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerHitExplosionSkin>))]
internal enum PlaybackChartViewerHitExplosionSkin
{
    Standard,
    Ninth,
}

/// <summary>演奏表示でLNを保持している間に描くボムです。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerHeldLongExplosionSkin>))]
internal enum PlaybackChartViewerHeldLongExplosionSkin
{
    None,
    SmogStar,
}

/// <summary>PMS以外の演奏表示で使う判定文字と数字です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackChartViewerJudgmentSkin>))]
internal enum PlaybackChartViewerJudgmentSkin
{
    Standard,
    Default,
    DefaultStatic,
    Tricolor,
    TricolorStatic,
}

/// <summary>画面の片側の配置方式と鍵数ごとの確定済みの数列を保存します。</summary>
internal sealed record PlaybackChartViewerSideSettings
{
    /// <summary>その側の配置方式です。</summary>
    public PlaybackChartViewerArrangement Arrangement { get; init; }

    /// <summary>左から順に並べる元の5鍵の番号です。未指定なら正規列を使います。</summary>
    public string? Keys5 { get; init; }

    /// <summary>左から順に並べる元の7鍵の番号です。未指定なら正規列を使います。</summary>
    public string? Keys7 { get; init; }

    /// <summary>左から順に並べる元の9鍵の番号です。未指定なら正規列を使います。</summary>
    public string? Keys9 { get; init; }

    /// <summary>左から順に並べる元の24鍵の番号です。未指定なら正規列を使います。</summary>
    public string? Keys24 { get; init; }

    /// <summary>鍵数に対応する確定済み数列を取得します。未指定なら正規列を返します。</summary>
    internal string Sequence(int count) => (count switch
    {
        5 => Keys5,
        7 => Keys7,
        9 => Keys9,
        24 => Keys24,
        _ => throw new ArgumentOutOfRangeException(nameof(count)),
    }) ?? Format(Enumerable.Range(1, count), count);

    /// <summary>有効な入力を鍵数に対応する項目へ正規化して保存します。</summary>
    internal PlaybackChartViewerSideSettings WithSequence(int count, string text)
    {
        string? sequence = NormalizeSequence(text, count);
        if (sequence is null || sequence == Sequence(count))
        {
            return this;
        }

        return SetSequence(count, sequence);
    }

    /// <summary>実配置の元鍵番号を、数値指定への切替時の確定値として記録します。</summary>
    internal PlaybackChartViewerSideSettings CaptureSequence(int[] keys) => SetSequence(keys.Length, FormatSequence(keys));

    private PlaybackChartViewerSideSettings SetSequence(int count, string sequence) =>
        count switch
        {
            5 => this with { Keys5 = sequence },
            7 => this with { Keys7 = sequence },
            9 => this with { Keys9 = sequence },
            24 => this with { Keys24 = sequence },
            _ => throw new ArgumentOutOfRangeException(nameof(count)),
        };

    /// <summary>確定済みの数列を左から順に元鍵の番号へ変換します。</summary>
    internal int[] SourceKeys(int count) => ReadNumbers(Sequence(count), count)
        ?? throw new InvalidOperationException("Invalid committed key sequence.");

    /// <summary>保存値に無効な項目があれば配置方式または数列の既定値を使います。</summary>
    internal PlaybackChartViewerSideSettings Normalize() => this with
    {
        Arrangement = Enum.IsDefined(Arrangement) ? Arrangement : PlaybackChartViewerArrangement.Normal,
        Keys5 = NormalizeSequence(Keys5, 5),
        Keys7 = NormalizeSequence(Keys7, 7),
        Keys9 = NormalizeSequence(Keys9, 9),
        Keys24 = NormalizeSequence(Keys24, 24),
    };

    private static string? NormalizeSequence(string? text, int count)
    {
        if (text is null || ReadNumbers(text, count) is not { } numbers || numbers.Length != count)
        {
            return null;
        }

        int occupied = 0;
        foreach (int key in numbers)
        {
            if (key < 1 || key > count || (occupied & (1 << key)) != 0)
            {
                return null;
            }

            occupied |= 1 << key;
        }

        return Format(numbers, count);
    }

    private static int[]? ReadNumbers(string text, int count)
    {
        if (count != 24)
        {
            return text.Trim().Select(static digit => digit - '0').ToArray();
        }

        // 空のカンマ区間は欠落です。空白だけでの区切りと、カンマの前後の空白を許します。
        var numbers = new List<int>(24);
        foreach (string part in text.Split(','))
        {
            string[] tokens = part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                return null;
            }

            foreach (string token in tokens)
            {
                if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int key))
                {
                    return null;
                }

                numbers.Add(key);
            }
        }

        return numbers.ToArray();
    }

    private static string Format(IEnumerable<int> keys, int count)
        => string.Join(count == 24 ? " " : "", keys.Select(static key => key.ToString(CultureInfo.InvariantCulture)));

    /// <summary>確定済みの鍵番号を鍵数に応じた数列書式にします。</summary>
    internal static string FormatSequence(int[] keys) => Format(keys, keys.Length);
}

/// <summary>鍵数や外観に依存しない表示方式・速度と演奏設定です。鍵配置の確定にはこの部分だけを使います。</summary>
internal record PlaybackChartViewerOptions
{
    /// <summary>現在の表示方式です。</summary>
    public PlaybackChartViewerMode Mode { get; init; }

    /// <summary>すべてのプレイモードに共通の描画方式です。非対応の譜面でも選択は保持します。</summary>
    public PlaybackChartViewerDrawStyle DrawStyle { get; init; }

    /// <summary>選択した基準BPM・等速で表示上端から判定線まで通過する時間です。</summary>
    public double GameTravelMilliseconds { get; init; } = 500;

    /// <summary>時間軸の一秒あたりのDIPです。</summary>
    public double TimePixelsPerSecond { get; init; } = 256;

    /// <summary>拍軸の一拍あたりのDIPです。</summary>
    public double BeatPixelsPerBeat { get; init; } = 64;

    /// <summary>演奏の通過時間を換算するBPMです。</summary>
    public PlaybackChartViewerReferenceBpm ReferenceBpm { get; init; }

    /// <summary>SPの単独の皿または上下ホイールを置く側です。P1は左、P2は右です。</summary>
    public PlaybackChartViewerPlayside Playside { get; init; }

    /// <summary>DPの元パートを交換してから左右の配置を適用します。</summary>
    public bool FlipDouble { get; init; }

    /// <summary>SPまたはDP画面左側の鍵配置です。</summary>
    public PlaybackChartViewerSideSettings Left { get; init; } = new();

    /// <summary>DP画面右側の鍵配置です。</summary>
    public PlaybackChartViewerSideSettings Right { get; init; } = new();

    /// <summary>共通設定の範囲外の項目だけを既定値へ戻します。</summary>
    internal PlaybackChartViewerOptions Normalize() => this with
    {
        DrawStyle = Enum.IsDefined(DrawStyle) ? DrawStyle : PlaybackChartViewerDrawStyle.Standard,
        Mode = Enum.IsDefined(Mode) ? Mode : PlaybackChartViewerMode.Game,
        ReferenceBpm = Enum.IsDefined(ReferenceBpm) ? ReferenceBpm : PlaybackChartViewerReferenceBpm.Main,
        Playside = Enum.IsDefined(Playside) ? Playside : PlaybackChartViewerPlayside.P1,
        Left = Left?.Normalize() ?? new(),
        Right = Right?.Normalize() ?? new(),
        GameTravelMilliseconds = GameTravelMilliseconds is >= 1 and <= 5000 ? GameTravelMilliseconds : 500,
        TimePixelsPerSecond = TimePixelsPerSecond is >= 1 and <= 2160 ? TimePixelsPerSecond : 256,
        BeatPixelsPerBeat = BeatPixelsPerBeat is >= 1 and <= 2160 ? BeatPixelsPerBeat : 64,
    };
}

/// <summary>描画する一曲について、共通設定と実配置で決まる一枠を組み合わせた値です。保存には使いません。</summary>
internal sealed record PlaybackChartViewerSettings : PlaybackChartViewerOptions
{
    /// <summary>初回の仮表示用の共通設定と7KEYSの外観です。</summary>
    internal static PlaybackChartViewerSettings Default { get; } = new(new(), PlaybackViewerSkin.Default);

    /// <summary>採用済みの設定から、その曲に使う外観だけを描画側に渡します。</summary>
    internal PlaybackChartViewerSettings(PlaybackChartViewerOptions options, PlaybackViewerSkin skin) : base(options)
    {
        Skin = skin;
    }

    /// <summary>現在の譜面に適用する外観です。</summary>
    internal PlaybackViewerSkin Skin { get; init; }
}

/// <summary>プレイモードごとに独立して保存・復元するレーンの寸法、外観、演出と注記です。</summary>
internal sealed record PlaybackViewerSkin
{
    /// <summary>beatとkeyboardの既定値です。</summary>
    internal static PlaybackViewerSkin Default { get; } = new();

    /// <summary>9列と5列のPMSに共通の既定値です。</summary>
    internal static PlaybackViewerSkin PopnDefault { get; } = new()
    {
        KeyWidth = 36,
        BlackKeyWidth = 30,
        LaneLineThickness = 1,
        LaneLineIntensity = 0,
        NoteThickness = 10,
        NoteSkin = PlaybackChartViewerNoteSkin.Pop,
        JudgmentLineThickness = 8,
        FlashJudgmentLine = true,
        JudgmentSkin = PlaybackChartViewerJudgmentSkin.Default,
        ShowHitGlow = false,
    };

    /// <summary>白鍵とPMSの奇数列の内容幅です。</summary>
    public double KeyWidth { get; init; } = 22;

    /// <summary>黒鍵とPMSの偶数列の内容幅です。</summary>
    public double BlackKeyWidth { get; init; } = 17;

    /// <summary>皿またはホイールの内容幅です。</summary>
    public double ScratchWidth { get; init; } = 41;

    /// <summary>レーンの内容幅を基準とするノーツ幅の百分率です。</summary>
    public double NoteWidthPercent { get; init; } = 100;

    /// <summary>ノーツ頭の基準厚さです。POPだけはこの2倍を頭の高さにします。</summary>
    public double NoteThickness { get; init; } = 6;

    /// <summary>全軸に適用するノーツ頭の外観です。</summary>
    public PlaybackChartViewerNoteSkin NoteSkin { get; init; } = PlaybackChartViewerNoteSkin.Default;

    /// <summary>プレイ面を覆うカバーの種類です。未設定では各モードの既定の外観を使います。</summary>
    public PlaybackChartViewerCoverSkin CoverSkin { get; init; }

    /// <summary>配置先に白鍵・黒鍵の色を使う外観です。</summary>
    internal bool UsesBeatColors => NoteSkin is PlaybackChartViewerNoteSkin.Simple or PlaybackChartViewerNoteSkin.Default
        or PlaybackChartViewerNoteSkin.Pastel or PlaybackChartViewerNoteSkin.Light;

    /// <summary>拍の位相に合わせて頭を拡大する外観です。</summary>
    internal bool Pulses => NoteSkin is PlaybackChartViewerNoteSkin.Pop or PlaybackChartViewerNoteSkin.PmsBeatPulse;

    /// <summary>投影した打点を中心に描くPMS専用の頭です。</summary>
    internal bool CenteredHeads => Pulses || NoteSkin is PlaybackChartViewerNoteSkin.PopStatic or PlaybackChartViewerNoteSkin.PmsBeat;

    /// <summary>レーン背景色の各成分に掛ける百分率です。</summary>
    public double LaneBackgroundIntensity { get; init; } = 100;

    /// <summary>レーンを区切る通常の縦線の色強度です。48鍵の中央の白線を除きます。</summary>
    public double LaneLineIntensity { get; init; } = 100;

    /// <summary>レーンを区切る縦線の幅です。</summary>
    public double LaneLineThickness { get; init; } = 2;

    /// <summary>beat DPの両面境界の間に確保する黒い余白のDIPです。</summary>
    public double BeatDoubleGap { get; init; } = 42;

    /// <summary>小節線と拍グリッドを引く基準幅です。</summary>
    public double MeasureLineThickness { get; init; } = 1;

    /// <summary>イベント位置を示す短線の厚さです。</summary>
    public double EventLineThickness { get; init; } = 1;

    /// <summary>判定線の厚さです。</summary>
    public double JudgmentLineThickness { get; init; } = 3;

    /// <summary>希望する譜面表示の高さです。</summary>
    public double ViewHeight { get; init; } = 321;

    /// <summary>表示下端から判定線下端（PMS以外の演奏時は白枠下端）までの希望距離です。実効値は描画高とDPIから決めます。</summary>
    public double LiftDip { get; init; }

    /// <summary>BMSの演奏軸で上端から判定線までのうち覆う割合です。0.1%単位で、1000は全閉です。</summary>
    public int CoverPermille { get; init; }

    /// <summary>小節線の白の不透明度です。拍の補助線や番号は含みません。</summary>
    public double MeasureLineOpacity { get; init; } = 50;

    /// <summary>PMSの演奏軸で赤い判定線の発光を周期的に変化させます。</summary>
    public bool FlashJudgmentLine { get; init; }

    /// <summary>演奏表示で保持中のLNを強調します。</summary>
    public bool HighlightHeldLong { get; init; } = true;

    /// <summary>演奏表示の通常ボムと保持ボムを表示します。</summary>
    public bool ShowHitExplosion { get; init; } = true;

    /// <summary>配送された判定点に描く通常ボムです。</summary>
    public PlaybackChartViewerHitExplosionSkin HitExplosionSkin { get; init; } = PlaybackChartViewerHitExplosionSkin.Ninth;

    /// <summary>演奏表示で配送済みのLNを保持している間のボムです。</summary>
    public PlaybackChartViewerHeldLongExplosionSkin HeldLongExplosionSkin { get; init; } = PlaybackChartViewerHeldLongExplosionSkin.SmogStar;

    /// <summary>通常ボムの最大径のDIPです。保持ボムは素材の直径比で描きます。</summary>
    public double BombDiameter { get; init; } = 80.8;

    /// <summary>演奏表示のキービームを表示します。</summary>
    public bool ShowKeyBeam { get; init; } = true;

    /// <summary>9KEYSでキービームが有効なとき、LN・CN・HCNにも表示します。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowLongKeyBeam { get; init; }

    /// <summary>キービームが判定線から伸びる長さのDIPです。</summary>
    public double KeyBeamLength { get; init; } = 255;

    /// <summary>演奏表示の判定文字とコンボを表示します。</summary>
    public bool ShowJudgmentText { get; init; } = true;

    /// <summary>判定文字と数字の外観です。9KEYSは専用のDefaultだけを使います。</summary>
    public PlaybackChartViewerJudgmentSkin JudgmentSkin { get; init; } = PlaybackChartViewerJudgmentSkin.Tricolor;

    /// <summary>判定文字とコンボ全体の中心を正の値で上へ動かすDIPです。</summary>
    public double JudgmentOffsetY { get; init; }

    /// <summary>判定文字とコンボ全体の、既定寸法に対する百分率です。</summary>
    public double JudgmentScalePercent { get; init; } = 100;

    /// <summary>拍に同期して明るさが変わるグローを各面の判定線上に描きます。</summary>
    public bool ShowHitGlow { get; init; } = true;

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
    internal PlaybackViewerSkin Normalize(bool popn)
    {
        PlaybackViewerSkin defaults = popn ? PopnDefault : Default;
        return this with
        {
            CoverSkin = !popn && Enum.IsDefined(CoverSkin) ? CoverSkin : defaults.CoverSkin,
            NoteSkin = Enum.IsDefined(NoteSkin) && (popn || UsesBeatColors) ? NoteSkin : defaults.NoteSkin,
            HitExplosionSkin = Enum.IsDefined(HitExplosionSkin) ? HitExplosionSkin : defaults.HitExplosionSkin,
            HeldLongExplosionSkin = Enum.IsDefined(HeldLongExplosionSkin) ? HeldLongExplosionSkin : defaults.HeldLongExplosionSkin,
            JudgmentSkin = !popn && Enum.IsDefined(JudgmentSkin) ? JudgmentSkin : defaults.JudgmentSkin,
            BlackKeyWidth = InRange(BlackKeyWidth, 1, 64, defaults.BlackKeyWidth),
            KeyWidth = InRange(KeyWidth, 1, 64, defaults.KeyWidth),
            ScratchWidth = InRange(ScratchWidth, 1, 64, defaults.ScratchWidth),
            NoteWidthPercent = InRange(NoteWidthPercent, 10, 100, defaults.NoteWidthPercent),
            NoteThickness = InRange(NoteThickness, 1, 32, defaults.NoteThickness),
            LaneBackgroundIntensity = InRange(LaneBackgroundIntensity, 0, 100, defaults.LaneBackgroundIntensity),
            LaneLineIntensity = InRange(LaneLineIntensity, 0, 100, defaults.LaneLineIntensity),
            LaneLineThickness = InRange(LaneLineThickness, 0, 16, defaults.LaneLineThickness),
            BeatDoubleGap = InRange(BeatDoubleGap, 0, 256, defaults.BeatDoubleGap),
            BombDiameter = InRange(BombDiameter, 1, 512, defaults.BombDiameter),
            KeyBeamLength = InRange(KeyBeamLength, 1, 1080, defaults.KeyBeamLength),
            JudgmentOffsetY = InRange(JudgmentOffsetY, -1080, 1080, defaults.JudgmentOffsetY),
            JudgmentScalePercent = InRange(JudgmentScalePercent, 25, 400, defaults.JudgmentScalePercent),
            MeasureLineThickness = InRange(MeasureLineThickness, 0, 16, defaults.MeasureLineThickness),
            EventLineThickness = InRange(EventLineThickness, 0, 16, defaults.EventLineThickness),
            JudgmentLineThickness = InRange(JudgmentLineThickness, 0, 16, defaults.JudgmentLineThickness),
            ViewHeight = InRange(ViewHeight, 80, 1080, defaults.ViewHeight),
            CoverPermille = CoverPermille is >= 0 and <= 1000 ? CoverPermille : defaults.CoverPermille,
            LiftDip = InRange(LiftDip, 0, 1080, defaults.LiftDip),
            MeasureLineOpacity = InRange(MeasureLineOpacity, 0, 100, defaults.MeasureLineOpacity),
        };
    }

    private static double InRange(double value, double min, double max, double defaultValue)
        => value >= min && value <= max ? value : defaultValue;
}
