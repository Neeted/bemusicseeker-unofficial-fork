#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using Ribbit.BMS;
using Ribbit.Media.Audio;
using Relation = BeMusicSeeker.Models.Utils.LongPathFileSystem.PhysicalDirectoryRelation;

namespace BeMusicSeeker.Models;

/// <summary>一グループの移動元の所持譜面と、それらを除いた所持判定の基準です。</summary>
internal sealed record DuplicateAudioMergeInputs(
    IReadOnlyDictionary<string, (IReadOnlyList<ChartFile> Charts, IReadOnlyList<ChartFile> DirectCharts)> Sources,
    IInstalledChartLookupIndex IndependentOwnership, IPrimaryHashLookup ExistingHashes);

/// <summary>元譜面を鳴らすための整理後の資源配置です。譜面の残存や実際の書込み成功は予測しません。</summary>
internal sealed class DuplicateAudioPreviewPlacement
{
    private readonly string[] sources;
    private readonly string keep;
    private readonly MergeEntries? merge;
    private readonly EditionDiscards wavDiscards;
    private readonly EditionDiscards oggDiscards;
    // 検査済み衝突名の保持形式を、廃棄選定が実際に観測できた範囲だけ記録します。
    private readonly Dictionary<string, Dictionary<string, InspectedCollision>> inspectedByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, bool, string> resolveDirectory;
    private readonly ConcurrentDictionary<(string Path, bool AllowUncreated), string> physicalDirectories = new();

    private DuplicateAudioPreviewPlacement(string keep, string[] sources, MergeEntries? merge,
        IReadOnlyList<string> names, CancellationToken token, Func<string, bool, string> resolveDirectory)
    {
        this.keep = keep;
        this.sources = sources;
        this.merge = merge;
        this.resolveDirectory = resolveDirectory;
        wavDiscards = CaptureDiscards(".ogg", names, token);
        oggDiscards = CaptureDiscards(".wav", names, token);
    }

    /// <summary>選択譜面の元パスを変えず、同じ階層に仮想配置したときの資源基点を返します。</summary>
    internal string GetChartBase(string chartPath)
    {
        string path = Path.GetFullPath(chartPath);
        if (TryGetRelativePath(keep, path, out _)) { return Path.GetDirectoryName(path) ?? keep; }
        foreach (string source in sources)
        {
            if (TryGetRelativePath(source, path, out _))
            {
                string relative = PackageInstallDestinationMap.GetRelativeChartPath(source, path, isDirectoryPackage: true);
                return Path.GetDirectoryName(Path.Combine(keep, relative)) ?? keep;
            }
        }
        throw Unknown(path);
    }

