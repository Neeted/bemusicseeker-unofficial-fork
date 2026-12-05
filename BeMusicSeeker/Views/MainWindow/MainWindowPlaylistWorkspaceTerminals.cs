using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>
/// Provides the typed subscription boundary for playlist URL-install presentation requests.
/// </summary>
internal interface IMainWindowPlaylistUrlInstallTreeExpansionEventSource
{
    /// <summary>
    /// Subscribes one shell presentation callback.
    /// </summary>
    /// <param name="handler">The shell callback to invoke when the owner publishes completion.</param>
    void Subscribe(Action handler);

    /// <summary>
    /// Removes one previously subscribed shell presentation callback.
    /// </summary>
    /// <param name="handler">The shell callback to remove.</param>
    void Unsubscribe(Action handler);
}

/// <summary>
/// Adapts the existing playlist-workspace completion event to the shell's narrow subscription boundary.
/// </summary>
internal sealed class MainWindowPlaylistUrlInstallTreeExpansionEventSource
    : IMainWindowPlaylistUrlInstallTreeExpansionEventSource
{
    private readonly PlaylistWorkspaceViewModel playlistWorkspace;

    /// <summary>
    /// Initializes the adapter over one existing playlist workspace owner.
    /// </summary>
    /// <param name="playlistWorkspace">The workspace that owns completion publication.</param>
    internal MainWindowPlaylistUrlInstallTreeExpansionEventSource(
        PlaylistWorkspaceViewModel playlistWorkspace)
    {
        this.playlistWorkspace = playlistWorkspace
            ?? throw new ArgumentNullException(nameof(playlistWorkspace));
    }

    /// <inheritdoc />
    public void Subscribe(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        playlistWorkspace.PlaylistUrlInstallTreeExpansionRequested += handler;
    }

    /// <inheritdoc />
    public void Unsubscribe(Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        playlistWorkspace.PlaylistUrlInstallTreeExpansionRequested -= handler;
    }
}

/// <summary>
/// Provides the shell's best-effort foreground terminal after a successful playlist navigation.
/// </summary>
internal sealed class MainWindowForegroundTerminal
{
    private readonly Func<WindowState> readWindowState;

    private readonly Action restoreWindow;

    private readonly Func<bool> activateWindow;

    private readonly Func<bool> focusWindow;

    /// <summary>
    /// Initializes the foreground terminal over the shell's presentation operations.
    /// </summary>
    /// <param name="readWindowState">Reads the current shell state.</param>
    /// <param name="restoreWindow">Restores a minimized shell to its normal state.</param>
    /// <param name="activateWindow">Attempts to activate the shell.</param>
    /// <param name="focusWindow">Attempts to focus the shell.</param>
    internal MainWindowForegroundTerminal(
        Func<WindowState> readWindowState,
        Action restoreWindow,
        Func<bool> activateWindow,
        Func<bool> focusWindow)
    {
        this.readWindowState = readWindowState
            ?? throw new ArgumentNullException(nameof(readWindowState));
        this.restoreWindow = restoreWindow
            ?? throw new ArgumentNullException(nameof(restoreWindow));
        this.activateWindow = activateWindow
            ?? throw new ArgumentNullException(nameof(activateWindow));
        this.focusWindow = focusWindow
            ?? throw new ArgumentNullException(nameof(focusWindow));
    }

