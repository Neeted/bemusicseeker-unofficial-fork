using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

/// <summary>
/// 捕捉した共通譜面を評価し、不変の保守値と書込み要求を返します。現在値とDBは変更しません。
/// </summary>
internal sealed class BmsLibraryMaintenanceService
{
    private readonly int maintenanceHealthDegree;

    private readonly int? readerDegreeOverride;

    public BmsLibraryMaintenanceService()
        : this(null)
    {
    }

    internal BmsLibraryMaintenanceService(int? maintenanceHealthDegreeOverride)
        : this(maintenanceHealthDegreeOverride, null)
    {
    }

    /// <param name="maintenanceHealthDegreeOverride">評価の並列度の上限。省略時は論理プロセッサ数から決めます。</param>
    /// <param name="readerDegreeOverride">読取りの並列度。省略時は論理プロセッサ数と対象数から決め、少数のプロセッサでは1になります。並列の読取りの検証を環境に依存させないために指定します。</param>
    internal BmsLibraryMaintenanceService(int? maintenanceHealthDegreeOverride, int? readerDegreeOverride)
    {
        maintenanceHealthDegree = maintenanceHealthDegreeOverride.HasValue
            ? Math.Max(1, maintenanceHealthDegreeOverride.Value)
            : ResolveDefaultMaintenanceHealthDegree();
        this.readerDegreeOverride = readerDegreeOverride;
    }

    internal static int ResolveDefaultMaintenanceHealthDegree()
    {
        return Math.Max(1, Environment.ProcessorCount - 1);
    }

    /// <summary>捕捉済みの保守値から資源警告を返します。表示だけでは資源を読み取りません。</summary>
    public IReadOnlyList<ChartWarning> BuildResourceHealthWarnings(ChartFile chart)
        => BuildResourceHealthWarnings(GetResourceHealthSnapshot(chart));

    /// <summary>捕捉した警告除外状態を返します。</summary>
    internal static bool AreResourceHealthWarningsIgnored(ChartFile chart)
        => chart?.ResourceHealthMaintenanceSnapshot?.FilesWarningIgnored == true || chart?.ResourceHealthWarningsIgnored == true;

