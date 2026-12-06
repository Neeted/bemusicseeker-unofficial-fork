using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Update;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using NLog;
using Ribbit.Logging;
using Ribbit.Windows;

namespace BeMusicSeeker.Views;

/// <summary>
/// アプリケーションのメインウィンドウを表すクラスです。
/// UIの初期化、主要なイベントハンドリング（ドラッグ＆ドロップ、ウィンドウ状態の変更、閉じる処理など）、
/// および非同期のアップデートチェッカー等のグローバルな制御を統括します。
/// </summary>
public partial class MainWindow : Window, IComponentConnector, IStyleConnector, ISettingDialogPresentationPort
{
    /// <summary>フォルダ構成の置換中に発生する親選択を分離する、ツリー専用の表示入力です。</summary>
    public static readonly DependencyProperty PlaylistFolderNodesProperty = DependencyProperty.RegisterAttached(
        "PlaylistFolderNodes", typeof(IEnumerable), typeof(MainWindow),
        new PropertyMetadata(null, OnPlaylistFolderNodesChanged));

    /// <summary>ツリーへ渡すフォルダ構成を取得します。</summary>
    public static IEnumerable GetPlaylistFolderNodes(DependencyObject target) => (IEnumerable)target.GetValue(PlaylistFolderNodesProperty);

    /// <summary>ツリーへ渡すフォルダ構成を設定します。選択の正本はworkspaceが保持します。</summary>
    public static void SetPlaylistFolderNodes(DependencyObject target, IEnumerable value) => target.SetValue(PlaylistFolderNodesProperty, value);

    private static void OnPlaylistFolderNodesChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TreeViewItem item) { return; }
        if (Window.GetWindow(item) is MainWindow window)
        {
            window.ReplacePlaylistFolderNodes(item, (IEnumerable)args.NewValue);
        }
        else { item.ItemsSource = (IEnumerable)args.NewValue; }
    }

    private bool replacingPlaylistFolderNodes;

#nullable enable
    // 同じUI要求のtimerと監視解除だけを保持し、退役後は対象部品をWindowから参照しません。
    private DispatcherTimer? pendingPlaylistFolderRenameTimer;
    private Action? pendingPlaylistFolderRenameCleanup;
#nullable restore

    private void ReplacePlaylistFolderNodes(TreeViewItem item, IEnumerable nodes)
    {
        replacingPlaylistFolderNodes = true;
        try { item.ItemsSource = nodes; }
        finally { replacingPlaylistFolderNodes = false; }
        if (item.DataContext is BMSTable table) { QueuePlaylistFolderSelectionSynchronization(table); }
    }

    private void PlaylistDetailFolderSelectionRemapped(object sender, EventArgs args)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            QueuePlaylistFolderSelectionSynchronization(viewModel.PlaylistWorkspace.CapturePlaylistDetailSelection()?.Table);
        }
    }

    private void QueuePlaylistFolderSelectionSynchronization(BMSTable table)
    {
        if (DataContext is not MainWindowViewModel viewModel) { return; }
        PlaylistWorkspaceViewModel workspace = viewModel.PlaylistWorkspace;
        PlaylistDetailSelection selection = workspace.CapturePlaylistDetailSelection(out long revision);
        if (selection?.Table != table || table == null) { return; }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            // コンテナ生成待ちの間に選ばれた別項目を、古い表示復元で巻き戻しません。
            if (terminalShutdownStarted != 0 || !workspace.IsCurrentPlaylistDetailSelection(selection, revision)) { return; }
            TreeViewItem tableItem = TryGetPlaylistTreeViewItem(table, out _, out _);
            if (tableItem == null) { return; }
            TreeViewItem targetItem = tableItem;
            if (selection.Scope == PlaylistDetailSelectionScope.Folder)
            {
                PlaylistFolderNode node = table.FolderNodes.FirstOrDefault(candidate => selection.FolderName != null
                    ? !candidate.IsSpecial && candidate.FolderName == selection.FolderName
                    : candidate.SpecialKind == PlaylistFolderNodeSpecialKind.NotOwned);
                if (node == null) { return; } // 改名の対応確定通知が届いた時に、新しい選択名で同期します。
                tableItem.IsExpanded = true;
                targetItem = TryGetChildTreeViewItemByDataContext(tableItem, node, "playlist_folder_update");
            }
            if (targetItem == null || !workspace.IsCurrentPlaylistDetailSelection(selection, revision)) { return; }
            replacingPlaylistFolderNodes = true;
            try { targetItem.IsSelected = true; }
            finally { replacingPlaylistFolderNodes = false; }
        }));
    }

    public static readonly DependencyProperty PlaybackOverlayVisibilityProperty = DependencyProperty.Register(
        nameof(PlaybackOverlayVisibility),
        typeof(Visibility),
        typeof(MainWindow),
        new PropertyMetadata(Visibility.Collapsed));

    private static readonly Logger installPerformanceLogger = NLogWrapper.GetLogger("InstallPerformance.MainWindow");

    private static readonly bool installPerformanceLoggingEnabled = CommandLineSwitches.IsInfoLoggingEnabled;

    private static readonly MethodInfo playlistTreeBringIndexIntoViewMethod = typeof(System.Windows.Controls.VirtualizingStackPanel).GetMethod("BringIndexIntoView", BindingFlags.Instance | BindingFlags.NonPublic) ?? typeof(System.Windows.Controls.VirtualizingPanel).GetMethod("BringIndexIntoView", BindingFlags.Instance | BindingFlags.NonPublic);


    private FrameworkElement activeOverlayDialog;

    private PlaylistImportDialog activePlaylistImportDialog;

    private Task playlistImportDialogCleanupTask = Task.CompletedTask;

    private PlaylistPropertyDialog activePlaylistPropertyDialog;

    private PlaylistSummaryBulkEditDialog activePlaylistSummaryBulkEditDialog;

    private Task playlistPropertyDialogCleanupTask = Task.CompletedTask;

    private Task playlistSummaryBulkEditDialogCleanupTask = Task.CompletedTask;

    private int terminalShutdownStarted;

    private Task terminalShutdownCompletion = Task.CompletedTask;

    private Task closeCompletion = Task.CompletedTask;

    /// <summary>
    /// 開始済みのClose要求が準備・Dispatcher受信・終端処理まで完了する実Taskです。
    /// 開始前は完了済みTaskであり、取得自体はCloseを開始しません。開始後の失敗・取消も伝えます。
    /// </summary>
    internal Task CloseCompletion => closeCompletion;

    private bool terminalWindowCloseAuthorized;

    private SettingsWindow settingsWindow;

#nullable enable
    private readonly Action<SettingsWindow>? settingsWindowCreated;
    private readonly Func<IntPtr> readPlaybackForegroundWindow;
    private readonly Action<IInputElement> requestPlaybackKeyboardFocus;
#nullable restore

    private readonly MainWindowLibraryReloadMenuTerminal libraryReloadMenuTerminal;

    private readonly MainWindowRegularLibraryTreeTerminal regularLibraryTreeTerminal;

    private readonly MainWindowMaintenanceTreeTerminal maintenanceTreeTerminal;

    private readonly MainWindowInstallTreeTerminal installTreeTerminal;

    private readonly MainWindowZeroNoteRecheckTerminal zeroNoteRecheckTerminal;

    private readonly MainWindowColumnResetTerminal columnResetTerminal;


    private readonly MainWindowFolderAutoRenameTerminal folderAutoRenameTerminal;

    private readonly MainWindowDuplicateMaintenanceTerminal duplicateMaintenanceTerminal;

    private readonly MainWindowMaintenanceRescanTerminal maintenanceRescanTerminal;

    private readonly MainWindowPackageCatalogTerminal packageCatalogTerminal;

    private readonly MainWindowPendingInstallEstimationTerminal pendingInstallEstimationTerminal;

    private readonly MainWindowPendingInstallationTerminal pendingInstallationTerminal;

    private readonly MainWindowPendingPackageMutationViewTerminal pendingPackageMutationViewTerminal;

    private readonly MainWindowInstalledLocationRepairTerminal installedLocationRepairTerminal;

    private readonly MainWindowPendingBulkMaintenanceTerminal pendingBulkMaintenanceTerminal;

    private readonly MainWindowMainChartCellEditTerminal mainChartCellEditTerminal;

    private readonly MainWindowSelectedChartContextMenuTerminals selectedChartContextMenuTerminals;

    private readonly MainWindowPlaybackTerminal playbackTerminal;

    private readonly MainWindowPlaylistWorkspaceTerminals playlistWorkspaceTerminals;

    private readonly MainWindowPlaylistBaseCandidateTerminal playlistBaseCandidateTerminal;

    private readonly PlaylistLampViewerWindowManager playlistLampViewerWindowManager;

    private readonly ChartPropertiesWindowManager chartPropertiesWindowManager;

    private readonly MainWindowForegroundTerminal mainWindowForegroundTerminal;

    private readonly MainWindowProgressStatusBarTerminals progressStatusBarTerminals;

    private readonly IUiDialogService dialogService;

    private readonly IUiDialogService playlistWorkspaceDialogService;

    private MainWindowViewModel subscribedViewModel;

    private bool suppressPlaylistLampTreeSelection;

    private long lastNormalLibraryFirstVisibleRequestId;

    private PerformanceInteraction lastPlaylistSummaryFirstVisibleInteraction;

    public Visibility PlaybackOverlayVisibility
    {
        get => (Visibility)GetValue(PlaybackOverlayVisibilityProperty);
        private set => SetValue(PlaybackOverlayVisibilityProperty, value);
    }

    /// <summary>Gets the owner-scoped manager for modeless playlist lamp viewers.</summary>
    internal PlaylistLampViewerWindowManager PlaylistLampViewerWindows => playlistLampViewerWindowManager;

    /// <summary>明示シナリオで実UIと同じ重複一覧navigationの終端を観測するため、既存Taskとその採用結果をそのまま返します。</summary>
    internal Task<bool> NavigateScenarioDuplicatesAsync()
        => maintenanceTreeTerminal.NavigateAsync(MainViewUpdateMode.DuplicateFilterSelected);


    /// <summary>このメイン画面から開く独立プロパティ窓と実読取りの所有者です。</summary>
    internal ChartPropertiesWindowManager ChartPropertiesWindows => chartPropertiesWindowManager;

    private static void ThrowIfPickerFailed(UiDialogStatus status, Exception exception, string routeName)
    {
        if (status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + status, exception);
    }

    private static void ThrowIfWindowDialogFailed(UiDialogStatus status, Exception exception, string routeName)
    {
        if (status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + status, exception);
    }

    private static void ThrowIfUiDialogNotShown(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " failed: no result");
        }
        if (result.Status is UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
        {
            return;
        }

        throw new InvalidOperationException(routeName + " failed: " + result.Status, result.Exception);
    }

    private async Task NotifyMainWindowOperationFailureAsync(Exception exception, string routeName, string message = null)
    {
        TryLogMainWindowFailure(exception, routeName);
        try
        {
            UiDialogResult notification = await playlistWorkspaceDialogService.ShowMessageAsync(
                new UiMessageRequest(
                    message ?? BeMusicSeeker.Properties.Resources.Msg_error_unexpected,
                    BeMusicSeeker.Properties.Resources.Error,
                    MessageBoxButton.OK,
                    MessageBoxImage.Hand,
                    MessageBoxResult.OK,
                    owner: this));
            if (notification is not { IsShown: true })
            {
                Exception notificationFailure = notification?.Exception
                    ?? new InvalidOperationException(
                        routeName
                        + " failure notification was not shown ("
                        + (notification?.Status.ToString() ?? "no result")
                        + ").");
                TryLogMainWindowFailure(notificationFailure, routeName + " failure notification");
            }
        }
        catch (Exception notificationException)
        {
            TryLogMainWindowFailure(notificationException, routeName + " failure notification");
        }
    }

    private static void TryLogMainWindowFailure(Exception exception, string routeName)
    {
        try { NLogWrapper.FileLogger?.Warn(exception, routeName); }
        catch { /* 診断先の失敗を元の操作結果や別の通知へ合成しません。 */ }
    }

    internal void ShowOverlayDialog(FrameworkElement dialog)
    {
        if (dialog == null)
        {
            throw new ArgumentNullException(nameof(dialog));
        }
        if (activeOverlayDialog != null
            && !ReferenceEquals(activeOverlayDialog, dialog)
            && activeOverlayDialog.Visibility == Visibility.Visible)
        {
            throw new InvalidOperationException("Another overlay dialog is already visible: " + activeOverlayDialog.GetType().Name);
        }

        activeOverlayDialog = dialog;
        dialog.Visibility = Visibility.Visible;
        dialog.Focus();
    }

    internal void HideOverlayDialog(FrameworkElement dialog)
    {
        if (dialog == null)
        {
            return;
        }

        dialog.Visibility = Visibility.Hidden;
        if (ReferenceEquals(activeOverlayDialog, dialog))
        {
            activeOverlayDialog = null;
        }
    }

    private ContextMenu _lastOpenedContextMenu;

    private PlayHistoryDateSearchTerm playHistoryDateSearchSnapshot;

    // NOTE:
    // TreeView の仮想化 (Recycling) 有効時は、画面外ノードのコンテナが VisualTree から外れる。
    // そのため「VisualTree を再帰して選択状態を判定する」実装は false negative を起こす。
    // ここでは最後に確定した選択ノードの所属セクションを保持し、UIコンテナ有無に依存しない判定を行う。
    private enum TreeSelectionSection
    {
        None,
        Playlist,
        PlayHistory,
        InstallPending,
        InstallInstalled,
        FullScanCheck,
        ChartInfoParseError,
        Other
    }

    private TreeSelectionSection _currentTreeSelectionSection = TreeSelectionSection.None;


    private CancellationTokenSource relatedDocumentRequestCancellation;

    private readonly Storyboard treeViewItemInstantStoryBoardPlaylistTable = new();


    private bool startupInitialSelectionApplied;

    /// <summary>起動時の初期選択の反映中だけ真になり、選択に伴う一覧の再要求を省きます。</summary>
    private bool startupInitialSelectionInProgress;

    private PropertyChangedEventHandler _startupInitialSelectionReadyHandler;

    private StartupProgressWorkflowOwner _startupInitialSelectionReadyOwner;

    private bool windowStateCapturedForClosing;

    /// <summary>
    /// <see cref="MainWindow"/> クラスの新しいインスタンスを初期化します。
    /// UIコンポーネントの構築、TreeViewのイベントハンドラ登録、
    /// 設定のプロパティ変更リスナの初期化、および非同期のアップデートチェックを開始します。
    /// </summary>
    /// <param name="viewModel">シェルが表示し操作する状態とワークフロー。</param>
    public MainWindow(MainWindowViewModel viewModel)
        : this(viewModel, null)
    {
    }

    /// <summary>
    /// 設定ウィンドウが owner 設定や表示を行う前に、インスタンス固有の構成処理を適用できる
    /// <see cref="MainWindow"/> を初期化します。
    /// </summary>
    /// <param name="viewModel">シェルが表示し操作する状態とワークフロー。</param>
    /// <param name="settingsWindowCreated">
    /// 設定ウィンドウの既存構成後、ダイアログ coordinator へ返す直前に呼び出す任意の処理。
    /// </param>
    /// <param name="mainWindowForegroundTerminal">
    /// playlist lamp navigation 成功後の shell restore/activation/focus terminal。未指定時は WPF shell に接続します。
    /// </param>
    /// <param name="chartPropertiesManagerFactory">独立プロパティ窓の生成・表示前準備を接続する任意の構成処理。</param>
    /// <param name="readPlaybackForegroundWindow">再生開始時の前面HWND取得。未指定時は実OSから取得します。自Windowとの照合はシェルが行います。</param>
    /// <param name="requestPlaybackKeyboardFocus">再生開始時のキーボードフォーカス要求。未指定時はWPFへ要求します。復帰先の選択はシェルが行います。</param>
#nullable enable
    internal MainWindow(
        MainWindowViewModel viewModel,
        Action<SettingsWindow>? settingsWindowCreated,
        MainWindowForegroundTerminal? mainWindowForegroundTerminal = null,
        Func<Window, ChartPropertiesWindowManager>? chartPropertiesManagerFactory = null,
        Func<IntPtr>? readPlaybackForegroundWindow = null,
        Action<IInputElement>? requestPlaybackKeyboardFocus = null)
        : this(
            viewModel,
            settingsWindowCreated,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            mainWindowForegroundTerminal,
            chartPropertiesManagerFactory,
            readPlaybackForegroundWindow,
            requestPlaybackKeyboardFocus)
    {
    }

    /// <summary>
    /// Initializes the shell with feature-specific terminals for compiled presentation routes.
    /// </summary>
    /// <param name="viewModel">シェルが表示し操作する状態とワークフロー。</param>
    /// <param name="settingsWindowCreated">設定ウィンドウの既存構成後に呼び出す処理。</param>
    /// <param name="libraryReloadMenuTerminal">通常/ルート library menu reload terminal。</param>
    /// <param name="regularLibraryTreeTerminal">通常 library tree selection terminal。</param>
    /// <param name="maintenanceTreeTerminal">maintenance tree selection terminal。</param>
    /// <param name="installTreeTerminal">install tree selection terminal。</param>
    /// <param name="zeroNoteRecheckTerminal">zero-note recheck terminal。</param>
    internal MainWindow(
        MainWindowViewModel viewModel,
        Action<SettingsWindow>? settingsWindowCreated,
        MainWindowLibraryReloadMenuTerminal? libraryReloadMenuTerminal,
        MainWindowRegularLibraryTreeTerminal? regularLibraryTreeTerminal,
        MainWindowMaintenanceTreeTerminal? maintenanceTreeTerminal,
        MainWindowInstallTreeTerminal? installTreeTerminal,
        MainWindowZeroNoteRecheckTerminal? zeroNoteRecheckTerminal)
        : this(
            viewModel,
            settingsWindowCreated,
            libraryReloadMenuTerminal,
            regularLibraryTreeTerminal,
            maintenanceTreeTerminal,
            installTreeTerminal,
            zeroNoteRecheckTerminal,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null)
    {
    }

    /// <summary>
    /// Initializes the shell with feature-specific terminals for compiled package and maintenance routes.
    /// </summary>
    /// <param name="viewModel">シェルが表示し操作する状態とワークフロー。</param>
    /// <param name="settingsWindowCreated">設定ウィンドウの既存構成後に呼び出す処理。</param>
    /// <param name="libraryReloadMenuTerminal">通常/ルート library menu reload terminal。</param>
    /// <param name="regularLibraryTreeTerminal">通常 library tree selection terminal。</param>
    /// <param name="maintenanceTreeTerminal">maintenance tree selection terminal。</param>
    /// <param name="installTreeTerminal">install tree selection terminal。</param>
    /// <param name="zeroNoteRecheckTerminal">zero-note recheck terminal。</param>
    /// <param name="folderAutoRenameTerminal">chart and folder auto-rename terminal。</param>
    /// <param name="duplicateMaintenanceTerminal">duplicate-folder maintenance terminal。</param>
    /// <param name="maintenanceRescanTerminal">full resource-health rescan terminal。</param>
    /// <param name="packageCatalogTerminal">package-catalog mutation terminal。</param>
    /// <param name="pendingInstallEstimationTerminal">pending install-destination estimation terminal。</param>
    /// <param name="pendingInstallationTerminal">pending package installation terminal。</param>
    /// <param name="pendingPackageMutationViewTerminal">pending package mutation view-application terminal。</param>
    /// <param name="installedLocationRepairTerminal">installed-location repair terminal。</param>
    /// <param name="pendingBulkMaintenanceTerminal">pending-package bulk maintenance terminal。</param>
    /// <param name="mainChartCellEditTerminal">main chart cell-edit lifecycle terminal。</param>
    /// <param name="selectedChartContextMenuTerminals">selected-chart context-menu terminals。</param>
    /// <param name="playbackTerminal">main-table playback selection and activation terminal。</param>
    /// <param name="playlistWorkspaceTerminals">playlist workspace mutation terminals。</param>
    /// <param name="progressStatusBarTerminals">compiled status-bar action terminals。</param>
    /// <param name="mainWindowForegroundTerminal">successful playlist lamp navigation 後の shell focus terminal。</param>
    /// <param name="chartPropertiesManagerFactory">独立プロパティ窓の生成・表示前準備を接続する任意の構成処理。</param>
    /// <param name="readPlaybackForegroundWindow">再生開始時の前面HWND取得。未指定時は実OSから取得します。自Windowとの照合はシェルが行います。</param>
    /// <param name="requestPlaybackKeyboardFocus">再生開始時のキーボードフォーカス要求。未指定時はWPFへ要求します。復帰先の選択はシェルが行います。</param>
    internal MainWindow(
        MainWindowViewModel viewModel,
        Action<SettingsWindow>? settingsWindowCreated,
        MainWindowLibraryReloadMenuTerminal? libraryReloadMenuTerminal,
        MainWindowRegularLibraryTreeTerminal? regularLibraryTreeTerminal,
        MainWindowMaintenanceTreeTerminal? maintenanceTreeTerminal,
        MainWindowInstallTreeTerminal? installTreeTerminal,
        MainWindowZeroNoteRecheckTerminal? zeroNoteRecheckTerminal,
        MainWindowFolderAutoRenameTerminal? folderAutoRenameTerminal,
        MainWindowDuplicateMaintenanceTerminal? duplicateMaintenanceTerminal,
        MainWindowMaintenanceRescanTerminal? maintenanceRescanTerminal,
        MainWindowPackageCatalogTerminal? packageCatalogTerminal,
        MainWindowPendingInstallEstimationTerminal? pendingInstallEstimationTerminal,
        MainWindowPendingInstallationTerminal? pendingInstallationTerminal,
        MainWindowInstalledLocationRepairTerminal? installedLocationRepairTerminal,
        MainWindowPendingBulkMaintenanceTerminal? pendingBulkMaintenanceTerminal,
        MainWindowMainChartCellEditTerminal? mainChartCellEditTerminal,
        MainWindowSelectedChartContextMenuTerminals? selectedChartContextMenuTerminals = null,
        MainWindowPlaybackTerminal? playbackTerminal = null,
        MainWindowPlaylistWorkspaceTerminals? playlistWorkspaceTerminals = null,
        MainWindowProgressStatusBarTerminals? progressStatusBarTerminals = null,
        MainWindowPendingPackageMutationViewTerminal? pendingPackageMutationViewTerminal = null,
        MainWindowForegroundTerminal? mainWindowForegroundTerminal = null,
        Func<Window, ChartPropertiesWindowManager>? chartPropertiesManagerFactory = null,
        Func<IntPtr>? readPlaybackForegroundWindow = null,
        Action<IInputElement>? requestPlaybackKeyboardFocus = null,
        MainWindowPlaylistBaseCandidateTerminal? playlistBaseCandidateTerminal = null)
    {
        if (viewModel == null)
        {
            throw new ArgumentNullException(nameof(viewModel));
        }
        this.settingsWindowCreated = settingsWindowCreated;
        this.readPlaybackForegroundWindow = readPlaybackForegroundWindow ?? Win32API.GetForegroundWindow;
        this.requestPlaybackKeyboardFocus = requestPlaybackKeyboardFocus ?? (element => Keyboard.Focus(element));
        this.libraryReloadMenuTerminal = libraryReloadMenuTerminal ?? MainWindowLibraryReloadMenuTerminal.Create(viewModel);
        this.regularLibraryTreeTerminal = regularLibraryTreeTerminal ?? MainWindowRegularLibraryTreeTerminal.Create(viewModel);
        this.maintenanceTreeTerminal = maintenanceTreeTerminal ?? MainWindowMaintenanceTreeTerminal.Create(viewModel);
        this.installTreeTerminal = installTreeTerminal ?? MainWindowInstallTreeTerminal.Create(viewModel);
        this.zeroNoteRecheckTerminal = zeroNoteRecheckTerminal ?? MainWindowZeroNoteRecheckTerminal.Create(viewModel);
        columnResetTerminal = MainWindowColumnResetTerminal.Create(viewModel);
        this.folderAutoRenameTerminal = folderAutoRenameTerminal ?? MainWindowFolderAutoRenameTerminal.Create(viewModel);
        this.duplicateMaintenanceTerminal = duplicateMaintenanceTerminal ?? MainWindowDuplicateMaintenanceTerminal.Create(viewModel);
        this.maintenanceRescanTerminal = maintenanceRescanTerminal ?? MainWindowMaintenanceRescanTerminal.Create(viewModel);
        this.packageCatalogTerminal = packageCatalogTerminal ?? MainWindowPackageCatalogTerminal.Create(viewModel);
        this.pendingInstallEstimationTerminal = pendingInstallEstimationTerminal ?? MainWindowPendingInstallEstimationTerminal.Create(viewModel);
        this.pendingInstallationTerminal = pendingInstallationTerminal ?? MainWindowPendingInstallationTerminal.Create(viewModel);
        this.pendingPackageMutationViewTerminal = pendingPackageMutationViewTerminal
            ?? new MainWindowPendingPackageMutationViewTerminal(
                () => treeViewItemInstallPending?.IsSelected == true,
                () => treeViewItemInstallPending?.Items.Count ?? 0,
                mode => viewModel.RegularChartList.NavigateInstallAsync(mode),
                viewModel.FileDbMutationDialogs);
        this.installedLocationRepairTerminal = installedLocationRepairTerminal ?? MainWindowInstalledLocationRepairTerminal.Create(viewModel);
        this.pendingBulkMaintenanceTerminal = pendingBulkMaintenanceTerminal ?? MainWindowPendingBulkMaintenanceTerminal.Create(viewModel);
        this.mainChartCellEditTerminal = mainChartCellEditTerminal ?? MainWindowMainChartCellEditTerminal.Create(viewModel);
        this.selectedChartContextMenuTerminals = selectedChartContextMenuTerminals
            ?? MainWindowSelectedChartContextMenuTerminals.Create(viewModel);
        this.playbackTerminal = playbackTerminal ?? MainWindowPlaybackTerminal.Create(viewModel);
        this.playlistWorkspaceTerminals = playlistWorkspaceTerminals
            ?? MainWindowPlaylistWorkspaceTerminals.Create(
                viewModel,
                () => newlyInstalledTreeViewItem.IsExpanded = true);
        this.playlistBaseCandidateTerminal = playlistBaseCandidateTerminal
            ?? MainWindowPlaylistBaseCandidateTerminal.Create(viewModel);
        this.progressStatusBarTerminals = progressStatusBarTerminals
            ?? MainWindowProgressStatusBarTerminals.Create(viewModel);
        dialogService = viewModel.DialogService;
        playlistWorkspaceDialogService = viewModel.PlaylistWorkspaceDialogService;
        this.mainWindowForegroundTerminal = mainWindowForegroundTerminal
            ?? MainWindowForegroundTerminal.Create(this);
        playlistLampViewerWindowManager = new(
            this,
            viewModel.PlaylistWorkspace,
            playlistWorkspaceDialogService,
            historicalSourceContextFactory: viewModel.ResolvePlaylistLampHistoricalScoreSourceContext);
        chartPropertiesWindowManager = chartPropertiesManagerFactory?.Invoke(this) ?? new ChartPropertiesWindowManager(this);
        DataContext = viewModel;
        InitializeComponent();
        customTableView.ConfigureDialogs(dialogService);
        customTablePlaylistSummary.ConfigureDialogs(dialogService);
        ConnectDuplicateMergeCandidateList(viewModel);
        KeywordSearchEditor.Configure(viewModel.ChartFilters.KeywordSearchAssistanceOwner);
        PlaylistSummaryKeywordSearchEditor.Configure(
            viewModel.PlaylistWorkspace.PlaylistSummaryKeywordSearchAssistanceOwner);
        viewModel.SettingDialog.AttachPresentationPort(this);
        ApplySavedTreeViewWidth();
        AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(keywordSearchWindowPreviewMouseDown), true);
        Deactivated += MainWindow_Deactivated;
        viewModel.PlaylistWorkspace.DetailFolderSelectionRemapped += PlaylistDetailFolderSelectionRemapped;
        SubscribeViewModelUiInteractions(viewModel);
        Closed += MainWindow_Closed;
        ContentRendered += MainWindow_ContentRendered;

        // Add handler that catches already-handled TreeViewItem.Selected events to synchronize TreeView exclusivity
        gridTreePane.AddHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler(gridTreePane_TreeViewItemSelected), true);

        viewModel.ShellActivationWorkflow.ActivateConstructedShell();
    }
