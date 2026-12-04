using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models;

public partial class BMSLibrary
{
    private static readonly char[] collectionInvalidFileNameChars = Path.GetInvalidFileNameChars();

    /// <summary>セッション開始時の新規認定と自動確定の条件を捕捉します。ライブラリの所持・配置は導入の受付時に取得します。</summary>
    internal PlaylistCollectionInstallPolicy CaptureCollectionInstallPolicy()
    {
        BmsLibraryOptionsSnapshot options = CurrentOptionsSnapshot;
        return new(options.RequireCompleteUsedResourcesForAutoInstall, options.AutoNewInstallMinAudioHealth,
            options.InstallDestinationAutoApplyMinAudioHealth, options.AutoApplyAmbiguousInstallDestination);
    }

    /// <summary>管理ファイルから実MD5と新規導入候補、入力不良で除外した譜面の集計を確定し、新しい管理領域を所有者へ渡します。借用時は実効名で調べ、原本を消費しません。</summary>
    internal PlaylistCollectionArtifact InspectCollectionFile(string path, Action<string> retainInput, CancellationToken token, PlaylistCollectionInstallPolicy policy,
        string borrowedFileName, IReadOnlyCollection<PlaylistCollectionArtifact> previouslyOpenedArchives, bool keepWholeInput = false)
    {
        token.ThrowIfCancellationRequested();
        if (borrowedFileName != null && (borrowedFileName.IndexOfAny(collectionInvalidFileNameChars) >= 0
            || System.Text.RegularExpressions.Regex.IsMatch(borrowedFileName, @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
        {
            return Empty(PlaylistCollectionEmptyReason.InvalidFileName);
        }
        if (ChartFileKindResolver.IsSupportedChartFilePath(borrowedFileName)
            && borrowedFileName.Length > SevenZipArchiveExtractor.MaximumWindowsFileNameLength)
        {
            return Empty(PlaylistCollectionEmptyReason.FileNameTooLong);
        }
        var inspection = new PlaylistCollectionArchiveInspection(borrowedFileName, previouslyOpenedArchives);
        List<string> paths = packageInstallService.ExpandInstallSourcesWithProgress([path], fileMutationService,
            targetOnlyFileMutationOptions, null, null, CollectionInspectionProgress.Instance, token, retainInput, inspection);
        token.ThrowIfCancellationRequested();
        if (inspection.ReusedArchive != null) { return inspection.ReusedArchive; }
        if (inspection.Rejection is { } rejection)
        {
            return new([], new HashSet<ChartPackage>(), policy.InstallDestinationAutoApplyMinAudioHealth,
                emptyReason: rejection, rejectedArchiveFormat: inspection.ArchiveFormat, rejectedArchiveEntriesOpened: inspection.EntriesOpened);
        }
        List<ChartPackage> packages = [];
        int excludedChartCount = 0;
        List<string> excludedArchiveChartPaths = null;
        string source = null, sourceRoot = null;
        foreach (string expanded in paths)
        {
            if (LongPathFileSystem.DirectoryExists(expanded))
            {
                Dictionary<PackageChartEntry, ChartResourceReference> previews = [];
                ChartPackageDiscoveryResult discovery = packageInstallService.SearchChartPackagesRecursivelyWithMetadata(expanded, token: token, previews: previews,
                    onInvalidChart: invalidPath =>
                    {
                        excludedChartCount++;
                        // 今回作った展開先だけから除き、通常導入で再探索される際にも正常な譜面と添付物を使います。
                        if (inspection.ArchiveFormat.HasValue)
                        {
                            if (excludedChartCount <= 3)
                            {
                                (excludedArchiveChartPaths ??= []).Add(Path.GetRelativePath(expanded, invalidPath));
                            }
                            LongPathFileSystem.DeleteFile(invalidPath);
                        }
                    });
                token.ThrowIfCancellationRequested();
                if (discovery.Failures.Count != 0) { throw new AggregateException(discovery.Failures); }
                if (keepWholeInput)
                {
                    source = sourceRoot = expanded;
                    packages.AddRange(discovery.Packages);
                    continue;
                }
                foreach (ChartPackage package in discovery.Packages)
                {
                    if (BmsLibraryPackageInstallService.IsSingleWorkDirectCharts(package.ChartEntries))
                    {
                        packages.Add(string.Equals(package.path, expanded, StringComparison.OrdinalIgnoreCase) ? package
                            : PrepareCollectionWork(package.ChartEntries, package, expanded, previews, retainInput, token));
                    }
                    else
                    {
                        foreach (IGrouping<(string Title, string Artist), PackageChartEntry> work in package.ChartEntries.GroupBy(entry =>
                        {
                            (string title, string artist, string chartPath) = PackageInstallEstimationSnapshotBuilder.ProjectMetadataRecord(entry.Chart);
                            return InstallEstimationMetadataNormalizer.BuildPairKey(title, artist) ?? (chartPath, string.Empty);
                        }))
                        {
                            packages.Add(PrepareCollectionWork(work, null, expanded, previews, retainInput, token));
                        }
                    }
                }
            }
            else if (ChartFileKindResolver.IsSupportedChartFilePath(borrowedFileName ?? expanded))
            {
                string root = TempDirectoryPublisher.Get("collection-chart");
                retainInput(root);
                string copy = Path.Combine(root, borrowedFileName ?? Path.GetFileName(expanded));
                if (borrowedFileName == null) { File.Move(expanded, copy); }
                else { File.Copy(expanded, copy); }
                var entry = PackageChartEntry.FromPath(copy, out _, out Exception failure);
                if (failure != null)
                {
                    if (BmsLibraryPackageInstallService.IsCollectionChartInputFailure(copy, failure))
                    { return Empty(PlaylistCollectionEmptyReason.InvalidChart, excludedChartCount: 1); }
                    throw failure;
                }
                if (entry != null)
                {
                    packages.Add(BmsLibraryPackageInstallService.CreatePackageWithKnownCharts(copy, false, [entry]));
                    if (keepWholeInput) { (source, sourceRoot) = (copy, root); }
                }
            }
        }
        PlaylistCollectionEmptyReason emptyReason = excludedChartCount > 0 ? PlaylistCollectionEmptyReason.InvalidChart : PlaylistCollectionEmptyReason.NoReadableCharts;
        if (keepWholeInput)
        {
            return new(packages, new HashSet<ChartPackage>(), policy.InstallDestinationAutoApplyMinAudioHealth,
                inspection.ArchiveFormat, source, sourceRoot, emptyReason,
                excludedChartCount: excludedChartCount, excludedArchiveChartPaths: excludedArchiveChartPaths);
        }
        var classified = new AutoInstallWorkflowResult();
        BmsLibraryPackageInstallService.ClassifyInstallPackages(classified, packages, null, CreateInstalledChartLookupSnapshotUnsafe(),
            policy.RequireCompleteUsedResourcesForAutoInstall, policy.AutoNewInstallMinAudioHealth);
        return new(packages, classified.AutoInstallCandidates.ToHashSet(), policy.InstallDestinationAutoApplyMinAudioHealth,
            inspection.ArchiveFormat, emptyReason: emptyReason,
            excludedChartCount: excludedChartCount, excludedArchiveChartPaths: excludedArchiveChartPaths);

        PlaylistCollectionArtifact Empty(PlaylistCollectionEmptyReason reason, int excludedChartCount = 0)
            => new([], new HashSet<ChartPackage>(), policy.InstallDestinationAutoApplyMinAudioHealth, emptyReason: reason, excludedChartCount: excludedChartCount);
    }

    // 一作品として発見したディレクトリは添付物ごと保持する。混載の作品は譜面と参照資源だけを切り出す。
    private static ChartPackage PrepareCollectionWork(IEnumerable<PackageChartEntry> charts, ChartPackage original, string extractionRoot,
        IReadOnlyDictionary<PackageChartEntry, ChartResourceReference> previews, Action<string> retainInput, CancellationToken token)
    {
        string wholeDirectory = original != null && PendingPackageScopeObservation.IsDirectoryPackage(original) ? original.path : null;
        string common = wholeDirectory ?? Path.GetDirectoryName(charts.First().Chart.Path);
        HashSet<string> resources = new(StringComparer.OrdinalIgnoreCase);
        foreach (PackageChartEntry entry in charts)
        {
            token.ThrowIfCancellationRequested();
            string directory = Path.GetDirectoryName(entry.Chart.Path);
            IncludeDirectory(directory);
            // 発見時の全定義にはbmsonのpreview_musicも原文で含まれる。BMS/PMSのPREVIEWはそのときの付帯値を使う。
            IEnumerable<ChartResourceReference> members = entry.Chart.Resources;
            if (previews.TryGetValue(entry, out ChartResourceReference preview)) { members = members.Append(preview); }
            foreach (ChartResourceReference reference in members)
            {
                if (wholeDirectory != null && reference.Status != ChartResourcePathNormalizationStatus.ParentTraversalUnsupported) { continue; }
                foreach ((string resource, string ancestor) in FindCollectionResources(reference, directory, extractionRoot))
                {
                    if (wholeDirectory == null || !LongPathFileSystem.IsSameOrDescendantDirectoryPath(resource, wholeDirectory)) { resources.Add(resource); }
                    if (!string.Equals(ancestor, directory, StringComparison.OrdinalIgnoreCase)) { IncludeDirectory(ancestor); }
                }
            }
        }
        if (original != null && resources.Count == 0 && (wholeDirectory == null || string.Equals(common, wholeDirectory, StringComparison.OrdinalIgnoreCase)))
        { return original; }

        string root = TempDirectoryPublisher.Get("collection-work");
        retainInput(root);
        if (wholeDirectory != null) { LongPathFileSystem.CopyDirectory(wholeDirectory, Target(wholeDirectory), overwrite: false); }
        foreach (string resource in resources) { CopyMember(resource); }
        List<PackageChartEntry> entries = [];
        foreach (PackageChartEntry entry in charts)
        {
            token.ThrowIfCancellationRequested();
            string source = entry.Chart.Path;
            if (wholeDirectory == null) { CopyMember(source); }
            var copy = PackageChartEntry.FromPath(Target(source), out _, out Exception failure);
            if (failure != null) { throw failure; }
            entries.Add(copy);
        }
        return BmsLibraryPackageInstallService.CreatePackageWithKnownCharts(root, false, entries);

        void IncludeDirectory(string directory)
        {
            while (!LongPathFileSystem.IsSameOrDescendantDirectoryPath(directory, common)) { common = Path.GetDirectoryName(common); }
        }

        string Target(string source) => Path.Combine(root, Path.GetRelativePath(common, source));

        void CopyMember(string source)
        {
            token.ThrowIfCancellationRequested();
            string target = Target(source);
            LongPathFileSystem.CreateDirectory(Path.GetDirectoryName(target));
            LongPathFileSystem.CopyFile(source, target, overwrite: false);
        }
    }

    // 展開入口が再解析ポイントを拒否した私有ツリー内でだけ原文を辿る。親参照の通常の非照合・自動導入禁止は変更しない。
    private static IEnumerable<(string Resource, string Ancestor)> FindCollectionResources(ChartResourceReference reference, string directory, string extractionRoot)
    {
        if (reference.Classification != ChartResourceClassification.Matchable && reference.Status != ChartResourcePathNormalizationStatus.ParentTraversalUnsupported)
        { yield break; }
        string raw = reference.RawPath.Trim();
        if (Path.IsPathFullyQualified(raw) || raw.Contains(':')) { yield break; }
        // 単独の先頭区切りを取り除き、他の相対参照と同じ展開先の境界内で辿る。
        string[] parts = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string ancestor = directory;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string part = parts[i];
            if (part == ".") { continue; }
            if (part == "..")
            {
                if (string.Equals(directory, extractionRoot, StringComparison.OrdinalIgnoreCase)) { yield break; }
                if (string.Equals(directory, ancestor, StringComparison.OrdinalIgnoreCase)) { ancestor = Path.GetDirectoryName(directory); }
                directory = Path.GetDirectoryName(directory);
            }
            else
            {
                if (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(collectionInvalidFileNameChars) >= 0) { yield break; }
                directory = Path.Combine(directory, part);
            }
        }
        string stem = Path.GetFileNameWithoutExtension(parts[^1]);
        if (stem.IndexOfAny(collectionInvalidFileNameChars) >= 0) { yield break; }
        string key = Path.Combine(directory, stem);
        string[] extensions = reference.Kind switch
        {
            ChartResourceKind.Audio => ChartResourceExtensions.AudioExtensions,
            ChartResourceKind.Image => ChartResourceExtensions.ImageExtensions,
            ChartResourceKind.Movie => ChartResourceExtensions.MovieExtensions,
            _ => []
        };
        foreach (string extension in extensions)
        {
            string resource = key + extension;
            if (LongPathFileSystem.FileExists(resource)) { yield return (resource, ancestor); }
        }
    }

    /// <summary>自動収集がLの取得後に確保するPの受付です。LR2連携時には物理パスが決まる前から保持します。</summary>
    internal ChartFileOperationSynchronizer GetCollectionPlaylistAdmission()
        => UseLR2 ? Lr2Synchronization.PlaylistOperationAdmission : null;

    private sealed class CollectionInspectionProgress : IPackageInstallProgressWriter
    {
        internal static readonly CollectionInspectionProgress Instance = new();
        public void TryWrite(PackageInstallProgressUpdate update) { }
    }

    // 受付中の所持・配置と収集開始時の判定条件で、収集した有限の候補だけを通常の一括取り込みに渡す。
    private AutoInstallWorkflowResult PrepareCollectionInstallWorkflow(PlaylistCollectionInstallBatch batch, BmsLibraryOptionsSnapshot options, CancellationToken token)
    {
        var workflow = new AutoInstallWorkflowResult { OptionsSnapshot = options, IsFinalCollectionBatch = batch.Acquired != null };
        CaptureCollectionInstallState(workflow);
        batch.AlreadyOwned.UnionWith(batch.Choices.Select(c => c.Md5).Where(workflow.InstalledChartLookup.ContainsPrimaryHash));
        PlaylistCollectionInstallChoice[] choices = batch.Choices.Where(c => !batch.AlreadyOwned.Contains(c.Md5) && c.Chart.Md5s.Contains(c.Md5)).ToArray();
        HashSet<ChartPackage> pending = [.. workflow.PendingPackageSnapshot];
        IReadOnlyList<string> libraryRoots = lr2SearchRootSnapshotOwner.CaptureForUpdate(options).RequestedRoots;
        ChartPackage[] acquired = batch.Acquired?.SelectMany(artifact => artifact.Packages).Distinct().ToArray() ?? [];
        bool HasUnownedCharts(ChartPackage package) =>
            package.ChartEntries.Any(entry => !workflow.InstalledChartLookup.ContainsPrimaryHash(entry.Chart.Md5));
        workflow.CollectionRegisteredPendingPackages.AddRange(acquired.Where(p => pending.Contains(p)
            && LongPathFileSystem.EntryExists(p.path) && HasUnownedCharts(p)));
        workflow.RegistrationOnlyPackages.UnionWith(workflow.CollectionRegisteredPendingPackages.Where(p => batch.DestinationTypeRefusedSourcePaths.Contains(p.path)));
        List<ChartPackage> candidates = [.. choices.SelectMany(c => c.Chart.FindChartCopies(c.Md5))
            .Concat(choices.Where(c => c.Body != null).SelectMany(c => c.Body.Packages))
            .Concat(acquired).Distinct()
            .Where(p => !pending.Contains(p)
                && !batch.DestinationTypeRefusedSourcePaths.Contains(p.path)
                && (!workflow.IsFinalCollectionBatch || HasUnownedCharts(p))
                && LongPathFileSystem.EntryExists(p.path)
                && !libraryRoots.Any(root => LongPathFileSystem.IsSameOrDescendantDirectoryPath(p.path, root)))];
        BmsLibraryPackageInstallService.ClassifyInstallPackages(workflow, candidates, null, workflow.InstalledChartLookup,
            options.RequireCompleteUsedResourcesForAutoInstall, options.AutoNewInstallMinAudioHealth, reuseInspectedSource: true);
        if (!workflow.IsFinalCollectionBatch)
        {
            var newCandidates = workflow.AutoInstallCandidates.ToHashSet();
            var pendingCandidates = workflow.PendingPackagesToAdd.ToHashSet();
            (PlaylistCollectionInstallChoice Choice, ChartPackage Chart)[] resolved = choices.Select(choice =>
            {
                IEnumerable<ChartPackage> copies = choice.Chart.FindChartCopies(choice.Md5);
                ChartPackage chart = copies.FirstOrDefault(newCandidates.Contains) ?? copies.FirstOrDefault(pendingCandidates.Contains) ?? copies.First();
                return (Choice: choice, Chart: chart);
            }).ToArray();
            // ネットワーク待ちや先行する別バッチで当該差分の導入先が揃っていれば、取得済みでも追加本体は導入しない。
            HashSet<ChartPackage> estimated = [];
            if (batch.KeepUnresolved)
            {
                var withBody = resolved.Where(item => item.Choice.Body != null).Select(item => item.Chart).ToHashSet();
                var differences = workflow.PendingPackagesToAdd.Where(withBody.Contains).ToList();
                if (differences.Count != 0) { estimated = FindCollectionDestinations(differences, options, token); }
            }
            HashSet<ChartPackage> selected = [];
            foreach ((PlaylistCollectionInstallChoice choice, ChartPackage chart) in resolved)
            {
                token.ThrowIfCancellationRequested();
                if (pending.Contains(chart)) { continue; }
                ChartPackage body = newCandidates.Contains(chart) || estimated.Contains(chart) ? null
                    : choice.Body?.FindBody(chart, choice.Md5, newCandidates, options.InstallDestinationAutoApplyMinAudioHealth, choice.BodyRequiresSelectedMd5);
                if (body != null) { selected.Add(body); }
                ChartPackage target = body != null && body.ChartEntries.Any(e => string.Equals(e.Chart.Md5, choice.Md5, StringComparison.OrdinalIgnoreCase))
                    ? body : chart;
                selected.Add(target);
                batch.SelectedCharts.Add((choice.Md5, target));
            }
            workflow.AutoInstallCandidates.RemoveAll(p => !selected.Contains(p));
            workflow.PendingPackagesToAdd.RemoveAll(p => !selected.Contains(p));
        }
        if (!batch.KeepUnresolved && workflow.PendingPackagesToAdd.Count != 0)
        {
            HashSet<ChartPackage> ready = FindCollectionDestinations(workflow.PendingPackagesToAdd, options, token);
            workflow.PendingPackagesToAdd.RemoveAll(p => !ready.Contains(p));
        }
        workflow.DiscoveredPackages.AddRange(workflow.AutoInstallCandidates.Concat(workflow.PendingPackagesToAdd)
            .Concat(workflow.CollectionRegisteredPendingPackages));
        workflow.ExpandedInstallPaths = [.. workflow.DiscoveredPackages.Select(p => p.path)];
        batch.InstallInputPaths = workflow.ExpandedInstallPaths;
        batch.ParticipatingPackages = workflow.DiscoveredPackages;
        batch.NewPackageMd5Candidates.UnionWith(workflow.DiscoveredPackages.SelectMany(p => p.ChartEntries)
            .Select(entry => entry.Chart.Md5).Where(md5 => !string.IsNullOrEmpty(md5) && !workflow.InstalledChartLookup.ContainsPrimaryHash(md5)));
        return workflow;
    }

    private AutoInstallWorkflowResult PrepareCollectionPendingBatch(PlaylistCollectionPendingBatch batch, BmsLibraryOptionsSnapshot options, CancellationToken token)
    {
        // 配置確定後の通常推定入力から、同じMD5を増やす別コピーだけを比較します。
        PendingEstimateSourceBatchSnapshot sources = PrepareAutomaticPendingEstimateSourcesUnsafe([.. batch.EstimateTargets], options);
        var workflow = new AutoInstallWorkflowResult { OptionsSnapshot = options, PreparedEstimateSources = sources };
        CaptureCollectionInstallState(workflow);
        var candidates = batch.Candidates.ToHashSet();
        var estimateTargets = batch.EstimateTargets.ToHashSet();
        ChartPackage[] packages = [.. batch.Registered, .. batch.Candidates];
        var hashes = new Dictionary<ChartPackage, HashSet<string>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in packages)
        {
            var unowned = package.ChartEntries.Select(entry => entry.Chart.Md5)
                .Where(hash => !string.IsNullOrEmpty(hash) && !workflow.InstalledChartLookup.ContainsPrimaryHash(hash))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            hashes.Add(package, unowned);
            duplicates.UnionWith(unowned.Where(hash => !seen.Add(hash)));
        }
        HashSet<ChartPackage> ready = FindCollectionDestinations(sources.PackageStates.Where(state => hashes[state.Package].Overlaps(duplicates)), options, token);
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ChartPackage package in packages.OrderByDescending(ready.Contains))
        {
            if (candidates.Contains(package))
            {
                if (BmsLibraryPackageInstallService.AddDistinctHashes(hashes[package], covered))
                {
                    workflow.PendingPackagesToAdd.Add(package);
                }
            }
            else
            {
                covered.UnionWith(hashes[package]);
                if (estimateTargets.Contains(package)) { workflow.CollectionRegisteredPendingPackages.Add(package); }
            }
        }
        workflow.DiscoveredPackages.AddRange(workflow.PendingPackagesToAdd.Concat(workflow.CollectionRegisteredPendingPackages));
        workflow.ExpandedInstallPaths = [.. workflow.DiscoveredPackages.Select(package => package.path)];
        var included = workflow.DiscoveredPackages.ToHashSet();
        sources.PackageStates.RemoveAll(state => !included.Contains(state.Package));
        workflow.RegistrationOnlyPackages.UnionWith(workflow.PendingPackagesToAdd.Where(package => !estimateTargets.Contains(package)));
        return workflow;
    }

