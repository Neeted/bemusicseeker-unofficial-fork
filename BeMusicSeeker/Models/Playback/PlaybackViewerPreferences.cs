#nullable enable
using System;
using System.Text.Json.Serialization;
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

/// <summary>内蔵の譜面・BGA・シークの表示に適用する全曲共通の設定です。</summary>
internal sealed record PlaybackViewerPreferences
{
    /// <summary>個別設定のない場合と既定値への復帰で用いる設定です。</summary>
    internal static PlaybackViewerPreferences Default { get; } = new();

    /// <summary>各軸の速度を含む譜面面の表示設定です。</summary>
    public PlaybackChartViewerSettings Chart { get; init; } = PlaybackChartViewerSettings.Default;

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
        Chart = Chart?.Normalize() ?? PlaybackChartViewerSettings.Default,
        SeekDisplay = Enum.IsDefined(SeekDisplay) ? SeekDisplay : Default.SeekDisplay,
        BgaAspect = Enum.IsDefined(BgaAspect) ? BgaAspect : Default.BgaAspect,
        BgaPosition = Enum.IsDefined(BgaPosition) ? BgaPosition : Default.BgaPosition,
        OuterBackgroundTransparency = double.IsFinite(OuterBackgroundTransparency)
            ? Math.Clamp(OuterBackgroundTransparency, 0, 100)
            : Default.OuterBackgroundTransparency,
    };
}
