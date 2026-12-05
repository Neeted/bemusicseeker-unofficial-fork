using System;
using System.Collections.Generic;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.Models;

/// <summary>
/// URL 取得・自動導入 workflow が一回の操作で参照する設定値です。
/// </summary>
internal sealed class PlaylistUrlAcquisitionOptionsSnapshot
{
    internal bool ScanBmsFilesOnStartup { get; init; }

    internal bool AutoInstall { get; init; }

    internal bool ShouldAutoInstall => ScanBmsFilesOnStartup && AutoInstall;

    /// <summary>譜面・アーカイブ1ファイルの上限（バイト）です。宣言長と実受信量を、それぞれこの値と比べます。</summary>
    internal long MaxFileSizeBytes { get; init; } = Settings.UrlDownloadMaxFileSizeMiBRange.Default * BytesPerMiB;

    /// <summary>配布リンクを探す1文書の上限（バイト）です。宣言長と伸張後の実受信量を、それぞれこの値と比べます。</summary>
    internal int MaxPageSizeBytes { get; init; } = Settings.UrlDownloadPageLimitMiBRange.Default * (int)BytesPerMiB;

    /// <summary>ヘッダー待ちと、本文の一回の読取りごとの無受信を切る期間です。</summary>
    internal TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(Settings.UrlDownloadIdleTimeoutSecondsRange.Default);

    /// <summary>選択した本体・差分URLの一括取り込みに適用する並列数です。</summary>
    internal int ManualImportConcurrency { get; init; } = Settings.PlaylistUrlImportConcurrencyRange.Default;

    /// <summary>BMS自動収集全体に適用する並列数です。</summary>
    internal int CollectionConcurrency { get; init; } = Settings.BmsCollectionConcurrencyRange.Default;

    /// <summary>同じホストへ同時に送る要求の上限です。<c>api.bmssearch.net</c> はこの値にかかわらず同時1です。</summary>
    internal int HostConcurrency { get; init; } = Settings.UrlDownloadHostConcurrencyRange.Default;

    /// <summary><c>api.bmssearch.net</c> への送信開始の間隔です。Zeroは間隔を空けません。他のホストには適用しません。</summary>
    internal TimeSpan BmsSearchRequestInterval { get; init; } = TimeSpan.FromMilliseconds(Settings.BmsSearchRequestIntervalMillisecondsRange.Default);

    /// <summary>優先順に並んだ有効なBMS自動収集元の識別子です。全件無効の場合は空です。</summary>
    internal IReadOnlyList<string> EnabledCollectionSources { get; init; } = BmsCollectionSource.EnabledIds(BmsCollectionSource.DefaultSetting);

    private const long BytesPerMiB = 1024L * 1024L;

    internal static PlaylistUrlAcquisitionOptionsSnapshot CreateCurrent(Settings settings)
    {
        if (settings == null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        return new PlaylistUrlAcquisitionOptionsSnapshot
        {
            ScanBmsFilesOnStartup = settings.ScanBmsFilesOnStartup,
            AutoInstall = settings.AutoInstall,
            MaxFileSizeBytes = settings.UrlDownloadMaxFileSizeMiB * BytesPerMiB,
            MaxPageSizeBytes = settings.UrlDownloadPageLimitMiB * (int)BytesPerMiB,
            IdleTimeout = TimeSpan.FromSeconds(settings.UrlDownloadIdleTimeoutSeconds),
            ManualImportConcurrency = settings.PlaylistUrlImportConcurrency,
            CollectionConcurrency = settings.BmsCollectionConcurrency,
            HostConcurrency = settings.UrlDownloadHostConcurrency,
            BmsSearchRequestInterval = TimeSpan.FromMilliseconds(settings.BmsSearchRequestIntervalMilliseconds),
            EnabledCollectionSources = BmsCollectionSource.EnabledIds(settings.BmsCollectionSources)
        };
    }
}