    private void CaptureCollectionInstallState(AutoInstallWorkflowResult workflow)
    {
        using (rwlockBMSFilesInitializedAll.GetReaderGuard())
        using (rwlockPendingInstallCharts.GetReaderGuard())
        using (rwlockBMSFiles.GetReaderGuard())
        {
            workflow.InstalledChartLookup = CreateInstalledChartLookupSnapshotUnsafe();
            workflow.PendingPackageSnapshot = [.. ChartPackagesPending];
        }
    }

    // 追加の本体が要るかを、未登録の入力で通常と同じ自動推定条件から判定する。推定状態は保留登録後に確定する。
    private HashSet<ChartPackage> FindCollectionDestinations(List<ChartPackage> packages, BmsLibraryOptionsSnapshot options, CancellationToken token)
    {
        PendingEstimateSourceBatchSnapshot sources = PrepareAutomaticPendingEstimateSourcesUnsafe(packages, options);
        return FindCollectionDestinations(sources.PackageStates, options, token);
    }

    private HashSet<ChartPackage> FindCollectionDestinations(IEnumerable<PendingEstimateSourceBatchPackageState> states,
        BmsLibraryOptionsSnapshot options, CancellationToken token)
    {
        PendingInstallEstimateEvaluationContext context = CreatePendingInstallEstimateEvaluationContextUnsafe(options);
        var ready = new HashSet<ChartPackage>();
        Parallel.ForEach(states.Where(state => !HasInstalledDestinationResolveFailed(state)
                && !HasSourceSurfaceScanLimitExceeded(state) && !state.SkipAutomaticEstimation),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = ResolvePendingInstallEstimateParallelPackageDegree(options.PendingInstallEstimateMaxParallelPackages) },
            state =>
            {
                var request = new PendingInstallEstimateEvaluationRequest
                {
                    Package = state.Package,
                    AlreadyInstalledEntries = [.. state.AlreadyInstalledEntries],
                    TargetEntries = [.. state.TargetEntries],
                    CandidatePolicy = InstallEstimationCandidatePolicy.RelatedOnly,
                    EstimateMode = state.EstimateMode,
                    BatchState = state
                };
                PendingInstallEstimateEvaluationResult result = EvaluatePendingInstallEstimateRequestCore(request, context, InstallEstimationExecutionPolicy.ForManualBatch(), token, evaluateDetached: true);
                if (result.OutcomeKind == PendingInstallEstimateEvaluationOutcomeKind.EstimatedResult && result.EstimationData.Result?.ShouldAutoApplyDestination == true)
                { lock (ready) { ready.Add(state.Package); } }
            });
        return ready;
    }

    /// <summary>選択MD5の現在の所持と今回登録した保留を返します。変更受付の終端では、同じ所持索引で参加作品の新規所持も確定します。</summary>
    internal PlaylistCollectionInstallState ReadCollectionInstallState(
        PlaylistCollectionInstallBatch batch, bool atExecutionTerminal = false)
    {
        OwnedChartHashIndexVersionedSnapshot lookup = GetOwnedChartHashIndexSnapshot();
        var owned = batch.Choices.Select(c => c.Md5).Where(lookup.ContainsMd5).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingPackageMd5s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (rwlockPendingInstallCharts.GetReaderGuard())
        {
            var requested = batch.ParticipatingPackages.ToHashSet();
            requested.IntersectWith(ChartPackagesPending);
            foreach ((string md5, ChartPackage package) in batch.SelectedCharts)
            {
                if (!owned.Contains(md5) && requested.Contains(package)) { pending.Add(md5); }
            }
            pendingPackageMd5s.UnionWith(requested.SelectMany(package => package.ChartEntries)
                .Select(entry => entry.Chart.Md5).Where(md5 => !string.IsNullOrEmpty(md5) && !lookup.ContainsMd5(md5)));
            if (batch.Acquired != null)
            {
                pending.UnionWith(batch.Choices.Select(choice => choice.Md5).Where(pendingPackageMd5s.Contains));
            }
        }
        IReadOnlySet<string> newlyOwned = FrozenSet<string>.Empty;
        if (atExecutionTerminal)
        {
            batch.NewPackageMd5Candidates.RemoveWhere(md5 => !lookup.ContainsMd5(md5));
            newlyOwned = batch.NewPackageMd5Candidates;
        }
        return new(owned, pending, newlyOwned, pendingPackageMd5s);
    }

    /// <summary>この収集要求が所有した残存入力だけを回収し、保留が使用する範囲と復旧候補のファイルを保持します。</summary>
    internal void ReleaseCollectionInputs(IEnumerable<string> roots, IReadOnlyCollection<string> recoveryPaths)
    {
        List<string> retained = [.. recoveryPaths];
        retained.AddRange(lr2SearchRootSnapshotOwner.CaptureForUpdate(CurrentOptionsSnapshot).RequestedRoots);
        using (rwlockPendingInstallCharts.GetReaderGuard()) { retained.AddRange(ChartPackagesPending.Concat(ChartPackagesInstalled).Select(p => p.path)); }
        var ancestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var protectedPaths = retained.Where(p => !string.IsNullOrWhiteSpace(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string retainedPath in protectedPaths)
        {
            for (string p = Path.GetDirectoryName(retainedPath); !string.IsNullOrEmpty(p) && ancestors.Add(p); p = Path.GetDirectoryName(p)) { }
        }
        List<Exception> failures = [];
        foreach (string path in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!TempDirectoryPublisher.IsManagedPath(path) || !LongPathFileSystem.EntryExists(path)) { continue; }
            string ancestor = path;
            while (ancestor != null && !protectedPaths.Contains(ancestor)) { ancestor = Path.GetDirectoryName(ancestor); }
            if (ancestor == null) { Release(path); }
        }
        if (failures.Count != 0) { throw new AggregateException(failures); }
        void Release(string path)
        {
            if (protectedPaths.Contains(path)) { return; }
            if (!ancestors.Contains(path)) { CleanupManagedInstallSources([path], "playlist_collection", (_, failure) => failures.Add(failure)); return; }
            foreach (string item in LongPathFileSystem.EnumerateFileSystemEntries(path, "*", SearchOption.TopDirectoryOnly)) { Release(item); }
        }
    }
}
