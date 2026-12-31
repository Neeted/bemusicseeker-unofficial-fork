using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models.Utils;
using Microsoft.VisualBasic.FileIO;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal enum RenameInvalidExtensionAction
{
    Renamed,
    DeletedAsDuplicate,
    Skipped
}

internal sealed class RenameInvalidExtensionOutcome
{
    public RenameInvalidExtensionAction Action { get; set; }

    public string FinalPath { get; set; }

    public Exception FailureException { get; set; }

    public bool FailedDuringDelete { get; set; }
}

internal sealed class FileCollisionResolutionResult
{
    public string FinalPath { get; set; }

    public string SourceHash { get; set; }

    public string DuplicatePath { get; set; }

    public bool DuplicateMatched { get; set; }

    public bool EncounteredFileCollision { get; set; }

    public bool AnyHashUnavailable { get; set; }

    public bool AnyHashDifferent { get; set; }
}

/// <summary>
/// 保留項目や導入先修正に必要な識別・配置・存在・安全属性を既存の処理境界で捕捉します。
/// 通常削除と拡張子変更のprepared要求はこのFS捕捉値を持たず、不変ChartFileを使います。
/// </summary>
internal sealed class LibraryFileOperationTargetSnapshot
{
    /// <summary>既に捕捉した基本値と安全属性から、変更不能な操作対象を構成します。</summary>
    internal LibraryFileOperationTargetSnapshot(
        ChartFile chartSnapshot,
        string sourcePath,
        string md5,
        string sha256,
        bool sourceFileExisted,
        bool sourceFileIsReparsePoint,
        bool sourceFileSafetyFactsAvailable)
    {
        ChartSnapshot = chartSnapshot;
        SourcePath = sourcePath;
        Md5 = md5;
        Sha256 = sha256;
        SourceFileExisted = sourceFileExisted;
        SourceFileIsReparsePoint = sourceFileIsReparsePoint;
        SourceFileSafetyFactsAvailable = sourceFileSafetyFactsAvailable;
    }

    internal ChartFile ChartSnapshot { get; }

    /// <summary>確認時点の所持項目識別です。配置と内容が同じ別項目へ置換されても継承しません。</summary>
    internal OwnedChartToken Token => ChartSnapshot?.Token;

    internal string SourcePath { get; }

    internal string Md5 { get; }

    internal string Sha256 { get; }

    internal bool SourceFileExisted { get; }

    internal bool SourceFileIsReparsePoint { get; }

    internal bool SourceFileSafetyFactsAvailable { get; }

    internal ChartFileKind Kind => ChartSnapshot.Kind;

    internal string PrimaryHash => !string.IsNullOrWhiteSpace(Md5) ? Md5 : Sha256;

    internal static LibraryFileOperationTargetSnapshot FromChart(ChartFile chart, bool captureSourceFileExistence = true)
    {
        if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
        {
            return null;
        }

        bool sourceFileExisted = !captureSourceFileExistence || LongPathFileSystem.FileExists(chart.Path);
        bool sourceFileIsReparsePoint = false;
        bool sourceFileSafetyFactsAvailable = !captureSourceFileExistence || !sourceFileExisted;
        if (captureSourceFileExistence && sourceFileExisted)
        {
            try
            {
                sourceFileIsReparsePoint = (LongPathFileSystem.GetAttributes(chart.Path) & FileAttributes.ReparsePoint) != 0;
                sourceFileSafetyFactsAvailable = true;
            }
            catch (Exception ex) when (ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException
                || ex is SecurityException)
            {
                sourceFileSafetyFactsAvailable = false;
            }
        }
        return new LibraryFileOperationTargetSnapshot(
            ChartFileProjection.ToImmutableSnapshot(chart),
            chart.Path,
            chart.Md5,
            chart.Sha256,
            sourceFileExisted,
            sourceFileIsReparsePoint,
            sourceFileSafetyFactsAvailable);
    }

