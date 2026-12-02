using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// プレイリスト aggregate の active membership と persistence ordering を所有します。
/// <para>
/// <see cref="BMSPlaylist"/> は observable collection の presentation を保持しますが、
/// durable write、reload reservation、detached table の保存可否はこの owner に集約します。
/// </para>
/// </summary>
internal sealed class PlaylistAggregatePersistenceOwner
{
    private const int PlaylistDiffSampleLogCount = 3;

    internal sealed class ComparablePlaylistEntryRow
    {
        public string Md5 { get; set; }

        public string Sha256 { get; set; }

        public string Level { get; set; }

        public string Title { get; set; }

        public string Artist { get; set; }

        public string Lr2BmsId { get; set; }

        public string Url { get; set; }

        public string UrlDiff { get; set; }

        public string NameDiff { get; set; }

        public string Comment { get; set; }

        public string Fingerprint { get; set; }
    }

    internal sealed class PlaylistContentDiffResult
    {
        public bool HasChanges { get; set; }

        public int PersistedOnlyCount { get; set; }

        public int ReloadedOnlyCount { get; set; }

        public IReadOnlyList<string> PersistedOnlySamples { get; set; }

        public IReadOnlyList<string> ReloadedOnlySamples { get; set; }
    }

    private sealed class PlaylistHashChangeResult
    {
        public bool HeaderKnownChanged { get; set; }

        public bool HeaderHashInitialized { get; set; }

        public bool HeaderHashMigrated { get; set; }

        public bool DataKnownChanged { get; set; }

        public bool DataHashInitialized { get; set; }
    }

    internal sealed class PlaylistReloadPersistenceDecision
    {
        /// <summary>表示名または取得元名の差です。ヘッダー保存を必要としますが、更新日時は進めません。</summary>
        public bool NamesChanged { get; internal set; }

        /// <summary>解決済みdata参照の差です。ヘッダーと状態の保存を必要としますが、更新日時やentry保存の根拠にはしません。</summary>
        public bool EffectiveDataUriChanged { get; internal set; }

        public bool EntryFingerprintChanged { get; internal set; }

        public bool HeaderKnownChanged { get; internal set; }

        public bool HeaderHashInitialized { get; internal set; }

        public bool HeaderHashMigrated { get; internal set; }

        public bool DataKnownChanged { get; internal set; }

        public bool DataHashInitialized { get; internal set; }

        public bool UpdatesLastUpdate => HeaderKnownChanged || DataKnownChanged;

        /// <summary>名称・解決済みdata参照・ハッシュの差または初期化によって、ヘッダーとコースを保存する必要があるかを返します。</summary>
        /// <summary>取得が保存済みの空欄URIを補完した場合だけheaderを保存します。</summary>
        public bool SourceUriCompleted { get; internal set; }

        public bool NeedsHeaderPersistence => SourceUriCompleted || NamesChanged || EffectiveDataUriChanged || HeaderKnownChanged || HeaderHashInitialized || HeaderHashMigrated || DataKnownChanged || DataHashInitialized;

        public bool NeedsEntryPersistence => EntryFingerprintChanged || DataKnownChanged || DataHashInitialized;

        public bool NeedsStatePersistence => NeedsHeaderPersistence || NeedsEntryPersistence;

        public bool NeedsBmtExport => NeedsStatePersistence;
    }

    internal sealed class PlaylistRegistrationPreparation
    {
        internal PlaylistRegistrationPreparation(
            string name,
            DateTime lastUpdate,
            int bmtSort,
            bool duplicateName)
        {
            Name = name ?? string.Empty;
            LastUpdate = lastUpdate;
            BmtSort = bmtSort;
            DuplicateName = duplicateName;
        }

        internal string Name { get; }

        internal DateTime LastUpdate { get; }

        internal int BmtSort { get; }

        internal bool DuplicateName { get; }
    }

    [Serializable]
    internal sealed class PlaylistReloadApplyException : InvalidOperationException
    {
        internal PlaylistReloadApplyException()
            : base("Playlist reload result could not be applied to the active table.")
        {
        }

        internal PlaylistReloadApplyException(string message)
            : base(message)
        {
        }

        internal PlaylistReloadApplyException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        [System.Obsolete(DiagnosticId = "SYSLIB0051")]
        private PlaylistReloadApplyException(System.Runtime.Serialization.SerializationInfo info, System.Runtime.Serialization.StreamingContext context)
            : base(info, context)
        {
        }
    }

    private readonly PlaylistPersistenceRepository repository;

    private readonly IPlaylistEntryMutationWorkObserver entryMutationWorkObserver;

    private readonly ReaderWriterLockSlimWrapper activeCollectionLock;

    private readonly IUiScheduler uiScheduler;

    private readonly Action<PlaylistEntryCommitReceipt> registerReloadHeader;

    private readonly object synchronization = new();

    private readonly HashSet<BMSTable> activeTables = [];

    private readonly List<BMSTable> activeTableOrder = [];

    private readonly Dictionary<int, BMSTable> activeTablesByPlaylistId = [];


    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BMSTable, object> reloadRetiredTables = new();

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BMSTable, object> removedTables = new();


    private IEnumerable<BMSTable> observedActiveCollection;

    private ObservableCollection<BMSTable> activeTableCollection;

    private PlaylistEntriesHydrationOwner entriesHydrationOwner;

    private INotifyCollectionChanged observedActiveCollectionNotifications;

    private bool registrationActive;

    private enum CollectionTransitionPurpose
    {
        None,
        Reload,
        Restore
    }

    private CollectionTransitionPurpose collectionTransition;

    private long activeCollectionGeneration;

    private long persistenceGeneration;

    private bool reloadCollectionApplyActive;

    private bool hydrationPublishActive;

    internal PlaylistAggregatePersistenceOwner(
        PlaylistPersistenceRepository repository,
        ReaderWriterLockSlimWrapper activeCollectionLock,
        IUiScheduler uiScheduler,
        IPlaylistEntryMutationWorkObserver entryMutationWorkObserver = null, Action<PlaylistEntryCommitReceipt> registerReloadHeader = null)
    {
        this.registerReloadHeader = registerReloadHeader;
        this.repository = repository ?? throw new ArgumentNullException(nameof(repository));
        this.entryMutationWorkObserver = entryMutationWorkObserver;
        this.activeCollectionLock = activeCollectionLock ?? throw new ArgumentNullException(nameof(activeCollectionLock));
        this.uiScheduler = uiScheduler ?? throw new ArgumentNullException(nameof(uiScheduler));
    }

    internal void AttachEntriesHydrationOwner(PlaylistEntriesHydrationOwner owner)
    {
        if (owner == null)
        {
            throw new ArgumentNullException(nameof(owner));
        }
        lock (synchronization)
        {
            if (entriesHydrationOwner != null)
            {
                throw new InvalidOperationException("Playlist entries hydration owner is already attached.");
            }
            entriesHydrationOwner = owner;
        }
    }

    internal long ActiveCollectionGeneration
    {
        get
        {
            lock (synchronization)
            {
                return activeCollectionGeneration;
            }
        }
    }

    internal long PersistenceGeneration
    {
        get
        {
            lock (synchronization)
            {
                return persistenceGeneration;
            }
        }
    }

    internal IDisposable TryBeginReloadCollectionApply(
        long expectedCollectionGeneration,
        long expectedPersistenceGeneration,
        IReadOnlyList<BMSTable> expectedTables)
    {
        lock (synchronization)
        {
            if (collectionTransition == CollectionTransitionPurpose.None
                || reloadCollectionApplyActive
                || activeCollectionGeneration != expectedCollectionGeneration
                || persistenceGeneration != expectedPersistenceGeneration
                || !activeTableOrder.SequenceEqual(expectedTables ?? []))
            {
                return null;
            }
            reloadCollectionApplyActive = true;
            return new ReloadCollectionApplyLease(this);
        }
    }

    private void EndReloadCollectionApply()
    {
        lock (synchronization)
        {
            reloadCollectionApplyActive = false;
        }
    }

    internal PlaylistEntriesHydrationOwner.PlaylistHydrationTableSnapshot GetActiveCollectionSnapshot()
    {
        lock (synchronization)
        {
            return new PlaylistEntriesHydrationOwner.PlaylistHydrationTableSnapshot(
                activeCollectionGeneration,
                activeTableOrder.ToArray());
        }
    }

