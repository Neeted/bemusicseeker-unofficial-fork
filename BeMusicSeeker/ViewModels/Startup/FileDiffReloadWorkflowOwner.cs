using System;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>受理済みの差分再読込みと局所出力の変更不能な要求です。</summary>
internal sealed class FileDiffReloadRequest
{
    /// <summary>今回の検索範囲・走査警告の受渡し先と、呼出元が保持するL/P権限を捕捉します。</summary>
    /// <param name="reason">通常出力基点の表記変更を反映するときの診断理由。</param>
    /// <param name="capability">実モデルを更新する呼出元が全必須処理の実終端まで保持する権限。</param>
    /// <param name="warningObserver">今回の走査警告を親解放後の通知へ持ち出す局所境界。</param>
    /// <param name="searchRoots">設定確定後に捕捉した最終実検索範囲。同値再確定も通常の差分として渡します。</param>
    internal FileDiffReloadRequest(string reason, LibraryFileMutationCapability capability = null,
        Action<LibraryScanWarning> warningObserver = null, Lr2SearchRootSnapshot searchRoots = null)
    {
        Reason = reason ?? string.Empty;
        Capability = capability;
        WarningObserver = warningObserver;
        SearchRoots = searchRoots;
    }

    /// <summary>設定確定後に捕捉した最終実検索範囲。通常再読込みは最新登録から捕捉します。</summary>
    internal Lr2SearchRootSnapshot SearchRoots { get; }

    /// <summary>この操作だけの走査警告を、親解放後に通知する呼出元へ渡します。</summary>
    internal Action<LibraryScanWarning> WarningObserver { get; }

    /// <summary>受理済み差分と局所出力が借用する生存権限です。</summary>
    internal LibraryFileMutationCapability Capability { get; }

    /// <summary>局所出力を反映するときの診断理由です。</summary>
    internal string Reason { get; }
}

/// <summary>差分更新、採用した通常出力基点の局所反映、参照更新を順に完了させます。</summary>
internal sealed class FileDiffReloadWorkflowOwner
{
    private readonly Func<FileDiffReloadRequest, Task<LibraryFileInitializationResult>> reloadFileDiff;
    private readonly Func<FileDiffReloadRequest, (string Previous, string Current), Task> synchronizeNormalOutputBasePathChange;
    private readonly Func<Task> applyPlaylistReferences;

    /// <summary>差分、変更した管理出力、参照の実Task境界を接続します。</summary>
    /// <param name="reloadFileDiff">差分と局所確定結果を返す実処理。</param>
    /// <param name="synchronizeNormalOutputBasePathChange">走査が採用した基点の表記変更を受理済みPで反映する境界。</param>
    /// <param name="applyPlaylistReferences">参照を直接反映する境界。</param>
    internal FileDiffReloadWorkflowOwner(
        Func<FileDiffReloadRequest, Task<LibraryFileInitializationResult>> reloadFileDiff,
        Func<FileDiffReloadRequest, (string Previous, string Current), Task> synchronizeNormalOutputBasePathChange,
        Func<Task> applyPlaylistReferences)
    {
        this.reloadFileDiff = reloadFileDiff ?? throw new ArgumentNullException(nameof(reloadFileDiff));
        this.synchronizeNormalOutputBasePathChange = synchronizeNormalOutputBasePathChange
            ?? throw new ArgumentNullException(nameof(synchronizeNormalOutputBasePathChange));
        this.applyPlaylistReferences = applyPlaylistReferences ?? throw new ArgumentNullException(nameof(applyPlaylistReferences));
    }

    /// <summary>
    /// 受理済み差分を適用し、走査が採用した基点の表記変更は保護付き部分解除でも同じPで反映します。
    /// 局所出力の成功後に参照の実終端を待ちます。失敗と取消は呼出元へ伝播します。
    /// </summary>
    /// <returns>すべての必須処理を待ってから返す今回のファイル確定結果。</returns>
    internal async Task<LibraryFileInitializationResult> ReloadAsync(FileDiffReloadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        LibraryFileInitializationResult fileResult = await reloadFileDiff(request).ConfigureAwait(false);
        if (fileResult.NormalOutputBasePathChange is { } pathChange)
        {
            await synchronizeNormalOutputBasePathChange(request, pathChange).ConfigureAwait(false);
        }
        await applyPlaylistReferences().ConfigureAwait(false);
        return fileResult;
    }
}
