using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BeMusicSeeker.Models.Utils;
using static BeMusicSeeker.Models.BmsLibraryInternal.Lr2SongDbSyncInputSurfaceHelper;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 捕捉した走査面・準備面・管理範囲を一操作の入力へまとめ、管理定義不足を不完全な入力として止めます。
/// </summary>
/// <param name="rootFileEnumerator">Optional internal grouped enumerator; null preserves the production fallback.</param>
internal sealed class Lr2SongDbSyncInputBuilder(
    Action<string> logLr2FolderScan,
    Action<string> logInstallPerformance,
    EverythingClient everythingClient,
    IRootFileEnumerator rootFileEnumerator = null)
{
    private readonly EverythingClient everythingClient = everythingClient
        ?? throw new ArgumentNullException(nameof(everythingClient));

    private readonly IRootFileEnumerator groupedEnumerator = rootFileEnumerator;
    /// <summary>列挙済みfolderinfoを候補絞込み前に祖先へ広げ、同じ準備面の管理定義を再解析せず引き渡します。局所列挙の範囲は変更しません。</summary>
    public Lr2SongDbSyncInput Create(
        Lr2SongDbSyncInputRowSnapshot rowSnapshot,
        Lr2SongDbSyncInputRootSnapshot rootSnapshot,
        Lr2SongDbSyncInputSettingsSnapshot settingsSnapshot,
        Lr2SongDbSyncScanSurfaceSelection scanSurfaceSelection,
        Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection,
        Lr2SongDbSyncAppManagedOutputScope appManagedOutputScope,
        Stopwatch inputStopwatch,
        Stopwatch rowSnapshotStopwatch,
        Stopwatch rootsStopwatch,
        Stopwatch builtinSettingsStopwatch,
        Stopwatch scanSurfaceStopwatch,
        Stopwatch lr2FolderCandidatesStopwatch)
    {
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface = scanSurfaceSelection.Surface;
        lr2FolderCandidatesStopwatch.Stop();
        var directoryTargetsStopwatch = Stopwatch.StartNew();
        IReadOnlyCollection<string> directoryMetadataTargets =
            CreateDirectoryMetadataTargets(scanSurface, rootSnapshot, rowSnapshot);
        directoryTargetsStopwatch.Stop();
        lr2FolderCandidatesStopwatch.Start();
        Lr2SongDbSyncFolderCandidateSelection lr2FolderCandidateSelection =
            CreateFolderCandidateSelection(
                scanSurface,
                rootSnapshot,
                settingsSnapshot,
                preparedSurfaceSelection,
                appManagedOutputScope);
        Lr2FolderFileCandidateSnapshot lr2FolderFileCandidates = lr2FolderCandidateSelection.Candidates;
        lr2FolderCandidatesStopwatch.Stop();
        Lr2SongDbSyncDirectoryTargetSelection directoryTargetSelection =
            CreateDirectoryTargetSelection(
                directoryMetadataTargets,
                lr2FolderFileCandidates,
                rootSnapshot,
                settingsSnapshot);
        IReadOnlyCollection<string> enumeratedFolderInfoDirectories = Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargetsFromDirectories(
            rootSnapshot.RootDirectories,
            (scanSurface?.FolderInfoFilePaths ?? []).Concat(preparedSurfaceSelection.Surface?.FolderInfoFilePaths ?? [])
                .Select(Lr2FolderPath.SafeGetDirectoryName));
        directoryTargetSelection = new Lr2SongDbSyncDirectoryTargetSelection(
            [.. directoryTargetSelection.DirectoryMetadataTargets.Concat(enumeratedFolderInfoDirectories).Distinct(StringComparer.OrdinalIgnoreCase)],
            directoryTargetSelection.Lr2FolderParentDirectoryTargets,
            [.. directoryTargetSelection.DirectoryEntryTargets.Concat(enumeratedFolderInfoDirectories).Distinct(StringComparer.OrdinalIgnoreCase)]);
        IReadOnlyCollection<string> directoryEntryTargets = directoryTargetSelection.DirectoryEntryTargets;
        var folderInfoCandidatesStopwatch = Stopwatch.StartNew();
        Lr2SongDbSyncFolderInfoCandidateSelection folderInfoCandidateSelection =
            CreateFolderInfoCandidateSelection(
                scanSurface,
                rootSnapshot.Lr2FolderDiscoveryDirectories,
                directoryEntryTargets,
                preparedSurfaceSelection,
                everythingClient,
                groupedEnumerator);
        Lr2FolderInfoCandidateSnapshot folderInfoCandidates = folderInfoCandidateSelection.Candidates;
        Lr2TextMetadataCandidateSnapshot textMetadataCandidates = folderInfoCandidateSelection.TextMetadataCandidates;
        if (scanSurface == null)
        {
            IReadOnlyCollection<string> folderInfoHierarchy = Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargetsFromDirectories(
                rootSnapshot.RootDirectories, folderInfoCandidates.Paths.Select(Lr2FolderPath.SafeGetDirectoryName));
            directoryTargetSelection = new Lr2SongDbSyncDirectoryTargetSelection(
                [.. directoryTargetSelection.DirectoryMetadataTargets.Concat(folderInfoHierarchy).Distinct(StringComparer.OrdinalIgnoreCase)],
                directoryTargetSelection.Lr2FolderParentDirectoryTargets,
                [.. directoryEntryTargets.Concat(folderInfoHierarchy).Distinct(StringComparer.OrdinalIgnoreCase)]);
            directoryEntryTargets = directoryTargetSelection.DirectoryEntryTargets;
        }
        folderInfoCandidatesStopwatch.Stop();
        var directoryEntriesStopwatch = Stopwatch.StartNew();
        Lr2SongDbSyncDirectoryEntrySelection directoryEntrySelection =
            CreateDirectoryEntrySelection(
                scanSurface,
                rootSnapshot.Lr2FolderDiscoveryDirectories,
                directoryEntryTargets,
                preparedSurfaceSelection,
                everythingClient,
                groupedEnumerator);
        IReadOnlyDictionary<string, RootFileEnumerationEntry> directoryEntries = directoryEntrySelection.Entries;
        directoryEntriesStopwatch.Stop();
        var textFileDirsStopwatch = Stopwatch.StartNew();
        Lr2SongDbSyncTextFileDirectorySelection textFileDirectorySelection =
            CreateTextFileDirectorySelection(
                scanSurface,
                textMetadataCandidates,
                preparedSurfaceSelection);
        IReadOnlyList<string> textFileDirectories = textFileDirectorySelection.Directories;
        textFileDirsStopwatch.Stop();
        inputStopwatch.Stop();
        var inputSurfaceTimings = new Lr2SongDbSyncInputSurfaceTimings(
            rowSnapshotStopwatch,
            rootsStopwatch,
            builtinSettingsStopwatch,
            scanSurfaceStopwatch,
            directoryTargetsStopwatch,
            directoryEntriesStopwatch,
            lr2FolderCandidatesStopwatch,
            folderInfoCandidatesStopwatch,
            textFileDirsStopwatch,
            inputStopwatch);
        logInstallPerformance(Lr2SongDbSyncInputSurfaceLogFormatter.Format(
            scanSurfaceSelection,
            rootSnapshot,
            settingsSnapshot,
            directoryTargetSelection,
            directoryEntries,
            directoryEntrySelection,
            folderInfoCandidates,
            lr2FolderFileCandidates,
            appManagedOutputScope,
            lr2FolderCandidateSelection,
            preparedSurfaceSelection,
            textFileDirectories,
            textFileDirectorySelection,
            inputSurfaceTimings));

        return Lr2SongDbSyncInputFactory.Create(
            rootSnapshot,
            rowSnapshot,
            directoryTargetSelection,
            folderInfoCandidates,
            directoryEntries,
            settingsSnapshot,
            appManagedOutputScope,
            lr2FolderFileCandidates,
            textFileDirectories,
            scanSurfaceSelection,
            preparedSurfaceSelection.Surface?.ManagedFolderDefinitions);
    }

    private static IReadOnlyCollection<string> CreateDirectoryMetadataTargets(
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface,
        Lr2SongDbSyncInputRootSnapshot rootSnapshot,
        Lr2SongDbSyncInputRowSnapshot rowSnapshot)
    {
        return scanSurface?.NormalFolderDirectoryPaths?.Count > 0
            ? scanSurface.NormalFolderDirectoryPaths
            : Lr2NormalFolderDbSyncService.CreateDirectoryMetadataTargets(rootSnapshot.RootDirectories, rowSnapshot.ChartPaths);
    }

    private Lr2SongDbSyncFolderCandidateSelection CreateFolderCandidateSelection(
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface,
        Lr2SongDbSyncInputRootSnapshot rootSnapshot,
        Lr2SongDbSyncInputSettingsSnapshot settingsSnapshot,
        Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection,
        Lr2SongDbSyncAppManagedOutputScope appManagedOutputScope)
    {
        // 今回生成・検証した完全な面を、走査時点の管理外候補へ明示的に合流する。
        Lr2SongDbSyncPreparedDataSurface preparedSurface = preparedSurfaceSelection.Surface;
        bool hasPreparedLr2FolderSurface = preparedSurface?.HasLr2FolderSurface == true;
        string source;
        Lr2FolderFileCandidateSnapshot candidates;
        int enumeratedAppManagedCandidateCount = 0;
        int enumeratedAppManagedExactFileCount = appManagedOutputScope.FilePaths.Count;
        var managedDirectories = Lr2DirectoryScopeMatcher.Create(appManagedOutputScope.Directories);
        bool managedDefinitionsMissing = appManagedOutputScope.Directories.Count > 0
                && preparedSurface?.ManagedFolderDefinitions == null
            || appManagedOutputScope.FilePaths.Any(path => preparedSurface?.ManagedFolderDefinitions?.ContainsKey(path) != true)
            || (preparedSurface?.Lr2FolderFilePaths ?? []).Any(path => managedDirectories.ContainsFilePath(path)
                && preparedSurface.ManagedFolderDefinitions?.ContainsKey(path) != true);
        if (!appManagedOutputScope.IsComplete)
        {
            source = scanSurface != null
                ? hasPreparedLr2FolderSurface
                    ? "scan_surface_prepared_only_app_managed_incomplete"
                    : "scan_surface_app_managed_incomplete"
                : hasPreparedLr2FolderSurface
                    ? "enumeration_prepared_only_app_managed_incomplete"
                    : "enumeration_app_managed_incomplete";
            return new Lr2SongDbSyncFolderCandidateSelection(
                CreateIncompleteLr2FolderCandidateSnapshot(),
                source,
                enumeratedAppManagedCandidateCount,
                enumeratedAppManagedExactFileCount);
        }

        source = scanSurface != null
            ? hasPreparedLr2FolderSurface
                ? "scan_surface_prepared_merge"
                : "scan_surface_direct"
            : hasPreparedLr2FolderSurface
                ? "enumeration_prepared_merge"
                : "enumeration";
        if (scanSurface != null)
        {
            candidates = new Lr2FolderFileCandidateSnapshot(
                scanSurface.Lr2FolderFilePaths,
                scanSurface.Lr2FolderFileEntries,
                scanSurface.Lr2FolderFileDiscoveryComplete);
        }
        else
        {
            candidates = Lr2FolderFileDiscoveryService.CreateFileCandidates(
                Lr2FolderFileDiscoveryService.CreateDiscoveryDirectoriesForEnumeration(
                    rootSnapshot.Lr2FolderDiscoveryDirectories,
                    preparedSurface),
                rootSnapshot.Lr2RootPath,
                settingsSnapshot.Lr2BuiltinCustomFolderSettings,
                logLr2FolderScan,
                everythingClient,
                appManagedOutputScope.Directories,
                groupedEnumerator);
        }

        return ComposeFolderCandidateSelection(
            candidates,
            source,
            preparedSurface,
            appManagedOutputScope,
            enumeratedAppManagedExactFileCount,
            out enumeratedAppManagedCandidateCount,
            managedDefinitionsMissing);
    }

    private static Lr2SongDbSyncFolderCandidateSelection ComposeFolderCandidateSelection(
        Lr2FolderFileCandidateSnapshot baseCandidates,
        string source,
        Lr2SongDbSyncPreparedDataSurface preparedSurface,
        Lr2SongDbSyncAppManagedOutputScope appManagedOutputScope,
        int enumeratedAppManagedExactFileCount,
        out int enumeratedAppManagedCandidateCount,
        bool managedDefinitionsMissing)
    {
        Lr2FolderFileCandidateSnapshot candidates =
            Lr2FolderFileDiscoveryService.ExcludeAppManagedOutputCandidates(
                baseCandidates.Paths,
                baseCandidates.EntriesByPath,
                appManagedOutputScope.FilePaths,
                baseCandidates.DiscoveryComplete,
                out enumeratedAppManagedCandidateCount,
                appManagedOutputScope.Directories);
        if (enumeratedAppManagedCandidateCount > 0)
        {
            source += "_app_managed_filtered";
        }
        if (preparedSurface?.HasLr2FolderSurface == true)
        {
            candidates = MergeLr2FolderFileCandidateSurface(candidates, preparedSurface);
        }

        if (managedDefinitionsMissing)
        {
            // 取得済みの外部候補は保持し、管理定義不足だけで完全性を落として全体置換を止めます。
            candidates = new Lr2FolderFileCandidateSnapshot(candidates.Paths, candidates.EntriesByPath, discoveryComplete: false);
            source += "_managed_definitions_incomplete";
        }
        return new Lr2SongDbSyncFolderCandidateSelection(
            candidates,
            source,
            enumeratedAppManagedCandidateCount,
            enumeratedAppManagedExactFileCount);
    }

    private static Lr2SongDbSyncDirectoryTargetSelection CreateDirectoryTargetSelection(
        IReadOnlyCollection<string> directoryMetadataTargets,
        Lr2FolderFileCandidateSnapshot lr2FolderFileCandidates,
        Lr2SongDbSyncInputRootSnapshot rootSnapshot,
        Lr2SongDbSyncInputSettingsSnapshot settingsSnapshot)
    {
        IReadOnlyCollection<string> lr2FolderParentDirectoryTargets = Lr2FolderPhysicalParentDirectoryTargetHelper.CreateTargets(
            lr2FolderFileCandidates.Paths,
            rootSnapshot.RootDirectories,
            settingsSnapshot.Lr2NormalCustomFolderOutputBaseDir,
            settingsSnapshot.Lr2AdditionalNormalCustomFolderOutputBaseDirs,
            settingsSnapshot.Lr2RootCustomFolderOutputBaseDir,
            settingsSnapshot.Lr2BuiltinFolderSourceDirectories);
        IReadOnlyCollection<string> directoryEntryTargets = MergeLr2DirectoryMetadataTargets(
            directoryMetadataTargets,
            lr2FolderParentDirectoryTargets);

        return new Lr2SongDbSyncDirectoryTargetSelection(
            directoryMetadataTargets,
            lr2FolderParentDirectoryTargets,
            directoryEntryTargets);
    }

    private static Lr2FolderFileCandidateSnapshot MergeLr2FolderFileCandidateSurface(
        Lr2FolderFileCandidateSnapshot baseCandidates,
        Lr2SongDbSyncPreparedDataSurface preparedSurface)
    {
        return Lr2FolderFileDiscoveryService.MergeCandidateSurface(baseCandidates, preparedSurface);
    }

    private static Lr2FolderFileCandidateSnapshot CreateIncompleteLr2FolderCandidateSnapshot()
    {
        return new Lr2FolderFileCandidateSnapshot(
            [],
            new Dictionary<string, RootFileEnumerationEntry>(StringComparer.OrdinalIgnoreCase),
            discoveryComplete: false);
    }

    private static Lr2SongDbSyncFolderInfoCandidateSelection CreateFolderInfoCandidateSelection(
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface,
        IEnumerable<string> lr2FolderDiscoveryDirectories,
        IReadOnlyCollection<string> directoryEntryTargets,
        Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection,
        EverythingClient everythingClient,
        IRootFileEnumerator rootFileEnumerator)
    {
        Lr2SongDbSyncPreparedDataSurface preparedSurface = preparedSurfaceSelection.Surface;
        bool hasPreparedSurface = preparedSurfaceSelection.HasPreparedSurface;
        Lr2TextMetadataCandidateSnapshot textMetadataCandidates = null;
        Lr2FolderInfoCandidateSnapshot folderInfoCandidates;
        if (scanSurface != null)
        {
            folderInfoCandidates = Lr2FolderInfoCandidateEnumerationService.CreateSnapshotFromSurface(
                scanSurface.FolderInfoFilePaths,
                scanSurface.FolderInfoFileEntries.Values,
                directoryEntryTargets);
        }
        else
        {
            textMetadataCandidates = Lr2FolderInfoCandidateEnumerationService.CreateTextMetadataSnapshot(
                lr2FolderDiscoveryDirectories, directoryEntryTargets, everythingClient, rootFileEnumerator, includeAllFolderInfo: true);
            folderInfoCandidates = textMetadataCandidates.FolderInfoCandidates;
        }
        if (hasPreparedSurface && preparedSurface.FolderInfoFilePaths.Count > 0)
        {
            IReadOnlyList<string> folderInfoPaths = MergePreparedFileSurface(
                folderInfoCandidates.Paths,
                folderInfoCandidates.EntriesByPath,
                preparedSurface.FolderInfoFilePaths,
                preparedSurface.FolderInfoFileEntries,
                preparedSurface.Lr2FolderScopeDirectories,
                out IReadOnlyDictionary<string, RootFileEnumerationEntry> folderInfoEntries);
            // scanなしの全件列挙で得たfolderinfo-only候補は、準備面との合流後も残します。
            // 必要祖先はこの返却後に拡張するため、合流前の親targetだけで再度絞りません。
            IEnumerable<string> mergedTargets = scanSurface == null
                ? directoryEntryTargets.Concat(folderInfoPaths.Select(Lr2FolderPath.SafeGetDirectoryName))
                : directoryEntryTargets;
            folderInfoCandidates = Lr2FolderInfoCandidateEnumerationService.CreateSnapshotFromSurface(
                folderInfoPaths,
                folderInfoEntries.Values,
                mergedTargets);
        }

        return new Lr2SongDbSyncFolderInfoCandidateSelection(
            folderInfoCandidates,
            textMetadataCandidates);
    }

    private static Lr2SongDbSyncDirectoryEntrySelection CreateDirectoryEntrySelection(
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface,
        IEnumerable<string> lr2FolderDiscoveryDirectories,
        IReadOnlyCollection<string> directoryEntryTargets,
        Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection,
        EverythingClient everythingClient,
        IRootFileEnumerator rootFileEnumerator)
    {
        Lr2SongDbSyncPreparedDataSurface preparedSurface = preparedSurfaceSelection.Surface;
        IReadOnlyDictionary<string, RootFileEnumerationEntry> directoryEntries = scanSurface != null
            ? Lr2FolderDirectoryEnumerationService.CreateEntriesFromSurface(
                OverlayLr2DirectoryEntrySurface(
                    MergeMissingLr2DirectoryEntrySurface(scanSurface.DirectoryEntries, scanSurface.NormalFolderDirectoryEntries),
                    preparedSurface.DirectoryEntries), directoryEntryTargets)
            : OverlayLr2DirectoryEntrySurface(
                CreateLr2SongDbSyncDirectoryEntriesFromGroupedScan(
                    lr2FolderDiscoveryDirectories,
                    directoryEntryTargets,
                    everythingClient,
                    rootFileEnumerator),
                preparedSurface.DirectoryEntries);

        return new Lr2SongDbSyncDirectoryEntrySelection(
            directoryEntries,
            Math.Max(0, directoryEntryTargets.Count - directoryEntries.Count));
    }

    private static Lr2SongDbSyncTextFileDirectorySelection CreateTextFileDirectorySelection(
        Lr2SongDbSyncScanSurfaceSnapshot scanSurface,
        Lr2TextMetadataCandidateSnapshot textMetadataCandidates,
        Lr2SongDbSyncPreparedSurfaceSelection preparedSurfaceSelection)
    {
        Lr2SongDbSyncPreparedDataSurface preparedSurface = preparedSurfaceSelection.Surface;
        bool hasPreparedSurface = preparedSurfaceSelection.HasPreparedSurface;
        if (scanSurface?.TextFileDirectories != null)
        {
            return new Lr2SongDbSyncTextFileDirectorySelection(
                hasPreparedSurface
                    ? MergePreparedDirectoryList(
                        scanSurface.TextFileDirectories,
                        preparedSurface.TextFileDirectories,
                        preparedSurface.Lr2FolderScopeDirectories)
                    : scanSurface.TextFileDirectories,
                hasPreparedSurface
                    ? "scan_surface_prepared_merge"
                    : "scan_surface_direct");
        }
        if (textMetadataCandidates?.TextFileDirectories != null)
        {
            return new Lr2SongDbSyncTextFileDirectorySelection(
                hasPreparedSurface
                    ? MergePreparedDirectoryList(
                        textMetadataCandidates.TextFileDirectories,
                        preparedSurface.TextFileDirectories,
                        preparedSurface.Lr2FolderScopeDirectories)
                    : textMetadataCandidates.TextFileDirectories,
                hasPreparedSurface
                    ? "enumeration_prepared_merge"
                    : "enumeration");
        }

        return new Lr2SongDbSyncTextFileDirectorySelection(
            hasPreparedSurface
                ? MergePreparedDirectoryList(
                    [],
                    preparedSurface.TextFileDirectories,
                    preparedSurface.Lr2FolderScopeDirectories)
                : [],
            hasPreparedSurface
                ? "prepared_only"
                : "empty");
    }
}
