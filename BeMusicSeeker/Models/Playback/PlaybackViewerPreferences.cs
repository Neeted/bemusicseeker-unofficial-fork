#nullable enable
namespace BeMusicSeeker.Models;

/// <summary>内蔵の譜面・BGA・シークの表示に適用する全曲共通の設定です。</summary>
internal sealed record PlaybackViewerPreferences
{
    /// <summary>個別設定のない場合と既定値への復帰で用いる設定です。</summary>
    internal static PlaybackViewerPreferences Default { get; } = new();

    /// <summary>各軸の速度を含む譜面面の表示設定です。</summary>
    public PlaybackChartViewerSettings Chart { get; init; } = PlaybackChartViewerSettings.Default;

    /// <summary>標準シークの背面にノーツ密度を表示します。</summary>
    public bool UseDensity { get; init; }

    /// <summary>大型の内蔵再生面で、譜面の右側にBGAを表示します。</summary>
    public bool ShowBga { get; init; } = true;
}
