namespace BeMusicSeeker.Models;

/// <summary>譜面の自動収集中に実際に進行している作業の段階です。</summary>
internal enum PlaylistCollectionStage
{
    /// <summary>入手先を照会中です。</summary>
    Lookup,

    /// <summary>一つの取得元からファイルを転送中です。</summary>
    Download,

    /// <summary>導入先を推定中です。</summary>
    Estimate,

    /// <summary>パッケージまたは差分を導入中です。</summary>
    Install
}

/// <summary>収集の親に属する一つの実作業の事実です。複数の譜面で共有する転送は一件です。</summary>
/// <param name="Key">同じ操作内でこの作業を識別するキー。</param>
/// <param name="Stage">進行中の段階。</param>
/// <param name="Source">取得元のサービス名やホストなどの表示名。</param>
/// <param name="DisplayName">ファイル名や譜面名などの対象。</param>
/// <param name="ReceivedBytes">現在の転送で受信済みのバイト数。</param>
/// <param name="TotalBytes">宣言された転送サイズ。不明の場合は null。</param>
internal sealed record PlaylistCollectionActivity(
    string Key, PlaylistCollectionStage Stage, string Source, string DisplayName, long ReceivedBytes = 0, long? TotalBytes = null);
