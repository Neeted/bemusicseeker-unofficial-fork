using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// プレイリストの custom-folder projection とファイル materialization を所有します。
/// <para>
/// プレイリスト aggregate は定義生成、出力先 registry、LR2 row 同期を提供し、
/// この owner は immutable な projection から物理ファイルと同期項目を生成します。
/// </para>
/// </summary>
internal sealed class PlaylistCustomFolderOutputOwner
{
    private readonly Func<CustomFolderOutputSettingsSnapshot> settingsProvider;

    private readonly Func<BMSTable, IReadOnlyList<CustomFolderDefinition>> definitionsProvider;

    private readonly Func<BMSTable, CustomFolderOutputSettingsSnapshot, string> outputDirectoryResolver;

    private readonly Func<IEnumerable<string>, string, CustomFolderOutputPhysicalSurface> physicalSurfaceResolver;

    private readonly Func<string, BMSTable, CustomFolderOutputSettingsSnapshot, IReadOnlyCollection<string>> directoryRowGenerationScopesProvider;

    private readonly Action<string> logPerformance;

    private readonly Func<IReadOnlyCollection<string>> registeredRootsProvider;

    /// <summary>確定プレイリストの定義と物理出力を接続します。公開登録はmaterialization開始で一回捕捉し、必要親のmetadata取得と同じDB同期入力へ渡します。</summary>
    /// <param name="definitionsProvider">確定済みの表から出力するフォルダ定義を生成します。</param>
    /// <param name="registeredRootsProvider">構成所有者が公開する登録値。未提供の独立構成には登録ルートを追加せず、管理基点だけを使います。</param>
    internal PlaylistCustomFolderOutputOwner(
        Func<CustomFolderOutputSettingsSnapshot> settingsProvider,
        Func<BMSTable, IReadOnlyList<CustomFolderDefinition>> definitionsProvider,
        Func<BMSTable, CustomFolderOutputSettingsSnapshot, string> outputDirectoryResolver,
        Func<IEnumerable<string>, string, CustomFolderOutputPhysicalSurface> physicalSurfaceResolver,
        Func<string, BMSTable, CustomFolderOutputSettingsSnapshot, IReadOnlyCollection<string>> directoryRowGenerationScopesProvider,
        Action<string> logPerformance,
        Func<IReadOnlyCollection<string>> registeredRootsProvider = null)
    {
        this.settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        this.definitionsProvider = definitionsProvider ?? throw new ArgumentNullException(nameof(definitionsProvider));
        this.outputDirectoryResolver = outputDirectoryResolver ?? throw new ArgumentNullException(nameof(outputDirectoryResolver));
        this.physicalSurfaceResolver = physicalSurfaceResolver ?? throw new ArgumentNullException(nameof(physicalSurfaceResolver));
        this.directoryRowGenerationScopesProvider = directoryRowGenerationScopesProvider ?? throw new ArgumentNullException(nameof(directoryRowGenerationScopesProvider));
        this.logPerformance = logPerformance;
        this.registeredRootsProvider = registeredRootsProvider ?? (() => []);
    }

    internal CustomFolderOutputProjection CreateLayoutProjection(
        BMSTable table,
        string outputDirectoryOverride = null,
        CustomFolderOutputSettingsSnapshot settings = null)
    {
        settings ??= GetSettings();
        string outputDirectory = string.IsNullOrWhiteSpace(outputDirectoryOverride)
            ? outputDirectoryResolver(table, settings)
            : outputDirectoryOverride;
        IReadOnlyList<string> relativeFilePaths = Lr2ManagedCustomFolderOutputLayout.CreateRelativeFilePaths(
            table,
            Lr2ManagedCustomFolderOutputLayout.CreateCountsFromLoadedTable(table));
        var files = new List<CustomFolderOutputFileProjection>();
        foreach (string relativeFilePath in relativeFilePaths ?? [])
        {
            if (string.IsNullOrWhiteSpace(relativeFilePath))
            {
                continue;
            }

            string relativeDirectory = NormalizeRelativeDirectory(Path.GetDirectoryName(relativeFilePath));
            string filePath = string.IsNullOrWhiteSpace(relativeDirectory)
                ? Path.Combine(outputDirectory, Path.GetFileName(relativeFilePath))
                : Path.Combine(outputDirectory, relativeDirectory, Path.GetFileName(relativeFilePath));
            files.Add(new CustomFolderOutputFileProjection
            {
                RelativeDirectory = relativeDirectory,
                FilePath = filePath,
                DatabasePath = ResolveDatabasePath(table, filePath, settings)
            });
        }

        return new CustomFolderOutputProjection
        {
            Table = table,
            Settings = settings,
            OutputDirectory = outputDirectory,
            OutputRowScopePaths = CreateOutputRowScopePaths(table, outputDirectory, settings),
            Files = files
        };
    }