#nullable restore

    private async void MainWindow_ContentRendered(object sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            ApplyStartupInitialSelectionRequest();
            return;
        }

        Task initializationTask = viewModel.ShellActivationWorkflow.ActivateRenderedShell(
            ApplyStartupInitialSelectionRequest,
            action => Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, action),
            CanPresentStartupNotice);
        await initializationTask.LoggingAndPropagate("MainWindow_ContentRendered");
    }

    /// <summary>起動時の案内（昇格の警告とGitHubのスター依頼）を表示できる画面の状態かを、UIスレッドで確認します。</summary>
    private bool CanPresentStartupNotice()
    {
        if (IsShellClosingOrClosed() || !IsLoaded || Visibility != Visibility.Visible)
        {
            return false;
        }

        Application application = Application.Current;
        if (application == null)
        {
            return false;
        }

        Dispatcher applicationDispatcher = application.Dispatcher;
        return applicationDispatcher != null
            && !applicationDispatcher.HasShutdownStarted
            && !applicationDispatcher.HasShutdownFinished
            && !Dispatcher.HasShutdownStarted
            && !Dispatcher.HasShutdownFinished;
    }

    private bool IsShellClosingOrClosed()
    {
        return (base.DataContext as MainWindowViewModel)?.ShellShutdownWorkflow.IsClosingOrClosed == true;
    }

    private void SubscribeViewModelUiInteractions(MainWindowViewModel viewModel)
    {
        if (viewModel == null || ReferenceEquals(subscribedViewModel, viewModel))
        {
            return;
        }
        UnsubscribeViewModelUiInteractions();
        subscribedViewModel = viewModel;
        viewModel.PlayHistory.AttachLanguagePresentation();
        viewModel.MainChartList.AttachLanguagePresentation();
        viewModel.ProgressHub?.AttachLanguagePresentation();
        viewModel.ChartFilters.AttachKeywordSearchPresentation();
        viewModel.PlaylistWorkspace.AttachPlaylistSummaryKeywordSearchPresentation();
        viewModel.DuplicateMergeCandidateList.AttachKeywordSearchPresentation();
        viewModel.SplitPlacementMergeCandidateList.AttachKeywordSearchPresentation();
        viewModel.AudioDuplicateCandidateList.AttachKeywordSearchPresentation();
        viewModel.RequiredStartupUiApplying += ApplyRequiredStartupPlayerHost;
        playlistWorkspaceTerminals.UrlInstallTreeExpansionEventSource
            .Subscribe(MainWindow_PlaylistUrlInstallTreeExpansionRequested);
        viewModel.PlaylistWorkspace.PlaylistLampNavigationRequested += MainWindow_PlaylistLampNavigationRequested;
        viewModel.FolderAutoRenameWorkflow.TerminalPublished += MainWindowViewModel_FolderAutoRenameTerminalPublished;
        viewModel.StartupUpdateWorkflow.PresentationRequested += MainWindowViewModel_StartupUpdatePresentationRequested;
        viewModel.StartupUpdateWorkflow.FailurePresentationRequested += MainWindowViewModel_StartupUpdateFailurePresentationRequested;
        viewModel.StartupUpdateWorkflow.ApplicationShutdownRequested += MainWindowViewModel_StartupUpdateApplicationShutdownRequested;
        viewModel.ShellShutdownWorkflow.OperationModeRestartRequested += MainWindowViewModel_OperationModeRestartRequested;
        viewModel.ShellShutdownWorkflow.InitializationExitRequested += MainWindowViewModel_InitializationExitRequested;
        viewModel.ElevatedProcessWarningWorkflow.PresentationRequested += MainWindowViewModel_ElevatedProcessWarningPresentationRequested;
        viewModel.GitHubStarPromptWorkflow.PresentationRequested += MainWindowViewModel_GitHubStarPromptPresentationRequested;
    }

    private void UnsubscribeViewModelUiInteractions()
    {
        if (subscribedViewModel == null)
        {
            return;
        }
        subscribedViewModel.ChartFilters.DetachKeywordSearchPresentation();
        subscribedViewModel.PlayHistory.DetachLanguagePresentation();
        subscribedViewModel.MainChartList.DetachLanguagePresentation();
        subscribedViewModel.ProgressHub?.DetachLanguagePresentation();
        subscribedViewModel.PlaylistWorkspace.DetachPlaylistSummaryKeywordSearchPresentation();
        subscribedViewModel.DuplicateMergeCandidateList.DetachKeywordSearchPresentation();
        subscribedViewModel.SplitPlacementMergeCandidateList.DetachKeywordSearchPresentation();
        subscribedViewModel.AudioDuplicateCandidateList.DetachKeywordSearchPresentation();
        subscribedViewModel.RequiredStartupUiApplying -= ApplyRequiredStartupPlayerHost;
        subscribedViewModel.SettingDialog.DetachPresentationPort(this);
        playlistWorkspaceTerminals.UrlInstallTreeExpansionEventSource
            .Unsubscribe(MainWindow_PlaylistUrlInstallTreeExpansionRequested);
        subscribedViewModel.PlaylistWorkspace.PlaylistLampNavigationRequested -= MainWindow_PlaylistLampNavigationRequested;
        subscribedViewModel.FolderAutoRenameWorkflow.TerminalPublished -= MainWindowViewModel_FolderAutoRenameTerminalPublished;
        subscribedViewModel.StartupUpdateWorkflow.PresentationRequested -= MainWindowViewModel_StartupUpdatePresentationRequested;
        subscribedViewModel.StartupUpdateWorkflow.FailurePresentationRequested -= MainWindowViewModel_StartupUpdateFailurePresentationRequested;
        subscribedViewModel.StartupUpdateWorkflow.ApplicationShutdownRequested -= MainWindowViewModel_StartupUpdateApplicationShutdownRequested;
        subscribedViewModel.ShellShutdownWorkflow.OperationModeRestartRequested -= MainWindowViewModel_OperationModeRestartRequested;
        subscribedViewModel.ShellShutdownWorkflow.InitializationExitRequested -= MainWindowViewModel_InitializationExitRequested;
        subscribedViewModel.ElevatedProcessWarningWorkflow.PresentationRequested -= MainWindowViewModel_ElevatedProcessWarningPresentationRequested;
        subscribedViewModel.GitHubStarPromptWorkflow.PresentationRequested -= MainWindowViewModel_GitHubStarPromptPresentationRequested;
        subscribedViewModel = null;
    }

    private void MainWindowViewModel_FolderAutoRenameTerminalPublished()
    {
        RefreshCustomTableViewDisplayAsync();
    }

    private void ApplyRequiredStartupPlayerHost()
    {
        if (IsShellClosingOrClosed() || subscribedViewModel == null)
        {
            return;
        }
        Dispatcher.VerifyAccess();
        IntPtr playerHostHandle = playbackPanelView.PlayerHostHandle;
        if (playerHostHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Msg_error_unexpected);
        }
        subscribedViewModel.PlaybackPanel.AttachWindowHost(new Win32ExternalPlayerWindowHost(playerHostHandle));
        playbackPanelView.EnsureSelectedSurfaceAvailable();
    }

    private void MainWindowViewModel_ElevatedProcessWarningPresentationRequested(ElevatedProcessWarningPresentationRequest request)
    {
        _ = PresentElevatedProcessWarningAsync(request);
    }

    /// <summary>
    /// 昇格の警告を窓口で表示し、要求の Complete か Fail のどちらか一方へ必ず 1 回だけ結果を返します。
    /// 戻り値の Task は失敗させません。
    /// </summary>
    private async Task PresentElevatedProcessWarningAsync(ElevatedProcessWarningPresentationRequest request)
    {
        if (request == null)
        {
            return;
        }
        try
        {
            if (!CanPresentStartupNotice())
            {
                request.Complete(false);
                return;
            }
            string caption = BeMusicSeeker.Properties.Resources.Warning;
            UiDialogResult notification = await dialogService.ShowMessageAsync(new UiMessageRequest(
                BeMusicSeeker.Properties.Resources.Warn_ElevatedProcessDragDropLimited,
                caption,
                MessageBoxButton.OK,
                MessageBoxImage.Exclamation,
                MessageBoxResult.OK,
                owner: this));
            UiDialogRoute.ThrowIfNotShown(notification, caption);
            request.Complete(true);
        }
        catch (Exception exception)
        {
            request.Fail(exception);
        }
    }

    private void MainWindowViewModel_GitHubStarPromptPresentationRequested(GitHubStarPromptPresentationRequest request)
    {
        _ = PresentGitHubStarPromptAsync(request);
    }

    /// <summary>
    /// GitHubのスター依頼を共通の窓口で表示し、要求へ一度だけ結果を返します。戻り値の Task は失敗させません。
    /// 閉じる操作とEscでも画面が持つ選択（初期値はあとで）を返します。終了中は表示せずに未表示として返し、表示の失敗は失敗として返します。
    /// </summary>
    private async Task PresentGitHubStarPromptAsync(GitHubStarPromptPresentationRequest request)
    {
        if (request == null)
        {
            return;
        }
        try
        {
            if (IsShellClosingOrClosed())
            {
                request.CompleteNotPresented();
                return;
            }
            MainWindowViewModel viewModel = base.DataContext as MainWindowViewModel
                ?? throw new InvalidOperationException("MainWindowViewModel is required to present the GitHub star prompt.");
            UiWindowDialogResult<GitHubStarPromptChoice> dialogResult = await dialogService
                .ShowWindowAsync(new UiWindowDialogRequest<GitHubStarPromptDialog, GitHubStarPromptChoice>(
                    () => new GitHubStarPromptDialog(viewModel.ExternalShellGateway, dialogService),
                    dialog => dialog.Choice,
                    this));
            ThrowIfWindowDialogFailed(dialogResult.Status, dialogResult.Error, "GitHub star prompt dialog");
            request.Complete(dialogResult.Value);
        }
        catch (Exception exception)
        {
            request.Fail(exception);
        }
    }

    private void MainWindowViewModel_StartupUpdatePresentationRequested(StartupUpdatePresentationRequest request)
    {
        _ = PresentStartupUpdateAsync(request);
    }

    private async Task PresentStartupUpdateAsync(StartupUpdatePresentationRequest request)
    {
        if (request == null)
        {
            return;
        }
        try
        {
            if (IsShellClosingOrClosed())
            {
                request.Complete(null);
                return;
            }
            MainWindowViewModel viewModel = base.DataContext as MainWindowViewModel
                ?? throw new InvalidOperationException("MainWindowViewModel is required to present the update dialog.");
            UiWindowDialogResult<UpdateAssetInfo> dialogResult = await dialogService
                .ShowWindowAsync(new UiWindowDialogRequest<UpdateAvailableDialog, UpdateAssetInfo>(
                    () => new UpdateAvailableDialog(request.Result, viewModel.ExternalShellGateway, dialogService),
                    dialog => dialog.SelectedAsset,
                    this));
            ThrowIfWindowDialogFailed(dialogResult.Status, dialogResult.Error, "Update available dialog");
            request.Complete(dialogResult.IsAccepted ? dialogResult.Value : null);
        }
        catch (Exception exception)
        {
            request.Fail(exception);
        }
    }

    /// <summary>
    /// 更新の失敗を共通の窓口で表示します。表示の要求は最初の await より前に窓口へ渡し、完了を Task で返します。
    /// 表示できなかった場合は Task が失敗し、所有者は失敗の記録を既読にしません。
    /// </summary>
    private Task MainWindowViewModel_StartupUpdateFailurePresentationRequested(Exception exception)
    {
        var viewModel = base.DataContext as MainWindowViewModel;
        bool updateShutdownPreparationFailed = viewModel?.ShellShutdownWorkflow.ConsumeUpdatePreparationFailure() == true;
        if (ShouldDeferStartupUpdateFailurePresentation(
            IsShellClosingOrClosed(),
            updateShutdownPreparationFailed,
            exception))
        {
            if (exception is UpdateFailureReceiptException receipt)
            {
                receipt.DeferAcknowledge();
            }
            return Task.CompletedTask;
        }
        return ShowStartupUpdateFailureAsync(exception);
    }

    private async Task ShowStartupUpdateFailureAsync(Exception exception)
    {
        // owner は指定せず、窓口の解決に任せます。表示時の文化圏で本文と見出しを整形します。
        UiDialogResult result = await dialogService.ShowMessageAsync(
            new UiMessageRequest(
                string.Format(
                    CultureInfo.CurrentCulture,
                    BeMusicSeeker.Properties.Resources.UpdateDialog_FailedMessage_Format,
                    exception?.Message ?? string.Empty),
                BeMusicSeeker.Properties.Resources.UpdateDialog_FailedTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                MessageBoxResult.None));
        ThrowIfUiDialogNotShown(result, "startup update failure notification");
    }

    internal static bool ShouldDeferStartupUpdateFailurePresentation(
        bool shellClosing,
        bool updateShutdownPreparationFailed,
        Exception exception)
    {
        return shellClosing
            && !updateShutdownPreparationFailed
            && exception is not UpdaterLaunchFailureException;
    }

    private void MainWindowViewModel_StartupUpdateApplicationShutdownRequested()
    {
        if (base.Dispatcher.HasShutdownStarted || base.Dispatcher.HasShutdownFinished)
        {
            return;
        }
        closeCompletion = CompleteTerminalShutdownOnDispatcherAsync();
        closeCompletion.ObserveFault("MainWindow.StartupUpdateTerminalShutdown");
    }

    /// <summary>初期化側は受付を解放済みであり、通常Closeの取消・準備・実終端は既存のWindow寿命へ渡します。</summary>
    private void MainWindowViewModel_InitializationExitRequested() => Close();

    private void MainWindowViewModel_OperationModeRestartRequested()
    {
        if (base.Dispatcher.HasShutdownStarted || base.Dispatcher.HasShutdownFinished)
        {
            return;
        }
        if (base.Dispatcher.CheckAccess())
        {
            Close();
            return;
        }
        _ = base.Dispatcher.InvokeAsync((Action)Close).Task;
    }

    void ISettingDialogPresentationPort.OpenSettingsDialog(bool deferPresentation)
    {
        long requestedTimestamp = Stopwatch.GetTimestamp();
        // 失敗後の再表示では、前の保存処理を次のモーダル画面の終了待ちにしない。
        RunOnUiThread(() =>
        {
            if (!IsShellClosingOrClosed() && (DataContext as MainWindowViewModel)?.SettingDialog.IsEditCancellationEnabled == true)
            {
                return ShowSettingsWindowAsync(requestedTimestamp);
            }
            return Task.CompletedTask;
        }, deferExecution: deferPresentation);
    }

    void ISettingDialogPresentationPort.OpenInitialSetupLanguageDialog()
    {
        RunOnUiThreadSynchronously(() => ShowOverlayDialog(initialSetupLanguageDialog));
    }

    void ISettingDialogPresentationPort.CloseSettingsDialog()
    {
        RunOnUiThread(() => settingsWindow?.CloseFromPresentation());
    }

    void ISettingDialogPresentationPort.RefreshAppearanceSelection()
    {
        RunOnUiThread(() =>
        {
            if (base.DataContext is MainWindowViewModel viewModel && settingsWindow != null)
            {
                settingsWindow.RefreshAppearanceThemeSelection(viewModel.SettingDialog);
            }
        });
    }

    /// <summary>
    /// 設定画面を表示し、表示の終端まで待ってから後片付けをします。UI スレッドを同期で止めません。
    /// 失敗は返す Task の失敗にし、呼出し元の <see cref="RunOnUiThread(Func{Task}, bool)"/> が Dispatcher の未処理例外へ出します。
    /// </summary>
    private async Task ShowSettingsWindowAsync(long requestedTimestamp)
    {
        if (settingsWindow != null)
        {
            settingsWindow.Activate();
            return;
        }
        if (base.DataContext is not MainWindowViewModel)
        {
            throw new InvalidOperationException("Main window view model is unavailable.");
        }
        if (ReferenceEquals(activeOverlayDialog, initialSetupLanguageDialog))
        {
            HideOverlayDialog(initialSetupLanguageDialog);
        }
        if (activeOverlayDialog?.Visibility == Visibility.Visible)
        {
            throw new InvalidOperationException("Another overlay dialog is already visible: " + activeOverlayDialog.GetType().Name);
        }

        Visibility previousPlaybackOverlayVisibility = PlaybackOverlayVisibility;
        PlaybackOverlayVisibility = Visibility.Visible;
        try
        {
            UiWindowDialogResult<SettingsWindowCloseReason> result = await ((MainWindowViewModel)DataContext).SettingsDialogService
                .ShowWindowAsync(new UiWindowDialogRequest<SettingsWindow, SettingsWindowCloseReason>(
                    () =>
                    {
                        settingsWindow = CreateSettingsWindowForPresentation();
                        settingsWindow.SetPresentationRequestedTimestamp(requestedTimestamp);
                        return settingsWindow;
                    },
                    window => window.CloseReason,
                    this));
            ThrowIfWindowDialogFailed(result.Status, result.Error, "Settings window");
        }
        finally
        {
            settingsWindow = null;
            PlaybackOverlayVisibility = previousPlaybackOverlayVisibility;
        }
    }

    /// <summary>
    /// shell所有の設定sessionと同じdialog窓口を実設定画面へ接続します。
    /// </summary>
    /// <returns>通常の所有者付き表示へ渡す未表示の設定画面。</returns>
    internal SettingsWindow CreateSettingsWindowForPresentation()
    {
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            throw new InvalidOperationException("Main window view model is unavailable.");
        }

        SettingsWindow createdWindow = new(viewModel.SettingsDialogService, CompleteSettingsWindowApplicationExit)
        {
            DataContext = viewModel.SettingDialog,
            PlaybackPanel = viewModel.PlaybackPanel,
            PlaylistWorkspace = viewModel.PlaylistWorkspace
        };
        createdWindow.RequestApplicationDataUninstall = async (uninstall, songDbPath) =>
        {
            bool accepted = await viewModel.ShellShutdownWorkflow.RequestApplicationDataUninstallAsync(uninstall, songDbPath);
            if (accepted) { CompleteSettingsWindowApplicationExit(createdWindow); }
            return accepted;
        };
        settingsWindowCreated?.Invoke(createdWindow);
        return createdWindow;
    }

    private void CloseSettingsForOwnerShutdown()
    {
        if (settingsWindow == null) { return; }
        settingsWindow.CloseForOwnerShutdown();
    }

    private void CompleteSettingsWindowApplicationExit(SettingsWindow source)
    {
        if (!Dispatcher.CheckAccess())
        {
            throw new InvalidOperationException(
                "The settings window application-exit terminal must run on the MainWindow dispatcher.");
        }

        source.CloseForOwnerShutdown();
        Close();
    }

    private void RunOnUiThread(Action action, bool deferExecution = false)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }
        if (!deferExecution && Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }
        try
        {
            // 再表示は旧画面の await 継続より後へ回し、画面側の後処理も先に完了させる。
            Dispatcher.BeginInvoke(
                deferExecution ? DispatcherPriority.Background : DispatcherPriority.Normal,
                action);
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
        }
    }

    /// <summary>
    /// 非同期の UI 操作を UI スレッドで開始し、完了を待ちません。操作の失敗は、呼出し元へ同期で例外を出さず、
    /// 同じ Dispatcher の未処理例外へ一度だけ出します（ログだけへ格下げしません）。
    /// </summary>
    private void RunOnUiThread(Func<Task> action, bool deferExecution = false)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }
        if (!deferExecution && Dispatcher.CheckAccess())
        {
            StartUiOperationObservingFailure(action);
            return;
        }
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }
        try
        {
            // 再表示は旧画面の await 継続より後へ回し、画面側の後処理も先に完了させる。
            Dispatcher.BeginInvoke(
                deferExecution ? DispatcherPriority.Background : DispatcherPriority.Normal,
                (Action)(() => StartUiOperationObservingFailure(action)));
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
        }
    }

    private void StartUiOperationObservingFailure(Func<Task> action)
    {
        Task operation;
        try
        {
            operation = action();
        }
        catch (Exception failure)
        {
            operation = Task.FromException(failure);
        }
        // 完了済みの Task は同期で観測し、失敗の再送出を次の Dispatcher 操作へ確実に積みます。
        operation.ContinueWith(
            static (completed, state) => ((MainWindow)state).RethrowUiOperationFailureOnDispatcher(completed),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void RethrowUiOperationFailureOnDispatcher(Task completed)
    {
        // 取消も失敗として扱い、成功以外をすべて Dispatcher の未処理例外へ出します。
        if (!completed.IsFaulted && !completed.IsCanceled)
        {
            return;
        }
        Exception failure = completed.IsCanceled
            ? new TaskCanceledException(completed)
            : completed.Exception.InnerExceptions.Count == 1
                ? completed.Exception.InnerException
                : completed.Exception;
        // Dispatcher の終了の開始後は BeginInvoke が Aborted になるだけで失敗が消えるため、先に確かめて診断へ残します。
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            TryLogMainWindowFailure(failure, "MainWindow UI operation failed after dispatcher shutdown");
            return;
        }
        try
        {
            DispatcherOperation posted = Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                (Action)(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw()));
            if (posted.Status == DispatcherOperationStatus.Aborted)
            {
                TryLogMainWindowFailure(failure, "MainWindow UI operation failed after dispatcher shutdown");
            }
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            TryLogMainWindowFailure(failure, "MainWindow UI operation failed after dispatcher shutdown");
        }
    }

    private void RunOnUiThreadSynchronously(Action action)
    {
        if (action == null)
        {
            throw new ArgumentNullException(nameof(action));
        }
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }
        try
        {
            Dispatcher.Invoke(DispatcherPriority.Normal, action);
        }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
        }
    }

    private void MainWindow_PlaylistUrlInstallTreeExpansionRequested()
    {
        playlistWorkspaceTerminals.UrlInstallTreeExpansion.ExpandInstallTree();
    }

    private void playbackPanelViewPlaybackStarting(object sender, RoutedEventArgs e) => scrollIntoView();

    private void playbackPanelViewPlaybackStarted(object sender, RoutedEventArgs e) => RestorePlaybackSurfaceAndFocusTable();

    private void ApplySavedTreeViewWidth()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            gridColumn0.Width = new GridLength(viewModel.ViewSettings.TreeViewWidth);
        }
    }

    /// <summary>
    /// アプリケーション起動時に、ViewModel が初期一覧のモードを決めたときと同じ捕捉済みの設定値で初期選択を行います。
    /// 真ならインストールの保留、偽ならライブラリのルートを選びます。設定の変更は次回起動の初期選択にだけ使い、
    /// 実行中のツリー選択は動かしません。
    /// </summary>
    private void ApplyStartupInitialSelectionRequest()
    {
        if (startupInitialSelectionApplied)
        {
            return;
        }
        startupInitialSelectionApplied = true;
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        bool selectInstallPending = viewModel.StartupInitialSelectionIsInstallPending;
        if (viewModel.ProgressHub.StartupProgress.IsStartupUiInteractionBlocked)
        {
            QueueStartupInitialSelectionUntilOperable(viewModel.ProgressHub.StartupProgress, selectInstallPending);
            return;
        }
        ApplyStartupInitialSelectionNow(selectInstallPending);
    }

    private void QueueStartupInitialSelectionUntilOperable(StartupProgressWorkflowOwner startupProgress, bool selectInstallPending)
    {
        if (_startupInitialSelectionReadyHandler != null)
        {
            return;
        }
        _startupInitialSelectionReadyOwner = startupProgress;
        _startupInitialSelectionReadyHandler = delegate (object _, PropertyChangedEventArgs args)
        {
            if (args == null
                || args.PropertyName != nameof(StartupProgressWorkflowOwner.IsStartupUiInteractionBlocked)
                || startupProgress.IsStartupUiInteractionBlocked)
            {
                return;
            }
            startupProgress.PropertyChanged -= _startupInitialSelectionReadyHandler;
            _startupInitialSelectionReadyHandler = null;
            _startupInitialSelectionReadyOwner = null;
            ApplyStartupInitialSelectionNow(selectInstallPending);
        };
        startupProgress.PropertyChanged += _startupInitialSelectionReadyHandler;
    }

    /// <summary>
    /// 初期一覧は構築時に同じ設定値のモードで作られているため、選択の反映では一覧の再要求をしません。
    /// 解除から実行までの間に利用者が選んだ場合は、その選択を優先して何も選びません。
    /// </summary>
    private void ApplyStartupInitialSelectionNow(bool selectInstallPending)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)delegate
        {
            if (IsShellClosingOrClosed()
                || treeView.SelectedItem != null
                || treeViewPlaylist.SelectedItem != null)
            {
                return;
            }
            startupInitialSelectionInProgress = true;
            try
            {
                if (selectInstallPending)
                {
                    if (treeViewItemInstall != null)
                    {
                        treeViewItemInstall.IsExpanded = true;
                    }
                    if (treeViewItemInstallPending != null)
                    {
                        treeViewItemInstallPending.IsExpanded = true;
                        treeViewItemInstallPending.IsSelected = true;
                    }
                }
                else if (treeViewItemLibraryRoot != null)
                {
                    treeViewItemLibraryRoot.IsSelected = true;
                }
            }
            finally
            {
                startupInitialSelectionInProgress = false;
            }
        });
    }

    /// <summary>
    /// 指定 Visual 配下に存在する特定型の子要素数を数えます。
    /// </summary>
    /// <typeparam name="T">数えたい Visual 型。</typeparam>
    /// <param name="root">探索開始要素。</param>
    /// <param name="maxCount">上限件数。</param>
    /// <returns>見つかった要素数。</returns>

    private void CloseWindow(object sender, ExecutedRoutedEventArgs e)
    {
        Close();
    }

    private void MinimizeWindow(object sender, ExecutedRoutedEventArgs e)
    {
        base.WindowState = WindowState.Minimized;
    }

    private void MaximizeWindow(object sender, ExecutedRoutedEventArgs e)
    {
        base.WindowState = ((base.WindowState != WindowState.Maximized) ? WindowState.Maximized : WindowState.Normal);
    }

    /// <summary>
    /// メインウィンドウに対してファイルやフォルダーがドラッグ＆ドロップされた際の完了処理イベント。
    /// ドロップされたパス一覧を取得し、譜面ファイルのインストール処理を開始します。
    /// </summary>
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var viewModel = base.DataContext as MainWindowViewModel;
        DroppedInstallDropDecision decision = DroppedInstallDropTerminal.Evaluate(
            e.Data,
            viewModel == null
                ? null
                : paths => viewModel.PackageInstallWorkflow.AcquireAndTryEnqueueDroppedPaths(paths));
        e.Effects = decision.Effects;

        if (decision.LogUnsupportedFormats)
        {
            LogUnsupportedDropFormats(e.Data);
        }
        if (decision.Exception != null)
        {
            NLogWrapper.FileLogger?.Warn(
                decision.Exception,
                "drop_ingress failed warning=" + decision.WarningKind);
        }
        else if (decision.WarningKind == DroppedInstallDropWarningKind.QueueUnavailable)
        {
            NLogWrapper.FileLogger?.Warn("drop_ingress rejected because the install queue was unavailable");
        }

        switch (decision.WarningKind)
        {
            case DroppedInstallDropWarningKind.UnsupportedFormat:
                await ShowDropInstallWarningAsync(BeMusicSeeker.Properties.Resources.Warn_DropInstallUnsupportedFormat);
                break;
            case DroppedInstallDropWarningKind.IngressFailed:
                await ShowDropInstallWarningAsync(BeMusicSeeker.Properties.Resources.Warn_DropInstallIngressFailed);
                break;
            case DroppedInstallDropWarningKind.QueueUnavailable:
                await ShowDropInstallWarningAsync(BeMusicSeeker.Properties.Resources.Warn_PackageInstallUnavailable);
                break;
        }

        if (decision.ExpandPendingTree)
        {
            newlyInstalledTreeViewItem.IsExpanded = true;
        }
    }

    /// <summary>
    /// ドロップの警告を窓口で表示します。任意の通知なので、表示の失敗はログに残すだけにし、
    /// async void のハンドラーから例外を出しません。Effects と Handled は呼び出し前に確定済みです。
    /// </summary>
    private async Task ShowDropInstallWarningAsync(string message)
    {
        await ShowOptionalNotificationAsync(
            new UiMessageRequest(
                message,
                BeMusicSeeker.Properties.Resources.Warning,
                MessageBoxButton.OK,
                MessageBoxImage.Exclamation,
                MessageBoxResult.OK,
                owner: this),
            "drop_ingress warning notification");
    }

    /// <summary>
    /// 共通の窓口で任意の通知を表示します。表示できなかった場合や例外は、成功とも元の操作の失敗とも読み替えず、ログに残すだけにします。
    /// </summary>
    private async Task ShowOptionalNotificationAsync(UiMessageRequest request, string routeName)
    {
        try
        {
            UiDialogResult notification = await dialogService.ShowMessageAsync(request);
            if (notification is not { IsShown: true })
            {
                TryLogMainWindowFailure(
                    notification?.Exception
                        ?? new InvalidOperationException(
                            routeName + " was not shown (" + (notification?.Status.ToString() ?? "no result") + ")."),
                    routeName);
            }
        }
        catch (Exception exception)
        {
            TryLogMainWindowFailure(exception, routeName);
        }
    }

    private static void LogUnsupportedDropFormats(IDataObject data)
    {
        try
        {
            string nativeFormats = string.Join(",", data?.GetFormats(autoConvert: false) ?? []);
            string convertedFormats = string.Join(",", data?.GetFormats(autoConvert: true) ?? []);
            NLogWrapper.FileLogger?.Info(
                "drop_ingress unsupported formats native=" + nativeFormats + " converted=" + convertedFormats);
        }
        catch (Exception exception)
        {
            NLogWrapper.FileLogger?.Warn(exception, "drop_ingress format diagnostics failed");
        }
    }
    /// <summary>
    /// メインウィンドウ内へファイルをドラッグ中（ホバー中）のイベント。
    /// ドロップされたデータがファイル(FileDrop)形式である場合のみ、カーソルエフェクトを「Copy（追加）」に変更します。
    /// </summary>
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: true))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }
    /// <summary>
    /// メインウィンドウ上でマウスの左ボタンが押し込まれた際の処理。
    /// 一覧やツリーなどの操作可能要素以外をクリックしたと判定された場合、
    /// ウィンドウ全体をドラッグ移動できるようにします (DragMove)。
    /// </summary>
    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!(customTableView?.IsMouseOver ?? false) && !(customTablePlaylistSummary?.IsMouseOver ?? false) && !(treeView?.IsMouseOver ?? false))
        {
            DragMove();
        }
    }
    /// <summary>
    /// ウィンドウの表示状態（最大化、最小化、通常）が変更された際に呼び出され、
    /// ウィンドウ境界のマージンを調整します（最大化時の見切れ防止）。
    /// </summary>
    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (((Window)sender).WindowState == WindowState.Maximized)
        {
            windowBorder.Margin = new Thickness(8.0);
        }
        else
        {
            windowBorder.Margin = new Thickness(0.0);
        }
    }

    /// <summary>
    /// ウィンドウの内部リソースとHWNDが初期化された直後に呼び出されます。
    /// パネル状態の整合性確認、および前回終了時のウィンドウ配置（最大化状態や座標）の
    /// 復元を行います。
    /// </summary>
    /// <param name="e">イベントデータ。</param>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        playbackPanelView.EnsureSelectedSurfaceAvailable();
        try
        {
            if (DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            Win32API.WINDOWPLACEMENT lpwndpl = Win32WindowPlacementAdapter.ToNative(
                MainWindowViewSettingsPolicy.ResolveRestorePlacement(viewModel.ViewSettings.WindowPlacement));
            lpwndpl.Length = Marshal.SizeOf(typeof(Win32API.WINDOWPLACEMENT));
            Win32API.SetWindowPlacement(new WindowInteropHelper(this).Handle, ref lpwndpl);
        }
        catch
        {
        }
    }

    private async Task CompleteCloseAfterShellRequestAsync(Task<ShellShutdownWorkflowCompletionReceipt> closeRequest)
    {
        await closeRequest.ConfigureAwait(true);
        await CompleteTerminalShutdownOnDispatcherAsync().ConfigureAwait(true);
    }

    private async Task CompleteTerminalShutdownOnDispatcherAsync()
    {
        await base.Dispatcher.InvokeAsync(ApplyTerminalShutdown).Task.Unwrap().ConfigureAwait(true);
    }

    private Task ApplyTerminalShutdown()
    {
        if (Interlocked.CompareExchange(ref terminalShutdownStarted, 1, 0) != 0)
        {
            return terminalShutdownCompletion;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        terminalShutdownCompletion = completion.Task;
        _ = ApplyTerminalShutdownAndPublishAsync(completion);
        return completion.Task;
    }

    private async Task ApplyTerminalShutdownAndPublishAsync(TaskCompletionSource completion)
    {
        try
        {
            await ApplyTerminalShutdownAsync().ConfigureAwait(true);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception) { completion.TrySetException(exception); }
    }

    private async Task ApplyTerminalShutdownAsync()
    {
        var viewModel = base.DataContext as MainWindowViewModel;
        PlaylistPropertyDialog propertyDialog = activePlaylistPropertyDialog;
        PlaylistSummaryBulkEditDialog bulkEditDialog = activePlaylistSummaryBulkEditDialog;
        Task propertyOperationTask = propertyDialog?.WaitForOperationCompletionAsync() ?? Task.CompletedTask;
        Task settingsOperationTask = viewModel?.SettingDialog.SettingsOperationCompletionTask ?? Task.CompletedTask;
        Task bulkApplyTask = bulkEditDialog?.WaitForApplyCompletionAsync() ?? Task.CompletedTask;
        Task propertyCleanupTask = playlistPropertyDialogCleanupTask ?? Task.CompletedTask;
        Task bulkCleanupTask = playlistSummaryBulkEditDialogCleanupTask ?? Task.CompletedTask;

        propertyDialog?.CloseForOwnerShutdown();
        bulkEditDialog?.CloseForOwnerShutdown();
        CloseSettingsForOwnerShutdown();
        activePlaylistImportDialog?.Close();
        // 表示を先に失効させ、一覧完了後や照会finallyから後続照会が開始されない状態で捕捉する。
        viewModel?.SettingDialog.SetPresentationActive(false);
        Task settingsAudioTask = viewModel?.SettingDialog.AudioSettingsCompletionTask ?? Task.CompletedTask;
        Task lampCleanupTask = playlistLampViewerWindowManager.DisposeAsync().AsTask();
        Task chartPropertiesReadTask = chartPropertiesWindowManager.CompleteShutdownAsync();

        // The dialog owns its operation and session lifetime.  Keep the owner alive until
        // the operation, forced close, DataContext detach, and workspace cleanup have all
        // reached their terminal signals.
        await Task.WhenAll(propertyOperationTask, bulkApplyTask, settingsAudioTask, settingsOperationTask,
            lampCleanupTask, propertyCleanupTask, bulkCleanupTask, chartPropertiesReadTask,
            playlistImportDialogCleanupTask).ConfigureAwait(true);

        CaptureWindowStateForClosing();
        if (viewModel?.ShellShutdownWorkflow is { } shellShutdownWorkflow)
        {
            await shellShutdownWorkflow.CompleteTerminalShutdownAsync().ConfigureAwait(true);
            terminalWindowCloseAuthorized = true;
            shellShutdownWorkflow.RequestTerminalApplicationShutdown();
        }
        else
        {
            Close();
        }
    }

    private void MainWindow_Closed(object sender, EventArgs e)
    {
        playbackPanelView.DisposePlayerHost();
        activePlaylistImportDialog?.Close();
        activePlaylistPropertyDialog?.CloseForOwnerShutdown();
        activePlaylistSummaryBulkEditDialog?.CloseForOwnerShutdown();
        playlistLampViewerWindowManager.Dispose();
        chartPropertiesWindowManager.BeginShutdown();
        CaptureWindowStateForClosing();
        UnsubscribeViewModelUiInteractions();
    }

    /// <summary>
    /// ウィンドウが閉じられる直前に呼び出されます。
    /// 現在のUI状態（TreeViewの幅、ウィンドウの配置や最大化状態など）を
    /// MainWindow の view settings store に反映します。
    /// </summary>
    /// <param name="e">キャンセル可能なイベントデータ。</param>
    protected override void OnClosing(CancelEventArgs e)
    {
        CancelPendingPlaylistFolderRename();
        var closingViewModel = base.DataContext as MainWindowViewModel;
        if (closingViewModel?.ShellShutdownWorkflow is { } shellShutdownWorkflow
            && !terminalWindowCloseAuthorized)
        {
            e.Cancel = true;
            bool closeRequestStarted = shellShutdownWorkflow.TryBeginWindowCloseRequest(out Task<ShellShutdownWorkflowCompletionReceipt> closeRequest);
            chartPropertiesWindowManager.BeginShutdown();
            // Pの実終端待ちより前に所有dialogへcloseを伝えます。applyは捨てず、
            // 後段で実Task・DataContext回収までjoinするため終了待ちとの循環を作りません。
            activePlaylistPropertyDialog?.CloseForOwnerShutdown();
            activePlaylistSummaryBulkEditDialog?.CloseForOwnerShutdown();
            CloseSettingsForOwnerShutdown();
            activePlaylistImportDialog?.Close();
            CancelRelatedDocumentRequest();
            CloseContextMenuIfOpen(_lastOpenedContextMenu);
            if (closeRequestStarted)
            {
                closeCompletion = CompleteCloseAfterShellRequestAsync(closeRequest);
                closeCompletion.ObserveFault("MainWindow.CompleteCloseAfterShellRequest");
            }
            return;
        }
        MainWindowViewModel viewModel = closingViewModel;
        if (_startupInitialSelectionReadyOwner != null && _startupInitialSelectionReadyHandler != null)
        {
            _startupInitialSelectionReadyOwner.PropertyChanged -= _startupInitialSelectionReadyHandler;
            _startupInitialSelectionReadyHandler = null;
            _startupInitialSelectionReadyOwner = null;
        }
        if (viewModel != null)
        {
            viewModel.PlaylistWorkspace.DetailFolderSelectionRemapped -= PlaylistDetailFolderSelectionRemapped;
        }
        CancelRelatedDocumentRequest();
        CloseContextMenuIfOpen(_lastOpenedContextMenu);
        activePlaylistPropertyDialog?.CloseForOwnerShutdown();
        activePlaylistSummaryBulkEditDialog?.CloseForOwnerShutdown();
        CloseSettingsForOwnerShutdown();
        activePlaylistImportDialog?.Close();
        playlistLampViewerWindowManager.CloseAll();
        chartPropertiesWindowManager.BeginShutdown();
        base.OnClosing(e);
        CaptureWindowStateForClosing();
    }

    private void CaptureWindowStateForClosing()
    {
        if (windowStateCapturedForClosing)
        {
            return;
        }
        windowStateCapturedForClosing = true;
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            viewModel.ViewSettings.CaptureTreeViewWidth(
                gridColumn0.ActualWidth,
                gridColumn0.Width.IsAbsolute ? gridColumn0.Width.Value : double.NaN);
        }
        catch (Exception ex)
        {
            NLogWrapper.FileLogger?.Warn("Failed to capture tree view width: " + ex.Message);
        }
        try
        {
            Win32API.WINDOWPLACEMENT lpwndpl = default;
            Win32API.GetWindowPlacement(new WindowInteropHelper(this).Handle, ref lpwndpl);
            viewModel.ViewSettings.CaptureWindowPlacement(Win32WindowPlacementAdapter.FromNative(lpwndpl));
        }
        catch (Exception ex)
        {
            NLogWrapper.FileLogger?.Warn("Failed to capture window placement: " + ex.Message);
        }
    }
    private static void CloseContextMenuIfOpen(ContextMenu contextMenu)
    {
        if (contextMenu != null && contextMenu.IsOpen)
        {
            contextMenu.IsOpen = false;
        }
    }

    private bool ShouldBlockStartupUiInteraction(string action)
    {
        if (IsShellClosingOrClosed())
        {
            LogStartupUiBlocked(action, "closing");
            return true;
        }
        if (base.DataContext is MainWindowViewModel viewModel
            && viewModel.ProgressHub.StartupProgress.IsStartupUiInteractionBlocked)
        {
            LogStartupUiBlocked(action, "startup");
            return true;
        }
        return false;
    }

    private bool ShouldBlockChartPackageMutationInteraction(string action)
    {
        if (base.DataContext is MainWindowViewModel viewModel && viewModel.ChartMutationActivity.IsActive)
        {
            installPerformanceLogger?.Info("chart_package_mutation_ui_blocked action=" + action);
            return true;
        }
        return false;
    }

    private static void LogStartupUiBlocked(string action, string reason)
    {
        installPerformanceLogger?.Info("startup_ui_blocked action=" + action + " reason=" + reason);
    }

    private void customTableView_FirstRenderCompleted(object sender, CustomTableFirstRenderCompletedEventArgs e)
    {
        if (!installPerformanceLoggingEnabled)
        {
            return;
        }
        var stateLogStopwatch = Stopwatch.StartNew();
        var viewModel = base.DataContext as MainWindowViewModel;
        long sourceGenerationId = viewModel?.PlaylistWorkspace.DetailSourceGenerationId ?? 0L;
        long viewGenerationId = viewModel?.PlaylistWorkspace.DetailViewGenerationId ?? 0L;
        TableFirstVisibleTiming timing = default;
        bool hasPlaylistTiming = viewModel != null
            && viewModel.PlaylistWorkspace.TryCreateDetailOpenVisibleTiming(
                sourceGenerationId,
                viewGenerationId,
                out timing);
        if (!hasPlaylistTiming)
        {
            timing = new TableFirstVisibleTiming(-1, -1L, -1L, e.FirstRenderMs, -1L, e.RowCount);
        }
        long stateLogMs = stateLogStopwatch.ElapsedMilliseconds;
        var metrics = new TableFirstVisibleMetrics(
            "CustomTableView",
            "custom_onrender",
            sourceGenerationId,
            viewGenerationId,
            e.RowCount,
            e.VisibleRowCount,
            e.VisibleColumnCount,
            e.VisibleCellCount,
            e.FirstRenderMs,
            e.RenderWorkMs,
            e.TextCacheHitRate,
            stateLogMs,
            timing,
            e.IsPreparationRender);
        installPerformanceLogger.Info(TableFirstVisibleLogFormatter.Format(metrics));
        if (Net10PerformanceLog.IsEnabled
            && !hasPlaylistTiming
            && viewModel?.MainChartList.LastCompletion.RequestId > 0L)
        {
            MainChartListCompletion completion = viewModel.MainChartList.LastCompletion;
            if (completion.RequestId == lastNormalLibraryFirstVisibleRequestId)
            {
                return;
            }
            lastNormalLibraryFirstVisibleRequestId = completion.RequestId;
            Net10PerformanceLog.Write(
                PerformanceInteraction.Existing("normal_library", completion.RequestId),
                "first_useful_visible",
                "rows=" + e.RowCount
                + " visibleRows=" + e.VisibleRowCount
                + " firstRenderMs=" + e.FirstRenderMs);
        }
        if (hasPlaylistTiming && !(e.IsPreparationRender && timing.ViewCount > 0))
        {
            viewModel.PlaylistWorkspace.TryLogDetailOpenVisibleCompleted(
                "custom_onrender",
                sourceGenerationId,
                viewGenerationId);
        }
    }

    private void customTablePlaylistSummary_FirstRenderCompleted(
        object sender,
        CustomTableFirstRenderCompletedEventArgs e)
    {
        if (!Net10PerformanceLog.IsEnabled
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        if (!viewModel.PlaylistWorkspace.TryGetAppliedPlaylistSummaryPerformanceInteraction(
                out PerformanceInteraction interaction))
        {
            return;
        }
        if (interaction == lastPlaylistSummaryFirstVisibleInteraction)
        {
            return;
        }
        lastPlaylistSummaryFirstVisibleInteraction = interaction;
        Net10PerformanceLog.Write(
            interaction,
            "first_useful_visible",
            "rows=" + e.RowCount
            + " visibleRows=" + e.VisibleRowCount
            + " firstRenderMs=" + e.FirstRenderMs
            + " preparation=" + e.IsPreparationRender.ToString().ToLowerInvariant());
    }

    private void customTableView_SortRequested(object sender, CustomTableSortRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_sort"))
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || string.IsNullOrWhiteSpace(e.SortMemberPath))
        {
            return;
        }
        viewModel.MainChartList.RequestSort(e.SortMemberPath, e.Direction);
    }

    private void customTablePlaylistSummary_SortRequested(object sender, CustomTableSortRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_sort"))
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || string.IsNullOrWhiteSpace(e.SortMemberPath))
        {
            return;
        }
        viewModel.PlaylistWorkspace.RequestPlaylistSummarySort(e.SortMemberPath, e.Direction);
    }

    private void customTablePlaylistSummary_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!IsPlaylistSummaryBmtSortDropAllowed(e, out _, out _, out int visibleInsertIndex))
        {
            ClearPlaylistSummaryBmtSortDropPreview();
            if (CustomTableDataTransfer.HasRowDragKind(e.Data, CustomTableRowDragKind.PlaylistSummaryRows))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            }
            return;
        }
        customTablePlaylistSummary?.SetRowDropInsertPreview(visibleInsertIndex);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private async void customTablePlaylistSummary_Drop(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        try
        {
            if (!IsPlaylistSummaryBmtSortDropAllowed(e, out List<PlaylistSummaryRow> draggedRows, out PlaylistSummaryRow primaryDraggedRow, out int visibleInsertIndex))
            {
                if (CustomTableDataTransfer.HasRowDragKind(e.Data, CustomTableRowDragKind.PlaylistSummaryRows))
                {
                    e.Handled = true;
                }
                return;
            }
            e.Handled = true;
            List<PlaylistSummaryRow> visibleRows = GetVisiblePlaylistSummaryRowsSnapshot();
            int? currentPlaylistId = primaryDraggedRow?.PlaylistId ?? draggedRows.FirstOrDefault(row => row?.PlaylistId != null)?.PlaylistId;
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                try
                {
                    await viewModel.PlaylistWorkspace.DropSummaryRowsInBmtOrderAsync(
                        visibleRows,
                        draggedRows,
                        visibleInsertIndex,
                        currentPlaylistId);
                    e.Effects = DragDropEffects.Move;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception exception)
                {
                    await NotifyMainWindowOperationFailureAsync(exception, "customTablePlaylistSummary_Drop");
                }
            }
        }
        finally
        {
            ClearPlaylistSummaryBmtSortDropPreview();
        }
    }

    private void customTablePlaylistSummary_PreviewDragLeave(object sender, DragEventArgs e)
    {
        if (CustomTableDataTransfer.HasRowDragKind(e.Data, CustomTableRowDragKind.PlaylistSummaryRows))
        {
            ClearPlaylistSummaryBmtSortDropPreview();
        }
    }

    private void ClearPlaylistSummaryBmtSortDropPreview()
    {
        customTablePlaylistSummary?.ClearRowDropInsertPreview();
    }

    private bool IsPlaylistSummaryBmtSortDropAllowed(DragEventArgs e, out List<PlaylistSummaryRow> draggedRows, out PlaylistSummaryRow primaryDraggedRow, out int visibleInsertIndex)
    {
        draggedRows = [];
        primaryDraggedRow = null;
        visibleInsertIndex = -1;
        if (e?.Data == null
            || !CustomTableDataTransfer.HasRowDragKind(e.Data, CustomTableRowDragKind.PlaylistSummaryRows)
            || base.DataContext is not MainWindowViewModel viewModel
            || !CustomTableDataTransfer.TryGetSelectedRows(e.Data, out List<object> selectedRows))
        {
            return false;
        }
        draggedRows = [.. selectedRows.OfType<PlaylistSummaryRow>().Where(row => row?.TableRef != null && row.PlaylistId.HasValue)];
        if (!viewModel.PlaylistWorkspace.CanDropSummaryRowsInBmtOrder(draggedRows))
        {
            return false;
        }
        if (CustomTableDataTransfer.TryGetPrimaryRow(e.Data, out object primaryRow)
            && primaryRow is PlaylistSummaryRow primaryPlaylistSummaryRow
            && draggedRows.Contains(primaryPlaylistSummaryRow))
        {
            primaryDraggedRow = primaryPlaylistSummaryRow;
        }
        primaryDraggedRow ??= draggedRows.FirstOrDefault();
        visibleInsertIndex = ResolvePlaylistSummaryVisibleInsertIndex(e);
        return visibleInsertIndex >= 0;
    }

    private int ResolvePlaylistSummaryVisibleInsertIndex(DragEventArgs e)
    {
        IList rows = customTablePlaylistSummary?.ItemsSource;
        if (rows == null)
        {
            return -1;
        }
        if (rows.Count == 0)
        {
            return 0;
        }
        Point point = e.GetPosition(customTablePlaylistSummary);
        CustomTableHitTestResult hit = customTablePlaylistSummary.HitTestTable(point);
        if (hit.Kind == CustomTableHitKind.Header)
        {
            return 0;
        }
        if (hit.Kind != CustomTableHitKind.Cell)
        {
            if (customTablePlaylistSummary == null || point.X < 0d || point.X >= customTablePlaylistSummary.SurfaceWidth)
            {
                return -1;
            }
            return ResolvePlaylistSummaryVisibleInsertIndexFromPointY(point.Y, rows.Count);
        }
        bool insertAfterTarget = point.Y >= hit.CellRect.Top + (hit.CellRect.Height / 2d);
        return Math.Max(0, Math.Min(rows.Count, hit.RowIndex + (insertAfterTarget ? 1 : 0)));
    }

    private int ResolvePlaylistSummaryVisibleInsertIndexFromPointY(double y, int rowCount)
    {
        if (customTablePlaylistSummary == null || rowCount <= 0)
        {
            return 0;
        }
        CustomTableRowGeometry rowGeometry = customTablePlaylistSummary.RowGeometry;
        if (y < rowGeometry.HeaderHeight)
        {
            return 0;
        }
        int firstVisibleRowIndex = customTablePlaylistSummary.FirstVisibleRowIndex;
        int lastVisibleRowExclusive = Math.Min(rowCount, firstVisibleRowIndex + rowGeometry.DrawableRowCapacity);
        int slot = rowGeometry.RowSlotAt(y);
        int rowIndex = firstVisibleRowIndex + slot;
        if (rowIndex < firstVisibleRowIndex)
        {
            return firstVisibleRowIndex;
        }
        if (rowIndex >= lastVisibleRowExclusive)
        {
            return rowCount;
        }
        bool insertAfterTarget = y >= rowGeometry.RowTop(slot) + rowGeometry.RowHeight / 2d;
        return Math.Max(0, Math.Min(rowCount, rowIndex + (insertAfterTarget ? 1 : 0)));
    }

    private List<PlaylistSummaryRow> GetVisiblePlaylistSummaryRowsSnapshot()
    {
        return [.. (customTablePlaylistSummary?.ItemsSource?.OfType<PlaylistSummaryRow>() ?? Enumerable.Empty<PlaylistSummaryRow>())
            .Where(row => row != null)];
    }

    private void customTableView_SelectionChanged(object sender, CustomTableSelectionChangedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            if (viewModel.PlaylistWorkspace.IsPlaylistDetailViewActive)
            {
                NLogWrapper.FileLogger?.Info("custom_table_selection_changed selectedIndex=" + e.SelectedIndex + " selectedCount=" + e.SelectedCount);
            }
            playbackTerminal.HandleTableSelection(e.SelectedRow);
        }
    }

    private void MainWindow_PlaylistLampNavigationRequested(
        object sender,
        PlaylistLampNavigationRequestedEventArgs request)
    {
        if (request?.Selection?.Table == null)
        {
            return;
        }

        suppressPlaylistLampTreeSelection = true;
        bool navigationApplied = false;
        try
        {
            if (!TrySelectPlaylistTreeItem(
                request.Selection.Table,
                out _,
                out _))
            {
                return;
            }
            TreeViewItem tableTreeViewItem = TryGetPlaylistTreeViewItem(
                request.Selection.Table,
                out _,
                out _);
            if (tableTreeViewItem == null)
            {
                return;
            }
            if (request.Request?.Scope == PlaylistLampViewerNavigationScope.Overall)
            {
                // An overall graph category targets the table root.  The typed scope is
                // authoritative; do not reinterpret it as a folder with a sentinel name.
                tableTreeViewItem.IsExpanded = true;
                tableTreeViewItem.UpdateLayout();
                navigationApplied = true;
                return;
            }
            PlaylistFolderNode folderNode = tableTreeViewItem.Items
                .OfType<PlaylistFolderNode>()
                .FirstOrDefault(candidate => candidate != null
                    && candidate.SpecialKind == PlaylistFolderNodeSpecialKind.None
                    && string.Equals(
                        candidate.FolderName,
                        request.Selection.FolderName,
                        StringComparison.Ordinal));
            if (folderNode == null)
            {
                return;
            }
            tableTreeViewItem.IsExpanded = true;
            tableTreeViewItem.UpdateLayout();
            if (!TrySelectChildTreeViewItemByDataContext(
                tableTreeViewItem,
                folderNode,
                "playlist_lamp_navigation"))
            {
                return;
            }
            navigationApplied = true;
        }
        finally
        {
            suppressPlaylistLampTreeSelection = false;
            if (navigationApplied)
            {
                mainWindowForegroundTerminal.FocusMainWindow();
            }
        }
    }

    private void customTableView_RowActivated(object sender, CustomTableRowRequestedEventArgs e) =>
        RequestPlaybackFromTable(e.RowIndex, e.Row).ObserveFault("MainWindow.ActivatePlaybackRow");

    /// <summary>構成済み表の行をそのまま再生ownerへ渡し、受付後の面要求を現在のView接続へ向けます。</summary>
    /// <returns>転送した再生要求の実終端。面要求のUI配送は別に進みます。</returns>
    /// <param name="receipt">当該入力だけの受取先。通常入力では省略し、再生・通知・停止の所有は変えません。</param>
    internal Task RequestPlaybackFromTable(int rowIndex, object row, PlaybackInputReceipt receipt = null)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_row_activate")
            || base.DataContext is not MainWindowViewModel)
        {
            return Task.CompletedTask;
        }
        return playbackTerminal.HandleTableRowActivation(rowIndex, row,
            playbackPanelView.CaptureBmsPlayerSurfaceRequest(), receipt);
    }

    /// <summary>構成済み再生面の通常開始入力を転送します。</summary>
    internal Task RequestStartPlayback(PlaybackInputReceipt receipt) => playbackPanelView.RequestPlaybackFromPlayButton(receipt);

    /// <summary>構成済み再生面の通常次入力を転送します。</summary>
    internal Task RequestNextPlayback(PlaybackInputReceipt receipt) => playbackPanelView.RequestNextPlayback(receipt);

    /// <summary>構成済み再生面の通常停止入力を転送します。</summary>
    internal Task RequestStopPlayback(PlaybackInputReceipt receipt) => playbackPanelView.RequestStopPlayback(receipt);

    private void customTablePlaylistSummary_RowActivated(object sender, CustomTableRowRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_row_activate"))
        {
            return;
        }
        if (e.Row is PlaylistSummaryRow playlistSummaryRow)
        {
            TrySelectPlaylistTreeItemFromSummary(playlistSummaryRow);
        }
    }

    private void customTableView_RowContextMenuRequested(object sender, CustomTableRowRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_row_context_menu"))
        {
            return;
        }
        if (ShouldBlockChartPackageMutationInteraction("custom_table_row_context_menu"))
        {
            return;
        }
        if (e.Row == null || !TryGetTableContextMenuResource(e.Row, "custom_table_context_menu_assign", out ContextMenu contextMenu, out _))
        {
            return;
        }
        CloseContextMenuIfOpen(contextMenu);
        contextMenu.Tag = new CustomTableContextMenuContext(e.Row, e.RowIndex);
        contextMenu.PlacementTarget = customTableView;
        contextMenu.Placement = e.OpenAtMousePosition ? PlacementMode.MousePoint : PlacementMode.Bottom;
        contextMenu.IsOpen = true;
    }

    private sealed class PlaylistSummaryContextMenuContext(PlaylistSummaryRow row, int rowIndex, BMSTable[] selectedTables)
        : CustomTableContextMenuContext(row, rowIndex)
    {
        internal IReadOnlyList<BMSTable> SelectedTables { get; } = Array.AsReadOnly(selectedTables);
    }

    private void customTablePlaylistSummary_RowContextMenuRequested(object sender, CustomTableRowRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_context_menu"))
        {
            return;
        }
        if (e.Row is not PlaylistSummaryRow row)
        {
            return;
        }
        if (TryFindResource("playlistSummaryContextMenu") is not ContextMenu contextMenu)
        {
            return;
        }
        CloseContextMenuIfOpen(contextMenu);
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            // 内蔵表など、外部で開けるページがない行では「ページを開く」を無効にし、押しても何も起きない項目にしない。
            foreach (MenuItem item in contextMenu.Items.OfType<MenuItem>())
            {
                if (item.Name == "playlistSummaryContextMenuOpenPage")
                {
                    item.IsEnabled = viewModel.PlaylistWorkspace.CanOpenPlaylistSummaryRowPage(row);
                }
            }
        }
        contextMenu.Tag = new PlaylistSummaryContextMenuContext(row, e.RowIndex,
            getSelectedPlaylistSummaryRows(row).Select(selected => selected.TableRef).ToArray());
        contextMenu.PlacementTarget = customTablePlaylistSummary;
        contextMenu.Placement = e.OpenAtMousePosition ? PlacementMode.MousePoint : PlacementMode.Bottom;
        contextMenu.IsOpen = true;
    }

    private void customTableView_HeaderContextMenuRequested(object sender, CustomTableHeaderRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_column_header_context_menu"))
        {
            return;
        }
        CustomTableColumnSettings columnSettings = (customTableView.DataContext as MainChartListViewModel)?.ColumnsSettings;
        if (TryFindResource(ResolveMainColumnHeaderContextMenuResourceKey(columnSettings)) is not ContextMenu contextMenu)
        {
            return;
        }
        CloseContextMenuIfOpen(contextMenu);
        contextMenu.Tag = null;
        contextMenu.PlacementTarget = customTableView;
        contextMenu.Placement = e.OpenAtMousePosition ? PlacementMode.MousePoint : PlacementMode.Bottom;
        contextMenu.IsOpen = true;
    }

    internal static string ResolveMainColumnHeaderContextMenuResourceKey(CustomTableColumnSettings columnSettings)
    {
        return columnSettings?.Kind == CustomTableColumnSettings.ViewKind.PLAY_HISTORY
            ? "playHistoryColumnHeaderContextMenu"
            : "tableColumnHeaderContextMenu";
    }

    private void customTablePlaylistSummary_HeaderContextMenuRequested(object sender, CustomTableHeaderRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_column_header_context_menu"))
        {
            return;
        }
        if (TryFindResource("playlistSummaryColumnHeaderContextMenu") is not ContextMenu contextMenu)
        {
            return;
        }
        CloseContextMenuIfOpen(contextMenu);
        contextMenu.Tag = null;
        contextMenu.PlacementTarget = customTablePlaylistSummary;
        contextMenu.Placement = e.OpenAtMousePosition ? PlacementMode.MousePoint : PlacementMode.Bottom;
        contextMenu.IsOpen = true;
    }

    private void customTablePlaylistSummary_CellEditBeginning(object sender, CustomTableCellEditBeginningEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_cell_edit_beginning"))
        {
            e.Cancel = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel
            || e.Row is not PlaylistSummaryRow playlistSummaryRow
            || playlistSummaryRow.TableRef == null
            || !viewModel.PlaylistWorkspace.CanBeginSummaryPropertyEdit(playlistSummaryRow, e.EditPropertyName))
        {
            e.Cancel = true;
        }
    }

    private void customTableView_CellEditBeginning(object sender, CustomTableCellEditBeginningEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_cell_edit_beginning"))
        {
            e.Cancel = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            e.Cancel = true;
            return;
        }
        e.Cancel = !mainChartCellEditTerminal.TryBegin(e.Row, e.EditPropertyName);
    }

    private void customTableView_CellEditStarted(object sender, CustomTableCellEditStartedEventArgs e)
    {
        mainChartCellEditTerminal.NotifyStarted(e.Row, e.EditPropertyName);
    }

    private async void customTableView_CellActionRequested(object sender, CustomTableCellActionRequestedEventArgs e)
    {
        bool isUrlDiff = string.Equals(e.Column?.Id, "Url2", StringComparison.Ordinal);
        bool isUrl = isUrlDiff || string.Equals(e.Column?.Id, "Url1", StringComparison.Ordinal);
        if (!isUrl)
        {
            return;
        }
        if (ShouldBlockStartupUiInteraction(isUrlDiff ? "custom_table_open_url_diff" : "custom_table_open_url"))
        {
            return;
        }
        if (base.DataContext is MainWindowViewModel)
        {
            try
            {
                await playlistWorkspaceTerminals.UrlAcquisition.RunSinglePlaylistUrlAsync(e.Row, isUrlDiff);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "customTableView_CellActionRequested");
            }
        }
    }

    private async void customTablePlaylistSummary_CellActionRequested(object sender, CustomTableCellActionRequestedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("custom_table_playlist_summary_cell_action"))
        {
            return;
        }
        if (e.Row is not PlaylistSummaryRow playlistSummaryRow)
        {
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                await viewModel.PlaylistWorkspace.HandlePlaylistSummaryCellActionAsync(
                    getSelectedPlaylistSummaryRows(playlistSummaryRow),
                    playlistSummaryRow,
                    e.Column?.Id);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "customTablePlaylistSummary_CellActionRequested");
            }
        }
    }

    private async void customTablePlaylistSummary_CellEditEnded(object sender, CustomTableCellEditEndedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        var playlistSummaryRow = e.Row as PlaylistSummaryRow;
        PlaylistSummaryPropertyEditCompletion completion;
        try
        {
            completion = await viewModel.PlaylistWorkspace.CompleteSummaryPropertyEditAsync(
                playlistSummaryRow,
                e.EditPropertyName,
                e.Text,
                e.Commit);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "customTablePlaylistSummary_CellEditEnded");
            return;
        }
        if (completion.RefreshRequired)
        {
            customTablePlaylistSummary?.RefreshDisplay();
        }
    }

    private void customTableView_CellEditEnded(object sender, CustomTableCellEditEndedEventArgs e)
    {
        mainChartCellEditTerminal.Complete(e.Row, e.EditPropertyName, e.Text, e.Commit, e.OriginalText);
    }

    private void RefreshCustomTableViewDisplayAsync()
    {
        base.Dispatcher.BeginInvoke((Action)delegate
        {
            RefreshCustomTableViewDisplay();
        }, DispatcherPriority.Background);
    }

    private void RefreshCustomTableViewDisplay()
    {
        if (IsShellClosingOrClosed() || customTableView == null)
        {
            return;
        }
        customTableView.RefreshDisplay();
    }
    private async void tableInitializeColumnSetting(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockStartupUiInteraction("column_setting_initialize"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is MainWindowViewModel)
            {
                e.Handled = true;
                await columnResetTerminal.ResetAsync(Window.GetWindow(this));
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableInitializeColumnSetting");
        }
    }

    private async void playlistSummaryInitializeColumnSetting(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockStartupUiInteraction("playlist_summary_column_setting_initialize"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is MainWindowViewModel mainWindowViewModel)
            {
                e.Handled = true;
                await mainWindowViewModel.PlaylistWorkspace.ResetPlaylistSummaryColumnsToDefaultAsync();
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryInitializeColumnSetting");
        }
    }

    public void scrollIntoView()
    {
        customTableView?.ScrollSelectedRowIntoView();
    }

    private void ClearMainGridSelection()
    {
        customTableView?.ClearSelection();
    }

    /// <summary>
    /// 現在 ViewModel で選択されている（再生中の）BMSファイルの情報を取得し、
    /// BMSPlayerコントロールのプレビュー画像やバナーを最新状態に更新します。
    /// </summary>
    private List<object> GetSelectedGridRowsSnapshot()
    {
        try
        {
            return customTableView?.GetSelectedRowsSnapshot().Where(row => row != null).ToList() ?? [];
        }
        catch
        {
            return [];
        }
    }

    private List<ChartOperationTarget> GetSelectedChartTargets(bool isPendingSection = false)
    {
        ChartOperationSourceScope sourceScope = isPendingSection
            ? ChartOperationSourceScope.PendingPackage
            : GetCurrentChartOperationSourceScope();
        return ResolveSelectedChartTargets(sourceScope, ChartOperationCapabilities.None);
    }

    private List<ChartOperationTarget> GetSelectedChartTargets(ChartOperationCapabilities capability, bool isPendingSection = false)
    {
        ChartOperationSourceScope sourceScope = isPendingSection
            ? ChartOperationSourceScope.PendingPackage
            : GetCurrentChartOperationSourceScope();
        return ResolveSelectedChartTargets(sourceScope, capability);
    }

    private List<ChartOperationTarget> GetSelectedChartTargets(
        ChartOperationSourceScope sourceScope,
        ChartOperationCapabilities capability = ChartOperationCapabilities.None)
    {
        return ResolveSelectedChartTargets(sourceScope, capability);
    }

    private List<ChartOperationTarget> ResolveSelectedChartTargets(ChartOperationSourceScope sourceScope, ChartOperationCapabilities capability)
    {
        return ChartOperationTargetSelectionResolver.Resolve(new ChartOperationTargetSelectionRequest(
            GetSelectedGridRowsSnapshot(),
            sourceScope,
            capability));
    }

    private ChartOperationSourceScope GetCurrentChartOperationSourceScope()
    {
        return GetCurrentMainChartOperationContext().SourceScope;
    }

    private MainViewOperationSection GetCurrentMainViewOperationSection()
    {
        return GetCurrentMainChartOperationContext().OperationSection;
    }

    private MainChartListOperationContext GetCurrentMainChartOperationContext()
    {
        return (base.DataContext as MainWindowViewModel)?.MainChartList.CurrentOperationContext
            ?? MainChartListOperationContext.Library;
    }

    private static bool IsPendingMainViewSection(MainViewOperationSection section)
    {
        return section == MainViewOperationSection.InstallPending;
    }

    private static bool IsInstalledMainViewSection(MainViewOperationSection section)
    {
        return section == MainViewOperationSection.InstallInstalled;
    }

    private static bool IsPlaylistMainViewSection(MainViewOperationSection section)
    {
        return section == MainViewOperationSection.Playlist;
    }

    private static bool IsFullScanMainViewSection(MainViewOperationSection section)
    {
        return section == MainViewOperationSection.FullScanCheck;
    }

    private static bool IsChartInfoParseErrorMainViewSection(MainViewOperationSection section)
    {
        return section == MainViewOperationSection.ChartInfoParseError;
    }


    private List<string> GetSelectedChartInfoParseFailureMd5s()
    {
        return [.. GetSelectedChartTargets()
            .Select(target => target.Chart?.Md5)
            .Where(md5 => !string.IsNullOrWhiteSpace(md5))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    internal static bool ShouldShowChartInfoParseFailureRemovalMenu(bool isChartInfoParseErrorSection, IEnumerable<string> selectedMd5s)
    {
        return isChartInfoParseErrorSection && (selectedMd5s ?? []).Any(md5 => !string.IsNullOrWhiteSpace(md5));
    }

    internal static bool ShouldShowResourceHealthContextMenu(bool isPlaylistContext, IEnumerable<ChartOperationTarget> selectedTargets)
    {
        return ChartContextMenuStateBuilder.ShouldShowResourceHealthContextMenu(isPlaylistContext, selectedTargets);
    }

    internal static bool ShouldUsePlaylistMissingContextMenu(object row, ChartOperationSourceScope sourceScope)
    {
        return TryResolveTableContextMenuPolicy(row, sourceScope, out bool usePlaylistMissingContextMenu)
            && usePlaylistMissingContextMenu;
    }

    internal static bool TryResolveTableContextMenuPolicy(object row, ChartOperationSourceScope sourceScope, out bool usePlaylistMissingContextMenu)
    {
        usePlaylistMissingContextMenu = false;
        if (row == null || row is PlayHistoryRow)
        {
            return false;
        }
        if (!GridRowResolver.TryGetChartOperationTarget(row, sourceScope, out ChartOperationTarget target))
        {
            return false;
        }
        usePlaylistMissingContextMenu = target.IsPlaylistMissing;
        return true;
    }

    private static ContextMenu GetOwningContextMenu(object source)
    {
        object current = source;
        while (current != null)
        {
            if (current is ContextMenu contextMenu)
            {
                return contextMenu;
            }
            if (current is MenuItem menuItem)
            {
                current = menuItem.Parent;
                continue;
            }
            if (current is FrameworkElement frameworkElement)
            {
                current = frameworkElement.Parent;
                continue;
            }
            break;
        }
        return null;
    }

    private bool TryGetContextMenuRow(object source, out ContextMenu contextMenu, out object row)
    {
        contextMenu = GetOwningContextMenu(source);
        row = null;
        if (contextMenu?.PlacementTarget is not FrameworkElement placementTarget)
        {
            return false;
        }
        if (contextMenu.Tag is CustomTableContextMenuContext customTableContext)
        {
            row = customTableContext.Row;
            return row != null;
        }
        row = placementTarget.DataContext;
        return row != null;
    }

    private bool TryGetContextMenuRow(object source, out object row)
    {
        return TryGetContextMenuRow(source, out _, out row);
    }

    private bool TryGetPlayHistoryContextMenuState(object row, out PlayHistoryContextMenuState state)
    {
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            return viewModel.PlayHistory.TryCreateContextMenuState(row, out state);
        }
        state = null;
        return false;
    }

    private bool TryCreatePlayHistoryDateSearchSnapshot(out PlayHistoryDateSearchTerm snapshot)
    {
        snapshot = null;
        return base.DataContext is MainWindowViewModel viewModel
            && viewModel.PlayHistory.TryCreateDateSearchSnapshot(
                customTableView?.GetSelectedRowsSnapshot(),
                out snapshot);
    }

    private static void ResetPlayHistoryDateSearchMenuItem(ContextMenu contextMenu)
    {
        if (contextMenu == null)
        {
            return;
        }

        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            if (item.Name == "playHistoryContextMenuItemAddDateRangeToSearch")
            {
                item.Visibility = Visibility.Collapsed;
                item.IsEnabled = false;
                break;
            }
        }
    }

    private sealed class ConfiguredExternalActionMenuTag
    {
        internal ConfiguredExternalActionMenuTag(ConfiguredExternalActionKind kind, string actionId)
        {
            Kind = kind;
            ActionId = actionId ?? string.Empty;
        }

        internal ConfiguredExternalActionKind Kind { get; }

        internal string ActionId { get; }
    }

    private static void RemoveGeneratedConfiguredActionItems(ContextMenu contextMenu)
    {
        for (int index = contextMenu.Items.Count - 1; index >= 0; index--)
        {
            if (contextMenu.Items[index] is MenuItem menuItem
                && (menuItem.Tag is ConfiguredExternalActionMenuTag
                    || menuItem.Name == "tableContextMenuItemOpenProgramActions"
                    || menuItem.Name == "playHistoryContextMenuItemOpenProgramActions"))
            {
                contextMenu.Items.RemoveAt(index);
            }
        }
    }

    private static int FindContextMenuItemIndex(ContextMenu contextMenu, string name)
    {
        for (int index = 0; index < contextMenu.Items.Count; index++)
        {
            if (contextMenu.Items[index] is FrameworkElement item
                && string.Equals(item.Name, name, StringComparison.Ordinal))
            {
                return index;
            }
        }
        return -1;
    }

    private static MenuItem CreateConfiguredExternalActionMenuItem(
        ConfiguredExternalActionKind kind,
        string actionId,
        string header,
        string name = null)
    {
        return new MenuItem
        {
            Name = name ?? string.Empty,
            Header = header ?? string.Empty,
            HeaderTemplate = LiteralMenuHeader.Template,
            Tag = new ConfiguredExternalActionMenuTag(kind, actionId)
        };
    }

    private void MaterializeConfiguredExternalActions(
        ContextMenu contextMenu,
        RightClickActionResolution resolution,
        bool includePrograms,
        string programAnchorName,
        string webAnchorName,
        string programParentName)
    {
        RemoveGeneratedConfiguredActionItems(contextMenu);
        resolution ??= new RightClickActionResolution([], []);
        int webIndex = FindContextMenuItemIndex(contextMenu, webAnchorName);
        if (webIndex < 0)
        {
            webIndex = 0;
        }
        foreach (ResolvedRightClickWebAction action in resolution.WebActions)
        {
            MenuItem menuItem = CreateConfiguredExternalActionMenuItem(
                ConfiguredExternalActionKind.Web,
                action.Id,
                action.Name,
                "configuredWebAction_" + SanitizeMenuName(action.Id));
            menuItem.Click += configuredExternalActionMenuItemClick;
            contextMenu.Items.Insert(webIndex++, menuItem);
        }

        if (!includePrograms || resolution.ProgramActions.Count == 0)
        {
            return;
        }

        int programIndex = FindContextMenuItemIndex(contextMenu, programAnchorName);
        if (programIndex < 0)
        {
            return;
        }
        MenuItem parent = new()
        {
            Name = programParentName,
            Header = BeMusicSeeker.Properties.Resources.RightClick_open_with_program,
            IsEnabled = true,
            Visibility = Visibility.Visible
        };
        foreach (ResolvedRightClickProgramAction action in resolution.ProgramActions)
        {
            MenuItem child = CreateConfiguredExternalActionMenuItem(
                ConfiguredExternalActionKind.Program,
                action.Id,
                action.Name,
                "configuredProgramAction_" + SanitizeMenuName(action.Id));
            child.Click += configuredExternalActionMenuItemClick;
            parent.Items.Add(child);
        }
        contextMenu.Items.Insert(programIndex + 1, parent);
    }

    private static string SanitizeMenuName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unnamed";
        }
        StringBuilder builder = new();
        foreach (char character in value)
        {
            builder.Append(char.IsLetterOrDigit(character) ? character : '_');
        }
        return builder.ToString();
    }

    private async void configuredExternalActionMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: ConfiguredExternalActionMenuTag tag }
            || !TryGetContextMenuRow(e.Source, out object row)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        // 生成した項目は、現在の行や設定が古くなっていても、このクリックの経路を所有します。
        // 失敗は端末が下で通知します。親へ伝わると旧来のハンドラーを呼びうるため、最初の await や例外より前に確定します。
        e.Handled = true;
        RightClickActionResolutionInput input = null;
        if (row is PlayHistoryRow)
        {
            viewModel.PlayHistory.TryCreateRightClickActionResolutionInput(
                row,
                LongPathFileSystem.FileExists,
                out input);
        }
        else if (GridRowResolver.TryGetChartOperationTarget(
                     row,
                     GetCurrentChartOperationSourceScope(),
                     out ChartOperationTarget target))
        {
            selectedChartContextMenuTerminals.SelectedChartExternalActions.TryCreateResolutionInput(
                target,
                out input);
        }
        if (input == null)
        {
            await ShowConfiguredExternalActionFailureAsync(
                ExternalConfiguredActionResult.Failure(
                    ExternalConfiguredActionFailureKind.ActionUnavailable,
                    BeMusicSeeker.Properties.Resources.RightClick_external_action_unavailable));
            return;
        }

        ExternalConfiguredActionResult result = selectedChartContextMenuTerminals
            .SelectedChartExternalActions
            .ExecuteConfiguredAction(input, tag.Kind, tag.ActionId);
        if (!result.Succeeded)
        {
            await ShowConfiguredExternalActionFailureAsync(result);
        }
    }

    internal static string GetConfiguredExternalActionFailureMessage(ExternalConfiguredActionResult result)
    {
        return result?.FailureKind switch
        {
            ExternalConfiguredActionFailureKind.InvalidSettings => BeMusicSeeker.Properties.Resources.RightClick_external_settings_invalid,
            ExternalConfiguredActionFailureKind.ActionUnavailable => BeMusicSeeker.Properties.Resources.RightClick_external_action_unavailable,
            ExternalConfiguredActionFailureKind.WebLaunchFailed => BeMusicSeeker.Properties.Resources.RightClick_external_web_launch_failed,
            ExternalConfiguredActionFailureKind.ProgramExecutableMissing => BeMusicSeeker.Properties.Resources.RightClick_external_program_executable_missing,
            ExternalConfiguredActionFailureKind.ProgramChartMissing => BeMusicSeeker.Properties.Resources.RightClick_external_program_chart_missing,
            ExternalConfiguredActionFailureKind.ProgramLaunchFailed => BeMusicSeeker.Properties.Resources.RightClick_external_program_launch_failed,
            _ => BeMusicSeeker.Properties.Resources.RightClick_external_action_unavailable
        };
    }

    private async Task ShowConfiguredExternalActionFailureAsync(ExternalConfiguredActionResult result)
    {
        string detail = string.IsNullOrWhiteSpace(result.Diagnostic)
            ? result.FailureKind.ToString()
            : result.Diagnostic;
        NLogWrapper.FileLogger?.Warn(
            result.Exception,
            "configured_external_action failure kind=" + result.FailureKind + " detail=" + detail);
        if (!IsLoaded)
        {
            return;
        }
        await ShowOptionalNotificationAsync(
            new UiMessageRequest(
                GetConfiguredExternalActionFailureMessage(result),
                BeMusicSeeker.Properties.Resources.Error,
                MessageBoxButton.OK,
                MessageBoxImage.Hand,
                MessageBoxResult.OK,
                owner: this),
            "configured_external_action failure notification");
    }

    private bool TryGetPlayHistoryContextMenuAction(
        object source,
        PlayHistoryContextMenuActionKind actionKind,
        out PlayHistoryContextMenuAction action)
    {
        if (TryGetContextMenuRow(source, out object row)
            && base.DataContext is MainWindowViewModel viewModel)
        {
            return viewModel.PlayHistory.TryCreateContextMenuAction(row, actionKind, out action);
        }
        action = null;
        return false;
    }

    private bool TryGetContextMenuChartTarget(object primarySource, object fallbackSource, out ChartOperationTarget target)
    {
        if (TryGetContextMenuRow(primarySource, out object row)
            && GridRowResolver.TryGetChartOperationTarget(row, GetCurrentChartOperationSourceScope(), out target))
        {
            return true;
        }
        if (!ReferenceEquals(primarySource, fallbackSource)
            && TryGetContextMenuRow(fallbackSource, out row)
            && GridRowResolver.TryGetChartOperationTarget(row, GetCurrentChartOperationSourceScope(), out target))
        {
            return true;
        }
        target = null;
        return false;
    }

    private bool TryGetTableContextMenuResource(object row, string logPrefix, out ContextMenu contextMenu, out bool usePlaylistMissingContextMenu)
    {
        contextMenu = null;
        usePlaylistMissingContextMenu = false;
        if (row == null)
        {
            return false;
        }
        string resourceKey;
        if (TryGetPlayHistoryContextMenuState(row, out _)
            || (row is PlayHistoryRow && TryCreatePlayHistoryDateSearchSnapshot(out _)))
        {
            resourceKey = "playHistoryContextMenu";
            usePlaylistMissingContextMenu = false;
        }
        else if (row is PlayHistoryRow)
        {
            ResetPlayHistoryDateSearchMenuItem(TryFindResource("playHistoryContextMenu") as ContextMenu);
            return false;
        }
        else if (!TryResolveTableContextMenuPolicy(row, GetCurrentChartOperationSourceScope(), out usePlaylistMissingContextMenu))
        {
            return false;
        }
        else
        {
            resourceKey = usePlaylistMissingContextMenu ? "tableContextMenuPlaylistMissing" : "tableContextMenu";
        }
        if (TryFindResource(resourceKey) is not ContextMenu foundContextMenu)
        {
            return false;
        }
        contextMenu = foundContextMenu;
        NLogWrapper.FileLogger?.Info(logPrefix + " rowType=" + row?.GetType().FullName + " missing=" + usePlaylistMissingContextMenu + " resourceKey=" + resourceKey);
        return true;
    }
    private void keywordSearchWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var clickedElement = e.OriginalSource as DependencyObject;
        KeywordSearchEditor.ClearKeyboardFocusIfOutside(clickedElement);
        PlaylistSummaryKeywordSearchEditor.ClearKeyboardFocusIfOutside(clickedElement);
        duplicateCandidateSearchEditor.ClearKeyboardFocusIfOutside(clickedElement);
        duplicateCandidateExcludeEditor.ClearKeyboardFocusIfOutside(clickedElement);
    }

    private void MainWindow_Deactivated(object sender, EventArgs e)
    {
        KeywordSearchEditor.CloseForWindowDeactivation();
        PlaylistSummaryKeywordSearchEditor.CloseForWindowDeactivation();
        duplicateCandidateSearchEditor.CloseForWindowDeactivation();
        duplicateCandidateExcludeEditor.CloseForWindowDeactivation();
    }

    private void keywordSearchClearMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        KeywordSearchEditor.ClearInput();
        e.Handled = true;
    }

    private void keywordSearchPlaylistSummaryClearMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PlaylistSummaryKeywordSearchEditor.ClearInput();
        e.Handled = true;
    }

    private static T FindNamedDescendant<T>(FrameworkElement root, string elementName) where T : class
    {
        if (root == null)
        {
            return null;
        }
        if (root.FindName(elementName) is T foundByName)
        {
            return foundByName;
        }
        int childrenCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childrenCount; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is FrameworkElement child)
            {
                T found = FindNamedDescendant<T>(child, elementName);
                if (found != null)
                {
                    return found;
                }
            }
        }
        return null;
    }

    private static T FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null)
        {
            return null;
        }
        int childrenCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childrenCount; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typedChild)
            {
                return typedChild;
            }
            T descendant = FindVisualDescendant<T>(child);
            if (descendant != null)
            {
                return descendant;
            }
        }
        return null;
    }

    private void playlistRootSelect(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("tree_playlist_root_select"))
        {
            return;
        }
        if (e.Source is TreeViewItem)
        {
            var viewModel = base.DataContext as MainWindowViewModel;
            viewModel.PlaylistWorkspace.RequestSummarySelection();
        }
    }

    /// <summary>
    /// メインツリーやプレイリストツリー上で左クリックが行われた際の処理をハンドリングします。
    /// Node（TreeViewItem）の選択状態を判定し、クリックされた要素に応じてViewModel側に
    /// イベント（曲一覧の再生成等）を透過処理します。
    /// </summary>
    private void treeViewLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TreeView treeViewControl)
        {
            return;
        }
        // スクロールバー、Expanderトグル、編集中の名前欄ではフォーカス移譲や更新を行わない
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(source) != null ||
            FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(source) != null ||
            FindAncestor<EditableTextBlock>(source) is { IsInEditMode: true })
        {
            return;
        }
        treeViewControl.Focus();
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }
        TreeViewItem treeViewItem = FindAncestor<TreeViewItem>(source);
        if (treeViewItem != null && ShouldBlockStartupUiInteraction("tree_left_click"))
        {
            // 抑止中の左クリックは選択自体を起こさず、見出しの表示と一覧の対象を食い違わせない。
            e.Handled = true;
            return;
        }
        if (treeViewItem == null || !treeViewItem.IsSelected)
        {
            return;
        }
        if (treeViewControl == treeViewPlaylist)
        {
            ForceRefreshPlaylistTreeSelection(treeViewItem);
        }
        else if (treeViewControl == treeView)
        {
            ForceRefreshMainTreeSelection(treeViewItem);
        }
    }

    private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T result)
            {
                return result;
            }
            current = GetParentObject(current);
        }
        return null;
    }

    /// <summary>
    /// VisualTree を子方向に探索し、最初に見つかった指定型の要素を返します。
    /// </summary>
    /// <typeparam name="T">検索対象の <see cref="DependencyObject"/> 型。</typeparam>
    /// <param name="parent">探索開始位置。</param>
    /// <returns>最初に見つかった要素。見つからない場合は <see langword="null"/>。</returns>
    private static T FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null)
        {
            return null;
        }
        int childCount;
        try
        {
            childCount = VisualTreeHelper.GetChildrenCount(parent);
        }
        catch
        {
            return null;
        }
        for (int childIndex = 0; childIndex < childCount; childIndex++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, childIndex);
            if (child is T result)
            {
                return result;
            }
            T descendant = FindDescendant<T>(child);
            if (descendant != null)
            {
                return descendant;
            }
        }
        return null;
    }

    private static DependencyObject GetParentObject(DependencyObject current)
    {
        if (current == null)
        {
            return null;
        }
        if (current is FrameworkContentElement frameworkContentElement)
        {
            return frameworkContentElement.Parent;
        }
        if (current is ContentElement)
        {
            return LogicalTreeHelper.GetParent(current);
        }
        try
        {
            return VisualTreeHelper.GetParent(current);
        }
        catch
        {
            return LogicalTreeHelper.GetParent(current);
        }
    }

    private static TreeViewItem GetSelectedTreeViewItem(ItemsControl parent)
    {
        if (parent == null)
        {
            return null;
        }
        for (int i = 0; i < parent.Items.Count; i++)
        {
            if (parent.ItemContainerGenerator.ContainerFromIndex(i) is not TreeViewItem treeViewItem)
            {
                continue;
            }
            if (treeViewItem.IsSelected)
            {
                return treeViewItem;
            }
            TreeViewItem selectedTreeViewItem = GetSelectedTreeViewItem(treeViewItem);
            if (selectedTreeViewItem != null)
            {
                return selectedTreeViewItem;
            }
        }
        return null;
    }

    /// <summary>
    /// UI仮想化などの影響で対象となる子要素(TreeViewItem)のコンテナが未生成の場合でも、
    /// ツリーの選択状態が無選択（LostFocus）で停止してしまわないように、最も近い兄弟ノードまたは
    /// ルートノードへ選択状態をフォールバック遷移させます。
    /// </summary>
    /// <param name="rootTreeViewItem">フォールバックの起点となる親（ルート）要素。</param>
    /// <param name="currentItem">現在選択されていたが削除等により遷移が必要なデータ項目。</param>
    /// <param name="logScope">ログ出力用のスコープ名。</param>
    private PackageCatalogSelectionPlan CaptureNextSiblingOrRoot(
        TreeViewItem rootTreeViewItem,
        object currentItem,
        string logScope)
    {
        if (rootTreeViewItem == null)
        {
            return PackageCatalogSelectionPlan.None;
        }
        var trackedPackage = currentItem as ChartPackage;
        int count = rootTreeViewItem.Items.Count;
        if (count == 0)
        {
            return PackageCatalogSelectionPlan.SelectRoot(rootTreeViewItem, trackedPackage);
        }
        int currentIndex = rootTreeViewItem.Items.IndexOf(currentItem);
        if (currentIndex == 0 && count == 1)
        {
            return PackageCatalogSelectionPlan.SelectRoot(rootTreeViewItem, trackedPackage);
        }
        if (currentIndex == -1)
        {
            NLogWrapper.FileLogger?.Info(logScope + " selection_fallback reason=current_not_found root=" + rootTreeViewItem.Header);
            return PackageCatalogSelectionPlan.SelectRoot(rootTreeViewItem, trackedPackage);
        }
        int targetIndex = ((count - 1 == currentIndex) ? (currentIndex - 1) : (currentIndex + 1));
        return PackageCatalogSelectionPlan.SelectTarget(
            rootTreeViewItem,
            rootTreeViewItem.Items[targetIndex],
            logScope,
            trackedPackage);
    }

    private void SelectNextSiblingOrRoot(TreeViewItem rootTreeViewItem, object currentItem, string logScope)
    {
        CaptureNextSiblingOrRoot(rootTreeViewItem, currentItem, logScope).Apply(this);
    }

    private sealed class PackageCatalogSelectionPlan
    {
        private readonly TreeViewItem rootTreeViewItem;
        private readonly object targetDataContext;
        private readonly string logScope;
        private readonly ChartPackage trackedPackage;
        private readonly string trackedPackagePath;

        private PackageCatalogSelectionPlan(
            TreeViewItem rootTreeViewItem,
            object targetDataContext,
            string logScope,
            ChartPackage trackedPackage)
        {
            this.rootTreeViewItem = rootTreeViewItem;
            this.targetDataContext = targetDataContext;
            this.logScope = logScope;
            this.trackedPackage = trackedPackage;
            // 導入で実体の path が移動先へ変わる場合と、再読込みで別の実体に置き換わる場合を区別するため、操作前の path を控える。
            trackedPackagePath = trackedPackage?.path;
        }

        internal static PackageCatalogSelectionPlan None { get; } = new(null, null, string.Empty, null);

        internal static PackageCatalogSelectionPlan SelectRoot(TreeViewItem rootTreeViewItem, ChartPackage trackedPackage)
        {
            return new PackageCatalogSelectionPlan(rootTreeViewItem, null, string.Empty, trackedPackage);
        }

        internal static PackageCatalogSelectionPlan SelectTarget(
            TreeViewItem rootTreeViewItem,
            object targetDataContext,
            string logScope,
            ChartPackage trackedPackage)
        {
            return new PackageCatalogSelectionPlan(rootTreeViewItem, targetDataContext, logScope, trackedPackage);
        }

        /// <summary>
        /// 操作前に選択していたパッケージが、操作後の区画に残っていないかを返します。
        /// 同じ実体か、再読込みで置き換わった同じ path の実体が残っていれば外れていないとみなします。
        /// 選択中のパッケージがない計画（区画のルートの選択など）は外れていないものとして扱います。
        /// </summary>
        internal bool HasTrackedPackageLeftSection()
        {
            if (rootTreeViewItem == null || trackedPackage == null)
            {
                return false;
            }
            foreach (object item in rootTreeViewItem.Items)
            {
                if (ReferenceEquals(item, trackedPackage))
                {
                    return false;
                }
                if (trackedPackagePath != null
                    && item is ChartPackage candidate
                    && string.Equals(candidate.path, trackedPackagePath, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 選択中のパッケージが区画から外れた場合だけ、前後の兄弟またはルートへ選択を移します。
        /// 外れなかった場合はツリー選択も一覧の選択も変えません。
        /// </summary>
        /// <param name="owner">選択を反映する画面。</param>
        /// <param name="onLeftSection">選択を移す前に、外れた場合だけ実行する処理。</param>
        /// <returns>選択を移した場合は <see langword="true"/>。</returns>
        internal bool ApplyWhenTrackedPackageLeft(MainWindow owner, Action onLeftSection = null)
        {
            if (!HasTrackedPackageLeftSection())
            {
                return false;
            }
            onLeftSection?.Invoke();
            Apply(owner);
            return true;
        }

        internal void Apply(MainWindow owner)
        {
            if (owner == null || rootTreeViewItem == null)
            {
                return;
            }
            if (targetDataContext == null
                || !owner.TrySelectChildTreeViewItemByDataContext(rootTreeViewItem, targetDataContext, logScope))
            {
                SelectTreeViewItemWithFocus(rootTreeViewItem);
            }
        }
    }

    private bool TrySelectChildTreeViewItemByDataContext(TreeViewItem rootTreeViewItem, object targetDataContext, string logScope)
    {
        TreeViewItem item = TryGetChildTreeViewItemByDataContext(rootTreeViewItem, targetDataContext, logScope);
        if (item == null) { return false; }
        SelectTreeViewItemWithFocus(item);
        return true;
    }

    private TreeViewItem TryGetChildTreeViewItemByDataContext(TreeViewItem rootTreeViewItem, object targetDataContext, string logScope)
    {
        if (rootTreeViewItem == null || targetDataContext == null)
        {
            return null;
        }
        var treeViewItem = rootTreeViewItem.ItemContainerGenerator
            .ContainerFromItem(targetDataContext) as TreeViewItem;
        if (treeViewItem == null)
        {
            rootTreeViewItem.UpdateLayout();
            treeViewItem = rootTreeViewItem.ItemContainerGenerator.ContainerFromItem(targetDataContext) as TreeViewItem;
        }
        if (treeViewItem == null)
        {
            int targetIndex = rootTreeViewItem.Items.IndexOf(targetDataContext);
            if (TryRealizeVirtualizedTreeItem(rootTreeViewItem, targetIndex))
            {
                treeViewItem = rootTreeViewItem.ItemContainerGenerator
                    .ContainerFromIndex(targetIndex) as TreeViewItem;
            }
        }
        treeViewItem ??= WPFUtil.FindVisualChildSearchedByDataContext<TreeViewItem>(rootTreeViewItem, targetDataContext);
        if (treeViewItem == null)
        {
            NLogWrapper.FileLogger?.Info(logScope + " selection_fallback reason=container_not_realized root=" + rootTreeViewItem.Header + " target=" + targetDataContext);
            return null;
        }
        return treeViewItem;
    }

    private static bool TryRealizeVirtualizedTreeItem(TreeViewItem rootTreeViewItem, int targetIndex)
    {
        if (rootTreeViewItem == null
            || targetIndex < 0
            || playlistTreeBringIndexIntoViewMethod == null)
        {
            return false;
        }
        VirtualizingStackPanel itemsHostPanel = TryGetTreeViewItemItemsHostPanel(rootTreeViewItem);
        if (itemsHostPanel == null)
        {
            return false;
        }
        try
        {
            playlistTreeBringIndexIntoViewMethod.Invoke(itemsHostPanel, [targetIndex]);
            rootTreeViewItem.UpdateLayout();
            return rootTreeViewItem.ItemContainerGenerator.ContainerFromIndex(targetIndex) is TreeViewItem;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentOutOfRangeException)
        {
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void SelectTreeViewItemWithFocus(TreeViewItem treeViewItem)
    {
        if (treeViewItem == null)
        {
            return;
        }
        treeViewItem.IsSelected = true;
        treeViewItem.Focus();
    }

    /// <summary>
    /// プレイリストツリー項目の <c>DataContext</c> を、
    /// <see cref="PlaylistFolderNode"/> として安全に扱えるか判定します。
    /// </summary>
    /// <param name="dataContext">判定対象の DataContext。</param>
    /// <param name="folderNode">変換に成功した場合のノード。</param>
    /// <returns><see cref="PlaylistFolderNode"/> として扱える場合は <c>true</c>。</returns>
    private static bool TryGetPlaylistFolderNode(object dataContext, out PlaylistFolderNode folderNode)
    {
        folderNode = dataContext as PlaylistFolderNode;
        return folderNode != null;
    }

    private void ForceRefreshPlaylistTreeSelection(TreeViewItem selectedItem)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || selectedItem == null)
        {
            return;
        }
        if (selectedItem == treeViewItemPlaylist)
        {
            viewModel.PlaylistWorkspace.RequestSummarySelection();
            return;
        }
        BMSTable bmsTable = null;
        IReadOnlyList<PlaylistFolderNode> folderNodes = null;
        PlaylistFolderNode selectedFolderNode = null;
        if (selectedItem.DataContext is BMSTable bMSTable2)
        {
            bmsTable = bMSTable2;
            folderNodes = selectedItem.ItemsSource as IReadOnlyList<PlaylistFolderNode>;
        }
        else
        {
            if (!TryGetPlaylistFolderNode(selectedItem.DataContext, out PlaylistFolderNode folderNode))
            {
                return;
            }
            selectedFolderNode = folderNode;
            TreeViewItem ancestor = FindAncestor<TreeViewItem>(VisualTreeHelper.GetParent(selectedItem));
            while (ancestor != null && ancestor.DataContext is not BMSTable)
            {
                ancestor = FindAncestor<TreeViewItem>(VisualTreeHelper.GetParent(ancestor));
            }
            bmsTable = ancestor?.DataContext as BMSTable;
            folderNodes = ancestor?.ItemsSource as IReadOnlyList<PlaylistFolderNode>;
        }
        if (bmsTable != null)
        {
            viewModel.PlaylistWorkspace.RequestDetailSelection(bmsTable, selectedFolderNode, folderNodes);
        }
    }

    private void ForceRefreshMainTreeSelection(TreeViewItem selectedItem)
    {
        if (selectedItem == null)
        {
            return;
        }

        // 下段ツリーはノード種別ごとの Selected ハンドラを再利用して更新する
        // (ライブラリ/インストール/メンテナンスを一律にカバーする)
        selectedItem.RaiseEvent(new RoutedEventArgs(TreeViewItem.SelectedEvent, selectedItem));
    }

    /// <summary>
    /// プレイリストツリー内の「フォルダ」上でキーボード操作が行われた際のイベントハンドラ。
    /// F2キー押下時に、該当フォルダの名称編集モード (EditableTextBlockの切り替え) を起動します。
    /// </summary>
    private void playlistTableFolderkeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && sender is TreeViewItem treeViewItem && treeViewItem.Template.FindName("PART_Header", treeViewItem) is ContentPresenter templatedParent && treeViewItem.HeaderTemplate.FindName("etbPlaylistTableFolder", templatedParent) is EditableTextBlock editableTextBlock)
        {
            CancelPendingPlaylistFolderRename();
            if (TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode folderNode) && !folderNode.IsEditable)
            {
                return;
            }
            editableTextBlock.IsInEditMode = true;
            e.Handled = true;
        }
    }

    /// <summary>選択済み見出しの再クリックから、一件だけの取消可能な遅延編集開始を所有します。</summary>
    /// <remarks>
    /// 要求は見出しの PreviewMouseDown で作ります。Preview と bubble のイベント引数は別の参照のため、開始クリックの終端は
    /// 引き継がれる入力属性と対象ツリー内の配送経路で照合します。要求の退役（現在参照の除去、DispatcherTimer の停止、
    /// Tick と監視の解除）は、編集開始より先に終えます。
    /// </remarks>
    private void playlistTableFolderClicked(object sender, MouseButtonEventArgs e)
    {
        if (!(e.ChangedButton == MouseButton.Left) || !(sender is EditableTextBlock { TemplatedParent: ContentPresenter contentPresenter } editableTextBlock))
        {
            return;
        }
        if (contentPresenter.TemplatedParent is not TreeViewItem ownerTreeViewItem || !ownerTreeViewItem.IsSelected
            || !editableTextBlock.IsEditable || editableTextBlock.IsInEditMode)
        {
            return;
        }
        if (TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode folderNode) && !folderNode.IsEditable)
        {
            return;
        }

        object originalEditableDataContext = editableTextBlock.DataContext;
        object originalHeaderDataContext = contentPresenter.DataContext;
        CancelPendingPlaylistFolderRename();
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        // Previewで購読してからbubbleのrouteを作らせ、開始click自身のfocusだけをその終端まで許します。
        // 時間やDispatcher配送順から「元のclick」を推測しません。
        MouseButtonEventArgs initialMouseDown = e;
        pendingPlaylistFolderRenameTimer = timer;
        pendingPlaylistFolderRenameCleanup = Cleanup;
        timer.Tick += Tick;
        AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(CancelForMouseDown), true);
        AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(CompleteInitialMouseDown), true);
        AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(CancelForKey), true);
        AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler(CancelForText), true);
        AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler(CancelForText), true);
        AddHandler(Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler(CancelForWheel), true);
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(CancelForFocus), true);
        AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(CancelForFocus), true);
        AddHandler(EditableTextBlock.EditModeChangedEvent, new RoutedEventHandler(CancelForEdit), true);
        editableTextBlock.DataContextChanged += CancelForContext;
        contentPresenter.DataContextChanged += CancelForContext;
        editableTextBlock.Unloaded += CancelForTarget;
        contentPresenter.Unloaded += CancelForTarget;
        ownerTreeViewItem.Unselected += CancelForTarget;
        Deactivated += CancelForWindow;
        timer.Start();

        void Tick(object timerSender, EventArgs args)
        {
            if (!ReferenceEquals(pendingPlaylistFolderRenameTimer, timer)) { return; }
            bool canBegin = ReferenceEquals(editableTextBlock.DataContext, originalEditableDataContext)
                && ReferenceEquals(contentPresenter.DataContext, originalHeaderDataContext)
                && ReferenceEquals(editableTextBlock.TemplatedParent, contentPresenter)
                && ReferenceEquals(contentPresenter.TemplatedParent, ownerTreeViewItem)
                && ReferenceEquals(Window.GetWindow(editableTextBlock), this)
                && editableTextBlock.IsLoaded && contentPresenter.IsLoaded && ownerTreeViewItem.IsSelected
                && editableTextBlock.IsEditable && !editableTextBlock.IsInEditMode
                && (!TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode currentFolder) || currentFolder.IsEditable);
            CancelThisRequest();
            if (canBegin) { editableTextBlock.IsInEditMode = true; }
        }

        void CancelThisRequest()
        {
            // 解除前に構築されたEventRouteから旧handlerが届いても、後発要求を退役させません。
            if (ReferenceEquals(pendingPlaylistFolderRenameTimer, timer)) { CancelPendingPlaylistFolderRename(); }
        }
        void CancelForMouseDown(object eventSender, MouseButtonEventArgs args) => CancelThisRequest();
        void CompleteInitialMouseDown(object eventSender, MouseButtonEventArgs args)
        {
            // WPFはPreviewから別のargsを作り、この入力属性を引き継いでMouseDownを配送します。
            // 後発Previewは既に要求を取り消すため、恒久的な入力IDや時刻の猶予判定は不要です。
            if (initialMouseDown != null
                && ReferenceEquals(args.MouseDevice, initialMouseDown.MouseDevice)
                && args.Timestamp == initialMouseDown.Timestamp && args.ChangedButton == initialMouseDown.ChangedButton
                && ReferenceEquals(args.StylusDevice, initialMouseDown.StylusDevice) && args.ClickCount == initialMouseDown.ClickCount
                && ReferenceEquals(FindAncestor<TreeViewItem>(args.OriginalSource as DependencyObject), ownerTreeViewItem))
            {
                initialMouseDown = null;
            }
        }
        void CancelForKey(object eventSender, KeyEventArgs args) => CancelThisRequest();
        void CancelForText(object eventSender, TextCompositionEventArgs args) => CancelThisRequest();
        void CancelForWheel(object eventSender, MouseWheelEventArgs args) => CancelThisRequest();
        void CancelForFocus(object eventSender, KeyboardFocusChangedEventArgs args)
        {
            if (initialMouseDown != null && args.NewFocus is DependencyObject destination
                && (ReferenceEquals(destination, ownerTreeViewItem) || ownerTreeViewItem.IsAncestorOf(destination))) { return; }
            CancelThisRequest();
        }
        void CancelForContext(object eventSender, DependencyPropertyChangedEventArgs args) => CancelThisRequest();
        void CancelForTarget(object eventSender, RoutedEventArgs args) => CancelThisRequest();
        void CancelForEdit(object eventSender, RoutedEventArgs args) => CancelThisRequest();
        void CancelForWindow(object eventSender, EventArgs args) => CancelThisRequest();
        void Cleanup()
        {
            timer.Stop();
            timer.Tick -= Tick;
            RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(CancelForMouseDown));
            RemoveHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler(CompleteInitialMouseDown));
            RemoveHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(CancelForKey));
            RemoveHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler(CancelForText));
            RemoveHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler(CancelForText));
            RemoveHandler(Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler(CancelForWheel));
            RemoveHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(CancelForFocus));
            RemoveHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(CancelForFocus));
            RemoveHandler(EditableTextBlock.EditModeChangedEvent, new RoutedEventHandler(CancelForEdit));
            editableTextBlock.DataContextChanged -= CancelForContext;
            contentPresenter.DataContextChanged -= CancelForContext;
            editableTextBlock.Unloaded -= CancelForTarget;
            contentPresenter.Unloaded -= CancelForTarget;
            ownerTreeViewItem.Unselected -= CancelForTarget;
            Deactivated -= CancelForWindow;
        }
    }

    /// <summary>未開始の改名要求を同期的に退役させ、タイマーとその要求だけの監視を解除します。</summary>
    private void CancelPendingPlaylistFolderRename()
    {
        pendingPlaylistFolderRenameTimer = null;
        Action cleanup = pendingPlaylistFolderRenameCleanup;
        pendingPlaylistFolderRenameCleanup = null;
        cleanup?.Invoke();
    }

    private async void playlistTableFolderNameChanged(object sender, RoutedEventArgs e)
    {
        CancelPendingPlaylistFolderRename();
        if (sender is not EditableTextBlock editableTextBlock
            || e is not EditableTextBlockEditModeChangedEventArgs { CommittedText: string nameAfter })
        {
            return;
        }
        if (!(editableTextBlock.TemplatedParent is ContentPresenter { TemplatedParent: TreeViewItem templatedParent }))
        {
            return;
        }
        DependencyObject parent = VisualTreeHelper.GetParent(templatedParent);
        while (parent is not TreeViewItem && parent is not TreeView && parent != null)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }
        if (parent == null || parent is TreeView)
        {
            return;
        }
        if ((parent as TreeViewItem).DataContext is not BMSTable bmsTable)
        {
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            if (!TryGetPlaylistFolderNode(templatedParent.DataContext, out PlaylistFolderNode folderNode) || !folderNode.IsEditable)
            {
                return;
            }
            try
            {
                await viewModel.PlaylistWorkspace
                    .RenameFolderAsync(bmsTable, folderNode, nameAfter);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "playlistTableFolderNameChanged");
            }
        }
    }

    private void playlistTableSelected(object sender, RoutedEventArgs e)
    {
        if (suppressPlaylistLampTreeSelection || replacingPlaylistFolderNodes)
        {
            e.Handled = true;
            return;
        }
        var treeViewItem3 = e.OriginalSource as TreeViewItem;
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not TreeViewItem treeViewItem)
        {
            return;
        }
        if (treeViewItem.DataContext is not BMSTable bmsTable)
        {
            return;
        }
        e.Handled = true;
        PlaylistFolderNode selectedFolderNode;
        if (e.Source is TreeViewItem treeViewItem2)
        {
            selectedFolderNode = null;
        }
        else
        {
            if (!TryGetPlaylistFolderNode(treeViewItem3.DataContext, out PlaylistFolderNode folderNode))
            {
                return;
            }
            selectedFolderNode = folderNode;
        }
        e.Handled = true;
        viewModel.PlaylistWorkspace.RequestDetailSelection(bmsTable, selectedFolderNode,
            treeViewItem.ItemsSource as IReadOnlyList<PlaylistFolderNode>);
    }

    /// <summary>
    /// 起動中の抑止では、フォーカス移動に伴う選択の変更を起こす選択移動キーを処理済みにします。
    /// 展開キー（加算・減算・乗算、展開・折りたたみに当たる左右）と名前編集中の入力は妨げません。
    /// </summary>
    private void treeViewPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && (FindAncestor<TextBoxBase>(source) != null || FindAncestor<EditableTextBlock>(source) is { IsInEditMode: true }))
        {
            return;
        }
        TreeViewItem focusedItem = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        bool movesSelection = e.Key switch
        {
            Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown => true,
            Key.Left => focusedItem == null || !focusedItem.IsExpanded,
            Key.Right => focusedItem == null || !focusedItem.HasItems || focusedItem.IsExpanded,
            _ => false,
        };
        if (movesSelection && ShouldBlockStartupUiInteraction("tree_selection_key"))
        {
            e.Handled = true;
        }
    }

    /// <summary>起動中の抑止では、先頭文字検索による選択の移動を起こす文字入力を処理済みにします。名前編集中の入力は妨げません。</summary>
    private void treeViewPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && (FindAncestor<TextBoxBase>(source) != null || FindAncestor<EditableTextBlock>(source) is { IsInEditMode: true }))
        {
            return;
        }
        if (ShouldBlockStartupUiInteraction("tree_text_search"))
        {
            e.Handled = true;
        }
    }

    private void treeViewItemOnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_right_click"))
        {
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is TextBlock reference)
        {
            DependencyObject parent = VisualTreeHelper.GetParent(reference);
            while (parent is not TreeViewItem && parent is not TreeView && parent != null)
            {
                parent = VisualTreeHelper.GetParent(parent);
            }
            if (parent != null && parent is TreeViewItem && ((TreeViewItem)parent).Focusable && !((TreeViewItem)parent).IsSelected)
            {
                ((TreeViewItem)parent).IsSelected = true;
            }
        }
    }

    private void mouseRightButtonDown(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_item_right_click"))
        {
            e.Handled = true;
            return;
        }
        if (sender is TreeViewItem treeViewItem)
        {
            treeViewItem.IsSelected = true;
        }
    }

    private void directoryFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_directory_folder_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel
            && e.Source is TreeViewItem treeViewItem)
        {
            regularLibraryTreeTerminal.NavigateTree(
                RegularChartFolderFilterKind.Directory,
                treeViewItem.Header.ToString());
            e.Handled = true;
        }
    }

    private void playHistoryPeriodSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_play_history_period_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel
            || sender is not TreeViewItem treeRoot
            || e.OriginalSource is not TreeViewItem treeViewItem)
        {
            return;
        }
        e.Handled = true;
        PlayHistoryPeriodRequest request;
        if (treeViewItem.DataContext is PlayHistoryPeriodTreeItem periodTreeItem)
        {
            request = periodTreeItem.Request;
        }
        else if (ReferenceEquals(treeRoot, treeViewItem))
        {
            request = PlayHistoryPeriodRequest.All();
        }
        else if (treeViewItem.Tag is string tag)
        {
            request = PlayHistoryPeriodRequest.FromTag(tag);
        }
        else
        {
            treeRoot.IsSelected = true;
            treeRoot.IsExpanded = true;
            return;
        }
        if (request == null)
        {
            return;
        }
        viewModel.PlayHistory.ActivatePeriod(
            request,
            viewModel.ChartFilters.KeywordFilter);
        treeRoot.IsExpanded = true;
    }


    private void rootFolderSelect(object sender, RoutedEventArgs e)
    {
        if (startupInitialSelectionInProgress)
        {
            return;
        }
        if (ShouldBlockStartupUiInteraction("tree_root_folder_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel
            && e.OriginalSource is TreeViewItem)
        {
            regularLibraryTreeTerminal.NavigateTree(filterKind: null, filterKey: null);
        }
    }

    private List<PlaylistSummaryRow> getSelectedPlaylistSummaryRows(PlaylistSummaryRow fallback = null)
    {
        List<PlaylistSummaryRow> list = [];
        if (customTablePlaylistSummary != null && customTablePlaylistSummary.IsVisible)
        {
            list = [.. customTablePlaylistSummary.GetSelectedRowsSnapshot().OfType<PlaylistSummaryRow>().Where(r => r != null)];
        }
        if ((list == null || list.Count == 0) && fallback != null)
        {
            list = [fallback];
        }
        return list ?? [];
    }

    private PlaylistSummaryRow resolvePlaylistSummaryRowFromSender(object sender)
    {
        if (TryGetContextMenuRow(sender, out object row) && row is PlaylistSummaryRow contextRow)
        {
            return contextRow;
        }
        if (sender is FrameworkElement { DataContext: PlaylistSummaryRow playlistSummaryRow })
        {
            return playlistSummaryRow;
        }
        return getSelectedPlaylistSummaryRows().FirstOrDefault();
    }

    /// <summary>
    /// プレイリストサマリー行のダブルクリック時に、対応するプレイリストを左ツリーで選択します。
    /// 既存のツリー選択イベントを再利用し、プレイリスト絞り込み表示への遷移も従来の選択経路に委ねます。
    /// </summary>
    /// <summary>
    /// プレイリストサマリー行に対応するプレイリストをプレイリストツリー上で選択します。
    /// 再読み込み後に <see cref="PlaylistSummaryRow.TableRef"/> が古い参照になっていても、既存の再選択補助ロジックで解決を試みます。
    /// </summary>
    /// <param name="playlistSummaryRow">選択元のプレイリストサマリー行。</param>
    /// <returns>プレイリストツリー項目の選択に成功した場合は <see langword="true"/>。</returns>
    private bool TrySelectPlaylistTreeItemFromSummary(PlaylistSummaryRow playlistSummaryRow)
    {
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return false;
        }
        BMSTable selectionTarget =
            viewModel.PlaylistWorkspace.ResolveActivePlaylistSummaryTable(playlistSummaryRow);
        string playlistName = selectionTarget?.name ?? playlistSummaryRow.Name ?? string.Empty;
        string playlistId = playlistSummaryRow.PlaylistId?.ToString() ?? string.Empty;
        if (selectionTarget == null)
        {
            NLogWrapper.FileLogger?.Info("playlist_summary_double_click_select success=false reason=target_not_found table=" + playlistName + " playlistId=" + playlistId);
            return false;
        }
        bool selected = TrySelectPlaylistTreeItem(selectionTarget, out bool usedVirtualizationFallback, out bool realizeByIndexAvailable);
        if (!selected)
        {
            NLogWrapper.FileLogger?.Info("playlist_summary_double_click_select success=false reason=container_not_realized table=" + playlistName + " playlistId=" + playlistId + " realize_by_index_available=" + realizeByIndexAvailable);
            return false;
        }
        NLogWrapper.FileLogger?.Info("playlist_summary_double_click_select success=true table=" + playlistName + " playlistId=" + playlistId + " usedVirtualizationFallback=" + usedVirtualizationFallback + " expanded=true");
        return true;
    }

    /// <summary>
    /// 指定されたプレイリストをプレイリストツリー上で展開・選択します。
    /// 仮想化で未生成のトップレベル項目については、インデックス指定での実体化を試みます。
    /// </summary>
    /// <param name="targetTable">選択対象のトップレベルプレイリスト。</param>
    /// <param name="usedVirtualizationFallback">仮想化回避の実体化経路を使用した場合は <see langword="true"/>。</param>
    /// <param name="realizeByIndexAvailable">インデックス指定での実体化 API が利用可能な場合は <see langword="true"/>。</param>
    /// <returns>プレイリストツリー上で選択できた場合は <see langword="true"/>。</returns>
    private bool TrySelectPlaylistTreeItem(BMSTable targetTable, out bool usedVirtualizationFallback, out bool realizeByIndexAvailable)
    {
        usedVirtualizationFallback = false;
        realizeByIndexAvailable = true;
        if (targetTable == null)
        {
            return false;
        }
        treeViewItemPlaylist.IsExpanded = true;
        treeViewPlaylist.UpdateLayout();
        treeViewItemPlaylist.UpdateLayout();
        TreeViewItem playlistTreeViewItem = TryGetPlaylistTreeViewItem(targetTable, out usedVirtualizationFallback, out realizeByIndexAvailable);
        if (playlistTreeViewItem == null)
        {
            return false;
        }
        playlistTreeViewItem.IsExpanded = true;
        playlistTreeViewItem.UpdateLayout();
        playlistTreeViewItem.BringIntoView();
        playlistTreeViewItem.IsSelected = true;
        playlistTreeViewItem.Focus();
        return true;
    }

    /// <summary>
    /// 指定されたトップレベルプレイリストに対応する <see cref="TreeViewItem"/> を取得します。
    /// </summary>
    /// <param name="targetTable">プレイリストツリー直下の <see cref="BMSTable"/>。</param>
    /// <param name="usedVirtualizationFallback">仮想化回避の実体化経路を使用した場合は <see langword="true"/>。</param>
    /// <param name="realizeByIndexAvailable">インデックス指定での実体化 API が利用可能な場合は <see langword="true"/>。</param>
    /// <returns>対応する <see cref="TreeViewItem"/>。取得できない場合は <see langword="null"/>。</returns>
    private TreeViewItem TryGetPlaylistTreeViewItem(BMSTable targetTable, out bool usedVirtualizationFallback, out bool realizeByIndexAvailable)
    {
        usedVirtualizationFallback = false;
        realizeByIndexAvailable = true;
        if (targetTable == null)
        {
            return null;
        }
        int playlistIndex = treeViewItemPlaylist.Items.IndexOf(targetTable);
        if (playlistIndex < 0)
        {
            return null;
        }
        return TryGetPlaylistTreeViewItemByIndex(playlistIndex, out usedVirtualizationFallback, out realizeByIndexAvailable);
    }

    /// <summary>
    /// 指定インデックスのトップレベルプレイリスト項目コンテナを取得します。
    /// 画面外で未生成の場合は、仮想化回避の実体化を試みます。
    /// </summary>
    /// <param name="playlistIndex">プレイリストルート直下のインデックス。</param>
    /// <param name="usedVirtualizationFallback">仮想化回避の実体化経路を使用した場合は <see langword="true"/>。</param>
    /// <param name="realizeByIndexAvailable">インデックス指定での実体化 API が利用可能な場合は <see langword="true"/>。</param>
    /// <returns>生成済みの <see cref="TreeViewItem"/>。取得できない場合は <see langword="null"/>。</returns>
    private TreeViewItem TryGetPlaylistTreeViewItemByIndex(int playlistIndex, out bool usedVirtualizationFallback, out bool realizeByIndexAvailable)
    {
        usedVirtualizationFallback = false;
        realizeByIndexAvailable = true;
        if (playlistIndex < 0)
        {
            return null;
        }
        if (treeViewItemPlaylist.ItemContainerGenerator.ContainerFromIndex(playlistIndex) is TreeViewItem playlistTreeViewItem)
        {
            return playlistTreeViewItem;
        }
        usedVirtualizationFallback = TryRealizeVirtualizedPlaylistItem(playlistIndex, out realizeByIndexAvailable);
        if (!usedVirtualizationFallback)
        {
            return null;
        }
        treeViewPlaylist.UpdateLayout();
        treeViewItemPlaylist.UpdateLayout();
        return treeViewItemPlaylist.ItemContainerGenerator.ContainerFromIndex(playlistIndex) as TreeViewItem;
    }

    /// <summary>
    /// 仮想化で未生成のトップレベルプレイリスト項目を、インデックス指定で可視領域へ移動して実体化させます。
    /// </summary>
    /// <param name="playlistIndex">実体化したいプレイリストルート直下のインデックス。</param>
    /// <param name="realizeByIndexAvailable">インデックス指定での実体化 API が利用可能な場合は <see langword="true"/>。</param>
    /// <returns>可視化要求を実行できた場合は <see langword="true"/>。</returns>
    private bool TryRealizeVirtualizedPlaylistItem(int playlistIndex, out bool realizeByIndexAvailable)
    {
        realizeByIndexAvailable = playlistTreeBringIndexIntoViewMethod != null;
        if (playlistIndex < 0)
        {
            return false;
        }
        VirtualizingStackPanel playlistItemsHostPanel = TryGetPlaylistItemsHostPanel();
        if (playlistItemsHostPanel == null)
        {
            NLogWrapper.FileLogger?.Info("playlist_tree_item_realize success=false reason=panel_not_found index=" + playlistIndex);
            return false;
        }
        if (playlistTreeBringIndexIntoViewMethod == null)
        {
            NLogWrapper.FileLogger?.Info("playlist_tree_item_realize success=false reason=bring_index_method_not_found index=" + playlistIndex);
            return false;
        }
        try
        {
            // NOTE:
            // TreeView の仮想化が有効だと、画面外のトップレベル項目は ContainerFromIndex で null のままになります。
            // 公開 API にはインデックス単位で実体化を促す手段がないため、WPF 内部の BringIndexIntoView を局所的に利用します。
            playlistTreeBringIndexIntoViewMethod.Invoke(playlistItemsHostPanel, [playlistIndex]);
            treeViewPlaylist.UpdateLayout();
            treeViewItemPlaylist.UpdateLayout();
            return true;
        }
        catch (Exception ex)
        {
            NLogWrapper.FileLogger?.Info("playlist_tree_item_realize success=false reason=invoke_failed index=" + playlistIndex + " exception=" + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// プレイリストルート配下の items host となる <see cref="VirtualizingStackPanel"/> を取得します。
    /// </summary>
    /// <returns>プレイリストのトップレベル項目を管理する <see cref="VirtualizingStackPanel"/>。取得できない場合は <see langword="null"/>。</returns>
    private VirtualizingStackPanel TryGetPlaylistItemsHostPanel()
    {
        treeViewItemPlaylist.ApplyTemplate();
        treeViewItemPlaylist.UpdateLayout();
        ItemsPresenter playlistItemsPresenter = FindDescendant<ItemsPresenter>(treeViewItemPlaylist);
        if (playlistItemsPresenter == null)
        {
            return null;
        }
        playlistItemsPresenter.ApplyTemplate();
        return FindDescendant<VirtualizingStackPanel>(playlistItemsPresenter);
    }

    private async void playlistSummaryLinkClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel
            || sender is not Button { DataContext: PlaylistSummaryRow playlistSummaryRow })
        {
            return;
        }
        try
        {
            await viewModel.PlaylistWorkspace.OpenPlaylistSummaryUriAsync(playlistSummaryRow.LinkUri);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryLinkClick");
        }
    }

    private async void playlistSummaryContextMenuResyncClick(object sender, RoutedEventArgs e)
    {
        PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
        if (playlistSummaryRow == null)
        {
            return;
        }
        List<PlaylistSummaryRow> selectedPlaylistSummaryRows = getSelectedPlaylistSummaryRows(playlistSummaryRow);
        if (base.DataContext is MainWindowViewModel viewModel && selectedPlaylistSummaryRows.Count > 0)
        {
            try
            {
                await viewModel.PlaylistWorkspace.ResyncPlaylistsAsync(selectedPlaylistSummaryRows);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuResyncClick");
            }
        }
    }

    private async void playlistSummaryContextMenuOpenPageClick(object sender, RoutedEventArgs e)
    {
        PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
        if (base.DataContext is MainWindowViewModel viewModel && playlistSummaryRow != null)
        {
            try
            {
                await viewModel.PlaylistWorkspace.OpenPlaylistSummaryUriAsync(playlistSummaryRow.LinkUri);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuOpenPageClick");
            }
        }
    }

    /// <summary>Opens a fresh local lamp viewer for the single summary row.</summary>
    private async void playlistSummaryContextMenuOpenLampViewerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (base.DataContext is not MainWindowViewModel
                || resolvePlaylistSummaryRowFromSender(sender) is not PlaylistSummaryRow row)
            {
                return;
            }
            e.Handled = true;
            await playlistLampViewerWindowManager.TryOpenAsync(row);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuOpenLampViewerClick");
        }
    }

    private async void currentPlaylistUnownedAcquisitionClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            e.Handled = true;
            await RunMainWindowPlaylistUnownedAcquisitionAsync(() => viewModel.PlaylistWorkspace
                .RunCurrentUnownedPlaylistAcquisitionAsync(ReferenceEquals(sender, playlistCollectUnownedButton)));
        }
    }

    private async void treePlaylistUnownedAcquisitionClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel
            && ResolvePlaylistTableFromMenuItem(sender) is BMSTable table)
        {
            e.Handled = true;
            await RunMainWindowPlaylistUnownedAcquisitionAsync(() => viewModel.PlaylistWorkspace
                .RunUnownedPlaylistAcquisitionAsync([table], sender is MenuItem { Name: "treePlaylistCollectUnowned" }));
        }
    }

    private async void summaryPlaylistUnownedAcquisitionClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel
            && GetOwningContextMenu(sender)?.Tag is PlaylistSummaryContextMenuContext context)
        {
            e.Handled = true;
            await RunMainWindowPlaylistUnownedAcquisitionAsync(() => viewModel.PlaylistWorkspace
                .RunUnownedPlaylistAcquisitionAsync(context.SelectedTables,
                    sender is MenuItem { Name: "summaryPlaylistCollectUnowned" }));
        }
    }

    private Task RunMainWindowPlaylistUnownedAcquisitionAsync(Func<Task> run)
        => RunMainWindowPlaylistAcquisitionAsync(run, nameof(RunMainWindowPlaylistUnownedAcquisitionAsync));

    private async Task RunMainWindowPlaylistAcquisitionAsync(Func<Task> run, string routeName)
    {
        Task operation = null;
        try
        {
            operation = run();
            await operation;
        }
        catch (OperationCanceledException) when (operation?.IsCanceled == true)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, routeName);
        }
    }

    private async void playlistSummaryContextMenuApplyCurrentOrderToBmtSortClick(object sender, RoutedEventArgs e)
    {
        List<PlaylistSummaryRow> visibleRows = GetVisiblePlaylistSummaryRowsSnapshot();
        if (visibleRows.Count == 0 || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            await viewModel.PlaylistWorkspace.ApplyCurrentVisibleBmtOrderAsync(visibleRows);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuApplyCurrentOrderToBmtSortClick");
        }
    }

    private async void playlistSummaryContextMenuMoveToBmtSortTopClick(object sender, RoutedEventArgs e)
    {
        PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
        List<PlaylistSummaryRow> selectedPlaylistSummaryRows = getSelectedPlaylistSummaryRows(playlistSummaryRow);
        if (selectedPlaylistSummaryRows.Count == 0 || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            await viewModel.PlaylistWorkspace.MoveSummaryRowsToBmtTopAsync(selectedPlaylistSummaryRows);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuMoveToBmtSortTopClick");
        }
    }

    private async void playlistSummaryContextMenuMoveToBmtSortBottomClick(object sender, RoutedEventArgs e)
    {
        PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
        List<PlaylistSummaryRow> selectedPlaylistSummaryRows = getSelectedPlaylistSummaryRows(playlistSummaryRow);
        if (selectedPlaylistSummaryRows.Count == 0 || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            await viewModel.PlaylistWorkspace.MoveSummaryRowsToBmtBottomAsync(selectedPlaylistSummaryRows);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuMoveToBmtSortBottomClick");
        }
    }

    private async void playlistSummaryContextMenuOpenBulkEditClick(object sender, RoutedEventArgs e)
    {
        try
        {
            PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
            List<PlaylistSummaryRow> selectedPlaylistSummaryRows = [.. getSelectedPlaylistSummaryRows(playlistSummaryRow)];
            if (selectedPlaylistSummaryRows.Count == 0)
            {
                return;
            }
            if (base.DataContext is MainWindowViewModel mainWindowViewModel)
            {
                PlaylistWorkspaceViewModel.PlaylistSummaryBulkEditDialogViewModel dialog =
                    mainWindowViewModel.PlaylistWorkspace.OpenSummaryBulkEditDialog(selectedPlaylistSummaryRows);
                if (dialog == null)
                {
                    return;
                }
                await ShowPlaylistSummaryBulkEditDialogAsync(dialog);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuOpenBulkEditClick");
        }
    }

    private async void playlistSummaryContextMenuOpenPropertyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
            if (playlistSummaryRow?.TableRef == null)
            {
                return;
            }
            if (base.DataContext is MainWindowViewModel mainWindowViewModel)
            {
                await OpenPlaylistPropertyDialogAsync(
                    mainWindowViewModel,
                    playlistSummaryRow.TableRef);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuOpenPropertyClick");
        }
    }

    /// <summary>通常メニューと同じ実プロパティ表示・保存・閉鎖の終端まで待ちます。</summary>
    internal async Task OpenPlaylistPropertyDialogAsync(
        MainWindowViewModel viewModel,
        BMSTable table)
    {
        PlaylistPropertyDialogViewModel dialog =
            await viewModel.PlaylistWorkspace.OpenPropertyDialogAsync(table);
        if (dialog == null)
        {
            return;
        }
        await ShowPlaylistPropertyDialogAsync(viewModel, dialog);
    }

    private async Task ShowPlaylistPropertyDialogAsync(
        MainWindowViewModel viewModel,
        PlaylistPropertyDialogViewModel dialog)
    {
        PlaylistPropertyDialog window = null;
        Visibility previousPlaybackOverlayVisibility = PlaybackOverlayVisibility;
        var cleanupCompletion = new TaskCompletionSource<object>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        playlistPropertyDialogCleanupTask = cleanupCompletion.Task;
        PlaybackOverlayVisibility = Visibility.Visible;
        try
        {
            UiWindowDialogResult<object> result = await playlistWorkspaceDialogService
                .ShowWindowAsync(new UiWindowDialogRequest<PlaylistPropertyDialog, object>(
                    () =>
                    {
                        window = new PlaylistPropertyDialog(dialog, playlistWorkspaceDialogService);
                        activePlaylistPropertyDialog = window;
                        return window;
                    },
                    _ => null,
                    this));
            ThrowIfWindowDialogFailed(result.Status, result.Error, "Playlist property window");
        }
        finally
        {
            Exception cleanupFailure = null;
            try
            {
                try
                {
                    if (window != null)
                    {
                        await window.WaitForOperationCompletionAsync();
                    }
                    if (window == null || (!window.HasTerminalOutcome && !window.IsOwnerShutdownClose))
                    {
                        await dialog.ResetPropertiesAsync();
                    }
                }
                finally
                {
                    try
                    {
                        if (window != null)
                        {
                            window.DataContext = null;
                        }
                    }
                    finally
                    {
                        try
                        {
                            dialog.Dispose();
                        }
                        finally
                        {
                            try
                            {
                                viewModel.PlaylistWorkspace.ClosePropertyDialog(dialog);
                            }
                            finally
                            {
                                if (ReferenceEquals(activePlaylistPropertyDialog, window))
                                {
                                    activePlaylistPropertyDialog = null;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
                throw;
            }
            finally
            {
                try
                {
                    RestorePlaylistDialogUiState(previousPlaybackOverlayVisibility, refreshFolderPath: true);
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    throw;
                }
                finally
                {
                    if (cleanupFailure != null)
                    {
                        cleanupCompletion.TrySetException(cleanupFailure);
                    }
                    else
                    {
                        cleanupCompletion.TrySetResult(null);
                    }
                    if (ReferenceEquals(playlistPropertyDialogCleanupTask, cleanupCompletion.Task))
                    {
                        playlistPropertyDialogCleanupTask = Task.CompletedTask;
                    }
                }
            }
        }
    }

    private async Task ShowPlaylistSummaryBulkEditDialogAsync(
        PlaylistWorkspaceViewModel.PlaylistSummaryBulkEditDialogViewModel dialog)
    {
        PlaylistSummaryBulkEditDialog window = null;
        Visibility previousPlaybackOverlayVisibility = PlaybackOverlayVisibility;
        var cleanupCompletion = new TaskCompletionSource<object>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        playlistSummaryBulkEditDialogCleanupTask = cleanupCompletion.Task;
        PlaybackOverlayVisibility = Visibility.Visible;
        try
        {
            UiWindowDialogResult<object> result = await playlistWorkspaceDialogService
                .ShowWindowAsync(new UiWindowDialogRequest<PlaylistSummaryBulkEditDialog, object>(
                    () =>
                    {
                        window = new PlaylistSummaryBulkEditDialog(dialog, playlistWorkspaceDialogService);
                        activePlaylistSummaryBulkEditDialog = window;
                        return window;
                    },
                    _ => null,
                    this));
            ThrowIfWindowDialogFailed(result.Status, result.Error, "Playlist summary bulk-edit window");
        }
        finally
        {
            Exception cleanupFailure = null;
            try
            {
                try
                {
                    if (window != null)
                    {
                        await window.WaitForApplyCompletionAsync();
                    }
                }
                finally
                {
                    try
                    {
                        if (window != null)
                        {
                            window.DataContext = null;
                        }
                    }
                    finally
                    {
                        try
                        {
                            dialog.OwnerWorkspace.CloseSummaryBulkEditDialog(dialog);
                        }
                        finally
                        {
                            if (ReferenceEquals(activePlaylistSummaryBulkEditDialog, window))
                            {
                                activePlaylistSummaryBulkEditDialog = null;
                            }
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
                throw;
            }
            finally
            {
                try
                {
                    RestorePlaylistDialogUiState(previousPlaybackOverlayVisibility, refreshFolderPath: false);
                }
                catch (Exception exception)
                {
                    cleanupFailure ??= exception;
                    throw;
                }
                finally
                {
                    if (cleanupFailure != null)
                    {
                        cleanupCompletion.TrySetException(cleanupFailure);
                    }
                    else
                    {
                        cleanupCompletion.TrySetResult(null);
                    }
                    if (ReferenceEquals(playlistSummaryBulkEditDialogCleanupTask, cleanupCompletion.Task))
                    {
                        playlistSummaryBulkEditDialogCleanupTask = Task.CompletedTask;
                    }
                }
            }
        }
    }

    private void RestorePlaylistDialogUiState(
        Visibility previousPlaybackOverlayVisibility,
        bool refreshFolderPath)
    {
        try
        {
            playbackPanelView.RestoreSelectedSurface();
        }
        finally
        {
            try
            {
                if (refreshFolderPath)
                {
                    BindingOperations.GetMultiBindingExpression(gridBMSPlayerControlsFolderPath, TextBlock.TextProperty)?.UpdateTarget();
                }
            }
            finally
            {
                PlaybackOverlayVisibility = previousPlaybackOverlayVisibility;
            }
        }
    }

    private async void playlistSummaryContextMenuRemoveClick(object sender, RoutedEventArgs e)
    {
        PlaylistSummaryRow playlistSummaryRow = resolvePlaylistSummaryRowFromSender(sender);
        if (playlistSummaryRow == null)
        {
            return;
        }
        List<PlaylistSummaryRow> selectedPlaylistSummaryRows = getSelectedPlaylistSummaryRows(playlistSummaryRow);
        if (selectedPlaylistSummaryRows.Count == 0)
        {
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                await viewModel.PlaylistWorkspace.PlaylistRemovalWorkflow
                    .RemoveSummaryRowsAsync(selectedPlaylistSummaryRows);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "playlistSummaryContextMenuRemoveClick");
            }
        }
    }

    private async void fullScanCheckFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_full_scan_check_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeRoot)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.FileMissingFilterSelected);
                treeRoot.IsExpanded = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "fullScanCheckFolderSelect");
            }
        }
    }

    private async void fullScanAllChartsFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_full_scan_all_charts_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeViewItem)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.FullScanAllChartsFilterSelected);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "fullScanAllChartsFolderSelect");
            }
        }
    }

    private async void fullScanCheckIgnoredFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_full_scan_ignored_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeViewItem)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.FileMissingIgnoredFilterSelected);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "fullScanCheckIgnoredFolderSelect");
            }
        }
    }

    private async void fullScanCheckWavMissingFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_full_scan_wav_missing_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeViewItem)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.WavMissingFilterSelected);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "fullScanCheckWavMissingFolderSelect");
            }
        }
    }

    private async void dupulicateFileCheckFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_duplicate_file_check_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not TreeViewItem treeRoot || e.OriginalSource is not TreeViewItem treeViewItem)
        {
            return;
        }
        e.Handled = true;
        if (treeRoot == treeViewItem)
        {
            try
            {
                Task<bool> navigation = maintenanceTreeTerminal.NavigateAsync(MainViewUpdateMode.DuplicateFilterSelected);
                RegularChartNavigationRequest selection = viewModel.RegularChartList.CaptureNavigation();
                await navigation;
                if (treeRoot.IsSelected && viewModel.RegularChartList.IsCurrentNavigation(selection)
                    && viewModel.MaintenanceTree.DuplicateChartGroups != null)
                { treeRoot.IsExpanded = true; }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "dupulicateFileCheckFolderSelect");
            }
            return;
        }
        object parameter;
        if (treeViewItem.DataContext is string)
        {
            parameter = treeViewItem.DataContext;
        }
        else if (treeViewItem.DataContext is DuplicateGroup)
        {
            parameter = treeViewItem.DataContext;
        }
        else if (treeViewItem.DataContext is DuplicateMergeCandidateListNode)
        {
            parameter = DuplicateViewContext.ForCandidateList();
        }
        else
        {
            return;
        }
        try
        {
            await maintenanceTreeTerminal
                .NavigateAsync(MainViewUpdateMode.DuplicateFilterSelected, parameter);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "dupulicateFileCheckFolderSelect");
        }
    }

    private int splitPlacementSelectionsInFlight;

    /// <summary>
    /// 分裂配置のルート・グループ・フォルダの選択です。探索と遷移の手順は <see cref="SplitPlacementSearchWorkflowOwner"/> が持ち、ここでは接続と、画面固有の選択の区別だけを行います。
    /// 選択中の子が結果の失効や入れ替えで除去されると、画面が親のルートを自動で選び直します。この選び直しは利用者の選択ではないため、探索もBusy案内も行いません。
    /// </summary>
    private async void splitPlacementCheckFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_split_placement_check_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not TreeViewItem treeRoot || e.OriginalSource is not TreeViewItem treeViewItem)
        {
            return;
        }
        e.Handled = true;
        object parameter;
        if (treeRoot == treeViewItem)
        {
            if (viewModel.MaintenanceTree.IsSynchronizingSplitPlacementTree)
            {
                await NavigateSplitPlacementRootAfterAutomaticSelectionAsync(viewModel);
                return;
            }
            parameter = null;
        }
        else if (treeViewItem.DataContext is string or DuplicateGroup)
        {
            parameter = treeViewItem.DataContext;
        }
        else if (treeViewItem.DataContext is DuplicateMergeCandidateListNode)
        {
            // 統合候補一覧のノードも、他の子と同じ入口（探索の要否の判断を含む）へ、専用の表を出す文脈で入る。
            parameter = DuplicateViewContext.ForCandidateList();
        }
        else
        {
            return;
        }
        await RunSplitPlacementSelectionAsync(viewModel, treeRoot, treeViewItem, parameter);
    }

    /// <summary>
    /// 選択の手順を呼び、探索中に子が入れ替わって選択がルートへ移った場合は、終端でルートの一覧へ合わせます（探索は行いません）。
    /// </summary>
    private async Task RunSplitPlacementSelectionAsync(MainWindowViewModel viewModel, TreeViewItem treeRoot, TreeViewItem selected, object parameter)
    {
        splitPlacementSelectionsInFlight++;
        try
        {
            await viewModel.SplitPlacementSearch.SelectAsync(parameter, this);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "splitPlacementCheckFolderSelect");
        }
        finally { splitPlacementSelectionsInFlight--; }
        try
        {
            if (treeRoot != selected && !selected.IsSelected && treeRoot.IsSelected)
            {
                await NavigateSplitPlacementRootAfterAutomaticSelectionAsync(viewModel);
            }
            if (treeRoot.IsSelected && viewModel.MaintenanceTree.SplitPlacementTreeChildren.Count > 0)
            {
                treeRoot.IsExpanded = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "splitPlacementCheckFolderSelect");
        }
    }

    /// <summary>
    /// 自動で選び直されたルートの一覧を、探索せずに表示します（結果がなければ空、有効な結果があればその全件）。
    /// 利用者の選択による探索がすでに進行中なら、その終端で合わせるため何もしません。
    /// </summary>
    private async Task NavigateSplitPlacementRootAfterAutomaticSelectionAsync(MainWindowViewModel viewModel)
    {
        if (splitPlacementSelectionsInFlight > 0) { return; }
        try
        {
            await viewModel.RegularChartList.NavigateMaintenanceAsync(MainViewUpdateMode.SplitPlacementFilterSelected, DuplicateViewContext.ForRoot());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "splitPlacementCheckFolderSelect");
        }
    }

    /// <summary>選択済みのルートのクリックです。有効な結果がなければ探索します（選択の変化を伴うクリックは選択のイベントが扱います）。</summary>
    private async void splitPlacementRootPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TreeViewItem treeRoot || !treeRoot.IsSelected
            || e.OriginalSource is not DependencyObject source || (source as TreeViewItem ?? WPFUtil.FindVisualParent<TreeViewItem>(source)) != treeRoot
            || WPFUtil.FindVisualParent<System.Windows.Controls.Primitives.ToggleButton>(source) != null
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        await ReselectSplitPlacementRootAsync(viewModel, treeRoot);
    }

    /// <summary>ルートでのEnterキーです。未選択なら選択し（選択のイベントが扱います）、選択済みで有効な結果がなければ探索します。</summary>
    private async void splitPlacementRootKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TreeViewItem treeRoot || !ReferenceEquals(e.OriginalSource, treeRoot)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        e.Handled = true;
        if (!treeRoot.IsSelected)
        {
            treeRoot.IsSelected = true;
            return;
        }
        await ReselectSplitPlacementRootAsync(viewModel, treeRoot);
    }

    private async Task ReselectSplitPlacementRootAsync(MainWindowViewModel viewModel, TreeViewItem treeRoot)
    {
        if (ShouldBlockStartupUiInteraction("tree_split_placement_check_select") || viewModel.SplitPlacementSearch.HasCurrentResult) { return; }
        await RunSplitPlacementSelectionAsync(viewModel, treeRoot, treeRoot, null);
    }

    private async void garbledCheckFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_garbled_check_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeRoot)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.GarbledFilterSelected);
                treeRoot.IsExpanded = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "garbledCheckFolderSelect");
            }
        }
    }

    private async void garbleFixedFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_garble_fixed_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is MainWindowViewModel viewModel && sender is TreeViewItem treeRoot)
        {
            e.Handled = true;
            try
            {
                await maintenanceTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.GarbleFixedFilterSelected);
                treeRoot.IsExpanded = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "garbleFixedFolderSelect");
            }
        }
    }

    private async void unregisteredToDBFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_unregistered_to_db_select"))
        {
            e.Handled = true;
            return;
        }
        var viewModel = base.DataContext as MainWindowViewModel;
        e.Handled = true;
        try
        {
            await maintenanceTreeTerminal
                .NavigateAsync(MainViewUpdateMode.UnregisteredFilterSelected);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "unregisteredToDBFolderSelect");
        }
    }

    private async void scoreViewerUnregisteredSelect(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("tree_score_viewer_unregistered_select")) { return; }
        try
        {
            await maintenanceTreeTerminal.NavigateAsync(MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, nameof(scoreViewerUnregisteredSelect));
        }
    }

    private void scoreViewerUnregisteredKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TreeViewItem { IsSelected: true } item)
        {
            e.Handled = true;
            ForceRefreshMainTreeSelection(item);
        }
    }

    private async void registerDisplayedScoreViewerChartsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("register_displayed_score_viewer_charts")
            || DataContext is not MainWindowViewModel viewModel) { return; }
        try
        {
            await viewModel.RegularChartList.RegisterDisplayedScoreViewerChartsAsync(customTableView.ItemsSource);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, nameof(registerDisplayedScoreViewerChartsClick));
        }
    }

    private async void zeronoteFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_zero_note_select"))
        {
            e.Handled = true;
            return;
        }
        var viewModel = base.DataContext as MainWindowViewModel;
        e.Handled = true;
        try
        {
            await maintenanceTreeTerminal
                .NavigateAsync(MainViewUpdateMode.ZeroNoteFilterSelected);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "zeronoteFolderSelect");
        }
    }

    private async void chartInfoParseErrorFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_chart_info_parse_error_select"))
        {
            e.Handled = true;
            return;
        }
        var viewModel = base.DataContext as MainWindowViewModel;
        e.Handled = true;
        try
        {
            await maintenanceTreeTerminal
                .NavigateAsync(MainViewUpdateMode.ChartInfoParseErrorFilterSelected);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "chartInfoParseErrorFolderSelect");
        }
    }

    private async void treeViewZeroNoteContextMenuItemRecheckClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                await zeroNoteRecheckTerminal
                    .RecheckAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "treeViewZeroNoteContextMenuItemRecheckClick");
            }
        }
    }

    private async void newlyInstalledFolderSelect(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("tree_newly_installed_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not TreeViewItem treeRoot || e.OriginalSource is not TreeViewItem treeViewItem)
        {
            return;
        }
        e.Handled = true;
        if (treeRoot == treeViewItem)
        {
            try
            {
                await installTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.NewlyInstalledFolderSelected);
                treeRoot.IsExpanded = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "newlyInstalledFolderSelect");
            }
            return;
        }
        if (treeViewItem.DataContext is ChartPackage package)
        {
            try
            {
                await installTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.NewlyInstalledFolderSelected, package);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "newlyInstalledFolderSelect");
            }
        }
    }

    private async void pendingInstallFolderSelect(object sender, RoutedEventArgs e)
    {
        if (startupInitialSelectionInProgress)
        {
            e.Handled = true;
            return;
        }
        if (ShouldBlockStartupUiInteraction("tree_pending_install_select"))
        {
            e.Handled = true;
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not TreeViewItem treeRoot || e.OriginalSource is not TreeViewItem treeViewItem)
        {
            return;
        }
        e.Handled = true;
        if (treeRoot == treeViewItem)
        {
            try
            {
                await installTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.PendingInstallFolderSelected);
                treeRoot.IsExpanded = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "pendingInstallFolderSelect");
            }
            return;
        }
        if (treeViewItem.DataContext is ChartPackage package)
        {
            try
            {
                await installTreeTerminal
                    .NavigateAsync(MainViewUpdateMode.PendingInstallFolderSelected, package);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "pendingInstallFolderSelect");
            }
        }
    }

    /// <summary>
    /// プレイリストツリーの「ルート（プレイリスト一覧）」に対するコンテキストメニューが開かれた際の処理。
    /// 現在の書き込みロック状態やバックグラウンド処理状況（IsWriteLockHeld等）に応じ、
    /// 新規作成項目の有効/無効 (IsEnabled) を動的に制御します。
    /// </summary>
    private void treeViewPlaylistRootContextMenuOpend(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu || base.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }
        foreach (MenuItem item in contextMenu.Items.OfType<MenuItem>())
        {
            if (item.Name == "treeViewPlaylistRootContextMenuItemCreateNewPlaylist")
            {
                item.IsEnabled = mainWindowViewModel.PlaylistWorkspace.CanCreatePlaylist;
            }
        }
    }

    private async void treeViewPlaylistRootContextMenuItemReloadClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not MenuItem)
        {
            return;
        }
        e.Handled = true;
        try
        {
            await playlistWorkspaceTerminals.TablesReload.ReloadAsync();
        }
        catch (LibraryDirectoryPreflightException)
        {
            // 管理主体が後片付け後に専用警告を表示済みです。
        }
        catch (OperationCanceledException) when (viewModel.ShellShutdownWorkflow.IsShutdownRequested)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistRootContextMenuItemReloadClick");
        }
    }

    /// <summary>
    /// プレイリストルートのコンテキストメニュー「新しいプレイリストを作成」がクリックされた際の処理。
    /// 非同期で空のBMSTable（プレイリスト）を生成し、直後にプロパティ変更ダイアログを表示させます。
    /// </summary>
    private async void treeViewPlaylistRootContextMenuItemCreateNewPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel || sender is not MenuItem)
        {
            return;
        }
        try { await CreatePlaylistWithPropertiesAsync(); }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistRootContextMenuItemCreateNewPlaylistClick");
        }
    }

    /// <summary>通常の新規作成操作を共有し、draftの準備から実画面の終端・workspaceの後片付けまで待ちます。</summary>
    internal async Task CreatePlaylistWithPropertiesAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        { throw new InvalidOperationException("Main window view model is unavailable."); }
        PlaylistPropertyDialogViewModel dialog = await viewModel.PlaylistWorkspace.CreatePlaylistPropertyDialogAsync();
        if (dialog != null) { await ShowPlaylistPropertyDialogAsync(viewModel, dialog); }
    }

    private async void PlaylistImportClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        try { await ShowPlaylistImportDialogAsync(); }
        catch (Exception exception) { await NotifyMainWindowOperationFailureAsync(exception, "Playlist import dialog"); }
    }

    private async Task ShowPlaylistImportDialogAsync()
    {
        if (activePlaylistImportDialog != null || IsShellClosingOrClosed()
            || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        PlaylistImportDialogViewModel session = viewModel.PlaylistWorkspace.CreatePlaylistImportDialogSession();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        playlistImportDialogCleanupTask = cleanup.Task;
        Visibility previousOverlay = PlaybackOverlayVisibility;
        PlaybackOverlayVisibility = Visibility.Visible;
        try
        {
            UiWindowDialogResult<object> result = await playlistWorkspaceDialogService.ShowWindowAsync(
                new UiWindowDialogRequest<PlaylistImportDialog, object>(
                    () => activePlaylistImportDialog = new PlaylistImportDialog(session, playlistWorkspaceDialogService),
                    _ => null, this));
            ThrowIfWindowDialogFailed(result.Status, result.Error, "Playlist import dialog");
        }
        finally
        {
            if (activePlaylistImportDialog != null)
            {
                activePlaylistImportDialog.DataContext = null;
            }

            activePlaylistImportDialog = null;
            session.Dispose();
            PlaybackOverlayVisibility = previousOverlay;
            cleanup.TrySetResult();
        }
    }

    /// <summary>
    /// プレイリスト（難易度表等の直下にある上位階層）のコンテキストメニューが開かれた際の処理。
    /// 現在の選択要素 (BMSTable) の属性（外部同期するか否か、URLの有無など）や
    /// アプリ状態に応じて、メニュー各項目の有効化状態 (IsEnabled) を切り替えます。
    /// </summary>
    private void treeViewPlaylistTableContextMenuOpend(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu || base.DataContext is not MainWindowViewModel mainWindowViewModel || !(contextMenu.PlacementTarget is TreeViewItem { DataContext: BMSTable dataContext }))
        {
            return;
        }
        PlaylistTableContextMenuAvailability availability =
            mainWindowViewModel.PlaylistWorkspace.CapturePlaylistTableContextMenuAvailability(dataContext);
        MenuItem menuItem = null;
        MenuItem lampViewerMenuItem = null;
        MenuItem menuItem3 = null;
        MenuItem menuItem4 = null;
        MenuItem menuItem5 = null;
        MenuItem menuItem6 = null;
        MenuItem menuItem7 = null;
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            switch (item.Name)
            {
                case "treeViewPlaylistTableContextMenuItemReload":
                    menuItem7 = item as MenuItem;
                    break;
                case "treeViewPlaylistTableContextMenuItemOpenPageURI":
                    menuItem = item as MenuItem;
                    break;
                case "treeViewPlaylistTableContextMenuItemOpenLampViewer":
                    lampViewerMenuItem = item as MenuItem;
                    break;
                case "treeViewPlaylistTableContextMenuItemOverwriteLevel":
                    menuItem3 = item as MenuItem;
                    break;
                case "treeViewPlaylistTableContextMenuItemCreateNewFolder":
                    menuItem4 = item as MenuItem;
                    break;
                case "treeViewPlaylistTableContextMenuItemRemoveTable":
                    menuItem5 = item as MenuItem;
                    break;
                case "treeViewPlaylistTableCcontextMenuItemOpenPropertyDialog":
                    menuItem6 = item as MenuItem;
                    break;
            }
        }
        menuItem7.IsEnabled = availability.CanReload;
        menuItem.IsEnabled = availability.CanOpenPage;
        if (lampViewerMenuItem != null)
        {
            // The shell test/composition path can expose a transient tree table before the
            // persistence owner is attached. Keep the local command inert for that state;
            // resolving the full typed open context is reserved for the click boundary.
            lampViewerMenuItem.IsEnabled = dataContext.playlist_id.HasValue
                && TryCapturePlaylistLampViewerOpenContext(
                    mainWindowViewModel.PlaylistWorkspace,
                    dataContext) != null;
        }
        menuItem4.IsEnabled = availability.CanCreateFolder;
        menuItem3.IsEnabled = availability.CanOverwriteLevel;
        menuItem5.IsEnabled = availability.CanRemoveTable;
        menuItem6.IsEnabled = availability.CanOpenProperty;
    }

    private static PlaylistLampViewerOpenContext TryCapturePlaylistLampViewerOpenContext(
        PlaylistWorkspaceViewModel workspace,
        BMSTable table)
    {
        if (workspace == null || table == null || !table.playlist_id.HasValue)
        {
            return null;
        }
        try
        {
            return workspace.CapturePlaylistLampViewerOpenContext(table);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static BMSTable ResolvePlaylistTableFromMenuItem(object sender)
    {
        if (sender is not MenuItem menuItem)
        {
            return null;
        }
        if (menuItem.DataContext is BMSTable table)
        {
            return table;
        }
        return (menuItem.Parent as ContextMenu)?.PlacementTarget is TreeViewItem treeViewItem
            ? treeViewItem.DataContext as BMSTable
            : null;
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「最新の情報に更新（リロード）」実行時の処理。
    /// 対象プレイリスト単体の同期更新を非同期で実行し、完了後に選択状態の復元を試みます。
    /// </summary>
    private async void treeViewPlaylistTableContextMenuItemReloadClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || !(sender is MenuItem { DataContext: BMSTable table }))
        {
            return;
        }
        BMSTable selectionTarget;
        try
        {
            selectionTarget = await viewModel.PlaylistWorkspace
                .ResyncPlaylistTableAsync(table);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemReloadClick");
            return;
        }
        RestorePlaylistTableSelectionAfterReload(viewModel, selectionTarget);
    }

    /// <summary>
    /// 表単体の再読込みの完了時に、選択が対象の表のまま、または置換で失われて他が選ばれていない場合だけ表を選び直します。
    /// 取得中に利用者が他の項目（プレイリスト側・ライブラリ側）を選んだ場合と、表の配下のフォルダの選択が残っている場合は動かしません。
    /// </summary>
    private void RestorePlaylistTableSelectionAfterReload(MainWindowViewModel viewModel, BMSTable selectionTarget)
    {
        if (selectionTarget == null)
        {
            // 受付の拒否（他の操作中・対象の失効）と、受理後に同じ正本が残っていない場合は、どちらも null で区別できない。
            NLogWrapper.FileLogger?.Info("playlist_selection_restore_single_reload skipped reason=rejected_or_target_missing");
            return;
        }
        if (!IsPlaylistTableSelectionReloadRestorable(viewModel, selectionTarget))
        {
            NLogWrapper.FileLogger?.Info("playlist_selection_restore_single_reload skipped reason=selection_changed table=" + selectionTarget.name);
            return;
        }
        bool restored = TrySelectPlaylistTreeItem(selectionTarget, out bool usedVirtualizationFallback, out bool realizeByIndexAvailable);
        if (!restored)
        {
            NLogWrapper.FileLogger?.Info("playlist_selection_restore_single_reload restored=false reason=container_not_realized table=" + selectionTarget.name + " realize_by_index_available=" + realizeByIndexAvailable);
            return;
        }
        NLogWrapper.FileLogger?.Info("playlist_selection_restore_single_reload restored=true table=" + selectionTarget.name + " expanded=true usedVirtualizationFallback=" + usedVirtualizationFallback);
    }

    /// <summary>
    /// 完了時の選択が対象の表のまま（同じ正本の解決結果を含む）か、どちらのツリーにも選択がない場合だけ真を返します。
    /// 二つのツリーは排他選択のため、一方に選択があれば他方は無選択です。
    /// </summary>
    private bool IsPlaylistTableSelectionReloadRestorable(MainWindowViewModel viewModel, BMSTable selectionTarget)
    {
        if (treeView.SelectedItem == null && treeViewPlaylist.SelectedItem == null)
        {
            return true;
        }
        return treeViewPlaylist.SelectedItem is BMSTable selectedTable
            && (ReferenceEquals(selectedTable, selectionTarget)
                || ReferenceEquals(viewModel.PlaylistWorkspace.ResolveActivePlaylistTable(selectedTable), selectionTarget));
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「配布ページを開く」実行時の処理。
    /// BMSTableに設定されたURL (Page_url または Header_url) を標準ブラウザ等で開きます。
    /// 内蔵表のページを開く操作は利用できません。
    /// </summary>
    private void treeViewPlaylistTableContextMenuItemOpenPageURIClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel mainWindowViewModel
            || sender is not MenuItem { DataContext: BMSTable dataContext })
        {
            return;
        }
        mainWindowViewModel.PlaylistWorkspace.OpenPlaylistTablePage(dataContext);
    }

    /// <summary>Opens a fresh local lamp viewer for the playlist-tree table.</summary>
    private async void treeViewPlaylistTableContextMenuItemOpenLampViewerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (base.DataContext is not MainWindowViewModel
                || ResolvePlaylistTableFromMenuItem(sender) is not BMSTable table)
            {
                return;
            }
            e.Handled = true;
            await playlistLampViewerWindowManager.TryOpenAsync(table);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemOpenLampViewerClick");
        }
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「フォルダを作成」実行時の処理。
    /// 選択中のプレイリスト配下に新しいサブフォルダ用BMSTable要素を非同期で追加します（自作プレイリスト用）。
    /// </summary>
    private async void treeViewPlaylistTableContextMenuItemCreateNewFolderClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not MenuItem menuItem)
        {
            return;
        }
        if (menuItem.DataContext is BMSTable bmsTable && !bmsTable.is_external_sync)
        {
            try
            {
                await viewModel.PlaylistWorkspace
                    .CreateFolderAsync(bmsTable);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemCreateNewFolderClick");
            }
        }
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「一覧をエキスポート (JSON)」実行時の処理。
    /// 保存用ファイルダイアログを開き、指定されたパスに header.json と data.json 形式で
    /// プレイリスト情報をファイル書き出し（出力）します。
    /// </summary>
    private async void treeViewPlaylistTableContextMenuItemExportTableClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not MenuItem menuItem)
        {
            return;
        }
        if (menuItem.DataContext is not BMSTable bmsTable)
        {
            return;
        }
        try
        {
            await viewModel.PlaylistWorkspace
                .ExportPlaylistTableAsync(bmsTable);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemExportTableClick");
        }
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「ローカルBMSの難易度をこの表で上書き」実行時の処理。
    /// ユーザー確認ダイアログ表示後、このプレイリストに登録されている各楽曲のレベル情報を用いて
    /// メインDB（ローカルの全BMS情報）の同等楽曲のレベル値を書き換えます。
    /// </summary>
    private async void treeViewPlaylistTableContextMenuItemOverwriteLevelClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel || sender is not MenuItem menuItem)
        {
            return;
        }
        if (menuItem.DataContext is not BMSTable bmsTable)
        {
            return;
        }
        e.Handled = true;
        try
        {
            await playlistWorkspaceTerminals.TableLevelOverwrite
                .OverwriteAsync(bmsTable);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemOverwriteLevelClick");
        }
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「この表を削除」実行時の処理。
    /// ユーザー確認を取った上で選択中のプレイリストをツリーから除外し、非同期でメイン側からも削除・破棄します。
    /// UI仮想化による選択ロストを防ぐためのフォールバック遷移も併せて行います。
    /// </summary>
    private async void treeViewPlaylistTableContextMenuItemRemoveTableClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel || sender is not MenuItem menuItem)
        {
            return;
        }
        if (menuItem.DataContext is not BMSTable bmsTable)
        {
            return;
        }
        e.Handled = true;
        try
        {
            await playlistWorkspaceTerminals.TableRemoval
                .RemoveTreeTableAsync(
                    bmsTable,
                    () => SelectNextSiblingOrRoot(
                        treeViewItemPlaylist,
                        bmsTable,
                        "treeViewPlaylistTableContextMenuItemRemoveTableClick"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableContextMenuItemRemoveTableClick");
        }
        finally
        {
            if (treeViewItemPlaylist.IsSelected && treeViewItemPlaylist.Items.Count == 0)
            {
                viewModel.PlaylistWorkspace.RequestDetailSelection(null);
            }
        }
    }

    /// <summary>
    /// テーブル階層コンテキストメニュー「プロパティ」実行時の処理。
    /// 選択中の難易度表（BMSTable）の詳細情報や同期URLなどを確認・編集できる専用ダイアログを開きます。
    /// </summary>
    private async void treeViewPlaylistTableCcontextMenuItemOpenPropertyDialogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (base.DataContext is MainWindowViewModel mainWindowViewModel
                && sender is MenuItem { DataContext: BMSTable table })
            {
                await OpenPlaylistPropertyDialogAsync(mainWindowViewModel, table);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableCcontextMenuItemOpenPropertyDialogClick");
        }
    }

    /// <summary>
    /// プレイリスト配下の「フォルダ（自作/自動生成）」のコンテキストメニューが開かれた際の処理。
    /// ツリーのVisualTreeを遡り、現在選択しているアイテムが外部同期中のものかを判別して、
    /// 「フォルダ名変更」や「削除」といった編集メニューの有効化状態を制御します。
    /// </summary>
    private void treeViewPlaylistTableFolderContextMenuOpend(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu
            || base.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }
        EditableTextBlock editableTextBlock = _getETBFromContextMenuClickEvent(sender);
        if (editableTextBlock == null)
        {
            return;
        }
        BMSTable bMSTable = _getUpperBMSTableForContextMenuClickEvent(sender);
        if (bMSTable == null)
        {
            return;
        }
        MenuItem menuItem = null;
        MenuItem menuItem2 = null;
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            string name = item.Name;
            if (!(name == "treeViewPlaylistTableFolderContextMenuItemDeleteFolder"))
            {
                if (name == "treeViewPlaylistTableFolderContextMenuItemChangeFolderName")
                {
                    menuItem2 = item as MenuItem;
                }
            }
            else
            {
                menuItem = item as MenuItem;
            }
        }
        if (!TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode folderNode))
        {
            return;
        }
        PlaylistFolderContextMenuAvailability availability =
            mainWindowViewModel.PlaylistWorkspace
                .CapturePlaylistFolderContextMenuAvailability(bMSTable, folderNode);
        menuItem.IsEnabled = availability.CanDelete;
        menuItem2.IsEnabled = availability.CanRename;
    }

    /// <summary>
    /// 右クリックやコンテキストメニュー操作の起点となった要素から、
    /// VisualTreeを親方向へ遡及して、所属する上位の <see cref="BMSTable"/>（プレイリスト大枠）を探索して返却します。
    /// </summary>
    /// <param name="sender">ContextMenu もしくは MenuItem。</param>
    /// <returns>該当する上位の <see cref="BMSTable"/> 要素。見つからない場合は null。</returns>
    private BMSTable _getUpperBMSTableForContextMenuClickEvent(object sender)
    {
        ContextMenu contextMenu = ((sender is MenuItem menuItem) ? (menuItem.Parent as ContextMenu) : (sender as ContextMenu));
        if (contextMenu == null)
        {
            return null;
        }
        if (contextMenu.PlacementTarget is not TreeViewItem reference)
        {
            return null;
        }
        DependencyObject parent = VisualTreeHelper.GetParent(reference);
        while ((parent is not TreeViewItem || (parent as TreeViewItem).DataContext is not BMSTable) && parent != null)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }
        if (parent == null)
        {
            return null;
        }
        return (parent as TreeViewItem).DataContext as BMSTable;
    }

    /// <summary>
    /// 右クリックやコンテキストメニュー操作の起点となったTreeViewItem内から、
    /// VisualTreeを子方向へ探索し、フォルダ名編集などに用いられる <see cref="EditableTextBlock"/> を取得します。
    /// </summary>
    /// <param name="sender">ContextMenu もしくは MenuItem。</param>
    /// <returns>該当する <see cref="EditableTextBlock"/> コンポーネント。存在しない場合は null。</returns>
    private EditableTextBlock _getETBFromContextMenuClickEvent(object sender)
    {
        ContextMenu contextMenu = ((sender is MenuItem menuItem) ? (menuItem.Parent as ContextMenu) : (sender as ContextMenu));
        if (contextMenu == null)
        {
            return null;
        }
        if (contextMenu.PlacementTarget is not TreeViewItem treeViewItem)
        {
            return null;
        }
        return _findTypeFromVisualChildren<EditableTextBlock>([treeViewItem]);
    }

    private static Type _findTypeFromVisualChildren<Type>(IEnumerable<DependencyObject> _objs) where Type : class
    {
        IEnumerable<DependencyObject> enumerable = _objs.SelectMany(obj => _getVisualChildren(obj));
        if (enumerable.Count() == 0)
        {
            return null;
        }
        DependencyObject dependencyObject = enumerable.FirstOrDefault(c => c is Type);
        if (dependencyObject == null)
        {
            return _findTypeFromVisualChildren<Type>(enumerable);
        }
        return dependencyObject as Type;
    }

    private static IEnumerable<DependencyObject> _getVisualChildren(DependencyObject obj)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            yield return VisualTreeHelper.GetChild(obj, i);
        }
    }

    /// <summary>
    /// プレイリストフォルダ階層コンテキストメニュー「フォルダを削除」実行時の処理。
    /// 指定されたカスタムフォルダ名を持つ仮想要素を、所属するプレイリスト (BMSTable) 内から抹消します。
    /// </summary>
    private async void treeViewPlaylistTableFolderContextMenuItemDeleteFolderClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        EditableTextBlock editableTextBlock = _getETBFromContextMenuClickEvent(sender);
        if (editableTextBlock == null || !TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode folderNode))
        {
            return;
        }
        BMSTable bmsTable = _getUpperBMSTableForContextMenuClickEvent(sender);
        if (bmsTable == null)
        {
            return;
        }
        try
        {
            var input = ScenarioUiOperationInput.Capture(viewModel, "playlist-folder-delete", [], bmsTable, folderNode);
            Task operation = viewModel.PlaylistWorkspace.PlaylistRemovalWorkflow.RemoveFolderAsync(bmsTable, folderNode);
            viewModel.PublishScenarioOperation(input, operation);
            await operation;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewPlaylistTableFolderContextMenuItemDeleteFolderClick");
        }
    }

    /// <summary>
    /// プレイリストフォルダ階層コンテキストメニュー「フォルダ名を変更」実行時の処理。
    /// 該当のTreeViewItem内に存在する EditableTextBlock の編集モードをアクティブ (IsInEditMode = true) にします。
    /// </summary>
    private void treeViewPlaylistTableFolderContextMenuItemChangeFolderNameClick(object sender, RoutedEventArgs e)
    {
        CancelPendingPlaylistFolderRename();
        EditableTextBlock editableTextBlock = _getETBFromContextMenuClickEvent(sender);
        if (editableTextBlock != null && (!TryGetPlaylistFolderNode(editableTextBlock.DataContext, out PlaylistFolderNode folderNode) || folderNode.IsEditable))
        {
            editableTextBlock.IsInEditMode = true;
        }
    }

    /// <summary>
    /// メインツリー（ライブラリ/フォルダ等）コンテキストメニュー「エクスプローラで開く」実行時の処理。
    /// Explorer.exe を介して、選択中のローカルファイルシステム上の絶対パスを開きます。
    /// </summary>
    private void treeViewLibraryFolderContextMenuItemOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel
            || !(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem placementTarget } }))
        {
            return;
        }
        string text = placementTarget.Header.ToString();
        viewModel.LibraryFolderTree.OpenFolderInExplorer(text);
    }

    private async void treeViewLibraryFolderContextMenuItemReloadClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel && sender is MenuItem)
        {
            try
            {
                await libraryReloadMenuTerminal.ReloadFileDiffAsync();
            }
            catch (LibraryDirectoryPreflightException)
            {
                // 管理主体が後片付け後に専用警告を表示済みです。
            }
            catch (OperationCanceledException) when (viewModel.ShellShutdownWorkflow.IsShutdownRequested)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "treeViewLibraryFolderContextMenuItemReloadClick");
            }
        }
    }

    private async void treeViewLibraryFolderContextMenuItemReinitializeClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is MainWindowViewModel viewModel && sender is MenuItem)
        {
            try
            {
                await libraryReloadMenuTerminal.ReinitializeLibraryAsync();
            }
            catch (LibraryDirectoryPreflightException)
            {
                // 管理主体が後片付け後に専用警告を表示済みです。
            }
            catch (OperationCanceledException) when (viewModel.ShellShutdownWorkflow.IsShutdownRequested)
            {
            }
            catch (Exception exception)
            {
                await NotifyMainWindowOperationFailureAsync(exception, "treeViewLibraryFolderContextMenuItemReinitializeClick");
            }
        }
    }

    /// <summary>
    /// 選択した検索フォルダ配下の一括自動リネーム要求を機能担当へ渡します。
    /// 競合時は要求を開始せず、確認・対象検査・実処理の受付と寿命は自動リネーム担当に委ねます。
    /// </summary>
    private async void treeViewLibraryFolderContextMenuItemAutoRenameAllFoldersClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_library_auto_rename_all"))
            {
                e.Handled = true;
                return;
            }
            if (!(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem placementTarget } }))
            {
                return;
            }
            string path = placementTarget.Header.ToString();
            e.Handled = true;
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                await folderAutoRenameTerminal
                    .StartAllAsync(path);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewLibraryFolderContextMenuItemAutoRenameAllFoldersClick");
        }
    }

    private async void treeViewInstalledContextMenuClearAllClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_installed_clear_all"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            await ObservePackageCatalogMutationAsync(
                packageCatalogTerminal.ClearAllAsync(PackageCatalogSection.Installed),
                "treeViewInstalledContextMenuClearAllClick");
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstalledContextMenuClearAllClick");
        }
    }

    private async void treeViewInstallPendingContextMenuClearAllClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_pending_clear_all"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            await ObservePackageCatalogMutationAsync(
                packageCatalogTerminal.ClearAllAsync(PackageCatalogSection.Pending),
                "treeViewInstallPendingContextMenuClearAllClick");
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPendingContextMenuClearAllClick");
        }
    }

    private async Task<PackageCatalogMutationResult> ObservePackageCatalogMutationAsync(
        Task<PackageCatalogMutationResult> operation,
        string routeName,
        bool reportFailure = true)
    {
        PackageCatalogMutationResult result = await operation;
        if (reportFailure && result.Failure != null)
        {
            await NotifyMainWindowOperationFailureAsync(result.Failure, routeName);
        }
        return result;
    }

    private async Task ApplyPackageCatalogMutationViewAsync(
        MainWindowViewModel viewModel,
        PackageCatalogMutationResult result,
        PackageCatalogSelectionPlan selectionPlan,
        TreeViewItem sectionRoot,
        PackageCatalogSection section,
        MainViewUpdateMode emptySectionMode,
        string routeName,
        Action onLeftSection = null)
    {
        if (result == null)
        {
            return;
        }
        try
        {
            if (result.ShouldApplyView)
            {
                bool sectionRootWasSelected = sectionRoot?.IsSelected == true;
                selectionPlan?.ApplyWhenTrackedPackageLeft(this, onLeftSection);
                if (result.EmptySection == section
                    && sectionRootWasSelected
                    && sectionRoot?.IsSelected == true
                    && sectionRoot.Items.Count == 0)
                {
                    await viewModel.RegularChartList.NavigateInstallAsync(emptySectionMode);
                }
            }
        }
        catch (Exception viewFailure)
        {
            if (result.Failure != null) { throw new AggregateException(result.Failure, viewFailure); }
            throw;
        }
        if (result.Failure != null)
        {
            await NotifyMainWindowOperationFailureAsync(result.Failure, routeName);
        }
    }

    private async void treeViewInstallPendingContextMenuDeleteInstalledOnlyPackagesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_pending_delete_installed_only"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            await pendingBulkMaintenanceTerminal
                .DeleteInstalledOnlySourcesAsync();
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPendingContextMenuDeleteInstalledOnlyPackagesClick");
        }
    }

    private async void treeViewInstallPendingContextMenuRenameZeroNoteToInvalidExtClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_pending_rename_zero_note"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            await pendingBulkMaintenanceTerminal
                .RenameZeroNoteChartsAsync();
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPendingContextMenuRenameZeroNoteToInvalidExtClick");
        }
    }

    private async void treeViewInstallPendingContextMenuOverwriteInstalledOnlyPackagesResourcesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_pending_overwrite_installed_only_resources"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            await pendingBulkMaintenanceTerminal
                .OverwriteInstalledOnlyResourcesAsync();
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPendingContextMenuOverwriteInstalledOnlyPackagesResourcesClick");
        }
    }

    private void treeViewInstallPackageContextMenuOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (!(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem { DataContext: ChartPackage dataContext } } })
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        viewModel.PendingPackages.OpenPackageSourceInExplorer(dataContext);
    }

    /// <summary>
    /// インストール関連ツリーのコンテキストメニュー「このフォルダの履歴を消去」実行時の処理。
    /// 「インストール保留中」などのリストから対象のパッケージ (ChartPackage) を一つ取り除きます。
    /// </summary>
    private async void treeViewInstallPackageContextMenuClearFolderClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockChartPackageMutationInteraction("tree_package_clear_folder"))
        {
            e.Handled = true;
            return;
        }
        if (!(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem placementTarget } }))
        {
            return;
        }
        if (placementTarget.DataContext is not ChartPackage pkg)
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            PackageCatalogSelectionPlan selectionPlan = CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                pkg,
                "treeViewInstallPackageContextMenuClearFolderClick");
            PackageCatalogMutationResult result = await ObservePackageCatalogMutationAsync(
                packageCatalogTerminal.RemovePackageAsync(
                    PackageCatalogSection.Pending,
                    pkg),
                "treeViewInstallPackageContextMenuClearFolderClick", reportFailure: false);
            await ApplyPackageCatalogMutationViewAsync(
                viewModel,
                result,
                selectionPlan,
                treeViewItemInstallPending,
                PackageCatalogSection.Pending,
                MainViewUpdateMode.PendingInstallFolderSelected,
                "treeViewInstallPackageContextMenuClearFolderClick");
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuClearFolderClick");
        }
    }

    private async void treeViewInstalledFolderContextMenuClearFolderClick(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockChartPackageMutationInteraction("tree_installed_clear_folder"))
        {
            e.Handled = true;
            return;
        }
        if (!(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem placementTarget } }))
        {
            return;
        }
        if (placementTarget.DataContext is not ChartPackage pkg)
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            PackageCatalogSelectionPlan selectionPlan = CaptureNextSiblingOrRoot(
                newlyInstalledTreeViewItem,
                pkg,
                "treeViewInstalledFolderContextMenuClearFolderClick");
            PackageCatalogMutationResult result = await ObservePackageCatalogMutationAsync(
                packageCatalogTerminal.RemovePackageAsync(
                    PackageCatalogSection.Installed,
                    pkg),
                "treeViewInstalledFolderContextMenuClearFolderClick", reportFailure: false);
            await ApplyPackageCatalogMutationViewAsync(
                viewModel,
                result,
                selectionPlan,
                newlyInstalledTreeViewItem,
                PackageCatalogSection.Installed,
                MainViewUpdateMode.NewlyInstalledFolderSelected,
                "treeViewInstalledFolderContextMenuClearFolderClick");
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstalledFolderContextMenuClearFolderClick");
        }
    }

    private async void treeViewInstallPackageContextMenuRemoveInstallDestinationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_package_remove_install_destination"))
            {
                e.Handled = true;
                return;
            }
            if (e.Source is not MenuItem menuItem || !((menuItem.Parent as MenuItem).Parent is ContextMenu { PlacementTarget: TreeViewItem placementTarget }))
            {
                return;
            }
            if (placementTarget.DataContext is not ChartPackage pkg)
            {
                return;
            }
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                e.Handled = true;
                await pendingInstallEstimationTerminal
                    .ClearPackagesAsync([pkg]);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuRemoveInstallDestinationClick");
        }
    }

    private async void treeViewInstallPackageContextMenuForceInstallClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_package_force_install"))
            {
                e.Handled = true;
                return;
            }
            if (e.Source is not MenuItem menuItem || !((menuItem.Parent as MenuItem).Parent is ContextMenu { PlacementTarget: TreeViewItem placementTarget }))
            {
                return;
            }
            if (placementTarget.DataContext is not ChartPackage pkg)
            {
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            PackageCatalogSelectionPlan selectionPlan = CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                pkg,
                "treeViewInstallPackageContextMenuForceInstallClick");
            PendingPackageMutationResult result = await pendingInstallationTerminal.ForceInstallPackagesAsync([pkg]);
            await pendingPackageMutationViewTerminal.ApplyAsync(
                result,
                PackageCatalogSection.Pending,
                MainViewUpdateMode.PendingInstallFolderSelected,
                "treeViewInstallPackageContextMenuForceInstallClick",
                () => selectionPlan.ApplyWhenTrackedPackageLeft(this));
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuForceInstallClick");
        }
    }

    private async void treeViewInstallPackageContextMenuManualInstallClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_package_manual_install"))
            {
                e.Handled = true;
                return;
            }
            if (e.Source is not MenuItem menuItem || !((menuItem.Parent as MenuItem).Parent is ContextMenu { PlacementTarget: TreeViewItem placementTarget }))
            {
                return;
            }
            if (placementTarget.DataContext is not ChartPackage pkg)
            {
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            PackageCatalogSelectionPlan selectionPlan = CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                pkg,
                "treeViewInstallPackageContextMenuManualInstallClick");
            PendingPackageMutationResult result = await pendingInstallationTerminal.ManualInstallPackagesAsync([pkg]);
            await pendingPackageMutationViewTerminal.ApplyAsync(
                result,
                PackageCatalogSection.Pending,
                MainViewUpdateMode.PendingInstallFolderSelected,
                "treeViewInstallPackageContextMenuManualInstallClick",
                () => selectionPlan.ApplyWhenTrackedPackageLeft(this));
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuManualInstallClick");
        }
    }

    private async void treeViewInstallPackageContextMenuSearchInstallationDirectoryClick(object sender, RoutedEventArgs e)
    {
        await SearchPackageInstallationDirectoryAsync(e, InstallEstimationCandidatePolicy.RelatedOnly);
    }

    private async void treeViewInstallPackageContextMenuSearchInstallationDirectoryKeepUnrelatedClick(object sender, RoutedEventArgs e)
    {
        await SearchPackageInstallationDirectoryAsync(e, InstallEstimationCandidatePolicy.KeepUnrelated);
    }

    /// <summary>ツリーの通常・明示推定を同じ受付・例外・非同期終端へ渡します。</summary>
    private async Task SearchPackageInstallationDirectoryAsync(RoutedEventArgs e, InstallEstimationCandidatePolicy candidatePolicy)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_package_search_install_destination"))
            {
                e.Handled = true;
                return;
            }
            if (e.Source is not MenuItem menuItem || !((menuItem.Parent as MenuItem).Parent is ContextMenu { PlacementTarget: TreeViewItem placementTarget }))
            {
                return;
            }
            if (placementTarget.DataContext is not ChartPackage pkg)
            {
                return;
            }
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                e.Handled = true;
                await pendingInstallEstimationTerminal
                    .SearchPackagesAsync([pkg], candidatePolicy);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuSearchInstallationDirectoryClick");
        }
    }

    private void treeViewDuplicateFolderContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel
            || !(sender is ContextMenu { PlacementTarget: TreeViewItem { DataContext: string dataContext } placementTarget } contextMenu))
        {
            return;
        }
        TreeViewItem treeViewItem = WPFUtil.FindVisualParent<TreeViewItem>(placementTarget);
        if (treeViewItem == null)
        {
            return;
        }
        if (treeViewItem.DataContext is not DuplicateGroup duplicateGroup)
        {
            return;
        }
        MenuItem menuItem = null;
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            string name = item.Name;
            if (name == "treeViewDuplicateFolderContextMenuItemMergeInto")
            {
                menuItem = item as MenuItem;
            }
        }
        if (menuItem != null)
        {
            IReadOnlyList<string> destinations = viewModel.DuplicateMaintenanceWorkflow
                .CaptureDuplicateFolderMergeDestinations(duplicateGroup, dataContext);
            menuItem.IsEnabled = destinations.Count > 0;
            if (menuItem.IsEnabled)
            {
                menuItem.ItemsSource = destinations;
            }
        }
    }

    private void treeViewDuplicateFolderContextMenuOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel
            || !(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem { DataContext: string dataContext } } }))
        {
            return;
        }
        viewModel.DuplicateMaintenanceWorkflow.OpenDuplicateFolderInExplorer(dataContext);
    }

    private async void treeViewDuplicateFolderContextMenuItemMergeIntoTargetClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("tree_duplicate_merge_into"))
            {
                e.Handled = true;
                return;
            }
            if (!(e.Source is MenuItem { Tag: TreeViewItem tag } menuItem))
            {
                return;
            }
            string srcPath = tag.DataContext as string;
            if (string.IsNullOrWhiteSpace(srcPath))
            {
                return;
            }
            string dstPath = menuItem.DataContext as string;
            if (string.IsNullOrWhiteSpace(dstPath))
            {
                return;
            }
            // 親DuplicateGroupを取得
            TreeViewItem groupTreeItem = WPFUtil.FindVisualParent<TreeViewItem>(tag);
            var duplicateGroup = groupTreeItem?.DataContext as DuplicateGroup;
            e.Handled = true;
            if (base.DataContext is not MainWindowViewModel viewModel || duplicateGroup == null)
            {
                return;
            }
            DuplicateMaintenanceMutationResult result = await duplicateMaintenanceTerminal
                .MergeFolderAsync(srcPath, dstPath, duplicateGroup);
            await ApplyDuplicateFolderMergeResultAsync(result, srcPath, dstPath, viewModel);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewDuplicateFolderContextMenuItemMergeIntoTargetClick");
        }
    }

    /// <summary>統合の失敗・確定事実を通知し、成功後は操作前に捕捉した次群または存続群を選択します。</summary>
    private async Task ApplyDuplicateFolderMergeResultAsync(
        DuplicateMaintenanceMutationResult result,
        string sourcePath,
        string destinationPath,
        MainWindowViewModel viewModel)
    {
        if (!result.Succeeded)
        {
            if (result.Failure != null)
            {
                if (result.MutationReceipt == null && result.RemovalOutcome == null)
                {
                    await NotifyMainWindowOperationFailureAsync(result.Failure, "duplicate_merge_failed");
                }
                else { TryLogMainWindowFailure(result.Failure, "duplicate_merge_failed"); }
            }
            if (result.ManualRecoveryRequired)
            {
                try
                {
                    NLogWrapper.FileLogger?.Error("duplicate_merge_manual_recovery recoveryPaths="
                        + string.Join("|", result.RecoveryPaths ?? []));
                }
                catch { /* 処理済み変更の診断だけの失敗を再通知しません。 */ }
            }
            return;
        }
        try
        {
            if (result.CompletedWithCleanupFailure)
            {
                NLogWrapper.FileLogger?.Warn("duplicate_merge_completed_with_cleanup_failure recoveryPaths="
                    + string.Join("|", result.RecoveryPaths ?? []));
            }
            NLogWrapper.FileLogger?.Info(string.Format(
                BeMusicSeeker.Properties.Resources.Msg_merge_bms_completed,
                Path.GetFileName(sourcePath),
                Path.GetFileName(destinationPath)));
        }
        catch { /* 任意診断の失敗だけでは、成功後の選択を止めません。 */ }
        await ApplyDuplicateMaintenanceSelectionAsync(result.SelectionContext, viewModel);
    }

    /// <summary>
    /// 明示した保守の成功後は、途中の選択によらず捕捉した対象を選択します。消失した所属は別群へ読み替えず空表示にします。
    /// 保守結果は自動選択に必要なグループの準備後に返るため、遅れて届く変更通知を待たず、現在のグループをツリーへ反映して一度だけ解決します。
    /// </summary>
    private async Task ApplyDuplicateMaintenanceSelectionAsync(DuplicateViewContext selection, MainWindowViewModel viewModel)
    {
        if (selection == null || viewModel == null || IsShellClosingOrClosed())
        {
            return;
        }
        // グループの変更通知はワーカースレッドから届き、ツリー項目の同期はUIスレッドへ予約される。
        // 結果の受取り時点ではツリーが旧結果のままの場合があるため、UIスレッド上でその時点の結果へ同期する。後から届く同期は同じ結果なので何も変えない。
        viewModel.MaintenanceTree.SynchronizeDuplicateTreeItems();
        DuplicateGroup targetGroup = selection.ResolveGroup(viewModel.MaintenanceTree.DuplicateChartGroups);
        if (targetGroup == null)
        {
            _lastSelectedTreeViewItem?.IsSelected = false;
            await viewModel.ApplyUnresolvedDuplicateSelectionAsync(selection);
            NLogWrapper.FileLogger?.Info("duplicate_group_autoselect unresolved");
            return;
        }
        TreeViewItem targetItem = RealizeDuplicateGroupTreeItem(targetGroup);
        if (targetItem == null)
        {
            NLogWrapper.FileLogger?.Warn("duplicate_group_autoselect container_not_realized");
            return;
        }
        targetItem.IsSelected = true;
        targetItem.IsExpanded = true;
        targetItem.BringIntoView();
        NLogWrapper.FileLogger?.Info("duplicate_group_autoselect success");
    }

    /// <summary>重複ルートを展開し、仮想化で未生成のグループ項目を公開APIで生成して返します。現在のツリーに無いグループにはnullを返します。</summary>
    private TreeViewItem RealizeDuplicateGroupTreeItem(DuplicateGroup group)
        => RealizeGroupTreeItem(treeViewItemSearchDuplicated, group);

    /// <summary>指定したルート（重複または分裂配置）を展開し、仮想化で未生成のグループ項目を公開APIで生成して返します。現在のツリーに無いグループにはnullを返します。</summary>
    private TreeViewItem RealizeGroupTreeItem(TreeViewItem root, DuplicateGroup group)
    {
        root.IsExpanded = true;
        root.UpdateLayout();
        int index = root.Items.IndexOf(group);
        if (index < 0)
        {
            return null;
        }
        if (root.ItemContainerGenerator.ContainerFromIndex(index) is TreeViewItem item)
        {
            return item;
        }
        TryGetTreeViewItemItemsHostPanel(root)?.BringIndexIntoViewPublic(index);
        root.UpdateLayout();
        return root.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
    }

    private static VirtualizingStackPanel TryGetTreeViewItemItemsHostPanel(TreeViewItem treeViewItem)
    {
        treeViewItem.ApplyTemplate();
        treeViewItem.UpdateLayout();
        return FindItemsHostPanelForOwner(treeViewItem, treeViewItem);
    }

    private static VirtualizingStackPanel FindItemsHostPanelForOwner(DependencyObject parent, ItemsControl owner)
    {
        if (parent == null)
        {
            return null;
        }
        int childCount;
        try
        {
            childCount = VisualTreeHelper.GetChildrenCount(parent);
        }
        catch
        {
            return null;
        }
        for (int childIndex = 0; childIndex < childCount; childIndex++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, childIndex);
            if (child is VirtualizingStackPanel panel && ReferenceEquals(ItemsControl.GetItemsOwner(panel), owner))
            {
                return panel;
            }
            VirtualizingStackPanel descendant = FindItemsHostPanelForOwner(child, owner);
            if (descendant != null)
            {
                return descendant;
            }
        }
        return null;
    }

    /// <summary>
    /// 重複フォルダのキーボードショートカットハンドラ。
    /// Ctrl+G: フォルダが2つの場合、もう一方のフォルダへマージを実行する。
    /// </summary>
    private async void duplicateFolderKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key != Key.G || !duplicateMaintenanceTerminal.IsExecuteShortcut)
            {
                return;
            }

            if (sender is not TreeViewItem folderItem)
            {
                return;
            }

            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }

            string srcPath = folderItem.DataContext as string;
            if (string.IsNullOrWhiteSpace(srcPath))
            {
                return;
            }

            // 親TreeViewItemからDuplicateGroupを取得
            TreeViewItem groupItem = WPFUtil.FindVisualParent<TreeViewItem>(folderItem);
            if (groupItem?.DataContext is not DuplicateGroup duplicateGroup)
            {
                return;
            }

            DuplicateFolderKeyboardAction action = viewModel.DuplicateMaintenanceWorkflow
                .CaptureDuplicateFolderKeyboardAction(duplicateGroup, srcPath);
            if (action.Kind == DuplicateFolderKeyboardActionKind.Merge)
            {
                e.Handled = true;
                if (ShouldBlockChartPackageMutationInteraction("duplicate_merge_execute"))
                {
                    return;
                }
                DuplicateMaintenanceMutationResult result = await duplicateMaintenanceTerminal
                    .MergeFolderAsync(srcPath, action.DestinationPath, duplicateGroup);
                await ApplyDuplicateFolderMergeResultAsync(
                    result,
                    srcPath,
                    action.DestinationPath,
                    viewModel);
            }
            else if (action.Kind == DuplicateFolderKeyboardActionKind.Cleanup)
            {
                // フォルダが1つの場合: ハッシュ重複BMSファイルの整理
                e.Handled = true;
                DuplicateMaintenanceMutationResult result = await duplicateMaintenanceTerminal
                    .CleanupHashAsync(duplicateGroup, srcPath);
                await ApplyDuplicateHashCleanupResultAsync(result, srcPath, viewModel);
            }
            else if (action.Kind == DuplicateFolderKeyboardActionKind.OpenContextMenu)
            {
                // フォルダが3つ以上の場合: コンテキストメニューを開いてマージ先を選択
                OpenDuplicateFolderContextMenu(folderItem);
            }

            e.Handled = true;
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "duplicateFolderKeyDown");
        }
    }

    /// <summary>ハッシュ整理の失敗・確定事実を通知し、成功後は操作前に捕捉した次群を選択します。</summary>
    private async Task ApplyDuplicateHashCleanupResultAsync(
        DuplicateMaintenanceMutationResult result,
        string folderPath,
        MainWindowViewModel viewModel)
    {
        if (!result.Succeeded)
        {
            if (result.Failure != null)
            {
                if (result.MutationReceipt == null && result.RemovalOutcome == null)
                {
                    await NotifyMainWindowOperationFailureAsync(result.Failure, "duplicate_hash_cleanup_failed");
                }
                else { TryLogMainWindowFailure(result.Failure, "duplicate_hash_cleanup_failed"); }
            }
            return;
        }
        try
        {
            NLogWrapper.FileLogger?.Info(string.Format(
                "Cleaned up {0} duplicate hash BMS file(s) in folder: {1}",
                result.RemovedChartCount,
                Path.GetFileName(folderPath)));
        }
        catch { /* 任意診断の失敗だけでは、成功後の選択を止めません。 */ }
        await ApplyDuplicateMaintenanceSelectionAsync(result.SelectionContext, viewModel);
    }

    /// <summary>
    /// フォルダが3つ以上の場合にコンテキストメニューをプログラムから開き、
    /// 「マージ先」サブメニューを展開した状態にする。
    /// </summary>
    private void OpenDuplicateFolderContextMenu(TreeViewItem folderItem)
    {
        ContextMenu contextMenu = folderItem.ContextMenu;
        if (contextMenu == null)
        {
            return;
        }

        contextMenu.PlacementTarget = folderItem;
        contextMenu.IsOpen = true;

        // コンテキストメニューのOpenedイベントでマージ先リストが生成されるため、
        // メニューが開いた後にサブメニューを展開する
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsShellClosingOrClosed())
            {
                return;
            }
            foreach (Control item in (IEnumerable)contextMenu.Items)
            {
                if (item.Name == "treeViewDuplicateFolderContextMenuItemMergeInto" && item is MenuItem mergeMenuItem)
                {
                    mergeMenuItem.IsSubmenuOpen = true;
                    break;
                }
            }
        }));
    }

    private void CancelRelatedDocumentRequest()
    {
        if (relatedDocumentRequestCancellation == null)
        {
            return;
        }
        relatedDocumentRequestCancellation.Cancel();
        relatedDocumentRequestCancellation = null;
        NLogWrapper.DebuggerLogger?.Trace("Cancel related document context menu request");
    }

    private CancellationToken BeginRelatedDocumentRequest()
    {
        CancelRelatedDocumentRequest();
        relatedDocumentRequestCancellation = new CancellationTokenSource();
        return relatedDocumentRequestCancellation.Token;
    }

    private async Task PopulateRelatedDocumentsMenuAsync(
        MainWindowSelectedChartExternalActionsTerminal owner,
        MenuItem menuItem,
        ChartOperationTarget target,
        CancellationToken cancellationToken)
    {
        RelatedDocumentQueryReceipt receipt = await owner
            .QueryRelatedDocumentsAsync(target, cancellationToken);
        if (cancellationToken.IsCancellationRequested || IsShellClosingOrClosed())
        {
            return;
        }
        switch (receipt.Status)
        {
            case RelatedDocumentQueryStatus.Available:
                menuItem.ItemsSource = receipt.Paths;
                menuItem.IsEnabled = true;
                break;
            case RelatedDocumentQueryStatus.Unavailable:
            case RelatedDocumentQueryStatus.Failed:
                menuItem.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void tableContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("datagrid_context_menu_opened"))
        {
            e.Handled = true;
            return;
        }
        if (ShouldBlockChartPackageMutationInteraction("datagrid_context_menu_opened"))
        {
            e.Handled = true;
            if (sender is ContextMenu blockedContextMenu)
            {
                CloseContextMenuIfOpen(blockedContextMenu);
            }
            return;
        }
        if (!TryGetContextMenuRow(sender, out ContextMenu contextMenu, out object row))
        {
            NLogWrapper.FileLogger?.Info("playlist_context_menu rowResolve=False sourceType=" + sender?.GetType().FullName);
            return;
        }
        if (base.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }
        _lastOpenedContextMenu = contextMenu;
        bool isPlaylistRow = GridRowResolver.IsPlaylistRow(row);
        MainChartListOperationContext operationContext = mainWindowViewModel.MainChartList.CurrentOperationContext;
        MainViewOperationSection effectiveSection = operationContext.OperationSection;
        bool isPendingSelected = IsPendingMainViewSection(effectiveSection);
        bool isInstalledSelected = IsInstalledMainViewSection(effectiveSection);
        bool isPlaylistSelected = IsPlaylistMainViewSection(effectiveSection);
        ChartOperationSourceScope sourceScope = operationContext.SourceScope;
        if (!GridRowResolver.TryGetChartOperationTarget(row, sourceScope, out ChartOperationTarget rowTarget))
        {
            rowTarget = null;
            if (!isPlaylistRow)
            {
                NLogWrapper.FileLogger?.Info("playlist_context_menu rowResolve=True but unsupported rowType=" + row?.GetType().FullName);
                return;
            }
        }
        ChartContextMenuState contextMenuState = ChartContextMenuStateBuilder.Build(new ChartContextMenuRequest(
            isPlaylistRow,
            isPendingSelected,
            isInstalledSelected,
            isPlaylistSelected,
            rowTarget,
            GetSelectedChartTargets(sourceScope)));
        bool isInstallListSelected = contextMenuState.IsInstallListSelected;
        bool isPlaylistContext = contextMenuState.IsPlaylistContext;
        string chartPath = rowTarget?.Chart?.Path;
        IReadOnlyList<ChartOperationTarget> selectedTargets = contextMenuState.SelectedTargets;
        bool hasBmsonSelection = contextMenuState.HasBmsonSelection;
        bool hasBmsSelection = contextMenuState.HasBmsSelection;
        RightClickActionResolutionInput configuredTargetInput = null;
        RightClickActionResolution configuredResolution = selectedChartContextMenuTerminals.SelectedChartExternalActions.TryCreateResolutionInput(
                rowTarget,
                out configuredTargetInput)
                    ? selectedChartContextMenuTerminals.SelectedChartExternalActions.ResolveConfiguredActions(configuredTargetInput)
                    : null;
        MaterializeConfiguredExternalActions(
            contextMenu,
            configuredResolution,
            includePrograms: rowTarget?.IsPlaylistMissing != true,
            programAnchorName: "tableContextMenuItemOpenBMSFile",
            webAnchorName: "tableContextMenuItemOpenURL",
            programParentName: "tableContextMenuItemOpenProgramActions");
        bool canOpenExplorer = selectedChartContextMenuTerminals.SelectedChartExternalActions.CanExecute(
            rowTarget,
            SelectedChartExternalActionKind.OpenExplorer);
        bool canOpenFile = selectedChartContextMenuTerminals.SelectedChartExternalActions.CanExecute(
            rowTarget,
            SelectedChartExternalActionKind.OpenFile);
        bool canOpenInstallDestination = mainWindowViewModel.PendingPackages.CanOpenInstallDestination(
            rowTarget,
            selectedTargets,
            isPendingSelected,
            isPlaylistRow);
        CancelRelatedDocumentRequest();
        MenuItem menuItem = null;
        MenuItem menuItem2 = null;
        MenuItem menuItemFindExternalPackage = null;
        MenuItem menuItem3 = null;
        MenuItem menuItem4 = null;
        MenuItem menuItem8 = null;
        MenuItem menuItem9 = null;
        MenuItem menuItem10 = null;
        MenuItem menuItem11 = null;
        MenuItem menuItem12 = null;
        MenuItem menuItemFullScanAllCharts = null;
        MenuItem menuItemFullScanSelectedCharts = null;
        MenuItem menuItem13 = null;
        MenuItem menuItem14 = null;
        MenuItem menuItem15 = null;
        MenuItem menuItem16 = null;
        MenuItem menuItem17 = null;
        MenuItem menuItemOpenInstallDestination = null;
        MenuItem menuItemOpenDocument = null;
        MenuItem menuItem18 = null;
        MenuItem menuItemRenameInvalidExt = null;
        Separator separatorExternalActions = null;
        Separator separator = null;
        MenuItem menuItem19 = null;
        MenuItem menuItemChartProperties = null;
        Separator separator2 = null;
        MenuItem menuItemRemoveChartInfoParseFailure = null;
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            switch (item.Name)
            {
                case "tableContextMenuItemOpenURL":
                    menuItem = item as MenuItem;
                    break;
                case "tableContextMenuItemOpenURLdiff":
                    menuItem2 = item as MenuItem;
                    break;
                case "tableContextMenuItemFindExternalPackage":
                    menuItemFindExternalPackage = item as MenuItem;
                    break;
                case "tableContextMenuItemOpenExplorer":
                    menuItem3 = item as MenuItem;
                    break;
                case "tableContextMenuItemOpenInstallDestination":
                    menuItemOpenInstallDestination = item as MenuItem;
                    break;
                case "tableContextMenuItemOpenBMSFile":
                    menuItem4 = item as MenuItem;
                    break;
                case "tableContextMenuItemRegisterScore":
                    menuItem18 = item as MenuItem;
                    break;
                case "tableContextMenuItemOpenDocument":
                    menuItemOpenDocument = item as MenuItem;
                    break;
                case "tableContextMenuItemInstall":
                    menuItem8 = item as MenuItem;
                    break;
                case "tableContextMenuItemFixInstall":
                    menuItem9 = item as MenuItem;
                    break;
                case "tableContextMenuItemFullScanCheck":
                    menuItem10 = item as MenuItem;
                    foreach (Control item2 in (IEnumerable)menuItem10.Items)
                    {
                        string name = item2.Name;
                        if (name == "tableContextMenuItemFullScanCheckSelectedCharts")
                        {
                            menuItemFullScanSelectedCharts = item2 as MenuItem;
                        }
                        else if (name == "tableContextMenuItemFullScanCheckAllCharts")
                        {
                            menuItemFullScanAllCharts = item2 as MenuItem;
                        }
                        else if (!(name == "tableContextMenuItemIgnoreFileScanCheck"))
                        {
                            if (name == "tableContextMenuItemNotIgnoreFileScanCheck")
                            {
                                menuItem12 = item2 as MenuItem;
                            }
                        }
                        else
                        {
                            menuItem11 = item2 as MenuItem;
                        }
                    }
                    break;
                case "tableContextMenuItemMoveFile":
                    menuItem13 = item as MenuItem;
                    break;
                case "tableContextMenuItemDeleteEntry":
                    menuItem14 = item as MenuItem;
                    break;
                case "tableContextMenuItemDeleteFile":
                    menuItem15 = item as MenuItem;
                    foreach (Control item3 in (IEnumerable)menuItem15.Items)
                    {
                        if (item3.Name == "tableContextMenuItemRenameInvalidExt")
                        {
                            menuItemRenameInvalidExt = item3 as MenuItem;
                        }
                    }
                    break;
                case "tableContextMenuItemAutoRenameFolder":
                    menuItem16 = item as MenuItem;
                    break;
                case "tableContextMenuItemFixEncoding":
                    menuItem17 = item as MenuItem;
                    break;
                case "tableContextMenuSeparatorExternalActions":
                    separatorExternalActions = item as Separator;
                    break;
                case "tableContextMenuSeparatorForFolderview":
                    separator = item as Separator;
                    break;
                case "tableContextMenuItemChartProperties":
                    menuItemChartProperties = item as MenuItem;
                    break;
                case "tableContextMenuItemConvertToAudioFile":
                    menuItem19 = item as MenuItem;
                    break;
                case "tableContextMenuSeparatorForConvert":
                    separator2 = item as Separator;
                    break;
                case "tableContextMenuItemRemoveChartInfoParseFailure":
                    menuItemRemoveChartInfoParseFailure = item as MenuItem;
                    break;
            }
        }
        List<object> effectivePlaylistUrlRows = GetEffectiveContextMenuRows(row);
        PlaylistUrlContextMenuAvailability playlistUrlAvailability =
            playlistWorkspaceTerminals.UrlAcquisition.CaptureAvailability(
                row,
                effectivePlaylistUrlRows);
        if (isPlaylistRow)
        {
            if (menuItem != null)
            {
                menuItem.Header = playlistUrlAvailability.IsBulkContext ? BeMusicSeeker.Properties.Resources.Import_Selected_Url : BeMusicSeeker.Properties.Resources.Open_Url;
                menuItem.Visibility = Visibility.Visible;
                menuItem.IsEnabled = playlistUrlAvailability.CanOpenUrl;
            }
            if (menuItem2 != null)
            {
                menuItem2.Header = playlistUrlAvailability.IsBulkContext ? BeMusicSeeker.Properties.Resources.Import_Selected_Url_diff : BeMusicSeeker.Properties.Resources.Open_Url_diff;
                menuItem2.Visibility = Visibility.Visible;
                menuItem2.IsEnabled = playlistUrlAvailability.CanOpenDiffUrl;
            }
            if (menuItemFindExternalPackage != null)
            {
                menuItemFindExternalPackage.Visibility = Visibility.Visible;
                menuItemFindExternalPackage.IsEnabled = playlistUrlAvailability.CanFindExternalPackage;
            }
        }
        else
        {
            if (menuItem != null)
            {
                menuItem.Visibility = Visibility.Collapsed;
            }
            if (menuItem2 != null)
            {
                menuItem2.Visibility = Visibility.Collapsed;
            }
            if (menuItemFindExternalPackage != null)
            {
                menuItemFindExternalPackage.Visibility = Visibility.Collapsed;
            }
        }
        if (separatorExternalActions != null)
        {
            bool hasExternalGroupItems = configuredResolution?.WebActions.Count > 0
                || menuItem?.Visibility == Visibility.Visible
                || menuItem2?.Visibility == Visibility.Visible
                || menuItemFindExternalPackage?.Visibility == Visibility.Visible;
            separatorExternalActions.Visibility = hasExternalGroupItems ? Visibility.Visible : Visibility.Collapsed;
        }
        if (menuItem3 != null && menuItem4 != null && menuItemOpenDocument != null)
        {
            menuItem3.IsEnabled = canOpenExplorer;
            menuItem4.IsEnabled = canOpenFile;
            menuItemOpenDocument.ItemsSource = null;
            menuItemOpenDocument.IsEnabled = false;
            if (selectedChartContextMenuTerminals.SelectedChartExternalActions.CanQueryRelatedDocuments(rowTarget))
            {
                menuItemOpenDocument.Visibility = Visibility.Visible;
                CancellationToken token = BeginRelatedDocumentRequest();
                PopulateRelatedDocumentsMenuAsync(
                    selectedChartContextMenuTerminals.SelectedChartExternalActions,
                    menuItemOpenDocument,
                    rowTarget,
                    token).ObserveFault("tableContextMenuOpened");
            }
            else
            {
                menuItemOpenDocument.Visibility = Visibility.Collapsed;
            }
        }
        if (menuItem18 != null)
        {
            ApplyScoreViewerMenuItem(
                menuItem18,
                selectedChartContextMenuTerminals.ScoreViewer.ResolveMenuMode(ResolveScoreViewerCandidates(row)));
        }
        MenuItem menuItemDeleteInstallPackages = contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Name == "tableContextMenuItemDeleteInstallPackages");
        List<string> selectedChartInfoParseFailureMd5s = GetSelectedChartInfoParseFailureMd5s();
        if (menuItemRemoveChartInfoParseFailure != null)
        {
            bool canRemoveChartInfoParseFailure = ShouldShowChartInfoParseFailureRemovalMenu(IsChartInfoParseErrorMainViewSection(effectiveSection), selectedChartInfoParseFailureMd5s);
            menuItemRemoveChartInfoParseFailure.Visibility = canRemoveChartInfoParseFailure ? Visibility.Visible : Visibility.Collapsed;
            menuItemRemoveChartInfoParseFailure.IsEnabled = canRemoveChartInfoParseFailure;
        }
        bool isNotOwnedPlaylistRow = rowTarget?.IsPlaylistMissing == true;
        NLogWrapper.FileLogger?.Info("playlist_context_menu rowType=" + row?.GetType().FullName + " isPlaylistRow=" + isPlaylistRow + " isPlaylistContext=" + isPlaylistContext + " isNotOwned=" + isNotOwnedPlaylistRow + " section=" + effectiveSection + " treeSection=" + _currentTreeSelectionSection + " sourceScope=" + sourceScope + " kind=" + rowTarget?.Chart.Kind + " path=" + (chartPath ?? string.Empty));
        if (menuItemOpenInstallDestination != null)
        {
            menuItemOpenInstallDestination.Visibility = (canOpenInstallDestination ? Visibility.Visible : Visibility.Collapsed);
            menuItemOpenInstallDestination.IsEnabled = canOpenInstallDestination;
        }
        if (menuItem8 != null)
        {
            menuItem8.Visibility = ((!isPendingSelected || isPlaylistContext) ? Visibility.Collapsed : Visibility.Visible);
            menuItem8.IsEnabled = isPendingSelected && !isPlaylistContext;
        }
        if (menuItem10 != null)
        {
            bool isFullScanMenuVisible = contextMenuState.CanShowResourceHealthMenu;
            menuItem10.Visibility = ((!isFullScanMenuVisible) ? Visibility.Collapsed : Visibility.Visible);
            menuItem10.IsEnabled = isFullScanMenuVisible;
        }
        if (menuItem13 != null)
        {
            bool canMoveSelectedFiles = contextMenuState.CanMoveSelectedFiles;
            menuItem13.Visibility = ((!canMoveSelectedFiles) ? Visibility.Collapsed : Visibility.Visible);
            menuItem13.IsEnabled = canMoveSelectedFiles && selectedTargets.Any(target => target.HasCapability(ChartOperationCapabilities.MoveInLibrary) && !string.IsNullOrWhiteSpace(target.Chart.Path) && LongPathFileSystem.FileExists(target.Chart.Path));
        }
        if (menuItem14 != null)
        {
            menuItem14.Visibility = ((!isPlaylistContext) ? Visibility.Collapsed : Visibility.Visible);
            menuItem14.IsEnabled = isPlaylistContext;
        }
        if (menuItem15 != null)
        {
            bool canDeleteFiles = contextMenuState.CanDeleteFiles;
            menuItem15.Visibility = ((!canDeleteFiles) ? Visibility.Collapsed : Visibility.Visible);
            menuItem15.IsEnabled = canDeleteFiles;
            if (menuItemRenameInvalidExt != null)
            {
                bool canRenameInvalidExt = contextMenuState.CanRenameInvalidExtension;
                menuItemRenameInvalidExt.Visibility = canRenameInvalidExt ? Visibility.Visible : Visibility.Collapsed;
                menuItemRenameInvalidExt.IsEnabled = canRenameInvalidExt;
            }
        }
        if (separator != null)
        {
            bool isFolderViewSeparatorVisible = contextMenuState.CanShowFolderViewSeparator;
            separator.Visibility = ((!isFolderViewSeparatorVisible) ? Visibility.Collapsed : Visibility.Visible);
            separator.IsEnabled = isFolderViewSeparatorVisible;
        }
        if (menuItem16 != null)
        {
            bool canAutoRenameFolders = contextMenuState.CanAutoRenameFolders
                && mainWindowViewModel.FolderAutoRenameWorkflow?.IsActive != true;
            menuItem16.Visibility = ((!canAutoRenameFolders) ? Visibility.Collapsed : Visibility.Visible);
            menuItem16.IsEnabled = canAutoRenameFolders;
        }
        if (menuItem17 != null)
        {
            bool canFixEncoding = contextMenuState.CanFixEncoding;
            menuItem17.Visibility = ((!canFixEncoding) ? Visibility.Collapsed : Visibility.Visible);
            // 再スキャンまたは文字コード操作の実行中は、受付の前の入力として項目を無効にします。
            menuItem17.IsEnabled = canFixEncoding && maintenanceRescanTerminal.IsActive != true;
        }
        if (menuItem9 != null)
        {
            bool isInstalledLocationFixVisible = IsFullScanMainViewSection(effectiveSection) && !isPlaylistContext;
            menuItem9.Visibility = ((!isInstalledLocationFixVisible) ? Visibility.Collapsed : Visibility.Visible);
            menuItem9.IsEnabled = isInstalledLocationFixVisible && selectedTargets.Any(target => target.HasCapability(ChartOperationCapabilities.RepairInstalledLocation));
        }
        if (menuItem11 != null)
        {
            bool isSelected = treeViewItemFullScanCheck.IsSelected || treeViewItemFullScanCheckWavMissing.IsSelected;
            bool hasResourceHealthTarget = contextMenuState.HasResourceHealthTarget;
            menuItem11.Visibility = ((!isSelected) ? Visibility.Collapsed : Visibility.Visible);
            menuItem11.IsEnabled = isSelected && hasResourceHealthTarget;
        }
        if (menuItem12 != null)
        {
            bool isSelected2 = treeViewItemFullScanCheckIgnored.IsSelected;
            bool hasResourceHealthTarget = contextMenuState.HasResourceHealthTarget;
            menuItem12.Visibility = ((!isSelected2) ? Visibility.Collapsed : Visibility.Visible);
            menuItem12.IsEnabled = isSelected2 && hasResourceHealthTarget;
        }
        if (menuItemFullScanAllCharts != null)
        {
            bool canRescanAllCharts = menuItem10?.Visibility == Visibility.Visible
                && maintenanceRescanTerminal.IsActive != true;
            menuItemFullScanAllCharts.Visibility = Visibility.Visible;
            menuItemFullScanAllCharts.IsEnabled = canRescanAllCharts;
        }
        if (menuItemFullScanSelectedCharts != null)
        {
            // 選択・全譜面のどちらの再スキャンが実行中でも、受付の前の入力として両方の項目を無効にします。
            // 使用中の拒否と警告は、無効化とは別に要求の入口の所有者が保ちます。
            menuItemFullScanSelectedCharts.Visibility = Visibility.Visible;
            menuItemFullScanSelectedCharts.IsEnabled = maintenanceRescanTerminal.IsActive != true;
        }
        if (menuItemChartProperties != null)
        {
            menuItemChartProperties.IsEnabled = ChartPropertiesViewModel.ResolveTarget(selectedTargets) != null;
        }
        if (menuItem19 != null && separator2 != null)
        {
            bool canConvertToAudio = contextMenuState.CanConvertToAudio;
            Separator convertSeparator = separator2;
            Visibility visibility = (menuItem19.Visibility = ((!canConvertToAudio) ? Visibility.Collapsed : Visibility.Visible));
            convertSeparator.Visibility = visibility;
            Separator convertSeparator2 = separator2;
            bool isEnabled = (menuItem19.IsEnabled = canConvertToAudio && selectedTargets.Any(target => target.HasCapability(ChartOperationCapabilities.ConvertToAudio) && !string.IsNullOrWhiteSpace(target.Chart.Path) && LongPathFileSystem.FileExists(target.Chart.Path)));
            convertSeparator2.IsEnabled = isEnabled;
        }
        if (hasBmsonSelection)
        {
            if (!hasBmsSelection)
            {
                if (menuItem18 != null)
                {
                    menuItem18.Visibility = Visibility.Collapsed;
                    menuItem18.IsEnabled = false;
                }
                if (menuItemRenameInvalidExt != null)
                {
                    menuItemRenameInvalidExt.Visibility = Visibility.Collapsed;
                    menuItemRenameInvalidExt.IsEnabled = false;
                }
                if (menuItem17 != null)
                {
                    menuItem17.Visibility = Visibility.Collapsed;
                    menuItem17.IsEnabled = false;
                }
            }
        }
        if (menuItemDeleteInstallPackages != null)
        {
            menuItemDeleteInstallPackages.Visibility = (isInstallListSelected ? Visibility.Visible : Visibility.Collapsed);
            menuItemDeleteInstallPackages.IsEnabled = contextMenuState.CanDeleteInstallPackages;
        }
        if (isNotOwnedPlaylistRow)
        {
            if (menuItem3 != null)
            {
                menuItem3.Visibility = Visibility.Collapsed;
                menuItem3.IsEnabled = false;
            }
            if (menuItem4 != null)
            {
                menuItem4.Visibility = Visibility.Collapsed;
                menuItem4.IsEnabled = false;
            }
            if (menuItemOpenDocument != null)
            {
                menuItemOpenDocument.Visibility = Visibility.Collapsed;
                menuItemOpenDocument.IsEnabled = false;
            }
            if (menuItem18 != null)
            {
                menuItem18.Visibility = Visibility.Collapsed;
                menuItem18.IsEnabled = false;
            }
            if (menuItem8 != null)
            {
                menuItem8.Visibility = Visibility.Collapsed;
                menuItem8.IsEnabled = false;
            }
            if (menuItem9 != null)
            {
                menuItem9.Visibility = Visibility.Collapsed;
                menuItem9.IsEnabled = false;
            }
            if (menuItem10 != null)
            {
                menuItem10.Visibility = Visibility.Collapsed;
                menuItem10.IsEnabled = false;
            }
            if (menuItem13 != null)
            {
                menuItem13.Visibility = Visibility.Collapsed;
                menuItem13.IsEnabled = false;
            }
            if (menuItem15 != null)
            {
                menuItem15.Visibility = Visibility.Collapsed;
                menuItem15.IsEnabled = false;
            }
            if (menuItem16 != null)
            {
                menuItem16.Visibility = Visibility.Collapsed;
                menuItem16.IsEnabled = false;
            }
            if (menuItem17 != null)
            {
                menuItem17.Visibility = Visibility.Collapsed;
                menuItem17.IsEnabled = false;
            }
            if (menuItem19 != null)
            {
                menuItem19.Visibility = Visibility.Collapsed;
                menuItem19.IsEnabled = false;
            }
            if (separator != null)
            {
                separator.Visibility = Visibility.Collapsed;
                separator.IsEnabled = false;
            }
            if (separator2 != null)
            {
                separator2.Visibility = Visibility.Collapsed;
                separator2.IsEnabled = false;
            }
            if (menuItemDeleteInstallPackages != null)
            {
                menuItemDeleteInstallPackages.Visibility = Visibility.Collapsed;
                menuItemDeleteInstallPackages.IsEnabled = false;
            }
        }
        CollapseRedundantTableContextMenuSeparators(contextMenu);
    }

    private void tableContextMenuPlaylistMissingOpened(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("datagrid_playlist_missing_context_menu_opened"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(sender, out ContextMenu contextMenu, out object row))
        {
            NLogWrapper.FileLogger?.Info("playlist_missing_context_menu rowResolve=False sourceType=" + sender?.GetType().FullName);
            return;
        }
        _lastOpenedContextMenu = contextMenu;
        if (base.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }
        BMSTableEntry entry = GridRowResolver.GetPlaylistEntry(row);
        GridRowResolver.TryGetChartOperationTarget(row, out ChartOperationTarget rowTarget);
        RightClickActionResolutionInput configuredTargetInput = null;
        RightClickActionResolution configuredResolution = selectedChartContextMenuTerminals.SelectedChartExternalActions.TryCreateResolutionInput(
                rowTarget,
                out configuredTargetInput)
                    ? selectedChartContextMenuTerminals.SelectedChartExternalActions.ResolveConfiguredActions(configuredTargetInput)
                    : null;
        MaterializeConfiguredExternalActions(
            contextMenu,
            configuredResolution,
            includePrograms: false,
            programAnchorName: "tableContextMenuItemOpenBMSFile",
            webAnchorName: "tableContextMenuItemOpenURL",
            programParentName: "tableContextMenuItemOpenProgramActions");
        bool isBmsonContextRow = rowTarget?.Chart.Kind == ChartFileKind.Bmson;
        // クリック時に判定し直す候補と同じ取り方で、項目の見出し・表示・可否を決める。
        ScoreViewerMenuMode scoreViewerMode = selectedChartContextMenuTerminals.ScoreViewer
            .ResolveMenuMode(ResolveScoreViewerCandidates(row));
        List<object> effectivePlaylistUrlRows = GetEffectiveContextMenuRows(row);
        PlaylistUrlContextMenuAvailability playlistUrlAvailability =
            playlistWorkspaceTerminals.UrlAcquisition.CaptureAvailability(
                row,
                effectivePlaylistUrlRows);
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            switch (item.Name)
            {
                case "tableContextMenuItemOpenURL":
                    if (item is MenuItem openUrlMenuItem)
                    {
                        openUrlMenuItem.Header = playlistUrlAvailability.IsBulkContext ? BeMusicSeeker.Properties.Resources.Import_Selected_Url : BeMusicSeeker.Properties.Resources.Open_Url;
                    }
                    item.Visibility = Visibility.Visible;
                    item.IsEnabled = playlistUrlAvailability.CanOpenUrl;
                    break;
                case "tableContextMenuItemOpenURLdiff":
                    if (item is MenuItem openUrlDiffMenuItem)
                    {
                        openUrlDiffMenuItem.Header = playlistUrlAvailability.IsBulkContext ? BeMusicSeeker.Properties.Resources.Import_Selected_Url_diff : BeMusicSeeker.Properties.Resources.Open_Url_diff;
                    }
                    item.Visibility = Visibility.Visible;
                    item.IsEnabled = playlistUrlAvailability.CanOpenDiffUrl;
                    break;
                case "tableContextMenuItemFindExternalPackage":
                    item.Visibility = Visibility.Visible;
                    item.IsEnabled = playlistUrlAvailability.CanFindExternalPackage;
                    break;
                case "tableContextMenuItemDeleteEntry":
                    item.Visibility = Visibility.Visible;
                    item.IsEnabled = entry != null;
                    break;
                case "tableContextMenuItemBaseCandidates":
                    if (item is MenuItem baseCandidatesMenuItem)
                    {
                        ApplyBaseCandidatesMenuItem(baseCandidatesMenuItem, playlistBaseCandidateTerminal.Capture(row));
                    }
                    break;
                case "tableContextMenuItemRegisterScore":
                    if (item is MenuItem scoreViewerMenuItem)
                    {
                        ApplyScoreViewerMenuItem(scoreViewerMenuItem, scoreViewerMode);
                    }
                    break;
            }
        }
        CollapseRedundantTableContextMenuSeparators(contextMenu);
        NLogWrapper.FileLogger?.Info("playlist_missing_context_menu rowType=" + row?.GetType().FullName + " entryParent=" + entry?.parent?.name + " isBmson=" + isBmsonContextRow + " url=" + playlistUrlAvailability.CanOpenUrl + " urlDiff=" + playlistUrlAvailability.CanOpenDiffUrl + " scoreViewerMode=" + scoreViewerMode);
    }

    /// <summary>
    /// メニューを開いた行の本体候補を、フォルダのフルパスの見出しで並べます。候補がなければサブメニューを表示しません。
    /// 見出しの「_」はアクセスキーにせずそのまま表示し、選んだ項目はメニューを開いた時点の候補のパスを開きます。
    /// </summary>
    private void ApplyBaseCandidatesMenuItem(MenuItem parent, IReadOnlyList<BaseCandidate> candidates)
    {
        parent.Items.Clear();
        foreach (BaseCandidate candidate in candidates)
        {
            var item = new MenuItem { Header = candidate.Folder, HeaderTemplate = LiteralMenuHeader.Template, Tag = candidate.Folder };
            item.Click += tableContextMenuItemBaseCandidateClick;
            parent.Items.Add(item);
        }
        bool any = parent.Items.Count > 0;
        parent.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        parent.IsEnabled = any;
    }

    private void tableContextMenuItemBaseCandidateClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string path })
        {
            playlistBaseCandidateTerminal.OpenFolder(path);
            e.Handled = true;
        }
    }

    /// <summary>現在表示する譜面メニューの先頭・連続・末尾に不要な区切り線を残しません。</summary>
    private static void CollapseRedundantTableContextMenuSeparators(ContextMenu menu)
    {
        Separator pendingSeparator = null;
        bool hasVisibleItem = false;
        foreach (Control item in menu.Items)
        {
            if (item is Separator separator)
            {
                // 無名の固定区切りは、閲覧項目などの表示が変わる再Openでも再評価します。
                if (string.IsNullOrEmpty(separator.Name))
                {
                    separator.Visibility = Visibility.Visible;
                }
                if (separator.Visibility != Visibility.Visible)
                {
                    continue;
                }
                separator.Visibility = Visibility.Collapsed;
                if (hasVisibleItem && pendingSeparator == null)
                {
                    pendingSeparator = separator;
                }
            }
            else if (item.Visibility == Visibility.Visible)
            {
                if (pendingSeparator != null)
                {
                    pendingSeparator.Visibility = Visibility.Visible;
                    pendingSeparator = null;
                }
                hasVisibleItem = true;
            }
        }
    }

    private void playHistoryContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (ShouldBlockStartupUiInteraction("datagrid_play_history_context_menu_opened"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(sender, out ContextMenu contextMenu, out object row)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        playHistoryDateSearchSnapshot = null;
        bool hasContextMenuState = TryGetPlayHistoryContextMenuState(row, out PlayHistoryContextMenuState state);
        viewModel.PlayHistory.TryCreateDateSearchSnapshot(
            customTableView?.GetSelectedRowsSnapshot(),
            out playHistoryDateSearchSnapshot);

        CancelRelatedDocumentRequest();
        _lastOpenedContextMenu = contextMenu;
        RightClickActionResolutionInput configuredInput = null;
        if (hasContextMenuState)
        {
            viewModel.PlayHistory.TryCreateRightClickActionResolutionInput(
                row,
                LongPathFileSystem.FileExists,
                out configuredInput);
        }
        RightClickActionResolution configuredResolution = configuredInput != null
            ? selectedChartContextMenuTerminals.SelectedChartExternalActions.ResolveConfiguredActions(configuredInput)
            : null;
        MaterializeConfiguredExternalActions(
            contextMenu,
            configuredResolution,
            includePrograms: configuredInput?.LocalFilePath != null,
            programAnchorName: "playHistoryContextMenuItemOpenAssociated",
            webAnchorName: null,
            programParentName: "playHistoryContextMenuItemOpenProgramActions");
        bool hasConfiguredWebActions = configuredResolution?.WebActions.Count > 0;
        foreach (Control item in (IEnumerable)contextMenu.Items)
        {
            switch (item.Name)
            {
                case "playHistoryContextMenuSeparatorLocal":
                    item.Visibility = hasConfiguredWebActions && state?.HasLocalChartItem == true ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "playHistoryContextMenuItemOpenAssociated":
                    item.Visibility = state?.CanOpenAssociated == true ? Visibility.Visible : Visibility.Collapsed;
                    item.IsEnabled = state?.CanOpenAssociated == true && LongPathFileSystem.FileExists(state.ChartPath);
                    break;
                case "playHistoryContextMenuItemOpenExplorer":
                    item.Visibility = state?.CanOpenExplorer == true ? Visibility.Visible : Visibility.Collapsed;
                    item.IsEnabled = state?.CanOpenExplorer == true && LongPathFileSystem.FileExists(state.ChartPath);
                    break;
                case "playHistoryContextMenuItemRegisterScore":
                    if (item is MenuItem playHistoryScoreViewerMenuItem)
                    {
                        ApplyScoreViewerMenuItem(
                            playHistoryScoreViewerMenuItem,
                            state == null
                                ? ScoreViewerMenuMode.Hidden
                                : selectedChartContextMenuTerminals.ScoreViewer.ResolveMenuMode([state.ScoreViewerCandidate]));
                    }
                    break;
                case "playHistoryContextMenuItemAddDateRangeToSearch":
                    item.Visibility = playHistoryDateSearchSnapshot != null ? Visibility.Visible : Visibility.Collapsed;
                    item.IsEnabled = playHistoryDateSearchSnapshot != null;
                    break;
            }
        }
        CollapseRedundantTableContextMenuSeparators(contextMenu);
    }

    private void playHistoryContextMenuClosed(object sender, RoutedEventArgs e)
    {
        playHistoryDateSearchSnapshot = null;
        ResetPlayHistoryDateSearchMenuItem(sender as ContextMenu);
    }

    private void playHistoryContextMenuItemAddDateRangeToSearchClick(object sender, RoutedEventArgs e)
    {
        if (playHistoryDateSearchSnapshot == null
            || base.DataContext is not MainWindowViewModel viewModel
            || !viewModel.PlayHistory.TryAppendDateSearchSnapshot(
                playHistoryDateSearchSnapshot,
                viewModel.ChartFilters.KeywordFilter,
                out string updatedKeywordFilter))
        {
            return;
        }

        viewModel.ChartFilters.KeywordFilter = updatedKeywordFilter;
        e.Handled = true;
    }

    private void playHistoryContextMenuItemOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetPlayHistoryContextMenuAction(
                e.Source,
                PlayHistoryContextMenuActionKind.OpenExplorer,
                out PlayHistoryContextMenuAction action)
            || string.IsNullOrWhiteSpace(action.Path)
            || !LongPathFileSystem.FileExists(action.Path))
        {
            return;
        }

        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.ExternalShellGateway.OpenFileAndSelect(action.Path);
        e.Handled = true;
    }

    private void playHistoryContextMenuItemOpenAssociatedClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!TryGetPlayHistoryContextMenuAction(
                e.Source,
                PlayHistoryContextMenuActionKind.OpenAssociated,
                out _)
            || !TryGetContextMenuRow(e.Source, out object row)
            || base.DataContext is not MainWindowViewModel viewModel
            || !viewModel.PlayHistory.TryCreateAssociatedChartOperationTarget(
                row,
                out ChartOperationTarget target)
            || !selectedChartContextMenuTerminals.SelectedChartExternalActions.CanExecute(
                target,
                SelectedChartExternalActionKind.OpenFile))
        {
            return;
        }

        selectedChartContextMenuTerminals.SelectedChartExternalActions.Execute(
            target,
            SelectedChartExternalActionKind.OpenFile);
    }

    private async void playHistoryContextMenuItemRegisterScoreViewerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetPlayHistoryContextMenuAction(
                    e.Source,
                    PlayHistoryContextMenuActionKind.RegisterScoreViewer,
                    out PlayHistoryContextMenuAction action)
                || action.ScoreViewerDecision == null)
            {
                return;
            }

            e.Handled = true;
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                await selectedChartContextMenuTerminals.ScoreViewer.RunAsync(
                    action.ScoreViewerDecision,
                    "playHistoryContextMenuItemRegisterScoreViewerClick");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "playHistoryContextMenuItemRegisterScoreViewerClick");
        }
    }

    private void tableContextMenuItemOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetContextMenuRow(e.Source, out object row)
            || base.DataContext is not MainWindowViewModel viewModel
            || !GridRowResolver.TryGetChartOperationTarget(row, GetCurrentChartOperationSourceScope(), out ChartOperationTarget target))
        {
            return;
        }
        if (selectedChartContextMenuTerminals.SelectedChartExternalActions.CanExecute(
                target,
                SelectedChartExternalActionKind.OpenExplorer))
        {
            selectedChartContextMenuTerminals.SelectedChartExternalActions.Execute(target, SelectedChartExternalActionKind.OpenExplorer);
            e.Handled = true;
        }
    }

    private async void tableContextMenuItemOpenInstallDestinationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (base.DataContext is not MainWindowViewModel viewModel || !IsPendingMainViewSection(GetCurrentMainViewOperationSection()))
            {
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
            if (targets.Count == 0)
            {
                return;
            }
            await viewModel.PendingPackages
                .OpenInstallDestinationForChartsAsync(targets);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemOpenInstallDestinationClick");
        }
    }

    private async void treeViewInstallPackageContextMenuOpenInstallDestinationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!(e.Source is MenuItem { Parent: ContextMenu { PlacementTarget: TreeViewItem { DataContext: ChartPackage dataContext } } })
                || base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            await viewModel.PendingPackages
                .OpenInstallDestinationForPackageAsync(dataContext);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "treeViewInstallPackageContextMenuOpenInstallDestinationClick");
        }
    }

    private void tableContextMenuItemOpenBMSFileClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetContextMenuRow(e.Source, out object row)
            || base.DataContext is not MainWindowViewModel viewModel
            || !GridRowResolver.TryGetChartOperationTarget(row, GetCurrentChartOperationSourceScope(), out ChartOperationTarget target))
        {
            return;
        }
        if (selectedChartContextMenuTerminals.SelectedChartExternalActions.CanExecute(
                target,
                SelectedChartExternalActionKind.OpenFile))
        {
            selectedChartContextMenuTerminals.SelectedChartExternalActions.Execute(target, SelectedChartExternalActionKind.OpenFile);
            e.Handled = true;
        }
    }

    private async void tableContextMenuItemOpenURLClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("datagrid_context_menu_open_url")
            || !TryGetContextMenuRow(e.Source, out object contextRow)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            await playlistWorkspaceTerminals.UrlAcquisition
                .RunPlaylistUrlActionAsync(GetEffectiveContextMenuRows(contextRow), isDiffUrl: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemOpenURLClick");
        }
    }

    private async void tableContextMenuItemOpenURLdiffClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("datagrid_context_menu_open_url_diff")
            || !TryGetContextMenuRow(e.Source, out object contextRow)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        try
        {
            await playlistWorkspaceTerminals.UrlAcquisition
                .RunPlaylistUrlActionAsync(GetEffectiveContextMenuRows(contextRow), isDiffUrl: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemOpenURLdiffClick");
        }
    }

    private async void tableContextMenuItemFindExternalPackageClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ShouldBlockStartupUiInteraction("datagrid_context_menu_find_external_package")
            || !TryGetContextMenuRow(e.Source, out object contextRow)
            || base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        await RunMainWindowPlaylistAcquisitionAsync(
            () => playlistWorkspaceTerminals.UrlAcquisition.RunExternalPackageLookupAsync(GetEffectiveContextMenuRows(contextRow)),
            nameof(tableContextMenuItemFindExternalPackageClick));
    }

    private List<object> GetEffectiveContextMenuRows(object contextRow)
    {
        if (contextRow == null)
        {
            return [];
        }
        List<object> selectedRows = GetSelectedGridRowsSnapshot();
        if (selectedRows.Any(row => ReferenceEquals(row, contextRow)))
        {
            return selectedRows;
        }
        return [contextRow];
    }

    private async void tableContextMenuItemOpenDocumentFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (e.Source is MenuItem { DataContext: string dataContext }
                && base.DataContext is MainWindowViewModel viewModel)
            {
                selectedChartContextMenuTerminals.SelectedChartExternalActions.OpenRelatedDocument(dataContext);
                e.Handled = true;
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemOpenDocumentFileClick");
        }
    }

    private void progressRowActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OperationProgressRow row })
        {
            progressStatusBarTerminals.Invoke(row.Action);
        }
    }



    /// <summary>
    /// 譜面ビューアの項目の表示時とクリック時で共通に使う、選択行ごとの候補を返します。
    /// 選択行があればその行数、なければ右クリックした行の1行で、譜面操作の対象へ解決できない行も対象外の1行として数えます。
    /// </summary>
    private List<ScoreViewerCandidate> ResolveScoreViewerCandidates(object contextRow)
    {
        List<object> rows = GetSelectedGridRowsSnapshot();
        if (rows.Count == 0 && contextRow != null)
        {
            rows.Add(contextRow);
        }
        ChartOperationSourceScope sourceScope = GetCurrentChartOperationSourceScope();
        return [.. rows.Select(row =>
            GridRowResolver.TryGetChartOperationTarget(row, sourceScope, out ChartOperationTarget target)
                ? ScoreViewerCandidate.FromChart(target.Chart)
                : ScoreViewerCandidate.NotTarget)];
    }

    /// <summary>譜面ビューアの項目の見出し・表示・可否を共通判定の結果に合わせます。表示するときは常に有効です。</summary>
    private static void ApplyScoreViewerMenuItem(MenuItem item, ScoreViewerMenuMode mode)
    {
        item.Header = mode == ScoreViewerMenuMode.Register
            ? BeMusicSeeker.Properties.Resources.Register_chart_with_viewer
            : BeMusicSeeker.Properties.Resources.Open_chart_viewer;
        item.Visibility = mode == ScoreViewerMenuMode.Hidden ? Visibility.Collapsed : Visibility.Visible;
        item.IsEnabled = mode != ScoreViewerMenuMode.Hidden;
    }

    private async void tableContextMenuItemRegisterBMSFileToScoreViwer(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out object row))
            {
                return;
            }
            List<ScoreViewerCandidate> candidates = ResolveScoreViewerCandidates(row);
            e.Handled = true;
            if (base.DataContext is MainWindowViewModel viewModel)
            {
                await selectedChartContextMenuTerminals.ScoreViewer.RunAsync(
                    candidates,
                    "tableContextMenuItemRegisterBMSFileToScoreViwer");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemRegisterBMSFileToScoreViwer");
        }
    }

    private async void tableContextMenuItemForceFileScanCheckSelectedCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out _))
            {
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.RunResourceHealthCheck);
            if (ChartResourceHealthRequest.TryCreate(targets, out ChartResourceHealthRequest request))
            {
                e.Handled = true;
                // 進捗と取消は共有の進捗行が担い、結果は実行の終端まで待って受け取ります。使用中・取消・未開始は報告しません。
                SelectedChartResourceHealthWorkflowResult result = await selectedChartContextMenuTerminals.SelectedChartResourceHealth.RescanAsync(request);
                if (!result.Succeeded && result.Failure != null)
                {
                    await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemForceFileScanCheckSelectedCharts");
                }
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemForceFileScanCheckSelectedCharts");
        }
    }

    private async void tableContextMenuRemoveInstallDestinationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out _))
            {
                return;
            }
            if (ShouldBlockChartPackageMutationInteraction("table_context_menu_remove_install_destination"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            bool isInstalledLocationRepair = IsFullScanMainViewSection(GetCurrentMainViewOperationSection());
            ChartOperationCapabilities capability = isInstalledLocationRepair
                ? ChartOperationCapabilities.RepairInstalledLocation
                : ChartOperationCapabilities.UpdateInstallDestination;
            List<ChartOperationTarget> targets = GetSelectedChartTargets(capability, isPendingSection: !isInstalledLocationRepair);
            if (targets.Count == 0)
            {
                return;
            }
            if (isInstalledLocationRepair)
            {
                if (RepairInstalledLocationRequest.TryCreate(targets, out RepairInstalledLocationRequest repairRequest))
                {
                    e.Handled = true;
                    await installedLocationRepairTerminal.ClearCorrectAsync(repairRequest);
                }
            }
            else
            {
                e.Handled = true;
                await ClearSelectedPendingChartsAsync(targets);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuRemoveInstallDestinationClick");
        }
    }

    private async void tableContextMenuSearchCorrectInstallationDirectoryChartsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out _))
            {
                return;
            }
            if (ShouldBlockChartPackageMutationInteraction("table_context_menu_search_correct_installation_directory"))
            {
                e.Handled = true;
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.RepairInstalledLocation);
            if (RepairInstalledLocationRequest.TryCreate(targets, out RepairInstalledLocationRequest request))
            {
                if (base.DataContext is not MainWindowViewModel viewModel)
                {
                    return;
                }
                e.Handled = true;
                await installedLocationRepairTerminal
                    .SearchCorrectAsync(request);
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuSearchCorrectInstallationDirectoryChartsClick");
        }
    }

    private async void tableContextMenuFixInstallationDirectoryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_fix_installation_directory"))
            {
                e.Handled = true;
                return;
            }
            if (!TryGetContextMenuRow(e.Source, out _))
            {
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.RepairInstalledLocation);
            if (!RepairInstalledLocationRequest.TryCreate(targets, out RepairInstalledLocationRequest request))
            {
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            await installedLocationRepairTerminal
                .FixInstalledLocationsAsync(request);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuFixInstallationDirectoryClick");
        }
    }

    private async void tableContextMenuItemDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        e.Handled = true;
        try
        {
            List<object> selectedRows = GetSelectedGridRowsSnapshot();
            var input = ScenarioUiOperationInput.Capture(viewModel, "playlist-entry-delete", [.. selectedRows]);
            Task operation = playlistWorkspaceTerminals.EntryRemoval.DeleteSelectedEntriesAsync(selectedRows);
            viewModel.PublishScenarioOperation(input, operation);
            await operation;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemDeleteEntryClick");
        }
    }

    private async void tableContextMenuItemForceFileScanCheckAllCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockStartupUiInteraction("datagrid_context_menu_full_scan_all_charts"))
            {
                e.Handled = true;
                return;
            }
            e.Handled = true;
            if (base.DataContext is not MainWindowViewModel viewModel
                || viewModel.MaintenanceRescanWorkflow == null)
            {
                return;
            }
            MaintenanceRescanStartResult result = await maintenanceRescanTerminal.RequestStartAsync();
            if (result.Status == MaintenanceRescanStartStatus.Failed && result.Failure != null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemForceFileScanCheckAllCharts");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemForceFileScanCheckAllCharts");
        }
    }

    private async void tableContextMenuItemRemoveChartInfoParseFailureClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out _) || !IsChartInfoParseErrorMainViewSection(GetCurrentMainViewOperationSection()))
            {
                return;
            }
            List<string> md5s = GetSelectedChartInfoParseFailureMd5s();
            if (base.DataContext is not MainWindowViewModel viewModel || md5s.Count == 0)
            {
                return;
            }
            ChartInfoParseFailureRemovalOperation operation = selectedChartContextMenuTerminals.ChartInfoParseFailureRemoval.BeginRemove(
                new ChartInfoParseFailureRemovalRequest(md5s));
            Exception acceptanceFailure = null;
            try
            {
                ChartInfoParseFailureRemovalAcceptance acceptance = await operation.Acceptance;
                if (acceptance.Accepted)
                {
                    e.Handled = true;
                }
            }
            catch (Exception exception) { acceptanceFailure = exception; }
            ChartInfoParseFailureRemovalResult result;
            try { result = await operation.Completion; }
            catch (Exception completionFailure)
            {
                if (acceptanceFailure != null) { throw new AggregateException(acceptanceFailure, completionFailure); }
                throw;
            }
            if (acceptanceFailure != null)
            {
                if (result.Status == ChartInfoParseFailureRemovalStatus.Failed && result.Failure != null)
                {
                    throw new AggregateException(acceptanceFailure, result.Failure);
                }
                ExceptionDispatchInfo.Capture(acceptanceFailure).Throw();
            }
            if (result.Status == ChartInfoParseFailureRemovalStatus.Failed && result.Failure != null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemRemoveChartInfoParseFailureClick");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemRemoveChartInfoParseFailureClick");
        }
    }

    private async void tableContextMenuItemAutoRenameFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_auto_rename_folder"))
            {
                e.Handled = true;
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.MoveInLibrary);
            e.Handled = true;
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            await folderAutoRenameTerminal.StartSelectedAsync(targets);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemAutoRenameFolderClick");
        }
    }

    private async void tableContextMenuItemRenameBMSFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_rename_invalid_extension"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            e.Handled = true;
            SelectedChartMutationResult result = await selectedChartContextMenuTerminals.SelectedChartMutation.RenameInvalidExtensionsAsync(
                new SelectedInvalidExtensionRenameRequest(
                    GetSelectedChartTargets(ChartOperationCapabilities.RenameInvalidExtension),
                    IsPendingMainViewSection(GetCurrentMainViewOperationSection())));
            if (!result.Succeeded && result.Failure != null
                && result.MutationReceipt == null && result.RemovalOutcome == null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemRenameBMSFileClick");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemRenameBMSFileClick");
        }
    }

    private async void tableContextMenuItemRemoveBMSFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_remove_chart"))
            {
                e.Handled = true;
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            MainViewOperationSection section = GetCurrentMainViewOperationSection();
            List<ChartOperationTarget> selectedTargets = GetSelectedChartTargets(IsPendingMainViewSection(section));
            TryGetContextMenuChartTarget(sender, e.Source, out ChartOperationTarget contextTarget);
            e.Handled = true;
            SelectedChartMutationResult result = await selectedChartContextMenuTerminals.SelectedChartMutation.DeleteAsync(
                new SelectedChartDeleteRequest(selectedTargets, contextTarget, section));
            if (!result.Succeeded && result.Failure != null
                && result.MutationReceipt == null && result.RemovalOutcome == null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemRemoveBMSFileClick");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemRemoveBMSFileClick");
        }
    }

    private async void tableContextMenuItemMoveFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ShouldBlockChartPackageMutationInteraction("datagrid_move_chart"))
            {
                e.Handled = true;
                return;
            }
            List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.MoveInLibrary);
            if (sender is not MenuItem menuItem)
            {
                return;
            }
            if (base.DataContext is not MainWindowViewModel viewModel
                || menuItem.DataContext is not string dstDir)
            {
                return;
            }
            e.Handled = true;
            SelectedChartMutationResult result = await selectedChartContextMenuTerminals.SelectedChartMutation.MoveAsync(
                new SelectedChartMoveRequest(targets, dstDir));
            if (!result.Succeeded && result.Failure != null
                && result.MutationReceipt == null && result.RemovalOutcome == null)
            {
                await NotifyMainWindowOperationFailureAsync(result.Failure, "tableContextMenuItemMoveFileClick");
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemMoveFileClick");
        }
    }

    /// <summary>文字コード再判定の項目のTagです。指定する文字コード名やマーク（空）とは区別します。</summary>
    private const string EncodingRedetectTag = "redetect";

    private async void fixEncodingSelectedBMS(object sender, RoutedEventArgs e)
    {
        try
        {
            if (e.Source is MenuItem menuItem && TryGetContextMenuRow(e.Source, out _))
            {
                // 文字コードの指定・マーク・再判定は同じ入口です。再判定の項目はTagに redetect を持ちます。
                string tag = menuItem.Tag?.ToString() ?? string.Empty;
                bool redetect = string.Equals(tag, EncodingRedetectTag, StringComparison.Ordinal);
                SelectedChartEncodingRequest request = new(
                    GetSelectedChartTargets(ChartOperationCapabilities.RunBmsEncodingFix),
                    redetect ? string.Empty : tag,
                    redetect);
                if (!request.HasTargets || base.DataContext is not MainWindowViewModel viewModel)
                {
                    return;
                }
                e.Handled = true;
                // 進捗と取消は共有の進捗行が担い、結果は実行の終端まで待って受け取ります。使用中・取消・未開始は報告しません。
                SelectedChartResourceHealthWorkflowResult result = await selectedChartContextMenuTerminals.SelectedChartEncoding.ApplyAsync(request);
                if (!result.Succeeded && result.Failure != null)
                {
                    await NotifyMainWindowOperationFailureAsync(result.Failure, "fixEncodingSelectedBMS");
                }
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "fixEncodingSelectedBMS");
        }
    }

    private async void ignoreFileScanCheckSelectedCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TryGetContextMenuRow(e.Source, out _))
            {
                if (base.DataContext is not MainWindowViewModel viewModel)
                {
                    return;
                }
                List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.RunResourceHealthCheck);
                if (ChartResourceHealthRequest.TryCreate(targets, out ChartResourceHealthRequest request))
                {
                    e.Handled = true;
                    SelectedChartResourceHealthWorkflowResult result = selectedChartContextMenuTerminals.SelectedChartResourceHealth.SetWarningsIgnored(request);
                    if (!result.Succeeded && result.Failure != null)
                    {
                        await NotifyMainWindowOperationFailureAsync(result.Failure, "ignoreFileScanCheckSelectedCharts");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "ignoreFileScanCheckSelectedCharts");
        }
    }

    private async void notIgnoredFileScanCheckSelectedCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            if (TryGetContextMenuRow(e.Source, out _))
            {
                if (base.DataContext is not MainWindowViewModel viewModel)
                {
                    return;
                }
                List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.RunResourceHealthCheck);
                if (ChartResourceHealthRequest.TryCreate(targets, out ChartResourceHealthRequest request))
                {
                    e.Handled = true;
                    SelectedChartResourceHealthWorkflowResult result = selectedChartContextMenuTerminals.SelectedChartResourceHealth.SetWarningsIgnored(request, unset: true);
                    if (!result.Succeeded && result.Failure != null)
                    {
                        await NotifyMainWindowOperationFailureAsync(result.Failure, "notIgnoredFileScanCheckSelectedCharts");
                    }
                }
            }
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "notIgnoredFileScanCheckSelectedCharts");
        }
    }

    private async void forceInstallSelectedPendingCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            await ForceInstallSelectedPendingChartsAsync(e);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "forceInstallSelectedPendingCharts");
        }
    }

    private async Task ForceInstallSelectedPendingChartsAsync(RoutedEventArgs e)
    {
        if (ShouldBlockChartPackageMutationInteraction("datagrid_force_install_pending"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(e.Source, out _))
        {
            return;
        }
        List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
        if (targets == null || targets.Count == 0)
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        e.Handled = true;
        await ForceInstallSelectedPendingChartsAsync(targets);
    }

    /// <summary>選択した実保留譜面の新規導入と必要表示を共用し、同じ実結果を返します。</summary>
    internal async Task<PendingPackageMutationResult> ForceInstallSelectedPendingChartsAsync(IReadOnlyList<ChartOperationTarget> targets)
    {
        var request = PendingInstallPackageOperationRequest.CreateForceInstall(targets);
        PackageCatalogSelectionPlan selectionPlan = treeViewItemInstallPending.IsSelected
            ? PackageCatalogSelectionPlan.None
            : CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                treeView.SelectedItem,
                "forceInstallSelectedPendingCharts");
        PendingPackageMutationResult result = await pendingInstallationTerminal.InstallPendingAsync(request);
        await pendingPackageMutationViewTerminal.ApplyAsync(
            result,
            PackageCatalogSection.Pending,
            MainViewUpdateMode.PendingInstallFolderSelected,
            "forceInstallSelectedPendingCharts",
            () => selectionPlan.ApplyWhenTrackedPackageLeft(this, ClearMainGridSelection));
        return result;
    }

    private async void manualInstallSelectedPendingCharts(object sender, RoutedEventArgs e)
    {
        try
        {
            await ManualInstallSelectedPendingChartsAsync(e);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "manualInstallSelectedPendingCharts");
        }
    }

    private async Task ManualInstallSelectedPendingChartsAsync(RoutedEventArgs e)
    {
        if (ShouldBlockChartPackageMutationInteraction("datagrid_manual_install_pending"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(e.Source, out _))
        {
            return;
        }
        List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
        if (targets == null || targets.Count == 0)
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel)
        {
            return;
        }
        e.Handled = true;
        await ManualInstallSelectedPendingChartsAsync(targets);
    }

    /// <summary>選択譜面の実導入と必要表示を共用し、拒否・失敗を含む同じ操作結果を呼出元へ返します。</summary>
    internal async Task<PendingPackageMutationResult> ManualInstallSelectedPendingChartsAsync(IReadOnlyList<ChartOperationTarget> targets)
    {
        var request = PendingInstallPackageOperationRequest.CreateManualInstall(targets);
        PackageCatalogSelectionPlan selectionPlan = treeViewItemInstallPending.IsSelected
            ? PackageCatalogSelectionPlan.None
            : CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                treeView.SelectedItem,
                "manualInstallSelectedPendingCharts");
        PendingPackageMutationResult result = await pendingInstallationTerminal.InstallPendingAsync(request);
        await pendingPackageMutationViewTerminal.ApplyAsync(
            result,
            PackageCatalogSection.Pending,
            MainViewUpdateMode.PendingInstallFolderSelected,
            "manualInstallSelectedPendingCharts",
            () => selectionPlan.ApplyWhenTrackedPackageLeft(this, ClearMainGridSelection));
        return result;
    }

    private async void searchInstallDestinationSelectedPendingCharts(object sender, RoutedEventArgs e)
    {
        await SearchInstallDestinationSelectedPendingChartsWithPolicyAsync(e, InstallEstimationCandidatePolicy.RelatedOnly);
    }

    private async void searchInstallDestinationSelectedPendingChartsKeepUnrelated(object sender, RoutedEventArgs e)
    {
        await SearchInstallDestinationSelectedPendingChartsWithPolicyAsync(e, InstallEstimationCandidatePolicy.KeepUnrelated);
    }

    /// <summary>一覧の通常・明示推定を同じ例外通知へ接続します。</summary>
    private async Task SearchInstallDestinationSelectedPendingChartsWithPolicyAsync(RoutedEventArgs e, InstallEstimationCandidatePolicy candidatePolicy)
    {
        try
        {
            await SearchInstallDestinationSelectedPendingChartsAsync(e, candidatePolicy);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "searchInstallDestinationSelectedPendingCharts");
        }
    }

    private async Task SearchInstallDestinationSelectedPendingChartsAsync(RoutedEventArgs e, InstallEstimationCandidatePolicy candidatePolicy)
    {
        if (ShouldBlockChartPackageMutationInteraction("datagrid_search_install_destination"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(e.Source, out _))
        {
            return;
        }
        List<ChartOperationTarget> targets = GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
        if (targets == null || targets.Count == 0)
        {
            return;
        }
        e.Handled = true;
        await SearchSelectedPendingChartsAsync(targets, candidatePolicy);
    }

    /// <summary>選択譜面の推定要求を作成し、既存の推定終端へ渡します。</summary>
    private Task SearchSelectedPendingChartsAsync(IReadOnlyList<ChartOperationTarget> targets, InstallEstimationCandidatePolicy candidatePolicy)
        => pendingInstallEstimationTerminal.SearchPendingAsync(
            PendingInstallDestinationSearchRequest.CreateInstallDestinationSearch(targets, candidatePolicy));

    /// <summary>選択譜面の導入先解除を、配置先修復と分離した保留用終端へ渡します。</summary>
    private Task ClearSelectedPendingChartsAsync(IReadOnlyList<ChartOperationTarget> targets)
        => PendingInstallDestinationClearRequest.TryCreate(targets, out PendingInstallDestinationClearRequest request)
            ? pendingInstallEstimationTerminal.ClearPendingAsync(request)
            : Task.CompletedTask;

    /// <summary>操作バーの実行時に、現在表示中の保留一覧と変更活動・選択を再確認します。</summary>
    private List<ChartOperationTarget> GetPendingInstallBarTargets(string action)
    {
        if (base.DataContext is not MainWindowViewModel viewModel
            || !viewModel.MainChartList.IsPendingInstallViewActive
            || viewModel.PlaylistWorkspace.IsPlaylistSummaryMode
            || viewModel.PlayHistory.IsViewActive
            || ShouldBlockChartPackageMutationInteraction(action))
        {
            return [];
        }
        return GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
    }

    private async void pendingInstallEstimateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            List<ChartOperationTarget> targets = GetPendingInstallBarTargets("pending_install_bar_estimate");
            if (targets.Count == 0) { return; }
            e.Handled = true;
            await SearchSelectedPendingChartsAsync(targets, InstallEstimationCandidatePolicy.RelatedOnly);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "pendingInstallEstimateClick");
        }
    }

    private async void pendingInstallExecuteClick(object sender, RoutedEventArgs e)
    {
        try
        {
            List<ChartOperationTarget> targets = GetPendingInstallBarTargets("pending_install_bar_install");
            if (targets.Count == 0) { return; }
            e.Handled = true;
            await ManualInstallSelectedPendingChartsAsync(targets);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "pendingInstallExecuteClick");
        }
    }

    private async void pendingInstallClearClick(object sender, RoutedEventArgs e)
    {
        try
        {
            List<ChartOperationTarget> targets = GetPendingInstallBarTargets("pending_install_bar_clear");
            if (targets.Count == 0) { return; }
            e.Handled = true;
            await ClearSelectedPendingChartsAsync(targets);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "pendingInstallClearClick");
        }
    }

    private async void tableContextMenuItemDeleteInstallPackagesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RemovePackageCatalogSelectionFromContextMenuAsync(e);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemDeleteInstallPackagesClick");
        }
    }

    private async Task RemovePackageCatalogSelectionFromContextMenuAsync(RoutedEventArgs e)
    {
        if (ShouldBlockChartPackageMutationInteraction("datagrid_delete_install_package_records"))
        {
            e.Handled = true;
            return;
        }
        if (!TryGetContextMenuRow(e.Source, out _))
        {
            return;
        }
        MainViewOperationSection section = GetCurrentMainViewOperationSection();
        bool isPendingSelected = IsPendingMainViewSection(section);
        bool isInstalledSelected = IsInstalledMainViewSection(section);
        if (!isPendingSelected && !isInstalledSelected)
        {
            return;
        }
        if (base.DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }
        if (!TryCreatePackageCatalogRemovalRequest(isPendingSelected, isInstalledSelected, out PackageCatalogRemovalRequest request))
        {
            return;
        }
        PackageCatalogSelectionPlan selectionPlan = request.IsPending
            ? CaptureNextSiblingOrRoot(
                treeViewItemInstallPending,
                treeView.SelectedItem,
                "tableContextMenuItemDeleteInstallPackagesClick")
            : CaptureNextSiblingOrRoot(
                newlyInstalledTreeViewItem,
                treeView.SelectedItem,
                "tableContextMenuItemDeleteInstallPackagesClick");
        Task<PackageCatalogMutationResult> operation = packageCatalogTerminal.RemoveSelectionAsync(request);
        if (operation.Status == TaskStatus.RanToCompletion)
        {
            PackageCatalogMutationResult immediateResult = operation.GetAwaiter().GetResult();
            if (!immediateResult.Succeeded && !immediateResult.ShouldApplyView)
            {
                await ObservePackageCatalogMutationAsync(
                    operation,
                    "tableContextMenuItemDeleteInstallPackagesClick");
                return;
            }
        }
        e.Handled = true;
        PackageCatalogMutationResult result = await ObservePackageCatalogMutationAsync(
            operation,
            "tableContextMenuItemDeleteInstallPackagesClick", reportFailure: false);
        await ApplyPackageCatalogMutationViewAsync(
            viewModel,
            result,
            selectionPlan,
            request.IsPending ? treeViewItemInstallPending : newlyInstalledTreeViewItem,
            request.Section,
            request.IsPending
                ? MainViewUpdateMode.PendingInstallFolderSelected
                : MainViewUpdateMode.NewlyInstalledFolderSelected,
            "tableContextMenuItemDeleteInstallPackagesClick",
            ClearMainGridSelection);
    }

    private bool TryCreatePackageCatalogRemovalRequest(bool isPendingSelected, bool isInstalledSelected, out PackageCatalogRemovalRequest request)
    {
        request = null;
        if (isPendingSelected)
        {
            List<ChartOperationTarget> selectedPendingTargets = GetSelectedChartTargets(ChartOperationCapabilities.UpdateInstallDestination, isPendingSection: true);
            if (selectedPendingTargets.Count == 0)
            {
                return false;
            }

            request = PackageCatalogRemovalRequest.CreatePending(selectedPendingTargets);
            return true;
        }
        if (isInstalledSelected)
        {
            List<ChartOperationTarget> selectedInstalledTargets = GetSelectedChartTargets(ChartOperationCapabilities.None);
            if (selectedInstalledTargets.Count == 0)
            {
                return false;
            }

            request = PackageCatalogRemovalRequest.CreateInstalled(selectedInstalledTargets);
            return true;
        }

        return false;
    }

    private async void TableContextMenuItemChartPropertiesClick(object sender, RoutedEventArgs e)
    {
        string chartPath = null;
        try
        {
            if (IsShellClosingOrClosed() || !TryGetContextMenuRow(e.Source, out object row))
            {
                return;
            }
            ChartOperationSourceScope scope = GetCurrentChartOperationSourceScope();
            List<ChartOperationTarget> targets = GetSelectedChartTargets(scope);
            if (targets.Count == 0 && GridRowResolver.TryGetChartOperationTarget(row, scope, out ChartOperationTarget rowTarget))
            {
                targets.Add(rowTarget);
            }
            ChartOperationTarget target = ChartPropertiesViewModel.ResolveTarget(targets);
            if (target == null)
            {
                return;
            }
            e.Handled = true;
            chartPath = target.Chart.Path;
            chartPropertiesWindowManager.Open(target.Chart, ChartPropertiesViewModel.CapturePlacement(target));
        }
        catch (Exception exception)
        {
            string route = nameof(TableContextMenuItemChartPropertiesClick) + ": path=" + chartPath;
            if (IsShellClosingOrClosed())
            {
                TryLogMainWindowFailure(exception, route);
            }
            else
            {
                await NotifyMainWindowOperationFailureAsync(exception, route);
            }
        }
    }

    private async void tableContextMenuItemConvertToAudioFileClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryGetContextMenuRow(e.Source, out _)
                || base.DataContext is not MainWindowViewModel viewModel)
            {
                return;
            }
            SelectedChartAudioConversionRequest request = new(
                GetSelectedChartTargets(ChartOperationCapabilities.ConvertToAudio));
            if (!request.HasTargets)
            {
                return;
            }
            e.Handled = true;
            await selectedChartContextMenuTerminals.SelectedChartAudioConversion.RunAsync(request);
        }
        catch (Exception exception)
        {
            await NotifyMainWindowOperationFailureAsync(exception, "tableContextMenuItemConvertToAudioFileClick");
        }
    }

    private async void playlistTableDrop(object sender, DragEventArgs e)
    {
        treeViewItemInstantStoryBoardPlaylistTable.Stop(this);
        treeViewItemInstantStoryBoardPlaylistTable.Children.Clear();
        TreeViewItem hitItem = e.OriginalSource is FrameworkElement source
            ? WPFUtil.FindVisualParent<TreeViewItem>(source)
            : null;
        if (hitItem != null)
        {
            hitItem.Background = Brushes.Transparent;
        }
        // OSファイルはバブル先のWindow_Dropが一度だけ導入受付へ渡します。
        if (!IsPlaylistDropCandidateDrag(e.Data, out List<object> selectedRows))
        {
            return;
        }
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var viewModel = base.DataContext as MainWindowViewModel;
        if (sender is not TreeViewItem treeViewItem)
        {
            return;
        }
        if (viewModel == null || treeViewItem.DataContext is not BMSTable table || table.is_external_sync)
        {
            return;
        }
        if (hitItem == null)
        {
            return;
        }
        PlaylistFolderNode targetFolder;
        if (!TryGetPlaylistFolderNode(hitItem.DataContext, out PlaylistFolderNode folderNode))
        {
            targetFolder = null;
        }
        else
        {
            if (folderNode.IsSpecial)
            {
                return;
            }
            targetFolder = folderNode;
        }
        if (!viewModel.PlaylistWorkspace.CanAcceptDrop(selectedRows, table, targetFolder))
        {
            return;
        }
        e.Effects = DragDropEffects.Copy;
        try
        {
            var input = ScenarioUiOperationInput.Capture(viewModel, "playlist-drop", [.. selectedRows], table, targetFolder);
            Task operation = viewModel.PlaylistWorkspace.AddRowsToFolderAsync(selectedRows, table, targetFolder);
            viewModel.PublishScenarioOperation(input, operation);
            await operation;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Task.FromException(exception).ObserveFault("playlistTableDrop");
        }
    }

    private void playlistTableDragOver(object sender, DragEventArgs e)
    {
        if (!IsPlaylistDropCandidateDrag(e.Data, out List<object> selectedRows))
        {
            return;
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (sender is not TreeViewItem { DataContext: BMSTable table })
        {
            return;
        }
        TreeViewItem treeViewItem2 = WPFUtil.FindVisualParent<TreeViewItem>((FrameworkElement)e.OriginalSource);
        PlaylistFolderNode targetFolder = null;
        if (treeViewItem2 != null
            && (!TryGetPlaylistFolderNode(treeViewItem2.DataContext, out targetFolder) || !targetFolder.IsSpecial)
            && (base.DataContext as MainWindowViewModel)?.PlaylistWorkspace.CanAcceptDrop(selectedRows, table, targetFolder) == true)
        {
            e.Effects = DragDropEffects.Copy;
        }
    }

    private void playlistTableDragEnter(object sender, DragEventArgs e)
    {
        if (!IsPlaylistDropCandidateDrag(e.Data, out List<object> selectedRows))
        {
            return;
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (sender is not TreeViewItem tviTable)
        {
            return;
        }
        TreeViewItem treeViewItem = WPFUtil.FindVisualParent<TreeViewItem>((FrameworkElement)e.OriginalSource);
        if (treeViewItem == null || tviTable.DataContext is not BMSTable bMSTable)
        {
            return;
        }
        PlaylistFolderNode targetFolder = null;
        if ((!TryGetPlaylistFolderNode(treeViewItem.DataContext, out targetFolder) || !targetFolder.IsSpecial)
            && (base.DataContext as MainWindowViewModel)?.PlaylistWorkspace.CanAcceptDrop(selectedRows, bMSTable, targetFolder) == true)
        {
            e.Effects = DragDropEffects.Copy;
            treeViewItem.Background = SystemColors.HighlightBrush;
        }
        if (!TryGetPlaylistFolderNode(treeViewItem.DataContext, out _) && !tviTable.IsExpanded)
        {
            var booleanAnimationUsingKeyFrames = new BooleanAnimationUsingKeyFrames();
            Storyboard.SetTargetProperty(booleanAnimationUsingKeyFrames, new PropertyPath(TreeViewItem.IsExpandedProperty));
            Storyboard.SetTarget(booleanAnimationUsingKeyFrames, tviTable);
            booleanAnimationUsingKeyFrames.KeyFrames.Add(new DiscreteBooleanKeyFrame(true, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.0))));
            booleanAnimationUsingKeyFrames.FillBehavior = FillBehavior.Stop;
            booleanAnimationUsingKeyFrames.Completed += delegate
            {
                tviTable.IsExpanded = true;
            };
            treeViewItemInstantStoryBoardPlaylistTable.Children.Add(booleanAnimationUsingKeyFrames);
            treeViewItemInstantStoryBoardPlaylistTable.Begin(this, isControllable: true);
        }
    }

    private static bool IsPlaylistDropCandidateDrag(IDataObject dataObject, out List<object> selectedRows)
    {
        selectedRows = null;
        return CustomTableDataTransfer.HasRowDragKind(dataObject, CustomTableRowDragKind.PlaylistDropCandidateRows)
            && CustomTableDataTransfer.TryGetSelectedRows(dataObject, out selectedRows);
    }

    private void playlistTableDragLeave(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (sender is not TreeViewItem treeViewItem)
        {
            return;
        }
        TreeViewItem treeViewItem2 = WPFUtil.FindVisualParent<TreeViewItem>((FrameworkElement)e.OriginalSource);
        if (treeViewItem2 != null && treeViewItem.DataContext is BMSTable bMSTable)
        {
            if (!bMSTable.is_external_sync && (!TryGetPlaylistFolderNode(treeViewItem2.DataContext, out PlaylistFolderNode folderNode) || !folderNode.IsSpecial))
            {
                treeViewItem2.Background = Brushes.Transparent;
            }
            if (!TryGetPlaylistFolderNode(treeViewItem2.DataContext, out _))
            {
                treeViewItemInstantStoryBoardPlaylistTable.Stop(this);
                treeViewItemInstantStoryBoardPlaylistTable.Children.Clear();
            }
        }
    }

    private void RestorePlaybackSurfaceAndFocusTable()
    {
        if (IsShellClosingOrClosed())
        {
            return;
        }
        try
        {
            playbackPanelView.RestoreSelectedSurface();
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != readPlaybackForegroundWindow())
            {
                return;
            }

            // 開始通知内で一度だけ復帰し、後発の検索・セル編集へ古い要求を持ち越しません。
            requestPlaybackKeyboardFocus(customTableView);
        }
        catch (Exception exception)
        {
            TryLogMainWindowFailure(exception, "playback surface restoration and focus");
        }
    }

    private void dialogIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement overlayDialog && (bool)e.NewValue)
        {
            activeOverlayDialog = overlayDialog;
        }
        if (!(bool)e.NewValue && (bool)e.OldValue)
        {
            if (ReferenceEquals(activeOverlayDialog, sender))
            {
                activeOverlayDialog = null;
            }
            playbackPanelView.RestoreSelectedSurface();
        }
    }

    private TreeViewItem _lastSelectedTreeViewItem;
    private bool _isCrossTreeDeselecting = false;

    /// <summary>
    /// 左ツリーで選択中の項目と、選択項目の祖先の項目を仮想化の再利用対象から外します。
    /// WPFは項目の入れ物を再利用するとき選択状態を保存・復元せず入れ物へ残すため、フォーカスの無い選択項目が画面外へ出ると、
    /// 再利用先の無関係な項目に選択の背景色が付きます。フォーカスを持つ項目を再利用しない既存の挙動を、選択中の項目へ広げます。
    /// 再利用の通知は項目を所有するItemsControlにだけ届くため、XAMLでデータ項目を生成する段ごとに接続します。
    /// </summary>
    private void treeSelectionCleanUpVirtualizedItem(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.UIElement is TreeViewItem item
            && (item.IsSelected || _lastSelectedTreeViewItem is { IsSelected: true } selected && item.IsAncestorOf(selected)))
        {
            e.Cancel = true;
        }
    }

    private void gridTreePane_TreeViewItemSelected(object sender, RoutedEventArgs e)
    {
        TreeViewItem tvi = e.OriginalSource as TreeViewItem ?? e.Source as TreeViewItem;
        if (tvi != null && tvi.IsSelected)
        {
            if (_lastSelectedTreeViewItem != null && _lastSelectedTreeViewItem != tvi)
            {
                _isCrossTreeDeselecting = true;
                _lastSelectedTreeViewItem.IsSelected = false;
                _isCrossTreeDeselecting = false;
            }
            _lastSelectedTreeViewItem = tvi;
            TreeSelectionSection previousSection = _currentTreeSelectionSection;
            _currentTreeSelectionSection = ResolveTreeSelectionSection(tvi);
            if (previousSection != _currentTreeSelectionSection)
            {
                Ribbit.Logging.NLogWrapper.FileLogger?.Info("tree_selection_section_changed section=" + _currentTreeSelectionSection + " header=" + tvi.Header);
            }
        }
    }

    private void treeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (sender is TreeView treeView)
        {
            e.Handled = true;
            if (e.NewValue == null && !_isCrossTreeDeselecting)
            {
                _currentTreeSelectionSection = TreeSelectionSection.None;
            }
            var viewModel = base.DataContext as MainWindowViewModel;
            bool isManualInteraction = treeView.IsKeyboardFocusWithin || treeView.IsMouseOver;
            if (!_isCrossTreeDeselecting && e.NewValue == null && e.OldValue != null && e.OldValue is BMSTable
                && (viewModel?.PlaylistWorkspace?.IsPlaylistUpdating ?? false) && !isManualInteraction)
            {
                if (!treeView.SelectTreeViewItemSearchedByDataContext(e.OldValue))
                {
                    var table = (BMSTable)e.OldValue;
                    bool restoredByHeader = treeView.SelectTreeViewItemSearchedByHeader(table.name);
                    NLogWrapper.FileLogger?.Info("playlist_selection_restore fallback_by_header=" + restoredByHeader + " table=" + table.name);
                }
            }
        }
    }

    private TreeSelectionSection ResolveTreeSelectionSection(TreeViewItem selectedTreeViewItem)
    {
        if (selectedTreeViewItem == null)
        {
            return TreeSelectionSection.None;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, treeViewItemInstallPending))
        {
            return TreeSelectionSection.InstallPending;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, newlyInstalledTreeViewItem))
        {
            return TreeSelectionSection.InstallInstalled;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, treeViewItemPlaylist))
        {
            return TreeSelectionSection.Playlist;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, treeViewItemPlayHistory))
        {
            return TreeSelectionSection.PlayHistory;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, treeViewItemFullScanCheck))
        {
            return TreeSelectionSection.FullScanCheck;
        }
        if (IsSameOrDescendantOf(selectedTreeViewItem, treeViewItemChartInfoParseError))
        {
            return TreeSelectionSection.ChartInfoParseError;
        }
        return TreeSelectionSection.Other;
    }

    private static bool IsSameOrDescendantOf(TreeViewItem targetTreeViewItem, TreeViewItem ancestorTreeViewItem)
    {
        if (targetTreeViewItem == null || ancestorTreeViewItem == null)
        {
            return false;
        }
        DependencyObject current = targetTreeViewItem;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestorTreeViewItem))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }
        return false;
    }




}