    internal IDisposable TryBeginHydrationPublish(long generation)
    {
        IDisposable collectionPublicationGuard = activeCollectionLock.GetWriterGuard();
        lock (synchronization)
        {
            if (hydrationPublishActive
                || registrationActive
                || collectionTransition != CollectionTransitionPurpose.None
                || activeCollectionGeneration != generation)
            {
                collectionPublicationGuard.Dispose();
                return null;
            }
            hydrationPublishActive = true;
            return new HydrationPublishLease(this, collectionPublicationGuard);
        }
    }

    internal bool TryBeginRegistration()
    {
        lock (synchronization)
        {
            if (collectionTransition != CollectionTransitionPurpose.None || registrationActive || hydrationPublishActive)
            {
                return false;
            }
            registrationActive = true;
            return true;
        }
    }

    /// <summary>登録名と並び順を準備し、既存表と全候補のLR2配置をモデル・DBの変更前に検査します。</summary>
    internal IReadOnlyList<PlaylistRegistrationPreparation> PrepareExternalRegistration(
        IEnumerable<BMSTable> tables,
        bool renameDuplicateName,
        CustomFolderOutputSettingsSnapshot settings)
    {
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0)
        {
            return [];
        }
        using (activeCollectionLock.GetWriterGuard())
        {
            lock (synchronization)
            {
                var reservedNames = new HashSet<string>(
                    activeTableOrder.Select(table => table?.name).Where(name => name != null),
                    StringComparer.Ordinal);
                int nextBmtSort = PlaylistBmtOutputOwner.ResolveNextBeatorajaBmtSort(activeTableOrder);
                var preparations = new List<PlaylistRegistrationPreparation>(tableList.Count);
                foreach (BMSTable table in tableList)
                {
                    string desiredName = table.name ?? string.Empty;
                    bool duplicateName = reservedNames.Contains(desiredName);
                    string preparedName = duplicateName && renameDuplicateName
                        ? ResolveUniqueRegistrationName(desiredName, reservedNames)
                        : desiredName;
                    preparations.Add(new PlaylistRegistrationPreparation(
                        preparedName,
                        table.last_update == default ? DateTime.Now : table.last_update,
                        nextBmtSort++,
                        duplicateName && !renameDuplicateName));
                    reservedNames.Add(preparedName);
                }
                // 重複名・空出力名の既存エラーは呼出元で通知し、配置検査は有効な候補集合へ適用します。
                if (settings.OperationModeLR2DB && preparations.All(preparation => !preparation.DuplicateName)
                    && tableList.All(table => !string.IsNullOrWhiteSpace(table.Output_dir)))
                {
                    // 既存の表の配置は変わらないため、新規の候補が既存の表または候補同士と重なる場合だけ拒否します。
                    // 既存の表同士の保存済みの衝突は、外部登録の可否に影響しません。
                    List<ManagedPlaylistOutputPlacement.Placement> existing = [.. activeTableOrder
                        .Where(table => !string.IsNullOrWhiteSpace(table.Output_dir))
                        .Select(table => new ManagedPlaylistOutputPlacement.Placement(table, ManagedPlaylistOutputPlacement.Resolve(table, settings)))];
                    ManagedPlaylistOutputPlacement.ValidateEdit(existing,
                        [.. existing, .. tableList.Select((table, index) => new ManagedPlaylistOutputPlacement.Placement(table,
                            ManagedPlaylistOutputPlacement.Resolve(preparations[index].Name, table.output_dir,
                                table.custom_folder_output_base_name, table.is_root_folder, settings)))]);
                }
                return preparations.AsReadOnly();
            }
        }
    }

    private static string ResolveUniqueRegistrationName(string desiredName, ISet<string> reservedNames)
    {
        string baseName = desiredName ?? string.Empty;
        if (reservedNames?.Contains(baseName) != true)
        {
            return baseName;
        }
        for (int suffix = 1; suffix < int.MaxValue; suffix++)
        {
            string candidate = baseName + "(" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
            if (!reservedNames.Contains(candidate))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException("Failed to resolve unique playlist name.");
    }

    internal void EndRegistration()
    {
        lock (synchronization)
        {
            registrationActive = false;
        }
    }

    internal bool TryBeginReload()
    {
        lock (synchronization)
        {
            if (registrationActive || collectionTransition != CollectionTransitionPurpose.None || hydrationPublishActive || reloadCollectionApplyActive)
            {
                return false;
            }
            collectionTransition = CollectionTransitionPurpose.Reload;
            return true;
        }
    }

    /// <summary>復元と競合する publication / reload がない場合に、UI 適用完了までの復元予約を取得します。</summary>
    internal bool TryBeginRestore()
    {
        lock (synchronization)
        {
            if (registrationActive || collectionTransition != CollectionTransitionPurpose.None
                || hydrationPublishActive || reloadCollectionApplyActive)
            {
                return false;
            }
            collectionTransition = CollectionTransitionPurpose.Restore;
            return true;
        }
    }

    /// <summary>復元中の競合操作を、entry 読込や collection mutation より前に拒否します。</summary>
    internal void EnsureNotRestoring()
    {
        lock (synchronization)
        {
            EnsureNotRestoringUnsafe();
        }
    }

    private void EnsureNotRestoringUnsafe()
    {
        if (collectionTransition == CollectionTransitionPurpose.Restore)
        {
            throw new InvalidOperationException("Playlist restore is in progress.");
        }
    }

    /// <summary>通常 reload または復元の短命予約を終端時に解放します。</summary>
    internal void EndReload()
    {
        lock (synchronization)
        {
            collectionTransition = CollectionTransitionPurpose.None;
        }
    }

    internal void SetActiveCollection(IEnumerable<BMSTable> previousTables, IEnumerable<BMSTable> currentTables)
    {
        lock (synchronization)
        {
            bool sameCollection = ReferenceEquals(observedActiveCollection, currentTables);
            if (!sameCollection && observedActiveCollectionNotifications != null)
            {
                observedActiveCollectionNotifications.CollectionChanged -= OnActiveCollectionChanged;
            }

            SynchronizeActiveCollectionUnsafe(currentTables);

            if (!sameCollection)
            {
                observedActiveCollection = currentTables;
                activeTableCollection = currentTables as ObservableCollection<BMSTable>;
                observedActiveCollectionNotifications = currentTables as INotifyCollectionChanged;
                if (observedActiveCollectionNotifications != null)
                {
                    observedActiveCollectionNotifications.CollectionChanged += OnActiveCollectionChanged;
                }
            }
            activeCollectionGeneration++;
        }
    }

    internal void MarkActiveTables(IEnumerable<BMSTable> tables)
    {
        lock (synchronization)
        {
            foreach (BMSTable table in tables ?? [])
            {
                MarkActiveUnsafe(table);
            }
            activeCollectionGeneration++;
        }
    }

    internal void ReplaceActive(BMSTable oldTable, BMSTable newTable)
    {
        lock (synchronization)
        {
            RemoveActiveUnsafe(oldTable);
            MarkActiveUnsafe(newTable);
            activeCollectionGeneration++;
        }
    }

    internal bool IsActive(BMSTable table)
    {
        if (table == null)
        {
            return false;
        }
        lock (synchronization)
        {
            return activeTables.Contains(table);
        }
    }

    internal void CommitTablesWithEntries(
        IEnumerable<BMSTable> tables,
        Action<int, int, string> progressCallback = null,
        bool allowReloadReservation = false,
        bool requireCurrentTarget = true,
        string hydrationReason = "PlaylistPersistence")
    {
        ExecuteTablesWithEntriesCommit(
            tables,
            progressCallback,
            allowReloadReservation,
            requireCurrentTarget,
            hydrationReason,
            ensureEntriesLoaded: true);
    }

    internal void ReplaceTablesWithEntries(
        IEnumerable<BMSTable> tables,
        Action<int, int, string> progressCallback = null,
        bool allowReloadReservation = false,
        bool requireCurrentTarget = true)
    {
        ExecuteTablesWithEntriesCommit(
            tables,
            progressCallback,
            allowReloadReservation,
            requireCurrentTarget,
            hydrationReason: null,
            ensureEntriesLoaded: false);
    }

    private void ExecuteTablesWithEntriesCommit(
        IEnumerable<BMSTable> tables,
        Action<int, int, string> progressCallback,
        bool allowReloadReservation,
        bool requireCurrentTarget,
        string hydrationReason,
        bool ensureEntriesLoaded)
    {
        EnsureNotRestoring();
        List<BMSTable> tableList = [.. (tables ?? [])
            .Where(table => table != null)
            .Distinct()
            .OrderBy(table => table.playlist_id ?? int.MaxValue)
            .ThenBy(table => table.name ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode)];
        if (tableList.Count == 0)
        {
            return;
        }

        IDisposable collectionReadGuard = null;
        bool hasCollectionReadLock = activeCollectionLock.IsReadLockHeld;
        try
        {
            if (requireCurrentTarget && !hasCollectionReadLock)
            {
                collectionReadGuard = activeCollectionLock.GetReaderGuard();
                hasCollectionReadLock = true;
            }

            if (ensureEntriesLoaded)
            {
                if (entriesHydrationOwner == null)
                {
                    throw new InvalidOperationException("Playlist entries hydration owner is not attached.");
                }
                foreach (BMSTable table in tableList)
                {
                    entriesHydrationOwner.EnsurePlaylistEntriesLoaded(
                        table,
                        hydrationReason ?? "PlaylistPersistence");
                }
            }

            List<IDisposable> writerGuards = [];
            try
            {
                foreach (BMSTable table in tableList)
                {
                    writerGuards.Add(table.ReaderWriterLock.GetWriterGuard());
                }

                lock (synchronization)
                {
                    EnsureWriteAllowedUnsafe(tableList, allowReloadReservation, requireCurrentTarget);
                    PersistTablesWithEntriesUnsafe(tableList, progressCallback);
                }
            }
            finally
            {
                for (int index = writerGuards.Count - 1; index >= 0; index--)
                {
                    writerGuards[index]?.Dispose();
                }
            }
        }
        finally
        {
            collectionReadGuard?.Dispose();
        }
    }

    private void PersistTablesWithEntriesUnsafe(
        IReadOnlyList<BMSTable> tableList,
        Action<int, int, string> progressCallback)
    {
        Dictionary<BMSTable, int?> previousPlaylistIds = CapturePlaylistIds(tableList);
        try
        {
            repository.ReplaceTablesWithEntries(tableList, progressCallback);
            foreach (BMSTable table in tableList)
            {
                RefreshActiveIdentityUnsafe(table);
            }
            persistenceGeneration++;
        }
        catch
        {
            RestorePlaylistIdsUnsafe(previousPlaylistIds);
            throw;
        }
    }

    /// <summary>有限表のheaderを一括DB確定し、同じ保護区間から不変receiptを登録します。配送は呼出元のguard解放後です。</summary>
    internal void ReplaceHeaders(IEnumerable<BMSTable> tables, bool allowReloadReservation = false,
        bool requireCurrentTarget = true, Action<PlaylistEntryCommitReceipt> register = null)
    {
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0) { return; }
        using (activeCollectionLock.GetReaderGuard())
        {
            List<IDisposable> guards = [];
            try
            {
                foreach (BMSTable table in tableList.OrderBy(table => table.playlist_id)) { guards.Add(table.ReaderWriterLock.GetReaderGuard()); }
                lock (synchronization)
                {
                    EnsureWriteAllowedUnsafe(tableList, allowReloadReservation, requireCurrentTarget);
                    Dictionary<BMSTable, int?> previousPlaylistIds = CapturePlaylistIds(tableList);
                    try
                    {
                        repository.ReplaceHeaders(tableList);
                        foreach (BMSTable table in tableList)
                        {
                            RefreshActiveIdentityUnsafe(table);
                            register?.Invoke(new(table, table.PlaylistEntriesRevision, table.PlaylistEntriesRevision, [], Header: PlaylistHeaderValue.Capture(table)));
                        }
                        persistenceGeneration++;
                    }
                    catch { RestorePlaylistIdsUnsafe(previousPlaylistIds); throw; }
                }
            }
            finally { for (int index = guards.Count - 1; index >= 0; index--) { guards[index].Dispose(); } }
        }
    }

    /// <summary>追加先名だけの変更を不変入力から準備し、同じ既存IDへ一括保存後、正本と表示receiptを同時確定します。</summary>
    internal void ReplaceOutputBaseNames(IReadOnlyList<(BMSTable Table, string Name)> updates, Action<PlaylistEntryCommitReceipt> register = null)
    {
        if (updates.Count == 0) { return; }
        using (activeCollectionLock.GetReaderGuard())
        {
            List<IDisposable> guards = [];
            try
            {
                foreach (BMSTable table in updates.Select(update => update.Table).OrderBy(table => table.playlist_id)) { guards.Add(table.ReaderWriterLock.GetWriterGuard()); }
                lock (synchronization)
                {
                    EnsureWriteAllowedUnsafe(updates.Select(update => update.Table).ToList(), false, true);
                    var headers = new List<BMSTable>();
                    foreach ((BMSTable table, string name) in updates)
                    {
                        BMSTable header = table.CreatePersistenceHeaderSnapshot(table.last_update);
                        header.custom_folder_output_base_name = name;
                        headers.Add(header);
                    }
                    repository.ReplaceHeaders(headers);
                    foreach ((BMSTable table, string name) in updates)
                    {
                        table.custom_folder_output_base_name = name;
                        register?.Invoke(new(table, table.PlaylistEntriesRevision, table.PlaylistEntriesRevision, [], Header: PlaylistHeaderValue.Capture(table)));
                    }
                    persistenceGeneration++;
                }
            }
            finally { for (int index = guards.Count - 1; index >= 0; index--) { guards[index].Dispose(); } }
        }
    }

    internal void ReplaceHeader(
        BMSTable table,
        bool allowReloadReservation = false,
        bool requireCurrentTarget = true)
    {
        if (table == null)
        {
            throw new ArgumentNullException(nameof(table));
        }
        ReplaceHeaders([table], allowReloadReservation, requireCurrentTarget);
    }

    private PlaylistHeaderValue PersistReloadedTable(BMSTable newTable, bool needsEntryPersistence, bool needsHeaderPersistence)
    {
        lock (synchronization)
        {
            EnsureNotRestoringUnsafe();
            Dictionary<BMSTable, int?> previousPlaylistIds = CapturePlaylistIds([newTable]);
            try
            {
                if (needsEntryPersistence) { repository.ReplaceTablesWithEntries([newTable]); }
                else if (needsHeaderPersistence) { repository.ReplaceHeader(newTable); }
            }
            catch
            {
                RestorePlaylistIdsUnsafe(previousPlaylistIds);
                throw;
            }
            RefreshActiveIdentityUnsafe(newTable);
            persistenceGeneration++;
            return needsHeaderPersistence || needsEntryPersistence ? PlaylistHeaderValue.Capture(newTable) : null;
        }
    }

    internal IReadOnlyList<BMSTableEntry> LoadPersistedActivePlaylistEntries(int? playlistId)
    {
        return repository.LoadPersistedPlaylistEntries(playlistId, activeOnly: true);
    }

    /// <summary>Pを保持する外部更新の確定入力を保存し、UI上の正本参照の置換まで待ちます。短いDB/model保護をawaitへ持ち越しません。</summary>
    /// <param name="oldTable">受付時に確認された元の生存対象。</param>
    /// <param name="newTable">同じ操作が取得・統合した確定入力。</param>
    /// <param name="persistenceDecision">保存と参照置換の必要範囲。</param>
    /// <param name="requireCurrentTargetForApply">既存正本への要求か。</param>
    /// <returns>実際の正本採用と置換後の通知失敗を区別した結果。置換前失敗は例外です。</returns>
    internal async Task<(bool Applied, Exception PublicationFailure)> TryApplyReloadedTableAsync(BMSTable oldTable, BMSTable newTable,
        PlaylistReloadPersistenceDecision persistenceDecision, bool requireCurrentTargetForApply)
    {
        if (requireCurrentTargetForApply && (!IsActive(oldTable) || IsRetiredOrRemoved(oldTable))) { return (false, null); }
        PlaylistHeaderValue savedHeader;
        using (oldTable.ReaderWriterLock.GetReaderGuard())
        {
            savedHeader = PersistReloadedTable(newTable, persistenceDecision?.NeedsEntryPersistence == true,
                persistenceDecision?.NeedsHeaderPersistence == true);
        }
        if (persistenceDecision?.NeedsStatePersistence != true) { return (true, null); }
        try
        {
            MarkReloadRetired(oldTable);
            if (await ReplaceActiveTableInCollectionAsync(oldTable, newTable, savedHeader).ConfigureAwait(false)) { return (true, null); }
        }
        catch (Exception failure)
        {
            // ObservableCollectionは代入後に購読通知が失敗し得る。実採用済みの参照を巻き戻さない。
            if (IsActive(newTable)) { return (true, failure); }
            if (IsActive(oldTable)) { RemoveReloadRetired(oldTable); }
            ReconcileUnappliedReload(oldTable, newTable);
            throw new PlaylistReloadApplyException("Playlist table replacement failed.", failure);
        }
        if (IsActive(oldTable)) { RemoveReloadRetired(oldTable); }
        ReconcileUnappliedReload(oldTable, newTable);
        throw new PlaylistReloadApplyException();
    }

    private void ReconcileUnappliedReload(BMSTable oldTable, BMSTable newTable)
    {
        BMSTable tableToCommit = null;
        bool deleteNewTable = false;
        using (activeCollectionLock.GetReaderGuard())
        {
            ObservableCollection<BMSTable> tables = activeTableCollection;
            bool oldTableIsActive = tables?.Contains(oldTable) == true;
            BMSTable replacementTable = !oldTableIsActive && newTable?.playlist_id.HasValue == true
                ? tables?.FirstOrDefault(table => table?.playlist_id == newTable.playlist_id.Value)
                : null;
            if (oldTableIsActive)
            {
                tableToCommit = oldTable;
            }
            else
            {
                tableToCommit = replacementTable;
                deleteNewTable = tableToCommit == null && newTable?.playlist_id.HasValue == true;
            }
            if (tableToCommit != null)
            {
                entriesHydrationOwner.EnsurePlaylistEntriesLoaded(tableToCommit, "PlaylistReloadReconciliation");
                ReplaceTablesWithEntries(
                    [tableToCommit],
                    allowReloadReservation: true,
                    requireCurrentTarget: true);
            }
        }
        if (tableToCommit == null && deleteNewTable)
        {
            using (activeCollectionLock.GetReaderGuard())
            {
                ObservableCollection<BMSTable> tables = activeTableCollection;
                bool replacementIsActive = newTable?.playlist_id.HasValue == true
                    && tables?.Any(table => table?.playlist_id == newTable.playlist_id.Value) == true;
                if (!replacementIsActive)
                {
                    DeleteUnpublishedTables([newTable]);
                }
            }
        }
    }

    private async Task<bool> ReplaceActiveTableInCollectionAsync(BMSTable oldTable, BMSTable newTable, PlaylistHeaderValue savedHeader)
    {
        ObservableCollection<BMSTable> tables = activeTableCollection;
        if (tables == null)
        {
            return false;
        }

        bool replaced = false;
        void ReplaceCore()
        {
            int index = tables.IndexOf(oldTable);
            if (index >= 0)
            {
                try
                {
                    tables[index] = newTable;
                    replaced = true;
                }
                finally
                {
                    if (index < tables.Count && ReferenceEquals(tables[index], newTable))
                    {
                        ReplaceActive(oldTable, newTable);
                        if (savedHeader != null)
                        { registerReloadHeader?.Invoke(new(newTable, newTable.PlaylistEntriesRevision, newTable.PlaylistEntriesRevision, [], Header: savedHeader)); }
                    }
                }
            }
        }

        if (uiScheduler.CanExecuteInline)
        {
            uiScheduler.Invoke(() =>
            {
                using (activeCollectionLock.GetWriterGuard())
                {
                    ReplaceCore();
                }
            });
            return replaced;
        }

        IUiScheduledOperation operation = uiScheduler.Schedule(() =>
        {
            using (activeCollectionLock.GetWriterGuard())
            {
                ReplaceCore();
            }
        });
        if (operation == null || !operation.IsAccepted)
        {
            throw new InvalidOperationException(
                "Playlist table replacement UI operation was rejected: "
                + (operation?.RejectionReason ?? "unknown reason"));
        }
        if (operation.IsAborted)
        {
            throw new OperationCanceledException(
                "Playlist table replacement UI operation was aborted.");
        }

        await operation.Completion.ConfigureAwait(false);
        if (operation.IsAborted)
        {
            throw new OperationCanceledException(
                "Playlist table replacement UI operation was aborted.");
        }
        if (!operation.IsCompleted)
        {
            throw new InvalidOperationException(
                "Playlist table replacement UI operation completed without a completion state.");
        }

        return replaced;
    }

    internal void DeleteUnpublishedTables(
        IEnumerable<BMSTable> tables,
        IReadOnlyDictionary<BMSTable, int?> originalPlaylistIds = null)
    {
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0)
        {
            return;
        }
        lock (synchronization)
        {
            foreach (BMSTable table in tableList)
            {
                if (activeTables.Contains(table)
                    || reloadRetiredTables.TryGetValue(table, out _)
                    || (table.playlist_id.HasValue
                        && activeTablesByPlaylistId.TryGetValue(table.playlist_id.Value, out BMSTable activeTable)
                        && !ReferenceEquals(activeTable, table)))
                {
                    throw new InvalidOperationException("Published playlist persistence cannot be rolled back as an unpublished registration.");
                }
            }
            repository.DeleteTables(tableList);
            foreach (BMSTable table in tableList)
            {
                table.playlist_id = originalPlaylistIds != null
                    && originalPlaylistIds.TryGetValue(table, out int? originalPlaylistId)
                    ? originalPlaylistId
                    : null;
                RefreshActiveIdentityUnsafe(table);
            }
            persistenceGeneration++;
        }
    }

    /// <summary>取得済み復元予約の下で DB を commit し、その後の UI 適用が使う永続化世代を返します。</summary>
    internal long LoadPlaylistDump(string sql)
    {
        // 復元予約が writer を排他するため、SQL 待機へ owner lock を持ち越さない。
        repository.LoadPlaylistDump(sql);
        lock (synchronization)
        {
            return ++persistenceGeneration;
        }
    }

    internal void DeleteActiveTables(IEnumerable<BMSTable> tables)
    {
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null).Distinct()];
        if (tableList.Count == 0)
        {
            return;
        }
        lock (synchronization)
        {
            EnsureRemovalAllowedUnsafe(tableList);
            repository.DeleteTables(tableList);
            foreach (BMSTable table in tableList)
            {
                MarkRemovedUnsafe(table);
            }
            persistenceGeneration++;
            activeCollectionGeneration++;
        }
    }

    /// <summary>一属性 draft を現在値から準備し、DB 確定後に同じ entry・header・版・差分を揃えます。</summary>
    /// <param name="entry">生存する表の同じ entry 参照。</param>
    /// <param name="draft">対象の属性と、保存候補へ適用する解析済みの編集値。</param>
    /// <param name="chart">ローカル表の hash 補完に使う捕捉済み所持譜面。外部同期表では使いません。</param>
    /// <param name="register">同じ writer 内で確定結果を配送キューへ登録する処理。外部 callback を呼びません。</param>
    /// <param name="acquireCollectionReadGuard">現行表の生存を保存区間だけ保護する依存。</param>
    internal PlaylistEntryCommitReceipt CommitEntry(BMSTableEntry entry, BMSTableEntry.EditDraft draft,
        ChartFile chart, Action<PlaylistEntryCommitReceipt> register,
        Func<IDisposable> acquireCollectionReadGuard)
    {
        EnsureNotRestoring();
        using (acquireCollectionReadGuard())
        {
            BMSTable table = entry?.parent;
            if (table == null || !entry.playlist_id.HasValue || !IsActive(table))
            {
                throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Warn_PlaylistMutationStale);
            }
            using (table.ReaderWriterLock.GetWriterGuard())
            {
                lock (synchronization)
                {
                    EnsureWriteAllowedUnsafe([table], allowReloadReservation: false, requireCurrentTarget: true);
                    if (entry.is_removed || !table.ContainsEntry(entry))
                    {
                        throw new InvalidOperationException(BeMusicSeeker.Properties.Resources.Warn_PlaylistMutationStale);
                    }
                    if (table.is_external_sync && draft.PropertyName != nameof(BMSTableEntry.memo))
                    {
                        throw new InvalidOperationException("External playlist entries only accept memo edits.");
                    }
                    PlaylistEntryValue before = entry.CaptureValue();
                    entryMutationWorkObserver?.OnEntryReferenceRead();
                    BMSTableEntry candidate = entry.CreatePlaylistReloadSnapshot();
                    entryMutationWorkObserver?.OnCandidateCaptured();
                    candidate.parent = table;
                    draft.ApplyTo(candidate);
                    if (!table.is_external_sync)
                    {
                        if (chart != null && (entry.md5 != null || !table.ContainsActiveMd5(entry.folder, chart.Md5)))
                        {
                            candidate.ApplyPlaylistHashesFromChart(chart);
                        }
                        candidate.MaterializeEffectiveUrlsIntoPersistedValues();
                    }
                    candidate.NormalizeForPlaylistPersistence();
                    PlaylistEntryValue after = candidate.CaptureValue();
                    if (before == after) { return new(table, table.PlaylistEntriesRevision, table.PlaylistEntriesRevision, []); }
                    DateTime lastUpdate = BMSTable.GetNextLastUpdate(table.last_update);
                    repository.ReplaceEntry(candidate, table.CreatePersistenceHeaderSnapshot(lastUpdate), entry);
                    table.ApplyEntryCandidate(entry, candidate);
                    table.last_update = lastUpdate;
                    PlaylistEntryCommitReceipt receipt = table.CommitEntryValues([table.CaptureEntryChange(entry, before)])
                        with
                    { Header = PlaylistHeaderValue.Capture(table) };
                    persistenceGeneration++;
                    register(receipt);
                    return receipt;
                }
            }
        }
    }

    /// <summary>有限の追加削除候補を複数表で準備し、一つの DB transaction 後に値・所属・版・差分を採用します。</summary>
    /// <param name="prepare">対象表と、同じ writer 内で局所候補を準備する処理。</param>
    /// <param name="register">writer 内の配送登録。UI や外部 callback は起動しません。</param>
    /// <param name="persist">false は未保存ローカル操作です。通常の正規入口は true を渡します。</param>
    /// <param name="requireCurrentTarget">新規draftの初回登録だけfalseとし、DB後に元draftを確定してから正本集合へ公開します。</param>
    internal IReadOnlyList<PlaylistEntryCommitReceipt> CommitEntryMutations(
        IReadOnlyDictionary<BMSTable, Func<IPlaylistEntryMutationWorkObserver, BMSTable.EntryMutation>> prepare,
        Action<PlaylistEntryCommitReceipt> register, bool persist = true, bool requireCurrentTarget = true)
    {
        List<BMSTable> tables = [.. prepare.Keys.OrderBy(table => table.playlist_id ?? int.MaxValue)
            .ThenBy(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode)];
        using (activeCollectionLock.GetReaderGuard())
        {
            List<IDisposable> guards = [];
            try
            {
                foreach (BMSTable table in tables) { guards.Add(table.ReaderWriterLock.GetWriterGuard()); }
                lock (synchronization)
                {
                    EnsureWriteAllowedUnsafe(tables, allowReloadReservation: false, requireCurrentTarget: requireCurrentTarget);
                    List<BMSTable.EntryMutation> mutations = [];
                    foreach (BMSTable table in tables)
                    {
                        BMSTable.EntryMutation mutation = prepare[table](entryMutationWorkObserver);
                        if (mutation.HasChanges) { mutations.Add(mutation); }
                    }
                    if (mutations.Count == 0) { return []; }
                    if (persist) { repository.CommitEntryMutations(mutations); }
                    List<PlaylistEntryCommitReceipt> receipts = [];
                    foreach (BMSTable.EntryMutation mutation in mutations)
                    {
                        int? previousId = mutation.Table.playlist_id;
                        PlaylistEntryCommitReceipt receipt = mutation.Table.ApplyEntryMutation(mutation);
                        if (persist && requireCurrentTarget) { receipt = receipt with { Header = PlaylistHeaderValue.Capture(mutation.Table) }; }
                        if (previousId != mutation.Table.playlist_id) { RefreshActiveIdentityUnsafe(mutation.Table); }
                        register(receipt);
                        receipts.Add(receipt);
                    }
                    if (persist) { persistenceGeneration++; }
                    return receipts;
                }
            }
            finally
            {
                for (int index = guards.Count - 1; index >= 0; index--) { guards[index].Dispose(); }
            }
        }
    }

    private bool IsRetiredOrRemoved(BMSTable table)
    {
        lock (synchronization)
        {
            return IsRetiredOrRemovedUnsafe(table);
        }
    }

    private void MarkReloadRetired(BMSTable table)
    {
        lock (synchronization)
        {
            reloadRetiredTables.GetValue(table, _ => new object());
        }
    }

    private void RemoveReloadRetired(BMSTable table)
    {
        lock (synchronization)
        {
            reloadRetiredTables.Remove(table);
        }
    }

    private void EnsureWriteAllowedUnsafe(IEnumerable<BMSTable> tables, bool allowReloadReservation, bool requireCurrentTarget)
    {
        EnsureNotRestoringUnsafe();
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null)];
        if (hydrationPublishActive)
        {
            throw new InvalidOperationException("Playlist hydration receipt publication is in progress.");
        }
        if (!allowReloadReservation
            && tableList.Any(table => IsRetiredOrRemovedUnsafe(table)))
        {
            throw new InvalidOperationException("Playlist reload is applying a newer playlist snapshot.");
        }
        if (requireCurrentTarget && tableList.Any(table => !activeTables.Contains(table)))
        {
            throw new InvalidOperationException("Playlist persistence target is no longer active.");
        }
    }

    private void EnsureRemovalAllowedUnsafe(IEnumerable<BMSTable> tables)
    {
        EnsureNotRestoringUnsafe();
        List<BMSTable> tableList = [.. (tables ?? []).Where(table => table != null)];
        if (hydrationPublishActive
            || tableList.Any(table => reloadRetiredTables.TryGetValue(table, out _)))
        {
            throw new InvalidOperationException("Playlist reload is applying a newer playlist snapshot.");
        }
        foreach (BMSTable table in tableList)
        {
            if (!activeTables.Contains(table))
            {
                throw new InvalidOperationException("Playlist persistence target is no longer active.");
            }
            if (table.playlist_id.HasValue
                && activeTablesByPlaylistId.TryGetValue(table.playlist_id.Value, out BMSTable activeTable)
                && !ReferenceEquals(activeTable, table))
            {
                throw new InvalidOperationException("Playlist persistence target was replaced while it was being removed.");
            }
        }
    }

    private bool IsRetiredOrRemovedUnsafe(BMSTable table)
    {
        return reloadRetiredTables.TryGetValue(table, out _)
            || removedTables.TryGetValue(table, out _);
    }

    private void MarkActiveUnsafe(BMSTable table)
    {
        if (table == null)
        {
            return;
        }
        activeTables.Add(table);
        if (!activeTableOrder.Contains(table))
        {
            activeTableOrder.Add(table);
        }
        removedTables.Remove(table);
        reloadRetiredTables.Remove(table);
        if (table.playlist_id.HasValue)
        {
            activeTablesByPlaylistId[table.playlist_id.Value] = table;
        }
    }

    private void RefreshActiveIdentityUnsafe(BMSTable table)
    {
        if (table == null || !activeTables.Contains(table))
        {
            return;
        }
        foreach (KeyValuePair<int, BMSTable> pair in activeTablesByPlaylistId.ToArray())
        {
            if (ReferenceEquals(pair.Value, table))
            {
                activeTablesByPlaylistId.Remove(pair.Key);
            }
        }
        if (table.playlist_id.HasValue)
        {
            activeTablesByPlaylistId[table.playlist_id.Value] = table;
        }
    }

    private static Dictionary<BMSTable, int?> CapturePlaylistIds(IEnumerable<BMSTable> tables)
    {
        return (tables ?? [])
            .Where(table => table != null)
            .Distinct()
            .ToDictionary(table => table, table => table.playlist_id);
    }

    private void RestorePlaylistIdsUnsafe(Dictionary<BMSTable, int?> previousPlaylistIds)
    {
        foreach (KeyValuePair<BMSTable, int?> pair in previousPlaylistIds ?? [])
        {
            pair.Key.playlist_id = pair.Value;
            RefreshActiveIdentityUnsafe(pair.Key);
        }
    }

    private void RemoveActiveUnsafe(BMSTable table)
    {
        if (table == null)
        {
            return;
        }
        activeTables.Remove(table);
        activeTableOrder.Remove(table);
        if (table.playlist_id.HasValue
            && activeTablesByPlaylistId.TryGetValue(table.playlist_id.Value, out BMSTable activeTable)
            && ReferenceEquals(activeTable, table))
        {
            activeTablesByPlaylistId.Remove(table.playlist_id.Value);
        }
    }

    private void MarkRemovedUnsafe(BMSTable table)
    {
        if (table == null)
        {
            return;
        }
        RemoveActiveUnsafe(table);
        removedTables.GetValue(table, _ => new object());
    }

    private void EndHydrationPublish(IDisposable collectionPublicationGuard)
    {
        lock (synchronization)
        {
            hydrationPublishActive = false;
            Monitor.PulseAll(synchronization);
        }
        collectionPublicationGuard?.Dispose();
    }

    private sealed class ReloadCollectionApplyLease : IDisposable
    {
        private readonly PlaylistAggregatePersistenceOwner owner;

        private int disposed;

        internal ReloadCollectionApplyLease(PlaylistAggregatePersistenceOwner owner)
        {
            this.owner = owner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.EndReloadCollectionApply();
            }
        }
    }

    private sealed class HydrationPublishLease : IDisposable
    {
        private readonly PlaylistAggregatePersistenceOwner owner;

        private readonly IDisposable collectionPublicationGuard;

        private int disposed;

        internal HydrationPublishLease(
            PlaylistAggregatePersistenceOwner owner,
            IDisposable collectionPublicationGuard)
        {
            this.owner = owner;
            this.collectionPublicationGuard = collectionPublicationGuard;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.EndHydrationPublish(collectionPublicationGuard);
            }
        }
    }

    private void OnActiveCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        lock (synchronization)
        {
            if (!ReferenceEquals(sender, observedActiveCollectionNotifications))
            {
                return;
            }
            activeCollectionGeneration++;
            SynchronizeActiveCollectionUnsafe(observedActiveCollection);
        }
    }

    private void SynchronizeActiveCollectionUnsafe(IEnumerable<BMSTable> currentTables)
    {
        List<BMSTable> orderedTables = [.. (currentTables ?? [])
            .Where(table => table != null)
            .Distinct()];
        HashSet<BMSTable> currentSet = [.. orderedTables];
        foreach (BMSTable table in activeTables.ToArray())
        {
            if (!currentSet.Contains(table))
            {
                MarkRemovedUnsafe(table);
            }
        }
        foreach (BMSTable table in orderedTables)
        {
            MarkActiveUnsafe(table);
        }
        activeTableOrder.Clear();
        activeTableOrder.AddRange(orderedTables);
    }


    private static bool PlaylistEntryIdentityMatches(BMSTableEntry candidate, BMSTableEntry source)
    {
        bool sameHash = !string.IsNullOrWhiteSpace(source.md5)
            ? string.Equals(candidate.md5, source.md5, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(source.sha256)
                    && string.Equals(candidate.sha256, source.sha256, StringComparison.OrdinalIgnoreCase))
            : !string.IsNullOrWhiteSpace(source.sha256)
                && string.Equals(candidate.sha256, source.sha256, StringComparison.OrdinalIgnoreCase);
        bool sameFolder = string.Equals(candidate.folder, source.folder, StringComparison.Ordinal);
        bool sameLr2BmsId = string.Equals(candidate.lr2_bmsid, source.lr2_bmsid, StringComparison.Ordinal);
        bool sameTitle = string.Equals(candidate.title, source.title, StringComparison.Ordinal);
        return sameHash
            && (sameFolder || sameLr2BmsId || sameTitle);
    }
    internal static BMSTable MergeReloadedBMSTableState(BMSTable oldTable, BMSTable reloadedTable, bool logLastUpdateDecision = false)
    {
        return MergeReloadedBMSTableState(oldTable, reloadedTable, BuildComparablePlaylistEntryRows(oldTable.entries.Where(entry => !entry.is_removed)), out bool _, logLastUpdateDecision);
    }

    internal static BMSTable MergeReloadedBMSTableState(BMSTable oldTable, BMSTable reloadedTable, IReadOnlyCollection<ComparablePlaylistEntryRow> persistedActiveRows, out bool hasContentChanges, bool logLastUpdateDecision = false)
    {
        return MergeReloadedBMSTableState(oldTable, reloadedTable, persistedActiveRows, out hasContentChanges, out _, logLastUpdateDecision);
    }

    internal static BMSTable MergeReloadedBMSTableState(BMSTable oldTable, BMSTable reloadedTable, IReadOnlyCollection<ComparablePlaylistEntryRow> persistedActiveRows, out bool hasContentChanges, out bool hasStateToPersist, bool logLastUpdateDecision = false)
    {
        BMSTable mergedTable = MergeReloadedBMSTableState(oldTable, reloadedTable, persistedActiveRows, out PlaylistReloadPersistenceDecision persistenceDecision, logLastUpdateDecision);
        hasContentChanges = persistenceDecision.UpdatesLastUpdate;
        hasStateToPersist = persistenceDecision.NeedsStatePersistence;
        return mergedTable;
    }

    internal static BMSTable MergeReloadedBMSTableState(BMSTable oldTable, BMSTable reloadedTable, IReadOnlyCollection<ComparablePlaylistEntryRow> persistedActiveRows, out PlaylistReloadPersistenceDecision persistenceDecision, bool logLastUpdateDecision = false)
    {
        return MergeReloadedBMSTableState(oldTable, reloadedTable, persistedActiveRows, out _, out _, out persistenceDecision, logLastUpdateDecision);
    }

    /// <summary>取得結果へ既存設定・所属・メモを統合し、名称・解決済みdata参照のヘッダー保存と既知ハッシュ差の更新日時を別々に判定します。</summary>
    internal static BMSTable MergeReloadedBMSTableState(BMSTable oldTable, BMSTable reloadedTable, IReadOnlyCollection<ComparablePlaylistEntryRow> persistedActiveRows, out bool hasContentChanges, out bool hasStateToPersist, out PlaylistReloadPersistenceDecision persistenceDecision, bool logLastUpdateDecision = false)
    {
        if (oldTable == null)
        {
            throw new ArgumentNullException("oldTable");
        }
        if (reloadedTable == null)
        {
            throw new ArgumentNullException("reloadedTable");
        }

        BMSTable newTable = reloadedTable;
        var list = persistedActiveRows?.Where(row => row != null).ToList();
        IReadOnlyList<ComparablePlaylistEntryRow> normalizedPersistedRows = list ?? (IReadOnlyList<ComparablePlaylistEntryRow>)[];
        IReadOnlyList<ComparablePlaylistEntryRow> normalizedReloadedRows = BuildComparablePlaylistEntryRows(newTable.entries);
        PlaylistContentDiffResult playlistContentDiffResult = AnalyzePlaylistContentDiff(normalizedPersistedRows, normalizedReloadedRows);
        PlaylistHashChangeResult hashChangeResult = AnalyzePlaylistHashChanges(oldTable, newTable);
        persistenceDecision = new PlaylistReloadPersistenceDecision
        {
            NamesChanged = !string.Equals(oldTable.name, newTable.name, StringComparison.Ordinal)
                || !string.Equals(oldTable.org_name, newTable.org_name, StringComparison.Ordinal),
            EffectiveDataUriChanged = !Uri.Equals(oldTable.GetAbsoluteDataUrl(), newTable.GetAbsoluteDataUrl()),
            SourceUriCompleted = (oldTable.Header_url == null && newTable.Header_url != null)
                || (oldTable.Data_url == null && newTable.Data_url != null)
                || (oldTable.Page_url == null && newTable.Page_url != null),
            EntryFingerprintChanged = playlistContentDiffResult.HasChanges,
            HeaderKnownChanged = hashChangeResult.HeaderKnownChanged,
            HeaderHashInitialized = hashChangeResult.HeaderHashInitialized,
            HeaderHashMigrated = hashChangeResult.HeaderHashMigrated,
            DataKnownChanged = hashChangeResult.DataKnownChanged,
            DataHashInitialized = hashChangeResult.DataHashInitialized
        };
        hasContentChanges = persistenceDecision.UpdatesLastUpdate;
        hasStateToPersist = persistenceDecision.NeedsStatePersistence;

        Dictionary<string, List<BMSTableEntry>> newEntriesByMd5 = BuildEntryLookup(newTable.entries, entry => entry.md5, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<BMSTableEntry>> newEntriesBySha256 = BuildEntryLookup(newTable.entries, entry => entry.sha256, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<BMSTableEntry>> newEntriesByComparableRow = BuildComparableEntryLookup(newTable.entries);

        List<BMSTableEntry> matchedOldEntries = [.. oldTable.entries.Where(delegate (BMSTableEntry oe)
        {
            BMSTableEntry matchedNew = ResolveReloadedEntryMatch(oe, newEntriesByMd5, newEntriesBySha256, newEntriesByComparableRow);
            if (matchedNew == null)
            {
                return false;
            }
            matchedNew.memo = oe.memo;
            matchedNew.adddate = oe.adddate;
            matchedNew.is_removed = false;
            return true;
        })];

        DateTime oldLastUpdate = oldTable.last_update;
        DateTime reloadedLastUpdate = newTable.last_update;
        if (oldTable.playlist_id.HasValue)
        {
            newTable.last_update = persistenceDecision.UpdatesLastUpdate ? DateTime.Now : oldTable.last_update;
        }
        else if (persistenceDecision.UpdatesLastUpdate)
        {
            newTable.last_update = ((reloadedLastUpdate != default) ? reloadedLastUpdate : DateTime.Now);
        }
        else
        {
            newTable.last_update = ((reloadedLastUpdate != default) ? reloadedLastUpdate : oldTable.last_update);
        }

        List<BMSTableEntry> removedEntries = [.. oldTable.entries
            .Except(matchedOldEntries)
            .Select(entry => entry.CreatePlaylistReloadSnapshot())];
        foreach (BMSTableEntry item in removedEntries)
        {
            item.is_removed = true;
        }
        newTable.entries = [.. newTable.entries, .. removedEntries];
        bool lastUpdateChanged = newTable.last_update != oldLastUpdate;
        if (logLastUpdateDecision)
        {
            if (playlistContentDiffResult.HasChanges)
            {
                LogPlaylistContentDiff(newTable.name, playlistContentDiffResult);
            }
            Ribbit.Logging.NLogWrapper.FileLogger?.Info("playlist_resync last_update_decision table=" + (newTable.name ?? string.Empty) + " changed=" + persistenceDecision.UpdatesLastUpdate.ToString().ToLowerInvariant() + " entryFingerprintChanged=" + playlistContentDiffResult.HasChanges.ToString().ToLowerInvariant() + " headerChanged=" + hashChangeResult.HeaderKnownChanged.ToString().ToLowerInvariant() + " dataChanged=" + hashChangeResult.DataKnownChanged.ToString().ToLowerInvariant() + " headerInitialized=" + hashChangeResult.HeaderHashInitialized.ToString().ToLowerInvariant() + " headerMigrated=" + hashChangeResult.HeaderHashMigrated.ToString().ToLowerInvariant() + " dataInitialized=" + hashChangeResult.DataHashInitialized.ToString().ToLowerInvariant() + " persistHeader=" + persistenceDecision.NeedsHeaderPersistence.ToString().ToLowerInvariant() + " persistEntry=" + persistenceDecision.NeedsEntryPersistence.ToString().ToLowerInvariant() + " old=" + oldLastUpdate.ToString("O") + " reloaded=" + reloadedLastUpdate.ToString("O") + " final=" + newTable.last_update.ToString("O"));
        }
        return newTable;
    }

    private static PlaylistHashChangeResult AnalyzePlaylistHashChanges(BMSTable oldTable, BMSTable newTable)
    {
        var result = new PlaylistHashChangeResult();
        if (oldTable == null || newTable == null)
        {
            return result;
        }
        ApplyHeaderHashChange(oldTable, newTable, result);
        ApplyHashChange(
            oldTable.data_sha256,
            newTable.data_sha256,
            () => result.DataHashInitialized = true,
            () => result.DataKnownChanged = true);
        return result;
    }

    private static void ApplyHeaderHashChange(BMSTable oldTable, BMSTable newTable, PlaylistHashChangeResult result)
    {
        string normalizedOldHash = NormalizeHash(oldTable.header_sha256);
        string normalizedNewHash = NormalizeHash(newTable.header_sha256);
        if (string.Equals(normalizedOldHash, normalizedNewHash, StringComparison.Ordinal))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(normalizedOldHash) && !string.IsNullOrWhiteSpace(normalizedNewHash))
        {
            result.HeaderHashInitialized = true;
            return;
        }
        string loadedRawHeaderHash = NormalizeHash(newTable.LoadedRawHeaderSha256);
        if (!string.IsNullOrWhiteSpace(loadedRawHeaderHash)
            && string.Equals(normalizedOldHash, loadedRawHeaderHash, StringComparison.Ordinal))
        {
            result.HeaderHashMigrated = true;
            return;
        }
        result.HeaderKnownChanged = true;
    }

    private static void ApplyHashChange(string oldHash, string newHash, Action markInitialized, Action markKnownChanged)
    {
        string normalizedOldHash = NormalizeHash(oldHash);
        string normalizedNewHash = NormalizeHash(newHash);
        if (string.Equals(normalizedOldHash, normalizedNewHash, StringComparison.Ordinal))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(normalizedOldHash) && !string.IsNullOrWhiteSpace(normalizedNewHash))
        {
            markInitialized?.Invoke();
            return;
        }
        markKnownChanged?.Invoke();
    }

    private static Dictionary<string, List<BMSTableEntry>> BuildEntryLookup(IEnumerable<BMSTableEntry> entries, Func<BMSTableEntry, string> keySelector, IEqualityComparer<string> comparer)
    {
        return entries.Where(delegate (BMSTableEntry entry)
        {
            string text = keySelector(entry);
            return !string.IsNullOrWhiteSpace(text);
        }).GroupBy(entry => keySelector(entry), comparer).ToDictionary(group => group.Key, group => group.ToList(), comparer);
    }

    private static BMSTableEntry ResolveReloadedEntryMatch(BMSTableEntry oldEntry, Dictionary<string, List<BMSTableEntry>> entriesByMd5, Dictionary<string, List<BMSTableEntry>> entriesBySha256, Dictionary<string, List<BMSTableEntry>> entriesByComparableRow)
    {
        List<BMSTableEntry> list = GetEntryMatchCandidates(oldEntry.md5, entriesByMd5) ?? GetEntryMatchCandidates(oldEntry.sha256, entriesBySha256);
        if (list == null)
        {
            ComparablePlaylistEntryRow comparableRow = CreateComparablePlaylistEntryRow(oldEntry);
            if (comparableRow != null)
            {
                list = GetEntryMatchCandidates(comparableRow.Fingerprint, entriesByComparableRow);
            }
        }
        return SelectBestMatchedEntry(oldEntry, list);
    }

    private static Dictionary<string, List<BMSTableEntry>> BuildComparableEntryLookup(IEnumerable<BMSTableEntry> entries)
    {
        var dictionary = new Dictionary<string, List<BMSTableEntry>>(StringComparer.Ordinal);
        foreach (BMSTableEntry entry in entries ?? [])
        {
            ComparablePlaylistEntryRow comparableRow = CreateComparablePlaylistEntryRow(entry);
            if (comparableRow == null)
            {
                continue;
            }
            if (!dictionary.TryGetValue(comparableRow.Fingerprint, out List<BMSTableEntry> value))
            {
                value = [];
                dictionary[comparableRow.Fingerprint] = value;
            }
            value.Add(entry);
        }
        return dictionary;
    }

    internal static IReadOnlyList<ComparablePlaylistEntryRow> BuildComparablePlaylistEntryRows(IEnumerable<BMSTableEntry> entries)
    {
        if (entries == null)
        {
            return [];
        }
        return [.. entries.Select(CreateComparablePlaylistEntryRow).Where(row => row != null)];
    }

    internal static ComparablePlaylistEntryRow CreateComparablePlaylistEntryRow(BMSTableEntry entry)
    {
        if (entry == null)
        {
            return null;
        }
        var comparableRow = new ComparablePlaylistEntryRow
        {
            Md5 = entry.md5?.Trim(),
            Sha256 = entry.sha256?.Trim(),
            Level = NormalizeLevel(entry.level),
            Title = NormalizeText(entry.title),
            Artist = NormalizeText(entry.artist),
            Lr2BmsId = NormalizeText(entry.lr2_bmsid),
            Url = NormalizeText(entry.url),
            UrlDiff = NormalizeText(entry.url_diff),
            NameDiff = NormalizeText(entry.name_diff),
            Comment = NormalizeText(entry.comment)
        };
        if (!HasMeaningfulComparableContent(comparableRow))
        {
            return null;
        }
        return new ComparablePlaylistEntryRow
        {
            Md5 = comparableRow.Md5,
            Sha256 = comparableRow.Sha256,
            Level = comparableRow.Level,
            Title = comparableRow.Title,
            Artist = comparableRow.Artist,
            Lr2BmsId = comparableRow.Lr2BmsId,
            Url = comparableRow.Url,
            UrlDiff = comparableRow.UrlDiff,
            NameDiff = comparableRow.NameDiff,
            Comment = comparableRow.Comment,
            Fingerprint = BuildComparablePlaylistEntryFingerprint(comparableRow)
        };
    }

    internal static PlaylistContentDiffResult AnalyzePlaylistContentDiff(IEnumerable<ComparablePlaylistEntryRow> persistedRows, IEnumerable<ComparablePlaylistEntryRow> reloadedRows)
    {
        Dictionary<string, int> dictionary = BuildComparableRowFingerprintCounts(persistedRows);
        Dictionary<string, int> dictionary2 = BuildComparableRowFingerprintCounts(reloadedRows);
        var playlistContentDiffResult = new PlaylistContentDiffResult
        {
            PersistedOnlySamples = [],
            ReloadedOnlySamples = []
        };
        List<string> list = null;
        List<string> list2 = null;
        foreach (string item in dictionary.Keys.Union(dictionary2.Keys, StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            dictionary.TryGetValue(item, out int value);
            dictionary2.TryGetValue(item, out int value2);
            if (value == value2)
            {
                continue;
            }
            if (value > value2)
            {
                int num = value - value2;
                playlistContentDiffResult.PersistedOnlyCount += num;
                list ??= new List<string>(PlaylistDiffSampleLogCount);
                AppendDiffSamples(list, item, num);
            }
            else
            {
                int num2 = value2 - value;
                playlistContentDiffResult.ReloadedOnlyCount += num2;
                list2 ??= new List<string>(PlaylistDiffSampleLogCount);
                AppendDiffSamples(list2, item, num2);
            }
        }
        playlistContentDiffResult.HasChanges = playlistContentDiffResult.PersistedOnlyCount > 0 || playlistContentDiffResult.ReloadedOnlyCount > 0;
        playlistContentDiffResult.PersistedOnlySamples = (IReadOnlyList<string>)(list ?? (IReadOnlyList<string>)[]);
        playlistContentDiffResult.ReloadedOnlySamples = (IReadOnlyList<string>)(list2 ?? (IReadOnlyList<string>)[]);
        return playlistContentDiffResult;
    }

    internal static bool HasPlaylistContentChanges(IEnumerable<ComparablePlaylistEntryRow> persistedRows, IEnumerable<ComparablePlaylistEntryRow> reloadedRows)
    {
        return AnalyzePlaylistContentDiff(persistedRows, reloadedRows).HasChanges;
    }

    private static Dictionary<string, int> BuildComparableRowFingerprintCounts(IEnumerable<ComparablePlaylistEntryRow> rows)
    {
        var dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
        if (rows == null)
        {
            return dictionary;
        }
        foreach (ComparablePlaylistEntryRow row in rows.Where(row => row != null))
        {
            if (dictionary.TryGetValue(row.Fingerprint, out int value))
            {
                dictionary[row.Fingerprint] = value + 1;
            }
            else
            {
                dictionary[row.Fingerprint] = 1;
            }
        }
        return dictionary;
    }

    private static void AppendDiffSamples(List<string> samples, string fingerprint, int count)
    {
        if (samples == null || count <= 0)
        {
            return;
        }
        int num = PlaylistDiffSampleLogCount - samples.Count;
        if (num <= 0)
        {
            return;
        }
        for (int i = 0; i < count && i < num; i++)
        {
            samples.Add(fingerprint);
        }
    }

    private static void LogPlaylistContentDiff(string tableName, PlaylistContentDiffResult diffResult)
    {
        if (diffResult == null || !diffResult.HasChanges)
        {
            return;
        }
        Ribbit.Logging.NLogWrapper.FileLogger?.Info("playlist_resync diff_summary table=" + (tableName ?? string.Empty) + " persistedOnlyCount=" + diffResult.PersistedOnlyCount + " reloadedOnlyCount=" + diffResult.ReloadedOnlyCount + " sampleCount=" + PlaylistDiffSampleLogCount);
        Ribbit.Logging.NLogWrapper.FileLogger?.Info("playlist_resync diff_samples table=" + (tableName ?? string.Empty) + " persistedOnly=[" + JoinDiffSamplesForLog(diffResult.PersistedOnlySamples) + "] reloadedOnly=[" + JoinDiffSamplesForLog(diffResult.ReloadedOnlySamples) + "]");
    }

    private static string JoinDiffSamplesForLog(IEnumerable<string> samples)
    {
        IEnumerable<string> enumerable = samples ?? (IEnumerable<string>)[];
        return string.Join(", ", enumerable.Select(EscapeFingerprintForLog));
    }

    private static string EscapeFingerprintForLog(string fingerprint)
    {
        if (fingerprint == null)
        {
            return string.Empty;
        }
        return fingerprint.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }

    private static bool HasMeaningfulComparableContent(ComparablePlaylistEntryRow row)
    {
        return row != null && (!string.IsNullOrWhiteSpace(row.Md5) || !string.IsNullOrWhiteSpace(row.Sha256) || !string.IsNullOrWhiteSpace(row.Level) || !string.IsNullOrWhiteSpace(row.Title) || !string.IsNullOrWhiteSpace(row.Artist) || !string.IsNullOrWhiteSpace(row.Lr2BmsId) || !string.IsNullOrWhiteSpace(row.Url) || !string.IsNullOrWhiteSpace(row.UrlDiff) || !string.IsNullOrWhiteSpace(row.NameDiff) || !string.IsNullOrWhiteSpace(row.Comment));
    }

    private static string NormalizeHash(string value)
    {
        string text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return text.ToLowerInvariant();
    }

    private static string NormalizeText(string value)
    {
        if (value == null)
        {
            return string.Empty;
        }
        int num = value.IndexOf('\0');
        if (num >= 0)
        {
            value = value.Substring(0, num);
        }
        var stringBuilder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsControl(c) && c != '\r' && c != '\n' && c != '\t')
            {
                continue;
            }
            stringBuilder.Append(c);
        }
        return stringBuilder.ToString().Trim();
    }

    private static string NormalizeLevel(double? value)
    {
        if (!value.HasValue)
        {
            return string.Empty;
        }
        return value.Value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string BuildComparablePlaylistEntryFingerprint(ComparablePlaylistEntryRow row)
    {
        var stringBuilder = new StringBuilder();
        AppendComparableFingerprintPart(stringBuilder, row.Md5);
        AppendComparableFingerprintPart(stringBuilder, row.Sha256);
        AppendComparableFingerprintPart(stringBuilder, row.Level);
        AppendComparableFingerprintPart(stringBuilder, row.Title);
        AppendComparableFingerprintPart(stringBuilder, row.Artist);
        AppendComparableFingerprintPart(stringBuilder, row.Lr2BmsId);
        AppendComparableFingerprintPart(stringBuilder, row.Url);
        AppendComparableFingerprintPart(stringBuilder, row.UrlDiff);
        AppendComparableFingerprintPart(stringBuilder, row.NameDiff);
        AppendComparableFingerprintPart(stringBuilder, row.Comment);
        return stringBuilder.ToString();
    }

    private static void AppendComparableFingerprintPart(StringBuilder builder, string value)
    {
        string text = value ?? string.Empty;
        builder.Append(text.Length).Append(':').Append(text).Append('|');
    }

    private static List<BMSTableEntry> GetEntryMatchCandidates(string key, Dictionary<string, List<BMSTableEntry>> lookup)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }
        lookup.TryGetValue(key, out List<BMSTableEntry> value);
        if (value == null || value.Count == 0)
        {
            return null;
        }
        return value;
    }

    private static BMSTableEntry SelectBestMatchedEntry(BMSTableEntry oldEntry, List<BMSTableEntry> candidates)
    {
        if (candidates == null || candidates.Count == 0)
        {
            return null;
        }
        if (candidates.Count == 1)
        {
            return candidates[0];
        }
        return candidates.OrderBy(ne => Math.Abs((ne.level ?? 0.0) - (oldEntry.level ?? 0.0))).First();
    }

    /// <summary>
    /// プレイリストの構成差分有無を判定します。
    /// </summary>
    /// <param name="oldTable">既存プレイリスト。</param>
    /// <param name="newTable">再取得プレイリスト。</param>
    /// <param name="matchedOldEntryCount">新旧で対応付けられた既存エントリ数。</param>
    /// <returns>構成差分があれば <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="oldTable"/> または <paramref name="newTable"/> が <see langword="null"/> の場合。</exception>
    internal static bool HasPlaylistStructuralChanges(BMSTable oldTable, BMSTable newTable, int matchedOldEntryCount)
    {
        if (oldTable == null)
        {
            throw new ArgumentNullException("oldTable");
        }
        if (newTable == null)
        {
            throw new ArgumentNullException("newTable");
        }
        IReadOnlyList<string> oldFolderList = oldTable.folder_list;
        IReadOnlyList<string> newFolderList = newTable.folder_list;
        return newTable.entries.Count != matchedOldEntryCount || matchedOldEntryCount != oldTable.entries.Where(entry => !entry.is_removed).Count() || oldFolderList.Except(newFolderList).Any() || newFolderList.Except(oldFolderList).Any();
    }

}