    /// <summary>実整理の書込み前の決定を既存KEEPと各移動元に順に適用して、読み取り用の採用元と衝突整理の残存集合を捕捉します。</summary>
    internal static DuplicateAudioPreviewPlacement Capture(DuplicateAudioInspectionTarget target, bool smartOverwrite,
        bool keepProtectedByRenaming, CancellationToken token, Func<string, IReadOnlyList<ChartFile>>? captureOwnedCharts = null,
        Func<string, bool, string>? resolveDirectory = null,
        Func<IReadOnlyList<string>, DuplicateAudioMergeInputs>? captureMergeInputs = null)
    {
        if (!target.CanPreview) { throw Unknown(target.Folder); }
        string keep = DuplicateMergeSafetyPolicy.NormalizeFolder(target.Folder);
        string[] sources = [.. target.SourceFolders.Select(DuplicateMergeSafetyPolicy.NormalizeFolder)];
        resolveDirectory ??= LongPathFileSystem.ResolvePhysicalDirectoryPath;
        if (sources.Length == 0)
        {
            CheckScan(DuplicateMergeFolderScan.Scan(keep, descend: false, cancellationToken: token));
            return new(keep, sources, null, target.CollisionNames, token, resolveDirectory);
        }

        var roots = new List<(string Path, string Physical)>(sources.Length + 1);
        foreach (string folder in sources.Prepend(keep))
        {
            token.ThrowIfCancellationRequested();
            string physical;
            try { physical = OperatingSystem.IsWindows() ? resolveDirectory(folder, false) : folder; }
            catch (Exception failure) when (IsUnverifiable(failure)) { throw Unknown(folder, failure); }
            if (roots.Any(other => IsLexicallyWithin(folder, other.Path) || IsLexicallyWithin(other.Path, folder)
                || Compare(physical, other.Physical) != Relation.Outside || Compare(other.Physical, physical) != Relation.Outside))
            {
                throw Unknown(folder);
            }
            roots.Add((folder, physical));
        }

        var first = DuplicateMergeFolderScan.Scan(keep, descend: true, cancellationToken: token, requireDistinctNames: true);
        CheckScan(first);
        var merge = new MergeEntries(keep, first);
        var installer = new BmsLibraryPackageInstallService();
        DuplicateAudioMergeInputs? input = captureMergeInputs?.Invoke(sources);
        BmsLibraryPackageInstallService.SessionSuccessOwnershipOverlay? ownership = input == null ? null
            : installer.CreateSessionSuccessOwnershipOverlay(input.IndependentOwnership, input.ExistingHashes);
        foreach (string source in sources)
        {
            var scan = DuplicateMergeFolderScan.Scan(source, descend: true, cancellationToken: token, requireDistinctNames: true);
            CheckScan(scan);
            (IReadOnlyList<ChartFile> Charts, IReadOnlyList<ChartFile> DirectCharts)? sourceInput = input?.Sources.GetValueOrDefault(source);
            // 選択時の組に含まれる譜面と、配置のために観測した同梱譜面を使います。登録の有無で比較を失効させません。
            IEnumerable<ChartFile> observed = sourceInput?.Charts ?? captureOwnedCharts?.Invoke(source) ?? [];
            ChartFile[] ownedCharts = [.. observed.Concat(target.Charts)
                .Where(chart => TryGetRelativePath(source, chart.Path, out string relative) && relative.Length != 0)
                .DistinctBy(chart => chart.Path, StringComparer.OrdinalIgnoreCase)];
            if (ownership != null && BmsLibraryPackageInstallService.FindUnverifiedAlreadyOwnedChartPath(
                ownedCharts, ownership, ownership, [source], ObserveOwnedFile) is { } absentCopy)
            {
                throw Unknown(absentCopy);
            }

            (List<PackageChartEntry> Charts, ISet<string> ExcludedComponents) selection = BmsLibraryPackageInstallService.SelectPackagePlacementInputs(
                ownedCharts.Select(PackageChartEntry.FromChart), new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                source, isSingleFile: false, hashesToSkip: ownership);
            string[] charts = [.. selection.Charts.Select(entry => entry.Chart.Path)];
            if (input != null && charts.FirstOrDefault(path => !LongPathFileSystem.FileExists(path)) is { } missing) { throw Unknown(missing); }

            ComponentMovePlanItem[] components = [.. scan.Files.Values.Where(file => !selection.ExcludedComponents.Contains(file.FullPath))
                .Select(file => new ComponentMovePlanItem
                {
                    SourcePath = file.FullPath,
                    DestinationPath = Path.Combine(keep, installer.GetRelativePathFromDirectory(source, file.FullPath))
                })];
            try
            {
                if (ownership != null && sourceInput?.DirectCharts is { } direct
                    && DuplicateChartCleanupSelector.SelectMovingSourceDeletions(direct, ownedCharts, ownership) is { Count: > 0 } deletions)
                {
                    merge.Apply(installer, source, components, charts, smartOverwrite, keepProtectedByRenaming, token, probeOnly: true);
                    foreach (ChartFile deletion in deletions)
                    {
                        if (!TryGetRelativePath(source, deletion.Path, out string relative) || !scan.Files.ContainsKey(relative))
                        {
                            throw Unknown(deletion.Path);
                        }
                    }
                    // 削除譜面はもともと同梱除外です。実整理が成功した前提で、本計画の譜面候補からだけ取り除きます。
                    var deleted = deletions.Select(chart => chart.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    charts = [.. charts.Where(path => !deleted.Contains(path))];
                }

                IReadOnlyDictionary<string, string> placed = merge.Apply(installer, source, components, charts, smartOverwrite, keepProtectedByRenaming, token);
                if (ownership != null)
                {
                    ownership.AddSuccessfulCharts(selection.Charts.Where(entry => placed.ContainsKey(entry.Chart.Path))
                        .Select(entry => entry.Chart with { Path = placed[entry.Chart.Path] }));
                }
            }
            catch (FileDbMutationDestinationTypeConflictException failure) { throw Unknown(failure.DestinationPath, failure); }
            catch (Exception failure) when (IsUnverifiable(failure)) { throw Unknown(source, failure); }
        }
        var placement = new DuplicateAudioPreviewPlacement(keep, sources, merge, target.CollisionNames, token, resolveDirectory);
        foreach ((string Path, string Physical) root in roots) { placement.physicalDirectories.TryAdd((root.Path, false), root.Physical); }
        return placement;

        bool ObserveOwnedFile(string path)
        {
            if (!TryGetRelativePath(keep, path, out _)) { return LongPathFileSystem.FileExists(path); }
            return merge.Observe(path).File is { } adopted && LongPathFileSystem.FileExists(adopted);
        }
    }

    /// <summary>確定した採用元と廃棄で候補を解決します。欠落と位置の未確定は通常ローダーへ違う結果として返します。</summary>
    internal string Resolve(string candidate, bool keepWav)
    {
        EditionDiscards discarded = keepWav ? wavDiscards : oggDiscards;
        if (merge == null)
        {
            if (discarded.HasEntries) { CheckSingleFolderInput(candidate, discarded); }
            return candidate;
        }
        if (TryGetRelativePath(keep, candidate, out _))
        {
            if (discarded.TryGetExact(candidate, out DiscardEntry entry))
            {
                if (entry.Selected) { throw new FileNotFoundException(null, candidate); }
                throw Unknown(candidate);
            }
            DestinationEntry observed = merge.Observe(candidate);
            if (observed.UncertainAt != null) { throw Unknown(observed.UncertainAt); }
            return observed.File ?? throw new FileNotFoundException(null, candidate);
        }
        if (sources.Any(source => TryGetRelativePath(source, candidate, out _)))
        {
            throw new FileNotFoundException(null, candidate);
        }
        CheckUnprojectedInput(candidate);
        return candidate;
    }

    /// <summary>確定した候補の実体だけをデコーダへ渡し、採用元の案内にも使います。</summary>
    internal AudioInputFile ReadInput(string candidate, bool keepWav) => AudioInputFile.Read(Resolve(candidate, keepWav));

    private void CheckSingleFolderInput(string candidate, EditionDiscards discarded)
    {
        string path = candidate;
        for (int linkCount = 0; ; linkCount++)
        {
            try
            {
                FileAttributes? observed;
                try { observed = TryGetAttributes(path); }
                catch (Exception failure) when (IsUnverifiable(failure))
                {
                    if (FindPhysicalDiscard(path, discarded) != null || linkCount != 0) { throw Unknown(candidate, failure); }
                    // 位置が廃棄と無関係なら、通常の読取り失敗として次候補へ渡します。未確認のファイルは開きません。
                    throw new AudioSourceLoadException(AudioSourceLoadStage.InspectContainer, candidate, failure.Message, failure);
                }
                if (observed is not { } attributes || (attributes & FileAttributes.Directory) != 0) { return; }
                DiscardEntry? entry = FindPhysicalDiscard(path, discarded);
                if (entry is { Selected: true }) { throw new FileNotFoundException(null, candidate); }
                if (entry != null) { throw Unknown(candidate); }

                // リンク自身の名前とリンク経路のどちらからも、捨てる同じエントリを読み直しません。
                if ((attributes & FileAttributes.ReparsePoint) == 0
                    || File.ResolveLinkTarget(LongPathFileSystem.ToExtendedPath(path), returnFinalTarget: false) is not { } link) { return; }
                if (linkCount == 63) { throw Unknown(candidate); }
                path = LongPathFileSystem.NormalizePathForStorage(link.FullName);
            }
            catch (Exception failure) when (IsUnverifiable(failure) && failure is not AudioSourceLoadException
                && !LongPathFileSystem.IsNotFoundFailure(failure))
            {
                throw Unknown(candidate, failure);
            }
        }
    }

    private DiscardEntry? FindPhysicalDiscard(string candidate, EditionDiscards discarded)
    {
        if (!discarded.HasEntries) { return null; }
        if (discarded.Paths.TryGetValue(candidate, out DiscardEntry exact)) { return exact; }
        string parent = Path.GetDirectoryName(candidate) ?? throw Unknown(candidate);
        (string name, bool nameKnown) = ObserveLeaf(candidate);
        string? physical = null;
        DiscardEntry? uncertain = null;
        foreach (DiscardEntry entry in discarded.WithPossibleName(name, nameKnown))
        {
            try { physical ??= GetPhysicalDirectory(parent); }
            catch (Exception failure) when (IsUnverifiable(failure)) { return entry with { Selected = false }; }

            Relation relation = Compare(physical, entry.Parent, includeDescendants: false);
            if (relation == Relation.Outside) { continue; }
            if (relation == Relation.Within && nameKnown && entry.NameKnown)
            {
                if (!MatchesCasing(Path.Combine(parent, name), Path.Combine(parent, entry.Name))) { continue; }
                if (entry.Selected) { return entry; }
            }
            uncertain = entry with { Selected = false };
        }
        return uncertain;
    }

    private void CheckUnprojectedInput(string path)
    {
        try
        {
            IOException? notDirectory = null;
            FileAttributes? attributes = ObserveAncestorAttributes(path, ref notDirectory);
            if (attributes is { } current && (current & FileAttributes.Directory) != 0)
            {
                throw new FileNotFoundException(null, path);
            }
            string parent = Path.GetDirectoryName(path) ?? throw Unknown(path);
            if (attributes == null)
            {
                for (string? ancestor = parent; ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                {
                    if (ObserveAncestorAttributes(ancestor, ref notDirectory) is not { } observed) { continue; }
                    if ((observed & FileAttributes.Directory) != 0) { break; }
                    // 途中が通常ファイルで、かつ整理の外だと確かめたときだけ、この候補は構造上存在しません。
                    if ((observed & FileAttributes.ReparsePoint) == 0 && Path.GetDirectoryName(ancestor) is { } containingDirectory)
                    {
                        string containing = GetPhysicalDirectory(containingDirectory);
                        if (Compare(containing, GetPhysicalDirectory(keep)) == Relation.Outside
                            && sources.All(source => Compare(containing, GetPhysicalDirectory(source)) == Relation.Outside))
                        {
                            throw new FileNotFoundException(null, path);
                        }
                    }
                    throw Unknown(path, notDirectory);
                }
                if (notDirectory != null) { throw Unknown(path, notDirectory); }
            }

            string physical = GetPhysicalDirectory(parent, allowUncreated: attributes == null);
            string physicalKeep = GetPhysicalDirectory(keep);
            switch (Compare(physical, physicalKeep))
            {
                case Relation.Within:
                    string relativeParent = physical[physicalKeep.Length..].TrimStart(Path.DirectorySeparatorChar);
                    // 今は不存在でも、別表記の親に実整理が追加するファイルは「最終も欠落」とは言えません。
                    DestinationEntry projected = merge!.Observe(Path.Combine(keep, relativeParent, Path.GetFileName(path)));
                    if (attributes != null || projected.File != null || projected.UncertainAt != null) { throw Unknown(path); }
                    break;
                case Relation.Unknown:
                    throw Unknown(path);
            }
            if (attributes == null) { throw new FileNotFoundException(null, path); }
            if (sources.Any(source => Compare(physical, GetPhysicalDirectory(source)) != Relation.Outside)
                || (attributes.Value & FileAttributes.ReparsePoint) != 0
                    && File.ResolveLinkTarget(LongPathFileSystem.ToExtendedPath(path), returnFinalTarget: false) != null)
            {
                throw Unknown(path);
            }
        }
        catch (Exception failure) when (IsUnverifiable(failure) && !LongPathFileSystem.IsNotFoundFailure(failure))
        {
            throw Unknown(path, failure);
        }
    }

    private static FileAttributes? ObserveAncestorAttributes(string path, ref IOException? notDirectory)
    {
        try { return TryGetAttributes(path); }
        catch (IOException failure) when (failure.HResult == unchecked((int)0x8007010B)) // ERROR_DIRECTORY
        {
            notDirectory ??= failure;
            return null;
        }
    }

    private static FileAttributes? TryGetAttributes(string path)
    {
        try { return LongPathFileSystem.GetAttributes(path); }
        catch (Exception failure) when (LongPathFileSystem.IsNotFoundFailure(failure)) { return null; }
    }

    private static bool IsUnverifiable(Exception failure)
        => DuplicateMergeFolderScan.IsInputOutputFailure(failure) || failure is Win32Exception;

    private static DuplicateAudioPreviewException Unknown(string path, Exception? cause = null)
        => new(DuplicateAudioPreviewFailure.Placement, path, cause);

    private string GetPhysicalDirectory(string directory, bool allowUncreated = false)
        => !OperatingSystem.IsWindows() ? directory : physicalDirectories.GetOrAdd((directory, allowUncreated),
            static (key, resolve) => resolve(key.Path, key.AllowUncreated), resolveDirectory);

    private static Relation Compare(string? candidate, string? ancestor, bool includeDescendants = true)
        => candidate == null || ancestor == null ? Relation.Unknown
            : LongPathFileSystem.ComparePhysicalDirectories(candidate, ancestor, includeDescendants);

    private static (string Name, bool Known) ObserveLeaf(string path)
    {
        string name = Path.GetFileName(path);
        if (!OperatingSystem.IsWindows()) { return (name, true); }
        try
        {
            return (LongPathFileSystem.IsDosShortName(name) ? Path.GetFileName(LongPathFileSystem.ResolveExistingFileName(path)) : name, true);
        }
        catch (Exception failure) when (IsUnverifiable(failure)) { return (name, false); }
    }

    private sealed class InspectedCollision(string stem, string name)
    {
        internal string Stem { get; } = stem;
        internal string Name { get; } = name;
        internal bool? WavPresent { get; set; }
        internal bool? OggPresent { get; set; }
    }

    /// <summary>実際に試した候補と検査済みの保持形式を照合します。別の位置や確認不能な位置は診断に使いません。</summary>
    internal string? FindMissingKeptInput(BmsAudioCandidateAttempt attempt, bool keepWav)
    {
        if (inspectedByName.Count == 0) { return null; }
        bool missingKeep = attempt.Failure != null && attempt.Path.EndsWith(keepWav ? ".wav" : ".ogg", StringComparison.OrdinalIgnoreCase)
            && BmsAudioResourceLoader.IsMissing(attempt.Failure);
        // 廃棄予定の形式で鳴ると、保持予定の形式は後の候補なら試されません。その実在は廃棄選定の観測を使います。
        bool usedDiscardedFormat = attempt.Failure == null && attempt.Path.EndsWith(keepWav ? ".ogg" : ".wav", StringComparison.OrdinalIgnoreCase);
        if (!missingKeep && !usedDiscardedFormat) { return null; }
        string stem = attempt.Path[..^4];
        if (!inspectedByName.TryGetValue(Path.GetFileName(stem), out Dictionary<string, InspectedCollision>? named)) { return null; }
        if (named.TryGetValue(stem, out InspectedCollision? exact) && LongPathFileSystem.HasMatchingPathCasing(stem, exact.Stem))
        {
            return IsLost(exact) ? exact.Name : null;
        }
        // 単一フォルダの親別名は、同じ名前に案内すべき欠落がある場合だけ、廃棄選定と同じ物理親で照合します。
        if (merge == null && Path.GetDirectoryName(stem) is { } parent && named.Values.Any(IsLost)
            && KnownDirectory(parent) is { } physical)
        {
            foreach (InspectedCollision item in named.Values.Where(IsLost))
            {
                if (Compare(physical, KnownDirectory(Path.GetDirectoryName(item.Stem)), includeDescendants: false) == Relation.Within
                    && LongPathFileSystem.HasMatchingPathCasing(stem, Path.Combine(parent, Path.GetFileName(item.Stem))))
                {
                    return item.Name;
                }
            }
        }
        return null;

        bool IsLost(InspectedCollision item) => (keepWav ? item.WavPresent : item.OggPresent) is bool present
            && (usedDiscardedFormat ? !present : item is not { WavPresent: false, OggPresent: false });

        string? KnownDirectory(string? directory)
        {
            try { return directory == null ? null : GetPhysicalDirectory(directory); }
            catch (Exception failure) when (IsUnverifiable(failure)) { return null; }
        }
    }

    private EditionDiscards CaptureDiscards(string extension, IReadOnlyList<string> names, CancellationToken token)
    {
        var discarded = new EditionDiscards(merge != null);
        var cleanup = new DuplicateBatchAudioCollisionCleanup(extension, names);
        foreach (string name in cleanup.Names)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (DuplicateAudioCollisionCleaner.SelectDiscardPath(keep, name, cleanup, ExistsAfterDiscards) is { } path)
                {
                    AddDiscard(Path.GetFullPath(path), true);
                }
            }
            catch (Exception failure) when (failure is DuplicateAudioPreviewException || IsUnverifiable(failure))
            {
                // 観測できなかった組は、関係する候補だけを「仮想的に廃棄されたか不明」にします。
                AddDiscard(Path.GetFullPath(Path.Combine(keep, name + cleanup.DiscardExtension)), false);
            }
        }
        return discarded;

        bool ExistsAfterDiscards(string path)
        {
            path = Path.GetFullPath(path);
            if (discarded.TryGetExact(path, out DiscardEntry entry))
            {
                if (entry.Selected) { return false; }
                throw Unknown(path);
            }
            bool exists;
            if (merge != null)
            {
                DestinationEntry observed = merge.Observe(path);
                if (observed.UncertainAt != null) { throw Unknown(observed.UncertainAt); }
                exists = observed.File != null;
            }
            else
            {
                exists = DuplicateAudioCollisionCleaner.ObserveAudioFileExists(path);
                if (exists && FindPhysicalDiscard(path, discarded) is { } prior)
                {
                    if (prior.Selected) { return false; }
                    throw Unknown(path);
                }
            }
            if (path.EndsWith(cleanup.KeepExtension, StringComparison.Ordinal))
            {
                string stem = path[..^4];
                string leaf = Path.GetFileName(stem);
                if (!inspectedByName.TryGetValue(leaf, out Dictionary<string, InspectedCollision>? named))
                {
                    inspectedByName.Add(leaf, named = new(StringComparer.OrdinalIgnoreCase));
                }
                if (!named.TryGetValue(stem, out InspectedCollision? collision))
                {
                    named.Add(stem, collision = new(stem, Path.GetRelativePath(keep, stem)));
                }
                if (cleanup.KeepExtension == ".wav") { collision.WavPresent = exists; }
                else { collision.OggPresent = exists; }
            }
            return exists;
        }

        void AddDiscard(string path, bool selected)
        {
            if (merge != null)
            {
                discarded.Add(new(path, null, Path.GetFileName(path), true, selected));
                return;
            }
            (string entryName, bool nameKnown) = ObserveLeaf(path);
            string? parent = null;
            try { parent = GetPhysicalDirectory(Path.GetDirectoryName(path) ?? keep); }
            catch (Exception failure) when (IsUnverifiable(failure)) { /* 同じエントリか不明な候補に限って案内します。 */ }
            discarded.Add(new(path, parent, entryName, nameKnown, selected));
        }
    }