    internal bool HasSameLiveIdentity(ChartFile chart)
    {
        if (chart == null || Kind != chart.Kind)
        {
            return false;
        }

        if (!ReferenceEquals(Token, chart.Token))
        {
            return false;
        }
        string currentPath = chart.Path;
        string currentMd5 = chart.Md5;
        string currentSha256 = chart.Sha256;
        return string.Equals(SourcePath, currentPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Md5 ?? string.Empty, currentMd5 ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Sha256 ?? string.Empty, currentSha256 ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    internal bool TryValidateCurrentSource(out Exception failure)
    {
        failure = null;
        if (string.IsNullOrWhiteSpace(SourcePath))
        {
            failure = new InvalidOperationException("Pending chart source path is empty.");
            return false;
        }
        if (!LongPathFileSystem.FileExists(SourcePath))
        {
            failure = new FileNotFoundException("Pending chart source file was not found.", SourcePath);
            return false;
        }
        try
        {
            FileAttributes attributes = LongPathFileSystem.GetAttributes(SourcePath);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                failure = new IOException("Pending chart source is not a file.");
                return false;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                failure = new IOException("Pending chart source reparse points are not supported.");
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException
            || ex is UnauthorizedAccessException
            || ex is ArgumentException
            || ex is NotSupportedException
            || ex is SecurityException)
        {
            failure = ex;
            return false;
        }
    }


}

/// <summary>
/// Immutable source/path facts consumed by the invalid-extension executor.
/// No chart, package, collection, or storage-owner reference is retained.
/// </summary>
internal sealed class LegacyInvalidExtensionRenamePlan
{
    internal LegacyInvalidExtensionRenamePlan(IEnumerable<LegacyInvalidExtensionRenamePlanItem> items)
    {
        Items = Array.AsReadOnly([.. (items ?? []).Where(item => item != null)]);
    }

    internal IReadOnlyList<LegacyInvalidExtensionRenamePlanItem> Items { get; }
}

internal sealed class LegacyInvalidExtensionRenamePlanItem
{
    internal LegacyInvalidExtensionRenamePlanItem(
        string sourcePath,
        string requestedPath,
        string sourceHashHint,
        bool rejectUnsafeSource)
    {
        SourcePath = sourcePath;
        RequestedPath = requestedPath;
        SourceHashHint = sourceHashHint;
        RejectUnsafeSource = rejectUnsafeSource;
    }

    internal string SourcePath { get; }

    internal string RequestedPath { get; }

    internal string SourceHashHint { get; }

    internal bool RejectUnsafeSource { get; }
}

internal sealed class LegacyInvalidExtensionRenameExecutionResult
{
    internal List<LegacyInvalidExtensionRenameExecutionItem> Items { get; } = [];

    internal int RenamedCount { get; set; }

    internal int DuplicateDeletedCount { get; set; }

    internal int SkippedCount { get; set; }

    internal int FailedCount { get; set; }

    internal long TotalMs { get; set; }
}

internal sealed class LegacyInvalidExtensionRenameExecutionItem
{
    internal LegacyInvalidExtensionRenameExecutionItem(
        LegacyInvalidExtensionRenamePlanItem planItem,
        RenameInvalidExtensionOutcome outcome)
    {
        PlanItem = planItem;
        Outcome = outcome;
    }

    internal LegacyInvalidExtensionRenamePlanItem PlanItem { get; }

    internal RenameInvalidExtensionOutcome Outcome { get; }
}

/// <summary>
/// Immutable library-removal plan.  The executor consumes path/kind
/// facts only; the owner binds successful indexes back to current storage
/// owners after the filesystem phase.
/// </summary>
internal sealed class LibraryChartRemovalPlan
{
    internal IReadOnlyList<LibraryChartRemovalPlanTarget> Targets { get; init; } = [];

    internal IReadOnlyList<LibraryChartRemovalPlanFolder> Folders { get; init; } = [];

    internal IReadOnlyList<LibraryChartRemovalInstallDestinationTarget> InstallDestinationTargets { get; init; } = [];
}

internal sealed class LibraryChartRemovalPlanTarget
{
    internal int Index { get; init; }

    internal ChartFileKind Kind { get; init; }

    internal string Path { get; init; }

    internal string Md5 { get; init; }

    internal string Sha256 { get; init; }
}

internal sealed class LibraryChartRemovalPlanFolder
{
    internal string Path { get; init; }

    internal bool DeleteWholeFolder { get; init; }

    internal IReadOnlyList<int> TargetIndexes { get; init; } = [];

    /// <summary>
    /// Earlier descendant targets whose successful deletion is required before
    /// this approved folder may be deleted recursively. Selection is not success.
    /// </summary>
    internal IReadOnlyList<int> RequiredRemovedTargetIndexes { get; init; } = [];
}

internal sealed class LibraryChartRemovalInstallDestinationTarget
{
    internal string FolderPath { get; init; }

    internal ChartFileKind Kind { get; init; }

    internal string Path { get; init; }

    internal string Md5 { get; init; }

    internal string Sha256 { get; init; }

    internal bool IsPendingPackageEntry { get; init; }
}

internal sealed class LibraryChartRemovalExecutionResult
{
    /// <summary>Filesystem facts recorded at the existing API call sites, without additional probes.</summary>
    internal List<LibraryChartRemovalTarget> Targets { get; } = [];

    internal List<int> RemovedTargetIndexes { get; } = [];

    internal List<string> DeletedFolderPaths { get; } = [];

    internal List<LibraryDeleteFailure> Failures { get; } = [];

    internal int FolderDeleteCount { get; set; }

    internal int FileDeleteCount { get; set; }

    /// <summary>取消により、残りの対象に触れずに止めたかどうかです。残した対象は <see cref="Targets"/> に含めません。</summary>
    internal bool IsCanceled { get; set; }
}

/// <summary>
/// Builds and executes file-system mutations against snapshots owned by BMSLibrary.
/// The facade must acquire the required locks before invoking this service.
/// </summary>
internal sealed class BmsLibraryLibraryFileOperationsService
{
    public void MoveFolder(
        string srcDir,
        string dstDir,
        IFileMutationService fileMutationService,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions)
    {
        fileMutationService.MoveDirectory(srcDir, dstDir, overwrite: false, recursiveDirectoryTreeFileMutationOptions);
    }

    /// <summary>確認前に捕捉したindex・物理包含を共用し、適用直前に照合済みの現在hashと承認結果から実行計画を作ります。子の全体削除Noは祖先のYesより優先し資源を保ちます。</summary>
    internal LibraryChartRemovalPlan BuildLibraryChartRemovalPlan(
        LibraryChartRemovalSelection selection,
        IEnumerable<LibraryChartRef> canonicalCharts,
        ILibraryChartCanonicalLookup libraryChartLookup,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts,
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<string> approvedWholeFolderDeletePaths)
    {
        libraryChartLookup ??= LibraryChartRefIndexSnapshot.Empty;
        List<LibraryChartRef> targets = [.. canonicalCharts];
        var planTargets = new List<LibraryChartRemovalPlanTarget>(targets.Count);
        for (int index = 0; index < targets.Count; index++)
        {
            LibraryChartRef chart = targets[index];
            planTargets.Add(new LibraryChartRemovalPlanTarget
            {
                Index = index,
                Kind = chart.Kind,
                Path = chart.Path,
                Md5 = chart.Md5,
                Sha256 = chart.Sha256
            });
        }

        var approvedPaths = new HashSet<string>(
            (approvedWholeFolderDeletePaths ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path)),
            StringComparer.OrdinalIgnoreCase);
        var folderPlans = new List<LibraryChartRemovalPlanFolder>();
        bool[] wholeFolderTargets = new bool[targets.Count];
        foreach (LibraryChartRemovalPlanFolder folder in selection.Folders)
        {
            bool canDeleteWholeFolder = libraryChartLookup.AreAllChartRefsUnderRealPathSelected(folder.Path, selection.SelectedRows);
            // 子のNoは親のYesより優先します。同じ包含indexから、資源を残す子がある祖先も譜面だけへ限定します。
            bool deleteWholeFolder = canDeleteWholeFolder && approvedPaths.Contains(folder.Path)
                && folder.RequiredRemovedTargetIndexes.All(index => wholeFolderTargets[index]);
            foreach (int index in folder.TargetIndexes) { wholeFolderTargets[index] = deleteWholeFolder; }
            folderPlans.Add(new LibraryChartRemovalPlanFolder
            {
                Path = folder.Path,
                DeleteWholeFolder = deleteWholeFolder,
                TargetIndexes = folder.TargetIndexes,
                RequiredRemovedTargetIndexes = folder.RequiredRemovedTargetIndexes
            });
        }

        var installDestinationTargets = new List<LibraryChartRemovalInstallDestinationTarget>();
        List<LibraryChartRemovalPlanFolder> wholeFolders = [.. folderPlans.Where(folder => folder.DeleteWholeFolder)];
        Dictionary<string, List<PackageChartEntry>> pendingEntriesByFolder = GroupPendingEntriesByInstallDestinationFolder(
            pendingPackages, wholeFolders.Select(folder => folder.Path));
        foreach (LibraryChartRemovalPlanFolder folder in wholeFolders)
        {
            foreach (LibraryInstallDestinationChange target in EnumerateInstallDestinationTargetsUnderFolder(
                pendingEntriesByFolder,
                installDestinationOverlayCharts,
                folder.Path))
            {
                ChartFile chart = target.Entry?.Chart ?? target.Chart;
                if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
                {
                    continue;
                }
                installDestinationTargets.Add(new LibraryChartRemovalInstallDestinationTarget
                {
                    FolderPath = folder.Path,
                    Kind = chart.Kind,
                    Path = chart.Path,
                    Md5 = chart.Md5,
                    Sha256 = chart.Sha256,
                    IsPendingPackageEntry = target.Entry != null
                });
            }
        }

        return new LibraryChartRemovalPlan
        {
            Targets = new List<LibraryChartRemovalPlanTarget>(planTargets).AsReadOnly(),
            Folders = new List<LibraryChartRemovalPlanFolder>(folderPlans).AsReadOnly(),
            InstallDestinationTargets = new List<LibraryChartRemovalInstallDestinationTarget>(installDestinationTargets).AsReadOnly()
        };
    }

    /// <summary>準備済みindexと物理scopeの計画を実行します。子の実成功だけを親再帰削除の条件とし、失敗した子を親から再試行しません。成功factsは呼出元が一回のsessionへ反映します。</summary>
    /// <param name="progressControl">対象の処理前に取消を照会し、件数を伝える窓口です。取消後は残りの対象に触れず、結果にも加えません。</param>
    /// <param name="beforeFolderDelete">フォルダごとの削除の直前に、消える前の内容を読むための窓口です。例外を投げず、削除の可否も変えません。</param>
    internal LibraryChartRemovalExecutionResult ExecuteLibraryChartRemovalPlan(
        LibraryChartRemovalPlan plan,
        bool sendToRecycleBin,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        FileMutationOptions recursiveDirectoryTreeFileMutationOptions,
        ChartDeletionProgressControl progressControl = null,
        Action<string> beforeFolderDelete = null)
    {
        var result = new LibraryChartRemovalExecutionResult();
        if (plan == null)
        {
            return result;
        }

        RecycleOption recycleOption = sendToRecycleBin
            ? RecycleOption.SendToRecycleBin
            : RecycleOption.DeletePermanently;
        var removedTargetIndexes = new HashSet<int>();
        // Selected catalog rows keep exact identity, while Windows filesystem aliases share one mutation result.
        // Only indexes already present in this plan are propagated; an unselected catalog alias is never added.
        var failedPhysicalTargets = new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
        var targetIndexesByPhysicalPath = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (LibraryChartRemovalPlanTarget target in plan.Targets ?? [])
        {
            if (target == null)
            {
                continue;
            }

            string physicalPathKey = LibraryChartRemovalSelection.PhysicalPath(target.Path);
            if (!targetIndexesByPhysicalPath.TryGetValue(physicalPathKey, out List<int> physicalTargetIndexes))
            {
                physicalTargetIndexes = [];
                targetIndexesByPhysicalPath[physicalPathKey] = physicalTargetIndexes;
            }
            physicalTargetIndexes.Add(target.Index);
        }
        var recordedTargetIndexes = new HashSet<int>();
        int totalTargetCount = targetIndexesByPhysicalPath.Values.Sum(indexes => indexes.Count);
        string lastPath = null;

        foreach (LibraryChartRemovalPlanFolder folder in plan.Folders ?? [])
        {
            if (folder == null)
            {
                continue;
            }
            if (result.IsCanceled)
            {
                break;
            }
            if (folder.DeleteWholeFolder
                && folder.RequiredRemovedTargetIndexes.All(removedTargetIndexes.Contains))
            {
                if (!TryBeginTarget(folder.Path))
                {
                    break;
                }
                if (!LongPathFileSystem.DirectoryExists(folder.Path))
                {
                    RecordFolderTargets(folder, LibraryChartRemovalState.NotExecuted);
                    continue;
                }
                beforeFolderDelete?.Invoke(folder.Path);
                try
                {
                    fileMutationService.DeleteDirectoryShell(
                        folder.Path,
                        UIOption.OnlyErrorDialogs,
                        recycleOption,
                        recursiveDirectoryTreeFileMutationOptions);
                    result.FolderDeleteCount++;
                    result.DeletedFolderPaths.Add(folder.Path);
                    foreach (int targetIndex in folder.TargetIndexes ?? [])
                    {
                        ConfirmPhysicalTargetGroup(targetIndex);
                    }
                    RecordFolderTargets(folder, LibraryChartRemovalState.Confirmed);
                }
                catch (Exception exception)
                {
                    RecordFolderTargets(folder, LibraryChartRemovalState.Unconfirmed, exception);
                    result.Failures.Add(new LibraryDeleteFailure
                    {
                        Path = folder.Path,
                        Exception = exception,
                        IsDirectory = true
                    });
                }
                continue;
            }

            foreach (int targetIndex in folder.TargetIndexes ?? [])
            {
                LibraryChartRemovalPlanTarget target = targetIndex >= 0 && targetIndex < plan.Targets.Count
                    ? plan.Targets[targetIndex]
                    : null;
                if (target == null)
                {
                    continue;
                }
                string physicalPathKey = LibraryChartRemovalSelection.PhysicalPath(target.Path);
                if (removedTargetIndexes.Contains(target.Index))
                {
                    RecordTarget(target, LibraryChartRemovalState.Confirmed);
                    continue;
                }
                if (failedPhysicalTargets.TryGetValue(physicalPathKey, out Exception priorFailure))
                {
                    RecordTarget(target, LibraryChartRemovalState.Unconfirmed, priorFailure);
                    continue;
                }
                if (!TryBeginTarget(target.Path))
                {
                    break;
                }

                try
                {
                    string existingPhysicalPath = FindExistingPhysicalTargetPath(physicalPathKey);
                    if (existingPhysicalPath != null)
                    {
                        fileMutationService.DeleteFileShell(
                            existingPhysicalPath,
                            UIOption.OnlyErrorDialogs,
                            recycleOption,
                            targetOnlyFileMutationOptions);
                        result.FileDeleteCount++;
                        ConfirmPhysicalTargetGroup(target.Index);
                        RecordTarget(target, LibraryChartRemovalState.Confirmed);
                    }
                    else
                    {
                        RecordTarget(target, LibraryChartRemovalState.NotExecuted);
                    }
                }
                catch (Exception exception)
                {
                    failedPhysicalTargets[physicalPathKey] = exception;
                    RecordTarget(target, LibraryChartRemovalState.Unconfirmed, exception);
                    result.Failures.Add(new LibraryDeleteFailure
                    {
                        Path = target.Path,
                        Exception = exception,
                        IsDirectory = false
                    });
                }
            }
        }
        if (result.IsCanceled)
        {
            // 同じ物理ファイルを指す選択済みの別名行は、一回の削除で確定しています。後続の反復へ進まなくても成功から漏らしません。
            foreach (int index in result.RemovedTargetIndexes.Where(index => !recordedTargetIndexes.Contains(index)).ToArray())
            {
                RecordTarget(plan.Targets[index], LibraryChartRemovalState.Confirmed);
            }
        }
        if (lastPath != null)
        {
            progressControl?.Report(recordedTargetIndexes.Count, totalTargetCount, lastPath);
        }
        return result;

        bool TryBeginTarget(string path)
        {
            if (progressControl == null)
            {
                return true;
            }
            if (progressControl.IsCancellationRequested)
            {
                result.IsCanceled = true;
                return false;
            }
            lastPath = path;
            progressControl.Report(recordedTargetIndexes.Count, totalTargetCount, path);
            return true;
        }

        void RecordTarget(LibraryChartRemovalPlanTarget target, LibraryChartRemovalState state, Exception failure = null)
        {
            recordedTargetIndexes.Add(target.Index);
            result.Targets.Add(new(target.Path, state, failure));
        }

        void RecordFolderTargets(LibraryChartRemovalPlanFolder folder, LibraryChartRemovalState state, Exception failure = null)
        {
            foreach (int index in folder.TargetIndexes ?? [])
            {
                RecordTarget(plan.Targets[index], state, failure);
            }
        }

        void ConfirmPhysicalTargetGroup(int targetIndex)
        {
            if (targetIndex < 0 || targetIndex >= plan.Targets.Count)
            {
                return;
            }

            string physicalPathKey = LibraryChartRemovalSelection.PhysicalPath(plan.Targets[targetIndex].Path);
            if (!targetIndexesByPhysicalPath.TryGetValue(physicalPathKey, out List<int> physicalTargetIndexes))
            {
                physicalTargetIndexes = [targetIndex];
            }
            foreach (int physicalTargetIndex in physicalTargetIndexes)
            {
                if (removedTargetIndexes.Add(physicalTargetIndex))
                {
                    result.RemovedTargetIndexes.Add(physicalTargetIndex);
                }
            }
        }

        string FindExistingPhysicalTargetPath(string physicalPathKey)
        {
            if (!targetIndexesByPhysicalPath.TryGetValue(physicalPathKey, out List<int> physicalTargetIndexes))
            {
                return null;
            }

            foreach (int physicalTargetIndex in physicalTargetIndexes)
            {
                if (physicalTargetIndex < 0 || physicalTargetIndex >= plan.Targets.Count)
                {
                    continue;
                }

                string candidatePath = plan.Targets[physicalTargetIndex].Path;
                if (LongPathFileSystem.FileExists(candidatePath))
                {
                    return candidatePath;
                }
            }
            return null;
        }


    }

    /// <summary>
    /// Creates the immutable path plan shared by normal and pending legacy
    /// extension rename routes.
    /// </summary>
    internal LegacyInvalidExtensionRenamePlan BuildInvalidExtensionRenamePlan(
        IEnumerable<LibraryFileOperationTargetSnapshot> targets,
        string newExt,
        bool rejectUnsafeSource = false)
    {
        return new LegacyInvalidExtensionRenamePlan((targets ?? [])
            .Where(target => target != null
                && target.SourceFileExisted
                && !string.IsNullOrWhiteSpace(target.SourcePath))
            .Select(target => new LegacyInvalidExtensionRenamePlanItem(
                target.SourcePath,
                Path.Combine(
                    Path.GetDirectoryName(target.SourcePath) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(target.SourcePath) + newExt),
                target.PrimaryHash,
                rejectUnsafeSource)));
    }

    /// <summary>通常要求の固定配置と現在hashから計画を作り、FS観測は既存の実行直前処理へ委ねます。</summary>
    internal LegacyInvalidExtensionRenamePlan BuildInvalidExtensionRenamePlan(
        IEnumerable<ChartFile> targets, string newExt, bool rejectUnsafeSource = false)
        => new((targets ?? []).Where(chart => !string.IsNullOrWhiteSpace(chart?.Path))
            .Select(chart => new LegacyInvalidExtensionRenamePlanItem(chart.Path,
                Path.Combine(Path.GetDirectoryName(chart.Path) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(chart.Path) + newExt),
                !string.IsNullOrWhiteSpace(chart.Md5) ? chart.Md5 : chart.Sha256, rejectUnsafeSource)));

    /// <summary>
    /// Executes an immutable extension-rename plan without touching live chart
    /// or package state.
    /// </summary>
    internal LegacyInvalidExtensionRenameExecutionResult ExecuteInvalidExtensionRenamePlan(
        LegacyInvalidExtensionRenamePlan plan,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        Action<string> logInfo = null,
        Action<Exception, string> logWarn = null)
    {
        var result = new LegacyInvalidExtensionRenameExecutionResult();
        if (plan == null)
        {
            return result;
        }
        var stopwatch = Stopwatch.StartNew();
        foreach (LegacyInvalidExtensionRenamePlanItem item in plan.Items)
        {
            RenameInvalidExtensionOutcome outcome = ProcessInvalidExtensionRename(
                item.SourcePath,
                item.RequestedPath,
                item.SourceHashHint,
                fileMutationService,
                targetOnlyFileMutationOptions,
                logInfo,
                logWarn,
                item.RejectUnsafeSource);
            result.Items.Add(new LegacyInvalidExtensionRenameExecutionItem(item, outcome));
            switch (outcome.Action)
            {
                case RenameInvalidExtensionAction.Renamed:
                    result.RenamedCount++;
                    break;
                case RenameInvalidExtensionAction.DeletedAsDuplicate:
                    result.DuplicateDeletedCount++;
                    break;
                default:
                    result.SkippedCount++;
                    if (outcome.FailureException != null)
                    {
                        result.FailedCount++;
                    }
                    break;
            }
        }
        stopwatch.Stop();
        result.TotalMs = stopwatch.ElapsedMilliseconds;
        return result;
    }

    /// <summary>単独呼出しの選択を解決して操作内対応を作り、通常削除と同じ候補判定へ渡します。</summary>
    public List<string> GetWholeFolderDeleteCandidatePaths(
        IEnumerable<LibraryChartRef> charts,
        ILibraryChartCanonicalLookup libraryChartLookup)
    {
        List<LibraryChartRef> inputCharts = [.. (charts ?? []).Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))];
        libraryChartLookup ??= LibraryChartRefIndexSnapshot.Empty;
        CanonicalChartResolveResult resolveResult = libraryChartLookup.ResolveCanonicalCharts(inputCharts);
        return GetWholeFolderDeleteCandidatePaths(new LibraryChartRemovalSelection(resolveResult.CanonicalCharts), libraryChartLookup);
    }

    /// <summary>固定した対象index・物理scopeを候補判定にも使い、種別・完全一致の選択集合をそのまま参照します。</summary>
    internal List<string> GetWholeFolderDeleteCandidatePaths(
        LibraryChartRemovalSelection selection, ILibraryChartCanonicalLookup libraryChartLookup)
    {
        List<string> result = [];
        foreach (LibraryChartRemovalPlanFolder folder in selection.Folders)
        {
            if (libraryChartLookup.AreAllChartRefsUnderRealPathSelected(folder.Path, selection.SelectedRows))
            {
                result.Add(folder.Path);
            }
        }
        return result;
    }

    /// <summary>
    /// 指定folderの移動結果からcatalogとpackage参照のfactsを捕捉します。
    /// </summary>
    /// <param name="srcDir">移動元folder。</param>
    /// <param name="dstDir">移動先folder。</param>
    /// <param name="sourceCharts">移動元配下のchart参照。</param>
    /// <param name="installDestinationOverlayCharts">現在のinstall destination overlay。</param>
    /// <param name="pendingPackages">pending package参照。</param>
    /// <param name="installedPackages">installed package参照。</param>
    /// <param name="unregister">移動ではなくcatalogから登録解除するかどうか。</param>
    /// <param name="notifyStorageRowPathChanges">storage row path通知を要求するかどうか。</param>
    /// <returns>catalog facts、package参照facts、通知方針。</returns>
    public LibraryFolderMoveFacts BuildFolderMoveFacts(
        string srcDir,
        string dstDir,
        IEnumerable<LibraryChartRef> sourceCharts,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts,
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<ChartPackage> installedPackages,
        bool unregister,
        bool notifyStorageRowPathChanges = true)
    {
        var removeRequests = new List<OwnedChartRemoveRequest>();
        var chartPathChanges = new List<LibraryChartPathChange>();
        var folderPathChanges = new List<LibraryFolderPathChange>();
        var installDestinationChanges = new List<LibraryInstallDestinationChange>();
        var installedPackagePathChanges = new List<LibraryInstalledPackagePathChange>();
        List<LibraryChartRef> targetCharts = [.. (sourceCharts ?? [])
            .Where(chart => IsChartUnderFolder(chart, srcDir))];
        if (unregister)
        {
            removeRequests.AddRange(targetCharts
                .Select(ToChartFile)
                .Select(OwnedChartRemoveRequest.FromChart)
                .Where(request => request != null));
            return new LibraryFolderMoveFacts(
                new LibraryCatalogMutationFacts(removeRequests, [], []),
                LibraryPackageReferenceFacts.Empty,
                LibraryStorageRowPathNotificationPolicy.Suppressed);
        }
        installDestinationChanges.AddRange(EnumerateInstallDestinationChangesUnderFolder(pendingPackages, installDestinationOverlayCharts, srcDir, dstDir));
        foreach (ChartPackage installedPackage in installedPackages ?? [])
        {
            if (!string.IsNullOrWhiteSpace(installedPackage?.path)
                && (installedPackage.path + Path.DirectorySeparatorChar).StartsWith(srcDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                installedPackagePathChanges.Add(new LibraryInstalledPackagePathChange
                {
                    Package = installedPackage,
                    NewPath = installedPackage.path.ReplaceFromStart(srcDir, dstDir, isIgnoreCase: true)
                });
            }
        }
        folderPathChanges.Add(new LibraryFolderPathChange
        {
            OldFolderPath = srcDir,
            NewFolderPath = dstDir,
            IncludesDescendants = true
        });
        foreach (IGrouping<string, LibraryChartRef> group in targetCharts
            .Where(chart => chart.Kind == ChartFileKind.Bms)
            .GroupBy(target => Path.GetDirectoryName(target.Path)))
        {
            foreach (LibraryChartRef chart in group)
            {
                chartPathChanges.Add(new LibraryChartPathChange
                {
                    Chart = ToChartFile(chart),
                    OldPath = chart.Path,
                    NewPath = chart.Path.ReplaceFromStart(srcDir, dstDir, isIgnoreCase: true)
                });
            }
        }
        foreach (LibraryChartRef chart in targetCharts.Where(chart => chart.Kind == ChartFileKind.Bmson))
        {
            chartPathChanges.Add(new LibraryChartPathChange
            {
                Chart = ToChartFile(chart),
                OldPath = chart.Path,
                NewPath = chart.Path.ReplaceFromStart(srcDir, dstDir, isIgnoreCase: true)
            });
        }
        return new LibraryFolderMoveFacts(
            new LibraryCatalogMutationFacts(removeRequests, chartPathChanges, folderPathChanges),
            new LibraryPackageReferenceFacts(installDestinationChanges, installedPackagePathChanges),
            notifyStorageRowPathChanges && chartPathChanges.Count > 0
                ? LibraryStorageRowPathNotificationPolicy.Notify
                : LibraryStorageRowPathNotificationPolicy.Suppressed);
    }

    /// <summary>確定した利用者登録を含む移動元を集約前に除外し、通常の独立選択だけを自動改名へ渡します。</summary>
    /// <param name="registeredBmsRoots">管理出力を除いた確定登録。登録0件も明示的な空一覧を渡します。</param>
    /// <param name="reportChecked">確認対象の総数・確認済み件数・直前のフォルダの受け手。省略できます。</param>
    public List<FolderAutoRenamePlan> BuildAutoRenamePlans(
        IEnumerable<ChartFile> selectedCharts,
        IEnumerable<string> rootFolders,
        IReadOnlyList<string> registeredBmsRoots,
        bool renameRootFolder,
        Func<IReadOnlyCollection<string>, IReadOnlyList<ChartFile>> createDirectChildSnapshot,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<string, string> normalizeFolderName = null,
        Action<int, int, string> reportChecked = null)
    {
        List<string> sourceFolders = [.. (from d in (selectedCharts ?? []).Where(chart => chart != null).Select(chart => DirectoryExt.GetDirectoryNameSimple(chart.Path)).Distinct(StringComparer.OrdinalIgnoreCase)
                                      orderby d.Length
                                      select d)];
        return BuildAutoRenamePlansForSourceFolders(
            sourceFolders,
            rootFolders,
            registeredBmsRoots,
            renameRootFolder,
            createDirectChildSnapshot,
            createFolderPath,
            normalizeFolderName,
            reportChecked);
    }

    /// <summary>空の登録子を含む祖先も保護し、保護対象を除いた後に通常フォルダの包含を縮約します。導入先の従来の同値保護を維持します。</summary>
    /// <param name="registeredBmsRoots">管理出力を除いた確定登録。欠落snapshotを未登録として扱いません。</param>
    /// <param name="reportChecked">
    /// 確認対象の総数・確認済み件数・直前のフォルダの受け手。省略できます。総数は変更不要のフォルダを含み、登録の保護で除いたものと祖先へ集約したものを含みません。
    /// 画面への配送が入力と描画を妨げないよう途中の件数を間引き、開始と全件の終了は必ず知らせます。
    /// </param>
    public List<FolderAutoRenamePlan> BuildAutoRenamePlansForSourceFolders(
        IEnumerable<string> sourceFolders,
        IEnumerable<string> rootFolders,
        IReadOnlyList<string> registeredBmsRoots,
        bool renameRootFolder,
        Func<IReadOnlyCollection<string>, IReadOnlyList<ChartFile>> createDirectChildSnapshot,
        Func<IEnumerable<ChartFile>, string, string> createFolderPath,
        Func<string, string> normalizeFolderName = null,
        Action<int, int, string> reportChecked = null)
    {
        ArgumentNullException.ThrowIfNull(registeredBmsRoots);
        List<string> normalizedSourceFolders = [.. (from d in (sourceFolders ?? [])
                                                where !string.IsNullOrWhiteSpace(d)
                                                select d).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Length)];
        List<string> effectiveRootFolders = [.. (rootFolders ?? []).Where(folder => !string.IsNullOrWhiteSpace(folder))];
        List<string> targetFolders = [];
        List<FolderAutoRenamePlan> rejectedPlans = [];
        var targetFolderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in normalizedSourceFolders.Where(folder => renameRootFolder || !effectiveRootFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)))
        {
            if (ContainsRegisteredBmsRoot(folder, registeredBmsRoots))
            {
                rejectedPlans.Add(new FolderAutoRenamePlan
                {
                    SourceDirectory = folder,
                    FailureException = new InvalidOperationException(string.Format(Properties.Resources.Warn_CannotMoveRegisteredBmsRoot, folder))
                });
                continue;
            }
            if (!HasTargetAncestor(folder, targetFolderSet))
            {
                targetFolders.Add(folder);
                targetFolderSet.Add(folder);
            }
        }
        IReadOnlyList<ChartFile> directChildSnapshot = targetFolders.Count == 0
            ? []
            : createDirectChildSnapshot?.Invoke(targetFolders) ?? [];
        Dictionary<string, List<ChartFile>> directChildrenByDirectory = CreateDirectChildrenByDirectory(directChildSnapshot);
        var reservedDestinationFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<FolderAutoRenamePlan> plans = [.. rejectedPlans];
        if (targetFolders.Count > 0) { reportChecked?.Invoke(targetFolders.Count, 0, string.Empty); }
        var sinceLastReport = Stopwatch.StartNew();
        for (int index = 0; index < targetFolders.Count; index++)
        {
            string folder = targetFolders[index];
            plans.Add(CreatePlan(folder));
            if (index == targetFolders.Count - 1 || sinceLastReport.ElapsedMilliseconds >= CheckedFolderReportIntervalMs)
            {
                reportChecked?.Invoke(targetFolders.Count, index + 1, folder);
                sinceLastReport.Restart();
            }
        }
        return plans;

        FolderAutoRenamePlan CreatePlan(string folder)
        {
            var plan = new FolderAutoRenamePlan
            {
                SourceDirectory = folder
            };
            try
            {
                if (!LongPathFileSystem.DirectoryExists(folder) || Path.GetPathRoot(folder).Equals(folder, StringComparison.OrdinalIgnoreCase))
                {
                    return plan;
                }
                List<ChartFile> directChildren = directChildrenByDirectory.TryGetValue(folder, out List<ChartFile> children)
                    ? children
                    : [];
                string requestedPath = createFolderPath?.Invoke(directChildren, DirectoryExt.GetDirectoryNameSimple(folder));
                if (!string.IsNullOrWhiteSpace(requestedPath) && !folder.Equals(requestedPath, StringComparison.Ordinal))
                {
                    plan = new FolderAutoRenamePlan
                    {
                        SourceDirectory = folder,
                        DestinationDirectory = ResolveAutoRenameDestinationDirectory(
                            folder,
                            requestedPath,
                            reservedDestinationFolders,
                            normalizeFolderName)
                    };
                }
            }
            catch (Exception ex)
            {
                plan = new FolderAutoRenamePlan { SourceDirectory = folder, FailureException = ex };
            }
            return plan;
        }
    }

    /// <summary>確認済み件数を知らせる最短の間隔です。</summary>
    private const long CheckedFolderReportIntervalMs = 100;

    private static Dictionary<string, List<ChartFile>> CreateDirectChildrenByDirectory(IEnumerable<ChartFile> charts)
    {
        var directChildrenByDirectory = new Dictionary<string, List<ChartFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartFile chart in charts ?? [])
        {
            if (chart == null || string.IsNullOrWhiteSpace(chart.Path))
            {
                continue;
            }

            string directory = DirectoryExt.GetDirectoryNameSimple(chart.Path);
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            if (!directChildrenByDirectory.TryGetValue(directory, out List<ChartFile> children))
            {
                children = [];
                directChildrenByDirectory[directory] = children;
            }
            children.Add(chart);
        }

        return directChildrenByDirectory;
    }

    private static bool HasTargetAncestor(string folder, ISet<string> targetFolders)
    {
        if (string.IsNullOrWhiteSpace(folder) || targetFolders?.Count > 0 != true)
        {
            return false;
        }

        string parent = GetParentDirectory(folder);
        while (!string.IsNullOrWhiteSpace(parent))
        {
            if (targetFolders.Contains(parent))
            {
                return true;
            }

            string nextParent = GetParentDirectory(parent);
            if (string.Equals(nextParent, parent, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            parent = nextParent;
        }

        return false;
    }

    private static string ResolveAutoRenameDestinationDirectory(
        string sourceFolder,
        string requestedPath,
        ISet<string> reservedDestinationFolders,
        Func<string, string> normalizeFolderName)
    {
        string sourceParent = Path.GetDirectoryName(sourceFolder);
        string requestedName = GetLastPathSegment(requestedPath);
        string candidateName = normalizeFolderName?.Invoke(requestedName) ?? requestedName;
        if (string.IsNullOrWhiteSpace(sourceParent) || string.IsNullOrWhiteSpace(candidateName))
        {
            return null;
        }

        string basePath = Path.Combine(sourceParent, candidateName);
        if (basePath.Equals(sourceFolder, StringComparison.Ordinal))
        {
            return null;
        }

        int suffix = 1;
        string candidate = basePath;
        while (IsAutoRenameDestinationUnavailable(candidate, sourceFolder, reservedDestinationFolders))
        {
            suffix++;
            candidate = basePath + " (" + suffix + ")";
        }
        reservedDestinationFolders?.Add(candidate);
        return candidate;
    }

    private static bool IsAutoRenameDestinationUnavailable(
        string candidate,
        string sourceFolder,
        ISet<string> reservedDestinationFolders)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return true;
        }
        if (reservedDestinationFolders?.Contains(candidate) == true) { return true; }
        // 採番済みの移動元自身は空き(変更不要)として扱い、自動改名のたびに別の番号へ改名されることを防ぎます。大小文字だけの違いは同一性判定に任せます。
        if (string.Equals(candidate, sourceFolder, StringComparison.Ordinal)) { return false; }
        return LongPathFileSystem.HasDirectoryMoveDestinationConflict(sourceFolder, candidate);
    }

    private static string GetLastPathSegment(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        string trimmedPath = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int lastSeparatorIndex = Math.Max(
            trimmedPath.LastIndexOf(Path.DirectorySeparatorChar),
            trimmedPath.LastIndexOf(Path.AltDirectorySeparatorChar));
        return lastSeparatorIndex >= 0
            ? trimmedPath.Substring(lastSeparatorIndex + 1)
            : trimmedPath;
    }

    private static string GetParentDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            string trimmedPath = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.IsNullOrWhiteSpace(trimmedPath) ? null : Path.GetDirectoryName(trimmedPath);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>移動元が確定利用者登録の本体または祖先かを、物理パス境界で判断します。登録子の存在や譜面索引へ依存しません。</summary>
    /// <param name="registeredBmsRoots">必須の確定登録snapshot。登録0件は空一覧で表します。</param>
    internal static bool ContainsRegisteredBmsRoot(string sourceDirectory, IReadOnlyList<string> registeredBmsRoots)
    {
        ArgumentNullException.ThrowIfNull(registeredBmsRoots);
        return registeredBmsRoots.Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(root, sourceDirectory));
    }

    /// <summary>捕捉済みの利用者登録rootを含むscopeを診断へ分け、残る通常folderだけを祖先集約します。登録本体と独立した子の移動を同じ計画に保持します。</summary>
    /// <param name="selectedCharts">受理時に固定した選択譜面。</param>
    /// <param name="destinationRootDirectory">選択された移動先。</param>
    /// <param name="registeredBmsRoots">管理出力を除いた確定済み利用者登録。存在確認で欠落登録を落としません。</param>
    public List<FolderAutoRenamePlan> BuildRootFolderMovePlans(IEnumerable<LibraryChartRef> selectedCharts, string destinationRootDirectory,
        IReadOnlyList<string> registeredBmsRoots)
    {
        ArgumentNullException.ThrowIfNull(registeredBmsRoots);
        List<string> sourceFolders = [.. (from d in (selectedCharts ?? []).Where(chart => chart != null).Select(chart => DirectoryExt.GetDirectoryNameSimple(chart.Path)).Distinct(StringComparer.OrdinalIgnoreCase)
                                      orderby d.Length
                                      select d)];
        List<string> targetFolders = [];
        List<FolderAutoRenamePlan> rejectedPlans = [];
        foreach (string folder in sourceFolders)
        {
            if (ContainsRegisteredBmsRoot(folder, registeredBmsRoots))
            {
                rejectedPlans.Add(new FolderAutoRenamePlan
                {
                    SourceDirectory = folder,
                    DestinationDirectory = Path.Combine(destinationRootDirectory, Path.GetFileName(folder)),
                    FailureException = new InvalidOperationException(string.Format(
                        Properties.Resources.Warn_CannotMoveRegisteredBmsRoot, folder))
                });
                continue;
            }
            if (!targetFolders.Any(existingFolder => folder.StartsWith(existingFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                targetFolders.Add(folder);
            }
        }
        return [.. rejectedPlans, .. targetFolders
            .Where(folder => !Path.GetPathRoot(folder).Equals(folder, StringComparison.OrdinalIgnoreCase) && LongPathFileSystem.DirectoryExists(folder))
            .Select(folder => new FolderAutoRenamePlan
            {
                SourceDirectory = folder,
                DestinationDirectory = Path.Combine(destinationRootDirectory, Path.GetFileName(folder))
            })];
    }

    public LibraryMergeResult PrepareMergeDirectory(
        string srcDir,
        string dstDir,
        IEnumerable<LibraryChartRef> sourceCharts,
        InstallDestinationOverlayChartRefSnapshot installDestinationOverlayCharts,
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<ChartPackage> installedPackages,
        Func<IEnumerable<ChartFile>, IPrimaryHashLookup> createHashSnapshotExcluding)
    {
        var result = new LibraryMergeResult();
        if (!LongPathFileSystem.DirectoryExists(srcDir) || !LongPathFileSystem.DirectoryExists(dstDir) || srcDir.Equals(dstDir, StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }
        result.SourceCharts.AddRange((sourceCharts ?? [])
            .Where(chart => IsChartUnderFolder(chart, srcDir))
            .Select(CreateStableLibraryChartRefSnapshot)
            .Where(chart => chart != null));
        result.ExistingHashes = createHashSnapshotExcluding?.Invoke(result.SourceCharts.Select(chart => chart.ToChartFileIdentity()))
            ?? EmptyPrimaryHashLookup.Instance;
        var installDestinationChanges = new List<LibraryInstallDestinationChange>(
            EnumerateInstallDestinationChangesUnderFolder(pendingPackages, installDestinationOverlayCharts, srcDir, dstDir, invalidateCandidates: true));
        var installedPackagePathChanges = new List<LibraryInstalledPackagePathChange>();
        foreach (ChartPackage installedPackage in installedPackages ?? [])
        {
            if (!string.IsNullOrWhiteSpace(installedPackage?.path)
                && (installedPackage.path + Path.DirectorySeparatorChar).StartsWith(srcDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                installedPackagePathChanges.Add(new LibraryInstalledPackagePathChange
                {
                    Package = installedPackage,
                    NewPath = installedPackage.path.ReplaceFromStart(srcDir, dstDir, isIgnoreCase: true)
                });
            }
        }
        result.ReferenceFacts = new LibraryPackageReferenceFacts(
            installDestinationChanges,
            installedPackagePathChanges);
        result.Success = result.SourceCharts.Count > 0;
        return result;
    }

    private static IEnumerable<LibraryInstallDestinationChange> EnumerateInstallDestinationChangesUnderFolder(
        IEnumerable<ChartPackage> pendingPackages,
        InstallDestinationOverlayChartRefSnapshot libraryCharts,
        string sourceFolderPath,
        string destinationFolderPath,
        bool invalidateCandidates = false)
    {
        foreach (LibraryInstallDestinationChange target in EnumerateInstallDestinationTargetsUnderFolder(
            GroupPendingEntriesByInstallDestinationFolder(pendingPackages, [sourceFolderPath]), libraryCharts, sourceFolderPath))
        {
            string currentInstallDestination = target.GetCurrentInstallDestination();
            yield return new LibraryInstallDestinationChange
            {
                Entry = target.Entry,
                Chart = target.Chart,
                SourceFolderPath = target.Entry == null ? null : sourceFolderPath,
                DestinationFolderPath = target.Entry == null ? null : destinationFolderPath,
                InvalidateCandidates = invalidateCandidates,
                NewInstallDestination = RewriteInstallDestinationUnderFolder(currentInstallDestination, sourceFolderPath, destinationFolderPath)
            };
        }
    }

    /// <summary>
    /// 確定・候補・配置の導入先が指定範囲に含まれる保留項目を、範囲の照合キーごとに元の順で集めます。
    /// 保留項目を一度だけ読み、導入先の祖先をたどって範囲を引くため、範囲の数だけ全項目を読み直しません。
    /// </summary>
    private static Dictionary<string, List<PackageChartEntry>> GroupPendingEntriesByInstallDestinationFolder(
        IEnumerable<ChartPackage> pendingPackages,
        IEnumerable<string> folderPaths)
    {
        var entriesByFolder = new Dictionary<string, List<PackageChartEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (string folderKey in folderPaths.Select(LibraryInstallDestinationChange.CreateFolderKey).Where(key => key != null))
        {
            entriesByFolder.TryAdd(folderKey, []);
        }
        if (entriesByFolder.Count == 0)
        {
            return entriesByFolder;
        }
        var matchedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in (pendingPackages ?? [])
            .Where(package => package != null)
            .SelectMany(package => package.ChartEntries)
            .Where(entry => entry != null))
        {
            matchedFolders.Clear();
            AddMatches(entry.Chart?.InstallDestination);
            foreach (string suggestion in entry.Chart?.InstallDestinationSuggestions ?? [])
            {
                AddMatches(suggestion);
            }
            if (entry.ResourcePlacement?.Basis != ChartResourcePlacementBasis.Current)
            {
                AddMatches(entry.ResourcePlacement?.Directory);
            }
            foreach (string folderKey in matchedFolders)
            {
                entriesByFolder[folderKey].Add(entry);
            }
        }
        return entriesByFolder;

        void AddMatches(string installDestination)
        {
            foreach (string folderKey in LibraryInstallDestinationChange.EnumerateContainingFolderKeys(installDestination))
            {
                if (entriesByFolder.ContainsKey(folderKey))
                {
                    matchedFolders.Add(folderKey);
                }
            }
        }
    }

    private static IEnumerable<LibraryInstallDestinationChange> EnumerateInstallDestinationTargetsUnderFolder(
        Dictionary<string, List<PackageChartEntry>> pendingEntriesByFolder,
        InstallDestinationOverlayChartRefSnapshot libraryCharts,
        string folderPath)
    {
        string folderKey = LibraryInstallDestinationChange.CreateFolderKey(folderPath);
        List<PackageChartEntry> pendingEntries = folderKey == null ? null : pendingEntriesByFolder.GetValueOrDefault(folderKey);
        foreach (PackageChartEntry entry in pendingEntries ?? [])
        {
            yield return new LibraryInstallDestinationChange
            {
                Entry = entry,
                Chart = entry.Chart
            };
        }
        foreach (ChartFile chart in (libraryCharts ?? InstallDestinationOverlayChartRefSnapshot.Empty)
            .GetChartsUnderInstallDestination(folderPath)
            .Where(chart => chart != null))
        {
            yield return new LibraryInstallDestinationChange
            {
                Chart = chart
            };
        }
    }

    private static ChartFile ToChartFile(LibraryChartRef chart)
    {
        return chart?.ToChartFileIdentity();
    }

    private static LibraryChartRef CreateStableLibraryChartRefSnapshot(LibraryChartRef chart)
    {
        return LibraryChartRef.FromImmutableSnapshot(chart);
    }


    /// <summary>成功した移動の相対位置を、保留と所持のDSTで共通して維持します。</summary>
    private static string RewriteInstallDestinationUnderFolder(string installDestination, string sourceFolderPath, string destinationFolderPath)
        => LibraryInstallDestinationChange.RelocatePath(installDestination, sourceFolderPath, destinationFolderPath);

    private static bool IsChartUnderFolder(LibraryChartRef chart, string folderPath)
    {
        return !string.IsNullOrWhiteSpace(chart?.Path)
            && !string.IsNullOrWhiteSpace(folderPath)
            && chart.Path.StartsWith(folderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// legacy extension renameの実行結果を、catalog factsと操作reportへ分離して返します。
    /// </summary>
    /// <param name="charts">対象chart snapshot。</param>
    /// <param name="newExt">変更後の拡張子。</param>
    /// <param name="unregister">成功した対象をcatalogから登録解除するかどうか。</param>
    /// <param name="processRename">filesystem rename executor。</param>
    /// <returns>確定catalog factsと失敗・件数・時間の操作report。</returns>
    public LibraryFileExtensionRenameResult RenameLibraryFileExtensions(
        IEnumerable<ChartFile> charts,
        string newExt,
        bool unregister,
        Func<ChartFile, string, RenameInvalidExtensionOutcome> processRename)
    {
        var removeRequests = new List<OwnedChartRemoveRequest>();
        var pathChanges = new List<LibraryChartPathChange>();
        var failures = new List<LibraryDeleteFailure>();
        int renamedCount = 0;
        int duplicateDeletedCount = 0;
        int skippedCount = 0;
        var stopwatch = Stopwatch.StartNew();
        foreach (ChartFile file in (charts ?? [])
            .Where(chart => chart?.Kind == ChartFileKind.Bms)
            .Where(file => file != null && LongPathFileSystem.FileExists(file.Path)))
        {
            string requestedPath = Path.Combine(Path.GetDirectoryName(file.Path), Path.GetFileNameWithoutExtension(file.Path) + newExt);
            RenameInvalidExtensionOutcome renameResult = processRename?.Invoke(file, requestedPath) ?? new RenameInvalidExtensionOutcome();
            switch (renameResult.Action)
            {
                case RenameInvalidExtensionAction.Renamed:
                    renamedCount++;
                    if (unregister)
                    {
                        removeRequests.Add(OwnedChartRemoveRequest.FromChart(file));
                    }
                    else
                    {
                        pathChanges.Add(new LibraryChartPathChange
                        {
                            Chart = file,
                            OldPath = file.Path,
                            NewPath = renameResult.FinalPath
                        });
                    }
                    break;
                case RenameInvalidExtensionAction.DeletedAsDuplicate:
                    duplicateDeletedCount++;
                    removeRequests.Add(OwnedChartRemoveRequest.FromChart(file));
                    break;
                default:
                    skippedCount++;
                    if (renameResult.FailureException != null)
                    {
                        failures.Add(new LibraryDeleteFailure
                        {
                            Path = file.Path,
                            Exception = renameResult.FailureException,
                            IsDirectory = false
                        });
                    }
                    break;
            }
        }
        stopwatch.Stop();
        LibraryCatalogMutationFacts catalogFacts = new(removeRequests, pathChanges, []);
        LibraryFileExtensionRenameReport report = new(
            failures,
            renamedCount,
            duplicateDeletedCount,
            skippedCount,
            stopwatch.ElapsedMilliseconds);
        return new LibraryFileExtensionRenameResult(catalogFacts, report);
    }

    public RenameInvalidExtensionOutcome ProcessInvalidExtensionRename(ChartFile sourceFile, string requestedPath, IFileMutationService fileMutationService, FileMutationOptions targetOnlyFileMutationOptions, Action<string> logInfo = null, Action<Exception, string> logWarn = null)
    {
        return ProcessInvalidExtensionRename(
            sourceFile?.Path,
            requestedPath,
            TryGetSourceHashForInvalidExtensionRename(sourceFile),
            fileMutationService,
            targetOnlyFileMutationOptions,
            logInfo,
            logWarn);
    }

    /// <summary>
    /// Executes invalid-extension collision handling from immutable path/hash
    /// facts.  This overload is the only variant used by the post-admission
    /// legacy command executor.
    /// </summary>
    internal RenameInvalidExtensionOutcome ProcessInvalidExtensionRename(
        string sourcePath,
        string requestedPath,
        string sourceHashHint,
        IFileMutationService fileMutationService,
        FileMutationOptions targetOnlyFileMutationOptions,
        Action<string> logInfo = null,
        Action<Exception, string> logWarn = null,
        bool rejectUnsafeSource = false)
    {
        var outcome = new RenameInvalidExtensionOutcome
        {
            Action = RenameInvalidExtensionAction.Skipped,
            FinalPath = requestedPath
        };
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(requestedPath))
        {
            outcome.FailureException = new InvalidOperationException("Invalid-extension rename source or destination path is empty.");
            return outcome;
        }
        if (!LongPathFileSystem.FileExists(sourcePath))
        {
            outcome.FailureException = new FileNotFoundException("Invalid-extension rename source file was not found.", sourcePath);
            return outcome;
        }
        if (rejectUnsafeSource)
        {
            try
            {
                FileAttributes attributes = LongPathFileSystem.GetAttributes(sourcePath);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    outcome.FailureException = new IOException("Invalid-extension rename source is not a file.");
                    return outcome;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    outcome.FailureException = new IOException("Invalid-extension rename source reparse points are not supported.");
                    return outcome;
                }
            }
            catch (Exception ex) when (ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException
                || ex is SecurityException)
            {
                outcome.FailureException = ex;
                return outcome;
            }
        }
        if (fileMutationService == null)
        {
            outcome.FailureException = new ArgumentNullException(nameof(fileMutationService));
            return outcome;
        }
        FileCollisionResolutionResult resolution = ResolveFileCollisionWithSuffix(
            sourcePath,
            requestedPath,
            sourceHashHint,
            "invalid_ext_rename",
            logInfo);
        string finalPath = resolution.FinalPath;
        if (resolution.DuplicateMatched)
        {
            try
            {
                fileMutationService.DeleteFileDirect(sourcePath, targetOnlyFileMutationOptions);
                logInfo?.Invoke("invalid_ext_rename duplicate_deleted source=" + sourcePath + " existing=" + resolution.DuplicatePath + " hash=" + (resolution.SourceHash ?? "(null)"));
                outcome.Action = RenameInvalidExtensionAction.DeletedAsDuplicate;
                outcome.FinalPath = finalPath;
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.FailureException = ex;
                outcome.FailedDuringDelete = true;
                logWarn?.Invoke(ex, "invalid_ext_rename delete_failed source=" + sourcePath + " existing=" + resolution.DuplicatePath);
                return outcome;
            }
        }
        if (!string.Equals(finalPath, requestedPath, StringComparison.OrdinalIgnoreCase))
        {
            logInfo?.Invoke("invalid_ext_rename renamed_with_suffix source=" + sourcePath + " requested=" + requestedPath + " resolved=" + finalPath);
        }
        try
        {
            fileMutationService.MoveFile(sourcePath, finalPath, overwrite: false, targetOnlyFileMutationOptions);
            outcome.Action = RenameInvalidExtensionAction.Renamed;
            outcome.FinalPath = finalPath;
            return outcome;
        }
        catch (Exception ex2)
        {
            outcome.FailureException = ex2;
            outcome.FinalPath = finalPath;
            outcome.FailedDuringDelete = false;
            logWarn?.Invoke(ex2, "invalid_ext_rename move_failed source=" + sourcePath + " target=" + finalPath);
            return outcome;
        }
    }

    /// <summary>内容が一致し、宛先の実名が要求と同じ拡張子を持つ場合は、その実名を返します。再利用できない衝突先は連番を付けて再照合し、空き名の採用時には局所予約も確認します。</summary>
    /// <param name="sourcePath">内容を保全する入力元file。</param>
    /// <param name="requestedPath">元の宛先。suffixはこのstemへ付けます。</param>
    /// <param name="sourceHashHint">同じ入力から捕捉したhash。未指定なら必要時だけ取得します。</param>
    /// <param name="logCategory">既存の内部診断分類。</param>
    /// <param name="logInfo">実在衝突/hashの既存診断先。</param>
    /// <param name="isDestinationReserved">同じ物理計画で通常配置・譜面配置等に必要なpathの照会。実在候補のhash判定や結果フラグへ予定だけの占有を混ぜません。</param>
    /// <param name="forNestedChartAdjustment">サブフォルダ譜面の整理では、宛先候補がファイルの再解析ポイントの場合や、属性・実名・内容を確認できない場合は例外を伝播し、元譜面を維持します。通常の衝突処理では、内容比較や実名の取得ができない既存先を再利用せずに連番探索を続けます。</param>
    public FileCollisionResolutionResult ResolveFileCollisionWithSuffix(string sourcePath, string requestedPath, string sourceHashHint = null, string logCategory = null, Action<string> logInfo = null,
        Func<string, bool> isDestinationReserved = null, bool forNestedChartAdjustment = false)
    {
        var result = new FileCollisionResolutionResult
        {
            FinalPath = requestedPath,
            SourceHash = sourceHashHint
        };
        if (string.IsNullOrWhiteSpace(requestedPath))
        {
            return result;
        }

        foreach (string candidatePath in EnumerateCollisionNames(requestedPath))
        {
            FileAttributes? attributes = ReadCollisionAttributes(candidatePath, forNestedChartAdjustment);
            if (!attributes.HasValue)
            {
                if (isDestinationReserved?.Invoke(candidatePath) != true)
                {
                    result.FinalPath = candidatePath;
                    return result;
                }
            }
            else
            {
                result.FinalPath = candidatePath;
                if ((attributes.Value & FileAttributes.Directory) != 0)
                {
                    if (!string.IsNullOrWhiteSpace(logCategory))
                    {
                        logInfo?.Invoke(logCategory + " collision_detected source=" + sourcePath + " candidate=" + candidatePath + " existsType=directory");
                    }
                }
                else
                {
                    if (forNestedChartAdjustment && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    {
                        // 宛先リンクが元譜面を指す場合、別の空き名への移動でもリンクが切れます。
                        throw new IOException("Nested chart adjustment destination is a file reparse point: " + candidatePath);
                    }
                    result.EncounteredFileCollision = true;
                    if (!string.IsNullOrWhiteSpace(logCategory))
                    {
                        logInfo?.Invoke(logCategory + " collision_detected source=" + sourcePath + " candidate=" + candidatePath + " existsType=file");
                    }
                    if (string.IsNullOrWhiteSpace(result.SourceHash))
                    {
                        result.SourceHash = ReadMd5ForComparison(sourcePath);
                    }
                    string destinationHash = ReadMd5ForComparison(candidatePath);
                    if (!string.IsNullOrWhiteSpace(result.SourceHash) && !string.IsNullOrWhiteSpace(destinationHash))
                    {
                        if (result.SourceHash.Equals(destinationHash, StringComparison.OrdinalIgnoreCase))
                        {
                            string existingPath = GetReusableDestination(candidatePath);
                            if (existingPath != null)
                            {
                                result.FinalPath = existingPath;
                                result.DuplicateMatched = true;
                                result.DuplicatePath = existingPath;
                                return result;
                            }
                        }
                        else { result.AnyHashDifferent = true; }
                    }
                    else
                    {
                        result.AnyHashUnavailable = true;
                        if (!string.IsNullOrWhiteSpace(logCategory))
                        {
                            logInfo?.Invoke(logCategory + " hash_compare_unavailable source=" + sourcePath + " candidate=" + candidatePath + " reason=" + (string.IsNullOrWhiteSpace(result.SourceHash) ? "source_hash_unavailable" : "dest_hash_unavailable"));
                        }
                    }
                }
            }
        }
        throw new InvalidOperationException("The file collision candidates did not include an available name.");

        string ReadMd5ForComparison(string path) => forNestedChartAdjustment
            ? ComputeFileMd5ForPath(path)
            : TryComputeFileMd5ForPath(path, logCategory, logInfo);

        string GetReusableDestination(string path)
        {
            try
            {
                string actualPath = LongPathFileSystem.ResolveExistingFileName(path);
                return string.Equals(Path.GetExtension(actualPath), Path.GetExtension(requestedPath), StringComparison.OrdinalIgnoreCase) ? actualPath : null;
            }
            catch (Exception ex) when (!forNestedChartAdjustment && ex is (IOException or UnauthorizedAccessException or SecurityException))
            {
                if (!string.IsNullOrWhiteSpace(logCategory))
                {
                    logInfo?.Invoke(logCategory + " destination_name_unavailable path=" + path + " error=" + ex.Message);
                }
                return null;
            }
        }
    }

    private static FileAttributes? ReadCollisionAttributes(string path, bool forNestedChartAdjustment)
    {
        if (!forNestedChartAdjustment)
        {
            if (!LongPathFileSystem.EntryExists(path)) { return null; }
            return LongPathFileSystem.DirectoryExists(path) ? FileAttributes.Directory : FileAttributes.Normal;
        }
        try { return LongPathFileSystem.GetAttributes(path); }
        catch (Exception failure) when (LongPathFileSystem.IsNotFoundFailure(failure)) { return null; }
    }

    public string TryComputeFileMd5ForPath(string filePath, string logCategory = null, Action<string> logInfo = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !LongPathFileSystem.FileExists(filePath))
        {
            return null;
        }
        try
        {
            return ComputeFileMd5ForPath(filePath);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException || ex is IOException || ex is PathTooLongException || ex is SecurityException || ex is UnauthorizedAccessException)
        {
            if (!string.IsNullOrWhiteSpace(logCategory))
            {
                logInfo?.Invoke(logCategory + " hash_unavailable path=" + filePath + " error=" + ex.Message);
            }
            return null;
        }
    }

    private static string ComputeFileMd5ForPath(string filePath)
    {
        using var md5 = MD5.Create();
        byte[] hashBytes;
        using (FileStream inputStream = LongPathFileSystem.OpenRead(filePath))
        {
            hashBytes = md5.ComputeHash(inputStream);
        }
        var stringBuilder = new StringBuilder();
        foreach (byte b in hashBytes)
        {
            stringBuilder.Append(b.ToString("x2"));
        }
        return stringBuilder.ToString();
    }

    private string TryGetSourceHashForInvalidExtensionRename(ChartFile sourceFile)
    {
        if (sourceFile == null || string.IsNullOrWhiteSpace(sourceFile.Md5))
        {
            return TryComputeFileMd5ForPath(sourceFile?.Path);
        }
        return sourceFile.Md5;
    }

    /// <summary>元名から始めて順に連番候補を返します。占有・内容は呼出元が観測します。</summary>
    internal static IEnumerable<string> EnumerateCollisionNames(string requestedPath)
    {
        yield return requestedPath;
        for (int suffix = 1; ; suffix++) { yield return BuildPathWithSuffix(requestedPath, suffix); }
    }

    private static string BuildPathWithSuffix(string requestedPath, int suffix)
    {
        if (suffix < 1 || string.IsNullOrWhiteSpace(requestedPath))
        {
            return requestedPath;
        }
        string directoryName = Path.GetDirectoryName(requestedPath);
        string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(requestedPath);
        string extension = Path.GetExtension(requestedPath);
        string renamedFileName = fileNameWithoutExtension + "(" + suffix + ")" + extension;
        return string.IsNullOrWhiteSpace(directoryName) ? renamedFileName : Path.Combine(directoryName, renamedFileName);
    }

}
