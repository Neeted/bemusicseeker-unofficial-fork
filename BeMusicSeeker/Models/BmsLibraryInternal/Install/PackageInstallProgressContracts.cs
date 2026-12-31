using System;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 投入元の処理から導入結果の反映まで、ゲージの単位を切り替える工程です。
/// </summary>
internal enum PackageInstallProgressKind
{
    SourceProcessed,
    ArchiveExtractStarted,
    Prepare,
    Discover,
    Classify,
    InstallNew,
    Estimate,
    InstallEstimated,
    Apply,
    Rescan,
    Analyze,
    FinalizeInstall
}

/// <summary>
/// 導入の一工程で観測した進捗です。前の工程の件数や対象を引き継ぎません。
/// </summary>
/// <param name="Kind">実行中の工程。</param>
/// <param name="Path">対象のパスまたは表示名。</param>
/// <param name="Index">工程内の処理済み数。書庫の展開開始だけは1から始まる対象番号。</param>
/// <param name="Total">同じ単位の総数。未確定の場合は0。</param>
/// <param name="Destination">配置中の導入先パス。配置以外では空文字列。</param>
internal readonly record struct PackageInstallProgressUpdate(
    PackageInstallProgressKind Kind,
    string Path,
    int Index,
    int Total,
    string Destination = "")
{
    internal static PackageInstallProgressUpdate SourceProcessed() =>
        new(PackageInstallProgressKind.SourceProcessed, string.Empty, 0, 0);

    /// <summary>展開対象の投入元について、同じ単位の処理済み数と総数を返します。</summary>
    internal static PackageInstallProgressUpdate SourceProcessed(string path, int processed, int total) =>
        new(PackageInstallProgressKind.SourceProcessed, path, processed, total);

    internal static PackageInstallProgressUpdate ArchiveExtractStarted(
        string path,
        int index,
        int total) =>
        new(
            PackageInstallProgressKind.ArchiveExtractStarted,
            path ?? string.Empty,
            Math.Max(0, index),
            Math.Max(0, total));
}

/// <summary>
/// Narrow, non-blocking package-install progress producer boundary.
/// Implementations must treat an update as best effort and never use it to
/// change the durable mutation result.
/// </summary>
internal interface IPackageInstallProgressWriter
{
    void TryWrite(PackageInstallProgressUpdate update);
}

/// <summary>フォルダ自動改名の進捗が示す段階です。</summary>
internal enum FolderAutoRenameProgressPhase
{
    /// <summary>名前と移動先を調べ、変更対象を確定しています。変更不要のフォルダも件数に含みます。</summary>
    Checking,

    /// <summary>確定した計画を順に処理しています。変更不要のフォルダは件数に含みません。</summary>
    Renaming,

    /// <summary>改名したフォルダをライブラリへ反映しています。件数を持ちません。</summary>
    Applying,
}

/// <summary>フォルダ自動改名の一時点の進捗です。</summary>
/// <param name="TotalCount">段階内の総数。0は総数が未確定か、件数を持たない段階を表します。</param>
/// <param name="ProcessedCount">段階内で処理を終えた件数。</param>
/// <param name="CurrentPath">直前に処理したフォルダ。</param>
/// <param name="Phase">件数が属する段階。</param>
internal readonly record struct FolderAutoRenameProgressUpdate(
    int TotalCount,
    int ProcessedCount,
    string CurrentPath,
    FolderAutoRenameProgressPhase Phase = FolderAutoRenameProgressPhase.Renaming)
{
    /// <summary>総数が未確定の確認中を表す値を返します。</summary>
    internal static FolderAutoRenameProgressUpdate CheckingWithoutTotal => new(0, 0, string.Empty, FolderAutoRenameProgressPhase.Checking);

    /// <summary>ライブラリへの反映中を表す値を返します。</summary>
    internal static FolderAutoRenameProgressUpdate Applying => new(0, 0, string.Empty, FolderAutoRenameProgressPhase.Applying);

    internal FolderAutoRenameProgressUpdate Normalize()
    {
        int normalizedTotal = Math.Max(0, TotalCount);
        return new FolderAutoRenameProgressUpdate(
            normalizedTotal,
            Math.Max(0, Math.Min(ProcessedCount, normalizedTotal)),
            CurrentPath ?? string.Empty,
            Phase);
    }
}

/// <summary>
/// Narrow, non-blocking folder auto-rename progress producer boundary.
/// </summary>
internal interface IFolderAutoRenameProgressWriter
{
    void TryWrite(FolderAutoRenameProgressUpdate update);
}