    private readonly record struct DiscardEntry(string Path, string? Parent, string Name, bool NameKnown, bool Selected);

    private sealed class EditionDiscards(bool projected)
    {
        internal Dictionary<string, DiscardEntry> Paths { get; } = new(projected ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly Dictionary<string, List<DiscardEntry>> byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<DiscardEntry> unknownNames = [];

        internal bool HasEntries => Paths.Count != 0;

        internal bool TryGetExact(string path, out DiscardEntry entry)
            => Paths.TryGetValue(path, out entry) && (!projected || MatchesCasing(path, entry.Path));

        internal void Add(DiscardEntry entry)
        {
            if (!Paths.TryAdd(entry.Path, entry) || projected) { return; }
            if (!entry.NameKnown) { unknownNames.Add(entry); return; }
            if (!byName.TryGetValue(entry.Name, out List<DiscardEntry>? entries))
            {
                byName.Add(entry.Name, entries = []);
            }
            entries.Add(entry);
        }

        internal IEnumerable<DiscardEntry> WithPossibleName(string name, bool nameKnown)
            => !nameKnown ? Paths.Values : (byName.GetValueOrDefault(name) ?? []).Concat(unknownNames);
    }

    private static bool TryGetRelativePath(string root, string path, out string relative)
    {
        if (IsLexicallyWithin(path, root) && MatchesCasing(path.AsSpan(0, root.Length), root))
        {
            relative = path[root.Length..].TrimStart(Path.DirectorySeparatorChar);
            return true;
        }
        relative = string.Empty;
        return false;
    }