    /// <summary>確定した型定義から変更不能なファイル項目を作ります。物理本文は定義から派生させ、別の正本や再解析を持ちません。</summary>
    internal CustomFolderOutputProjection CreateProjection(
        BMSTable table,
        string outputDirectoryOverride = null,
        CustomFolderOutputSettingsSnapshot settings = null)
    {
        settings ??= GetSettings();
        string outputDirectory = string.IsNullOrWhiteSpace(outputDirectoryOverride)
            ? outputDirectoryResolver(table, settings)
            : outputDirectoryOverride;
        IReadOnlyList<CustomFolderDefinition> definitions = OrderDefinitions(definitionsProvider(table));
        var files = new List<CustomFolderOutputFileProjection>();
        var nextFileIndexByDirectory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (CustomFolderDefinition definition in definitions)
        {
            string relativeDirectory = NormalizeRelativeDirectory(definition.RelativeDirectory);
            nextFileIndexByDirectory.TryGetValue(relativeDirectory, out int index);
            nextFileIndexByDirectory[relativeDirectory] = index + 1;
            string filePath = Path.Combine(outputDirectory, relativeDirectory, $"{index:D4}.lr2folder");
            files.Add(new CustomFolderOutputFileProjection
            {
                Index = index,
                RelativeDirectory = relativeDirectory,
                Definition = definition.Definition,
                FilePath = filePath,
                DatabasePath = ResolveDatabasePath(table, filePath, settings)
            });
        }

        return new CustomFolderOutputProjection
        {
            Table = table,
            Settings = settings,
            OutputDirectory = outputDirectory,
            OutputRowScopePaths = CreateOutputRowScopePaths(table, outputDirectory, settings),
            Files = files
        };
    }

