#nullable enable
using System;
using System.Text.Json.Serialization;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>シークバーの表示です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackViewerSeekDisplay>))]
internal enum PlaybackViewerSeekDisplay
{
    Standard,
    Density,
}

/// <summary>BGA枠の縦横比です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackViewerBgaAspect>))]
internal enum PlaybackViewerBgaAspect
{
    Square,

    /// <summary>16:9の枠です。</summary>
    Widescreen,
}

/// <summary>譜面に対するBGAの位置です。</summary>
[JsonConverter(typeof(PlaybackViewerEnumConverter<PlaybackViewerBgaPosition>))]
internal enum PlaybackViewerBgaPosition
{
    Right,
    Left,
}

/// <summary>7個の独立した編集枠です。表示方式、片側の鍵数、実際の列数とは区別します。</summary>
internal enum PlaybackSkinMode
{
    Keys5,
    Keys7,
    Keys9,
    Keys10,
    Keys14,
    Keys24,
    Keys48,
}

/// <summary>順序に依存せず、個別の既定値を持つ7枠を名前で保存します。</summary>
internal sealed record PlaybackViewerSkins
{
    /// <summary>5KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys5 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>7KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys7 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>9KEYSの外観です。</summary>
    // 部分的な保存値もPMS固有の既定値に重ねる。共有の既定値を更新しないよう、復元先は必ず複製する。
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public PlaybackViewerSkin Keys9 { get; init; } = PlaybackViewerSkin.PopnDefault with { };

    /// <summary>10KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys10 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>14KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys14 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>24KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys24 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>48KEYSの外観です。</summary>
    public PlaybackViewerSkin Keys48 { get; init; } = PlaybackViewerSkin.Default;

    /// <summary>実配置から外観の参照先を求めます。5列PMSは9KEYSと共有し、非対応の配置に別の譜面を割り当てません。</summary>
    internal static PlaybackSkinMode? For(PlaybackLaneMode mode) => mode switch
    {
        PlaybackLaneMode.Beat5 => PlaybackSkinMode.Keys5,
        PlaybackLaneMode.Beat7 => PlaybackSkinMode.Keys7,
        PlaybackLaneMode.Popn5 or PlaybackLaneMode.Popn9 => PlaybackSkinMode.Keys9,
        PlaybackLaneMode.Beat10 => PlaybackSkinMode.Keys10,
        PlaybackLaneMode.Beat14 => PlaybackSkinMode.Keys14,
        PlaybackLaneMode.Keyboard24 => PlaybackSkinMode.Keys24,
        PlaybackLaneMode.Keyboard48 => PlaybackSkinMode.Keys48,
        _ => null,
    };

    /// <summary>指定した一枠の確定値を読みます。</summary>
    internal PlaybackViewerSkin this[PlaybackSkinMode mode] => mode switch
    {
        PlaybackSkinMode.Keys5 => Keys5,
        PlaybackSkinMode.Keys7 => Keys7,
        PlaybackSkinMode.Keys9 => Keys9,
        PlaybackSkinMode.Keys10 => Keys10,
        PlaybackSkinMode.Keys14 => Keys14,
        PlaybackSkinMode.Keys24 => Keys24,
        PlaybackSkinMode.Keys48 => Keys48,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>指定した一枠だけを差し替えます。</summary>
    internal PlaybackViewerSkins With(PlaybackSkinMode mode, PlaybackViewerSkin skin) => mode switch
    {
        PlaybackSkinMode.Keys5 => this with { Keys5 = skin },
        PlaybackSkinMode.Keys7 => this with { Keys7 = skin },
        PlaybackSkinMode.Keys9 => this with { Keys9 = skin },
        PlaybackSkinMode.Keys10 => this with { Keys10 = skin },
        PlaybackSkinMode.Keys14 => this with { Keys14 = skin },
        PlaybackSkinMode.Keys24 => this with { Keys24 = skin },
        PlaybackSkinMode.Keys48 => this with { Keys48 = skin },
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>欠落枠と、範囲外または当該枠では使えない項目をそれぞれの既定値に戻します。</summary>
    internal PlaybackViewerSkins Normalize() => this with
    {
        Keys5 = Keys5?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
        Keys7 = Keys7?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
        Keys9 = Keys9?.Normalize(popn: true) ?? PlaybackViewerSkin.PopnDefault,
        Keys10 = Keys10?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
        Keys14 = Keys14?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
        Keys24 = Keys24?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
        Keys48 = Keys48?.Normalize(popn: false) ?? PlaybackViewerSkin.Default,
    };
}

/// <summary>内蔵の譜面・BGA・シークに適用する共通設定とモード別の外観です。</summary>
internal sealed record PlaybackViewerPreferences
{
    /// <summary>個別設定のない場合と既定値への復帰で用いる設定です。</summary>
    internal static PlaybackViewerPreferences Default { get; } = new();

    /// <summary>各軸の速度を含む譜面面の表示設定です。</summary>
    public PlaybackChartViewerOptions Chart { get; init; } = new();

    /// <summary>スキン節を持たない旧形式は、共通項目だけを部分復元せず全体を既定値にします。</summary>
    [JsonRequired]
    public PlaybackViewerSkins Skins { get; init; } = new();

    /// <summary>指定した外観以外の枠を描画設定に含めず、編集操作だけで現在曲を再配置しないようにします。</summary>
    internal PlaybackChartViewerSettings Resolve(PlaybackSkinMode mode) => new(Chart, Skins[mode]);

    /// <summary>選択枠の外観だけを置換した保存候補です。</summary>
    internal PlaybackViewerPreferences WithSkin(PlaybackSkinMode mode, PlaybackViewerSkin skin) =>
        this with { Skins = Skins.With(mode, skin) };

    /// <summary>シークバーの表示です。既定はノーツ密度付きです。</summary>
    public PlaybackViewerSeekDisplay SeekDisplay { get; init; } = PlaybackViewerSeekDisplay.Density;

    /// <summary>密度面に、実効速度の変化を表す横線を重ねます。</summary>
    public bool ShowSpeedLines { get; init; } = true;

    /// <summary>大型の内蔵再生面で、譜面の隣にBGAを表示します。</summary>
    public bool ShowBga { get; init; } = true;

    /// <summary>BGA枠の縦横比です。既定は正方形です。</summary>
    public PlaybackViewerBgaAspect BgaAspect { get; init; }

    /// <summary>譜面に対するBGAの位置です。既定は右です。</summary>
    public PlaybackViewerBgaPosition BgaPosition { get; init; }

    /// <summary>両枠の外側を覆う黒の透明度です。0は黒、100は完全な透過です。</summary>
    public double OuterBackgroundTransparency { get; init; } = 50;

    /// <summary>読込み時の有効範囲と操作で受け入れる値を揃えます。</summary>
    internal PlaybackViewerPreferences Normalize() => this with
    {
        Chart = Chart?.Normalize() ?? Default.Chart,
        Skins = Skins.Normalize(),
        SeekDisplay = Enum.IsDefined(SeekDisplay) ? SeekDisplay : Default.SeekDisplay,
        BgaAspect = Enum.IsDefined(BgaAspect) ? BgaAspect : Default.BgaAspect,
        BgaPosition = Enum.IsDefined(BgaPosition) ? BgaPosition : Default.BgaPosition,
        OuterBackgroundTransparency = double.IsFinite(OuterBackgroundTransparency)
            ? Math.Clamp(OuterBackgroundTransparency, 0, 100)
            : Default.OuterBackgroundTransparency,
    };
}