    private static bool IsLexicallyWithin(string path, string root)
        => LongPathFileSystem.IsSameOrDescendantNormalizedDirectoryPath(path, root);

    private static bool MatchesCasing(ReadOnlySpan<char> path, string known)
        => LongPathFileSystem.MatchPathCasing(path, known) ?? throw Unknown(known);

    private readonly record struct DestinationEntry(string? File = null, bool Directory = false, string? UncertainAt = null);

    // 現在のKEEPと先行する計画の確定した公開分だけを観測します。各計画の途中の状態は宛先として使いません。
    private sealed class MergeEntries(string keep, DuplicateMergeFolderScan initial)
    {
        private readonly Dictionary<string, (string Destination, string Source)> published = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> directories = new(initial.Directories, initial.Directories.Comparer);
        private readonly HashSet<string> possibleFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> uncertainChartFamilies = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> uncertainNumberedFamilies = new(StringComparer.OrdinalIgnoreCase);

        internal IReadOnlyDictionary<string, string> Apply(BmsLibraryPackageInstallService installer, string source, ComponentMovePlanItem[] components,
            string[] charts, bool smart, bool protect, CancellationToken token, bool probeOnly = false)
        {
            var before = new Dictionary<string, DestinationEntry>(StringComparer.Ordinal);
            var possible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chartFamilies = new List<string>();
            var numberedFamilies = new List<string>();
            BmsLibraryPackageInstallService.ValidateComponentDestinationTypes(components, HasEntry);
            List<KeyValuePair<string, string>> chartPlan = installer.CaptureChartDestinationPaths(source, keep, components, charts,
                isOccupied: path => Before(path) is { File: not null } or { Directory: true }, hasEntry: HasEntry);
            // 実整理の削除前probeと同じく、型と譜面予約までで止め、最終候補の採番・公開には進みません。
            if (probeOnly) { return ReadOnlyDictionary<string, string>.Empty; }
            (IReadOnlyList<ComponentMovePlanItem> PlanItems, IReadOnlyList<string> SourceCleanupFiles) final = installer.BuildFinalComponentMovePlan(components, chartPlan, keep, smart, protect,
                path => Before(path).File, ReserveNumberedName, HasEntry, DeferComponent);

            List<(string Destination, string Source)> files = [.. final.PlanItems.Select(item => (item.DestinationPath, item.SourcePath))];
            foreach ((string chart, string destination) in chartPlan)
            {
                if (Before(destination).UncertainAt != null || !LongPathFileSystem.FileExists(chart))
                {
                    chartFamilies.Add(ChartFamily(Relative(destination)));
                    possible.Add(destination);
                }
                else { files.Add((destination, chart)); }
            }

            var fileNames = files.Select(file => file.Destination).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach ((string path, _) in files)
            {
                for (string? parent = Path.GetDirectoryName(path); parent != null && parent != keep; parent = Path.GetDirectoryName(parent))
                {
                    token.ThrowIfCancellationRequested();
                    if (fileNames.Contains(parent)) { throw Unknown(parent); }
                    string relative = Relative(parent);
                    if (directories.TryGetValue(relative, out string? existing))
                    {
                        RequireSameEntry(relative, existing);
                        break;
                    }
                    directories.Add(relative);
                }
            }
            foreach ((string path, string origin) in files)
            {
                string relative = Relative(path);
                if (KnownFileName(relative) is { } existing) { RequireSameEntry(relative, existing); }
                published[relative] = (relative, origin);
            }
            possibleFiles.UnionWith(possible.Select(Relative));
            uncertainChartFamilies.UnionWith(chartFamilies);
            uncertainNumberedFamilies.UnionWith(numberedFamilies);
            return chartPlan.Where(chart => published.TryGetValue(Relative(chart.Value), out (string Destination, string Source) placement)
                && placement.Source == chart.Key).ToDictionary(chart => chart.Key, chart => chart.Value, StringComparer.OrdinalIgnoreCase);

            DestinationEntry Before(string path)
            {
                if (!before.TryGetValue(path, out DestinationEntry entry))
                {
                    before.Add(path, entry = Observe(path));
                }
                return entry;
            }

            bool HasEntry(string path, bool directory)
            {
                token.ThrowIfCancellationRequested();
                DestinationEntry entry = Before(path);
                return directory ? entry.Directory : entry.File != null;
            }

            bool DeferComponent(ComponentMovePlanItem component)
            {
                token.ThrowIfCancellationRequested();
                if (Before(component.DestinationPath).UncertainAt is not { } unknown) { return false; }
                if (!MayDefer(component.SourcePath)) { throw Unknown(unknown); }
                numberedFamilies.Add(Relative(component.DestinationPath));
                possible.Add(component.DestinationPath);
                return true;
            }

            bool MayDefer(string path) => ChartFileKindResolver.IsSupportedChartFilePath(path)
                || smart && protect && BmsLibraryPackageInstallService.IsSmartOverwriteProtectedExtension(path);

            string? ReserveNumberedName(ComponentMovePlanItem component, string _, Func<string, bool> isReserved)
            {
                // 同内容の既存先があれば実整理は省略します。生じうる連番先を採用元にはせず、そこへの参照のみ不確定にします。
                foreach (string path in BmsLibraryLibraryFileOperationsService.EnumerateCollisionNames(component.DestinationPath))
                {
                    token.ThrowIfCancellationRequested();
                    if (isReserved(path)) { continue; }
                    DestinationEntry entry = Before(path);
                    if (entry.Directory || entry.File != null) { continue; }
                    if (!possible.Add(path) || entry.UncertainAt != null)
                    {
                        numberedFamilies.Add(Relative(component.DestinationPath));
                    }
                    break;
                }
                return null;
            }
        }