    /// <summary>
    /// 共通の出力処理で物理ファイルと同期入力を構成します。LR2専用の任意通知には実ファイル数と確認済み数を渡します。
    /// 変更不要・検証不能も確認済みに含み、専用通知の例外は結果・既存の表単位通知の失敗契約を変更しません。
    /// </summary>
    internal CustomFolderBatchMaterializationResult MaterializeBatch(
        IReadOnlyList<CustomFolderOutputProjection> projections,
        Action<int, int, string> progressCallback = null,
        string operation = null,
        string reason = null,
        CustomFolderOutputSettingsSnapshot settingsOverride = null,
        Action<string, int, int> stageProgressReporter = null)
    {
        var result = new CustomFolderBatchMaterializationResult();
        var progress = new Lr2SongDbSyncStageProgressReporter(stageProgressReporter);
        progress.Begin("playlist_output_discovery");
        var shiftJis = Encoding.GetEncoding("shift_jis");
        IReadOnlyList<CustomFolderOutputProjection> projectionList = [.. (projections ?? [])
            .Where(projection => projection != null && !string.IsNullOrWhiteSpace(projection.OutputDirectory))];
        CustomFolderOutputSettingsSnapshot settings = settingsOverride
            ?? projectionList.Select(projection => projection.Settings).FirstOrDefault(snapshot => snapshot != null)
            ?? GetSettings();
        result.Settings = settings;
        // 同じ公開登録を物理親の捕捉とDB生成へ渡し、Sync直前に別の登録を読み直しません。
        result.DirectoryRowRootDirectories.UnionWith(registeredRootsProvider());
        if (projectionList.Any(projection => projection.PhysicalSurface == null))
        {
            CustomFolderOutputPhysicalSurface physicalSurface = physicalSurfaceResolver(
                projectionList.Select(projection => projection.OutputDirectory),
                reason);
            foreach (CustomFolderOutputProjection projection in projectionList.Where(projection => projection.PhysicalSurface == null))
            {
                projection.PhysicalSurface = physicalSurface;
                if (physicalSurface?.DiscoveryComplete != true)
                {
                    MarkAllFilesForWrite(projection);
                }
            }
        }

        var batchExpectedFilePaths = new HashSet<string>(
            projectionList.SelectMany(projection => projection.Files ?? [])
                .Select(file => Lr2FolderPath.NormalizeDirectoryPath(file?.FilePath))
                .Where(path => !string.IsNullOrWhiteSpace(path)),
            StringComparer.OrdinalIgnoreCase);
        int totalFiles = projectionList.Sum(projection => projection.Files?.Count ?? 0);
        int processedFiles = 0;
        for (int projectionIndex = 0; projectionIndex < projectionList.Count; projectionIndex++)
        {
            CustomFolderOutputProjection projection = projectionList[projectionIndex];
            int writtenBefore = result.WrittenFileCount;
            int unchangedBefore = result.UnchangedFileCount;
            int deletedBefore = result.DeletedFileCount;
            var projectionStopwatch = Stopwatch.StartNew();
            Log((operation ?? "playlist_custom_folder_output") + " materialize_projection_start"
                + " reason=" + (reason ?? "unknown")
                + " index=" + (projectionIndex + 1)
                + " total=" + projectionList.Count
                + " name=" + Quote(projection.Table?.name)
                + " outputDir=" + Quote(projection.OutputDirectory)
                + " fileCount=" + (projection.Files?.Count ?? 0));
            try
            {
                result.OutputDirectories.Add(projection.OutputDirectory);
                CustomFolderOutputSettingsSnapshot projectionSettings = projection.Settings ?? settings;
                result.DirectoryRowRootDirectories.UnionWith(projection.Table?.is_root_folder == true
                    ? [projection.OutputDirectory]
                    : Lr2FolderPhysicalParentDirectoryTargetHelper.CreateRoots([], projectionSettings.LR2CustomFolderOutputBaseDir,
                        CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(projectionSettings.LR2CustomFolderAdditionalOutputBaseDirs)));
                result.OutputRowScopeDirectories.AddRange(projection.OutputRowScopePaths ?? []);
                result.DirectoryRowGenerationScopeDirectories.AddRange(
                    directoryRowGenerationScopesProvider(
                        projection.OutputDirectory,
                        projection.Table,
                        projection.Settings ?? settings) ?? []);
                IReadOnlyList<CustomFolderOutputFileProjection> files = projection.Files ?? [];
                progress.Begin("playlist_files", totalFiles, processedFiles);
                if (files.Count > 0)
                {
                    LongPathFileSystem.CreateDirectory(projection.OutputDirectory);
                }

                foreach (CustomFolderOutputFileProjection file in files)
                {
                    if (file == null || string.IsNullOrWhiteSpace(file.FilePath))
                    {
                        progress.Advance(++processedFiles, totalFiles);
                        continue;
                    }

                    string text = file.Text ?? string.Empty;
                    RootFileEnumerationEntry physicalEntry = projection.PhysicalSurface?.DiscoveryComplete == true
                        ? projection.PhysicalSurface.Resolve(file.FilePath)
                        : null;
                    string fileDirectory = Path.GetDirectoryName(file.FilePath);
                    if (!string.IsNullOrWhiteSpace(fileDirectory))
                    {
                        LongPathFileSystem.CreateDirectory(fileDirectory);
                    }
                    bool forceWrite = projection.ForceWriteFilePaths.Contains(file.FilePath);
                    ExistingFileState existingFileState = ExistingFileState.Missing;
                    if (!forceWrite && physicalEntry?.LastWriteTimeUtc == null)
                    {
                        existingFileState = InspectExistingFile(file.FilePath, text, shiftJis);
                        if (existingFileState == ExistingFileState.Unverified)
                        {
                            result.UnverifiedFilePaths.Add(file.FilePath);
                            progress.Advance(++processedFiles, totalFiles);
                            continue;
                        }
                    }

                    bool writeRequired = forceWrite
                        || (physicalEntry?.LastWriteTimeUtc == null
                            && existingFileState != ExistingFileState.Current);
                    if (writeRequired)
                    {
                        WriteAllText(file.FilePath, text, shiftJis);
                        physicalEntry = null;
                        result.WrittenFileCount++;
                    }
                    else
                    {
                        result.UnchangedFileCount++;
                    }

                    var syncItem = new Lr2FolderFileSyncItem
                    {
                        FilePath = file.FilePath,
                        DatabasePath = file.DatabasePath,
                        Definition = file.Definition ?? throw new InvalidOperationException("Managed folder definition is missing."),
                        LastWriteTimeUtc = physicalEntry?.LastWriteTimeUtc ?? LongPathFileSystem.GetLastWriteTimeUtc(file.FilePath, isDirectory: false)
                    };
                    ApplySourceClassification(syncItem, projection.Table, projection.Settings ?? settings);
                    result.SyncItems.Add(syncItem);
                    progress.Advance(++processedFiles, totalFiles);
                }
                progress.Begin("playlist_output_cleanup");
                RemoveStaleManagedFiles(projection, batchExpectedFilePaths, result);
                if (files.Count == 0)
                {
                    result.EmptyOutputDirectories.Add(projection.OutputDirectory);
                    if (TryDeleteEmptyDirectory(projection.OutputDirectory, out string deletedOutputDirectory))
                    {
                        AddPruneScopePath(result, projection.Table, deletedOutputDirectory, directoryPath: true);
                    }
                }
                projectionStopwatch.Stop();
                Log((operation ?? "playlist_custom_folder_output") + " materialize_projection_done"
                    + " reason=" + (reason ?? "unknown")
                    + " index=" + (projectionIndex + 1)
                    + " total=" + projectionList.Count
                    + " name=" + Quote(projection.Table?.name)
                    + " writtenFiles=" + (result.WrittenFileCount - writtenBefore)
                    + " unchangedFiles=" + (result.UnchangedFileCount - unchangedBefore)
                    + " deletedFiles=" + (result.DeletedFileCount - deletedBefore)
                    + " elapsedMs=" + projectionStopwatch.ElapsedMilliseconds);
                progressCallback?.Invoke(projectionIndex + 1, projectionList.Count, projection.Table?.name ?? string.Empty);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                projectionStopwatch.Stop();
                Log((operation ?? "playlist_custom_folder_output") + " materialize_projection_failed"
                    + " reason=" + (reason ?? "unknown")
                    + " index=" + (projectionIndex + 1)
                    + " total=" + projectionList.Count
                    + " name=" + Quote(projection.Table?.name)
                    + " outputDir=" + Quote(projection.OutputDirectory)
                    + " exception=" + Quote(ex.GetType().Name)
                    + " message=" + Quote(ex.Message)
                    + " elapsedMs=" + projectionStopwatch.ElapsedMilliseconds);
                throw;
            }
        }

        progress.Begin("playlist_output_cleanup");
        foreach (CustomFolderOutputProjection projection in projectionList
            .OrderByDescending(projection => projection.OutputDirectory.Length))
        {
            if (TryDeleteEmptyDirectory(projection.OutputDirectory, out string deletedOutputDirectory))
            {
                result.EmptyOutputDirectories.Add(deletedOutputDirectory);
                AddPruneScopePath(result, projection.Table, deletedOutputDirectory, directoryPath: true);
            }
        }

        progress.Begin("playlist_directory_metadata");
        result.OutputDirectories.RemoveAll(string.IsNullOrWhiteSpace);
        AddOwnedDirectoryEntries(result.DirectoryEntries, result.SyncItems, result.DirectoryRowGenerationScopeDirectories, result.DirectoryRowRootDirectories);
        return result;
    }

