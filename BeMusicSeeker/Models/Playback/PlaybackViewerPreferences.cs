#nullable enable
namespace BeMusicSeeker.Models;

/// <summary>譜面画面と既存シークの表示にだけ適用する共通設定です。</summary>
internal sealed record PlaybackViewerPreferences
{
    /// <summary>個別設定のない場合と既定値への復帰で用いる設定です。</summary>
    internal static PlaybackViewerPreferences Default { get; } = new();

    /// <summary>各軸の速度を含む譜面面の表示設定です。</summary>
    public PlaybackChartViewerSettings Chart { get; init; } = PlaybackChartViewerSettings.Default;

    /// <summary>標準シークの背面にノーツ密度を表示します。</summary>
    public bool UseDensity { get; init; }
}
