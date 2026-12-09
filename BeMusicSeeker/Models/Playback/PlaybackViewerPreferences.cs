#nullable enable
using System;
namespace BeMusicSeeker.Models;

/// <summary>内蔵の譜面・BGA・シークの表示に適用する全曲共通の設定です。</summary>
internal sealed record PlaybackViewerPreferences
{
    /// <summary>個別設定のない場合と既定値への復帰で用いる設定です。</summary>
    internal static PlaybackViewerPreferences Default { get; } = new();

    /// <summary>各軸の速度を含む譜面面の表示設定です。</summary>
    public PlaybackChartViewerSettings Chart { get; init; } = PlaybackChartViewerSettings.Default;

    /// <summary>シークの背面にノーツ密度を表示します。既定はオンです。</summary>
    public bool UseDensity { get; init; } = true;

    /// <summary>密度面に、実効速度の変化を表す横線を重ねます。</summary>
    public bool ShowSpeedLines { get; init; } = true;

    /// <summary>大型の内蔵再生面で、譜面の隣にBGAを表示します。</summary>
    public bool ShowBga { get; init; } = true;

    /// <summary>BGAの枠に16:9を使います。既定は正方形です。</summary>
    public bool WidescreenBga { get; init; }

    /// <summary>BGAを譜面の左に置きます。</summary>
    public bool SwapBga { get; init; }

    /// <summary>両枠の外側を覆う黒の透明度です。0は黒、100は完全な透過です。</summary>
    public double OuterBackgroundTransparency { get; init; } = 50;

    /// <summary>読込み時の有効範囲と操作で受け入れる値を揃えます。</summary>
    internal PlaybackViewerPreferences Normalize() => this with
    {
        Chart = Chart?.Normalize() ?? PlaybackChartViewerSettings.Default,
        OuterBackgroundTransparency = double.IsFinite(OuterBackgroundTransparency)
            ? Math.Clamp(OuterBackgroundTransparency, 0, 100)
            : Default.OuterBackgroundTransparency,
    };
}