    /// <summary>一括取得した物理ファイルと所有範囲から表ごとの更新時刻の署名を計算します。</summary>
    internal static CustomFolderOutputPhysicalMtimeSignatureIndex CreatePhysicalMtimeSignatureIndex(
        IEnumerable<string> outputDirectories,
        CustomFolderOutputPhysicalSurface physicalSurface,
        IEnumerable<string> ownerBoundaryDirectories = null)
    {
        if (physicalSurface?.DiscoveryComplete != true)
        {
            return CustomFolderOutputPhysicalMtimeSignatureIndex.Incomplete;
        }

        var builders = new Dictionary<string, CustomFolderOutputPhysicalMtimeSignatureBuilder>(StringComparer.OrdinalIgnoreCase);
        foreach (string outputDirectory in outputDirectories ?? [])
        {
            string normalizedDirectory = Lr2FolderPath.NormalizeDirectoryPath(outputDirectory);
            if (!string.IsNullOrWhiteSpace(normalizedDirectory) && !builders.ContainsKey(normalizedDirectory))
            {
                builders[normalizedDirectory] = new CustomFolderOutputPhysicalMtimeSignatureBuilder(normalizedDirectory);
            }
        }
        if (builders.Count == 0)
        {
            return new CustomFolderOutputPhysicalMtimeSignatureIndex(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                discoveryComplete: true);
        }

        var ownerResolver = new CustomFolderOutputOwnerResolver(ownerBoundaryDirectories ?? builders.Keys);
        foreach (RootFileEnumerationEntry entry in (physicalSurface.FileEntries?.Values ?? [])
            .Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Path))
            .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
        {
            string normalizedFile = CustomFolderOutputPhysicalSurface.NormalizeFilePath(entry.Path);
            if (string.IsNullOrWhiteSpace(normalizedFile)
                || !ownerResolver.TryFindOwner(normalizedFile, out string ownerDirectory)
                || !builders.TryGetValue(ownerDirectory, out CustomFolderOutputPhysicalMtimeSignatureBuilder builder))
            {
                continue;
            }
            builder.AddFile(normalizedFile, entry.LastWriteTimeUtc);
        }