        /// <summary>書込前計画へは現在の型・採用元を、譜面へは確定した採用元か未確定になった最初の位置を返します。</summary>
        internal DestinationEntry Observe(string path)
        {
            try
            {
                if (!IsLexicallyWithin(path, keep))
                {
                    FileAttributes? attributes = TryGetAttributes(path);
                    return attributes == null ? default : (attributes.Value & FileAttributes.Directory) != 0 ? new(Directory: true) : new(File: path);
                }
                string relative = Relative(path);
                if (relative.Length == 0) { return new(Directory: true); }
                if (FindDeclaredFile(relative) is { } found) { return new(File: found); }
                if (FindDeclaredDirectory(relative) != null) { return new(Directory: true); }

                for (int start = 0; start < relative.Length;)
                {
                    int separator = relative.IndexOf(Path.DirectorySeparatorChar, start);
                    bool leaf = separator < 0;
                    string prefix = leaf ? relative : relative[..separator];
                    if (FindDeclaredFile(prefix) != null) { return default; }
                    if (FindDeclaredDirectory(prefix) != null)
                    {
                        start = separator + 1;
                        continue;
                    }

                    string destination = Path.Combine(keep, prefix);
                    // KEEPを実際に開けるのに走査上の同名ではないものは、既存の短縮名等です。別のファイルや親を新規配置とみなしません。
                    if (TryGetAttributes(destination) != null || CouldRenameTo(prefix))
                    {
                        return new(UncertainAt: destination);
                    }
                    return default;
                }
                return default;
            }
            catch (DuplicateAudioPreviewException failure) { return new(UncertainAt: failure.Detail ?? path); }
            catch (Exception failure) when (IsUnverifiable(failure)) { return new(UncertainAt: path); }
        }