    /// <summary>現在のパスとハッシュに対応する捕捉済み保守値を返します。</summary>
    internal static ResourceHealthMaintenanceSnapshot GetResourceHealthSnapshot(ChartFile chart)
    {
        ResourceHealthMaintenanceSnapshot value = chart?.ResourceHealthMaintenanceSnapshot;
        return value != null && string.Equals(value.Path, chart.Path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(value.Hash, chart.Md5, StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    /// <summary>取得済み使用資源を評価し、不変の保守値を返します。発見だけはincludeUnusedで全定義を一時評価します。配置指定時はその不変照合入力を使い、保存行と譜面の現在値を変更しません。</summary>
    internal static ResourceHealthMaintenanceSnapshot BuildResourceHealthSnapshot(
        ChartFile chart, ResourceHealthLookupContext lookupContext = null, bool includeUnused = false, ChartResourcePlacement placement = null)
    {
        if (chart == null || string.IsNullOrWhiteSpace(chart.Path)
            || (chart.Resources == null && !LongPathFileSystem.FileExists(chart.Path)))
        {
            return null;
        }
        string chartDirectory = Path.GetDirectoryName(chart.Path);
        if (string.IsNullOrWhiteSpace(chartDirectory))
        {
            return null;
        }
        var resources = ChartResourceSnapshot.Create(chart.Resources ?? throw new InvalidOperationException("Resource references have not been acquired."), includeUnused);
        ResourceHealthLookupContext.ResourceHealthSetSignature signature = BuildResourceHealthSetSignature(resources);
        int? placementAudio = placement?.CountExisting(resources.AudioReferences, ChartResourceKind.Audio);
        int? placementVisual = placement?.CountExisting(resources.VisualReferences, ChartResourceKind.Image);
        int? placementMovie = placement?.CountExisting(resources.MovieReferences, ChartResourceKind.Movie);
        ResourceHealthLookupContext.ResourceHealthCounts counts;
        if (placement != null)
        {
            counts = new ResourceHealthLookupContext.ResourceHealthCounts(
                resources.AudioReferences.Count, placementAudio ?? 0,
                resources.VisualReferences.Count, placementVisual ?? 0,
                resources.MovieReferences.Count, placementMovie ?? 0,
                IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Stagefile)), resources.GetOptionalImage(ChartResourceUsage.Stagefile) is { } stage && placement.Exists(stage) == true,
                IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Backbmp)), resources.GetOptionalImage(ChartResourceUsage.Backbmp) is { } back && placement.Exists(back) == true,
                IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Banner)), resources.GetOptionalImage(ChartResourceUsage.Banner) is { } banner && placement.Exists(banner) == true);
        }
        else if (lookupContext?.TryGetResourceHealthCounts(chartDirectory, signature, out counts) != true)
        {
            counts = ComputeResourceHealthCounts(chart, chartDirectory, resources, lookupContext);
            lookupContext?.SetResourceHealthCounts(chartDirectory, signature, counts);
        }
        Lr2ChartPathEvaluation path = chart.Kind == ChartFileKind.Bms
            ? Lr2CompatibilityEvaluator.EvaluateChartPath(chart.Path) : default;
        Lr2ResourceReferenceEvaluation resource = chart.Kind == ChartFileKind.Bms
            ? Lr2CompatibilityEvaluator.EvaluateResourceReferences(chart) : default;
        return new ResourceHealthMaintenanceSnapshot
        {
            Path = chart.Path,
            Hash = chart.Md5,
            Encoding = chart.Kind == ChartFileKind.Bmson ? "utf-8" : null,
            Origin = MaintenanceInfoOrigin.Calculated,
            WavFilesDefined = (placement != null && !placementAudio.HasValue) ? null : counts.AudioDefined + resources.UnmatchableAudioReferenceCount,
            WavFilesExisting = (placement != null && !placementAudio.HasValue) ? null : counts.AudioExisting,
            BgaFilesDefined = (placement != null && !placementVisual.HasValue) ? null : counts.VisualDefined + resources.UnmatchableVisualReferenceCount,
            BgaFilesExisting = (placement != null && !placementVisual.HasValue) ? null : counts.VisualExisting,
            MovieFilesDefined = (placement != null && !placementMovie.HasValue) ? null : counts.MovieDefined + resources.UnmatchableMovieReferenceCount,
            MovieFilesExisting = (placement != null && !placementMovie.HasValue) ? null : counts.MovieExisting,
            StagefileDefined = IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Stagefile)),
            StagefileExisting = GetOptionalImageExisting(resources.GetOptionalImage(ChartResourceUsage.Stagefile), placement, counts.StagefileExisting),
            BackbmpDefined = IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Backbmp)),
            BackbmpExisting = GetOptionalImageExisting(resources.GetOptionalImage(ChartResourceUsage.Backbmp), placement, counts.BackbmpExisting),
            BannerDefined = IsOptionalImageDefined(resources.GetOptionalImage(ChartResourceUsage.Banner)),
            BannerExisting = GetOptionalImageExisting(resources.GetOptionalImage(ChartResourceUsage.Banner), placement, counts.BannerExisting),
            FilesWarningIgnored = chart.ResourceHealthWarningsIgnored,
            Lr2WarningFlags = chart.Kind == ChartFileKind.Bms ? (int)(path.WarningFlags | resource.WarningFlags) : null,
            Lr2ResourceMaxRelativeCp932Bytes = chart.Kind == ChartFileKind.Bms ? resource.MaxRelativeCp932Bytes : null,
            Lr2ResourceHasParentTraversal = chart.Kind == ChartFileKind.Bms ? resource.HasParentTraversal : null
        };
    }

    private static ResourceHealthLookupContext.ResourceHealthCounts ComputeResourceHealthCounts(
        ChartFile chart,
        string chartDirectory,
        ChartResourceSnapshot resources,
        ResourceHealthLookupContext lookupContext)
    {
        string lookupDirectory = NormalizeLookupDirectory(chartDirectory);
        DirectoryResourceLookupCache.Entry resourceEntry = lookupContext?.GetResourceEntryOrNull(lookupDirectory);
        var counters = new ResourceHealthLookupCounters();
        int audioDefined = resources.AudioReferences.Count;
        int audioExisting = audioDefined > 0
            ? CountExistingResourceReferences(
                chartDirectory,
                lookupDirectory,
                resourceEntry,
                resources.AudioReferences,
                ChartResourceExtensions.AudioExtensions,
                ChartResourceKind.Audio,
                lookupContext,
                ref counters)
            : 0;
        int visualDefined = resources.VisualReferences.Count;
        int visualExisting = visualDefined > 0
            ? CountExistingResourceReferences(
                chartDirectory,
                lookupDirectory,
                resourceEntry,
                resources.VisualReferences,
                ChartResourceExtensions.ImageExtensions,
                ChartResourceKind.Image,
                lookupContext,
                ref counters)
            : 0;
        int movieDefined = resources.MovieReferences.Count;
        int movieExisting = movieDefined > 0
            ? CountExistingResourceReferences(
                chartDirectory,
                lookupDirectory,
                resourceEntry,
                resources.MovieReferences,
                ChartResourceExtensions.MovieExtensions,
                ChartResourceKind.Movie,
                lookupContext,
                ref counters)
            : 0;
        ChartResourceReference? stagefile = resources.GetOptionalImage(ChartResourceUsage.Stagefile);
        bool stagefileDefined = IsMatchableOptionalImage(stagefile);
        bool stagefileExisting = stagefileDefined && ExistsOptionalImageResource(
            chartDirectory,
            lookupDirectory,
            resourceEntry,
            stagefile?.LookupKey,
            lookupContext,
            ref counters);
        ChartResourceReference? backbmp = resources.GetOptionalImage(ChartResourceUsage.Backbmp);
        bool backbmpDefined = IsMatchableOptionalImage(backbmp);
        bool backbmpExisting = backbmpDefined && ExistsOptionalImageResource(
            chartDirectory,
            lookupDirectory,
            resourceEntry,
            backbmp?.LookupKey,
            lookupContext,
            ref counters);
        ChartResourceReference? banner = resources.GetOptionalImage(ChartResourceUsage.Banner);
        bool bannerDefined = IsMatchableOptionalImage(banner);
        bool bannerExisting = bannerDefined && ExistsOptionalImageResource(
            chartDirectory,
            lookupDirectory,
            resourceEntry,
            banner?.LookupKey,
            lookupContext,
            ref counters);
        counters.Flush(lookupContext);
        return new ResourceHealthLookupContext.ResourceHealthCounts(
            audioDefined,
            audioExisting,
            visualDefined,
            visualExisting,
            movieDefined,
            movieExisting,
            stagefileDefined,
            stagefileExisting,
            backbmpDefined,
            backbmpExisting,
            bannerDefined,
            bannerExisting);
    }

    private static ResourceHealthLookupContext.ResourceHealthSetSignature BuildResourceHealthSetSignature(ChartResourceSnapshot resources)
    {
        string stagefile = IsMatchableOptionalImage(resources.GetOptionalImage(ChartResourceUsage.Stagefile))
            ? resources.GetOptionalImage(ChartResourceUsage.Stagefile)?.LookupKey : null;
        string backbmp = IsMatchableOptionalImage(resources.GetOptionalImage(ChartResourceUsage.Backbmp))
            ? resources.GetOptionalImage(ChartResourceUsage.Backbmp)?.LookupKey : null;
        string banner = IsMatchableOptionalImage(resources.GetOptionalImage(ChartResourceUsage.Banner))
            ? resources.GetOptionalImage(ChartResourceUsage.Banner)?.LookupKey : null;
        return new ResourceHealthLookupContext.ResourceHealthSetSignature(
            resources?.AudioRelativePaths,
            resources?.VisualRelativePaths,
            resources?.MovieRelativePaths,
            stagefile,
            backbmp,
            banner);
    }

    /// <summary>対象外を除き、採用された任意画像一件を要求として扱います。</summary>
    private static bool IsOptionalImageDefined(ChartResourceReference? reference)
        => reference.HasValue && reference.Value.Classification != ChartResourceClassification.Excluded;

    private static bool IsMatchableOptionalImage(ChartResourceReference? reference)
        => reference.HasValue && reference.Value.Classification == ChartResourceClassification.Matchable;

    private static bool? GetOptionalImageExisting(ChartResourceReference? reference, ChartResourcePlacement placement, bool cached)
        => !IsOptionalImageDefined(reference) ? null
            : !IsMatchableOptionalImage(reference) ? false
            : placement == null ? cached : placement.Exists(reference.Value);

    internal static IReadOnlyList<ChartWarning> BuildResourceHealthWarnings(
        ResourceHealthMaintenanceSnapshot snapshot)
    {
        if (snapshot == null)
        {
            return [];
        }
        List<ChartWarning> warnings = [];
        AppendHealthWarning(warnings, snapshot.GetWavHealth(), snapshot.WavFilesDefined, snapshot.WavFilesExisting, ChartWarningKind.ResourceWavMissing);
        AppendHealthWarning(warnings, snapshot.GetBgaHealth(), snapshot.BgaFilesDefined, snapshot.BgaFilesExisting, ChartWarningKind.ResourceBgaMissing);
        AppendHealthWarning(warnings, snapshot.GetMovieHealth(), snapshot.MovieFilesDefined, snapshot.MovieFilesExisting, ChartWarningKind.ResourceMovieMissing);
        AppendFlagWarning(warnings, snapshot.GetStagefileHealth(), ChartWarningKind.ResourceStagefileMissing);
        AppendFlagWarning(warnings, snapshot.GetBackbmpHealth(), ChartWarningKind.ResourceBackbmpMissing);
        AppendFlagWarning(warnings, snapshot.GetBannerHealth(), ChartWarningKind.ResourceBannerMissing);
        return warnings;
    }

    private struct ResourceHealthLookupCounters
    {
        private long cacheHits;

        private long resourceIndexHits;

        private long audioFileExistsFallbacks;

        private long imageFileExistsFallbacks;

        private long movieFileExistsFallbacks;

        private long optionalImageFileExistsFallbacks;

        private long unknownFileExistsFallbacks;

        public void RecordCacheHit()
        {
            cacheHits++;
        }

        public void RecordResourceIndexHit()
        {
            resourceIndexHits++;
        }

        public void RecordFileExistsFallback(ResourceHealthFallbackKind kind)
        {
            switch (kind)
            {
                case ResourceHealthFallbackKind.Audio:
                    audioFileExistsFallbacks++;
                    break;
                case ResourceHealthFallbackKind.Image:
                    imageFileExistsFallbacks++;
                    break;
                case ResourceHealthFallbackKind.Movie:
                    movieFileExistsFallbacks++;
                    break;
                case ResourceHealthFallbackKind.OptionalImage:
                    optionalImageFileExistsFallbacks++;
                    break;
                default:
                    unknownFileExistsFallbacks++;
                    break;
            }
        }

        public void Flush(ResourceHealthLookupContext lookupContext)
        {
            if (lookupContext == null)
            {
                return;
            }
            lookupContext.AddCacheHits(cacheHits + resourceIndexHits);
            lookupContext.AddResourceIndexHits(resourceIndexHits);
            lookupContext.AddFileExistsFallbacks(ResourceHealthFallbackKind.Audio, audioFileExistsFallbacks);
            lookupContext.AddFileExistsFallbacks(ResourceHealthFallbackKind.Image, imageFileExistsFallbacks);
            lookupContext.AddFileExistsFallbacks(ResourceHealthFallbackKind.Movie, movieFileExistsFallbacks);
            lookupContext.AddFileExistsFallbacks(ResourceHealthFallbackKind.OptionalImage, optionalImageFileExistsFallbacks);
            lookupContext.AddFileExistsFallbacks(ResourceHealthFallbackKind.Unknown, unknownFileExistsFallbacks);
        }
    }

    private static int CountExistingResourceReferences(
        string chartDirectory,
        string lookupDirectory,
        DirectoryResourceLookupCache.Entry resourceEntry,
        IEnumerable<ChartResourceSnapshot.ResourceReference> references,
        IEnumerable<string> extensions,
        ChartResourceKind resourceKind,
        ResourceHealthLookupContext lookupContext,
        ref ResourceHealthLookupCounters counters)
    {
        int existingCount = 0;
        foreach (ChartResourceSnapshot.ResourceReference reference in references ?? [])
        {
            if (TryResolveResourceReferenceFromCache(resourceEntry, reference, resourceKind, out bool existsInCache))
            {
                counters.RecordResourceIndexHit();
                if (existsInCache)
                {
                    existingCount++;
                }
                continue;
            }

            if (lookupContext?.TryGetSharedResourceExists(
                lookupDirectory,
                resourceKind,
                reference.RelativePathHash,
                out bool sharedExistsInCache) == true)
            {
                counters.RecordCacheHit();
                if (sharedExistsInCache)
                {
                    existingCount++;
                }
                continue;
            }

            counters.RecordFileExistsFallback(GetFallbackKind(resourceKind));
            if (ChartResourceExistence.ExistsWithCompatibleExtensions(chartDirectory, reference.LookupKey, extensions))
            {
                existingCount++;
            }
        }
        return existingCount;
    }

    private static bool ExistsOptionalImageResource(
        string chartDirectory,
        string lookupDirectory,
        DirectoryResourceLookupCache.Entry resourceEntry,
        string normalizedPath,
        ResourceHealthLookupContext lookupContext,
        ref ResourceHealthLookupCounters counters)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return false;
        }
        var reference = new ChartResourceSnapshot.ResourceReference(
            normalizedPath,
            ChartResourceKeyHash.GetLookupHash(normalizedPath),
            normalizedPath.IndexOf(Path.DirectorySeparatorChar) >= 0 || normalizedPath.IndexOf(Path.AltDirectorySeparatorChar) >= 0);
        if (TryResolveResourceReferenceFromCache(resourceEntry, reference, ChartResourceKind.Image, out bool existsInCache))
        {
            counters.RecordResourceIndexHit();
            return existsInCache;
        }

        if (lookupContext?.TryGetSharedResourceExists(
            lookupDirectory,
            ChartResourceKind.Image,
            reference.RelativePathHash,
            out bool sharedExistsInCache) == true)
        {
            counters.RecordCacheHit();
            return sharedExistsInCache;
        }

        counters.RecordFileExistsFallback(ResourceHealthFallbackKind.OptionalImage);
        return ChartResourceExistence.ExistsWithCompatibleExtensions(chartDirectory, normalizedPath, ChartResourceExtensions.ImageExtensions);
    }

    private static string NormalizeLookupDirectory(string chartDirectory)
    {
        // 正規化済みnative索引のdrive rootをC:へ落とさず、既存UNCの末尾なしキーも維持する。
        string directory = chartDirectory ?? string.Empty;
        return directory.StartsWith(@"\\", StringComparison.Ordinal)
            ? directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : LongPathFileSystem.TrimTrailingDirectorySeparators(directory);
    }

    private static bool TryResolveResourceReferenceFromCache(
        DirectoryResourceLookupCache.Entry resourceEntry,
        ChartResourceSnapshot.ResourceReference reference,
        ChartResourceKind resourceKind,
        out bool existsInCache)
    {
        existsInCache = false;
        if (resourceEntry == null || reference.RelativePathHash == 0u)
        {
            return false;
        }
        existsInCache = resourceKind switch
        {
            ChartResourceKind.Audio => resourceEntry.ContainsAudioRelativePathHash(reference.RelativePathHash),
            ChartResourceKind.Image => resourceEntry.ContainsImageRelativePathHash(reference.RelativePathHash),
            ChartResourceKind.Movie => resourceEntry.ContainsMovieRelativePathHash(reference.RelativePathHash),
            _ => false
        };
        return true;
    }

    private static ResourceHealthFallbackKind GetFallbackKind(ChartResourceKind resourceKind)
    {
        return resourceKind switch
        {
            ChartResourceKind.Audio => ResourceHealthFallbackKind.Audio,
            ChartResourceKind.Image => ResourceHealthFallbackKind.Image,
            ChartResourceKind.Movie => ResourceHealthFallbackKind.Movie,
            _ => ResourceHealthFallbackKind.Unknown
        };
    }

    /// <summary>文字化けの推定状態と修正済み状態に該当する共通譜面を返します。</summary>
    public List<ChartFile> GetGarbledFiles(IEnumerable<ChartFile> charts, bool isInFixedList)
        => [.. (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms)
            .Where(chart => GetResourceHealthSnapshot(chart) is { } info
                && !string.IsNullOrWhiteSpace(info.Encoding) && info.Encoding != "shift_jis" && info.Encoding != "shift_jis?"
                && info.EncodingFixed == isInFixedList)];

    /// <summary>詳細のノート数がゼロの共通譜面を返します。</summary>
    public List<ChartFile> GetZeroNoteCharts(IEnumerable<ChartFile> charts, Func<ChartFile, ChartDetails> resolver = null)
        => [.. (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms && ResolveChartInfo(chart, resolver)?.notes == 0)];

    /// <summary>資源警告除外を変更した不変値を返します。未計算の件数を補完しません。</summary>
    public List<ChartFile> SetChartResourceWarningsIgnored(IEnumerable<ChartFile> charts, bool unset)
    {
        var changes = new List<ChartFile>();
        foreach (ChartFile chart in (charts ?? []).Where(chart => chart != null))
        {
            ResourceHealthMaintenanceSnapshot info = GetResourceHealthSnapshot(chart);
            if (chart.Kind == ChartFileKind.Bmson && info?.IsInformationChecked != true && chart.Resources != null)
            {
                ResourceHealthMaintenanceSnapshot computed = BuildResourceHealthSnapshot(chart);
                info = computed == null ? info : computed with { FilesWarningIgnored = info?.FilesWarningIgnored == true };
            }
            info ??= new ResourceHealthMaintenanceSnapshot
            {
                Path = chart.Path,
                Hash = chart.Md5,
                Encoding = chart.Kind == ChartFileKind.Bmson ? "utf-8" : chart.EncodingName,
                Origin = MaintenanceInfoOrigin.Placeholder
            };
            if (info.FilesWarningIgnored == unset)
            {
                changes.Add(ChartFileProjection.WithMaintenance(chart, info with { FilesWarningIgnored = !unset }));
            }
        }
        return changes;
    }

    /// <summary>文字コード再解釈で復号した生メタデータと合成表示の8文字列を比較し、DB保存と表示更新の必要性を判断します。</summary>
    /// <remarks>保守・警告を含む現在値全体の同値判定や、カタログ版の進行条件には使いません。</remarks>
    internal static bool HasSameDecodedMetadataText(ChartFile left, ChartFile right)
        => left.RawTitle == right.RawTitle && left.RawSubtitle == right.RawSubtitle && left.RawArtist == right.RawArtist
            && left.Subartist == right.Subartist && left.Genre == right.Genre
            && left.Title == right.Title && left.Subtitle == right.Subtitle && left.Artist == right.Artist;

    /// <summary>ゼロノート警告の再検査結果と変更した共通値を返します。</summary>
    public ZeroNoteRecheckResult RecheckZeroNoteWarnings(IEnumerable<ChartFile> charts,
        Action<Exception, string> logWarn = null, Func<ChartFile, ChartDetails> chartInfoResolver = null)
    {
        var result = new ZeroNoteRecheckResult();
        foreach (ChartFile chart in (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms))
        {
            bool hadMismatch = chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch);
            bool mismatch = false;
            if (ResolveChartInfo(chart, chartInfoResolver)?.notes == 0 && !string.IsNullOrWhiteSpace(chart.Path))
            {
                result.Total++;
                try { mismatch = !BmsChartFileParser.IsZeroNote(chart.Path); }
                catch (Exception exception) when (IsMaintenanceRecoverable(exception))
                {
                    result.SkippedCount++;
                    logWarn?.Invoke(exception, "zero_note_recheck skipped: path=" + chart.Path);
                }
            }
            if (mismatch)
            {
                result.MismatchCount++;
            }

            if (hadMismatch == mismatch)
            {
                continue;
            }

            if (!mismatch)
            {
                result.ClearedCount++;
            }

            var nextWarnings = chart.Warnings.Where(warning => warning.Kind != ChartWarningKind.ZeroNoteMismatch).ToList();
            if (mismatch)
            {
                nextWarnings.Add(ChartWarning.Create(ChartWarningKind.ZeroNoteMismatch));
            }

            result.ChangedCharts.Add(chart with { Warnings = nextWarnings });
            result.ChangedCount++;
        }
        return result;
    }

    private static ChartDetails ResolveChartInfo(ChartFile chart, Func<ChartFile, ChartDetails> resolver)
        => chart == null ? null : resolver == null ? chart.ChartInfo : resolver(chart);

    /// <summary>未検出または再検査対象のモードを同じ捕捉入力から返します。</summary>
    public List<ChartFile> DetectModeChanges(IEnumerable<ChartFile> charts, bool forceUpdate)
        => [.. (charts ?? []).Where(chart => chart?.Kind == ChartFileKind.Bms && (forceUpdate || !chart.Mode.HasValue)
                && LongPathFileSystem.FileExists(chart.Path))
            .Select(chart => chart with { Mode = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart.Path)).Mode })];

    private static void ApplyDurableWrite(Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> write, CatalogMaintenanceWriteRequest request)
    {
        if (request.HasChanges && write(request)?.Applied != true)
        {
            throw new InvalidOperationException("Maintenance changes were not persisted.");
        }
    }

    /// <summary>評価を完了してから一つの不変要求を確定します。読取りに失敗した対象は窓口へ触れずに <see cref="MaintenanceWorkflowResult.ReadFailures"/> へ集め、評価対象から外して続行します。<paramref name="kind"/> が <see cref="MaintenanceEvaluationKind.ResourceScan"/> なら、全対象を読み直して健康度だけを再計算し、保存済みの文字コード・修正済み状態・文字メタデータ・無視指定を保持します。文字コードが未判定の所持BMSだけは初回の解析と同じ自動判定で補完します。保守値が同じなら保存しません。<see cref="MaintenanceEvaluationKind.EncodingRedetection"/> は保存済みの指定を捨てて自動判定で決め直し、<see cref="MaintenanceEvaluationKind.EncodingAssignment"/> は <paramref name="assignedEncoding"/> の名前で読み直して修正済みにします。
    /// 明示した選択保留は、文字コード再判定と指定・マークでは新しい文字コードで、それ以外の区分では現在の文字コードを維持して評価し、成功評価を保存差分と独立して返します。選択保留はどの区分でも現在の項目だけを比較元とし、songと保守行をDBへ保存しません。取消時も評価済み対象を従来どおり確定します。</summary>
    /// <param name="resourceScanPaths">対象のうち、<paramref name="kind"/> に関わらずリソーススキャンで評価する譜面の経路です。導入で追加した譜面を新規解析にしたまま、同じ操作で再評価する導入先の既存譜面を同じ保存へ含めるために使います。省略時は全対象を <paramref name="kind"/> で評価します。</param>
    /// <param name="assignedEncoding"><paramref name="kind"/> が <see cref="MaintenanceEvaluationKind.EncodingAssignment"/> のときに指定する文字コード名です。空ならマーク（保存済みの名前から次の名前を決める）で、名前が決まらない対象は読取りの前に対象から外します。BMSONは対象にしません。</param>
    public MaintenanceWorkflowResult UpdateMaintenanceInfo(IEnumerable<ChartFile> charts, MaintenanceEvaluationKind kind,
        Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> durableWrite,
        ResourceHealthLookupContext resourceLookupContext = null, Action<string> progressLogger = null,
        Action<MaintenanceWorkflowProgress> progressReporter = null, CancellationToken cancellationToken = default,
        Action durableCommitCompleted = null, Action<Action> postCommitEffectsSink = null,
        IReadOnlySet<string> selectedPendingPaths = null, MaintenanceReadFailureCollector readFailures = null,
        IReadOnlySet<string> resourceScanPaths = null, string assignedEncoding = null)
    {
        if (durableWrite == null)
        {
            return new MaintenanceWorkflowResult();
        }

        var pending = new MaintenanceWriteAccumulator();
        MaintenanceWorkflowProgress terminalProgress = null;
        MaintenanceWorkflowResult result = UpdateMaintenanceInfoSnapshotPipeline(charts, kind, pending.Capture,
            resourceLookupContext, progressLogger, progress =>
            {
                if (progress?.IsCompleted == true || progress?.IsCanceled == true)
                {
                    terminalProgress = progress;
                }
                else
                {
                    progressReporter?.Invoke(progress);
                }
            }, cancellationToken, selectedPendingPaths, readFailures, resourceScanPaths, assignedEncoding);
        ApplyDurableWrite(durableWrite, pending.CreateRequest(result.ChangedCharts));
        durableCommitCompleted?.Invoke();
        Action effects = () => { if (terminalProgress != null) { progressReporter?.Invoke(terminalProgress); } };
        if (postCommitEffectsSink == null)
        {
            effects();
        }
        else
        {
            postCommitEffectsSink(effects);
        }

        return result;
    }

    private sealed class MaintenanceWriteAccumulator
    {
        private readonly List<ResourceHealthMaintenanceSnapshot> maintenanceInfos = [];
        private readonly List<SongMetadataUpdate> songMetadataUpdates = [];
        internal CatalogMaintenanceWriteReceipt Capture(CatalogMaintenanceWriteRequest request)
        {
            maintenanceInfos.AddRange(request.MaintenanceInfos);
            songMetadataUpdates.AddRange(request.SongMetadataUpdates);
            return new CatalogMaintenanceWriteReceipt(true, request.MaintenanceInfos.Count,
                request.SongMetadataUpdates.Count, 0, 0);
        }
        /// <summary>評価結果の現在値を一つの保存要求へ添えます。現在値だけの場合はDB書込みを要求しません。</summary>
        internal CatalogMaintenanceWriteRequest CreateRequest(IEnumerable<ChartFile> currentValues) => new(maintenanceInfos, songMetadataUpdates, currentValues: currentValues);
    }

    private MaintenanceWorkflowResult UpdateMaintenanceInfoSnapshotPipeline(
        IEnumerable<ChartFile> charts,
        MaintenanceEvaluationKind kind,
        Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> durableWrite,
        ResourceHealthLookupContext resourceLookupContext = null,
        Action<string> progressLogger = null,
        Action<MaintenanceWorkflowProgress> progressReporter = null,
        CancellationToken cancellationToken = default,
        IReadOnlySet<string> selectedPendingPaths = null,
        MaintenanceReadFailureCollector readFailures = null,
        IReadOnlySet<string> resourceScanPaths = null,
        string assignedEncoding = null)
    {
        var result = new MaintenanceWorkflowResult();
        if (readFailures != null)
        {
            result.ReadFailures = readFailures;
        }
        if (charts == null || durableWrite == null)
        {
            return result;
        }

        var stopwatch = Stopwatch.StartNew();
        List<MaintenanceWorkflowTarget> targets = CreateSnapshotPipelineTargets(charts, kind, selectedPendingPaths, resourceScanPaths, assignedEncoding);
        result.CheckedFileCount = targets.Count;
        result.BmsResourceTargetCount = targets.Count(target => target.Kind == ChartFileKind.Bms && (target.EvaluationKind != MaintenanceEvaluationKind.MissingInformation || GetResourceHealthSnapshot(target.Chart)?.IsInformationChecked != true || string.IsNullOrWhiteSpace(target.Chart.EncodingName)));
        result.BmsonResourceTargetCount = targets.Count(target => target.Kind == ChartFileKind.Bmson);
        result.HealthTargetCount = result.BmsResourceTargetCount + result.BmsonResourceTargetCount;
        result.HealthDegree = maintenanceHealthDegree;
        result.ReaderDegree = readerDegreeOverride.HasValue
            ? Math.Max(1, Math.Min(readerDegreeOverride.Value, targets.Count))
            : ChartFileReadPipelinePolicy.ResolveReaderDegree(Environment.ProcessorCount, targets.Count);
        result.ForceTargetCount = targets.Count(target => target.EvaluationKind != MaintenanceEvaluationKind.MissingInformation);
        result.MissingInfoTargetCount = targets.Count(target => target.Chart.ResourceHealthMaintenanceSnapshot?.IsInformationChecked != true);
        result.MissingEncodingTargetCount = targets.Count(target => target.Kind == ChartFileKind.Bms && string.IsNullOrWhiteSpace(target.Chart.EncodingName));
        resourceLookupContext ??= new ResourceHealthLookupContext(null);
        const int chunkSize = 1000;
        int readQueueCapacity = ChartFileReadPipelinePolicy.ResolveReadQueueCapacity(maintenanceHealthDegree, result.ReaderDegree);
        int computedQueueCapacity = chunkSize * 2;
        result.ReadQueueCapacity = readQueueCapacity;
        result.ComputedQueueCapacity = computedQueueCapacity;
        progressLogger?.Invoke("maintenance_target_summary total=" + targets.Count
            + " sourceCount=" + targets.Count
            + " force=" + result.ForceTargetCount
            + " missingInfo=0"
            + " missingEncoding=0"
            + " bmsonMissingFreshRefs=" + targets.Count(target => target.Kind == ChartFileKind.Bmson && target.Chart.Resources == null)
            + " healthDegree=" + maintenanceHealthDegree
            + " readerDegree=" + result.ReaderDegree
            + " readQueueCapacity=" + readQueueCapacity
            + " computedQueueCapacity=" + computedQueueCapacity);
        if (targets.Count == 0)
        {
            stopwatch.Stop();
            ApplyLookupCounters(result, resourceLookupContext);
            result.TotalMs = stopwatch.ElapsedMilliseconds;
            progressLogger?.Invoke("maintenance_update no_targets sourceCount=0 healthDegree=" + maintenanceHealthDegree + " elapsedMs=" + result.TotalMs);
            progressReporter?.Invoke(new MaintenanceWorkflowProgress
            {
                TotalCount = 0,
                ProcessedCount = 0,
                IsCompleted = true
            });
            return result;
        }

        progressReporter?.Invoke(new MaintenanceWorkflowProgress
        {
            TotalCount = targets.Count,
            ProcessedCount = 0,
            CurrentPath = targets[0].Path
        });

        using var readQueue = new BlockingCollection<MaintenanceWorkflowCandidate>(readQueueCapacity);
        using var computedQueue = new BlockingCollection<MaintenanceWorkflowComputedItem>(computedQueueCapacity);
        long readTicks = 0L;
        long digestTicks = 0L;
        long computeTicks = 0L;
        long healthTicks = 0L;
        long encodingTicks = 0L;
        long bmsonRefreshTicks = 0L;
        long commitTicks = 0L;
        int chunkIndex = 0;
        int processedCount = 0;
        int evaluatedCount = 0;
        int writerFailed = 0;
        Exception writerFailure = null;

        void FlushChunk(List<MaintenanceWorkflowComputedItem> chunk)
        {
            if (chunk.Count == 0)
            {
                return;
            }

            int currentChunkIndex = ++chunkIndex;
            var chunkStopwatch = Stopwatch.StartNew();
            int bmsCount = 0;
            int bmsonCount = 0;
            int unchangedInChunk = 0;
            int bmsonReparsedInChunk = 0;
            int bmsonReparseFailedInChunk = 0;
            int bmsonResourceReferencesReusedInChunk = 0;
            var changedMaintenanceInfos = new List<ResourceHealthMaintenanceSnapshot>();
            var reloadedFiles = new List<ChartFile>();
            var currentValues = new List<ChartFile>();
            long chunkReadTicks = 0L;
            long chunkDigestTicks = 0L;
            long chunkComputeTicks = 0L;
            long chunkHealthTicks = 0L;
            long chunkEncodingTicks = 0L;
            long chunkBmsonRefreshTicks = 0L;
            long chunkCacheHitCount = 0L;
            long chunkResourceIndexHitCount = 0L;
            long chunkFileExistsFallbackCount = 0L;

            foreach (MaintenanceWorkflowComputedItem item in chunk)
            {
                if (item.Target.Kind == ChartFileKind.Bms)
                {
                    bmsCount++;
                }
                else
                {
                    bmsonCount++;
                }
                chunkReadTicks += item.ReadElapsedTicks;
                chunkDigestTicks += item.DigestElapsedTicks;
                chunkComputeTicks += item.ComputeElapsedTicks;
                MaintenanceEvaluationResult itemResult = item.Result;
                if (itemResult == null)
                {
                    continue;
                }
                chunkHealthTicks += itemResult.HealthElapsedTicks;
                chunkEncodingTicks += itemResult.EncodingElapsedTicks;
                chunkBmsonRefreshTicks += itemResult.BmsonRefreshElapsedTicks;
                chunkCacheHitCount += itemResult.CacheHitCount;
                chunkResourceIndexHitCount += itemResult.ResourceIndexHitCount;
                chunkFileExistsFallbackCount += itemResult.FileExistsFallbackCount;
                if (!item.Target.IsSelectedPending && itemResult.MaintenanceInfoChanged
                    && (itemResult.MaintenanceInfo?.IsInformationChecked == true || itemResult.PersistsUncheckedMaintenanceInfo))
                {
                    changedMaintenanceInfos.Add(itemResult.MaintenanceInfo);
                }
                else if (itemResult.MaintenanceInfo?.IsInformationChecked == true)
                {
                    unchangedInChunk++;
                }
                if (item.Target.IsSelectedPending && itemResult.CurrentChart != null)
                {
                    result.EvaluatedPendingCharts.Add(itemResult.CurrentChart);
                }
                if (!item.Target.IsSelectedPending && itemResult.ReloadedBmsChart != null)
                {
                    reloadedFiles.Add(itemResult.ReloadedBmsChart);
                }
                // 保存値とは別に警告の現在値(種類と事実)も比較し、同じ表示の再評価では更新を増やしません。
                if (itemResult.CurrentChart != null && (itemResult.MaintenanceInfoChanged || itemResult.ReloadedBmsChart != null
                    || !itemResult.CurrentChart.Warnings.SequenceEqual(item.Target.Chart.Warnings)))
                {
                    currentValues.Add(itemResult.CurrentChart);
                }

                switch (itemResult.BmsonRefreshResult)
                {
                    case BmsonResourceRefreshResult.Success:
                        bmsonReparsedInChunk++;
                        break;
                    case BmsonResourceRefreshResult.Failed:
                        bmsonReparseFailedInChunk++;
                        break;
                    case BmsonResourceRefreshResult.Reused:
                        bmsonResourceReferencesReusedInChunk++;
                        break;
                }
            }

            var commitStopwatch = Stopwatch.StartNew();
            if (changedMaintenanceInfos.Count > 0 || reloadedFiles.Count > 0)
            {
                ApplyDurableWrite(durableWrite, new CatalogMaintenanceWriteRequest(changedMaintenanceInfos, reloadedFiles.Select(SongMetadataUpdate.FromChart), currentValues: currentValues));
                result.MaintenanceInfoUpsertCount += changedMaintenanceInfos.Count;
                result.ReloadedSongCount += reloadedFiles.Count;
                result.SongMetadataUpdateCount += reloadedFiles.Count;
            }
            result.ChangedCharts.AddRange(currentValues);
            result.HasUpdates |= currentValues.Count > 0 || changedMaintenanceInfos.Count > 0 || reloadedFiles.Count > 0;
            commitStopwatch.Stop();

            readTicks += chunkReadTicks;
            digestTicks += chunkDigestTicks;
            computeTicks += chunkComputeTicks;
            healthTicks += chunkHealthTicks;
            encodingTicks += chunkEncodingTicks;
            bmsonRefreshTicks += chunkBmsonRefreshTicks;
            commitTicks += commitStopwatch.ElapsedTicks;
            result.MaintenanceInfoUnchangedCount += unchangedInChunk;
            result.BmsonReparsedCount += bmsonReparsedInChunk;
            result.BmsonReparseFailedCount += bmsonReparseFailedInChunk;
            result.BmsonResourceReferenceReusedCount += bmsonResourceReferencesReusedInChunk;
            processedCount += chunk.Count;
            chunkStopwatch.Stop();

            string currentPath = chunk[chunk.Count - 1].Target.Path ?? string.Empty;
            progressLogger?.Invoke("maintenance_rescan_chunk chunk=" + currentChunkIndex
                + " targetCount=" + chunk.Count
                + " total=" + targets.Count
                + " bmsCount=" + bmsCount
                + " bmsonCount=" + bmsonCount
                + " maintenanceUpserted=" + changedMaintenanceInfos.Count
                + " maintenanceUnchanged=" + unchangedInChunk
                + " songReloaded=" + reloadedFiles.Count
                + " bmsonReparsed=" + bmsonReparsedInChunk
                + " bmsonReparseFailed=" + bmsonReparseFailedInChunk
                + " bmsonResourceRefsReused=" + bmsonResourceReferencesReusedInChunk
                + " readMs=" + TicksToMilliseconds(chunkReadTicks)
                + " digestMs=" + TicksToMilliseconds(chunkDigestTicks)
                + " computeMs=" + TicksToMilliseconds(chunkComputeTicks)
                + " healthMs=" + TicksToMilliseconds(chunkHealthTicks)
                + " encodingMs=" + TicksToMilliseconds(chunkEncodingTicks)
                + " bmsonRefreshMs=" + TicksToMilliseconds(chunkBmsonRefreshTicks)
                + " cacheHit=" + chunkCacheHitCount
                + " resourceIndexHit=" + chunkResourceIndexHitCount
                + " fileExistsFallback=" + chunkFileExistsFallbackCount
                + " commitMs=" + commitStopwatch.ElapsedMilliseconds
                + " elapsedMs=" + chunkStopwatch.ElapsedMilliseconds);
            progressReporter?.Invoke(new MaintenanceWorkflowProgress
            {
                TotalCount = targets.Count,
                ProcessedCount = Volatile.Read(ref evaluatedCount),
                EvaluatedCount = Volatile.Read(ref evaluatedCount),
                CompletedCount = processedCount,
                CurrentPath = currentPath,
                IsCanceled = result.Canceled
            });
        }

        int nextReadIndex = -1;
        Task[] readerTasks = [.. Enumerable.Range(0, result.ReaderDegree)
            .Select(_ => BlockingPipelineStage.Start(delegate
            {
                try
                {
                    while (Volatile.Read(ref writerFailed) == 0)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            result.Canceled = true;
                            break;
                        }

                        int targetIndex = Interlocked.Increment(ref nextReadIndex);
                        if (targetIndex >= targets.Count)
                        {
                            break;
                        }

                        readQueue.Add(ReadMaintenanceWorkflowCandidate(targets[targetIndex], targetIndex, result.ReadFailures), cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Canceled = true;
                }
            }))];
        Task readerCompletionTask = Task.WhenAll(readerTasks).ContinueWith(_ => readQueue.CompleteAdding());

        Task[] evaluatorTasks = [.. Enumerable.Range(0, Math.Min(maintenanceHealthDegree, targets.Count))
            .Select(_ => BlockingPipelineStage.Start(delegate
            {
                foreach (MaintenanceWorkflowCandidate candidate in readQueue.GetConsumingEnumerable())
                {
                    long digestElapsedTicks = 0L;
                    long computeStart = Stopwatch.GetTimestamp();
                    MaintenanceEvaluationResult itemResult = null;
                    ChartFileSnapshot snapshot = null;
                    if (candidate.FileMissing)
                    {
                        // 文字コードの指定・マークで譜面ファイルが存在しない対象は、読込み失敗にせず名前と修正済みだけを評価します。
                        itemResult = EvaluateEncodingAssignment(candidate.Target.Chart, null, candidate.Target.AssignedEncoding, candidate.Target.IsSelectedPending);
                    }
                    else if (candidate.Buffer != null)
                    {
                        long digestStart = Stopwatch.GetTimestamp();
                        snapshot = ChartFileContentReader.CreateSnapshot(candidate.Buffer);
                        digestElapsedTicks = Stopwatch.GetTimestamp() - digestStart;
                        ResourceHealthLookupContext itemLookupContext = resourceLookupContext.CreateCounterScope();
                        itemResult = EvaluateMaintenanceTarget(candidate.Target, snapshot, itemLookupContext);
                        resourceLookupContext.AddCounters(itemLookupContext);
                    }
                    long computeElapsedTicks = candidate.Buffer == null
                        ? 0L
                        : Stopwatch.GetTimestamp() - computeStart;
                    if (Volatile.Read(ref writerFailed) != 0)
                    {
                        break;
                    }
                    try
                    {
                        int evaluated = Interlocked.Increment(ref evaluatedCount);
                        progressReporter?.Invoke(new MaintenanceWorkflowProgress
                        {
                            TotalCount = targets.Count,
                            ProcessedCount = evaluated,
                            EvaluatedCount = evaluated,
                            CompletedCount = Volatile.Read(ref processedCount),
                            CurrentPath = candidate.Target.Path ?? string.Empty,
                            IsCanceled = result.Canceled
                        });
                        computedQueue.Add(new MaintenanceWorkflowComputedItem(candidate.Target, itemResult, candidate.ReadElapsedTicks, digestElapsedTicks, computeElapsedTicks));
                    }
                    catch (InvalidOperationException) when (Volatile.Read(ref writerFailed) != 0)
                    {
                        break;
                    }
                }
            }))];
        Task evaluatorCompletionTask = Task.WhenAll(evaluatorTasks).ContinueWith(_ => computedQueue.CompleteAdding());

        Task writerTask = BlockingPipelineStage.Start(delegate
        {
            var chunk = new List<MaintenanceWorkflowComputedItem>(chunkSize);
            try
            {
                foreach (MaintenanceWorkflowComputedItem item in computedQueue.GetConsumingEnumerable())
                {
                    chunk.Add(item);
                    if (chunk.Count >= chunkSize)
                    {
                        FlushChunk(chunk);
                        chunk = new List<MaintenanceWorkflowComputedItem>(chunkSize);
                    }
                }
                FlushChunk(chunk);
            }
            catch (Exception ex)
            {
                writerFailure = ex;
                Volatile.Write(ref writerFailed, 1);
                try
                {
                    computedQueue.CompleteAdding();
                }
                catch (InvalidOperationException)
                {
                }
                progressLogger?.Invoke("maintenance_rescan_chunk_failed chunk=" + (chunkIndex + 1)
                    + " targetCount=" + chunk.Count
                    + " processed=" + processedCount
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds
                    + " message=" + SanitizeLogValue(ex.Message));
                throw;
            }
        });

        Exception pipelineException = null;
        try
        {
            Task.WaitAll(readerTasks);
            readerCompletionTask.Wait();
        }
        catch (AggregateException ex)
        {
            pipelineException = ex.Flatten().InnerExceptions.FirstOrDefault() ?? ex;
        }
        // 読取りの終了後に、まとめて残っている読込み失敗を一つのログ項目として残します。
        result.ReadFailures.FlushLog();
        try
        {
            Task.WaitAll(evaluatorTasks);
        }
        catch (AggregateException ex)
        {
            pipelineException ??= ex.Flatten().InnerExceptions.FirstOrDefault() ?? ex;
        }
        try
        {
            evaluatorCompletionTask.Wait();
            writerTask.Wait();
        }
        catch (AggregateException ex)
        {
            pipelineException ??= ex.Flatten().InnerExceptions.FirstOrDefault() ?? ex;
        }
        if (pipelineException != null)
        {
            throw writerFailure ?? pipelineException;
        }

        stopwatch.Stop();
        result.ReadMs = TicksToMilliseconds(readTicks);
        result.DigestMs = TicksToMilliseconds(digestTicks);
        result.ComputeMs = TicksToMilliseconds(computeTicks);
        result.CommitMs = TicksToMilliseconds(commitTicks);
        result.HealthMs = TicksToMilliseconds(healthTicks);
        result.EncodingMs = TicksToMilliseconds(encodingTicks);
        result.BmsonRefreshMs = TicksToMilliseconds(bmsonRefreshTicks);
        ApplyLookupCounters(result, resourceLookupContext);
        result.TotalMs = stopwatch.ElapsedMilliseconds;
        progressReporter?.Invoke(new MaintenanceWorkflowProgress
        {
            TotalCount = targets.Count,
            ProcessedCount = Math.Max(Volatile.Read(ref evaluatedCount), processedCount),
            EvaluatedCount = Volatile.Read(ref evaluatedCount),
            CompletedCount = processedCount,
            CurrentPath = string.Empty,
            IsCompleted = !result.Canceled,
            IsCanceled = result.Canceled
        });
        return result;
    }

    /// <summary>対象ごとの評価区分を決めます。<paramref name="resourceScanPaths"/> に含まれる経路の譜面だけを、<paramref name="kind"/> に関わらずリソーススキャンにします。文字コード操作の区分ではBMSだけを対象にし、マークで次の文字コード名が決まらない譜面は対象から外します。</summary>
    private static List<MaintenanceWorkflowTarget> CreateSnapshotPipelineTargets(IEnumerable<ChartFile> charts, MaintenanceEvaluationKind kind,
        IReadOnlySet<string> selectedPendingPaths, IReadOnlySet<string> resourceScanPaths = null, string assignedEncoding = null)
        => [.. (charts ?? []).Where(chart => chart != null && !string.IsNullOrWhiteSpace(chart.Path))
            .Select(chart =>
            {
                bool isSelectedPending = chart.Token == null && selectedPendingPaths?.Contains(chart.Path) == true;
                MaintenanceEvaluationKind evaluationKind = chart.Token != null && resourceScanPaths?.Contains(chart.Path) == true
                    ? MaintenanceEvaluationKind.ResourceScan : kind;
                string nextEncoding = evaluationKind == MaintenanceEvaluationKind.EncodingAssignment && chart.Kind == ChartFileKind.Bms
                    ? ResolveAssignedEncoding(chart, assignedEncoding) : null;
                return new MaintenanceWorkflowTarget(chart, isSelectedPending, evaluationKind, nextEncoding);
            })
            .Where(target => target.EvaluationKind switch
            {
                MaintenanceEvaluationKind.EncodingAssignment => target.Kind == ChartFileKind.Bms && !string.IsNullOrWhiteSpace(target.AssignedEncoding),
                MaintenanceEvaluationKind.EncodingRedetection => target.Kind == ChartFileKind.Bms,
                MaintenanceEvaluationKind.MissingInformation => GetResourceHealthSnapshot(target.Chart)?.IsInformationChecked != true
                    || (target.Kind == ChartFileKind.Bms && string.IsNullOrWhiteSpace(target.Chart.EncodingName)),
                _ => true
            })];

    /// <summary>指定した文字コード名、またはマークでの次の文字コード名を返します。末尾 ? の推定名と unknown は shift_jis にし、shift_jis? と確定名は保持します。決まらなければ空です。</summary>
    private static string ResolveAssignedEncoding(ChartFile chart, string encoding)
    {
        if (!string.IsNullOrWhiteSpace(encoding))
        {
            return encoding;
        }
        string stored = GetResourceHealthSnapshot(chart)?.Encoding;
        return (stored?.EndsWith("?", StringComparison.Ordinal) == true && stored != "shift_jis?") || stored == "unknown" ? "shift_jis" : stored;
    }

    /// <summary>対象を読み取ります。回復可能な読込み失敗は窓口へ出さず、並列の読取りから安全に収集先へ集めます。</summary>
    private static MaintenanceWorkflowCandidate ReadMaintenanceWorkflowCandidate(
        MaintenanceWorkflowTarget target,
        int targetIndex,
        MaintenanceReadFailureCollector readFailures)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (target.EvaluationKind == MaintenanceEvaluationKind.EncodingAssignment && !LongPathFileSystem.FileExists(target.Path))
            {
                stopwatch.Stop();
                return new MaintenanceWorkflowCandidate(target, null, null, stopwatch.ElapsedTicks) { FileMissing = true };
            }
            ChartFileReadBuffer buffer = ChartFileContentReader.ReadBuffer(target.Path);
            stopwatch.Stop();
            return new MaintenanceWorkflowCandidate(target, buffer, null, stopwatch.ElapsedTicks);
        }
        catch (Exception ex) when (IsMaintenanceRecoverable(ex))
        {
            stopwatch.Stop();
            readFailures.Add(targetIndex, target.Path, ex);
            return new MaintenanceWorkflowCandidate(target, null, ex, stopwatch.ElapsedTicks);
        }
    }

    private static MaintenanceEvaluationResult EvaluateMaintenanceTarget(MaintenanceWorkflowTarget target,
        ChartFileSnapshot snapshot, ResourceHealthLookupContext lookupContext)
        => target.EvaluationKind == MaintenanceEvaluationKind.EncodingAssignment
            ? EvaluateEncodingAssignment(target.Chart, snapshot, target.AssignedEncoding, target.IsSelectedPending)
            : EvaluateMaintenance(target.Chart, snapshot, lookupContext, target.EvaluationKind, selectedPending: target.IsSelectedPending);

    /// <summary>基本解析で捕捉した同じ入力と共通値を使って、導入・走査用の短命な保守結果を返します。</summary>
    internal static MaintenanceEvaluationResult EvaluateMaintenanceForInline(ChartFile chart, ChartFileSnapshot snapshot,
        ResourceHealthLookupContext lookupContext, MaintenanceEvaluationKind kind = MaintenanceEvaluationKind.MissingInformation,
        BmsEncodingDetectionResult detectedEncoding = null)
        => EvaluateMaintenance(chart, snapshot, lookupContext ?? new ResourceHealthLookupContext(null), kind, detectedEncoding, reuseCapturedResources: true);

    /// <summary>区分ごとに保存済みの保守値を引き継ぎます。未取得の補完は未計算または未判定の譜面だけを評価します。リソーススキャンは資源参照と健康度を取り直しますが、保存済みの文字コード名・確定の有無と無視指定を保ちます。新規解析は文字コードから判定し直し、無視指定を引き継ぎません。
    /// 文字コード再判定は、保存済みの指定と修正済み状態を捨てて初回の解析と同じ自動判定で決め直し、無視指定を保ちます。選択した保留も判定し直し、読み直した資源参照を結果に残します。ただし選択した保留の修正済み状態は、導入候補の発見と同じく自動判定では立てません。
    /// 選択した保留は、文字コード再判定を除き、保存済み文字コードの有無にかかわらず判定しません。文字コードの指定・マークはこの関数ではなく <see cref="EvaluateEncodingAssignment"/> で評価します。</summary>
    private static MaintenanceEvaluationResult EvaluateMaintenance(ChartFile chart, ChartFileSnapshot snapshot,
        ResourceHealthLookupContext lookup, MaintenanceEvaluationKind kind, BmsEncodingDetectionResult detectedEncoding = null,
        bool reuseCapturedResources = false, bool selectedPending = false)
    {
        var result = new MaintenanceEvaluationResult();
        ResourceHealthMaintenanceSnapshot before = GetResourceHealthSnapshot(chart);
        bool reread = kind != MaintenanceEvaluationKind.MissingInformation;
        bool redetect = kind == MaintenanceEvaluationKind.EncodingRedetection;
        bool needsEncoding = chart.Kind == ChartFileKind.Bms
            && (redetect || (!selectedPending && (kind == MaintenanceEvaluationKind.NewAnalysis || string.IsNullOrWhiteSpace(before?.Encoding))));
        bool needsHealth = reread || before?.IsInformationChecked != true || needsEncoding;
        ChartFile parsed = chart;
        string adoptedEncoding = before?.Encoding ?? (selectedPending ? chart.EncodingName : null);
        bool encodingFixed = !redetect && before?.EncodingFixed == true;
        long refreshStart = Stopwatch.GetTimestamp();
        if (chart.Kind == ChartFileKind.Bms && (needsHealth || needsEncoding))
        {
            long encodingStart = Stopwatch.GetTimestamp();
            string fixedEncoding = redetect ? null : BmsChartFileParser.GetConcreteFixedEncoding(chart);
            bool parseInput = chart.Resources == null || ((reread || needsEncoding) && !reuseCapturedResources);
            ChartFileSnapshot input = snapshot;
            if ((parseInput || needsEncoding) && input == null) { input = ChartFileContentReader.ReadSnapshot(chart.Path); }
            BmsEncodingDetectionResult detection = null;
            if (fixedEncoding == null)
            {
                detection = needsEncoding ? detectedEncoding ?? BmsEncodingDetector.Detect(input.Bytes)
                    : new BmsEncodingDetectionResult(adoptedEncoding ?? "unknown", BmsEncodingDetectionOutcome.Other, false, null);
            }
            // Inlineは直前に同snapshot・同採用経路で解析済みの結果を使い、通常保守は一回だけ解析します。
            ChartFile fresh = parseInput ? fixedEncoding != null ? BmsChartFileParser.ParseSnapshot(input, fixedEncoding)
                : BmsChartFileParser.ParseSnapshot(input, detection) : chart;
            parsed = chart with { Resources = fresh.Resources, ResourceHealthMaintenanceSnapshot = fresh.ResourceHealthMaintenanceSnapshot };
            if (needsEncoding)
            {
                adoptedEncoding = fixedEncoding ?? detection.EncodingName;
                bool confirmedNonCp932 = fixedEncoding == null
                    && !string.IsNullOrWhiteSpace(detection.EncodingName) && !detection.EncodingName.EndsWith("?", StringComparison.Ordinal)
                    && !detection.EncodingName.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                    && System.Text.Encoding.GetEncoding(detection.EncodingName).CodePage != 932;
                bool reloaded = fixedEncoding != null ? !HasSameDecodedMetadataText(chart, fresh) : confirmedNonCp932;
                if (redetect)
                {
                    // 再判定は新規解析と同じ値にするため、復号結果・更新時刻が保存値と異なる場合と、非CP932の確定へ状態が変わる場合に読み直します。
                    // 保存済みの指定で復号した古い値を残さず、同値なら保存しません。選択した保留は常に新しい値へ置き換えます。
                    reloaded = selectedPending
                        || (confirmedNonCp932 && before?.EncodingFixed != true)
                        || !HasSameDecodedMetadataText(chart, fresh)
                        || chart.Date != Lr2SongRowEnricher.ToLr2UnixSeconds(input.LastWriteTimeUtc);
                }
                // 選択した保留項目は新規解析（導入候補の発見）と同じく、利用者の指定がない限り修正済みにしない。
                if (fixedEncoding == null) { result.EncodingDetectionResult = detection; encodingFixed |= confirmedNonCp932 && !(redetect && selectedPending); }
                if (reloaded)
                {
                    parsed = parsed with
                    {
                        Title = fresh.Title,
                        Subtitle = fresh.Subtitle,
                        Artist = fresh.Artist,
                        RawTitle = fresh.RawTitle,
                        RawSubtitle = fresh.RawSubtitle,
                        RawArtist = fresh.RawArtist,
                        Subartist = fresh.Subartist,
                        Genre = fresh.Genre,
                        Date = Lr2SongRowEnricher.ToLr2UnixSeconds(input.LastWriteTimeUtc),
                        LastWriteTimeUtc = input.LastWriteTimeUtc
                    };
                    result.EncodingReloadCount = 1;
                    result.ReloadedBmsChart = parsed;
                }
                result.EncodingElapsedTicks = Stopwatch.GetTimestamp() - encodingStart;
                result.EncodingReloadElapsedTicks = reloaded ? result.EncodingElapsedTicks : 0;
            }
        }
        else if (chart.Kind == ChartFileKind.Bmson)
        {
            if (needsHealth && snapshot != null && ((reread && !reuseCapturedResources) || chart.Resources == null
                || chart.LastWriteTimeUtc != snapshot.LastWriteTimeUtc))
            {
                ChartFile fresh;
                try { fresh = BmsonChartFileParser.ParseSnapshot(snapshot); }
                catch
                {
                    result.BmsonRefreshResult = BmsonResourceRefreshResult.Failed;
                    result.BmsonRefreshElapsedTicks = Stopwatch.GetTimestamp() - refreshStart;
                    return result;
                }
                parsed = chart with
                {
                    Resources = fresh.Resources,
                    Stagefile = fresh.Stagefile,
                    Banner = fresh.Banner,
                    Backbmp = fresh.Backbmp,
                    PreviewMusic = fresh.PreviewMusic
                };
                result.BmsonRefreshResult = BmsonResourceRefreshResult.Success;
            }
            else { result.BmsonRefreshResult = BmsonResourceRefreshResult.Reused; }
        }
        result.BmsonRefreshElapsedTicks = chart.Kind == ChartFileKind.Bmson ? Stopwatch.GetTimestamp() - refreshStart : 0;
        long healthStart = Stopwatch.GetTimestamp();
        ResourceHealthMaintenanceSnapshot after = needsHealth ? BuildResourceHealthSnapshot(parsed, lookup) : before with { Origin = MaintenanceInfoOrigin.Calculated };
        result.HealthElapsedTicks = Stopwatch.GetTimestamp() - healthStart;
        if (after == null) { return result; }
        after = after with
        {
            FilesWarningIgnored = kind != MaintenanceEvaluationKind.NewAnalysis && before?.FilesWarningIgnored == true,
            Encoding = chart.Kind == ChartFileKind.Bms ? adoptedEncoding : "utf-8",
            EncodingFixed = encodingFixed
        };
        result.MaintenanceInfo = after;
        // 保留は現在項目の寿命内で比較・反映し、保存要求には含めません。取得の由来は比較へ混ぜません。
        result.MaintenanceInfoChanged = !Equals(before is null ? null : before with { Origin = after.Origin }, after);
        // 文字コード再判定は、保留項目へ反映した後に譜面を読み直さずに済むよう、読み直した資源参照を選択した保留へ残します。
        bool keepResources = selectedPending && kind == MaintenanceEvaluationKind.EncodingRedetection;
        result.CurrentChart = ChartFileProjection.WithMaintenance(keepResources ? parsed : parsed with { Resources = null }, after);
        result.CacheHitCount = lookup?.CacheHitCount ?? 0;
        result.ResourceIndexHitCount = lookup?.ResourceIndexHitCount ?? 0;
        result.ResourceHealthSetCacheHitCount = lookup?.ResourceHealthSetCacheHitCount ?? 0;
        result.FileExistsFallbackCount = lookup?.FileExistsFallbackCount ?? 0;
        return result;
    }

    /// <summary>文字コードの指定・マークの一件分を評価します。譜面を指定した名前で読み直し、実ファイルとの照合で健康度を計算します（資源索引は使いません）。
    /// <paramref name="snapshot"/> が空なら譜面ファイルが存在しないものとして、文字コード名と修正済みだけを変え、文字メタデータと健康度を保ちます。
    /// 文字メタデータの8項目が変わった場合だけsongの保存対象にします。保守値・文字メタデータ・資源参照のいずれも変わらず、選択した保留を読み直してもいなければ、現在値を返しません。</summary>
    private static MaintenanceEvaluationResult EvaluateEncodingAssignment(ChartFile chart, ChartFileSnapshot snapshot, string nextEncoding, bool selectedPending)
    {
        var result = new MaintenanceEvaluationResult { PersistsUncheckedMaintenanceInfo = true };
        ResourceHealthMaintenanceSnapshot info = GetResourceHealthSnapshot(chart)
            ?? new ResourceHealthMaintenanceSnapshot { Path = chart.Path, Hash = chart.Md5, Origin = MaintenanceInfoOrigin.Placeholder };
        ChartFile updated = chart;
        ResourceHealthMaintenanceSnapshot nextInfo = info;
        bool reparsed = false;
        if (snapshot != null)
        {
            updated = BmsChartFileParser.ApplyEncoding(snapshot, chart, nextEncoding);
            reparsed = true;
            nextInfo = (BuildResourceHealthSnapshot(updated) ?? updated.ResourceHealthMaintenanceSnapshot) with { FilesWarningIgnored = info.FilesWarningIgnored };
        }
        nextInfo = nextInfo with { Encoding = nextEncoding, EncodingFixed = true };
        bool metadataChanged = !HasSameDecodedMetadataText(chart, updated);
        bool infoChanged = !Equals(info with { Origin = nextInfo.Origin }, nextInfo);
        if (!metadataChanged && !infoChanged
            && !(chart.Resources != null && !chart.Resources.SequenceEqual(updated.Resources ?? []))
            && !(selectedPending && reparsed))
        {
            return result;
        }
        updated = ChartFileProjection.WithMaintenance(updated, nextInfo);
        result.MaintenanceInfo = nextInfo;
        result.MaintenanceInfoChanged = infoChanged;
        result.CurrentChart = updated;
        if (metadataChanged)
        {
            result.ReloadedBmsChart = updated;
            result.EncodingReloadCount = 1;
        }
        return result;
    }

    private static void ApplyLookupCounters(MaintenanceWorkflowResult result, ResourceHealthLookupContext resourceLookupContext)
    {
        result.HealthCacheHitCount = resourceLookupContext.CacheHitCount;
        result.HealthFileExistsFallbackCount = resourceLookupContext.FileExistsFallbackCount;
        result.HealthAudioFileExistsFallbackCount = resourceLookupContext.AudioFileExistsFallbackCount;
        result.HealthImageFileExistsFallbackCount = resourceLookupContext.ImageFileExistsFallbackCount;
        result.HealthMovieFileExistsFallbackCount = resourceLookupContext.MovieFileExistsFallbackCount;
        result.HealthOptionalImageFileExistsFallbackCount = resourceLookupContext.OptionalImageFileExistsFallbackCount;
    }

    private static string SanitizeLogValue(string value) => (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');

    private static bool IsMaintenanceRecoverable(Exception ex)
    {
        return ex is DirectoryNotFoundException
            || ex is FileNotFoundException
            || ex is IOException
            || ex is PathTooLongException
            || ex is SecurityException
            || ex is UnauthorizedAccessException;
    }

    private static long TicksToMilliseconds(long stopwatchTicks)
    {
        return stopwatchTicks <= 0L ? 0L : (long)(stopwatchTicks * 1000.0 / Stopwatch.Frequency);
    }

    internal enum BmsonResourceRefreshResult
    {
        NotApplicable,
        Reused,
        Success,
        Failed
    }

    private sealed class MaintenanceWorkflowTarget(ChartFile chart, bool isSelectedPending, MaintenanceEvaluationKind evaluationKind, string assignedEncoding = null)
    {
        /// <summary>文字コードの指定・マークで確定する文字コード名です。他の区分では空です。</summary>
        internal string AssignedEncoding { get; } = assignedEncoding;
        internal ChartFile Chart { get; } = chart;
        internal bool IsSelectedPending { get; } = isSelectedPending;
        /// <summary>この対象を評価する区分です。同じ保守適用の中でも、対象ごとに異なる場合があります。</summary>
        internal MaintenanceEvaluationKind EvaluationKind { get; } = evaluationKind;
        internal ChartFileKind Kind => Chart.Kind;
        internal string Path => Chart.Path;
    }

    private sealed class MaintenanceWorkflowCandidate(
        MaintenanceWorkflowTarget target,
        ChartFileReadBuffer buffer,
        Exception exception,
        long readElapsedTicks)
    {
        public MaintenanceWorkflowTarget Target { get; } = target;

        public ChartFileReadBuffer Buffer { get; } = buffer;

        public Exception Exception { get; } = exception;

        public long ReadElapsedTicks { get; } = readElapsedTicks;

        /// <summary>文字コードの指定・マークで譜面ファイルが存在しないため、読取りを省いた対象です。</summary>
        public bool FileMissing { get; init; }
    }

    private sealed class MaintenanceWorkflowComputedItem(
        MaintenanceWorkflowTarget target,
        MaintenanceEvaluationResult result,
        long readElapsedTicks,
        long digestElapsedTicks,
        long computeElapsedTicks)
    {
        public MaintenanceWorkflowTarget Target { get; } = target;

        public MaintenanceEvaluationResult Result { get; } = result;

        public long ReadElapsedTicks { get; } = readElapsedTicks;

        public long DigestElapsedTicks { get; } = digestElapsedTicks;

        public long ComputeElapsedTicks { get; } = computeElapsedTicks;
    }

    internal sealed class MaintenanceEvaluationResult
    {
        public ResourceHealthMaintenanceSnapshot MaintenanceInfo { get; set; }

        public ChartFile CurrentChart { get; set; }

        public bool MaintenanceInfoChanged { get; set; }

        /// <summary>健康度が未計算の保守値でも、変更があれば保存する結果です。文字コードの指定・マークだけが真にします。</summary>
        public bool PersistsUncheckedMaintenanceInfo { get; set; }

        public ChartFile ReloadedBmsChart { get; set; }

        public long HealthElapsedTicks { get; set; }

        public long EncodingElapsedTicks { get; set; }

        public long EncodingReloadElapsedTicks { get; set; }

        public long BmsonRefreshElapsedTicks { get; set; }

        public BmsEncodingDetectionResult EncodingDetectionResult { get; set; }

        public int EncodingReloadCount { get; set; }

        public long CacheHitCount { get; set; }

        public long ResourceIndexHitCount { get; set; }

        public long ResourceHealthSetCacheHitCount { get; set; }

        public long FileExistsFallbackCount { get; set; }

        public BmsonResourceRefreshResult BmsonRefreshResult { get; set; } = BmsonResourceRefreshResult.NotApplicable;
    }

    private static void AppendHealthWarning(List<ChartWarning> warnings, int? health, int? defined, int? existing, ChartWarningKind kind)
    {
        if (!health.HasValue || health.Value >= 100)
        {
            return;
        }
        warnings.Add(ChartWarning.CreateResourceHealth(kind, health.Value, existing, defined));
    }

    private static void AppendFlagWarning(List<ChartWarning> warnings, bool? isHealthy, ChartWarningKind kind)
    {
        if (isHealthy != false)
        {
            return;
        }
        warnings.Add(ChartWarning.Create(kind));
    }
}
