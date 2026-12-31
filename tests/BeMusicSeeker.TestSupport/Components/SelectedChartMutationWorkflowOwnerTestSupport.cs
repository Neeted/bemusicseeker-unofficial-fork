using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>複数の実行区分で同じ準備・観測を共有します。</summary>
internal static class SelectedChartMutationWorkflowOwnerTestSupport
{
    /// <summary>各ケースが渡す依存を使って検証対象の管理主体を構成し、既存の通知接続を維持します。</summary>
    internal static SelectedChartMutationWorkflowOwner CreateOwner(
        RecordingPresentation presentation,
        FakeUiDialogService dialogs,
        RecordingStore store,
        ChartFileOperationSynchronizer? gate = null,
        ChartMutationActivityOwner? activity = null)
    {
        activity ??= new();
        var owner = new SelectedChartMutationWorkflowOwner(
            () => UninitializedBmsLibrary.Create(),
            gate ?? new ChartFileOperationSynchronizer(),
            activity,
            presentation,
            dialogs,
            dialogs,
            store);
        owner.WorkflowChanged += presentation.OnWorkflowChanged;
        activity.ActivityChanged += presentation.OnActivityChanged;
        return owner;
    }

    /// <summary>各実行区分が同じ準備と観測を使うための共通補助です。</summary>
    internal static FakeUiDialogService AcceptedMessageDialogs()
    {
        return new FakeUiDialogService
        {
            ConfirmationResults = new Queue<UiDialogResult>([
                UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK)
            ]),
            DeleteConfirmationResult = AcceptedDeletion(wholeFolders: false)
        };
    }

    /// <summary>削除の一括確認を、フォルダごとの削除のチェックを指定した状態で承認した応答を作ります。</summary>
    internal static UiInteractionResult<bool> AcceptedDeletion(bool wholeFolders) => new(UiInteractionStatus.Accepted, wholeFolders);

    /// <summary>指定された譜面と操作条件を、そのまま検証対象へ渡す操作対象にまとめます。</summary>
    internal static ChartOperationTarget CreateTarget(
        string fileName,
        ChartOperationSourceScope sourceScope,
        bool isPending,
        ChartOperationCapabilities capabilities)
    {
        return new ChartOperationTarget(
            CreateChart(Path.Combine(@"C:\Songs", fileName)),
            null,
            sourceScope,
            isOwned: true,
            isPending,
            isPlaylistMissing: false,
            capabilities);
    }

    /// <summary>指定された識別・配置条件から、各ケースが観測する譜面値を作ります。</summary>
    internal static ChartFile CreateChart(string path)
    {
        return new ChartFile(ChartFileKind.Bms, path, "hash-" + Path.GetFileNameWithoutExtension(path), null, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
    }

    /// <summary>各実行区分が同じ準備と観測を使うための共通補助です。</summary>
    internal sealed class RecordingPresentation : IChartMutationPlaybackPort
    {
        internal List<string> Events { get; }

        internal RecordingPresentation(List<string>? events = null)
        {
            Events = events ?? [];
        }

        internal int PathRefreshCalls { get; private set; }

        /// <summary>本番store接続試験で停止の実終端だけを保留し、準備済み対象とFSの条件差を観測します。</summary>
        internal Func<Task>? BeforeStop { get; set; }

        internal void OnActivityChanged(object? sender, EventArgs e)
        {
            var activity = (ChartMutationActivityOwner)sender!;
            Events.Add(activity.IsActive ? "activity-start" : "activity-end");
        }

        internal void OnWorkflowChanged(
            object? sender,
            SelectedChartMutationWorkflowChangedEventArgs e)
        {
            switch (e)
            {
                case SelectedChartMutationRefreshSuppressionChangedEventArgs suppressionChanged:
                    if (suppressionChanged.IsSuppressed)
                    {
                        Events.Add(
                            suppressionChanged.Scope == SelectedChartMutationRefreshScope.Pending
                                ? "pending-refresh-start"
                                : "library-refresh-start");
                    }
                    else
                    {
                        Events.Add(
                            Events.Contains("pending-refresh-start") && !Events.Contains("library-refresh-end")
                                ? "pending-refresh-end"
                                : "library-refresh-end");
                    }
                    break;
                case SelectedChartMutationAppliedEventArgs mutationApplied:
                    if (mutationApplied.LibraryPathChanged)
                    {
                        PathRefreshCalls++;
                        Events.Add("path-refresh");
                    }
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(e),
                        e,
                        "Unsupported selected chart mutation workflow change.");
            }
        }

        public Task StopPlaybackForMutationAsync()
        {
            Events.Add("playback-stop");
            return BeforeStop?.Invoke() ?? Task.CompletedTask;
        }
    }

    /// <summary>各実行区分が同じ準備と観測を使うための共通補助です。</summary>
    internal class RecordingStore : ISelectedChartMutationStore
    {
        /// <summary>操作順の試験では、移動先のモデル判定を成功に固定します。</summary>
        public ChartMoveDestination CheckMoveDestination(BMSLibrary library, string destination) => new(destination);

        private readonly List<string>? events;

        internal RecordingStore(List<string>? events = null)
        {
            this.events = events;
        }

        internal IReadOnlyList<string> WholeFolderDeletePaths { get; set; } = [];

        /// <summary>登録解除の個別確認と保護の判定に使う、利用者登録のBMSルートです。</summary>
        internal IReadOnlyList<string> RegisteredUserRoots { get; set; } = [];

        /// <summary>保護の判定に使う現在の導入先です。</summary>
        internal string InstallDirectory { get; set; } = string.Empty;

        /// <summary>削除へ渡された方法です。削除を呼んでいなければnullです。</summary>
        internal bool? SentToRecycleBin { get; private set; }

        /// <summary>削除処理の途中を再現し、進捗の通知と取消の照会を各ケースから操作します。</summary>
        internal Action<ChartDeletionProgressControl>? DeletionBody { get; set; }

        internal IReadOnlyList<ChartFile> PendingCharts { get; private set; } = [];

        internal IReadOnlyList<string> ApprovedWholeFolderDeletePaths { get; private set; } = [];

        internal IReadOnlyList<LibraryChartRef> LibraryCharts { get; private set; } = [];

        internal int LibraryDeleteCalls { get; private set; }

        internal int PhysicalMutationStarts { get; private set; }

        /// <summary>対象別受付Pの取得結果です。falseにすると、確認後に対象別受付が使用中だった場合を再現します。</summary>
        internal bool PhysicalMutationAdmitted { get; set; } = true;

        public bool TryBeginPhysicalMutation(BMSLibrary library, IEnumerable<string> paths, out LibraryFileMutationLease? lease)
        { PhysicalMutationStarts++; lease = null; return PhysicalMutationAdmitted; }

        internal int PendingDeleteCalls { get; private set; }

        internal bool DeleteContainingPackageFoldersWhenNoBms { get; private set; }

        internal List<string> RenameOperations { get; } = [];

        internal int RenameCallCount { get; private set; }

        internal string MovedDirectory { get; private set; } = string.Empty;

        internal Exception? Failure { get; set; }

        public virtual LibraryChartRemovalPreflight PrepareLibraryChartRemoval(BMSLibrary library, IReadOnlyList<LibraryChartRef> charts)
            => new(charts.Select(chart => chart.ToChartFileIdentity()),
                WholeFolderDeletePaths, [], charts.Count, charts.Count(chart => chart.Token == null),
                registeredUserRoots: RegisteredUserRoots, installDirectory: InstallDirectory);

        public LibraryFileExtensionRenameBatch PrepareLibraryFileExtensionRenameBatch(
            BMSLibrary library, IReadOnlyList<ChartFile> charts, string newExtension)
            => new(charts, newExtension);

        internal LibraryChartRemovalOutcome RemovalOutcome { get; set; } = null!;

        public LibraryChartRemovalOutcome RemoveLibraryCharts(BMSLibrary library, LibraryChartRemovalPreflight prepared, bool sendToRecycleBin, IReadOnlyList<string> approvedWholeFolderDeletePaths, LibraryOperationNotices notices, ChartDeletionProgressControl progressControl, out Action? publication)
        {
            publication = null;
            IReadOnlyList<LibraryChartRef> charts = prepared.Targets.Select(chart => LibraryChartRef.FromChartFile(chart)).ToArray();
            ThrowIfConfigured();
            LibraryDeleteCalls++;
            SentToRecycleBin = sendToRecycleBin;
            events?.Add("store-library-delete");
            LibraryCharts = charts;
            ApprovedWholeFolderDeletePaths = approvedWholeFolderDeletePaths;
            DeletionBody?.Invoke(progressControl);
            return RemovalOutcome ?? new LibraryChartRemovalOutcome(charts.Select(chart => new LibraryChartRemovalTarget(chart.Path, LibraryChartRemovalState.Confirmed)), true, true);
        }

        public void RemovePendingCharts(BMSLibrary library, IReadOnlyList<ChartFile> charts, bool sendToRecycleBin, bool deleteContainingPackageFoldersWhenNoBms, LibraryOperationNotices notices, ChartDeletionProgressControl progressControl)
        {
            ThrowIfConfigured();
            PendingDeleteCalls++;
            events?.Add("store-pending-delete");
            SentToRecycleBin = sendToRecycleBin;
            PendingCharts = charts;
            DeleteContainingPackageFoldersWhenNoBms = deleteContainingPackageFoldersWhenNoBms;
            DeletionBody?.Invoke(progressControl);
        }

        public virtual LibraryMutationSessionReceipt RenameLibraryChartsWithReceipt(
            BMSLibrary library,
            IReadOnlyList<LibraryFileExtensionRenameBatch> batches,
            LibraryOperationNotices notices)
        {
            ThrowIfConfigured();
            events?.Add("store-library-rename");
            RenameOperations.AddRange(batches.Select(batch => "library:" + batch.NewExtension));
            RenameCallCount++;
            return LibraryMutationSessionReceipt.Empty;
        }

        public void RenamePendingCharts(BMSLibrary library, IReadOnlyList<ChartFile> charts, string newExtension, LibraryOperationNotices notices)
        {
            ThrowIfConfigured();
            events?.Add("store-pending-rename");
            RenameOperations.Add("pending:" + newExtension);
            RenameCallCount++;
        }

        public virtual LibraryMutationSessionReceipt MoveLibraryChartsWithReceipt(
            BMSLibrary library, ChartLibraryMoveRequest request,
            LibraryOperationNotices notices)
        {
            ThrowIfConfigured();
            events?.Add("store-move");
            MovedDirectory = request.NewParentDirectory;
            return new LibraryMutationSessionReceipt(
                [new LibraryMutationSessionTarget(request.Charts[0].Path, request.NewParentDirectory)],
                durableCommit: true,
                catalogChartPathChangeCount: 1,
                folderReferenceMoveCount: 1);
        }

        private void ThrowIfConfigured()
        {
            if (Failure != null)
            {
                throw Failure;
            }
        }
    }

    /// <summary>各実行区分が同じ準備と観測を使うための共通補助です。</summary>
    internal sealed class FakeUiDialogService : IUiDialogService, IChartDeleteConfirmationDialogPort
    {
        internal Queue<UiDialogResult> ConfirmationResults { get; set; } = new();

        /// <summary>削除の一括確認への固定の応答です。</summary>
        internal UiInteractionResult<bool> DeleteConfirmationResult { get; set; } = null!;

        /// <summary>削除の一括確認への応答を要求ごとに決めます。設定すると固定の応答より優先します。</summary>
        internal Func<ChartDeleteConfirmationRequest, Task<UiInteractionResult<bool>>>? DeleteConfirmationHandler { get; set; }

        internal List<ChartDeleteConfirmationRequest> DeleteConfirmations { get; } = [];

        internal List<UiMessageRequest> Messages { get; } = [];
        internal Action? OnMessage { get; set; }
        internal Action? OnConfirmation { get; set; }
        internal Action<UiConfirmationRequest>? ConfirmationObserved { get; set; }
        internal Func<UiConfirmationRequest, Task<UiDialogResult>>? ConfirmationHandler { get; set; }
        internal TaskCompletionSource<UiDialogResult>? FirstConfirmation { get; set; }
        internal TaskCompletionSource<bool>? ConfirmationReached { get; set; }
        private int confirmationCount;

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, CancellationToken cancellationToken = default)
        {
            Messages.Add(request);
            OnMessage?.Invoke();
            return Task.FromResult(UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK));
        }

        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            ConfirmationObserved?.Invoke(request);
            if (ConfirmationHandler != null) { return ConfirmationHandler(request); }
            confirmationCount++;
            if (confirmationCount == 1)
            {
                OnConfirmation?.Invoke();
                ConfirmationReached?.TrySetResult(true);
                if (FirstConfirmation != null) { return FirstConfirmation.Task; }
            }
            if (ConfirmationResults.Count == 0)
            {
                throw new InvalidOperationException("No confirmation result configured.");
            }
            return Task.FromResult(ConfirmationResults.Dequeue());
        }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(UiWindowDialogRequest<TWindow, TResult> request, CancellationToken cancellationToken = default)
            where TWindow : Window
        {
            throw new NotSupportedException();
        }

        public Task<UiInteractionResult<bool>> ShowAsync(ChartDeleteConfirmationRequest request)
        {
            DeleteConfirmations.Add(request);
            return DeleteConfirmationHandler?.Invoke(request) ?? Task.FromResult(DeleteConfirmationResult);
        }

        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

}