        private string Relative(string path) => path[keep.Length..].TrimStart(Path.DirectorySeparatorChar);

        private string? KnownFileName(string relative) => published.TryGetValue(relative, out (string Destination, string Source) moved)
            ? moved.Destination : initial.Files.GetValueOrDefault(relative)?.RelativePath;

        private string? FindDeclaredFile(string relative)
        {
            if (published.TryGetValue(relative, out (string Destination, string Source) moved))
            {
                return MatchesDestination(relative, moved.Destination) ? moved.Source : null;
            }
            return initial.Files.TryGetValue(relative, out DuplicateMergeScannedFile? found)
                && MatchesDestination(relative, found.RelativePath) ? found.FullPath : null;
        }

        private string? FindDeclaredDirectory(string relative)
            => directories.TryGetValue(relative, out string? found) && MatchesDestination(relative, found) ? found : null;

        private bool CouldRenameTo(string relative)
            => HasMatchingName(possibleFiles, relative) || HasMatchingName(uncertainChartFamilies, ChartFamily(relative))
                || NumberFamily(relative) is { } family && HasMatchingName(uncertainNumberedFamilies, family);

        private bool HasMatchingName(HashSet<string> names, string requested)
            => names.TryGetValue(requested, out string? known) && MatchesDestination(requested, known);