        var signatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (CustomFolderOutputPhysicalMtimeSignatureBuilder builder in builders.Values)
        {
            if (builder.TryBuild(out string signature))
            {
                signatures[builder.OutputDirectory] = signature;
            }
        }
        return new CustomFolderOutputPhysicalMtimeSignatureIndex(signatures, discoveryComplete: true);
    }

    internal static void MarkAllFilesForWrite(CustomFolderOutputProjection projection)
    {
        if (projection == null)
        {
            return;
        }
        foreach (CustomFolderOutputFileProjection file in projection.Files ?? [])
        {
            if (!string.IsNullOrWhiteSpace(file?.FilePath))
            {
                projection.ForceWriteFilePaths.Add(file.FilePath);
            }
        }
    }

    internal static CustomFolderOutputPhysicalSurface CreatePhysicalSurfaceFromSyncItems(IEnumerable<Lr2FolderFileSyncItem> syncItems)
    {
        return CustomFolderOutputPhysicalSurface.FromEntries(
            (syncItems ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item?.FilePath))
                .Select(item => new RootFileEnumerationEntry(item.FilePath, item.LastWriteTimeUtc)),
            discoveryComplete: true);
    }

    private static IReadOnlyCollection<string> CreateOutputRowScopePaths(
        BMSTable table,
        string outputDirectory,
        CustomFolderOutputSettingsSnapshot settings)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return [];
        }
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string physicalPath = Lr2FolderPath.ToFolderPath(outputDirectory);
        if (!string.IsNullOrWhiteSpace(physicalPath))
        {
            result.Add(physicalPath);
        }
        string databasePath = ResolveDatabasePath(table, physicalPath ?? outputDirectory, settings);
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            result.Add(databasePath);
        }
        return [.. result];
    }

    private static string ResolveDatabasePath(BMSTable table, string filePath, CustomFolderOutputSettingsSnapshot settings)
    {
        var item = new Lr2FolderFileSyncItem { FilePath = filePath };
        ApplySourceClassification(item, table, settings);
        return NormalizeRowPath(item.DatabasePath ?? item.FilePath);
    }

    private static void ApplySourceClassification(
        Lr2FolderFileSyncItem item,
        BMSTable table,
        CustomFolderOutputSettingsSnapshot settings)
    {
        if (item == null || table?.is_root_folder != true)
        {
            return;
        }
        if (settings == null)
        {
            throw new System.InvalidOperationException("Custom-folder output settings snapshot was not provided.");
        }
        Lr2FolderFileSourceClassification classification = Lr2FolderFileSourceClassifier.Classify(new Lr2FolderFileSourceClassificationRequest
        {
            FilePath = item.FilePath,
            Lr2RootPath = settings.LR2RootPath,
            RootCustomFolderOutputBaseDir = settings.LR2CustomFolderOutputBaseDirRootType
        });
        item.DatabasePath = classification.DatabasePath;
        item.FolderType = classification.FolderType;
        item.ParentHash = classification.ParentHash;
    }

    private static IReadOnlyList<CustomFolderDefinition> OrderDefinitions(IEnumerable<CustomFolderDefinition> definitions)
    {
        var indexedDefinitions = (definitions ?? [])
            .Select((definition, index) => new
            {
                Definition = definition,
                Index = index,
                RelativeDirectory = NormalizeRelativeDirectory(definition?.RelativeDirectory)
            })
            .Where(item => item.Definition != null)
            .ToList();
        var directoryOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in indexedDefinitions)
        {
            if (!directoryOrder.ContainsKey(item.RelativeDirectory))
            {
                directoryOrder[item.RelativeDirectory] = item.Index;
            }
        }
        return [.. indexedDefinitions
            .OrderBy(item => directoryOrder[item.RelativeDirectory])
            .ThenBy(item => item.Definition.IsRandomVariant ? 1 : 0)
            .ThenBy(item => item.Index)
            .Select(item => item.Definition)];
    }

    private static string NormalizeRelativeDirectory(string relativeDirectory)
    {
        if (string.IsNullOrWhiteSpace(relativeDirectory))
        {
            return string.Empty;
        }
        return relativeDirectory.Trim()
            .Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
    }

    private static string NormalizeRowPath(string path)
    {
        return Lr2FolderFileProjection.NormalizeDatabasePath(path);
    }

    private static void RemoveStaleManagedFiles(
        CustomFolderOutputProjection projection,
        ISet<string> expectedFilePaths,
        CustomFolderBatchMaterializationResult result)
    {
        if (projection == null || string.IsNullOrWhiteSpace(projection.OutputDirectory) || result == null
            || !LongPathFileSystem.DirectoryExists(projection.OutputDirectory))
        {
            return;
        }
        foreach (string filePath in EnumerateManagedFiles(projection.OutputDirectory))
        {
            string normalizedFilePath = Lr2FolderPath.NormalizeDirectoryPath(filePath);
            if (!string.IsNullOrWhiteSpace(normalizedFilePath)
                && expectedFilePaths != null
                && expectedFilePaths.Contains(normalizedFilePath))
            {
                continue;
            }
            if (TryDeleteManagedFile(filePath, out bool deleted))
            {
                if (deleted)
                {
                    result.DeletedFileCount++;
                }
                AddPruneScopePath(result, projection.Table, filePath, directoryPath: false);
            }
        }
        foreach (string deletedDirectory in RemoveEmptyDirectories(projection.OutputDirectory))
        {
            result.EmptyOutputDirectories.Add(deletedDirectory);
            AddPruneScopePath(result, projection.Table, deletedDirectory, directoryPath: true);
        }
    }

    private static IReadOnlyList<string> EnumerateManagedFiles(string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory) || !LongPathFileSystem.DirectoryExists(outputDirectory))
        {
            return [];
        }
        try
        {
            return [.. LongPathFileSystem.EnumerateFiles(outputDirectory, "*.lr2folder", SearchOption.AllDirectories)];
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException)
        {
            return [];
        }
    }

    private static bool TryDeleteManagedFile(string filePath, out bool deleted)
    {
        deleted = false;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }
        try
        {
            bool existed = LongPathFileSystem.FileExists(filePath);
            LongPathFileSystem.DeleteFile(filePath);
            deleted = existed;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
        {
            return true;
        }
    }

    private static void AddPruneScopePath(CustomFolderBatchMaterializationResult result, BMSTable table, string path, bool directoryPath)
    {
        if (result == null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        result.PruneScopePaths.Add(path);
        string databasePath = ResolveDatabasePath(table, directoryPath ? Lr2FolderPath.ToFolderPath(path) : path, result.Settings);
        if (!string.IsNullOrWhiteSpace(databasePath))
        {
            result.PruneScopePaths.Add(databasePath);
        }
    }

    private static List<string> RemoveEmptyDirectories(string outputDirectory)
    {
        var deletedDirectories = new List<string>();
        if (string.IsNullOrWhiteSpace(outputDirectory) || !LongPathFileSystem.DirectoryExists(outputDirectory))
        {
            return deletedDirectories;
        }
        IReadOnlyList<string> directories;
        try
        {
            directories = [.. LongPathFileSystem.EnumerateDirectories(outputDirectory, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length)];
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException)
        {
            return deletedDirectories;
        }
        foreach (string directory in directories)
        {
            if (TryDeleteEmptyDirectory(directory, out string deletedDirectory))
            {
                deletedDirectories.Add(deletedDirectory);
            }
        }
        return deletedDirectories;
    }

    private static bool TryDeleteEmptyDirectory(string directory, out string deletedDirectory)
    {
        deletedDirectory = null;
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }
        try
        {
            if (!LongPathFileSystem.DirectoryExists(directory) || LongPathFileSystem.EnumerateFileSystemEntries(directory).Any())
            {
                return false;
            }
            LongPathFileSystem.DeleteDirectory(directory, recursive: false);
            deletedDirectory = directory;
            return true;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException || ex is FileNotFoundException)
        {
            return false;
        }
    }

    private static void WriteAllText(string path, string text, Encoding encoding)
    {
        using FileStream stream = LongPathFileSystem.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, encoding);
        writer.Write(text);
    }

    private static ExistingFileState InspectExistingFile(string path, string text, Encoding encoding)
    {
        if (!LongPathFileSystem.FileExists(path))
        {
            return ExistingFileState.Missing;
        }

        try
        {
            byte[] expected = encoding.GetBytes(text ?? string.Empty);
            byte[] actual = LongPathFileSystem.ReadAllBytes(path);
            return expected.SequenceEqual(actual)
                ? ExistingFileState.Current
                : ExistingFileState.Outdated;
        }
        catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
        {
            return ExistingFileState.Missing;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return ExistingFileState.Unverified;
        }
    }

    /// <summary>
    /// 表ディレクトリを削除した後に、削除したディレクトリの祖先から出力基点までの <c>folder</c> 行を、整理と同じ一回の同期で実際の更新時刻へ揃える入力を作ります。
    /// 通常・追加通常の基点（ROOT型は基点の行を持たないため対象外）で、配下に <c>.lr2folder</c> が残る最も近い祖先を選びます。
    /// 祖先の行は配下の出力ファイルから作る既存の規則に従うため、配下に出力が残らない基点の行は作らず、更新もしません。
    /// </summary>
    /// <param name="removedDirectories">削除に成功した表ディレクトリと、その表が削除・移行の前にROOT型だったか。</param>
    internal CustomFolderBatchMaterializationResult CreateAncestorRowRefresh(
        IEnumerable<(string Directory, bool WasRootFolder)> removedDirectories,
        CustomFolderOutputSettingsSnapshot settings)
    {
        var result = new CustomFolderBatchMaterializationResult { Settings = settings };
        foreach ((string directory, bool wasRootFolder) in removedDirectories ?? [])
        {
            if (wasRootFolder || string.IsNullOrWhiteSpace(directory)) { continue; }
            // 削除前の表の型は通常です。現在のROOT型かどうかに左右されないよう表を渡さず、含む通常・追加通常の基点で境界を決めます。
            IReadOnlyCollection<string> scopes = directoryRowGenerationScopesProvider(directory, null, settings) ?? [];
            string boundary = scopes.Count == 1 ? Lr2FolderPath.NormalizeDirectoryPath(scopes.First()) : null;
            string child = Lr2FolderPath.NormalizeDirectoryPath(directory);
            if (string.IsNullOrWhiteSpace(boundary) || string.IsNullOrWhiteSpace(child)) { continue; }
            string ancestor = Lr2FolderPath.SafeGetDirectoryName(child);
            while (!string.IsNullOrWhiteSpace(ancestor)
                && !string.Equals(ancestor, boundary, StringComparison.OrdinalIgnoreCase)
                && Lr2FolderPath.IsSameOrDescendant(ancestor, boundary))
            {
                if (HasLr2FolderFile(ancestor))
                {
                    result.SyncItems.Add(new Lr2FolderFileSyncItem { FilePath = child, ParentRowsOnly = true });
                    result.DirectoryRowGenerationScopeDirectories.AddRange(scopes);
                    result.DirectoryRowRootDirectories.UnionWith(registeredRootsProvider());
                    result.DirectoryRowRootDirectories.UnionWith(Lr2FolderPhysicalParentDirectoryTargetHelper.CreateRoots([],
                        settings.LR2CustomFolderOutputBaseDir,
                        CustomFolderOutputBaseRegistry.DeserializeBaseDirectories(settings.LR2CustomFolderAdditionalOutputBaseDirs)));
                    break;
                }
                child = ancestor;
                ancestor = Lr2FolderPath.SafeGetDirectoryName(ancestor);
            }
        }
        if (result.SyncItems.Count > 0)
        {
            AddOwnedDirectoryEntries(result.DirectoryEntries, result.SyncItems, result.DirectoryRowGenerationScopeDirectories, result.DirectoryRowRootDirectories);
        }
        return result;
    }

    private static bool HasLr2FolderFile(string directory)
    {
        try
        {
            return LongPathFileSystem.DirectoryExists(directory)
                && LongPathFileSystem.EnumerateFiles(directory, "*.lr2folder", SearchOption.AllDirectories).Any();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void AddOwnedDirectoryEntries(
        IDictionary<string, RootFileEnumerationEntry> result,
        IReadOnlyCollection<Lr2FolderFileSyncItem> items,
        IReadOnlyCollection<string> directoryRowGenerationScopeDirectories,
        IReadOnlyCollection<string> directoryRowRootDirectories)
    {
        IReadOnlyCollection<string> metadataTargets = Lr2FolderFileDbSyncService.CreateParentDirectoryMetadataTargets(
            items,
            directoryRowGenerationScopeDirectories, directoryRowRootDirectories);
        foreach (string target in metadataTargets ?? [])
        {
            var entry = RootFileEnumerationEntry.FromDirectoryInfo(target);
            string key = Lr2FolderPath.NormalizeDirectoryPath(entry?.Path);
            if (!string.IsNullOrWhiteSpace(key))
            {
                result[key] = new RootFileEnumerationEntry(key, entry.LastWriteTimeUtc, entry.FileSize);
            }
        }
    }

    private void Log(string message)
    {
        logPerformance?.Invoke(message);
    }

    private static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "\"\"";
        }
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private CustomFolderOutputSettingsSnapshot GetSettings()
    {
        return settingsProvider() ?? throw new InvalidOperationException("Custom-folder output settings provider returned null.");
    }

    internal sealed class CustomFolderDefinition
    {
        internal string RelativeDirectory { get; init; }

        internal Lr2FolderFileDefinition Definition { get; init; }

        internal bool IsRandomVariant { get; init; }
    }

    internal sealed class CustomFolderOutputProjection
    {
        internal BMSTable Table { get; set; }

        internal CustomFolderOutputSettingsSnapshot Settings { get; set; }

        internal string OutputDirectory { get; set; }

        internal IReadOnlyCollection<string> OutputRowScopePaths { get; set; } = [];

        internal IReadOnlyList<CustomFolderOutputFileProjection> Files { get; set; } = [];

        internal HashSet<string> ForceWriteFilePaths { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal CustomFolderOutputPhysicalSurface PhysicalSurface { get; set; }
    }

    internal sealed class CustomFolderOutputFileProjection
    {
        internal int Index { get; init; }

        internal string RelativeDirectory { get; init; }

        internal string Text => Definition == null ? null : Lr2FolderFileProjection.CreateManagedText(Definition);

        internal Lr2FolderFileDefinition Definition { get; init; }

        internal string FilePath { get; init; }

        internal string DatabasePath { get; init; }
    }

    internal sealed class CustomFolderBatchMaterializationResult
    {
        internal CustomFolderOutputSettingsSnapshot Settings { get; set; }

        internal List<string> OutputDirectories { get; } = [];

        internal List<string> OutputRowScopeDirectories { get; } = [];

        internal List<string> DirectoryRowGenerationScopeDirectories { get; } = [];

        internal HashSet<string> DirectoryRowRootDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal List<string> Lr2FolderSurfaceScopeDirectories { get; } = [];

        internal List<Lr2FolderFileSyncItem> SyncItems { get; } = [];

        internal List<string> UnverifiedFilePaths { get; } = [];

        internal bool HasUnverifiedFiles => UnverifiedFilePaths.Count > 0;

        internal Dictionary<string, RootFileEnumerationEntry> DirectoryEntries { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal int WrittenFileCount { get; set; }

        internal int UnchangedFileCount { get; set; }

        internal int DeletedFileCount { get; set; }

        internal List<string> PruneScopePaths { get; } = [];

        internal List<string> EmptyOutputDirectories { get; } = [];
    }

    private enum ExistingFileState
    {
        Missing,
        Current,
        Outdated,
        Unverified
    }

    internal sealed class CustomFolderOutputPhysicalMtimeSignatureIndex(
        IReadOnlyDictionary<string, string> signatures,
        bool discoveryComplete)
    {
        internal static CustomFolderOutputPhysicalMtimeSignatureIndex Incomplete { get; } = new(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            discoveryComplete: false);

        private IReadOnlyDictionary<string, string> Signatures { get; } =
            signatures ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal bool DiscoveryComplete { get; } = discoveryComplete;

        internal int SignatureCount => Signatures.Count;

        internal bool TryGetSignature(string outputDirectory, out string signature)
        {
            signature = null;
            string normalizedDirectory = Lr2FolderPath.NormalizeDirectoryPath(outputDirectory);
            return DiscoveryComplete
                && !string.IsNullOrWhiteSpace(normalizedDirectory)
                && Signatures.TryGetValue(normalizedDirectory, out signature);
        }
    }

    private sealed class CustomFolderOutputOwnerResolver
    {
        private const string NoOwner = "";

        private readonly HashSet<string> outputDirectories;

        private readonly Dictionary<string, string> ownerByDirectory = new(StringComparer.OrdinalIgnoreCase);

        internal CustomFolderOutputOwnerResolver(IEnumerable<string> outputDirectories)
        {
            this.outputDirectories = new HashSet<string>(
                (outputDirectories ?? [])
                    .Select(Lr2FolderPath.NormalizeDirectoryPath)
                    .Where(directory => !string.IsNullOrWhiteSpace(directory)),
                StringComparer.OrdinalIgnoreCase);
        }

        internal bool TryFindOwner(string filePath, out string ownerDirectory)
        {
            ownerDirectory = null;
            string directory = Lr2FolderPath.NormalizeDirectoryPath(Lr2FolderPath.SafeGetDirectoryName(filePath));
            if (string.IsNullOrWhiteSpace(directory) || outputDirectories.Count == 0)
            {
                return false;
            }
            if (ownerByDirectory.TryGetValue(directory, out string cachedOwner))
            {
                ownerDirectory = string.Equals(cachedOwner, NoOwner, StringComparison.Ordinal) ? null : cachedOwner;
                return ownerDirectory != null;
            }

            var visitedDirectories = new List<string>();
            string current = directory;
            string resolvedOwner = null;
            while (!string.IsNullOrWhiteSpace(current))
            {
                if (ownerByDirectory.TryGetValue(current, out cachedOwner))
                {
                    resolvedOwner = string.Equals(cachedOwner, NoOwner, StringComparison.Ordinal) ? null : cachedOwner;
                    break;
                }
                visitedDirectories.Add(current);
                if (outputDirectories.Contains(current))
                {
                    resolvedOwner = current;
                    break;
                }
                string parent = Lr2FolderPath.SafeGetParentNormalizedDirectory(current);
                if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent;
            }

            string cacheValue = resolvedOwner ?? NoOwner;
            foreach (string visitedDirectory in visitedDirectories)
            {
                ownerByDirectory[visitedDirectory] = cacheValue;
            }
            ownerDirectory = resolvedOwner;
            return ownerDirectory != null;
        }
    }

    private sealed class CustomFolderOutputPhysicalMtimeSignatureBuilder(string outputDirectory)
    {
        private readonly StringBuilder builder = new();

        private readonly HashSet<string> parentDirectories = new(StringComparer.OrdinalIgnoreCase);

        internal string OutputDirectory { get; } = outputDirectory;

        internal void AddFile(string filePath, DateTime? lastWriteTimeUtc)
        {
            string normalizedFile = CustomFolderOutputPhysicalSurface.NormalizeFilePath(filePath);
            if (string.IsNullOrWhiteSpace(normalizedFile))
            {
                return;
            }
            builder.Append("F\t").Append(normalizedFile).Append('\t')
                .Append(lastWriteTimeUtc?.Ticks.ToString(CultureInfo.InvariantCulture) ?? "missing").Append('\n');
            string parent = Lr2FolderPath.NormalizeDirectoryPath(Lr2FolderPath.SafeGetDirectoryName(normalizedFile));
            while (!string.IsNullOrWhiteSpace(parent))
            {
                parentDirectories.Add(parent);
                if (string.Equals(parent, OutputDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                string next = Lr2FolderPath.SafeGetParentNormalizedDirectory(parent);
                if (string.IsNullOrWhiteSpace(next) || string.Equals(next, parent, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                parent = next;
            }
        }

        internal bool TryBuild(out string signature)
        {
            signature = null;
            string normalizedOutputDirectory = Lr2FolderPath.NormalizeDirectoryPath(OutputDirectory);
            if (string.IsNullOrWhiteSpace(normalizedOutputDirectory))
            {
                return false;
            }
            AppendDirectoryLine(builder, "O", normalizedOutputDirectory);
            foreach (string directory in parentDirectories.OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase))
            {
                if (!string.Equals(directory, normalizedOutputDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    AppendDirectoryLine(builder, "D", directory);
                }
            }
            signature = BMSTable.ComputeSha256Hex(builder.ToString());
            return true;
        }

        private static void AppendDirectoryLine(StringBuilder builder, string kind, string directory)
        {
            var entry = RootFileEnumerationEntry.FromDirectoryInfo(directory);
            string normalizedDirectory = Lr2FolderPath.NormalizeDirectoryPath(entry?.Path ?? directory);
            if (string.IsNullOrWhiteSpace(normalizedDirectory))
            {
                return;
            }
            builder.Append(kind).Append('\t').Append(normalizedDirectory).Append('\t')
                .Append(entry?.LastWriteTimeUtc?.Ticks.ToString(CultureInfo.InvariantCulture) ?? "missing").Append('\n');
        }
    }
}