    /// <summary>
    /// Restores a minimized shell, then makes one best-effort activation and focus attempt.
    /// Presentation failures do not roll back the already-applied navigation.
    /// </summary>
    internal void FocusMainWindow()
    {
        try
        {
            if (readWindowState() == WindowState.Minimized)
            {
                restoreWindow();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        try
        {
            _ = activateWindow();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        try
        {
            _ = focusWindow();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// Creates the production terminal over the main shell's WPF state and activation methods.
    /// </summary>
    /// <param name="owner">The main shell to restore, activate, and focus.</param>
    /// <returns>A foreground terminal bound to the supplied shell.</returns>
    internal static MainWindowForegroundTerminal Create(Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return new MainWindowForegroundTerminal(
            () => owner.WindowState,
            () => owner.WindowState = WindowState.Normal,
            owner.Activate,
            owner.Focus);
    }
}

/// <summary>
/// Provides the narrow playlist-workspace terminals used by compiled MainWindow routes.
/// </summary>
internal sealed class MainWindowPlaylistWorkspaceTerminals
{
    /// <summary>プレイリスト操作の既存所有者へ接続する画面終端を束ねます。</summary>
    /// <param name="entryRemoval">エントリー削除の終端。</param>
    /// <param name="tableLevelOverwrite">表レベル上書きの終端。</param>
    /// <param name="tableRemoval">表削除の終端。</param>
    /// <param name="urlAcquisition">譜面配布URL取得の終端。</param>
    /// <param name="urlInstallTreeExpansionEventSource">取得完了通知の発行元。</param>
    /// <param name="urlInstallTreeExpansion">取得完了後のツリー展開。</param>
    /// <param name="tablesReload">表全体の再取得。</param>
    internal MainWindowPlaylistWorkspaceTerminals(
        MainWindowPlaylistEntryRemovalTerminal entryRemoval,
        MainWindowPlaylistTableLevelOverwriteTerminal tableLevelOverwrite,
        MainWindowPlaylistTableRemovalTerminal tableRemoval,
        MainWindowPlaylistUrlAcquisitionTerminal urlAcquisition,
        IMainWindowPlaylistUrlInstallTreeExpansionEventSource urlInstallTreeExpansionEventSource,
        MainWindowPlaylistUrlInstallTreeExpansionTerminal urlInstallTreeExpansion,
        MainWindowPlaylistTablesReloadTerminal tablesReload)
    {
        EntryRemoval = entryRemoval ?? throw new ArgumentNullException(nameof(entryRemoval));
        TableLevelOverwrite = tableLevelOverwrite
            ?? throw new ArgumentNullException(nameof(tableLevelOverwrite));
        TableRemoval = tableRemoval ?? throw new ArgumentNullException(nameof(tableRemoval));
        UrlAcquisition = urlAcquisition ?? throw new ArgumentNullException(nameof(urlAcquisition));
        UrlInstallTreeExpansionEventSource = urlInstallTreeExpansionEventSource
            ?? throw new ArgumentNullException(nameof(urlInstallTreeExpansionEventSource));
        UrlInstallTreeExpansion = urlInstallTreeExpansion
            ?? throw new ArgumentNullException(nameof(urlInstallTreeExpansion));
        TablesReload = tablesReload ?? throw new ArgumentNullException(nameof(tablesReload));
    }

    /// <summary>
    /// Gets the playlist-entry removal terminal.
    /// </summary>
    internal MainWindowPlaylistEntryRemovalTerminal EntryRemoval { get; }

    /// <summary>
    /// Gets the playlist-table level overwrite terminal.
    /// </summary>
    internal MainWindowPlaylistTableLevelOverwriteTerminal TableLevelOverwrite { get; }

    /// <summary>
    /// Gets the playlist-table removal terminal.
    /// </summary>
    internal MainWindowPlaylistTableRemovalTerminal TableRemoval { get; }

    /// <summary>
    /// Gets the playlist URL acquisition terminal.
    /// </summary>
    internal MainWindowPlaylistUrlAcquisitionTerminal UrlAcquisition { get; }

    /// <summary>
    /// Gets the typed owner completion-event source used by shell subscription wiring.
    /// </summary>
    internal IMainWindowPlaylistUrlInstallTreeExpansionEventSource UrlInstallTreeExpansionEventSource { get; }

    /// <summary>
    /// Gets the install-tree expansion presentation terminal.
    /// </summary>
    internal MainWindowPlaylistUrlInstallTreeExpansionTerminal UrlInstallTreeExpansion { get; }

    /// <summary>
    /// Gets the playlist-root table reload terminal.
    /// </summary>
    internal MainWindowPlaylistTablesReloadTerminal TablesReload { get; }

    /// <summary>
    /// Creates terminals that delegate directly to the existing playlist workspace owners.
    /// </summary>
    /// <param name="viewModel">The shell view model that owns playlist workspace behavior.</param>
    /// <param name="installTreeExpansion">Presentation action invoked after URL-install completion.</param>
    /// <returns>A bundle preserving the existing owner routes.</returns>
    internal static MainWindowPlaylistWorkspaceTerminals Create(
        MainWindowViewModel viewModel,
        Action installTreeExpansion)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPlaylistWorkspaceTerminals(
            new MainWindowPlaylistEntryRemovalTerminal(
                viewModel.PlaylistWorkspace.DeleteSelectedEntriesAsync),
            new MainWindowPlaylistTableLevelOverwriteTerminal(
                viewModel.PlaylistWorkspace.PlaylistTableLevelOverwriteWorkflow.OverwriteAsync),
            new MainWindowPlaylistTableRemovalTerminal(
                viewModel.PlaylistWorkspace.PlaylistRemovalWorkflow.RemoveTreeTableAsync),
            new MainWindowPlaylistUrlAcquisitionTerminal(
                viewModel.PlaylistWorkspace.RunSinglePlaylistUrlAsync,
                viewModel.PlaylistWorkspace.RunPlaylistUrlActionAsync,
                viewModel.PlaylistWorkspace.RunPlaylistExternalPackageLookupAsync,
                viewModel.PlaylistWorkspace.CapturePlaylistUrlContextMenuAvailability),
            new MainWindowPlaylistUrlInstallTreeExpansionEventSource(
                viewModel.PlaylistWorkspace),
            new MainWindowPlaylistUrlInstallTreeExpansionTerminal(
                installTreeExpansion ?? throw new ArgumentNullException(nameof(installTreeExpansion))),
            MainWindowPlaylistTablesReloadTerminal.Create(viewModel));
    }
}

/// <summary>
/// 未所持行の右クリックメニューの「本体候補」を、候補の算出と、候補フォルダのエクスプローラー起動へ接続します。
/// 起動はライブラリのフォルダツリーの「エクスプローラーで開く」と同じく、構成が注入するフォルダの存在確認と起動の関数を使い、
/// 不在のフォルダでは何もせず、起動結果は破棄します。
/// </summary>
internal sealed class MainWindowPlaylistBaseCandidateTerminal
{
    private readonly Func<object, IReadOnlyList<BaseCandidate>> captureCandidates;

    private readonly Func<string, bool> directoryExists;

    private readonly Func<string, ExplorerOpenResult> openDirectory;

    /// <summary>候補の算出とフォルダを開く関数を接続します。</summary>
    /// <param name="captureCandidates">メニューを開いた行の候補を、現在の索引から返す関数。</param>
    /// <param name="directoryExists">フォルダの存在確認。</param>
    /// <param name="openDirectory">フォルダをエクスプローラーで開く関数。</param>
    internal MainWindowPlaylistBaseCandidateTerminal(
        Func<object, IReadOnlyList<BaseCandidate>> captureCandidates,
        Func<string, bool> directoryExists,
        Func<string, ExplorerOpenResult> openDirectory)
    {
        this.captureCandidates = captureCandidates ?? throw new ArgumentNullException(nameof(captureCandidates));
        this.directoryExists = directoryExists ?? throw new ArgumentNullException(nameof(directoryExists));
        this.openDirectory = openDirectory ?? throw new ArgumentNullException(nameof(openDirectory));
    }

    /// <summary>メニューを開いた行の本体候補（最大5件）を返します。</summary>
    internal IReadOnlyList<BaseCandidate> Capture(object contextRow) => captureCandidates(contextRow);

    /// <summary>候補のフォルダを、そのパスのまま開きます。存在しなければ何もしません。</summary>
    internal void OpenFolder(string path)
    {
        if (!directoryExists(path)) { return; }
        openDirectory(path);
    }

    /// <summary>ワークスペースの候補算出と、構成が注入するのと同じ存在確認・起動の窓口へ接続した端末を作ります。</summary>
    internal static MainWindowPlaylistBaseCandidateTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPlaylistBaseCandidateTerminal(
            viewModel.PlaylistWorkspace.CaptureBaseCandidates,
            LongPathFileSystem.DirectoryExists,
            path => viewModel.ExternalShellGateway.OpenDirectory(path));
    }
}

/// <summary>
/// Narrows the compiled playlist-root reload click to the existing view-model route.
/// </summary>
internal sealed class MainWindowPlaylistTablesReloadTerminal
{
    private readonly Func<Task> reloadTablesAsync;

    /// <summary>
    /// Initializes the playlist-root reload terminal.
    /// </summary>
    /// <param name="reloadTablesAsync">The existing initialized table-reload route.</param>
    internal MainWindowPlaylistTablesReloadTerminal(Func<Task> reloadTablesAsync)
    {
        this.reloadTablesAsync = reloadTablesAsync
            ?? throw new ArgumentNullException(nameof(reloadTablesAsync));
    }

    /// <summary>
    /// Runs one playlist-root table reload request.
    /// </summary>
    /// <returns>The existing reload operation task.</returns>
    internal Task ReloadAsync() => reloadTablesAsync();

    /// <summary>
    /// Creates the default terminal backed by the shell's typed reload route.
    /// </summary>
    /// <param name="viewModel">The shell view model that owns reload orchestration.</param>
    /// <returns>A terminal that delegates to the existing reload route.</returns>
    internal static MainWindowPlaylistTablesReloadTerminal Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return new MainWindowPlaylistTablesReloadTerminal(viewModel.ReloadTablesAsync);
    }
}

/// <summary>
/// URLセルクリックと右クリック操作をプレイリストワークスペースの別々の入口へ渡します。
/// </summary>
internal sealed class MainWindowPlaylistUrlAcquisitionTerminal
{
    private readonly Func<object, bool, Task> runSinglePlaylistUrlAsync;

    private readonly Func<IReadOnlyList<object>, bool, Task> runPlaylistUrlActionAsync;

    private readonly Func<IReadOnlyList<object>, Task> runExternalPackageLookupAsync;

    private readonly Func<object, IReadOnlyList<object>, PlaylistUrlContextMenuAvailability> captureAvailability;

    /// <summary>
    /// URLセルクリックと右クリックを、それぞれのワークスペース入口へ接続します。
    /// </summary>
    /// <param name="runSinglePlaylistUrlAsync">自動取得条件を判定する単体URLセルの入口。</param>
    /// <param name="runPlaylistUrlActionAsync">有効行の固定スナップショットを受け取る入口。</param>
    /// <param name="runExternalPackageLookupAsync">有効行の固定スナップショットを受け取る入口。</param>
    /// <param name="captureAvailability">有効行の範囲に対するメニュー可否の問合せ。</param>
    internal MainWindowPlaylistUrlAcquisitionTerminal(
        Func<object, bool, Task> runSinglePlaylistUrlAsync,
        Func<IReadOnlyList<object>, bool, Task> runPlaylistUrlActionAsync,
        Func<IReadOnlyList<object>, Task> runExternalPackageLookupAsync,
        Func<object, IReadOnlyList<object>, PlaylistUrlContextMenuAvailability> captureAvailability)
    {
        this.runSinglePlaylistUrlAsync = runSinglePlaylistUrlAsync
            ?? throw new ArgumentNullException(nameof(runSinglePlaylistUrlAsync));
        this.runPlaylistUrlActionAsync = runPlaylistUrlActionAsync
            ?? throw new ArgumentNullException(nameof(runPlaylistUrlActionAsync));
        this.runExternalPackageLookupAsync = runExternalPackageLookupAsync
            ?? throw new ArgumentNullException(nameof(runExternalPackageLookupAsync));
        this.captureAvailability = captureAvailability
            ?? throw new ArgumentNullException(nameof(captureAvailability));
    }

    /// <summary>
    /// URLセルのクリックを自動取得条件を持つ既存入口へ渡します。
    /// </summary>
    /// <param name="row">クリックしたセルの行。</param>
    /// <param name="isDiffUrl">差分の列ならtrue。</param>
    /// <returns>所有者の操作終端まで待つTask。</returns>
    internal Task RunSinglePlaylistUrlAsync(object row, bool isDiffUrl)
        => runSinglePlaylistUrlAsync(row, isDiffUrl);

    /// <summary>
    /// 本体・差分の右クリック操作を固定行で渡し、所有者が単体のブラウザー起動と複数行の一括取得を判断します。
    /// </summary>
    /// <param name="rows">画面上の選択順を保った有効行。</param>
    /// <param name="isDiffUrl">差分URLメニューが選択された場合はtrue。</param>
    /// <returns>所有者の操作終端まで待つTask。</returns>
    internal Task RunPlaylistUrlActionAsync(IReadOnlyList<object> rows, bool isDiffUrl)
        => runPlaylistUrlActionAsync(rows ?? throw new ArgumentNullException(nameof(rows)), isDiffUrl);

    /// <summary>
    /// Runs the external-package lookup using the exact effective row snapshot.
    /// </summary>
    /// <param name="rows">画面上の選択順を保った有効行。</param>
    /// <returns>所有者の操作終端まで待つTask。</returns>
    internal Task RunExternalPackageLookupAsync(IReadOnlyList<object> rows)
        => runExternalPackageLookupAsync(rows ?? throw new ArgumentNullException(nameof(rows)));

    /// <summary>
    /// Captures URL-menu availability using the same context row and effective row scope as the shell.
    /// </summary>
    /// <param name="contextRow">The row that opened the menu.</param>
    /// <param name="effectiveRows">The selected-or-context row snapshot.</param>
    /// <returns>The owner's URL-menu availability snapshot.</returns>
    internal PlaylistUrlContextMenuAvailability CaptureAvailability(
        object contextRow,
        IReadOnlyList<object> effectiveRows)
        => captureAvailability(
            contextRow,
            effectiveRows ?? throw new ArgumentNullException(nameof(effectiveRows)));
}

/// <summary>
/// Forwards the workspace URL-install completion signal to the shell's install-tree presentation.
/// </summary>
internal sealed class MainWindowPlaylistUrlInstallTreeExpansionTerminal
{
    private readonly Action expandInstallTree;

    /// <summary>
    /// Initializes the presentation forwarding terminal.
    /// </summary>
    /// <param name="expandInstallTree">Shell presentation action after owner completion.</param>
    internal MainWindowPlaylistUrlInstallTreeExpansionTerminal(Action expandInstallTree)
    {
        this.expandInstallTree = expandInstallTree
            ?? throw new ArgumentNullException(nameof(expandInstallTree));
    }

    /// <summary>
    /// Forwards one completed URL-install expansion request to the shell presentation.
    /// </summary>
    internal void ExpandInstallTree()
        => expandInstallTree();
}

/// <summary>
/// Narrows playlist-entry removal to the existing playlist workspace owner.
/// </summary>
internal sealed class MainWindowPlaylistEntryRemovalTerminal
{
    private readonly Func<IReadOnlyList<object>, Task> deleteSelectedEntriesAsync;

    /// <summary>
    /// Initializes a playlist-entry removal terminal.
    /// </summary>
    /// <param name="deleteSelectedEntriesAsync">Owner operation receiving one selected-row snapshot.</param>
    internal MainWindowPlaylistEntryRemovalTerminal(
        Func<IReadOnlyList<object>, Task> deleteSelectedEntriesAsync)
    {
        this.deleteSelectedEntriesAsync = deleteSelectedEntriesAsync
            ?? throw new ArgumentNullException(nameof(deleteSelectedEntriesAsync));
    }

    /// <summary>
    /// Removes the exact selected-row snapshot through the workspace owner.
    /// </summary>
    /// <param name="selectedRows">The selected playlist-detail rows in table order.</param>
    /// <returns>The owner operation task.</returns>
    internal Task DeleteSelectedEntriesAsync(IReadOnlyList<object> selectedRows)
        => deleteSelectedEntriesAsync(
            selectedRows ?? throw new ArgumentNullException(nameof(selectedRows)));
}

/// <summary>
/// Narrows playlist-table level overwrite to the existing workflow owner.
/// </summary>
internal sealed class MainWindowPlaylistTableLevelOverwriteTerminal
{
    private readonly Func<BMSTable, Task> overwriteAsync;

    /// <summary>
    /// Initializes a playlist-table level overwrite terminal.
    /// </summary>
    /// <param name="overwriteAsync">Owner operation receiving the exact table instance.</param>
    internal MainWindowPlaylistTableLevelOverwriteTerminal(Func<BMSTable, Task> overwriteAsync)
    {
        this.overwriteAsync = overwriteAsync
            ?? throw new ArgumentNullException(nameof(overwriteAsync));
    }

    /// <summary>
    /// Overwrites local levels through the existing workflow owner.
    /// </summary>
    /// <param name="table">The exact playlist table selected by the menu.</param>
    /// <returns>The owner operation task.</returns>
    internal Task OverwriteAsync(BMSTable table)
        => overwriteAsync(table ?? throw new ArgumentNullException(nameof(table)));
}

/// <summary>
/// Narrows playlist-table removal to the existing workflow owner and its selection hook.
/// </summary>
internal sealed class MainWindowPlaylistTableRemovalTerminal
{
    private readonly Func<BMSTable, Action, Task> removeTreeTableAsync;

    /// <summary>
    /// Initializes a playlist-table removal terminal.
    /// </summary>
    /// <param name="removeTreeTableAsync">
    /// Owner operation receiving the exact table and the selection callback to run after acceptance.
    /// </param>
    internal MainWindowPlaylistTableRemovalTerminal(
        Func<BMSTable, Action, Task> removeTreeTableAsync)
    {
        this.removeTreeTableAsync = removeTreeTableAsync
            ?? throw new ArgumentNullException(nameof(removeTreeTableAsync));
    }

    /// <summary>
    /// Removes one playlist table through the existing workflow owner.
    /// </summary>
    /// <param name="table">The exact playlist table selected by the menu.</param>
    /// <param name="applySelectionBeforeMutation">
    /// Selection transition to invoke only when the owner accepts removal.
    /// </param>
    /// <returns>The owner operation task.</returns>
    internal Task RemoveTreeTableAsync(BMSTable table, Action applySelectionBeforeMutation)
        => removeTreeTableAsync(
            table ?? throw new ArgumentNullException(nameof(table)),
            applySelectionBeforeMutation
                ?? throw new ArgumentNullException(nameof(applySelectionBeforeMutation)));
}