        private static string ChartFamily(string relative)
            => Path.Combine(Path.GetDirectoryName(relative) ?? string.Empty,
                Path.GetFileNameWithoutExtension(relative).TrimEnd('_') + Path.GetExtension(relative));

        private static string? NumberFamily(string relative)
        {
            string stem = Path.GetFileNameWithoutExtension(relative);
            int open = stem.LastIndexOf('(');
            if (!stem.EndsWith(')') || open < 0 || open >= stem.Length - 2
                || stem.AsSpan(open + 1, stem.Length - open - 2).IndexOfAnyExceptInRange('0', '9') >= 0) { return null; }
            return Path.Combine(Path.GetDirectoryName(relative) ?? string.Empty, stem[..open] + Path.GetExtension(relative));
        }

        private void RequireSameEntry(string relative, string known)
        {
            if (!MatchesDestination(relative, known)) { throw Unknown(Path.Combine(keep, relative)); }
        }

        private bool MatchesDestination(string relative, string known)
            => relative == known || MatchesCasing(Path.Combine(keep, relative), Path.Combine(keep, known));
    }

    private static void CheckScan(DuplicateMergeFolderScan scan)
    {
        if (scan.Links.Count != 0 || scan.Failures.Count != 0)
        {
            string affected = Path.Combine(scan.Folder, scan.Failures.FirstOrDefault() ?? scan.Links[0]);
            throw new DuplicateAudioPreviewException(DuplicateAudioPreviewFailure.Placement, affected);
        }
    }
}

/// <summary>比較の実行条件を満たさなかった理由です。素材の「非同等」とは別です。</summary>
internal enum DuplicateAudioPreviewFailure
{
    Busy,
    Placement,
    MissingResource,
    NoAudio,
    TooLong,
    TemporaryUnavailable
}

/// <summary>比較は成立しませんが、検査結果やファイルを変更しない失敗です。</summary>
internal sealed class DuplicateAudioPreviewException(DuplicateAudioPreviewFailure reason, string? detail = null, Exception? innerException = null)
    : Exception(detail, innerException)
{
    /// <summary>利用者に案内する失敗の分類。</summary>
    internal DuplicateAudioPreviewFailure Reason { get; } = reason;

    /// <summary>失敗したパスなど、分かっている場合の対象。</summary>
    internal string? Detail { get; } = detail;
}
