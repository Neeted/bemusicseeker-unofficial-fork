using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using Livet;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaylistWorkspaceViewModel
{
    private const string PlaylistSummaryBulkProgressSource = "playlist_summary_bulk";


    private readonly Func<Lr2ConfigOwner> getLr2Config;
    private readonly Action<string> summaryBulkWarningLog;
    private PlaylistSummaryBulkEditDialogViewModel activeSummaryBulkEditDialog;

    internal PlaylistSummaryBulkEditDialogViewModel ActiveSummaryBulkEditDialog => activeSummaryBulkEditDialog;
    internal bool IsCustomFolderOutputEnabled => GetCustomFolderOutputSettings().OperationModeLR2DB;

    /// <summary>短期Pの下で要求と正本集合を一度捕捉し、一意な現行IDを初出の選択順に解決して画面を準備します。</summary>
    internal PlaylistSummaryBulkEditDialogViewModel OpenSummaryBulkEditDialog(IEnumerable<PlaylistSummaryRow> rows)
    {
        BMSPlaylist store = GetPlaylistStore();
        // 受付の競合は、副作用なしで案内します。
        if (!TryEnterPlaylistMutationAdmission(store, out IDisposable admission))
        {
            NotifyPlaylistBusyRejection("playlist summary bulk edit busy notification");
            return null;
        }
        using IDisposable accepted = admission;
        if (!CanOpenPlaylistEditDialog)
        {
            NotifyPlaylistBusyRejection("playlist summary bulk edit busy notification");
            return null;
        }
        BMSTable[] requested = rows?.Select(row => row?.TableRef).ToArray() ?? [];
        if (requested.Length == 0) { return null; }
        List<BMSTable> resolvedTables = ResolveCurrentPlaylistTables(store, requested);
        if (resolvedTables == null) { return null; }
        activeSummaryBulkEditDialog = new PlaylistSummaryBulkEditDialogViewModel(
            this, resolvedTables.Select(table => new PlaylistSummaryRow { TableRef = table }));
        return activeSummaryBulkEditDialog;
    }

    // 一覧全件を選んでも、同じ正本の構成を各表のために走査し直しません。
    private static List<BMSTable> ResolveCurrentPlaylistTables(BMSPlaylist store, IReadOnlyList<BMSTable> requested)
    {
        if (requested.Count == 0) { return []; }
        BMSTable[] currentTables = CapturePlaylistSummaryCurrentTables(store);
        var currentById = new Dictionary<int, BMSTable>();
        foreach (BMSTable currentTable in currentTables)
        {
            if (currentTable?.playlist_id is int id && !currentById.TryAdd(id, currentTable))
            {
                // 同じ参照が二重登録されていても、永続IDが一意でなければ解決しません。
                currentById[id] = null;
            }
        }
        var resolvedTables = new List<BMSTable>();
        var resolvedReferences = new HashSet<BMSTable>(ReferenceEqualityComparer.Instance);
        HashSet<BMSTable> currentWithoutId = null;
        foreach (BMSTable requestedTable in requested)
        {
            if (requestedTable == null) { return null; }
            BMSTable currentTable;
            if (requestedTable.playlist_id is int id)
            {
                currentById.TryGetValue(id, out currentTable);
            }
            else
            {
                currentWithoutId ??= currentTables.Where(table => table is { playlist_id: null })
                    .ToHashSet<BMSTable>(ReferenceEqualityComparer.Instance);
                currentWithoutId.TryGetValue(requestedTable, out currentTable);
            }
            if (currentTable == null) { return null; }
            if (resolvedReferences.Add(currentTable)) { resolvedTables.Add(currentTable); }
        }
        return resolvedTables;
    }

    // P取得後、差分抽出や外部取得より先に全対象を検証します。旧編集値を同IDの新参照へ移しません。
    private List<BMSTable> CaptureCurrentPlaylistSummaryTargets(
        BMSPlaylist store, IEnumerable<PlaylistSummaryRow> rows, BMSPlaylist expectedStore = null)
    {
        var requested = rows?.ToList();
        if ((expectedStore != null && !ReferenceEquals(store, expectedStore))
            || requested == null || requested.Count == 0)
        {
            throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Msg_invalid_setting);
        }
        var currentReferences = new HashSet<BMSTable>(CapturePlaylistSummaryCurrentTables(store), ReferenceEqualityComparer.Instance);
        if (requested.Any(row => row?.TableRef == null || !currentReferences.Contains(row.TableRef)))
        {
            throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Msg_invalid_setting);
        }
        return requested.Select(row => row.TableRef).Distinct<BMSTable>(ReferenceEqualityComparer.Instance).ToList();
    }

    // P内の一要求で正本集合を一度だけ捕捉し、対象件数に応じた全件再走査を避けます。
    private static BMSTable[] CapturePlaylistSummaryCurrentTables(BMSPlaylist store)
    {
        store.AcquireReaderLockBMSTables();
        try { return store.BMSTables?.ToArray() ?? []; }
        finally { store.FreeReaderLockBMSTables(); }
    }

    internal void CloseSummaryBulkEditDialog(PlaylistSummaryBulkEditDialogViewModel dialog)
    {
        if (ReferenceEquals(activeSummaryBulkEditDialog, dialog))
        {
            activeSummaryBulkEditDialog = null;
        }
    }

    internal IReadOnlyList<PlaylistCustomFolderOutputBaseOption> CreatePlaylistCustomFolderOutputBaseOptionsForCurrentSettings(
        bool includeNoChange = false)
    {
        CustomFolderOutputSettingsSnapshot settings = GetCustomFolderOutputSettings();
        return PlaylistCustomFolderOutputBaseOptions.Create(
            settings.LR2CustomFolderOutputBaseDir,
            CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(settings.LR2CustomFolderAdditionalOutputBaseDirs),
            includeNoChange);
    }

    private CustomFolderOutputSettingsSnapshot GetCustomFolderOutputSettings()
    {
        return customFolderOutputSettingsProvider()
            ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");
    }

    // 集約編集のXML書込みも、他のセクションが確定した最新の登録を基にします。

    // 属性の旧値は編集入口が所有し、保存境界の失敗だけで戻します。確定後の出力失敗は保存済み値を保ちます。
    private static void PersistPlaylistSummaryHeaderChanges(Action persist, Action restore)
    {
        try { persist(); }
        catch (Exception exception) when (exception is not PlaylistMutationPostCommitException)
        {
            restore();
            throw;
        }
    }

    /// <summary>
    /// 一括編集の操作を、通知の収集先の内側で実行します。操作がPを取得し解放した後に、集めた通知をまとめて表示するよう依頼します。
    /// </summary>
    /// <returns>受付を取得して処理した（変更なしを含む）場合は true。受付（P）の競合で拒否した場合は、案内済みの副作用なしの拒否として false。</returns>
    private Task<bool> RunWithBulkEditNoticesAsync(Func<Task<bool>> operation)
        => RunWithOperationNoticesAsync(getPlaylistStore(), "playlist summary bulk edit notification", operation, warnStoppedOutputs: true);

    private void RunPlaylistSummaryBulkOperation(Action operation, string routeName)
    {
        if (operation == null)
        {
            return;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using PlaylistOperationNotificationOwner.OperationNotificationSession notificationSession = tables.OperationNotificationOwner.BeginSession();
        try
        {
            RunPlaylistSummaryBulkOperationWithinSession(operation);
        }
        finally
        {
            PublishPlaylistOperationNotificationReceipt(notificationSession, routeName);
        }
    }

    private void RunPlaylistSummaryBulkOperationWithinSession(Action operation)
    {
        if (operation == null)
        {
            return;
        }
        BeginPlaylistSyncProgressOperation(PlaylistSummaryBulkProgressSource);
        bool progressEnded = false;
        try
        {
            try
            {
                operation();
            }
            finally
            {
                progressEnded = true;
                EndPlaylistSyncProgressOperation(PlaylistSummaryBulkProgressSource);
            }
        }
        finally
        {
            if (!progressEnded)
            {
                progressEnded = true;
                EndPlaylistSyncProgressOperation(PlaylistSummaryBulkProgressSource);
            }
        }
    }

    private void RequestPlaylistSummaryRefresh(
        string reason,
        bool rebuildAsync = true)
    {
        PublishPlaylistCatalogChanged();
        RequestPlaylistSummaryDataRefresh(
            reason,
            rebuildAsync);
    }

    private void LogPlaylistSummaryBulkWarning(string message)
    {
        summaryBulkWarningLog(message ?? string.Empty);
    }

    private string ResolvePlaylistSummaryCustomFolderOutputDirectory(
        BMSTable bmsTable,
        string routeName,
        CustomFolderOutputSettingsSnapshot settings = null)
    {
        try
        {
            settings ??= GetCustomFolderOutputSettings();
            return BMSPlaylist.GetCustomFolderOutputDirectory(
                bmsTable,
                settings.LR2CustomFolderOutputBaseDir,
                settings.LR2CustomFolderOutputBaseDirRootType,
                settings.LR2CustomFolderAdditionalOutputBaseDirs);
        }
        catch (ArgumentNullException)
        {
            NotifyOperation(PlaylistOperationNotices.InvalidOutputDirectory(), routeName);
            throw;
        }
    }

    public sealed class PlaylistSummaryBulkBooleanOption
    {
        public PlaylistSummaryBulkBooleanOption(string label, bool? value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }

        public bool? Value { get; }
    }

    public sealed class PlaylistSummaryCustomFolderOutputPatch
    {
        public bool? AllSongsFolder { get; set; }

        public bool? UserFolder { get; set; }

        public bool? LevelFolder { get; set; }

        public bool? AlphabetFolder { get; set; }

        public bool? ClearFolder { get; set; }

        public bool? DJLevelFolder { get; set; }

        public bool? CategoryAllFolder { get; set; }

        public bool? OtherFolder { get; set; }

        public bool? RandomFolder { get; set; }

        public bool? BpmSortFolder { get; set; }

        public bool? BpSortFolder { get; set; }

        public bool? PlayCountSortFolder { get; set; }

        public bool? LastPlaySortFolder { get; set; }

        internal IEnumerable<KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>> Enumerate()
        {
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder, AllSongsFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.UserFolder, UserFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.LevelFolder, LevelFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.AlphabetFolder, AlphabetFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.ClearFolder, ClearFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.DJLevelFolder, DJLevelFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.CategoryAllFolder, CategoryAllFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.OtherFolder, OtherFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.RandomFolder, RandomFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.BpmSortFolder, BpmSortFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.BpSortFolder, BpSortFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.PlayCountSortFolder, PlayCountSortFolder);
            yield return new KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?>(LR2SongDBExtended.playlist.CustomFolderType.LastPlaySortFolder, LastPlaySortFolder);
        }
    }

    /// <summary>
    /// Selects which playlist header fields should be initialized from external playlist metadata.
    /// </summary>
    public sealed class PlaylistSummaryExternalPropertyInitializationOptions
    {
        public bool Name { get; set; }

        public bool Symbol { get; set; }

        public bool CompatPrefix { get; set; }

        public bool OutputDirectory { get; set; }

        public bool HasAnySelection => Name || Symbol || CompatPrefix || OutputDirectory;
    }

    /// <summary>
    /// Holds edit state for applying one operation to multiple playlist summary rows.
    /// </summary>
    public partial class PlaylistSummaryBulkEditDialogViewModel : ViewModel
    {
        private readonly PlaylistWorkspaceViewModel ownerWorkspace;

        private readonly IReadOnlyList<PlaylistSummaryRow> targetRows;

        private readonly IReadOnlyList<BMSTable> targetTables;

        private bool? _outputAllSongsFolder;

        private bool? _outputUserFolder;

        private bool? _outputLevelFolder;

        private bool? _outputAlphabetFolder;

        private bool? _outputClearFolder;

        private bool? _outputDJLevelFolder;

        private bool? _outputCategoryAllFolder;

        private bool? _outputOtherFolder;

        private bool? _outputRandomFolder;

        private bool? _outputBpmSortFolder;

        private bool? _outputBpSortFolder;

        private bool? _outputPlayCountSortFolder;

        private bool? _outputLastPlaySortFolder;

        private PlaylistSummaryBulkBooleanOption _rootFolderOption;

        private PlaylistSummaryBulkBooleanOption _externalSyncOption;

        private PlaylistSummaryBulkBooleanOption _bmtOutputOption;

        private PlaylistCustomFolderOutputBaseOption _outputBaseOption;

        private bool _initializeNameFromExternal;

        private bool _initializeSymbolFromExternal;

        private bool _initializeCompatPrefixFromExternal;

        private bool _initializeOutputDirectoryFromExternal;

        public PlaylistSummaryBulkEditDialogViewModel(PlaylistWorkspaceViewModel owner, IEnumerable<PlaylistSummaryRow> rows)
        {
            ownerWorkspace = owner ?? throw new ArgumentNullException(nameof(owner));
            targetStore = ownerWorkspace.GetPlaylistStore();
            targetRows = rows?
                .Where(row => row?.TableRef != null)
                .GroupBy(row => row.TableRef)
                .Select(group => group.First())
                .ToList()
                ?? [];
            targetTables = [.. targetRows.Select(row => row.TableRef).Distinct()];
            NoChangeOption = new PlaylistSummaryBulkBooleanOption(BeMusicSeeker.Properties.Resources.Playlist_summary_bulk_no_change, null);
            OnOption = new PlaylistSummaryBulkBooleanOption(BeMusicSeeker.Properties.Resources.Playlist_summary_bulk_on, true);
            OffOption = new PlaylistSummaryBulkBooleanOption(BeMusicSeeker.Properties.Resources.Playlist_summary_bulk_off, false);
            BulkBooleanOptions = [NoChangeOption, OnOption, OffOption];
            _rootFolderOption = NoChangeOption;
            _externalSyncOption = NoChangeOption;
            _bmtOutputOption = NoChangeOption;
            OutputBaseOptions = ownerWorkspace.CreatePlaylistCustomFolderOutputBaseOptionsForCurrentSettings(includeNoChange: true);
            _outputBaseOption = OutputBaseOptions.FirstOrDefault(option => option.IsNoChange) ?? OutputBaseOptions.FirstOrDefault();
            ReloadCustomFolderOutputStates();
        }

        internal PlaylistWorkspaceViewModel OwnerWorkspace => ownerWorkspace;

        private readonly BMSPlaylist targetStore;

        public bool IsCustomFolderOutputEnabled => ownerWorkspace.IsCustomFolderOutputEnabled;

        public IReadOnlyList<PlaylistSummaryBulkBooleanOption> BulkBooleanOptions { get; }

        public PlaylistSummaryBulkBooleanOption NoChangeOption { get; }

        public PlaylistSummaryBulkBooleanOption OnOption { get; }

        public PlaylistSummaryBulkBooleanOption OffOption { get; }

        public IReadOnlyList<PlaylistCustomFolderOutputBaseOption> OutputBaseOptions { get; }

        public int TargetCount => targetTables.Count;

        public bool IsLevelFolderBulkApplicable => targetTables.Any(table => table.entry_type != LR2SongDBExtended.playlist.EntryUnitType.Folder);

        public bool? OutputAllSongsFolder
        {
            get => _outputAllSongsFolder;
            set => SetCustomFolderState(ref _outputAllSongsFolder, value, nameof(OutputAllSongsFolder));
        }

        public bool? OutputUserFolder
        {
            get => _outputUserFolder;
            set => SetCustomFolderState(ref _outputUserFolder, value, nameof(OutputUserFolder));
        }

        public bool? OutputLevelFolder
        {
            get => _outputLevelFolder;
            set => SetCustomFolderState(ref _outputLevelFolder, value, nameof(OutputLevelFolder));
        }

        public bool? OutputAlphabetFolder
        {
            get => _outputAlphabetFolder;
            set => SetCustomFolderState(ref _outputAlphabetFolder, value, nameof(OutputAlphabetFolder));
        }

        public bool? OutputClearFolder
        {
            get => _outputClearFolder;
            set => SetCustomFolderState(ref _outputClearFolder, value, nameof(OutputClearFolder));
        }

        public bool? OutputDJLevelFolder
        {
            get => _outputDJLevelFolder;
            set => SetCustomFolderState(ref _outputDJLevelFolder, value, nameof(OutputDJLevelFolder));
        }

        public bool? OutputCategoryAllFolder
        {
            get => _outputCategoryAllFolder;
            set => SetCustomFolderState(ref _outputCategoryAllFolder, value, nameof(OutputCategoryAllFolder));
        }

        public bool? OutputOtherFolder
        {
            get => _outputOtherFolder;
            set => SetCustomFolderState(ref _outputOtherFolder, value, nameof(OutputOtherFolder));
        }

        public bool? OutputRandomFolder
        {
            get => _outputRandomFolder;
            set => SetCustomFolderState(ref _outputRandomFolder, value, nameof(OutputRandomFolder));
        }

        public bool? OutputBpmSortFolder
        {
            get => _outputBpmSortFolder;
            set => SetCustomFolderState(ref _outputBpmSortFolder, value, nameof(OutputBpmSortFolder));
        }

        public bool? OutputBpSortFolder
        {
            get => _outputBpSortFolder;
            set => SetCustomFolderState(ref _outputBpSortFolder, value, nameof(OutputBpSortFolder));
        }

        public bool? OutputPlayCountSortFolder
        {
            get => _outputPlayCountSortFolder;
            set => SetCustomFolderState(ref _outputPlayCountSortFolder, value, nameof(OutputPlayCountSortFolder));
        }

        public bool? OutputLastPlaySortFolder
        {
            get => _outputLastPlaySortFolder;
            set => SetCustomFolderState(ref _outputLastPlaySortFolder, value, nameof(OutputLastPlaySortFolder));
        }

        public bool CanApplyCustomFolderOutput => BuildCustomFolderOutputPatch().Enumerate().Any(item => item.Value.HasValue);

        public PlaylistSummaryBulkBooleanOption RootFolderOption
        {
            get => _rootFolderOption;
            set
            {
                if (_rootFolderOption != value)
                {
                    _rootFolderOption = value ?? NoChangeOption;
                    RaisePropertyChanged(nameof(RootFolderOption));
                    RaisePropertyChanged(nameof(CanApplyRootFolder));
                }
            }
        }

        public bool CanApplyRootFolder => RootFolderOption?.Value.HasValue == true;

        public PlaylistSummaryBulkBooleanOption ExternalSyncOption
        {
            get => _externalSyncOption;
            set
            {
                if (_externalSyncOption != value)
                {
                    _externalSyncOption = value ?? NoChangeOption;
                    RaisePropertyChanged(nameof(ExternalSyncOption));
                    RaisePropertyChanged(nameof(CanApplyExternalSync));
                }
            }
        }

        public bool CanApplyExternalSync => ExternalSyncOption?.Value.HasValue == true;

        public PlaylistSummaryBulkBooleanOption BmtOutputOption
        {
            get => _bmtOutputOption;
            set
            {
                if (_bmtOutputOption != value)
                {
                    _bmtOutputOption = value ?? NoChangeOption;
                    RaisePropertyChanged(nameof(BmtOutputOption));
                    RaisePropertyChanged(nameof(CanApplyBmtOutput));
                }
            }
        }

        public bool CanApplyBmtOutput => BmtOutputOption?.Value.HasValue == true;

        public PlaylistCustomFolderOutputBaseOption OutputBaseOption
        {
            get => _outputBaseOption;
            set
            {
                if (_outputBaseOption != value)
                {
                    _outputBaseOption = value ?? OutputBaseOptions.FirstOrDefault(option => option.IsNoChange);
                    RaisePropertyChanged(nameof(OutputBaseOption));
                    RaisePropertyChanged(nameof(CanApplyOutputBase));
                }
            }
        }

        public bool CanApplyOutputBase => OutputBaseOption != null && !OutputBaseOption.IsNoChange;

        public bool InitializeNameFromExternal
        {
            get => _initializeNameFromExternal;
            set => SetExternalInitializationState(ref _initializeNameFromExternal, value, nameof(InitializeNameFromExternal));
        }

        public bool InitializeSymbolFromExternal
        {
            get => _initializeSymbolFromExternal;
            set => SetExternalInitializationState(ref _initializeSymbolFromExternal, value, nameof(InitializeSymbolFromExternal));
        }

        public bool InitializeCompatPrefixFromExternal
        {
            get => _initializeCompatPrefixFromExternal;
            set => SetExternalInitializationState(ref _initializeCompatPrefixFromExternal, value, nameof(InitializeCompatPrefixFromExternal));
        }

        public bool InitializeOutputDirectoryFromExternal
        {
            get => _initializeOutputDirectoryFromExternal;
            set => SetExternalInitializationState(ref _initializeOutputDirectoryFromExternal, value, nameof(InitializeOutputDirectoryFromExternal));
        }

        public bool CanApplyExternalPropertyInitialization => BuildExternalPropertyInitializationOptions().HasAnySelection;

        public void ReloadCustomFolderOutputStates()
        {
            OutputAllSongsFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.AllSongsFolder);
            OutputUserFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.UserFolder);
            OutputLevelFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.LevelFolder);
            OutputAlphabetFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.AlphabetFolder);
            OutputClearFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.ClearFolder);
            OutputDJLevelFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.DJLevelFolder);
            OutputCategoryAllFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.CategoryAllFolder);
            OutputOtherFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.OtherFolder);
            OutputRandomFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.RandomFolder);
            OutputBpmSortFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.BpmSortFolder);
            OutputBpSortFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.BpSortFolder);
            OutputPlayCountSortFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.PlayCountSortFolder);
            OutputLastPlaySortFolder = ResolvePlaylistSummaryCustomFolderOutputState(targetTables, LR2SongDBExtended.playlist.CustomFolderType.LastPlaySortFolder);
            RaisePropertyChanged(nameof(IsLevelFolderBulkApplicable));
        }

        /// <summary>カスタムフォルダの一括保存と必要な出力の実終端を返します。</summary>
        public Task<bool> ApplyCustomFolderOutputTypesAsync()
        {
            return ownerWorkspace.ApplyPlaylistSummaryCustomFolderOutputTypes(targetRows, BuildCustomFolderOutputPatch(), targetStore);
        }

        /// <summary>root指定の一括保存と必要な出力の実終端を返します。未変更なら処理しません。</summary>
        public Task<bool> ApplyRootFolderAsync()
        {
            if (RootFolderOption?.Value is bool value)
            {
                return ownerWorkspace.ApplyPlaylistSummaryFlags(targetRows, isRootFolder: value, expectedStore: targetStore);
            }
            return Task.FromResult(true);
        }

        public void ResetRootFolderOption()
        {
            RootFolderOption = NoChangeOption;
        }

        /// <summary>外部同期指定の一括保存と必要な出力の実終端を返します。未変更なら処理しません。</summary>
        public Task<bool> ApplyExternalSyncAsync()
        {
            if (ExternalSyncOption?.Value is bool value)
            {
                return ownerWorkspace.ApplyPlaylistSummaryExternalSync(targetRows, value, expectedStore: targetStore);
            }
            return Task.FromResult(true);
        }

        /// <summary>
        /// 外部同期の一括適用の確認を出す前に、受付（P）の可否を検査します。競合する見込みなら副作用なしで案内し、trueを返します（確認は出しません）。
        /// </summary>
        public bool RejectExternalSyncApplyIfPlaylistBusy()
            => ownerWorkspace.RejectIfPlaylistBusyBeforeConfirmation("playlist summary bulk external sync busy notification");

        public void ResetExternalSyncOption()
        {
            ExternalSyncOption = NoChangeOption;
        }

        /// <summary>BMT指定の一括保存と必要な出力の実終端を返します。未変更なら処理しません。</summary>
        public Task<bool> ApplyBmtOutputAsync()
        {
            if (BmtOutputOption?.Value is bool value)
            {
                return ownerWorkspace.ApplyPlaylistSummaryBmtOutput(targetRows, value, targetStore);
            }
            return Task.FromResult(true);
        }

        public void ResetBmtOutputOption()
        {
            BmtOutputOption = NoChangeOption;
        }

        /// <summary>出力先の一括保存と必要な出力の実終端を返します。未変更なら処理しません。</summary>
        public Task<bool> ApplyOutputBaseAsync()
        {
            if (OutputBaseOption != null && !OutputBaseOption.IsNoChange)
            {
                return ownerWorkspace.ApplyPlaylistSummaryOutputBase(targetRows, OutputBaseOption.BaseName, expectedStore: targetStore);
            }
            return Task.FromResult(true);
        }

        public void ResetOutputBaseOption()
        {
            OutputBaseOption = OutputBaseOptions.FirstOrDefault(option => option.IsNoChange) ?? OutputBaseOptions.FirstOrDefault();
        }

        public Task<bool> ApplyExternalPropertyInitializationAsync()
        {
            return ownerWorkspace.ApplyPlaylistSummaryExternalPropertyInitializationAsync(targetRows, BuildExternalPropertyInitializationOptions(), expectedStore: targetStore);
        }

        public void ResetExternalPropertyInitializationOptions()
        {
            InitializeNameFromExternal = false;
            InitializeSymbolFromExternal = false;
            InitializeCompatPrefixFromExternal = false;
            InitializeOutputDirectoryFromExternal = false;
        }

        private PlaylistSummaryCustomFolderOutputPatch BuildCustomFolderOutputPatch()
        {
            return new PlaylistSummaryCustomFolderOutputPatch
            {
                AllSongsFolder = OutputAllSongsFolder,
                UserFolder = OutputUserFolder,
                LevelFolder = OutputLevelFolder,
                AlphabetFolder = OutputAlphabetFolder,
                ClearFolder = OutputClearFolder,
                DJLevelFolder = OutputDJLevelFolder,
                CategoryAllFolder = OutputCategoryAllFolder,
                OtherFolder = OutputOtherFolder,
                RandomFolder = OutputRandomFolder,
                BpmSortFolder = OutputBpmSortFolder,
                BpSortFolder = OutputBpSortFolder,
                PlayCountSortFolder = OutputPlayCountSortFolder,
                LastPlaySortFolder = OutputLastPlaySortFolder
            };
        }

        private void SetCustomFolderState(ref bool? storage, bool? value, string propertyName)
        {
            if (storage != value)
            {
                storage = value;
                RaisePropertyChanged(propertyName);
                RaisePropertyChanged(nameof(CanApplyCustomFolderOutput));
            }
        }

        private PlaylistSummaryExternalPropertyInitializationOptions BuildExternalPropertyInitializationOptions()
        {
            return new PlaylistSummaryExternalPropertyInitializationOptions
            {
                Name = InitializeNameFromExternal,
                Symbol = InitializeSymbolFromExternal,
                CompatPrefix = InitializeCompatPrefixFromExternal,
                OutputDirectory = InitializeOutputDirectoryFromExternal
            };
        }

        private void SetExternalInitializationState(ref bool storage, bool value, string propertyName)
        {
            if (storage != value)
            {
                storage = value;
                RaisePropertyChanged(propertyName);
                RaisePropertyChanged(nameof(CanApplyExternalPropertyInitialization));
            }
        }
    }

    internal static bool IsPlaylistSummaryCustomFolderOutputEffectiveEnabled(BMSTable table, LR2SongDBExtended.playlist.CustomFolderType type)
    {
        if (table == null)
        {
            return false;
        }
        if (type == LR2SongDBExtended.playlist.CustomFolderType.LevelFolder
            && table.entry_type == LR2SongDBExtended.playlist.EntryUnitType.Folder)
        {
            return false;
        }
        return LR2SongDBExtended.playlist.IsCustomFolderTypeEnabled(table.ignore_folder_output, type);
    }

    internal static bool? ResolvePlaylistSummaryCustomFolderOutputState(IEnumerable<BMSTable> tables, LR2SongDBExtended.playlist.CustomFolderType type)
    {
        if (tables == null)
        {
            return null;
        }
        bool? state = null;
        bool hasValue = false;
        foreach (BMSTable table in tables.Where(table => table != null))
        {
            bool enabled = IsPlaylistSummaryCustomFolderOutputEffectiveEnabled(table, type);
            if (!hasValue)
            {
                state = enabled;
                hasValue = true;
            }
            else if (state != enabled)
            {
                return null;
            }
        }
        return hasValue ? state : null;
    }

    internal static LR2SongDBExtended.playlist.CustomFolderType ApplyPlaylistSummaryCustomFolderOutputPatchToMask(BMSTable table, LR2SongDBExtended.playlist.CustomFolderType currentMask, PlaylistSummaryCustomFolderOutputPatch patch)
    {
        if (table == null)
        {
            throw new ArgumentNullException(nameof(table));
        }
        if (patch == null)
        {
            throw new ArgumentNullException(nameof(patch));
        }
        LR2SongDBExtended.playlist.CustomFolderType mask = currentMask;
        foreach (KeyValuePair<LR2SongDBExtended.playlist.CustomFolderType, bool?> item in patch.Enumerate())
        {
            if (!item.Value.HasValue)
            {
                continue;
            }
            if (item.Key == LR2SongDBExtended.playlist.CustomFolderType.LevelFolder
                && table.entry_type == LR2SongDBExtended.playlist.EntryUnitType.Folder)
            {
                mask |= LR2SongDBExtended.playlist.CustomFolderType.LevelFolder;
                continue;
            }
            if (item.Value.Value)
            {
                mask &= ~item.Key;
            }
            else
            {
                mask |= item.Key;
            }
        }
        if (table.entry_type == LR2SongDBExtended.playlist.EntryUnitType.Folder)
        {
            mask |= LR2SongDBExtended.playlist.CustomFolderType.LevelFolder;
        }
        return mask;
    }

    private sealed class PlaylistSummaryExternalPropertyInitializationChange
    {
        public BMSTable Table { get; set; }

        public BMSTable ExternalTable { get; set; }

        public string OriginalName { get; set; }

        public string OriginalSymbol { get; set; }

        public string OriginalCompatPrefix { get; set; }

        public string OriginalOutputDir { get; set; }

        public string DesiredName { get; set; }

        public string DesiredSymbol { get; set; }

        public string DesiredCompatPrefix { get; set; }

        public string DesiredOutputDir { get; set; }

        public bool RequiresCompatiblePrefixRewrite => !string.Equals(OriginalCompatPrefix ?? string.Empty, DesiredCompatPrefix ?? string.Empty, StringComparison.Ordinal);

        public bool HeaderChanged =>
            !string.Equals(OriginalName ?? string.Empty, DesiredName ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(OriginalSymbol ?? string.Empty, DesiredSymbol ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(OriginalCompatPrefix ?? string.Empty, DesiredCompatPrefix ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(BMSTable.NormalizeOutputDirectoryName(OriginalOutputDir) ?? string.Empty, BMSTable.NormalizeOutputDirectoryName(DesiredOutputDir) ?? string.Empty, StringComparison.Ordinal);

        public bool BmtProjectionChanged =>
            !string.Equals(OriginalName ?? string.Empty, DesiredName ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(OriginalSymbol ?? string.Empty, DesiredSymbol ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(OriginalCompatPrefix ?? string.Empty, DesiredCompatPrefix ?? string.Empty, StringComparison.Ordinal);

        public bool CustomFolderHeaderProjectionChanged =>
            !string.Equals(OriginalName ?? string.Empty, DesiredName ?? string.Empty, StringComparison.Ordinal);

        public string EffectiveOutputDirBefore => BMSTable.ResolveOutputDirectoryName(OriginalName, OriginalOutputDir);

        public string EffectiveOutputDirAfter => BMSTable.ResolveOutputDirectoryName(DesiredName, DesiredOutputDir);
    }

    /// <summary>外部属性をDB確定後に採用します。確定後の出力故障でもguard解放後に概要・候補・通知の終端を一度試し、最初の操作原因を保持します。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryExternalPropertyInitializationAsync(IEnumerable<PlaylistSummaryRow> rows, PlaylistSummaryExternalPropertyInitializationOptions options, CancellationToken cancellationToken = default, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryExternalPropertyInitializationAsyncCore(rows, options, cancellationToken, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryExternalPropertyInitializationAsyncCore(IEnumerable<PlaylistSummaryRow> rows, PlaylistSummaryExternalPropertyInitializationOptions options, CancellationToken cancellationToken = default, BMSPlaylist expectedStore = null)
    {
        if (rows == null || options?.HasAnySelection != true)
        {
            return true;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(tables, "playlist_summary_edit", "playlist summary bulk edit busy notification");
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        await RunWithSavedHeaderPresentationAsync(async () =>
        {
            List<BMSTable> targetTables = CaptureCurrentPlaylistSummaryTargets(tables, rows, expectedStore);
            CustomFolderOutputSettingsSnapshot settings = customFolderOutputSettingsProvider()
                ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");

            const string reason = "playlist_summary_external_property_initialization";
            bool headersCommitted = false;
            bool playlistTablesReaderLockHeld = false;
            bool playlistKeywordValueCandidatesChanged = false;
            Exception operationFailure = null;
            Exception headerNotificationFailure = null;
            using PlaylistOperationNotificationOwner.OperationNotificationSession notificationSession = tables.OperationNotificationOwner.BeginSession();
            BeginPlaylistSyncProgressOperation(PlaylistSummaryBulkProgressSource);
            try
            {
                UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, targetTables.Count, string.Empty);
                List<PlaylistExternalSyncOwner.PlaylistExternalTableLoadResult> loadResults = await tables.ExternalSyncOwner.LoadExternalTableSnapshotsAsync(
                    targetTables,
                    inheritLocalTableProperties: false,
                    UpdatePlaylistSummaryExternalPropertyInitializationLoadProgress,
                    reason,
                    cancellationToken, initialImport: false).ConfigureAwait(false);
                UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, loadResults.Count, string.Empty);

                List<PlaylistSummaryExternalPropertyInitializationChange> pendingChanges = [];
                int inspectedLoadResultCount = 0;
                foreach (PlaylistExternalSyncOwner.PlaylistExternalTableLoadResult result in loadResults)
                {
                    inspectedLoadResultCount++;
                    BMSTable table = result?.SourceTable;
                    BMSTable externalTable = result?.ExternalTable;
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(inspectedLoadResultCount, loadResults.Count, table?.name ?? string.Empty);
                    if (result?.Succeeded != true || table == null || externalTable == null)
                    {
                        continue;
                    }
                    if (options.Name && string.IsNullOrWhiteSpace(externalTable.name))
                    {
                        LogPlaylistSummaryBulkWarning("playlist_summary_external_property_initialization_skipped reason=blank_external_name table=" + (table.name ?? string.Empty) + " uri=" + result.Uri);
                        continue;
                    }

                    string originalName = table.name ?? string.Empty;
                    string originalSymbol = table.symbol ?? string.Empty;
                    string originalCompatPrefix = table.compat_prefix ?? string.Empty;
                    string originalOutputDir = table.output_dir;
                    string desiredName = options.Name ? externalTable.name : table.name;
                    string desiredSymbol = options.Symbol ? (externalTable.symbol ?? string.Empty) : table.symbol;
                    string desiredCompatPrefix = options.CompatPrefix ? (externalTable.compat_prefix ?? string.Empty) : table.compat_prefix;
                    string desiredOutputDir = options.OutputDirectory ? null : table.output_dir;

                    var change = new PlaylistSummaryExternalPropertyInitializationChange
                    {
                        Table = table,
                        ExternalTable = externalTable,
                        OriginalName = originalName,
                        OriginalSymbol = originalSymbol,
                        OriginalCompatPrefix = originalCompatPrefix,
                        OriginalOutputDir = originalOutputDir,
                        DesiredName = desiredName ?? string.Empty,
                        DesiredSymbol = desiredSymbol ?? string.Empty,
                        DesiredCompatPrefix = desiredCompatPrefix ?? string.Empty,
                        DesiredOutputDir = desiredOutputDir
                    };
                    if (!change.HeaderChanged
                        && string.Equals(change.EffectiveOutputDirBefore ?? string.Empty, change.EffectiveOutputDirAfter ?? string.Empty, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (change.RequiresCompatiblePrefixRewrite)
                    {
                        tables.EnsurePlaylistEntriesLoaded(table, "ApplyPlaylistSummaryExternalPropertyInitialization.ValidateCompatiblePrefix");
                        using (table.ReaderWriterLock.GetReaderGuard())
                        {
                            if (!table.CanRewriteCompatibleFolderPrefix(change.OriginalCompatPrefix, change.DesiredCompatPrefix))
                            {
                                LogPlaylistSummaryBulkWarning("playlist_summary_external_property_initialization_skipped reason=compatible_prefix_collision table=" + (table.name ?? string.Empty) + " uri=" + result.Uri);
                                continue;
                            }
                        }
                    }
                    pendingChanges.Add(change);
                }
                if (pendingChanges.Count == 0)
                {
                    return;
                }

                tables.AcquireReaderLockBMSTables();
                playlistTablesReaderLockHeld = true;
                List<PlaylistSummaryExternalPropertyInitializationChange> acceptedChanges =
                    FilterPlaylistSummaryExternalPropertyInitializationOutputConflicts(pendingChanges, settings);
                if (acceptedChanges.Count == 0)
                {
                    return;
                }
                // 以後の生存確認は同じPとaggregateの保存区間が担います。確定後通知へcollection readerを持ち越しません。
                tables.FreeReaderLockBMSTables();
                playlistTablesReaderLockHeld = false;
                playlistKeywordValueCandidatesChanged = acceptedChanges.Any(change =>
                    !string.Equals(change.OriginalName, change.DesiredName, StringComparison.Ordinal));

                var outputDirPathBeforeByTable = new Dictionary<BMSTable, string>();
                var outputBaseDirPathBeforeByTable = new Dictionary<BMSTable, string>();
                var wasRootFolderBeforeByTable = new Dictionary<BMSTable, bool>();
                // 操作前に衝突していた表の旧配置は未知として扱い、共有している可能性のある旧先を移行・整理に渡しません。集合は一度だけ求めます。
                IReadOnlySet<BMSTable> collidingBefore = tables.FindCollidingOutputTables(settings);
                var entryChangedTables = new List<BMSTable>();
                var outputChangedTables = new List<BMSTable>();
                var headerOnlyTables = new List<BMSTable>();
                var sameOutputReOutputTables = new List<BMSTable>();
                var bmtProjectionTables = new List<BMSTable>();
                var headerEdits = new Dictionary<BMSTable, PlaylistHeaderEdit>();
                var folderMaps = new Dictionary<BMSTable, IReadOnlyDictionary<string, string>>();
                for (int changeIndex = 0; changeIndex < acceptedChanges.Count; changeIndex++)
                {
                    PlaylistSummaryExternalPropertyInitializationChange change = acceptedChanges[changeIndex];
                    BMSTable table = change.Table;
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(changeIndex + 1, acceptedChanges.Count, table?.name ?? string.Empty);
                    string beforeEffectiveOutputDir = change.EffectiveOutputDirBefore;
                    string afterEffectiveOutputDir = change.EffectiveOutputDirAfter;
                    bool outputDirChanged = !string.Equals(beforeEffectiveOutputDir ?? string.Empty, afterEffectiveOutputDir ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    if (outputDirChanged && !collidingBefore.Contains(table))
                    {
                        CapturePlaylistSummaryOutputDirectoryBefore(
                            table,
                            beforeEffectiveOutputDir,
                            outputDirPathBeforeByTable,
                            outputBaseDirPathBeforeByTable,
                            wasRootFolderBeforeByTable,
                            settings);
                    }

                    bool entryFolderProjectionChanged = false;
                    IReadOnlyDictionary<string, string> rewrittenFolders = null;
                    if (change.RequiresCompatiblePrefixRewrite)
                    {
                        tables.EnsurePlaylistEntriesLoaded(table, "ApplyPlaylistSummaryExternalPropertyInitialization.RewriteCompatiblePrefix");
                        using (table.ReaderWriterLock.GetReaderGuard())
                        {
                            rewrittenFolders = table.CreateValidatedCompatibleFolderPrefixRewriteMap(change.OriginalCompatPrefix, change.DesiredCompatPrefix);
                            entryFolderProjectionChanged = rewrittenFolders.Count > 0;
                        }
                        folderMaps[table] = rewrittenFolders;
                    }

                    PlaylistHeaderFields fields = PlaylistHeaderFields.None;
                    if (change.OriginalName != change.DesiredName) { fields |= PlaylistHeaderFields.Name; }
                    if (change.OriginalSymbol != change.DesiredSymbol) { fields |= PlaylistHeaderFields.Symbol; }
                    if (change.RequiresCompatiblePrefixRewrite) { fields |= PlaylistHeaderFields.CompatPrefix; }
                    if (options.OutputDirectory) { fields |= PlaylistHeaderFields.OutputDirectory; }
                    headerEdits[table] = new PlaylistHeaderEdit
                    {
                        Fields = fields,
                        Name = change.DesiredName,
                        Symbol = change.DesiredSymbol,
                        CompatPrefix = change.DesiredCompatPrefix,
                        OutputDirectory = options.OutputDirectory ? null : change.DesiredOutputDir
                    };

                    if (entryFolderProjectionChanged)
                    {
                        entryChangedTables.Add(table);
                    }
                    if (outputDirChanged)
                    {
                        outputChangedTables.Add(table);
                    }
                    if (!entryFolderProjectionChanged && !outputDirChanged)
                    {
                        headerOnlyTables.Add(table);
                    }
                    if (!outputDirChanged && (entryFolderProjectionChanged || change.CustomFolderHeaderProjectionChanged))
                    {
                        sameOutputReOutputTables.Add(table);
                    }
                    if (change.BmtProjectionChanged || entryFolderProjectionChanged)
                    {
                        bmtProjectionTables.Add(table);
                    }
                }

                List<BMSTable> entryChangedTableList = [.. entryChangedTables.Distinct()];
                try
                {
                    tables.CommitPlaylistHeaderEdits(headerEdits, authority);
                    headersCommitted = true;
                }
                catch (PlaylistMutationPostCommitException failure)
                {
                    headersCommitted = true;
                    headerNotificationFailure = failure.InnerException ?? failure;
                }
                foreach (PlaylistSummaryExternalPropertyInitializationChange change in acceptedChanges)
                {
                    if (folderMaps.TryGetValue(change.Table, out IReadOnlyDictionary<string, string> map))
                    { RemapCurrentPlaylistDetailFolderSelection(change.Table, map); }
                }
                if (entryChangedTableList.Count > 0)
                {
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, entryChangedTableList.Count, string.Empty);
                    foreach (BMSTable table in entryChangedTableList)
                    {
                        PublishEntriesChanged(table, refreshSummaryIfVisible: false);
                    }
                }
                if (outputChangedTables.Count > 0)
                {
                    RunPlaylistSummaryBulkOperationWithinSession(
                        () =>
                        {
                            UpdatePlaylistSummaryCustomFolderOutputProgress(0, outputChangedTables.Count, CustomFolderProgressDetail.ForTable(string.Empty));
                            tables.MigrateCustomFolderOutputDirectoriesAndCommitHeadersToDB(
                                outputChangedTables,
                                outputDirPathBeforeByTable,
                                reason,
                                UpdatePlaylistSummaryCustomFolderOutputProgress,
                                wasRootFolderBeforeByTable,
                                outputBaseDirPathBeforeByTable: outputBaseDirPathBeforeByTable,
                                settings: settings, capability: authority);
                        });
                    UpdatePlaylistSummaryRootOutputDirectoriesAfterExternalInitialization(
                        outputChangedTables,
                        outputDirPathBeforeByTable,
                        settings);
                }
                List<BMSTable> sameOutputReOutputTableList = [.. sameOutputReOutputTables.Distinct()];
                bool sameOutputReOutputCommitted = sameOutputReOutputTableList.Count > 0 && settings.OperationModeLR2DB;
                if (sameOutputReOutputCommitted)
                {
                    RunPlaylistSummaryBulkOperationWithinSession(
                        () =>
                        {
                            UpdatePlaylistSummaryCustomFolderOutputProgress(0, sameOutputReOutputTableList.Count, CustomFolderProgressDetail.ForTable(string.Empty));
                            tables.ReOutputCustomFoldersAndCommitHeadersToDB(
                                sameOutputReOutputTableList,
                                reason,
                                UpdatePlaylistSummaryCustomFolderOutputProgress,
                                settings, authority);
                        });
                }
                List<BMSTable> headerOnlyCommitTables = [.. (sameOutputReOutputCommitted
                ? headerOnlyTables.Except(sameOutputReOutputTables)
                : headerOnlyTables).Distinct()];
                if (headerOnlyCommitTables.Count > 0)
                {
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, headerOnlyCommitTables.Count, string.Empty);
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(headerOnlyCommitTables.Count, headerOnlyCommitTables.Count, string.Empty);
                }
                // Pが正本の変更を防ぐため、同期のmodel保護を出力の非同期待機へ持ち越しません。
                if (playlistTablesReaderLockHeld)
                {
                    tables.FreeReaderLockBMSTables();
                    playlistTablesReaderLockHeld = false;
                }
                if (bmtProjectionTables.Count > 0)
                {
                    UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, bmtProjectionTables.Distinct().Count(), string.Empty);
                    await tables.BmtOutput.ExportTablesAsync(bmtProjectionTables.Distinct(), reason, authority);
                }
                UpdatePlaylistSummaryExternalPropertyInitializationProgress(0, 0, string.Empty);
                if (headerNotificationFailure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(headerNotificationFailure).Throw(); }
            }
            catch (Exception failure)
            {
                operationFailure = headerNotificationFailure ?? failure;
                if (headerNotificationFailure != null && !ReferenceEquals(headerNotificationFailure, failure))
                {
                    TryLogPlaylistDropSecondaryFailure(failure, "playlist_summary_external_property_initialization_post_commit_failure");
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(headerNotificationFailure).Throw();
                }
                throw;
            }
            finally
            {
                // 準備済み候補ではなくDB確定を根拠にする。出力失敗時も正本の値を公開し、別owner/UIへmodel guardを持ち越さない。
                if (playlistTablesReaderLockHeld)
                {
                    tables.FreeReaderLockBMSTables();
                    playlistTablesReaderLockHeld = false;
                }
                Exception completionFailure = null;
                void CompletePresentation(Action complete)
                {
                    try { complete(); }
                    catch (Exception failure)
                    {
                        if (operationFailure == null && completionFailure == null) { completionFailure = failure; }
                        else { TryLogPlaylistDropSecondaryFailure(failure, "playlist_summary_external_property_initialization_completion_failure"); }
                    }
                }
                if (headersCommitted)
                {
                    // catalogと検索候補を公開し、現在行のheaderは共通配送の終端へ委ねます。
                    CompletePresentation(PublishPlaylistCatalogChanged);

                    if (playlistKeywordValueCandidatesChanged) { CompletePresentation(DispatchPlaylistKeywordValueCandidatesChanged); }
                }
                CompletePresentation(() => EndPlaylistSyncProgressOperation(PlaylistSummaryBulkProgressSource));
                CompletePresentation(() => PublishPlaylistOperationNotificationReceipt(
                    notificationSession,
                    "playlist summary external property initialization notification"));
                if (completionFailure != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(completionFailure).Throw(); }
            }
        }).ConfigureAwait(false);
        return true;
    }

    private void UpdatePlaylistSummaryExternalPropertyInitializationLoadProgress(PlaylistSyncProgressSnapshot snapshot)
    {
        if (snapshot?.IsActive == true)
        {
            ReportPlaylistSyncProgress(snapshot, PlaylistSummaryBulkProgressSource,
                PlaylistSyncProgressKind.ExternalPropertyInitialization);
        }
    }

    private void UpdatePlaylistSummaryExternalPropertyInitializationProgress(int completedTableCount, int totalTableCount, string currentTableName)
    {
        ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            Source = PlaylistSummaryBulkProgressSource,
            IsActive = true,
            TotalTableCount = totalTableCount,
            CompletedTableCount = completedTableCount,
            CurrentTableName = currentTableName ?? string.Empty,
            Kind = PlaylistSyncProgressKind.ExternalPropertyInitialization
        });
    }

    private List<PlaylistSummaryExternalPropertyInitializationChange> FilterPlaylistSummaryExternalPropertyInitializationOutputConflicts(
        IReadOnlyList<PlaylistSummaryExternalPropertyInitializationChange> pendingChanges,
        CustomFolderOutputSettingsSnapshot settings)
    {
        if (pendingChanges == null || pendingChanges.Count == 0)
        {
            return [];
        }
        bool operationModeLR2DB = settings?.OperationModeLR2DB == true;
        // 名前を変える対象は、いずれかの表の現在の名前と、先に受理した対象の新しい名前を避けます。
        // 除外した対象と、同じ操作で名前が変わる対象の旧名も残すため、名前の入替えは受理しません。
        var reservedNames = new HashSet<string>(
            GetPlaylistStore().BMSTables.Where(table => table?.name != null).Select(table => table.name), StringComparer.Ordinal);
        // 除外した表は旧配置に残るため、受理するごとに現在の最終集合を置き換えます。
        // 配置が変わる表だけが他の表と重なる場合に除外し、配置が変わらない表同士の保存済みの衝突は問いません。
        Dictionary<BMSTable, string> finalDirectories = operationModeLR2DB
            ? GetPlaylistStore().BMSTables.Where(table => !string.IsNullOrWhiteSpace(table.Output_dir)).ToDictionary(table => table,
                table => ManagedPlaylistOutputPlacement.Resolve(table, settings))
            : [];
        var acceptedChanges = new List<PlaylistSummaryExternalPropertyInitializationChange>();
        foreach (PlaylistSummaryExternalPropertyInitializationChange change in pendingChanges)
        {
            bool nameChanged = !string.Equals(change.OriginalName, change.DesiredName, StringComparison.Ordinal);
            if (nameChanged && reservedNames.Contains(change.DesiredName))
            {
                LogPlaylistSummaryBulkWarning("playlist_summary_external_property_initialization_skipped reason=duplicate_name table=" + change.Table.name);
                continue;
            }
            if (!operationModeLR2DB)
            {
                if (nameChanged) { reservedNames.Add(change.DesiredName); }
                acceptedChanges.Add(change);
                continue;
            }
            if (string.IsNullOrWhiteSpace(change.EffectiveOutputDirAfter)) { continue; }
            string candidate = ManagedPlaylistOutputPlacement.Resolve(change.DesiredName, change.DesiredOutputDir,
                change.Table.custom_folder_output_base_name, change.Table.is_root_folder, settings);
            var before = finalDirectories.Select(item => new ManagedPlaylistOutputPlacement.Placement(item.Key, item.Value)).ToList();
            var after = finalDirectories.Select(item => new ManagedPlaylistOutputPlacement.Placement(item.Key,
                ReferenceEquals(item.Key, change.Table) ? candidate : item.Value)).ToList();
            if (!finalDirectories.ContainsKey(change.Table)) { after.Add(new(change.Table, candidate)); }
            if (ManagedPlaylistOutputPlacement.IsEditRejected(before, after))
            {
                LogPlaylistSummaryBulkWarning("playlist_summary_external_property_initialization_skipped reason=overlapping_output_dir table=" + change.Table.name);
                continue;
            }
            finalDirectories[change.Table] = candidate;
            if (nameChanged) { reservedNames.Add(change.DesiredName); }
            acceptedChanges.Add(change);
        }
        return acceptedChanges;
    }

    private static void CapturePlaylistSummaryOutputDirectoryBefore(
        BMSTable table,
        string effectiveOutputDirBefore,
        Dictionary<BMSTable, string> outputDirPathBeforeByTable,
        Dictionary<BMSTable, string> outputBaseDirPathBeforeByTable,
        Dictionary<BMSTable, bool> wasRootFolderBeforeByTable,
        CustomFolderOutputSettingsSnapshot settings)
    {
        if (settings?.OperationModeLR2DB != true
            || table == null
            || string.IsNullOrWhiteSpace(effectiveOutputDirBefore))
        {
            return;
        }

        bool beforeBaseDirectoryResolved = table.is_root_folder;
        string beforeBaseDirectory = table.is_root_folder
            ? settings.LR2CustomFolderOutputBaseDirRootType
            : null;
        if (!table.is_root_folder)
        {
            beforeBaseDirectoryResolved = CustomFolderOutputBaseRegistry.TryResolveNormalOutputBaseDirectory(
                table.custom_folder_output_base_name,
                settings.LR2CustomFolderOutputBaseDir,
                settings.LR2CustomFolderAdditionalOutputBaseDirs,
                out beforeBaseDirectory);
        }
        if (!beforeBaseDirectoryResolved || string.IsNullOrWhiteSpace(beforeBaseDirectory))
        {
            return;
        }
        outputDirPathBeforeByTable[table] = Path.Combine(beforeBaseDirectory, effectiveOutputDirBefore);
        outputBaseDirPathBeforeByTable[table] = beforeBaseDirectory;
        wasRootFolderBeforeByTable[table] = table.is_root_folder;
    }

    private void UpdatePlaylistSummaryRootOutputDirectoriesAfterExternalInitialization(
        IEnumerable<BMSTable> outputChangedTables,
        IReadOnlyDictionary<BMSTable, string> outputDirPathBeforeByTable,
        CustomFolderOutputSettingsSnapshot settings)
    {
        if (settings?.OperationModeLR2DB != true) { return; }
        Lr2ConfigOwner lr2config = getLr2Config();
        if (lr2config == null)
        {
            return;
        }
        // 出力先が他の表と重なる表は凍結し、ROOT登録の追加を行いません。
        IReadOnlySet<BMSTable> collidingAfter = GetPlaylistStore().FindCollidingOutputTables(settings);
        List<BMSTable> rootTables = [.. (outputChangedTables ?? [])
            .Where(table => table != null && table.is_root_folder && !string.IsNullOrWhiteSpace(table.Output_dir) && !collidingAfter.Contains(table))
            .Distinct()];
        if (rootTables.Count == 0)
        {
            return;
        }

        IEnumerable<string> removeDirectories = (outputDirPathBeforeByTable ?? new Dictionary<BMSTable, string>())
            .Where(item => item.Key != null && item.Key.is_root_folder)
            .Select(item => item.Value)
            .Where(directory => !string.IsNullOrWhiteSpace(directory));
        IEnumerable<string> addDirectories = rootTables
            .Select(table => ResolvePlaylistSummaryCustomFolderOutputDirectory(
                table,
                "playlist summary root output directory notification",
                settings))
            .Where(directory => !string.IsNullOrWhiteSpace(directory));
        lr2config.SaveRoots(new Lr2RootChange(removeDirectories, addDirectories));
    }

    /// <summary>開始時と同じstoreの全正本参照をP内で検証し、出力種別の保存と必要出力を待ちます。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryCustomFolderOutputTypes(IEnumerable<PlaylistSummaryRow> rows, PlaylistSummaryCustomFolderOutputPatch patch, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryCustomFolderOutputTypesCore(rows, patch, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryCustomFolderOutputTypesCore(IEnumerable<PlaylistSummaryRow> rows, PlaylistSummaryCustomFolderOutputPatch patch, BMSPlaylist expectedStore = null)
    {
        if (rows == null || patch == null)
        {
            return true;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(tables, "playlist_summary_edit", "playlist summary bulk edit busy notification");
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        await RunWithSavedHeaderPresentationAsync(async () =>
        {
            List<BMSTable> targetTables = CaptureCurrentPlaylistSummaryTargets(tables, rows, expectedStore);
            List<BMSTable> changedTables = [];
            var previousMasks = new Dictionary<BMSTable, LR2SongDBExtended.playlist.CustomFolderType>();
            var nextMasks = new Dictionary<BMSTable, LR2SongDBExtended.playlist.CustomFolderType>();
            foreach (BMSTable table in targetTables)
            {
                LR2SongDBExtended.playlist.CustomFolderType nextMask = ApplyPlaylistSummaryCustomFolderOutputPatchToMask(table, table.ignore_folder_output, patch);
                if (nextMask == table.ignore_folder_output)
                {
                    continue;
                }
                previousMasks[table] = table.ignore_folder_output;
                nextMasks[table] = nextMask;
                changedTables.Add(table);
            }
            if (changedTables.Count == 0)
            {
                return;
            }
            CustomFolderOutputSettingsSnapshot settings = customFolderOutputSettingsProvider()
                ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");
            foreach (KeyValuePair<BMSTable, LR2SongDBExtended.playlist.CustomFolderType> item in nextMasks)
            {
                item.Key.ignore_folder_output = item.Value;
            }

            RunPlaylistSummaryBulkOperation(
                () =>
                {
                    try
                    {
                        UpdatePlaylistSummaryCustomFolderOutputProgress(0, changedTables.Count, CustomFolderProgressDetail.ForTable(string.Empty));
                        tables.ReOutputCustomFoldersAndCommitHeadersToDB(
                            changedTables,
                            "playlist_summary_bulk_custom_folder_output_changed",
                            UpdatePlaylistSummaryCustomFolderOutputProgress,
                            settings, authority);
                    }
                    catch (Exception exception) when (exception is not PlaylistMutationPostCommitException)
                    {
                        foreach (KeyValuePair<BMSTable, LR2SongDBExtended.playlist.CustomFolderType> item in previousMasks)
                        {
                            item.Key.ignore_folder_output = item.Value;
                        }
                        throw;
                    }
                },
                "playlist summary custom folder output notification");

            await RunWithSavedHeaderPresentationAsync(
                () => tables.BmtOutput.ExportTablesAsync(changedTables, "playlist_summary_custom_folder_types_changed", authority),
                PublishPlaylistCatalogChanged).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return true;
    }

    private void UpdatePlaylistSummaryCustomFolderOutputProgress(int completedTableCount, int totalTableCount, CustomFolderProgressDetail detail)
    {
        ReportPlaylistSyncProgress(new PlaylistSyncProgressSnapshot
        {
            Source = PlaylistSummaryBulkProgressSource,
            IsActive = true,
            TotalTableCount = totalTableCount,
            CompletedTableCount = completedTableCount,
            CurrentTableName = detail.TableName ?? string.Empty,
            CustomFolderStage = detail.Stage,
            Kind = PlaylistSyncProgressKind.CustomFolderOutput
        });
    }

    /// <summary>P取得・借用後に開始時と同じstoreの全正本参照を検証し、一括保存と必要出力の実終端まで保持します。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryExternalSync(IEnumerable<PlaylistSummaryRow> rows, bool isExternalSync, LibraryFileMutationCapability capability = null, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryExternalSyncCore(rows, isExternalSync, capability, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryExternalSyncCore(IEnumerable<PlaylistSummaryRow> rows, bool isExternalSync, LibraryFileMutationCapability capability = null, BMSPlaylist expectedStore = null)
    {
        if (rows == null)
        {
            return true;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(tables, "playlist_summary_edit", "playlist summary bulk edit busy notification", capability);
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        await RunWithSavedHeaderPresentationAsync(async () =>
        {
            List<BMSTable> targetTables = CaptureCurrentPlaylistSummaryTargets(tables, rows, expectedStore);
            List<BMSTable> changedTables = [];
            var previousValues = new Dictionary<BMSTable, bool>();
            foreach (BMSTable table in targetTables)
            {
                bool previous = table.is_external_sync;
                if (ApplyPlaylistSummaryExternalSyncFlagForTable(table, isExternalSync))
                {
                    previousValues[table] = previous;
                    changedTables.Add(table);
                }
            }
            if (changedTables.Count == 0)
            {
                return;
            }
            RunWithNotifications(
                () => PersistPlaylistSummaryHeaderChanges(
                    () => tables.ReOutputCustomFoldersAndCommitHeadersToDB(
                        changedTables,
                        "playlist_summary_bulk_external_sync_changed", capability: authority),
                    () => { foreach (KeyValuePair<BMSTable, bool> item in previousValues) { item.Key.is_external_sync = item.Value; } }),
                "playlist summary external sync notification");
            await RunWithSavedHeaderPresentationAsync(
                () => tables.BmtOutput.ExportTablesAsync(changedTables, "playlist_summary_bulk_external_sync_changed", authority),
                PublishPlaylistCatalogChanged).ConfigureAwait(false);

        }).ConfigureAwait(false);
        return true;
    }

    internal static bool ApplyPlaylistSummaryExternalSyncFlagForTable(BMSTable table, bool isExternalSync)
    {
        if (table == null)
        {
            return false;
        }
        bool before = table.is_external_sync;
        if (isExternalSync)
        {
            table.EnableExternalSync();
        }
        else
        {
            table.DisableExternalSync();
        }
        return before != table.is_external_sync;
    }

    /// <summary>一要求の複数フラグ変更を同じPで保存・出力し、必須継続の終端を待ちます。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryFlags(IEnumerable<PlaylistSummaryRow> rows, bool? isExternalSync = null, bool? isRootFolder = null, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryFlagsCore(rows, isExternalSync, isRootFolder, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryFlagsCore(IEnumerable<PlaylistSummaryRow> rows, bool? isExternalSync = null, bool? isRootFolder = null, BMSPlaylist expectedStore = null)
    {
        if (rows == null)
        {
            return true;
        }
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(GetPlaylistStore(), "playlist_summary_flags", "playlist summary flags busy notification");
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        if (isRootFolder.HasValue)
        {
            return await ApplyPlaylistSummaryRootFolder(rows, isRootFolder.Value, authority, isExternalSync, expectedStore);
        }
        if (isExternalSync.HasValue)
        {
            return await ApplyPlaylistSummaryExternalSync(rows, isExternalSync.Value, authority, expectedStore);
        }
        return true;
    }

    /// <summary>P取得・借用後に開始時と同じstoreの全正本参照を検証し、root変更と必要出力の実終端まで保持します。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryRootFolder(IEnumerable<PlaylistSummaryRow> rows, bool isRootFolder, LibraryFileMutationCapability capability = null, bool? isExternalSync = null, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryRootFolderCore(rows, isRootFolder, capability, isExternalSync, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryRootFolderCore(IEnumerable<PlaylistSummaryRow> rows, bool isRootFolder, LibraryFileMutationCapability capability = null, bool? isExternalSync = null, BMSPlaylist expectedStore = null)
    {
        if (rows == null)
        {
            return true;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(tables, "playlist_summary_edit", "playlist summary bulk edit busy notification", capability);
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        await RunWithSavedHeaderPresentationAsync(async () =>
        {

            List<BMSTable> changedTables = [.. CaptureCurrentPlaylistSummaryTargets(tables, rows, expectedStore)
            .Where(table => table.is_root_folder != isRootFolder
                || (isExternalSync.HasValue && table.is_external_sync != isExternalSync.Value))];
            if (changedTables.Count == 0)
            {
                return;
            }

            CustomFolderOutputSettingsSnapshot settings = customFolderOutputSettingsProvider()
                ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");

            var changedSet = changedTables.ToHashSet();
            tables.ValidateCustomFolderOutputEdit(settings, table => ManagedPlaylistOutputPlacement.Resolve(
                table.name, table.output_dir, table.custom_folder_output_base_name,
                changedSet.Contains(table) ? isRootFolder : table.is_root_folder, settings));
            // 操作前に衝突していた表の旧配置は未知として扱い、共有している可能性のある旧先を移行・整理に渡しません。集合は一度だけ求めます。
            IReadOnlySet<BMSTable> collidingBefore = tables.FindCollidingOutputTables(settings);

            var outputDirPathBeforeByTable = new Dictionary<BMSTable, string>();
            var outputBaseDirPathBeforeByTable = new Dictionary<BMSTable, string>();
            var wasRootFolderBeforeByTable = new Dictionary<BMSTable, bool>();
            var previousSync = changedTables.ToDictionary(table => table, table => table.is_external_sync);
            foreach (BMSTable table in changedTables)
            {
                wasRootFolderBeforeByTable[table] = table.is_root_folder;
                bool beforeBaseDirectoryResolved = table.is_root_folder;
                string beforeBaseDirectory = table.is_root_folder
                    ? settings.LR2CustomFolderOutputBaseDirRootType
                    : null;
                if (!table.is_root_folder)
                {
                    beforeBaseDirectoryResolved = CustomFolderOutputBaseRegistry.TryResolveNormalOutputBaseDirectory(
                        table.custom_folder_output_base_name,
                        settings.LR2CustomFolderOutputBaseDir,
                        settings.LR2CustomFolderAdditionalOutputBaseDirs,
                        out beforeBaseDirectory);
                }
                string beforeDirectory = settings.OperationModeLR2DB
                    && beforeBaseDirectoryResolved
                    && !string.IsNullOrWhiteSpace(table.Output_dir)
                    && !collidingBefore.Contains(table)
                    ? Path.Combine(beforeBaseDirectory, table.Output_dir)
                    : null;
                if (!string.IsNullOrWhiteSpace(beforeDirectory))
                {
                    outputDirPathBeforeByTable[table] = beforeDirectory;
                    outputBaseDirPathBeforeByTable[table] = beforeBaseDirectory;
                }
                table.is_root_folder = isRootFolder;
                if (isExternalSync.HasValue) { ApplyPlaylistSummaryExternalSyncFlagForTable(table, isExternalSync.Value); }
            }

            RunPlaylistSummaryBulkOperation(
                () =>
                {
                    UpdatePlaylistSummaryCustomFolderOutputProgress(0, changedTables.Count, CustomFolderProgressDetail.ForTable(string.Empty));
                    PersistPlaylistSummaryHeaderChanges(
                        () => tables.MigrateCustomFolderOutputDirectoriesAndCommitHeadersToDB(
                            changedTables,
                            outputDirPathBeforeByTable,
                            "playlist_summary_root_folder_changed",
                            UpdatePlaylistSummaryCustomFolderOutputProgress,
                            wasRootFolderBeforeByTable,
                            outputBaseDirPathBeforeByTable: outputBaseDirPathBeforeByTable,
                            settings: settings, capability: authority),
                        () =>
                        {
                            foreach (KeyValuePair<BMSTable, bool> item in wasRootFolderBeforeByTable) { item.Key.is_root_folder = item.Value; }
                            foreach (KeyValuePair<BMSTable, bool> item in previousSync) { item.Key.is_external_sync = item.Value; }
                        });
                },
                "playlist summary root folder notification");

            Lr2ConfigOwner lr2config = settings.OperationModeLR2DB ? getLr2Config() : null;
            if (lr2config != null)
            {
                if (isRootFolder)
                {
                    // 変更後に出力先が他の表と重なる表は凍結し、ROOT登録の追加を行いません。
                    IReadOnlySet<BMSTable> collidingAfter = tables.FindCollidingOutputTables(settings);
                    IEnumerable<string> addDirectories = changedTables
                        .Where(table => !string.IsNullOrWhiteSpace(table.Output_dir) && !collidingAfter.Contains(table))
                        .Select(table => ResolvePlaylistSummaryCustomFolderOutputDirectory(
                            table,
                            "playlist summary root output directory notification",
                            settings))
                        .Where(directory => !string.IsNullOrWhiteSpace(directory));
                    lr2config.SaveRoots(new Lr2RootChange([], addDirectories));
                }
                else
                {
                    lr2config.SaveRoots(new Lr2RootChange(outputDirPathBeforeByTable.Values, []));
                }
            }

            await RunWithSavedHeaderPresentationAsync(
                () => tables.BmtOutput.ExportTablesAsync(changedTables, "playlist_summary_root_folder_changed", authority),
                PublishPlaylistCatalogChanged).ConfigureAwait(false);

        }).ConfigureAwait(false);
        return true;
    }

    /// <summary>P取得・借用後に開始時と同じstoreの全正本参照を検証し、基点変更と必要出力の実終端まで保持します。未登録名の旧先は推測せず、選択された新先へ生成します。</summary>
    /// <param name="expectedStore">編集開始時に捕捉したstoreの同一参照。省略時は直接操作として現在storeの対象を検証します。</param>
    internal Task<bool> ApplyPlaylistSummaryOutputBase(IEnumerable<PlaylistSummaryRow> rows, string outputBaseName, LibraryFileMutationCapability capability = null, BMSPlaylist expectedStore = null)
        => RunWithBulkEditNoticesAsync(() => ApplyPlaylistSummaryOutputBaseCore(rows, outputBaseName, capability, expectedStore));

    private async Task<bool> ApplyPlaylistSummaryOutputBaseCore(IEnumerable<PlaylistSummaryRow> rows, string outputBaseName, LibraryFileMutationCapability capability = null, BMSPlaylist expectedStore = null)
    {
        if (rows == null)
        {
            return true;
        }
        BMSPlaylist tables = GetPlaylistStore();
        using LibraryFileMutationLease accepted = TryAcquirePlaylistMutationLeaseOrNotify(tables, "playlist_summary_edit", "playlist summary bulk edit busy notification", capability);
        if (accepted == null) { return false; }
        using LibraryFileMutationCapability authority = accepted.CreateMutationCapability();
        await RunWithSavedHeaderPresentationAsync(async () =>
        {
            string normalizedBaseName = CustomFolderOutputBaseRegistry.NormalizeBaseName(outputBaseName);
            List<BMSTable> changedTables = [.. CaptureCurrentPlaylistSummaryTargets(tables, rows, expectedStore)
            .Where(table => !string.Equals(
                CustomFolderOutputBaseRegistry.NormalizeBaseName(table.custom_folder_output_base_name),
                normalizedBaseName,
                StringComparison.OrdinalIgnoreCase))];
            if (changedTables.Count == 0)
            {
                return;
            }
            CustomFolderOutputSettingsSnapshot settings = customFolderOutputSettingsProvider()
                ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");
            if (!string.IsNullOrWhiteSpace(normalizedBaseName)
                && !CustomFolderOutputBaseRegistry.ContainsBaseName(
                    normalizedBaseName,
                    settings.LR2CustomFolderAdditionalOutputBaseDirs))
            {
                return;
            }

            var changedSet = changedTables.ToHashSet();
            tables.ValidateCustomFolderOutputEdit(settings, table => ManagedPlaylistOutputPlacement.Resolve(
                table.name, table.output_dir, changedSet.Contains(table) ? normalizedBaseName : table.custom_folder_output_base_name,
                table.is_root_folder, settings));
            // 操作前に衝突していた表の旧配置は未知として扱い、共有している可能性のある旧先を移行・整理に渡しません。集合は一度だけ求めます。
            IReadOnlySet<BMSTable> collidingBefore = tables.FindCollidingOutputTables(settings);

            var previousBaseNames = changedTables.ToDictionary(table => table, table => table.custom_folder_output_base_name);
            var migrationTables = new List<BMSTable>();
            var outputDirPathBeforeByTable = new Dictionary<BMSTable, string>();
            var outputBaseDirPathBeforeByTable = new Dictionary<BMSTable, string>();
            foreach (BMSTable table in changedTables)
            {
                if (!table.is_root_folder)
                {
                    bool beforeBaseDirectoryResolved = CustomFolderOutputBaseRegistry.TryResolveNormalOutputBaseDirectory(
                        table.custom_folder_output_base_name,
                        settings.LR2CustomFolderOutputBaseDir,
                        settings.LR2CustomFolderAdditionalOutputBaseDirs,
                        out string beforeBaseDirectory);
                    // 未登録名の旧先は推測しません。旧先なしで新先を生成し、通常先の無関係な出力を整理対象から外します。
                    string beforeDirectory = settings.OperationModeLR2DB
                        && beforeBaseDirectoryResolved
                        && !string.IsNullOrWhiteSpace(table.Output_dir)
                        && !collidingBefore.Contains(table)
                        ? Path.Combine(beforeBaseDirectory, table.Output_dir)
                        : null;
                    if (!string.IsNullOrWhiteSpace(beforeDirectory))
                    {
                        outputDirPathBeforeByTable[table] = beforeDirectory;
                        outputBaseDirPathBeforeByTable[table] = beforeBaseDirectory;
                    }
                    migrationTables.Add(table);
                    table.custom_folder_output_base_name = normalizedBaseName;
                }
            }

            if (migrationTables.Count > 0)
            {
                RunPlaylistSummaryBulkOperation(
                    () =>
                    {
                        UpdatePlaylistSummaryCustomFolderOutputProgress(0, migrationTables.Count, CustomFolderProgressDetail.ForTable(string.Empty));
                        PersistPlaylistSummaryHeaderChanges(
                            () => tables.MigrateCustomFolderOutputDirectoriesAndCommitHeadersToDB(
                                migrationTables,
                                outputDirPathBeforeByTable,
                                "playlist_summary_output_base_changed",
                                UpdatePlaylistSummaryCustomFolderOutputProgress,
                                outputBaseDirPathBeforeByTable: outputBaseDirPathBeforeByTable,
                                settings: settings, capability: authority),
                            () => { foreach (BMSTable table in changedTables) { table.custom_folder_output_base_name = previousBaseNames[table]; } });
                    },
                    "playlist summary output base notification");
                List<BMSTable> headerOnlyTables = [.. changedTables.Except(migrationTables)];
                if (headerOnlyTables.Count > 0)
                {
                    foreach (BMSTable table in headerOnlyTables) { table.custom_folder_output_base_name = normalizedBaseName; }
                    PersistPlaylistSummaryHeaderChanges(
                        () => tables.CommitBMSTableHeadersToDB(headerOnlyTables, capability: authority),
                        () => { foreach (BMSTable table in headerOnlyTables) { table.custom_folder_output_base_name = previousBaseNames[table]; } });
                }
            }
            else
            {
                foreach (BMSTable table in changedTables) { table.custom_folder_output_base_name = normalizedBaseName; }
                PersistPlaylistSummaryHeaderChanges(
                    () => tables.CommitBMSTableHeadersToDB(changedTables, capability: authority),
                    () => { foreach (KeyValuePair<BMSTable, string> item in previousBaseNames) { item.Key.custom_folder_output_base_name = item.Value; } });
            }
            await RunWithSavedHeaderPresentationAsync(
                () => tables.BmtOutput.ExportTablesAsync(changedTables, "playlist_summary_output_base_changed", authority),
                PublishPlaylistCatalogChanged).ConfigureAwait(false);

        }).ConfigureAwait(false);
        return true;
    }

}
