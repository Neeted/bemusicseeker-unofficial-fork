#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Runtime;

namespace BeMusicSeeker;

/// <summary>製品プロセスが所有する一つの管理一時セッションへの入口です。</summary>
/// <remarks>管理ルートの確定と確定結果は <see cref="TemporaryDirectorySession"/> が持ちます。この窓口は入口と中継だけを担当し、状態を持ちません。</remarks>
public static class TempDirectoryPublisher
{
    // ファクトリーではI/Oも例外もなく、Lazyに失敗を記憶させない。確定は起動時の入口または最初の取得で行う。
    private static readonly Lazy<TemporaryDirectorySession> Session = new(
        () => new TemporaryDirectorySession(ApplicationPathPolicy.Current.TempDirectory));

    /// <summary>用途未指定の独立した管理一時ディレクトリを作ります。</summary>
    public static string Get() => Session.Value.Get("work");

    /// <summary>指定用途の管理一時ディレクトリを、生存leaseの確立後に返します。終了開始後は取得できません。</summary>
    public static string Get(string? purpose) => Session.Value.Get(purpose);

    /// <summary>管理子の確定したパスを、セッションの確立・子の作成より前に照合して取得します。</summary>
    internal static string Get(string? purpose, Action<string> validateLocation)
        => Session.Value.Get(purpose, validateLocation);

    /// <summary>現在のプロセスのセッション配下かを判定します。</summary>
    public static bool IsManagedPath(string? path) => Session.Value.IsManagedPath(path);

    /// <summary>現在のプロセスの管理一時パスだけを削除し、通常の削除失敗は警告先へ通知します。</summary>
    public static bool TryDeleteManagedPath(string? path, Action<string>? logInfo = null, Action<string, Exception>? logWarning = null)
        => Session.Value.TryDeleteManagedPath(path, logInfo, logWarning);

    /// <summary>
    /// 起動時の入口です。利用者設定の指定フォルダーを同期的に受け取り、管理ルートの確定と、必要なら過去のセッションの回収を開始します。
    /// </summary>
    /// <remarks>最初の取得より前に一度だけ呼びます。先に確定していた場合、指定フォルダーは適用されません。</remarks>
    /// <returns>確定と回収の実処理の完了。</returns>
    internal static Task StartAsync(string? configuredFolder, bool cleanUpStaleSessions, Action<string>? logInfo = null, Action<string, Exception>? logWarning = null)
        => Session.Value.StartAsync(configuredFolder, logInfo, logWarning, cleanUpStaleSessions);

    /// <summary>起動時の確定と回収の実完了です。起動時の入口を通らない構成では完了済みで、一時領域を作りません。</summary>
    internal static Task StartupCompletion => Session.IsValueCreated ? Session.Value.StartupCompletion : Task.CompletedTask;

    /// <summary>保留から外して残した入力を、同じ起動中の手動削除の対象として記録します。</summary>
    internal static void ReleaseWorkFolder(string path) => Session.Value.ReleaseWorkFolder(path);

    /// <summary>保留が参照しない、手動削除の対象の作業フォルダを列挙します。</summary>
    internal static IReadOnlyList<string> FindUnreferencedWorkFolders(IReadOnlyCollection<string> referencedPaths)
        => Session.Value.FindUnreferencedWorkFolders(referencedPaths);

    /// <summary>列挙済みの作業フォルダを完全に削除し、削除数と失敗を返します。</summary>
    internal static TemporaryFolderCleanupResult DeleteWorkFolders(IEnumerable<string> folders, Action<string, Exception>? logWarning = null)
        => Session.Value.DeleteWorkFolders(folders, logWarning);

    /// <summary>プロセスで確定した管理ルートと、フォールバックの原因を返します。確定までは完了しません。</summary>
    internal static Task<TemporaryDirectoryResolution> ResolutionAsync() => Session.Value.Resolution;

    /// <summary>新しい取得を停止し、確定と開始済み回収を待って現在のセッションを解放します。繰返し呼出しは同じ完了を返します。</summary>
    /// <param name="keepSessionFiles">真なら、現在のセッションに残っているファイルを次回起動後も使えるように残します。</param>
    /// <param name="logWarning">削除できないパスと原因を報告する処理。</param>
    public static Task RemoveAllAsync(Action<string, Exception>? logWarning = null, bool keepSessionFiles = false)
        => Session.Value.RemoveAllAsync(logWarning, keepSessionFiles);

    /// <summary>全利用者の終端後、生成済みの管理一時セッションだけを実処理の完了まで回収します。</summary>
    /// <remarks>未使用のmoduleで一時領域を作りません。新しい取得との競合は呼出側の寿命境界で除外します。</remarks>
    internal static Task RemoveAllIfInitializedAsync(Action<string, Exception>? logWarning = null)
        => Session.IsValueCreated ? Session.Value.RemoveAllAsync(logWarning) : Task.CompletedTask;
}
