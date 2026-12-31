using System.Collections.Immutable;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryMaintenanceServiceTestSupport;
using static BeMusicSeeker.TestSupport.Components.OwnedChartCollectionTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class BmsLibraryMaintenanceServiceTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>文字コードの指定・マークを保守のパイプラインで評価し、記録した書込み要求と現在値を、指定1回分の結果としてまとめます。</summary>
    private sealed record EncodingAssignmentOutcome(
        List<SongMetadataUpdate> SongMetadataUpdates,
        List<ResourceHealthMaintenanceSnapshot> MaintenanceInfosToUpsert,
        List<ChartFile> ChangedCharts,
        int WriterCalls,
        MaintenanceWorkflowResult Workflow);

    private static EncodingAssignmentOutcome AssignEncoding(
        BmsLibraryMaintenanceService service, IEnumerable<ChartFile> charts, string encoding, MaintenanceReadFailureCollector? readFailures = null)
    {
        var songs = new List<SongMetadataUpdate>();
        var infos = new List<ResourceHealthMaintenanceSnapshot>();
        int calls = 0;
        CatalogMaintenanceWriteReceipt Write(CatalogMaintenanceWriteRequest request)
        {
            calls++;
            songs.AddRange(request.SongMetadataUpdates);
            infos.AddRange(request.MaintenanceInfos);
            return new CatalogMaintenanceWriteReceipt(true, request.MaintenanceInfos.Count, request.SongMetadataUpdates.Count, 0, 0);
        }
        MaintenanceWorkflowResult workflow = service.UpdateMaintenanceInfo(
            charts, MaintenanceEvaluationKind.EncodingAssignment, Write, readFailures: readFailures, assignedEncoding: encoding);
        return new EncodingAssignmentOutcome(songs, infos, [.. workflow.ChangedCharts], calls, workflow);
    }

    /// <summary>三用途とも先頭非空値を分類後に繰り上げず、後続の実在・不足・親参照を健康度や全定義探索へ混ぜません。</summary>
    [TestMethod]
    [DataRow(".png", "live.png", false, false)]
    [DataRow("missing.png", "live.png", true, false)]
    [DataRow("live.png", "../missing.png", true, true)]
    public void BuildResourceHealthSnapshot_OptionalImagesUseOnlyFirstNonEmptyDefinition(string first, string later, bool defined, bool existing)
    {
        using var caseWorkspace1 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace1.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "live.png"), []);
            string text = string.Join("\n", new[] { "STAGEFILE", "BACKBMP", "BANNER" }.Select(role => $"#{role} \n#{role} {first}\n#{role} {later}\n#{role} live.png"));
            ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(Path.Combine(root, "chart.bms"), Encoding.ASCII.GetBytes(text), DateTime.UnixEpoch, "md5", "sha256"));
            ResourceHealthMaintenanceSnapshot result = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart);
            Assert.AreEqual(defined, result.StagefileDefined);
            Assert.AreEqual(defined ? existing : (bool?)null, result.StagefileExisting);
            Assert.AreEqual(defined, result.BackbmpDefined);
            Assert.AreEqual(defined ? existing : (bool?)null, result.BackbmpExisting);
            Assert.AreEqual(defined, result.BannerDefined);
            Assert.AreEqual(defined ? existing : (bool?)null, result.BannerExisting);
            var all = ChartResourceSnapshot.Create(chart.Resources, includeUnused: true);
            Assert.AreEqual(defined ? 1 : 0, all.OptionalImageReferenceCount);
            Assert.IsFalse(all.HasUnsupportedParentTraversalReference);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>同じ正常集合の存在結果を共有しても、譜面固有の非照合0/1/2件と任意画像の不足を返却時に合成します。順序による分母混同を検出します。</summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_CacheCombinesOnlyMatchableCountsWithIndividualUnmatchableRequests()
    {
        using var caseWorkspace2 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace2.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "tone.ogg"), []);
            var context = new ResourceHealthLookupContext(null);
            foreach (int count in new[] { 2, 0, 1, 2, 1, 0 })
            {
                var references = new List<ChartResourceReference> { ChartResourceReference.Parse("tone.wav", ChartResourceKind.Audio) };
                for (int index = 0; index < count; index++) { references.Add(ChartResourceReference.Parse($"../nonmatch{index}.wav", ChartResourceKind.Audio)); }
                references.Add(ChartResourceReference.Parse(count == 0 ? ".png" : "../stage.png", ChartResourceKind.Image, ChartResourceUsage.Stagefile));
                ChartFile chart = ChartTestValues.Empty() with { Path = Path.Combine(root, $"{count}.bms"), Resources = references.ToImmutableList() };
                ResourceHealthMaintenanceSnapshot result = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
                Assert.AreEqual(count + 1, result.WavFilesDefined);
                Assert.AreEqual(1, result.WavFilesExisting);
                Assert.AreEqual(count > 0, result.StagefileDefined);
                Assert.AreEqual(count > 0 ? false : (bool?)null, result.StagefileExisting);
            }
            Assert.AreEqual(1, context.ResourceHealthSetCacheEntryCount);
            Assert.AreEqual(5L, context.ResourceHealthSetCacheHitCount);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>対応拡張子だけを照合し、stemの短縮や相対配置を重ねません。物理・フォルダの一覧・取得済み索引・候補配置で同じ正負を確認します。</summary>
    [TestMethod]
    [DataRow("stem", "stem", 0)]
    [DataRow("stem.", "stem..wav", 0)]
    [DataRow("stem.wav", "stem.ogg", 1)]
    [DataRow("foo.v2.wav", "foo.v2.ogg", 1)]
    [DataRow("foo.v2.wav", "foo.ogg", 0)]
    [DataRow(".hidden.wav", ".hidden.ogg", 1)]
    [DataRow("audio.wav/tone.wav", "audio.wav/tone.ogg", 1)]
    [DataRow("sub/tone.wav", "sibling/tone.ogg", 0)]
    [DataRow("sub/tone.wav", "tone.ogg", 0)]
    [DataRow("foo.wav", "\u3000foo.ogg", 0)]
    [DataRow(".\\\u3000foo.wav", "\u3000foo.ogg", 1)]
    [DataRow("\u3000foo.wav", "foo.ogg", 0)]
    [DataRow(" .wav", " .ogg", 1)]
    [DataRow("\u3000.wav", "\u3000.ogg", 1)]
    [DataRow("foo .wav", "foo .ogg", 1)]
    [DataRow("foo .wav", "foo.ogg", 0)]
    [DataRow(" ..\\foo.wav", " ../foo.ogg", 1)]
    [DataRow(" ..\\foo.wav", "foo.ogg", 0)]
    [DataRow("\u3000..\\foo.wav", "\u3000../foo.ogg", 1)]
    public void BuildResourceHealthSnapshot_PhysicalIndexAndPlacementUseOneLookupKey(string request, string asset, int expected)
    {
        using var caseWorkspace3 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace3.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string actual = Path.Combine(root, asset.Replace('/', Path.DirectorySeparatorChar));
            // 拡張パスで作り、末尾が二連点のディレクトリ名をテスト側のパス正規化で別名にしません。
            Directory.CreateDirectory(@"\\?\" + (Path.GetDirectoryName(actual) ?? root));
            File.WriteAllBytes(@"\\?\" + actual, []);
            string path = Path.Combine(root, "chart.bms");
            ChartFile chart = ChartTestValues.Empty() with { Path = path, Resources = [ChartResourceReference.Parse(request, ChartResourceKind.Audio)] };
            ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths([path],
                ChartResourceExtensions.IsAudioExtension(Path.GetExtension(actual)) ? [actual] : [], [], []);
            DirectoryResourceLookupCache cache = LibraryResourceIndex.CreateFromScanResult(scan).DirectoryLookupCache;
            var placement = new ChartResourcePlacement(ChartResourcePlacementBasis.Destination, root, candidate: cache.GetEntryOrNull(root));
            var indexContext = new ResourceHealthLookupContext(cache);
            foreach (ResourceHealthMaintenanceSnapshot result in new[]
            {
                BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart),
                BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, indexContext),
                BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, placement: placement),
                BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart,
                    placement: new ChartResourcePlacement(ChartResourcePlacementBasis.Current, root), listings: new ChartResourceFolderListings())
            })
            {
                Assert.AreEqual(1, result.WavFilesDefined);
                Assert.AreEqual(expected, result.WavFilesExisting);
            }
            // 索引を使う照合は、照合値が0になって物理確認へ落ちることがありません。
            Assert.AreEqual(0, indexContext.FileExistsFallbackCount);
        }
        finally { Directory.Delete(@"\\?\" + root, recursive: true); }
    }

    /// <summary>任意画像も空白だけの本体を区別して照合し、全角空白の画像で半角空白の参照を満たしません。</summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_OptionalImageDistinguishesBlankStems()
    {
        const string root = @"C:\Songs\Blank";
        var cache = new DirectoryResourceLookupCache();
        cache.AddDir(root, [], [0x4CFDF4D7u], []);
        ChartFile chart = ChartTestValues.Empty() with
        {
            Path = root + @"\chart.bms",
            Resources = [
                ChartResourceReference.Parse("\u3000.png", ChartResourceKind.Image, ChartResourceUsage.Stagefile),
                ChartResourceReference.Parse(" .png", ChartResourceKind.Image, ChartResourceUsage.Banner)]
        };

        ResourceHealthMaintenanceSnapshot result = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, new ResourceHealthLookupContext(cache));

        Assert.AreEqual(true, result.StagefileExisting);
        Assert.AreEqual(false, result.BannerExisting);
    }

    /// <summary>
    /// リソーススキャンは保存済みの文字コード名・確定の有無・文字メタデータを変えず、資源名を保持した文字コードで復号して健康度だけを更新します。
    /// 未判定(null)の行だけ初回の解析と同じ自動判定で補完し、非CP932と確定すれば生5項目と日付を限定保存します。
    /// 同値の再実行は書込みを呼びません。名前が「unknown」の行の再判定、確定UTF-8の保持値の上書き、未判定の取りこぼし、ハッシュの変化を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("utf-8", true, "utf8", "utf-8", true, 0, 1)]
    [DataRow("shift_jis", true, "cp932", "shift_jis", true, 0, 1)]
    [DataRow("shift_jis?", true, "ascii", "shift_jis?", true, 0, 1)]
    [DataRow("utf-8", false, "ascii", "utf-8", false, 0, 1)]
    [DataRow("unknown", false, "utf8", "unknown", false, 0, 0)]
    [DataRow(null, false, "utf8", "utf-8", true, 1, 1)]
    [DataRow(null, false, "ascii", "shift_jis", false, 0, 1)]
    public void UpdateMaintenanceInfo_ResourceScanPreservesStoredEncodingAndCompletesOnlyUndetermined(
        string savedEncoding, bool fixedEncoding, string bytesKind, string expectedEncoding, bool expectedFixed, int expectedSongUpdates, int expectedExisting)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string directory = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("DBの親が必要です。");
            string path = Path.Combine(directory, "scan.bms");
            bool nonAscii = bytesKind != "ascii";
            string prefix = nonAscii ? "日本語" : "ASCII";
            string wav = nonAscii ? "音.wav" : "tone.wav";
            File.WriteAllBytes(Path.Combine(directory, wav), []);
            File.WriteAllText(path, $"#TITLE {prefix} title\n#SUBTITLE {prefix} subtitle\n#ARTIST {prefix} artist\n#SUBARTIST {prefix} subartist\n#GENRE {prefix} genre\n#WAV01 {wav}\n#00111:01\n",
                bytesKind == "cp932" ? Encoding.GetEncoding(932) : new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(path);
            ChartFile chart = BmsChartFileParser.ParseSnapshot(snapshot, "shift_jis");
            if (expectedSongUpdates == 0)
            {
                chart = chart with { RawTitle = "old", RawSubtitle = "old", RawArtist = "old", Subartist = "old", Genre = "old", Title = "old", Subtitle = "old", Artist = "old" };
            }
            chart = ChartFileProjection.WithMaintenance(chart, new ResourceHealthMaintenanceSnapshot
            { Path = path, Hash = chart.Md5, Encoding = savedEncoding, EncodingFixed = fixedEncoding });
            var requests = new List<CatalogMaintenanceWriteRequest>();
            CatalogMaintenanceWriteReceipt Write(CatalogMaintenanceWriteRequest request)
            {
                requests.Add(request);
                return new CatalogMaintenanceWriteReceipt(true, request.MaintenanceInfos.Count, request.SongMetadataUpdates.Count, 0, 0);
            }
            var service = new BmsLibraryMaintenanceService();
            MaintenanceWorkflowResult first = service.UpdateMaintenanceInfo([chart], MaintenanceEvaluationKind.ResourceScan, Write);
            ChartFile current = first.ChangedCharts.Single();
            Assert.AreEqual(expectedEncoding, current.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.AreEqual(expectedFixed, current.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.AreEqual(expectedSongUpdates, first.SongMetadataUpdateCount);
            Assert.AreEqual(1, current.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(expectedExisting, current.ResourceHealthMaintenanceSnapshot.WavFilesExisting, "資源名は保持した文字コードで復号します。");
            Assert.AreEqual(chart.Md5, current.Md5);
            Assert.AreEqual(chart.Sha256, current.Sha256);
            if (expectedSongUpdates == 0)
            {
                Assert.AreEqual("old", current.RawTitle);
                Assert.AreEqual("old", current.RawSubtitle);
                Assert.AreEqual("old", current.RawArtist);
                Assert.AreEqual("old", current.Subartist);
                Assert.AreEqual("old", current.Genre);
                Assert.AreEqual("old", current.Title);
                Assert.AreEqual("old", current.Artist);
                Assert.AreEqual(0, requests.Single().SongMetadataUpdates.Count);
            }
            else
            {
                Assert.AreEqual(prefix + " title", current.RawTitle);
                Assert.AreEqual(prefix + " subtitle", current.RawSubtitle);
                Assert.AreEqual(prefix + " artist", current.RawArtist);
                Assert.AreEqual(prefix + " subartist", current.Subartist);
                Assert.AreEqual(prefix + " genre", current.Genre);
                Assert.AreEqual(1, requests.Single().SongMetadataUpdates.Count);
            }
            requests.Clear();
            MaintenanceWorkflowResult second = service.UpdateMaintenanceInfo([current], MaintenanceEvaluationKind.ResourceScan, Write);
            Assert.AreEqual(0, requests.Count, "固定mtime・同値のリソーススキャンはwriterを呼びません。");
            Assert.AreEqual(0, second.SongMetadataUpdateCount);
            Assert.AreEqual(0, second.MaintenanceInfoUpsertCount);
            Assert.IsFalse(second.HasUpdates);
        });
    }
    /// <summary>drive root・通常directory・UNCの取得済み索引を正負とも照会し、末尾除去によるcache missと実FS fallbackを検出する。</summary>
    [TestMethod]
    [DataRow(@"C:\")]
    [DataRow(@"C:\root-identity")]
    [DataRow(@"\\server\share")]
    public void BuildResourceHealthSnapshot_PreservesRootIdentityWithoutFileFallback(string root)
    {
        string path = Path.Combine(root, "root.bms");
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths([path], [Path.Combine(root, "tone.ogg")], [], []);
        var context = new ResourceHealthLookupContext(LibraryResourceIndex.CreateFromScanResult(scan).DirectoryLookupCache);
        foreach (string raw in new[] { "tone.wav", "missing.wav" })
        {
            ChartFile chart = ChartTestValues.Empty() with { Path = path, Resources = TestChartResources.Create([raw], []) };
            ResourceHealthMaintenanceSnapshot health = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
            Assert.AreEqual(1, health.WavFilesDefined);
            Assert.AreEqual(raw == "tone.wav" ? 1 : 0, health.WavFilesExisting);
            Assert.AreEqual(raw, chart.Resources.Single().RawPath);
        }
        Assert.AreEqual(0, context.FileExistsFallbackCount);
    }

    /// <summary>
    /// 取得済み参照は末尾aliasで存在し、字面の異なる親は不存在となり、元記述を保持して両方を索引だけで判定する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_DistinguishesAliasLikeDirectoriesWithoutFileFallback()
    {
        const string root = @"C:\identity";
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [root + @"\root.bms"], [root + @"\audio.ogg\tone.ogg"], [], []);
        var context = new ResourceHealthLookupContext(LibraryResourceIndex.CreateFromScanResult(scan).DirectoryLookupCache);
        foreach (string raw in new[] { @"audio.ogg\tone.wav", @"audio.wav\tone.wav" })
        {
            ChartFile chart = ChartTestValues.Empty() with { Path = root + @"\root.bms", Resources = TestChartResources.Create([raw], []) };
            ResourceHealthMaintenanceSnapshot health = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
            Assert.AreEqual(1, health.WavFilesDefined);
            Assert.AreEqual(raw == @"audio.ogg\tone.wav" ? 1 : 0, health.WavFilesExisting);
            Assert.AreEqual(raw, chart.Resources.Single().RawPath);
        }
        Assert.AreEqual(0, context.FileExistsFallbackCount);
    }

    /// <summary>保守件数から単純充足率を計算し、不足を100へ丸めません。補助3役割と両値あり・0/null・null/nullの件数を検査済みとし、片側欠落・補助未取得・encoding-onlyを区別します。</summary>
    [TestMethod]
    public void ResourceHealthCounts_DistinguishZeroUncheckedAndIncompleteRatios()
    {
        ResourceHealthMaintenanceSnapshot Complete(int? defined, int? existing) => new()
        {
            WavFilesDefined = defined,
            WavFilesExisting = existing,
            BgaFilesDefined = 0,
            MovieFilesDefined = 0,
            StagefileDefined = false,
            BannerDefined = false,
            BackbmpDefined = false
        };
        Assert.AreEqual(25, Complete(4, 1).GetWavHealth());
        Assert.IsTrue(Complete(1000, 999).GetWavHealth() < 100);
        foreach (int? existing in new int?[] { 0, null })
        {
            ResourceHealthMaintenanceSnapshot zero = Complete(0, existing);
            Assert.IsTrue(zero.IsInformationChecked);
            Assert.IsNull(zero.GetWavHealth());
        }
        // 正常行から件数または補助の一要素だけを変え、由来に依存しない完了条件を確認します。
        foreach (MaintenanceInfoOrigin origin in new[] { MaintenanceInfoOrigin.Calculated, MaintenanceInfoOrigin.DbHydrated })
        {
            foreach ((int? defined, int? existing, bool completed) in new (int?, int?, bool)[]
                { (1, 1, true), (2, 1, true), (0, 0, true), (0, null, true), (null, null, true), (1, null, false), (null, 0, false), (null, 1, false) })
            {
                ResourceHealthMaintenanceSnapshot baseline = Complete(1, 1) with { Origin = origin };
                foreach (ResourceHealthMaintenanceSnapshot candidate in new[]
                {
                    baseline with { WavFilesDefined = defined, WavFilesExisting = existing },
                    baseline with { BgaFilesDefined = defined, BgaFilesExisting = existing },
                    baseline with { MovieFilesDefined = defined, MovieFilesExisting = existing }
                })
                {
                    Assert.AreEqual(completed, candidate.IsInformationChecked);
                }
            }
            foreach ((bool? defined, bool? existing, bool completed) in new (bool?, bool?, bool)[]
                { (false, null, true), (false, false, true), (false, true, true), (true, false, true), (true, true, true), (true, null, false), (null, null, false), (null, true, false), (null, false, false) })
            {
                ResourceHealthMaintenanceSnapshot baseline = Complete(1, 1) with { Origin = origin };
                foreach (ResourceHealthMaintenanceSnapshot candidate in new[]
                {
                    baseline with { StagefileDefined = defined, StagefileExisting = existing },
                    baseline with { BannerDefined = defined, BannerExisting = existing },
                    baseline with { BackbmpDefined = defined, BackbmpExisting = existing }
                })
                {
                    Assert.AreEqual(completed, candidate.IsInformationChecked);
                }
            }
            Assert.IsFalse((new ResourceHealthMaintenanceSnapshot { Origin = origin, Encoding = "shift_jis" }).IsInformationChecked);
        }
        using IDisposable culture = TestCultureScope.UseJapaneseCulture();
        ChartWarning warning = BmsLibraryMaintenanceService.BuildResourceHealthWarnings(Complete(4, 1)).Single();
        // 警告は翻訳済み文字列ではなく事実(割合・存在数・定義数)を保持し、詳細は現在の言語の資源から読取り時に作ります。
        Assert.AreEqual(ChartWarningKind.ResourceWavMissing, warning.Kind);
        Assert.AreEqual(25, warning.Health);
        Assert.AreEqual(1, warning.ExistingCount);
        Assert.AreEqual(4, warning.DefinedCount);
        Assert.AreEqual(string.Format(Resources.Warning_WavFilesNotFound, 25, 1, 4), ChartWarningProjectionFormatter.GetDetailText(warning));
    }

    /// <summary>使用集合ごとに保守キャッシュを分離します。未定義IDを混ぜても定義先二件中一件の50%を保ち、未定義だけなら0件・N/A・不足警告なし、名前付き親参照は個別の未充足へ計数します。</summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_UsedSetsAndUndefinedIdsDoNotMixInCacheOrProjection()
    {
        using var caseWorkspace4 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace4.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "present.wav"), "");
            ChartFile Parse(string used) => BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(Path.Combine(root, used + ".bms"),
                Encoding.ASCII.GetBytes("#WAV01 present.wav\n#WAV02 missing.wav\n#WAV03 ../unused.wav\n#00101:" + used + "\n#00104:99\n"), DateTime.UtcNow, used, used));
            var context = new ResourceHealthLookupContext(null);
            var service = new BmsLibraryMaintenanceService();
            ResourceHealthMaintenanceSnapshot first = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(Parse("01"), context);
            ResourceHealthMaintenanceSnapshot second = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(Parse("02"), context);
            Assert.AreEqual(1, first.WavFilesDefined);
            Assert.AreEqual(1, first.WavFilesExisting);
            Assert.AreEqual(0, second.WavFilesExisting);
            Assert.AreEqual(true, first.Lr2ResourceHasParentTraversal);
            ResourceHealthMaintenanceSnapshot mixed = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(Parse("010204"), context);
            Assert.AreEqual(2, mixed.WavFilesDefined);
            Assert.AreEqual(1, mixed.WavFilesExisting);
            Assert.AreEqual(50, mixed.GetWavHealth());
            Assert.AreEqual(0, mixed.BgaFilesDefined);
            Assert.AreEqual(ChartWarningKind.ResourceWavMissing, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(mixed).Single().Kind);
            ChartFile undefined = Parse("04");
            ResourceHealthMaintenanceSnapshot empty = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(undefined, context);
            Assert.AreEqual(0, empty.WavFilesDefined);
            Assert.AreEqual(0, empty.WavFilesExisting);
            Assert.IsNull(empty.GetWavHealth());
            Assert.IsTrue(empty.IsInformationChecked);
            ChartFile projected = ChartFileProjection.WithMaintenance(undefined, empty) with { Resources = null };
            Assert.AreEqual(0, service.BuildResourceHealthWarnings(projected).Count);
            Assert.IsFalse(ResourceHealthIndexSnapshot.Build([projected], service, 1).GetProjection(projected).HasIssues);
            ChartFile old = projected with { WAVHealth = 100 };
            ChartFile updated = ChartFileProjection.WithTransientState(old, ChartFileTransientState.FromResourceHealthSnapshot(empty));
            Assert.IsNull(updated.WAVHealth);
            Assert.IsNull(LibraryChartRow.FromChartFile(updated).WAVHealth);
            Assert.AreEqual(100, old.WAVHealth);
            Assert.AreEqual(1, BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(Parse("03"), context).WavFilesDefined);
            Assert.AreEqual(0, BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(Parse("03"), context).WavFilesExisting);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>BMSONの未定義BGAイベントは0件・N/Aとして警告を出さず、定義済み画像がある場合だけ実在する一件/二件の不足を表示します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BuildResourceHealthSnapshot_BmsonUndefinedEventsDoNotAffectDefinedImageHealth(bool definedImages)
    {
        using var caseWorkspace5 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace5.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "present.png"), [1]);
            string bga = definedImages
                ? "\"bga_header\":[{\"id\":1,\"name\":\"present.png\"},{\"id\":2,\"name\":\"missing.png\"}],\"bga_events\":[{\"id\":1},{\"id\":2},{\"id\":99}]"
                : "\"bga_events\":[{\"id\":99}],\"layer_events\":[{\"id\":98}],\"poor_events\":[{\"id\":97}]";
            ChartFile chart = BmsonChartFileParser.ParseSnapshot(new ChartFileSnapshot(Path.Combine(root, "chart.bmson"),
                Encoding.UTF8.GetBytes("{\"info\":{},\"bga\":{" + bga + "}}"), DateTime.UnixEpoch, "md5", "sha256"));
            ResourceHealthMaintenanceSnapshot health = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart);
            Assert.AreEqual(0, health.WavFilesDefined);
            Assert.IsNull(health.GetWavHealth());
            Assert.AreEqual(definedImages ? 2 : 0, health.BgaFilesDefined);
            Assert.AreEqual(definedImages ? 1 : 0, health.BgaFilesExisting);
            Assert.AreEqual(definedImages ? (int?)50 : null, health.GetBgaHealth());
            IReadOnlyList<ChartWarning> warnings = BmsLibraryMaintenanceService.BuildResourceHealthWarnings(health);
            Assert.AreEqual(definedImages ? 1 : 0, warnings.Count);
            if (definedImages) { Assert.AreEqual(ChartWarningKind.ResourceBgaMissing, warnings.Single().Kind); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// 音声定義二件のうち一件が不足する保守値から不足警告を一件作り、欠落件数に対応する警告生成の見逃しを検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthWarnings_MissingAudioProducesResourceWarning()
    {

        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, WavFilesDefined = 2, WavFilesExisting = 1 };

        IReadOnlyList<ChartWarning> warnings = BmsLibraryMaintenanceService.BuildResourceHealthWarnings(info);

        Assert.AreEqual(1, warnings.Count);
        Assert.AreEqual(ChartWarningKind.ResourceWavMissing, warnings[0].Kind);
    }

    /// <summary>
    /// 未評価の保守値から不足警告や資源索引の有効・除外対象を作らず、未計算を成功した健全性結果へ混同する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void LazyMaintenancePlaceholder_IsNotAValidResourceHealthSnapshot()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

        _ = file.ResourceHealthMaintenanceSnapshot;
        ChartFile chart = (file);
        IReadOnlyList<ChartWarning> warnings = service.BuildResourceHealthWarnings(chart);
        var snapshot = ResourceHealthIndexSnapshot.Build([chart], service, version: 1);

        Assert.AreEqual(0, warnings.Count);
        Assert.AreEqual(0, snapshot.ActiveTargets.Count);
        Assert.AreEqual(0, snapshot.IgnoredTargets.Count);
    }

    /// <summary>
    /// BMSの資源パスからLR2互換の警告bits・CP932長・親参照有無を保守値へ取り込み、Bmsonでは互換値を持たせず、形式を越えた互換判定を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_PersistsLr2CompatibilityFactsForBmsOnly()
    {
        ChartFile bms = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"D:\BMS\Pack\Song\chart.bms",
            Encoding.ASCII.GetBytes("#WAV01 sound.wav\n#00111:01\n"), DateTime.UnixEpoch, "0123456789abcdef0123456789abcdef", "sha256"));
        ChartFile bmsChart = (bms);

        ResourceHealthMaintenanceSnapshot bmsInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(bmsChart);

        Assert.AreEqual((int)Lr2CompatibilityWarningFlags.None, bmsInfo.Lr2WarningFlags);
        Assert.AreEqual(Encoding.GetEncoding("shift_jis").GetByteCount("sound.wav"), bmsInfo.Lr2ResourceMaxRelativeCp932Bytes);
        Assert.AreEqual(false, bmsInfo.Lr2ResourceHasParentTraversal);

        ChartFile bmson = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"D:\BMS\Pack\Song\chart.bmson",
            Md5 = "fedcba9876543210fedcba9876543210",
            Resources = TestChartResources.Create(["sound.wav"], [])
        };
        ChartFile bmsonChart = (bmson);

        ResourceHealthMaintenanceSnapshot bmsonInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(bmsonChart);

        Assert.IsNull(bmsonInfo.Lr2WarningFlags);
        Assert.IsNull(bmsonInfo.Lr2ResourceMaxRelativeCp932Bytes);
        Assert.IsNull(bmsonInfo.Lr2ResourceHasParentTraversal);
    }

    /// <summary>
    /// 保存されたLR2のパス・資源互換bitsを対応する四警告と要約へ投影し、bitの取り違えや警告欠落を検出する。
    /// </summary>
    [TestMethod]
    public void SetMaintenanceInfo_ProjectsLr2CompatibilityWarningsFromFacts()
    {

        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var info = new ResourceHealthMaintenanceSnapshot
        {
            Origin = MaintenanceInfoOrigin.Calculated,
            Path = file.Path,
            Hash = file.Md5,
            Lr2WarningFlags = (int)(Lr2CompatibilityWarningFlags.PathEncodingUnsupported
                | Lr2CompatibilityWarningFlags.PathTooLong
                | Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported
                | Lr2CompatibilityWarningFlags.ResourcePathTooLong)
        };

        file = ChartFileProjection.WithMaintenance(file, info);

        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported));
        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathTooLong));
        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathUnsupported));
        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathTooLong));
        Assert.AreEqual("[4] LR2パス非対応, LR2パス長超過, LR2リソース非対応, LR2リソースパス長超過", ChartWarningProjectionFormatter.BuildDigestText(file.Warnings, file.InstallDestination));
    }

    /// <summary>
    /// LR2互換判定済みで警告なしなら古い非対応警告と要約を消し、評価済み正常値の反映漏れを検出する。
    /// </summary>
    [TestMethod]
    public void SetMaintenanceInfo_ClearsLr2CompatibilityWarningsWhenEvaluatedClean()
    {

        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Warnings = [.. file.Warnings.Where(warning => warning.Kind != ChartWarningKind.Lr2PathEncodingUnsupported), ChartWarning.Create(ChartWarningKind.Lr2PathEncodingUnsupported)] };
        var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Lr2WarningFlags = (int)Lr2CompatibilityWarningFlags.None };

        file = ChartFileProjection.WithMaintenance(file, info);

        Assert.IsFalse(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported));
        Assert.AreEqual(string.Empty, ChartWarningProjectionFormatter.BuildDigestText(file.Warnings, file.InstallDestination));
    }

    /// <summary>
    /// LR2互換事実が未取得なら既存警告を保持し、判定不能を正常へ読み替える解除を検出する。
    /// </summary>
    [TestMethod]
    public void SetMaintenanceInfo_DoesNotClearLr2CompatibilityWarningsWithoutFacts()
    {

        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Warnings = [.. file.Warnings.Where(warning => warning.Kind != ChartWarningKind.Lr2PathEncodingUnsupported), ChartWarning.Create(ChartWarningKind.Lr2PathEncodingUnsupported)] };
        var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5 };

        file = ChartFileProjection.WithMaintenance(file, info);

        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported));
        Assert.AreEqual("[1] LR2パス非対応", ChartWarningProjectionFormatter.BuildDigestText(file.Warnings, file.InstallDestination));
    }
    /// <summary>
    /// 非CP932パスのLR2互換性警告を、同じ事実から作り直しても保守の再評価が更新なし(書込み0・変更譜面なし)になることを確認します。
    /// 対照として、事実の異なる古い警告を持つ譜面は変更譜面に含まれます。警告を翻訳済み文字列で比較して再評価のたびに更新を増やす誤りを検出します。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_RecreatedLr2WarningsWithSameFactsAreNotUpdates()
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string directory = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("Song DB has no parent directory."), "譜面\U0001F600");
            Directory.CreateDirectory(directory);
            string chartPath = Path.Combine(directory, "chart.bms");
            File.WriteAllText(chartPath, "#TITLE test\r\n#WAV01 missing.wav\r\n#00101:01\r\n", Encoding.ASCII);
            ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(chartPath);
            ChartFile file = BmsChartFileParser.ParseSnapshot(snapshot);
            BmsLibraryMaintenanceService.MaintenanceEvaluationResult first =
                BmsLibraryMaintenanceService.EvaluateMaintenanceForInline(file, snapshot, lookupContext: null);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(MaintenanceStorageMapping.ToStorage(first.MaintenanceInfo), typeof(LR2SongDBExtended.maintenance));
            }
            ResourceHealthMaintenanceSnapshot hydrated;
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                hydrated = MaintenanceStorageMapping.ToCommon(db.Table<LR2SongDBExtended.maintenance>().Single(), MaintenanceInfoOrigin.DbHydrated);
            }
            ChartFile reloaded = ChartFileProjection.WithMaintenance(file with { Resources = null }, hydrated);
            Assert.IsTrue(reloaded.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathEncodingUnsupported), "非CP932のパスはLR2非対応の警告になります。");

            int writes = 0;
            MaintenanceWorkflowResult unchanged = new BmsLibraryMaintenanceService().UpdateMaintenanceInfo([reloaded], kind: MaintenanceEvaluationKind.ResourceScan,
                request =>
                {
                    writes++;
                    return CreateDurableWriter(songDbPath)(request);
                });
            Assert.AreEqual(1, unchanged.CheckedFileCount);
            Assert.AreEqual(0, writes);
            Assert.IsFalse(unchanged.HasUpdates);
            Assert.AreEqual(0, unchanged.ChangedCharts.Count);

            // 対照: 事実の異なる古い警告(LR2非対応ではなくパス長超過)を持つ譜面は、再評価で変更譜面になります。
            ChartFile stale = reloaded with { Warnings = [.. reloaded.Warnings.Where(warning => warning.Category != ChartWarningCategory.Lr2Compatibility), ChartWarning.Create(ChartWarningKind.Lr2PathTooLong)] };
            MaintenanceWorkflowResult changed = new BmsLibraryMaintenanceService().UpdateMaintenanceInfo([stale], kind: MaintenanceEvaluationKind.ResourceScan,
                request => CreateDurableWriter(songDbPath)(request));
            Assert.IsTrue(changed.ChangedCharts.Any(chart => string.Equals(chart.Path, chartPath, StringComparison.OrdinalIgnoreCase)));
        });
    }


    /// <summary>計算済み件数を実DBから読み戻して同値再スキャンし、DB書込み・不要な表示更新を発生させません。未定義IDだけの0件も同じ保存値を保ちます。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UpdateMaintenanceInfo_ResourceScanDoesNotPersistUnchangedHydratedValues(bool undefined)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string chartPath = Path.Combine(Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("Song DB has no parent directory."), "chart.bms");
            File.WriteAllText(chartPath, "#TITLE test\r\n#WAV01 missing.wav\r\n#00101:" + (undefined ? "02" : "01") + "\r\n", Encoding.ASCII);
            ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(chartPath);
            ChartFile file = BmsChartFileParser.ParseSnapshot(snapshot);
            BmsLibraryMaintenanceService.MaintenanceEvaluationResult first =
                BmsLibraryMaintenanceService.EvaluateMaintenanceForInline(file, snapshot, lookupContext: null);
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(MaintenanceStorageMapping.ToStorage(first.MaintenanceInfo), typeof(LR2SongDBExtended.maintenance));
            }
            ResourceHealthMaintenanceSnapshot hydrated;
            using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
            {
                hydrated = MaintenanceStorageMapping.ToCommon(db.Table<LR2SongDBExtended.maintenance>().Single(), MaintenanceInfoOrigin.DbHydrated);
            }
            Assert.IsTrue(hydrated.IsInformationChecked);
            ChartFile reloaded = ChartFileProjection.WithMaintenance(file with { Resources = null }, hydrated);
            BmsLibraryMaintenanceService.MaintenanceEvaluationResult second =
                BmsLibraryMaintenanceService.EvaluateMaintenanceForInline(reloaded, snapshot, lookupContext: null);
            Assert.IsTrue(first.MaintenanceInfoChanged);
            Assert.IsFalse(second.MaintenanceInfoChanged);
            Assert.IsTrue(second.MaintenanceInfo.IsInformationChecked);

            int writes = 0;
            MaintenanceWorkflowResult result = new BmsLibraryMaintenanceService().UpdateMaintenanceInfo([reloaded], kind: MaintenanceEvaluationKind.ResourceScan,
                request =>
                {
                    writes++;
                    return CreateDurableWriter(songDbPath)(request);
                });
            Assert.AreEqual(1, result.CheckedFileCount);
            Assert.AreEqual(0, writes);
            Assert.AreEqual(0, result.MaintenanceInfoUpsertCount);
            Assert.IsFalse(result.HasUpdates);
        });
    }

    /// <summary>
    /// 実譜面の古い不足参照より現在譜面へ適用済みの参照を使い、索引の存在件数を反映して、保存済み参照の再上書きを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluateMaintenanceForInline_UsesAlreadyAppliedResourceReferences()
    {
        using var caseWorkspace7 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace7.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string chartPath = Path.Combine(tempDirectoryPath, "chart.bms");
        try
        {
            File.WriteAllText(chartPath, "#TITLE test\r\n#WAV01 missing.wav\r\n#00101:01\r\n", Encoding.ASCII);
            File.WriteAllText(Path.Combine(tempDirectoryPath, "hit.wav"), string.Empty);
            ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(chartPath);
            ChartFile file = BmsChartFileParser.ParseSnapshot(snapshot);
            file = file with { Resources = TestChartResources.Create(["hit.wav"]) };
            var lookupCache = new DirectoryResourceLookupCache();
            lookupCache.AddDir(tempDirectoryPath, ["hit.wav"]);
            var lookupContext = new ResourceHealthLookupContext(lookupCache);

            BmsLibraryMaintenanceService.MaintenanceEvaluationResult result =
                BmsLibraryMaintenanceService.EvaluateMaintenanceForInline(
                    file,
                    snapshot,
                    lookupContext,
                    kind: MaintenanceEvaluationKind.NewAnalysis);

            Assert.AreEqual(1, result.MaintenanceInfo.WavFilesDefined);
            Assert.AreEqual(1, result.MaintenanceInfo.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 文字コードだけのBmson保存行は未評価としてパスとハッシュを保持し、資源件数を未取得のまま返して、未計算を健全性評価済みへ混同する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void PendingBmsonEncodingOnlyMaintenance_IsPlaceholder()
    {
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Library\song.bmson",
            Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Sha256 = new string('c', 64)
        };
        song = song with { ResourceHealthMaintenanceSnapshot = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = song.Path, hash = song.Md5, encoding = "utf-8" }) };

        ChartFile chart = (song);
        ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.GetResourceHealthSnapshot(chart);

        Assert.IsNotNull(info);
        Assert.AreEqual(song.Md5, info.Hash);
        Assert.AreEqual(song.Path, info.Path);
        Assert.IsFalse(song.ResourceHealthMaintenanceSnapshot.IsInformationChecked);
        Assert.IsFalse(info.IsInformationChecked);
        Assert.IsNull(info.WavFilesDefined);
        Assert.IsNull(info.BgaFilesDefined);
        Assert.IsNull(info.MovieFilesDefined);
        Assert.IsNull(chart.Resources);
    }

    /// <summary>
    /// 共通Bmsonの音声・画像・動画・stagefile参照から定義と不足件数を求め、種類別の参照欠落を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_ProjectionOnlyBmsonUsesChartResources()
    {
        using var caseWorkspace8 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace8.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string chartPath = Path.Combine(tempDirectoryPath, "chart.bmson");
        try
        {
            var chart = new ChartFile(kind: ChartFileKind.Bmson, path: chartPath, md5: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", sha256: new string('c', 64), title: "Title", rawTitle: "Title", artist: "Artist", genre: string.Empty, folder: "Folder", tag: string.Empty, levelText: string.Empty, level: null, mode: null, chartInfo: null, resources: TestChartResources.Create(["missing.wav"], ["missing.png", "missing.mp4"], "stage.png"), stagefile: "stage.png");

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart);

            Assert.IsNotNull(info);
            Assert.AreEqual("utf-8", info.Encoding);
            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(0, info.WavFilesExisting);
            Assert.AreEqual(1, info.BgaFilesDefined);
            Assert.AreEqual(0, info.BgaFilesExisting);
            Assert.AreEqual(1, info.MovieFilesDefined);
            Assert.AreEqual(0, info.MovieFilesExisting);
            Assert.AreEqual(true, info.StagefileDefined);
            Assert.AreEqual(false, info.StagefileExisting);
        }
        finally
        {
            Directory.Delete(tempDirectoryPath, recursive: true);
        }
    }

    /// <summary>実BMSONの3役割で非空不正/親参照を定義あり・既存なしと対応する不足警告へ投影します。同一contextで対象外→無効→対象外を評価し、未指定/null/空とのキャッシュ混同を検出します。</summary>
    [TestMethod]
    [DataRow("eyecatch_image")]
    [DataRow("banner_image")]
    [DataRow("back_image")]
    public void BuildResourceHealthSnapshot_BmsonOptionalImagesDistinguishAbsentAndInvalidReferences(string field)
    {
        using var caseWorkspace9 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(caseWorkspace9.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(directory, [], [], []);
            var context = new ResourceHealthLookupContext(cache);
            // null要素はプロパティ省略、文字列nullはJSONの明示null。NULは有効JSONのエスケープで渡します。
            foreach (string? value in new string?[] { null, "null", "\"\"", "\"../image.png\"", "\"bad\\u0000.png\"", "\"\"", "null", null })
            {
                bool defined = value is not (null or "null" or "\"\"");
                string json = "{\"info\":{" + (value == null ? "" : "\"" + field + "\":" + value) + "},\"sound_channels\":[]}";
                ChartFile chart = BmsonChartFileParser.ParseSnapshot(new ChartFileSnapshot(Path.Combine(directory, "chart.bmson"),
                    Encoding.UTF8.GetBytes(json), DateTime.UtcNow, "md5", "sha256"));
                ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
                Assert.AreEqual(defined && field == "eyecatch_image", info.StagefileDefined);
                Assert.AreEqual(defined && field == "banner_image", info.BannerDefined);
                Assert.AreEqual(defined && field == "back_image", info.BackbmpDefined);
                bool? existing = field switch
                {
                    "eyecatch_image" => info.StagefileExisting,
                    "banner_image" => info.BannerExisting,
                    _ => info.BackbmpExisting
                };
                Assert.AreEqual(defined ? false : (bool?)null, existing);
                IReadOnlyList<ChartWarning> warnings = BmsLibraryMaintenanceService.BuildResourceHealthWarnings(info);
                Assert.AreEqual(defined ? 1 : 0, warnings.Count);
                if (defined)
                {
                    ChartWarningKind expected = field switch
                    {
                        "eyecatch_image" => ChartWarningKind.ResourceStagefileMissing,
                        "banner_image" => ChartWarningKind.ResourceBannerMissing,
                        _ => ChartWarningKind.ResourceBackbmpMissing
                    };
                    Assert.AreEqual(expected, warnings.Single().Kind);
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>同じフォルダの二譜面が空白だけの名前の有無で異なる資源集合を持つ場合、評価順にかかわらず存在結果を共有せず、空白だけのキーを捨てた集合署名を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BuildResourceHealthSnapshot_ResourceSetCacheKeepsBlankNameKeysDistinct(bool reverse)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace.RootDirectory, "blank-signature");
        Directory.CreateDirectory(root);
        string[] assets = [Path.Combine(root, "\u3000.bmp"), Path.Combine(root, "bg.bmp")];
        foreach (string asset in assets) { File.WriteAllBytes(asset, []); }
        var blank = ChartResourceReference.Parse("\u3000.bmp", ChartResourceKind.Image);
        var background = ChartResourceReference.Parse("bg.bmp", ChartResourceKind.Image);
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [Path.Combine(root, "both.bms"), Path.Combine(root, "background.bms")], [], assets, []);
        var context = new ResourceHealthLookupContext(LibraryResourceIndex.CreateFromScanResult(scan).DirectoryLookupCache);
        (string Name, ImmutableList<ChartResourceReference> Resources, int Expected)[] charts =
        [
            ("both.bms", [blank, background], 2),
            ("background.bms", [background], 1)
        ];
        if (reverse) { Array.Reverse(charts); }

        foreach ((string? name, ImmutableList<ChartResourceReference>? references, int expected) in charts)
        {
            ChartFile chart = ChartTestValues.Empty() with { Path = Path.Combine(root, name), Resources = references };
            ResourceHealthMaintenanceSnapshot result = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
            Assert.AreEqual(expected, result.BgaFilesDefined, name);
            Assert.AreEqual(expected, result.BgaFilesExisting, name);
        }
        Assert.AreEqual(2, context.ResourceHealthSetCacheEntryCount);
    }

    /// <summary>
    /// 同じ画像名をstagefileとbannerへ入れ替えた二譜面は役割ごとに存在判定を返し、役割を捨てたキャッシュ共有を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_ResourceSetCacheKeepsOptionalImageRolesDistinct()
    {
        using var caseWorkspace10 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace10.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        try
        {
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(
                tempDirectoryPath,
                [],
                [ChartResourceKeyHash.GetLookupHash("stage")],
                []);
            var lookupContext = new ResourceHealthLookupContext(cache);
            ChartFile first = CreateProjectionOnlyBmsChart(
                Path.Combine(tempDirectoryPath, "first.bms"),
                md5: "11111111111111111111111111111111",
                stagefile: "stage.png",
                banner: "missing.png");
            ChartFile second = CreateProjectionOnlyBmsChart(
                Path.Combine(tempDirectoryPath, "second.bms"),
                md5: "22222222222222222222222222222222",
                stagefile: "missing.png",
                banner: "stage.png");

            ResourceHealthMaintenanceSnapshot firstInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(first, lookupContext);
            ResourceHealthMaintenanceSnapshot secondInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(second, lookupContext);

            Assert.AreEqual(true, firstInfo.StagefileDefined);
            Assert.AreEqual(true, firstInfo.StagefileExisting);
            Assert.AreEqual(true, firstInfo.BannerDefined);
            Assert.AreEqual(false, firstInfo.BannerExisting);
            Assert.AreEqual(true, secondInfo.StagefileDefined);
            Assert.AreEqual(false, secondInfo.StagefileExisting);
            Assert.AreEqual(true, secondInfo.BannerDefined);
            Assert.AreEqual(true, secondInfo.BannerExisting);
            Assert.AreEqual(2, lookupContext.ResourceHealthSetCacheEntryCount);
        }
        finally
        {
            Directory.Delete(tempDirectoryPath, recursive: true);
        }
    }

    /// <summary>
    /// lookup hashが衝突する既存・不足資源を実ファイルで区別し、二参照集合の定義・存在件数を別結果に保って衝突によるキャッシュ混同を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_ResourceSetCacheDoesNotMergeHashCollisions()
    {
        using var caseWorkspace11 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace11.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        try
        {
            const string ExistingResource = "res_xf2a7hbc7_";
            const string MissingResource = "res_0ltou99kgv";
            Assert.AreEqual(ChartResourceKeyHash.GetLookupHash(ExistingResource), ChartResourceKeyHash.GetLookupHash(MissingResource));
            File.WriteAllText(Path.Combine(tempDirectoryPath, ExistingResource + ".wav"), string.Empty);

            var lookupContext = new ResourceHealthLookupContext(null);
            ChartFile first = CreateProjectionOnlyBmsChart(
                Path.Combine(tempDirectoryPath, "first.bms"),
                md5: "11111111111111111111111111111111",
                audioResourcePaths: [ExistingResource + ".wav"]);
            ChartFile second = CreateProjectionOnlyBmsChart(
                Path.Combine(tempDirectoryPath, "second.bms"),
                md5: "22222222222222222222222222222222",
                audioResourcePaths: [ExistingResource + ".wav", MissingResource + ".wav"]);

            ResourceHealthMaintenanceSnapshot firstInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(first, lookupContext);
            ResourceHealthMaintenanceSnapshot secondInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(second, lookupContext);

            Assert.AreEqual(1, firstInfo.WavFilesDefined);
            Assert.AreEqual(1, firstInfo.WavFilesExisting);
            Assert.AreEqual(2, secondInfo.WavFilesDefined);
            Assert.AreEqual(1, secondInfo.WavFilesExisting);
            Assert.AreEqual(2, lookupContext.ResourceHealthSetCacheEntryCount);
        }
        finally
        {
            Directory.Delete(tempDirectoryPath, recursive: true);
        }
    }

    /// <summary>
    /// 保守未取得のBmsonを無視指定すると変更結果へ無視状態を持たせ、未取得を理由に無視要求を落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    public void SetChartResourceWarningsIgnored_ChartBmsonPlaceholderAttachesMaintenanceInfoToSourceSong()
    {
        var service = new BmsLibraryMaintenanceService();
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Library\song.bmson",
            Md5 = "cccccccccccccccccccccccccccccccc",
            Sha256 = new string('d', 64)
        };

        ChartFile chart = (song);
        List<ChartFile> changes = service.SetChartResourceWarningsIgnored([chart], unset: false);

        Assert.AreEqual(1, changes.Count);
        Assert.IsTrue(changes[0].ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
    }

    /// <summary>
    /// 文字コードだけのBmsonに無視を指定すると現在参照の定義・不足件数も求め、無視状態とともに変更結果へ反映して未評価のまま保存する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void SetChartResourceWarningsIgnored_ChartBmsonAttachesComputedMaintenanceInfoToSourceSong()
    {
        var service = new BmsLibraryMaintenanceService();
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Library\chart.bmson",
            Md5 = "dddddddddddddddddddddddddddddddd",
            Sha256 = new string('e', 64),
            Resources = TestChartResources.Create(["missing.wav"])
        };
        song = song with { ResourceHealthMaintenanceSnapshot = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = song.Path, hash = song.Md5, encoding = "utf-8" }) };
        ChartFile chart = (song);

        List<ChartFile> changes = service.SetChartResourceWarningsIgnored([chart], unset: false);

        Assert.AreEqual(1, changes.Count);
        Assert.AreEqual(1, changes[0].ResourceHealthMaintenanceSnapshot.WavFilesDefined);
        Assert.AreEqual(0, changes[0].ResourceHealthMaintenanceSnapshot.WavFilesExisting);
        Assert.IsTrue(changes[0].ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
    }

    /// <summary>
    /// 古いハッシュの保守値に無視指定すると現在ハッシュと不足件数へ再評価し、古い健全性値の誤再利用を検出する。
    /// </summary>
    [TestMethod]
    public void SetChartResourceWarningsIgnored_ChartBmsonReplacesStaleMaintenanceHash()
    {
        var service = new BmsLibraryMaintenanceService();
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Library\chart.bmson",
            Md5 = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
            Sha256 = new string('f', 64),
            Resources = TestChartResources.Create(["missing.wav"])
        };
        song = song with { ResourceHealthMaintenanceSnapshot = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = song.Path, hash = "ffffffffffffffffffffffffffffffff", encoding = "utf-8" }) };
        song = ChartFileProjection.WithMaintenance(song, song.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 1 });
        song = ChartFileProjection.WithMaintenance(song, song.ResourceHealthMaintenanceSnapshot with { WavFilesExisting = 1 });
        song = ChartFileProjection.WithMaintenance(song, song.ResourceHealthMaintenanceSnapshot with { FilesWarningIgnored = true });
        ChartFile chart = (song);

        List<ChartFile> changes = service.SetChartResourceWarningsIgnored([chart], unset: false);

        Assert.AreEqual(1, changes.Count);
        Assert.AreEqual(song.Md5, changes[0].ResourceHealthMaintenanceSnapshot.Hash);
        Assert.AreEqual(1, changes[0].ResourceHealthMaintenanceSnapshot.WavFilesDefined);
        Assert.AreEqual(0, changes[0].ResourceHealthMaintenanceSnapshot.WavFilesExisting);
        Assert.IsTrue(changes[0].ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
    }

    /// <summary>
    /// 譜面ルートの資源参照は子フォルダの同名資源と照合せず、不足を返してファイル名だけの誤一致を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_RootReferenceDoesNotMatchNestedResource()
    {
        using var caseWorkspace12 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace12.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#WAV01 foo.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(
                tempDirectoryPath,
                [ChartResourceKeyHash.GetLookupHash(@"sound\foo")],
                [],
                []);

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file, new ResourceHealthLookupContext(cache));

            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(0, info.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 子フォルダの参照はルートの同名資源と照合せず、不足を返して相対パスを捨てた誤一致を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_NestedReferenceDoesNotMatchRootResource()
    {
        using var caseWorkspace13 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace13.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#WAV01 sound\\foo.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(
                tempDirectoryPath,
                [ChartResourceKeyHash.GetLookupHash("foo")],
                [],
                []);

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file, new ResourceHealthLookupContext(cache));

            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(0, info.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// ルートの相対資源参照を同じ位置の索引キーへ照合し、存在件数を返して正しい相対参照の見落としを検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_RootReferenceMatchesRootRelativeResource()
    {
        using var caseWorkspace14 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace14.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#WAV01 foo.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(
                tempDirectoryPath,
                [ChartResourceKeyHash.GetLookupHash("foo")],
                [],
                []);

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file, new ResourceHealthLookupContext(cache));

            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(1, info.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 索引がない実FS照合でもルート参照を子フォルダの同名ファイルへ代替せず、誤った存在扱いを検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_WithoutLookupContextRootReferenceDoesNotMatchNestedResource()
    {
        using var caseWorkspace15 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace15.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        string soundDirectoryPath = Path.Combine(tempDirectoryPath, "sound");
        Directory.CreateDirectory(soundDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#WAV01 foo.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        File.WriteAllText(Path.Combine(soundDirectoryPath, "foo.wav"), string.Empty);
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file);

            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(0, info.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 索引がない実FS照合でも子フォルダ参照をルートの同名ファイルへ代替せず、誤った存在扱いを検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_WithoutLookupContextNestedReferenceDoesNotMatchRootResource()
    {
        using var caseWorkspace16 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace16.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#WAV01 sound\\foo.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        File.WriteAllText(Path.Combine(tempDirectoryPath, "foo.wav"), string.Empty);
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file);

            Assert.AreEqual(1, info.WavFilesDefined);
            Assert.AreEqual(0, info.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 参照未取得のBMS実入力が消失したら保守結果をnullとして返し、読取り失敗を資源ゼロの成功へ読み替える誤りを検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_MissingBmsFileReturnsNull()
    {
        using var caseWorkspace17 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace17.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n"
            + "#WAV01 hit.wav\r\n"
            + "#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            File.Delete(bmsFilePath);
            file = file with { Resources = null };

            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file);

            Assert.IsNull(info);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 一覧行の現在健全性投影は古い資源警告を置換して重複警告を保ち、導入先がある場合は要約の資源警告だけを抑えることで、警告の混線を検出する。
    /// </summary>
    [TestMethod]
    public void LibraryChartRow_ProjectsResourceHealthWarningsWithoutMutatingSource()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Warnings = [.. file.Warnings.Where(warning => warning.Kind != ChartWarningKind.DuplicateChart), ChartWarning.Create(ChartWarningKind.DuplicateChart)] };
        file = file with { Warnings = [.. file.Warnings.Where(warning => warning.Kind != ChartWarningKind.ResourceWavMissing), ChartWarning.CreateResourceHealth(ChartWarningKind.ResourceWavMissing, 50, 1, 2)] };
        var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, BgaFilesDefined = 4, BgaFilesExisting = 3 };
        file = ChartFileProjection.WithMaintenance(file, info);
        var row = LibraryChartRow.FromChartFile(file);
        row.SetResourceHealthProjectionProvider(_ => new ResourceHealthWarningProjection(1, BmsLibraryMaintenanceService.BuildResourceHealthWarnings(info), isIgnored: false));

        StringAssert.Contains(row.WarningDigestText, Resources.WarningDigest_DuplicateChart);
        StringAssert.Contains(row.WarningDigestText, Resources.WarningDigest_ResourceMissing);
        StringAssert.Contains(row.WarningTooltipText, "BGA");
        Assert.IsFalse(row.WarningTooltipText.Contains("stale resource warning"));

        row.SetChartTransientStateProvider((chart, _) => ChartFileTransientState.FromInstallDestinationState(
            ChartFileProjection.WithPackageState(
                chart,
                @"C:\Installed",
                string.Empty,
                string.Empty,
                []),
            forceInstallDestinationProjection: true));
        Assert.IsFalse(row.WarningDigestText.Contains(Resources.WarningDigest_ResourceMissing));
        StringAssert.Contains(row.WarningDigestText, Resources.WarningDigest_DuplicateChart);
        StringAssert.Contains(row.WarningTooltipText, "BGA");
    }

    /// <summary>
    /// 正常な現在資源投影を一覧行へ渡すと古い不足警告を要約・tooltipから除き、旧警告の表示残存を検出する。
    /// </summary>
    [TestMethod]
    public void LibraryChartRow_ResourceProjectionSuppressesStaleSourceResourceWarnings()
    {

        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Warnings = [.. file.Warnings.Where(warning => warning.Kind != ChartWarningKind.ResourceWavMissing), ChartWarning.CreateResourceHealth(ChartWarningKind.ResourceWavMissing, 50, 1, 2)] };
        file = ChartFileProjection.WithMaintenance(file, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, WavFilesDefined = 2, WavFilesExisting = 2 });
        var row = LibraryChartRow.FromChartFile(file);
        row.SetResourceHealthProjectionProvider(_ => ResourceHealthWarningProjection.Empty);

        Assert.AreEqual(string.Empty, row.WarningDigestText);
        Assert.IsFalse(row.WarningTooltipText.Contains("pending resource warning"));
    }

    /// <summary>
    /// 不足のある所持譜面を無視指定の有無で有効・除外対象へ分け、対象ごとの投影も一致させて無視状態の混線を検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_GroupsActiveAndIgnoredWithoutMutatingWarnings()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile active = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        active = active with { Path = @"C:\Library\active.bms" };
        active = ChartFileProjection.WithMaintenance(active, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = active.Path, Hash = active.Md5, WavFilesDefined = 2, WavFilesExisting = 1, FilesWarningIgnored = false });
        ChartFile ignored = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        ignored = ignored with { Path = @"C:\Library\ignored.bms" };
        ignored = ChartFileProjection.WithMaintenance(ignored, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = ignored.Path, Hash = ignored.Md5, BgaFilesDefined = 2, BgaFilesExisting = 1, FilesWarningIgnored = true });

        ChartFile activeChart = (active);
        ChartFile ignoredChart = (ignored);
        var snapshot = ResourceHealthIndexSnapshot.Build([activeChart, ignoredChart], service, version: 3);

        CollectionAssert.AreEqual(new[] { activeChart.Path }, snapshot.ActiveTargets.Select(reference => reference.Path).ToArray());
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, snapshot.IgnoredTargets.Select(reference => reference.Path).ToArray());
        Assert.IsTrue(snapshot.GetProjection(activeChart).HasIssues);
        Assert.IsFalse(snapshot.GetProjection(activeChart).IsIgnored);
        Assert.IsTrue(snapshot.GetProjection(ignoredChart).IsIgnored);
    }

    /// <summary>
    /// LR2互換警告だけの譜面は資源不足の有効・除外対象へ含めず、異なる警告責務の混同を検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_DoesNotTreatLr2CompatibilityWarningsAsResourceTargets()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Path = @"C:\Library\active.bms" };
        file = ChartFileProjection.WithMaintenance(file, new ResourceHealthMaintenanceSnapshot
        {
            Origin = MaintenanceInfoOrigin.Calculated,
            Path = file.Path,
            Hash = file.Md5,
            Lr2WarningFlags = (int)(Lr2CompatibilityWarningFlags.PathTooLong
                | Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported)
        });
        ChartFile chart = (file);

        var snapshot = ResourceHealthIndexSnapshot.Build([chart], service, version: 4);

        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2PathTooLong));
        Assert.IsTrue(file.Warnings.Any(warning => warning.Kind == ChartWarningKind.Lr2ResourcePathUnsupported));
        Assert.AreEqual(0, snapshot.ActiveTargets.Count);
        Assert.AreEqual(0, snapshot.IgnoredTargets.Count);
        Assert.IsFalse(snapshot.GetProjection(chart).HasIssues);
    }

    /// <summary>
    /// 共通Bmsonの保存済み音声不足を資源索引の有効対象と警告投影へ反映し、形式片側の対象欠落を検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_BuildsBmsonTargetFromChartFile()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Library\chart.bmson",
            Md5 = "cccccccccccccccccccccccccccccccc",
            Sha256 = new string('c', 64)
        };
        song = song with { ResourceHealthMaintenanceSnapshot = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = song.Path, hash = song.Md5, encoding = "utf-8" }) };
        song = ChartFileProjection.WithMaintenance(song, song.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 3 });
        song = ChartFileProjection.WithMaintenance(song, song.ResourceHealthMaintenanceSnapshot with { WavFilesExisting = 1 });
        ChartFile chart = (song);

        var snapshot = ResourceHealthIndexSnapshot.Build([chart], service, version: 5);

        CollectionAssert.AreEqual(new[] { chart.Path }, snapshot.ActiveTargets.Select(reference => reference.Path).ToArray());
        Assert.IsTrue(snapshot.GetProjection(chart).HasIssues);
        Assert.IsTrue(snapshot.GetProjection(chart).Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
    }

    /// <summary>
    /// 読めない譜面は窓口へ出さず、並列度2の読取りでも全件の件数と、対象の入力順に並べた先頭5件の標本を結果へ集め、
    /// 読める譜面の評価を続ける。読取りスレッドが窓口を使う誤り、完了順やパス順で標本を並べる誤り、件数の取りこぼしを検出する。
    /// </summary>
    /// <remarks>完了順の逆転を決定的に作れないため、並列の読取りを繰り返して確率的に確かめ、並べ直しは静的レビューで確認する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_CollectsReadFailuresInInputOrderWithoutDialogs()
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string readablePath = Path.Combine(root, "readable.bms");
            File.WriteAllText(readablePath, "#TITLE readable\n#00111:01\n", new UTF8Encoding(false));
            ChartFile readable = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(readablePath));
            // パスの辞書順は入力順の逆になり、パス順に並べ替える誤りを標本の順で検出する。
            ChartFile Missing(int index) => BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(
                Path.Combine(root, "missing", (char)('z' - index) + "-" + index + ".bms"),
                Encoding.ASCII.GetBytes("#TITLE missing\n"), DateTime.UnixEpoch, "md5-" + index, "sha256-" + index));
            List<ChartFile> missing = [.. Enumerable.Range(0, 12).Select(Missing)];
            List<ChartFile> charts = [.. missing.Take(6), readable, .. missing.Skip(6)];
            var service = new BmsLibraryMaintenanceService(1, readerDegreeOverride: 2);
            CatalogMaintenanceWriteReceipt Write(CatalogMaintenanceWriteRequest request) =>
                new(true, request.MaintenanceInfos.Count, request.SongMetadataUpdates.Count, 0, 0);

            for (int attempt = 0; attempt < 20; attempt++)
            {
                var failures = new MaintenanceReadFailureCollector();
                MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(charts, MaintenanceEvaluationKind.NewAnalysis, Write, readFailures: failures);

                Assert.AreEqual(2, result.ReaderDegree, "並列の読取りで検証する。");
                Assert.AreSame(failures, result.ReadFailures);
                Assert.AreEqual(12, failures.Count, "件数は全件を数える。");
                IReadOnlyList<MaintenanceReadFailure> samples = failures.Samples;
                CollectionAssert.AreEqual(
                    missing.Take(MaintenanceReadFailureCollector.MaximumSampleCount).Select(chart => chart.Path).ToArray(),
                    samples.Select(sample => sample.Path).ToArray(), "標本は対象の入力順の先頭5件。");
                foreach (MaintenanceReadFailure sample in samples)
                {
                    Exception? expected = null;
                    try { ChartFileContentReader.ReadBuffer(sample.Path); }
                    catch (Exception exception) { expected = exception; }
                    Assert.IsNotNull(expected, "存在しない譜面の読取りは失敗する。");
                    Assert.AreEqual(expected.GetType().FullName, sample.ExceptionType);
                    Assert.AreEqual(expected.Message, sample.Message);
                }
                Assert.AreEqual(13, result.CheckedFileCount);
                Assert.IsTrue(result.ChangedCharts.Any(chart => chart.Path == readablePath), "読めない対象の後も、読める対象の評価を続ける。");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// 文字化けしたBOM付きBMSを明示保守の自動判定で保存し直し、現在値・DB原文の欠落やdigest・利用者列・CP932資源の変更を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsEncodingMaintenanceDoesNotMutateDigest()
    {

        var service = new BmsLibraryMaintenanceService(1);
        using var caseWorkspace18 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace18.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#TITLE 保守する曲\r\n#SUBTITLE 副題\r\n#ARTIST 保守作者\r\n#SUBARTIST 共同作者\r\n#GENRE 音楽\r\n#WAV01 sub\\é.wav\r\n#00111:01\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath), new BmsEncodingDetectionResult("unknown", BmsEncodingDetectionOutcome.Unknown, false, null));
            Assert.AreNotEqual("保守する曲", bmsFile.RawTitle);
            bmsFile = bmsFile with { Favorite = 3, AddDate = 12345, Tag = "keep-user-tag" };
            Directory.CreateDirectory(Path.Combine(tempDirectoryPath, "sub"));
            File.WriteAllBytes(Path.Combine(tempDirectoryPath, "sub", "é.wav"), [1]);
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, new ResourceHealthMaintenanceSnapshot { Path = bmsFile.Path, Hash = bmsFile.Md5, Origin = MaintenanceInfoOrigin.Placeholder });
            string originalMd5 = bmsFile.Md5;
            string originalSha256 = bmsFile.Sha256;
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BgaFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { MovieFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { StagefileDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BackbmpDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BannerDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { Encoding = null });
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
                songDb.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(bmsFile), typeof(LR2SongDB.song));
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath),
                new ResourceHealthLookupContext(null));
            if (result.ChangedCharts.Any(chart => chart.Path == bmsFile.Path)) { bmsFile = result.ChangedCharts.Single(chart => chart.Path == bmsFile.Path); }

            Assert.AreEqual(1, result.MissingEncodingTargetCount);
            Assert.AreEqual(originalMd5, bmsFile.Md5);
            Assert.AreEqual(originalSha256, bmsFile.Sha256);
            Assert.AreEqual("保守する曲", bmsFile.RawTitle);
            Assert.AreEqual("保守する曲 副題", bmsFile.Title);
            Assert.AreEqual("保守作者 共同作者", bmsFile.Artist);
            Assert.AreEqual("utf-8", bmsFile.EncodingName);
            Assert.AreEqual(1, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(1, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(3, bmsFile.Favorite);
            Assert.AreEqual(12345, bmsFile.AddDate);
            Assert.AreEqual("keep-user-tag", bmsFile.Tag);
            using LR2SongDBExtended verify = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
            LR2SongDB.song row = verify.Table<LR2SongDB.song>().Single();
            Assert.AreEqual("保守する曲", row.title);
            Assert.AreEqual("副題", row.subtitle);
            Assert.AreEqual("保守作者", row.artist);
            Assert.AreEqual("共同作者", row.subartist);
            Assert.AreEqual("音楽", row.genre);
            Assert.AreEqual(originalMd5, row.hash);
            Assert.AreEqual(3, row.favorite);
            Assert.AreEqual(12345, row.adddate);
            Assert.AreEqual("keep-user-tag", row.tag);
            Assert.AreEqual("utf-8", verify.Table<LR2SongDBExtended.maintenance>().Single().encoding);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 健全性差分のhash変更・改善・追加・重複入力・削除を現在索引へ局所反映し、対象外の無視状態と旧snapshotを保持して、古いhash残存や二重登録を検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_ApplyDeltaUpdatesOnlyAffectedTargets()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile active = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        active = active with { Path = @"C:\Library\active.bms" };
        active = ChartFileProjection.WithMaintenance(active, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = active.Path, Hash = active.Md5, WavFilesDefined = 2, WavFilesExisting = 1, FilesWarningIgnored = false });
        ChartFile ignored = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        ignored = ignored with { Path = @"C:\Library\ignored.bms" };
        ignored = ChartFileProjection.WithMaintenance(ignored, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = ignored.Path, Hash = ignored.Md5, BgaFilesDefined = 2, BgaFilesExisting = 1, FilesWarningIgnored = true });
        ChartFile activeChart = (active);
        ChartFile ignoredChart = (ignored);
        var snapshot = ResourceHealthIndexSnapshot.Build([activeChart, ignoredChart], service, version: 1);
        var duplicateBuild = ResourceHealthIndexSnapshot.Build([activeChart, activeChart], service, version: 0);

        Assert.AreEqual(1, duplicateBuild.TargetCount);
        CollectionAssert.AreEqual(new[] { activeChart.Path }, duplicateBuild.ActiveTargets.Select(reference => reference.Path).ToArray());

        ChartFile rehashed = CreateFile("dddddddddddddddddddddddddddddddd");
        rehashed = rehashed with { Path = active.Path };
        rehashed = ChartFileProjection.WithMaintenance(rehashed, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = rehashed.Path, Hash = rehashed.Md5, WavFilesDefined = 2, WavFilesExisting = 1, FilesWarningIgnored = false });
        ChartFile rehashedChart = (rehashed);
        ResourceHealthIndexSnapshot afterRehash = snapshot.ApplyDelta([rehashedChart], null, service, version: 2);

        Assert.AreEqual(2, afterRehash.TargetCount);
        Assert.IsFalse(afterRehash.GetProjection(activeChart).HasIssues);
        Assert.IsTrue(afterRehash.GetProjection(rehashedChart).HasIssues);
        CollectionAssert.AreEqual(new[] { rehashedChart.Path }, afterRehash.ActiveTargets.Select(reference => reference.Path).ToArray());
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, afterRehash.IgnoredTargets.Select(reference => reference.Path).ToArray());

        ChartFile initialActiveChart = activeChart;
        active = ChartFileProjection.WithMaintenance(active, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = active.Path, Hash = active.Md5, WavFilesDefined = 2, WavFilesExisting = 2 });
        activeChart = (active);
        ResourceHealthIndexSnapshot afterFix = snapshot.ApplyDelta([activeChart], null, service, version: 2);

        Assert.AreEqual(2, afterFix.TargetCount);
        Assert.IsFalse(afterFix.GetProjection(activeChart).HasIssues);
        Assert.AreEqual(0, afterFix.ActiveTargets.Count);
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, afterFix.IgnoredTargets.Select(reference => reference.Path).ToArray());

        ResourceHealthIndexSnapshot afterHealthyRemove = afterFix.ApplyDelta(null, [activeChart], service, version: 3);

        Assert.AreEqual(1, afterHealthyRemove.TargetCount);
        Assert.IsFalse(afterHealthyRemove.GetProjection(activeChart).HasIssues);
        Assert.AreEqual(0, afterHealthyRemove.ActiveTargets.Count);
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, afterHealthyRemove.IgnoredTargets.Select(reference => reference.Path).ToArray());

        ChartFile added = CreateFile("cccccccccccccccccccccccccccccccc");
        added = added with { Path = @"C:\Library\added.bms" };
        added = ChartFileProjection.WithMaintenance(added, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = added.Path, Hash = added.Md5, BgaFilesDefined = 4, BgaFilesExisting = 3, FilesWarningIgnored = false });
        ChartFile addedChart = (added);
        ResourceHealthIndexSnapshot afterAdd = afterFix.ApplyDelta([addedChart], null, service, version: 3);

        Assert.AreEqual(3, afterAdd.TargetCount);
        Assert.IsTrue(afterAdd.GetProjection(addedChart).HasIssues);
        CollectionAssert.AreEqual(new[] { addedChart.Path }, afterAdd.ActiveTargets.Select(reference => reference.Path).ToArray());
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, afterAdd.IgnoredTargets.Select(reference => reference.Path).ToArray());

        ResourceHealthIndexSnapshot afterDuplicateUpdate = afterAdd.ApplyDelta([addedChart, addedChart], null, service, version: 4);

        Assert.AreEqual(3, afterDuplicateUpdate.TargetCount);
        CollectionAssert.AreEqual(new[] { addedChart.Path }, afterDuplicateUpdate.ActiveTargets.Select(reference => reference.Path).ToArray());
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, afterDuplicateUpdate.IgnoredTargets.Select(reference => reference.Path).ToArray());

        ResourceHealthIndexSnapshot afterRemove = afterDuplicateUpdate.ApplyDelta([ignoredChart], [ignoredChart], service, version: 5);

        Assert.AreEqual(2, afterRemove.TargetCount);
        Assert.IsFalse(afterRemove.GetProjection(ignoredChart).HasIssues);
        CollectionAssert.AreEqual(new[] { addedChart.Path }, afterRemove.ActiveTargets.Select(reference => reference.Path).ToArray());
        Assert.AreEqual(0, afterRemove.IgnoredTargets.Count);

        Assert.AreEqual(2, snapshot.TargetCount);
        CollectionAssert.AreEqual(new[] { initialActiveChart.Path }, snapshot.ActiveTargets.Select(reference => reference.Path).ToArray());
        CollectionAssert.AreEqual(new[] { ignoredChart.Path }, snapshot.IgnoredTargets.Select(reference => reference.Path).ToArray());
        Assert.IsTrue(snapshot.GetProjection(initialActiveChart).HasIssues);
        Assert.IsTrue(snapshot.GetProjection(ignoredChart).HasIssues);
    }
    /// <summary>
    /// 警告・無視対象を入替える局所差分でも未変更対象の表示順と旧snapshotの警告・件数を保持し、差分による順序崩れや過去結果の書換えを検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_PreservesWarningOrderAndOldSnapshotAcrossLocalDelta()
    {

        var service = new BmsLibraryMaintenanceService();
        const string activeAPath = @"C:\Library\active-a.bms";
        const string activeUnchangedPath = @"C:\Library\active-unchanged.bms";
        const string activeBPath = @"C:\Library\active-b.bms";
        const string activeCPath = @"C:\Library\active-c.bms";
        const string ignoredAPath = @"C:\Library\ignored-a.bms";
        const string ignoredUnchangedPath = @"C:\Library\ignored-unchanged.bms";
        const string ignoredBPath = @"C:\Library\ignored-b.bms";

        ChartFile activeA = CreateResourceHealthChart(
            activeAPath,
            new string('a', 32),
            wavFilesDefined: 2,
            wavFilesExisting: 1);
        ChartFile activeUnchanged = CreateResourceHealthChart(
            activeUnchangedPath,
            new string('b', 32),
            wavFilesDefined: 2,
            wavFilesExisting: 1);
        ChartFile activeB = CreateResourceHealthChart(
            activeBPath,
            new string('c', 32),
            bgaFilesDefined: 2,
            bgaFilesExisting: 1);
        ChartFile activeC = CreateResourceHealthChart(
            activeCPath,
            new string('d', 32),
            movieFilesDefined: 2,
            movieFilesExisting: 1);
        ChartFile ignoredA = CreateResourceHealthChart(
            ignoredAPath,
            new string('e', 32),
            wavFilesDefined: 2,
            wavFilesExisting: 1,
            isIgnored: true);
        ChartFile ignoredUnchanged = CreateResourceHealthChart(
            ignoredUnchangedPath,
            new string('f', 32),
            bgaFilesDefined: 2,
            bgaFilesExisting: 1,
            isIgnored: true);
        ChartFile ignoredB = CreateResourceHealthChart(
            ignoredBPath,
            new string('1', 32),
            bgaFilesDefined: 2,
            bgaFilesExisting: 1,
            isIgnored: true);

        var initial = ResourceHealthIndexSnapshot.Build(
            [activeA, activeUnchanged, activeB, activeC, ignoredA, ignoredUnchanged, ignoredB],
            service,
            version: 10);

        ChartFile activeCUpdated = CreateResourceHealthChart(
            activeCPath,
            new string('d', 32),
            movieFilesDefined: 3,
            movieFilesExisting: 1);
        ChartFile ignoredAUpdated = CreateResourceHealthChart(
            ignoredAPath,
            new string('e', 32),
            wavFilesDefined: 3,
            wavFilesExisting: 1);
        ChartFile ignoredBHealthy = CreateResourceHealthChart(
            ignoredBPath,
            new string('1', 32),
            bgaFilesDefined: 2,
            bgaFilesExisting: 2,
            isIgnored: true);
        ChartFile activeBUpdated = CreateResourceHealthChart(
            activeBPath,
            new string('c', 32),
            bgaFilesDefined: 3,
            bgaFilesExisting: 1,
            isIgnored: true);
        ChartFile added = CreateResourceHealthChart(
            @"C:\Library\added.bms",
            new string('2', 32),
            wavFilesDefined: 2,
            wavFilesExisting: 1);

        ResourceHealthIndexSnapshot updated = initial.ApplyDelta(
            [activeCUpdated, ignoredAUpdated, ignoredBHealthy, activeBUpdated, added],
            null,
            service,
            version: 11);

        CollectionAssert.AreEqual(
            new[] { activeAPath, activeUnchangedPath, activeCPath, ignoredAPath, @"C:\Library\added.bms" },
            updated.ActiveTargets.Select(chart => chart.Path).ToArray());
        CollectionAssert.AreEqual(
            new[] { ignoredUnchangedPath, activeBPath },
            updated.IgnoredTargets.Select(chart => chart.Path).ToArray());
        Assert.AreEqual(8, updated.TargetCount);
        Assert.IsFalse(updated.GetProjection(ignoredBHealthy).HasIssues);
        Assert.IsTrue(updated.GetProjection(activeCUpdated).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        Assert.IsTrue(updated.GetProjection(ignoredAUpdated).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        Assert.IsTrue(updated.GetProjection(activeBUpdated).IsIgnored);

        CollectionAssert.AreEqual(
            new[] { activeAPath, activeUnchangedPath, activeBPath, activeCPath },
            initial.ActiveTargets.Select(chart => chart.Path).ToArray());
        CollectionAssert.AreEqual(
            new[] { ignoredAPath, ignoredUnchangedPath, ignoredBPath },
            initial.IgnoredTargets.Select(chart => chart.Path).ToArray());
        Assert.AreEqual(7, initial.TargetCount);
        Assert.IsTrue(initial.GetProjection(activeC).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        Assert.IsTrue(initial.GetProjection(ignoredA).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        Assert.IsTrue(initial.GetProjection(activeB).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
    }
    /// <summary>
    /// 健全・不足の背景規模を別々に増やしても一対象差分のlookupと比較だけで表示件数・先頭を取得し、全警告列挙や全件訪問を避けることを確認する。cold列挙を正対照として全件走査の観測漏れを検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_LocalDeltaSharesUnchangedSequenceAndProjectionStorage()
    {

        var service = new BmsLibraryMaintenanceService();
        (int HealthyBackground, int WarningBackground)[] backgrounds =
        [
            (16, 16),
            (128, 16),
            (16, 128)
        ];
        List<(
            int HealthyBackground,
            int WarningBackground,
            int EntryLookups,
            int Comparisons,
            int EntryVisits)> observations = [];

        foreach ((int healthyBackgroundCount, int warningBackgroundCount) in backgrounds)
        {
            List<ChartFile> targets = [];
            for (int index = 0; index < warningBackgroundCount; index++)
            {
                targets.Add(CreateResourceHealthChart(
                    $@"C:\Library\warning-background-{warningBackgroundCount}-{index}.bms",
                    index.ToString("x8") + new string('0', 24),
                    wavFilesDefined: 2,
                    wavFilesExisting: 1,
                    isIgnored: index % 2 == 0));
            }
            ChartFile updated = CreateResourceHealthChart(
                $@"C:\Library\updated-{healthyBackgroundCount}-{warningBackgroundCount}.bms",
                new string('a', 32),
                wavFilesDefined: 2,
                wavFilesExisting: 1);
            ChartFile unchanged = CreateResourceHealthChart(
                $@"C:\Library\unchanged-{healthyBackgroundCount}-{warningBackgroundCount}.bms",
                new string('b', 32),
                bgaFilesDefined: 2,
                bgaFilesExisting: 1);
            targets.Add(updated);
            targets.Add(unchanged);
            for (int index = 0; index < healthyBackgroundCount; index++)
            {
                targets.Add(CreateResourceHealthChart(
                    $@"C:\Library\healthy-background-{healthyBackgroundCount}-{index}.bms",
                    index.ToString("x8") + new string('f', 24)));
            }

            var initial = ResourceHealthIndexSnapshot.Build(targets, service, version: 20);
            List<string> storeWork = [];
            initial.StoreWorkObserver = operation => storeWork.Add(operation);
            ChartFile updatedHealthy = CreateResourceHealthChart(
                updated.Path,
                updated.Md5,
                wavFilesDefined: 2,
                wavFilesExisting: 2);
            ResourceHealthIndexSnapshot after = initial.ApplyDelta(
                [updatedHealthy],
                null,
                service,
                version: 21);

            ResourceHealthWarningProjection unchangedProjection = after.GetProjection(unchanged);
            ResourceHealthWarningProjection updatedProjection = after.GetProjection(updatedHealthy);
            int activeCount = after.ActiveTargets.Count;
            int ignoredCount = after.IgnoredTargets.Count;
            string activeFirstPath = activeCount == 0 ? string.Empty : after.ActiveTargets[0].Path;
            string ignoredFirstPath = ignoredCount == 0 ? string.Empty : after.IgnoredTargets[0].Path;
            after.StoreWorkObserver = null;
            initial.StoreWorkObserver = null;

            Assert.AreEqual(targets.Count, initial.TargetCount);
            Assert.AreEqual(initial.TargetCount, after.TargetCount);
            Assert.IsTrue(unchangedProjection.HasIssues);
            Assert.IsFalse(updatedProjection.HasIssues);
            Assert.IsTrue(activeCount > 0);
            Assert.IsTrue(ignoredCount > 0);
            Assert.IsFalse(string.IsNullOrEmpty(activeFirstPath));
            Assert.IsFalse(string.IsNullOrEmpty(ignoredFirstPath));

            int entryLookups = storeWork.Count(operation => operation == "entry_lookup");
            int enumerations = storeWork.Count(operation => operation == "warning_sequence_enumeration");
            int comparisons = storeWork.Count(operation => operation == "warning_sequence_index_comparison");
            int entryVisits = storeWork.Count(operation => operation == "warning_sequence_entry_visited");
            Assert.AreEqual(3, entryLookups);
            Assert.AreEqual(0, enumerations);
            Assert.AreEqual(1, storeWork.Count(operation => operation == "warning_sequence_remove"));
            Assert.IsTrue(comparisons > 0);
            Assert.IsTrue(comparisons < warningBackgroundCount);
            Assert.AreEqual(0, entryVisits);
            observations.Add((
                healthyBackgroundCount,
                warningBackgroundCount,
                entryLookups,
                comparisons,
                entryVisits));
        }

        Assert.IsTrue(observations.All(result => result.EntryLookups == observations[0].EntryLookups));
        Assert.IsTrue(observations.All(result => result.EntryVisits == 0));

        ChartFile coldActive = CreateResourceHealthChart(
            @"C:\Library\cold-active.bms",
            new string('c', 32),
            bgaFilesDefined: 2,
            bgaFilesExisting: 1);
        ChartFile coldIgnored = CreateResourceHealthChart(
            @"C:\Library\cold-ignored.bms",
            new string('d', 32),
            movieFilesDefined: 2,
            movieFilesExisting: 1,
            isIgnored: true);
        ChartFile coldHealthy = CreateResourceHealthChart(
            @"C:\Library\cold-healthy.bms",
            new string('e', 32));
        var cold = ResourceHealthIndexSnapshot.Build(
            [coldActive, coldIgnored, coldHealthy],
            service,
            version: 22);
        List<string> coldWork = [];
        cold.StoreWorkObserver = operation => coldWork.Add(operation);
        int coldActiveCount = cold.ActiveTargets.Count;
        int coldIgnoredCount = cold.IgnoredTargets.Count;
        LibraryChartRef[] coldActiveMaterialized = cold.ActiveTargets.ToArray();
        LibraryChartRef[] coldIgnoredMaterialized = cold.IgnoredTargets.ToArray();
        cold.StoreWorkObserver = null;

        Assert.AreEqual(coldActiveCount, coldActiveMaterialized.Length);
        Assert.AreEqual(coldIgnoredCount, coldIgnoredMaterialized.Length);
        Assert.IsTrue(coldWork.Count(operation => operation == "warning_sequence_enumeration") > 0);
        Assert.IsTrue(coldWork.Count(operation => operation == "warning_sequence_entry_visited") > 0);
    }
    /// <summary>
    /// 大小文字だけ異なる二パスを同MD5へ更新しても警告を独立に保ち、一方の再hash・削除で他方と旧snapshotを変えず、対象混同を検出する。
    /// </summary>
    [TestMethod]
    public void ResourceHealthIndexSnapshot_CaseOnlyExactPathsRemainIndependentAcrossDeltaAndRehash()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile upperInitial = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        upperInitial = upperInitial with { Path = @"C:\Library\Delta.bms" };
        upperInitial = ChartFileProjection.WithMaintenance(upperInitial, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = upperInitial.Path, Hash = upperInitial.Md5, WavFilesDefined = 2, WavFilesExisting = 1 });
        ChartFile lowerInitial = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        lowerInitial = lowerInitial with { Path = @"c:\library\delta.bms" };
        lowerInitial = ChartFileProjection.WithMaintenance(lowerInitial, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = lowerInitial.Path, Hash = lowerInitial.Md5, BgaFilesDefined = 2, BgaFilesExisting = 1 });
        ChartFile upperInitialChart = (upperInitial);
        ChartFile lowerInitialChart = (lowerInitial);
        var initial = ResourceHealthIndexSnapshot.Build(
            [upperInitialChart, lowerInitialChart],
            service,
            version: 1);

        const string sharedRehash = "cccccccccccccccccccccccccccccccc";
        ChartFile upperShared = CreateFile(sharedRehash);
        upperShared = upperShared with { Path = upperInitial.Path };
        upperShared = ChartFileProjection.WithMaintenance(upperShared, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = upperShared.Path, Hash = sharedRehash, MovieFilesDefined = 2, MovieFilesExisting = 1 });
        ChartFile lowerShared = CreateFile(sharedRehash);
        lowerShared = lowerShared with { Path = lowerInitial.Path };
        lowerShared = ChartFileProjection.WithMaintenance(lowerShared, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = lowerShared.Path, Hash = sharedRehash, BgaFilesDefined = 4, BgaFilesExisting = 2 });
        ChartFile upperSharedChart = (upperShared);
        ChartFile lowerSharedChart = (lowerShared);

        ResourceHealthIndexSnapshot bothRehashed = initial.ApplyDelta(
            [upperSharedChart, lowerSharedChart],
            null,
            service,
            version: 2);

        Assert.AreEqual(2, bothRehashed.TargetCount);
        Assert.IsTrue(bothRehashed.GetProjection(upperSharedChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));
        Assert.IsTrue(bothRehashed.GetProjection(lowerSharedChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
        Assert.IsFalse(bothRehashed.GetProjection(upperInitialChart).HasIssues);
        Assert.IsFalse(bothRehashed.GetProjection(lowerInitialChart).HasIssues);
        Assert.IsTrue(initial.GetProjection(upperInitialChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        Assert.IsTrue(initial.GetProjection(lowerInitialChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));

        ChartFile upperRehashedAgain = CreateFile("dddddddddddddddddddddddddddddddd");
        upperRehashedAgain = upperRehashedAgain with { Path = upperInitial.Path };
        upperRehashedAgain = ChartFileProjection.WithMaintenance(upperRehashedAgain, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = upperRehashedAgain.Path, Hash = upperRehashedAgain.Md5, WavFilesDefined = 3, WavFilesExisting = 1 });
        ChartFile upperRehashedAgainChart = (upperRehashedAgain);

        ResourceHealthIndexSnapshot upperUpdated = bothRehashed.ApplyDelta(
            [upperRehashedAgainChart],
            null,
            service,
            version: 3);

        Assert.AreEqual(2, upperUpdated.TargetCount);
        Assert.IsFalse(upperUpdated.GetProjection(upperSharedChart).HasIssues);
        Assert.IsTrue(upperUpdated.GetProjection(upperRehashedAgainChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        Assert.IsTrue(upperUpdated.GetProjection(lowerSharedChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
        Assert.IsTrue(bothRehashed.GetProjection(upperSharedChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceMovieMissing));

        ResourceHealthIndexSnapshot upperRemoved = upperUpdated.ApplyDelta(
            null,
            [upperRehashedAgainChart],
            service,
            version: 4);

        Assert.AreEqual(1, upperRemoved.TargetCount);
        Assert.IsFalse(upperRemoved.GetProjection(upperRehashedAgainChart).HasIssues);
        Assert.IsTrue(upperRemoved.GetProjection(lowerSharedChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceBgaMissing));
        Assert.IsTrue(upperUpdated.GetProjection(upperRehashedAgainChart).Warnings.Any(
            warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
    }

    /// <summary>
    /// 現在索引がある少数保守は差分失敗時の失効を指示し、現在索引がなければ失効だけを指示して、全件構築への不要な切替えを検出する。
    /// </summary>
    [TestMethod]
    public void MaintenanceResourceHealthDelta_InvalidatesInsteadOfFullRebuildWhenDeltaCannotApply()
    {
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        file = file with { Path = @"C:\Library\delta.bms" };
        ChartFile chart = (file);

        ResourceHealthIndexMutation currentMutation = BuildMaintenanceResourceHealthMutation(
            [chart],
            resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.DeltaOnUpdates,
            resourceHealthIndexCurrent: true,
            workflowHasUpdates: true);
        Assert.IsFalse(currentMutation.RebuildFull);
        Assert.IsFalse(currentMutation.Invalidate);
        Assert.IsTrue(currentMutation.InvalidateIfDeltaFails);
        Assert.AreEqual(1, currentMutation.UpdatedTargets.Count);

        ResourceHealthIndexMutation unavailableMutation = BuildMaintenanceResourceHealthMutation(
            [chart],
            resourceHealthIndexUpdateMode: ResourceHealthIndexUpdateMode.DeltaOnUpdates,
            resourceHealthIndexCurrent: false,
            workflowHasUpdates: true);
        Assert.IsFalse(unavailableMutation.RebuildFull);
        Assert.IsTrue(unavailableMutation.Invalidate);
        Assert.IsFalse(unavailableMutation.InvalidateIfDeltaFails);
        Assert.AreEqual(0, unavailableMutation.UpdatedTargets.Count);
    }

    /// <summary>
    /// 現在resolverのノート数でゼロノートBMSだけを選び、古い埋込み情報・未解決情報・Bmsonを採用せず、ゼロノート対象の誤分類を検出する。
    /// </summary>
    [TestMethod]
    public void GetZeroNoteCharts_FiltersOnlyZeroNoteCharts()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile zeroNoteFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        zeroNoteFile = ChartFileProjection.WithChartInfo(zeroNoteFile, new BeMusicSeeker.Models.ChartDetails { md5 = zeroNoteFile.Md5, sha256 = zeroNoteFile.Sha256, notes = 1200 });
        BeMusicSeeker.Models.ChartDetails zeroNoteInfo = CreateChartInfo(zeroNoteFile.Md5, notes: 0);
        ChartFile zeroNoteChart = (zeroNoteFile);
        ChartFile normalFile = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        normalFile = ChartFileProjection.WithChartInfo(normalFile, new BeMusicSeeker.Models.ChartDetails { md5 = normalFile.Md5, sha256 = normalFile.Sha256, notes = 0 });
        BeMusicSeeker.Models.ChartDetails normalInfo = CreateChartInfo(normalFile.Md5, notes: 1200);
        ChartFile normalChart = (normalFile);
        ChartFile missingChartInfoFile = CreateFile("dddddddddddddddddddddddddddddddd");
        missingChartInfoFile = ChartFileProjection.WithChartInfo(missingChartInfoFile, new BeMusicSeeker.Models.ChartDetails { md5 = missingChartInfoFile.Md5, sha256 = missingChartInfoFile.Sha256, notes = 0 });
        ChartFile missingChartInfoChart = (missingChartInfoFile);
        ChartFile zeroNoteBmson = CreateBmsonSong("C:\\Library\\chart.bmson", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee");
        BeMusicSeeker.Models.ChartDetails zeroNoteBmsonInfo = CreateChartInfo(zeroNoteBmson.Md5, notes: 0);
        ChartFile zeroNoteBmsonChart = (zeroNoteBmson);

        List<ChartFile> result = service.GetZeroNoteCharts(
            [zeroNoteChart, normalChart, missingChartInfoChart, zeroNoteBmsonChart],
            CreateChartInfoResolver(zeroNoteInfo, normalInfo, zeroNoteBmsonInfo));

        CollectionAssert.AreEqual(new[] { zeroNoteChart }, result);
    }

    /// <summary>
    /// 共通Bmsonの保存済み不足警告を取得して無視指定を変更結果へ反映し、形式片側の保守入口欠落を検出する。
    /// </summary>
    [TestMethod]
    public void BmsonMaintenanceOperations_UseChartEntryPoints()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile bmsonSong = CreateBmsonSong("C:\\Library\\chart.bmson", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        bmsonSong = bmsonSong with { ResourceHealthMaintenanceSnapshot = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = bmsonSong.Path, hash = bmsonSong.Md5, encoding = "utf-8" }) };
        bmsonSong = ChartFileProjection.WithMaintenance(bmsonSong, bmsonSong.ResourceHealthMaintenanceSnapshot with { Encoding = "gb2312" });
        bmsonSong = ChartFileProjection.WithMaintenance(bmsonSong, bmsonSong.ResourceHealthMaintenanceSnapshot with { EncodingFixed = false });
        bmsonSong = ChartFileProjection.WithMaintenance(bmsonSong, bmsonSong.ResourceHealthMaintenanceSnapshot with { FilesWarningIgnored = false });
        bmsonSong = ChartFileProjection.WithMaintenance(bmsonSong, bmsonSong.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 1 });
        bmsonSong = ChartFileProjection.WithMaintenance(bmsonSong, bmsonSong.ResourceHealthMaintenanceSnapshot with { WavFilesExisting = 0 });
        ChartFile bmsonChart = (bmsonSong);

        IReadOnlyList<ChartWarning> warnings = service.BuildResourceHealthWarnings(bmsonChart);
        Assert.IsTrue(warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
        List<ChartFile> changes = service.SetChartResourceWarningsIgnored([bmsonChart], unset: false);
        Assert.AreEqual(1, changes.Count);

        Assert.IsTrue(changes.Single().ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
    }

    /// <summary>
    /// 選択BMSの無視指定を一件の変更結果へ反映し、指定対象への変更漏れを検出する。
    /// </summary>
    [TestMethod]
    public void SetChartResourceWarningsIgnored_TogglesSelectedEntry()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, FilesWarningIgnored = false };
        file = ChartFileProjection.WithMaintenance(file, info);

        List<ChartFile> changes = service.SetChartResourceWarningsIgnored([(file)], unset: false);

        Assert.AreEqual(1, changes.Count);
        Assert.IsTrue(changes.Single().ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
    }

    /// <summary>
    /// unknown・GB2312・Big5の未修正譜面を文字化け一覧へ、修正済みunknownだけを修正済み一覧へ分け、CP932系の誤採用や修正状態の混線を検出する。
    /// </summary>
    [TestMethod]
    public void GetGarbledFiles_IncludesUnknownEncodingInRegularAndFixedLists()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile unknownFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        unknownFile = ChartFileProjection.WithMaintenance(unknownFile, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = unknownFile.Path, Hash = unknownFile.Md5, Encoding = "unknown", EncodingFixed = false });
        ChartFile fixedUnknownFile = CreateFile("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        fixedUnknownFile = ChartFileProjection.WithMaintenance(fixedUnknownFile, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = fixedUnknownFile.Path, Hash = fixedUnknownFile.Md5, Encoding = "unknown", EncodingFixed = true });
        ChartFile shiftJisFile = CreateFile("cccccccccccccccccccccccccccccccc");
        shiftJisFile = ChartFileProjection.WithMaintenance(shiftJisFile, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = shiftJisFile.Path, Hash = shiftJisFile.Md5, Encoding = "shift_jis", EncodingFixed = false });
        ChartFile shiftJisQuestionFile = CreateFile("dddddddddddddddddddddddddddddddd");
        shiftJisQuestionFile = ChartFileProjection.WithMaintenance(shiftJisQuestionFile, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = shiftJisQuestionFile.Path, Hash = shiftJisQuestionFile.Md5, Encoding = "shift_jis?", EncodingFixed = false });
        ChartFile gb2312File = CreateFile("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee");
        gb2312File = ChartFileProjection.WithMaintenance(gb2312File, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = gb2312File.Path, Hash = gb2312File.Md5, Encoding = "gb2312", EncodingFixed = false });
        ChartFile big5File = CreateFile("ffffffffffffffffffffffffffffffff");
        big5File = ChartFileProjection.WithMaintenance(big5File, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = big5File.Path, Hash = big5File.Md5, Encoding = "big5", EncodingFixed = false });

        List<ChartFile> regularList = service.GetGarbledFiles([unknownFile, fixedUnknownFile, shiftJisFile, shiftJisQuestionFile, gb2312File, big5File], isInFixedList: false);
        List<ChartFile> fixedList = service.GetGarbledFiles([unknownFile, fixedUnknownFile, shiftJisFile, shiftJisQuestionFile, gb2312File, big5File], isInFixedList: true);

        CollectionAssert.AreEquivalent(new ChartFile[] { unknownFile, gb2312File, big5File }, regularList);
        CollectionAssert.AreEquivalent(new ChartFile[] { fixedUnknownFile }, fixedList);
    }

    /// <summary>
    /// 保存ノート数ゼロの実入力がない場合は検査をskipとして集計し古い不整合警告を変更結果から解除して、消失入力の不整合保持を検出する。
    /// </summary>
    [TestMethod]
    public void RecheckZeroNoteWarnings_SkipsMissingFilesAndClearsWarning()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile zeroNoteFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        zeroNoteFile = ChartFileProjection.WithChartInfo(zeroNoteFile, new BeMusicSeeker.Models.ChartDetails { md5 = zeroNoteFile.Md5, sha256 = zeroNoteFile.Sha256, notes = 0 });
        BeMusicSeeker.Models.ChartDetails zeroNoteInfo = CreateChartInfo(zeroNoteFile.Md5, notes: 0);
        zeroNoteFile = zeroNoteFile with { Path = "C:\\missing\\chart.bms" };
        zeroNoteFile = zeroNoteFile with { Warnings = [.. zeroNoteFile.Warnings.Where(warning => warning.Kind != ChartWarningKind.ZeroNoteMismatch), ChartWarning.Create(ChartWarningKind.ZeroNoteMismatch)] };

        ZeroNoteRecheckResult result = service.RecheckZeroNoteWarnings(
            [(zeroNoteFile)],
            chartInfoResolver: CreateChartInfoResolver(zeroNoteInfo));

        Assert.AreEqual(1, result.Total);
        Assert.AreEqual(1, result.ClearedCount);
        Assert.AreEqual(1, result.SkippedCount);
        Assert.AreEqual(1, result.ChangedCount);
        Assert.IsFalse(result.ChangedCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch));
    }

    /// <summary>
    /// 現在resolverが非ゼロ情報を返す対象はゼロノート再検査の対象数に含めず、既存の不整合警告を解除する。
    /// </summary>
    [TestMethod]
    public void RecheckZeroNoteWarnings_UsesResolverChartInfo()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile zeroNoteFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        zeroNoteFile = zeroNoteFile with { Warnings = [.. zeroNoteFile.Warnings.Where(warning => warning.Kind != ChartWarningKind.ZeroNoteMismatch), ChartWarning.Create(ChartWarningKind.ZeroNoteMismatch)] };
        ChartFile chart = (zeroNoteFile);

        ZeroNoteRecheckResult result = service.RecheckZeroNoteWarnings(
            [chart],
            chartInfoResolver: candidate => ReferenceEquals(candidate.Token, zeroNoteFile.Token)
                ? CreateChartInfo(zeroNoteFile.Md5, notes: 1200)
                : null);

        Assert.AreEqual(0, result.Total);
        Assert.AreEqual(1, result.ClearedCount);
        Assert.AreEqual(1, result.ChangedCount);
        Assert.IsFalse(result.ChangedCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch));
    }

    /// <summary>
    /// 現在resolverが未解決ならゼロノート検査を始めず古い不整合警告を解除し、未解決情報への代替判定を検出する。
    /// </summary>
    [TestMethod]
    public void RecheckZeroNoteWarnings_DoesNotFallbackWhenResolverMisses()
    {

        var service = new BmsLibraryMaintenanceService();
        ChartFile zeroNoteFile = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        zeroNoteFile = zeroNoteFile with { Warnings = [.. zeroNoteFile.Warnings.Where(warning => warning.Kind != ChartWarningKind.ZeroNoteMismatch), ChartWarning.Create(ChartWarningKind.ZeroNoteMismatch)] };
        ChartFile chart = (zeroNoteFile);

        ZeroNoteRecheckResult result = service.RecheckZeroNoteWarnings(
            [chart],
            chartInfoResolver: _ => null);

        Assert.AreEqual(0, result.Total);
        Assert.AreEqual(1, result.ClearedCount);
        Assert.AreEqual(1, result.ChangedCount);
        Assert.IsFalse(result.ChangedCharts.Single().Warnings.Any(warning => warning.Kind == ChartWarningKind.ZeroNoteMismatch));
    }

    /// <summary>
    /// 同じ指定文字コードでも実入力の生・合成メタデータが違えば再読解して保存更新対象へ返し、文字コード一致だけで古い値を維持する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EncodingAssignment_ReloadsWhenEncodingMatchesButDecodedMetadataDiffers()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace19 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace19.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        const string expectedTitle = "同一Encoding再読込";
        const string expectedSubtitle = "[Manual]";
        const string expectedArtist = "差分あり";
        const string expectedSubartist = "obj:Manual";
        const string expectedGenre = "GENRE";
        File.WriteAllText(
            bmsFilePath,
            "#TITLE " + expectedTitle + "\r\n#SUBTITLE " + expectedSubtitle + "\r\n#ARTIST " + expectedArtist + "\r\n#SUBARTIST " + expectedSubartist + "\r\n#GENRE " + expectedGenre + "\r\n",
            Encoding.GetEncoding("gb2312", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            file = file with { Path = bmsFilePath };
            file = file with { Title = "stale", RawTitle = "stale" };
            file = file with { Artist = "stale", RawArtist = "stale" };
            file = file with { Genre = "stale" };
            var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Encoding = "gb2312", EncodingFixed = false };
            file = ChartFileProjection.WithMaintenance(file, info);

            EncodingAssignmentOutcome result = AssignEncoding(service, [file], "gb2312");
            if (result.ChangedCharts.Count > 0) { file = result.ChangedCharts.Single(); }

            Assert.AreEqual(expectedTitle, file.RawTitle);
            Assert.AreEqual(expectedSubtitle, file.RawSubtitle);
            Assert.AreEqual(expectedTitle + " " + expectedSubtitle, file.Title);
            Assert.AreEqual(expectedArtist, file.RawArtist);
            Assert.AreEqual(expectedSubartist, file.Subartist);
            Assert.AreEqual(expectedArtist + " " + expectedSubartist, file.Artist);
            Assert.AreEqual(expectedGenre, file.Genre);
            CollectionAssert.AreEqual(new SongMetadataUpdate[] { SongMetadataUpdate.FromChart(file) }, result.SongMetadataUpdates);
            CollectionAssert.AreEqual(new ResourceHealthMaintenanceSnapshot[] { file.ResourceHealthMaintenanceSnapshot }, result.MaintenanceInfosToUpsert);
            Assert.IsTrue(file.ResourceHealthMaintenanceSnapshot.EncodingFixed);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 実入力メタデータが同じ文字コード指定は譜面保存を増やさず、文字コードと修正済み保守値だけ返して、同値の不要保存や修正状態欠落を検出する。
    /// </summary>
    [TestMethod]
    public void EncodingAssignment_SkipsSongReloadWhenDecodedMetadataMatchesButUpdatesEncoding()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace20 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace20.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        const string expectedTitle = "一致タイトル";
        const string expectedArtist = "一致アーティスト";
        const string expectedGenre = "一致GENRE";
        File.WriteAllText(
            bmsFilePath,
            "#TITLE " + expectedTitle + "\r\n#ARTIST " + expectedArtist + "\r\n#GENRE " + expectedGenre + "\r\n#WAV01 资源.wav\n#WAV02 ascii.wav\n#00111:0102\n",
            Encoding.GetEncoding("gb2312", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        File.WriteAllBytes(Path.Combine(tempDirectoryPath, "资源.ogg"), []);
        File.WriteAllBytes(Path.Combine(tempDirectoryPath, "ascii.ogg"), []);
        try
        {
            ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            file = file with { Path = bmsFilePath };
            file = file with { Title = expectedTitle, RawTitle = expectedTitle };
            file = file with { Artist = expectedArtist, RawArtist = expectedArtist };
            file = file with { Genre = expectedGenre };
            var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Encoding = "unknown", EncodingFixed = false };
            file = ChartFileProjection.WithMaintenance(file, info);

            EncodingAssignmentOutcome result = AssignEncoding(service, [file], "gb2312");
            if (result.ChangedCharts.Count > 0) { file = result.ChangedCharts.Single(); }

            Assert.AreEqual(expectedTitle, file.Title);
            Assert.AreEqual(expectedArtist, file.Artist);
            Assert.AreEqual(expectedGenre, file.Genre);
            Assert.AreEqual("gb2312", file.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.IsTrue(file.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.AreEqual(0, result.SongMetadataUpdates.Count);
            Assert.AreEqual(2, file.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(2, file.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            CollectionAssert.AreEquivalent(new[] { "资源.wav", "ascii.wav" }, file.Resources.Select(value => value.RawPath).ToArray());
            CollectionAssert.AreEqual(new ResourceHealthMaintenanceSnapshot[] { file.ResourceHealthMaintenanceSnapshot }, result.MaintenanceInfosToUpsert);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 合成題名・artistが同じでも生メタデータが違えば保存対象へ反映し、利用者の追加日・お気に入り・tagは保持して、合成値だけの同値判断や利用者情報の消失を検出する。
    /// </summary>
    [TestMethod]
    public void EncodingAssignment_ReloadsWhenComposedMetadataMatchesButRawMetadataDiffers()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace21 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace21.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        const string expectedTitle = "RawTitle";
        const string expectedSubtitle = "[SP HYPER]";
        const string expectedArtist = "RawArtist";
        const string expectedSubartist = "obj:Raw";
        const string expectedGenre = "GENRE";
        File.WriteAllText(
            bmsFilePath,
            "#TITLE " + expectedTitle + "\r\n#SUBTITLE " + expectedSubtitle + "\r\n#ARTIST " + expectedArtist + "\r\n#SUBARTIST " + expectedSubartist + "\r\n#GENRE " + expectedGenre + "\r\n",
            Encoding.GetEncoding("shift_jis"));
        try
        {
            ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            file = file with { Path = bmsFilePath };
            file = file with { Title = expectedTitle + " " + expectedSubtitle, RawTitle = expectedTitle + " " + expectedSubtitle };
            file = file with { Artist = expectedArtist + " " + expectedSubartist, RawArtist = expectedArtist + " " + expectedSubartist };
            file = file with { Genre = expectedGenre, AddDate = 123456, Favorite = 7, Tag = "retained-tag" };
            var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Encoding = "shift_jis", EncodingFixed = false };
            file = ChartFileProjection.WithMaintenance(file, info);

            EncodingAssignmentOutcome result = AssignEncoding(service, [file], "shift_jis");
            if (result.ChangedCharts.Count > 0) { file = result.ChangedCharts.Single(); }

            Assert.AreEqual(expectedTitle, file.RawTitle);
            Assert.AreEqual(expectedSubtitle, file.RawSubtitle);
            Assert.AreEqual(expectedTitle + " " + expectedSubtitle, file.Title);
            Assert.AreEqual(expectedArtist, file.RawArtist);
            Assert.AreEqual(expectedSubartist, file.Subartist);
            Assert.AreEqual(expectedArtist + " " + expectedSubartist, file.Artist);
            Assert.AreEqual(expectedGenre, file.Genre);
            Assert.AreEqual(123456, file.AddDate);
            Assert.AreEqual(7, file.Favorite);
            Assert.AreEqual("retained-tag", file.Tag);
            Assert.IsTrue(file.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            CollectionAssert.AreEqual(new SongMetadataUpdate[] { SongMetadataUpdate.FromChart(file) }, result.SongMetadataUpdates);
            CollectionAssert.AreEqual(new ResourceHealthMaintenanceSnapshot[] { file.ResourceHealthMaintenanceSnapshot }, result.MaintenanceInfosToUpsert);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 同一メタデータとShift_JISでは空指定・同一文字コード指定とも未確定の修正印だけを確定し、既に確定済みなら完全な同値更新を省略する。
    /// </summary>
    [TestMethod]
    [DataRow("", false)]
    [DataRow("shift_jis", false)]
    [DataRow("", true)]
    [DataRow("shift_jis", true)]
    public void EncodingAssignment_MatchingMetadataAndEncodingOnlyCommitsMissingFixedMark(string requestedEncoding, bool alreadyFixed)
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace22 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace22.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        const string expectedTitle = "完全一致";
        const string expectedArtist = "一致";
        const string expectedGenre = "MATCH";
        File.WriteAllText(
            bmsFilePath,
            "#TITLE " + expectedTitle + "\r\n#ARTIST " + expectedArtist + "\r\n#GENRE " + expectedGenre + "\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            file = file with { Path = bmsFilePath };
            file = file with { Title = expectedTitle, RawTitle = expectedTitle };
            file = file with { Artist = expectedArtist, RawArtist = expectedArtist };
            file = file with { Genre = expectedGenre };
            file = file with { Token = new OwnedChartToken(), Resources = [], ResourceHealthMaintenanceSnapshot = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath)).ResourceHealthMaintenanceSnapshot };
            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file) with { Encoding = "shift_jis", EncodingFixed = alreadyFixed };
            file = ChartFileProjection.WithMaintenance(file, info);

            EncodingAssignmentOutcome result = AssignEncoding(service, [file], requestedEncoding);
            if (result.ChangedCharts.Count > 0) { file = result.ChangedCharts.Single(); }

            Assert.AreEqual(0, result.SongMetadataUpdates.Count);
            Assert.AreEqual(alreadyFixed ? 0 : 1, result.WriterCalls, "既に確定済みなら書込み関数を呼びません。");
            Assert.AreEqual(alreadyFixed ? 0 : 1, result.MaintenanceInfosToUpsert.Count);
            Assert.AreEqual(alreadyFixed ? 0 : 1, result.ChangedCharts.Count);
            Assert.AreEqual("shift_jis", file.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.IsTrue(file.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.AreEqual(expectedTitle, file.RawTitle);
            Assert.AreEqual(expectedArtist, file.RawArtist);
            Assert.AreEqual(expectedGenre, file.Genre);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 保存済みの指定・修正済み状態が実際の符号化と一致しない所持譜面を文字コード再判定すると、文字コード名・修正済み・文字メタデータ8項目・資源の存在数が
    /// 同じ譜面ファイルの新規解析と一致し（UTF-8・CP932の原文とも一致）、無視指定とMD5・SHA-256を保ち、
    /// 生5項目・更新時刻の差、または非CP932の確定へ状態が変わるときだけsongを限定保存し、保守値の差だけならsongを書かない。
    /// 保存済みの確定指定の継続、旧い修正済みの引継ぎ、旧い復号値の残存、状態が確定へ変わるときの保存漏れ、同値の書込みを検出する。
    /// R1: UTF-8を以前Big5で確定、R2: CP932を以前UTF-8で確定、R3: UTF-8が未確定、R4: ASCIIだけ、R5: 確定した非CP932どうし（生5項目は同じ）、R6: 推定名からUTF-8の確定へ、R7: 更新時刻だけの差。
    /// </summary>
    [TestMethod]
    [DataRow("R1")]
    [DataRow("R2")]
    [DataRow("R3")]
    [DataRow("R4")]
    [DataRow("R5")]
    [DataRow("R6")]
    [DataRow("R7")]
    public void UpdateMaintenanceInfo_EncodingRedetectionMatchesNewAnalysis(string row)
    {
        // (ファイルの符号化, 生5項目がASCIIか, 資源名が非ASCIIか, 保存済みの名前, 保存済みが確定か, 現在値の復号に使った名前, 期待するsong件数, 期待する保守行の件数)
        (string FileEncoding, bool Ascii, bool NonAsciiWav, string Saved, bool SavedFixed, string DecodedAs, int Songs, int Maintenance) spec = row switch
        {
            "R1" => ("utf-8", false, true, "big5", true, "big5", 1, 1),
            "R2" => ("shift_jis", false, false, "utf-8", true, "utf-8", 1, 1),
            "R3" or "R7" => ("utf-8", false, false, "unknown", false, "utf-8", 1, 1),
            "R4" => ("utf-8", true, false, "utf-8", true, "utf-8", 0, 1),
            "R5" => ("utf-8", true, true, "big5", true, "big5", 0, 1),
            "R6" => ("utf-8", false, false, "shift_jis?", false, "shift_jis", 1, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(row))
        };
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(workspace.RootDirectory, "Redetect", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "chart.bms");
        string title = spec.Ascii ? "ASCII title" : "日本語 title";
        string wav = spec.NonAsciiWav ? "日本語の音源ファイル名.wav" : "tone.wav";
        string text = $"#TITLE {title}\n#SUBTITLE {(spec.Ascii ? "[sub]" : "[副題]")}\n#ARTIST {(spec.Ascii ? "ASCII artist" : "作曲者 artist")}\n"
            + $"#SUBARTIST {(spec.Ascii ? "ASCII sub" : "編曲者 sub")}\n#GENRE {(spec.Ascii ? "ASCII genre" : "ジャンル genre")}\n#WAV01 {wav}\n#00111:01\n";
        File.WriteAllText(path, text, spec.FileEncoding == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(932));
        File.WriteAllBytes(Path.Combine(directory, Path.ChangeExtension(wav, ".ogg")), []);
        var modified = new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, modified);

        var requests = new List<CatalogMaintenanceWriteRequest>();
        CatalogMaintenanceWriteReceipt Write(CatalogMaintenanceWriteRequest request)
        {
            requests.Add(request);
            return new CatalogMaintenanceWriteReceipt(true, request.MaintenanceInfos.Count, request.SongMetadataUpdates.Count, 0, 0);
        }
        var service = new BmsLibraryMaintenanceService();
        // 新規解析の基準値は、導入・走査と同じ区分で評価した同じ入力の現在値です。再判定の結果から作りません。
        ChartFile Baseline()
        {
            ChartFile parsedForBaseline = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            return service.UpdateMaintenanceInfo([parsedForBaseline], MaintenanceEvaluationKind.NewAnalysis, _ => new CatalogMaintenanceWriteReceipt(true, 0, 0, 0, 0))
                .ChangedCharts.Single();
        }
        ChartFileSnapshot snapshot = ChartFileContentReader.ReadSnapshot(path);
        ChartFile saved = BmsChartFileParser.ParseSnapshot(snapshot, spec.DecodedAs) with { Token = new OwnedChartToken() };
        saved = saved with { Date = Lr2SongRowEnricher.ToLr2UnixSeconds(snapshot.LastWriteTimeUtc) };
        ResourceHealthMaintenanceSnapshot savedHealth = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(saved) with
        { Encoding = spec.Saved, EncodingFixed = spec.SavedFixed, FilesWarningIgnored = true };
        saved = ChartFileProjection.WithMaintenance(saved, savedHealth);
        if (spec.NonAsciiWav) { Assert.AreEqual(0, savedHealth.WavFilesExisting, "保存済みの復号では資源名が一致しない前提。"); }

        MaintenanceWorkflowResult first = service.UpdateMaintenanceInfo([saved], MaintenanceEvaluationKind.EncodingRedetection, Write);
        ChartFile current = first.ChangedCharts.Single();
        ChartFile baseline = Baseline();
        AssertMatchesNewAnalysis(current, baseline);
        if (spec.FileEncoding == "utf-8" && !spec.Ascii || row == "R5")
        {
            Assert.AreEqual("utf-8", baseline.ResourceHealthMaintenanceSnapshot.Encoding, row + ": UTF-8の日本語は新規解析で非CP932のUTF-8と確定する。");
            Assert.IsTrue(baseline.ResourceHealthMaintenanceSnapshot.EncodingFixed);
        }
        Assert.AreEqual(spec.Songs, requests.Sum(request => request.SongMetadataUpdates.Count), "songの限定保存の件数");
        Assert.AreEqual(spec.Maintenance, requests.Sum(request => request.MaintenanceInfos.Count), "保守行の件数");
        if (spec.Songs > 0)
        {
            SongMetadataUpdate update = requests.SelectMany(request => request.SongMetadataUpdates).Single();
            Assert.AreEqual(Lr2SongRowEnricher.ToLr2UnixSeconds(modified), update.Date);
            Assert.AreEqual(title, update.RawTitle, "保存するのは新規解析と同じ原文の生メタデータ。");
        }
        if (spec.NonAsciiWav) { Assert.AreEqual(1, current.ResourceHealthMaintenanceSnapshot.WavFilesExisting, "資源名は判定結果の文字コードで復号する。"); }
        if (row == "R2") { Assert.AreEqual("日本語 title", current.RawTitle, "CP932の原文へ戻る。"); }

        requests.Clear();
        if (row == "R7")
        {
            // 同じ入力の再判定の結果から、更新時刻だけを変える。生5項目と保守値は同じで、dateだけが異なる。
            DateTime later = modified.AddMinutes(5);
            File.SetLastWriteTimeUtc(path, later);
            MaintenanceWorkflowResult dateOnly = service.UpdateMaintenanceInfo([current], MaintenanceEvaluationKind.EncodingRedetection, Write);
            Assert.AreEqual(1, requests.Sum(request => request.SongMetadataUpdates.Count), "dateだけが異なればsongを限定保存する。");
            Assert.AreEqual(0, requests.Sum(request => request.MaintenanceInfos.Count), "保守値が同じなら保守行を書かない。");
            Assert.AreEqual(Lr2SongRowEnricher.ToLr2UnixSeconds(later), requests.SelectMany(request => request.SongMetadataUpdates).Single().Date);
            AssertMatchesNewAnalysis(dateOnly.ChangedCharts.Single(), Baseline());
            return;
        }
        MaintenanceWorkflowResult second = service.UpdateMaintenanceInfo([current], MaintenanceEvaluationKind.EncodingRedetection, Write);
        Assert.AreEqual(0, requests.Count, "同値の再判定は書込み関数を呼ばない。");
        Assert.IsFalse(second.HasUpdates);

        static void AssertMatchesNewAnalysis(ChartFile actual, ChartFile expected)
        {
            Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot.Encoding, actual.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot.EncodingFixed, actual.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.IsTrue(BmsLibraryMaintenanceService.HasSameDecodedMetadataText(expected, actual));
            Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot.WavFilesDefined, actual.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot.WavFilesExisting, actual.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(expected.Md5, actual.Md5);
            Assert.AreEqual(expected.Sha256, actual.Sha256);
            Assert.IsTrue(actual.ResourceHealthWarningsIgnored, "無視指定は再判定で保持する。");
        }
    }

    /// <summary>
    /// 文字コードの指定・修正済みマークの名前の規則（末尾 ? の推定名と unknown は shift_jis、shift_jis? と確定名は保持、未設定は何もしない）を保守のパイプラインで維持し、
    /// 譜面ファイルがない対象は文字コード名と修正済みだけを保存して文字メタデータと健康度を保ち（健康度が未計算の仮の保守値でも保存する）、読込み失敗の収集先へ入れない。
    /// 健康度が計算済みであることを保存条件にして未計算の譜面の指定を落とす誤り、名前の規則の変化、ファイルがない対象の読込み失敗扱いを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("M1", "", "euc-kr?", false, true, "shift_jis")]
    [DataRow("M2", "", "unknown", false, true, "shift_jis")]
    [DataRow("M3", "", "shift_jis?", false, true, "shift_jis?")]
    [DataRow("M4", "", "gb2312", false, true, "gb2312")]
    [DataRow("M5", "", null, false, true, null)]
    [DataRow("M6", "big5", "utf-8", true, false, "big5")]
    [DataRow("M7", "big5", "utf-8", true, true, "big5")]
    public void UpdateMaintenanceInfo_EncodingAssignmentKeepsCurrentNameAndMissingFileRules(
        string row, string requested, string? saved, bool fileMissing, bool healthChecked, string? expectedName)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(workspace.RootDirectory, "Assign", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "chart.bms");
        File.WriteAllText(path, "#TITLE Assign title\n#ARTIST Assign artist\n#WAV01 tone.wav\n#00111:01\n", Encoding.ASCII);
        ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path), "shift_jis");
        ResourceHealthMaintenanceSnapshot health = healthChecked
            ? BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart) with { Encoding = saved, EncodingFixed = false }
            : new ResourceHealthMaintenanceSnapshot { Path = chart.Path, Hash = chart.Md5, Encoding = saved, Origin = MaintenanceInfoOrigin.Placeholder };
        chart = ChartFileProjection.WithMaintenance(chart with { Token = new OwnedChartToken(), Resources = null }, health);
        ChartFile before = chart;
        if (fileMissing) { File.Delete(path); }
        var readFailures = new MaintenanceReadFailureCollector();

        EncodingAssignmentOutcome result = AssignEncoding(new BmsLibraryMaintenanceService(), [chart], requested, readFailures);

        Assert.AreEqual(0, readFailures.Count, row + ": ファイルがない対象は読込み失敗にしない。");
        if (expectedName == null)
        {
            Assert.AreEqual(0, result.WriterCalls, row + ": 名前が決まらないマークは何もしない。");
            Assert.AreEqual(0, result.ChangedCharts.Count);
            return;
        }
        ChartFile current = result.ChangedCharts.Single();
        Assert.AreEqual(expectedName, current.ResourceHealthMaintenanceSnapshot.Encoding, row);
        Assert.IsTrue(current.ResourceHealthMaintenanceSnapshot.EncodingFixed, row + ": 修正済みになる。");
        Assert.AreEqual(1, result.MaintenanceInfosToUpsert.Count, row + ": 名前と修正済みを保存する。");
        if (fileMissing)
        {
            Assert.AreEqual(0, result.SongMetadataUpdates.Count, row + ": ファイルがなければsongは書かない。");
            Assert.IsTrue(BmsLibraryMaintenanceService.HasSameDecodedMetadataText(before, current), row + ": 文字メタデータを保つ。");
            Assert.AreEqual(before.ResourceHealthMaintenanceSnapshot.WavFilesDefined, current.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(before.ResourceHealthMaintenanceSnapshot.WavFilesExisting, current.ResourceHealthMaintenanceSnapshot.WavFilesExisting, row + ": 健康度を保つ。");
        }
    }

    /// <summary>
    /// 実BMSの保守書込みに未適用receiptが返ったら明示的に失敗し、保存未確定を正常な保守結果へ読み替える誤りを検出する。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_RejectsDurableWriterThatReturnsNoReceipt()
    {

        using var caseWorkspace23 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace23.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Durable writer check\r\n#WAV01 missing.wav\r\n#00111:01\r\n",
            Encoding.ASCII);
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> noOpWriter = _ => CatalogMaintenanceWriteReceipt.NotApplied;
            file = ChartFileProjection.WithMaintenance(file, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Encoding = "shift_jis" });

            InvalidOperationException rejection = Assert.ThrowsExactly<InvalidOperationException>(() =>
                new BmsLibraryMaintenanceService(1).UpdateMaintenanceInfo(
                    [(file)],
                    kind: MaintenanceEvaluationKind.NewAnalysis,
                    noOpWriter));
            Assert.AreEqual("Maintenance changes were not persisted.", rejection.Message, "保存拒否の例外であり、予期しない通知ではありません。");

        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 実保守保存の確定後に不足stagefile・banner・backbmpを変更現在値へ返し、取得不要な参照を解放して保守結果の欠落や短命データの残存を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_ReturnsChangedCurrentValueAfterDurableCommit()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace24 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace24.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#STAGEFILE missing.png\r\n#BANNER missing_banner.png\r\n#BACKBMP missing_back.bmp\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            file = ChartFileProjection.WithMaintenance(file, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5 });

            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(file)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath));

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, result.ChangedCharts.Count);
            ChartFile changed = result.ChangedCharts.Single();
            Assert.IsFalse(changed.StagefileHealth.GetValueOrDefault(true));
            Assert.IsFalse(changed.BannerHealth.GetValueOrDefault(true));
            Assert.IsFalse(changed.BackbmpHealth.GetValueOrDefault(true));
            Assert.IsNull(changed.Resources);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 実Bmsonの資源不足と任意画像を保守保存し、BMSのsong行や文字コード修正は作らず、形式を越えた保存と評価欠落を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonResourceHealth_UpsertsMaintenanceOnly()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace25 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace25.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\", \"artist\": \"Artist\", \"eyecatch_image\": \"missing.png\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(song)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath));
            if (result.ChangedCharts.Any(chart => chart.Path == song.Path)) { song = result.ChangedCharts.Single(chart => chart.Path == song.Path); }

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual(0, result.SongMetadataUpdateCount);
            Assert.AreEqual("Bmson", song.RawTitle);
            Assert.AreEqual("Artist", song.RawArtist);
            Assert.AreEqual("utf-8", song.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.IsFalse(song.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            Assert.AreEqual(1, song.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, song.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(true, song.ResourceHealthMaintenanceSnapshot.StagefileDefined);
            Assert.AreEqual(false, song.ResourceHealthMaintenanceSnapshot.StagefileExisting);

            using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
            {
                Assert.AreEqual(1, songDb.Table<LR2SongDBExtended.maintenance>().Count());
                Assert.AreEqual(0, songDb.Table<LR2SongDB.song>().Count());
            }
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 実Bmsonの保守結果へ入力パス・MD5と音声不足を反映し、BMS対象に集計せず、対象識別の差替えや形式誤分類を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_ReturnsCurrentMaintenanceForBmson()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace26 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace26.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(song)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath));
            if (result.ChangedCharts.Any(chart => chart.Path == song.Path)) { song = result.ChangedCharts.Single(chart => chart.Path == song.Path); }

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(0, result.BmsResourceTargetCount);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.IsNotNull(song.ResourceHealthMaintenanceSnapshot);
            Assert.AreEqual(song.Path, song.ResourceHealthMaintenanceSnapshot.Path);
            Assert.AreEqual(song.Md5, song.ResourceHealthMaintenanceSnapshot.Hash);
            Assert.AreEqual(1, song.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, song.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 日時が同じBmsonは取得済み参照を再利用して保守保存し、保守結果では解放してもパッケージは必要期間の参照を保持し、壊れた本文の再取得や早期解放を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonUsesFreshResourceReferencesWithoutReparse()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace27 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace27.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\", \"artist\": \"Artist\", \"eyecatch_image\": \"missing.png\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            ImmutableList<ChartResourceReference>? resources = song.Resources;
            var packageEntry = PackageChartEntry.FromChart((song));
            DateTime timestamp = song.LastWriteTimeUtc;
            File.WriteAllText(bmsonFilePath, "{ \"info\": { \"title\": \"Broken\" }, \"bga\": \"unterminated", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(bmsonFilePath, timestamp);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [packageEntry.Chart],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath));
            if (result.ChangedCharts.Any(chart => chart.Path == song.Path)) { song = result.ChangedCharts.Single(chart => chart.Path == song.Path); }

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual(0, result.BmsonReparsedCount);
            Assert.AreEqual(0, result.BmsonReparseFailedCount);
            Assert.AreEqual(1, result.BmsonResourceReferenceReusedCount);
            Assert.AreEqual(1, song.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, song.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(true, song.ResourceHealthMaintenanceSnapshot.StagefileDefined);
            Assert.AreEqual(false, song.ResourceHealthMaintenanceSnapshot.StagefileExisting);
            Assert.IsNull(song.Resources);
            Assert.AreSame(resources, packageEntry.Chart.Resources);
            // 本文は既に壊れているため、必要期間の共有が失われて再取得するとこの呼出しは失敗します。
            packageEntry.AcquireResources();
            Assert.AreSame(resources, packageEntry.Chart.Resources);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// Bmsonの実更新日時が変わったら古い取得参照を再利用せず再解析し、壊れた本文では変更なし・再解析失敗を返して、古い成功結果の採用を検出する。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonFreshReferencesAreStaleWhenTimestampChanges()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace28 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace28.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            File.WriteAllText(bmsonFilePath, "{ \"info\": { \"title\": \"Broken\" }, \"bga\": \"unterminated", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(bmsonFilePath, song.LastWriteTimeUtc.AddMinutes(1));
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(song)],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath));

            Assert.IsFalse(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual(0, result.BmsonReparsedCount);
            Assert.AreEqual(1, result.BmsonReparseFailedCount);
            Assert.AreEqual(0, result.BmsonResourceReferenceReusedCount);
            Assert.AreEqual(0, result.ChangedCharts.Count);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 通常・強制とも更新後Bmsonの解析が失敗したら古い保守値を実DBへ保存せず、再解析失敗と変更なしを返して失敗入力の成功保存を検出する。
    /// </summary>
    // falseは未取得の補完、trueはリソーススキャン。どちらも更新日時が変わった壊れた本文を入力にする。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UpdateMaintenanceInfo_BmsonParseFailureDoesNotPersistStaleMaintenanceInfo(bool resourceScan)
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace29 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace29.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            song = song with { ResourceHealthMaintenanceSnapshot = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = song.Path, Hash = "ffffffffffffffffffffffffffffffff", Encoding = "utf-8", WavFilesDefined = 1, WavFilesExisting = 1, BgaFilesDefined = 0, MovieFilesDefined = 0, StagefileDefined = false, BannerDefined = false, BackbmpDefined = false } };
            File.WriteAllText(bmsonFilePath, "{ \"info\": { \"title\": \"Broken\" }, \"bga\": \"unterminated", new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(bmsonFilePath, song.LastWriteTimeUtc.AddMinutes(1));
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(song)],
                kind: resourceScan ? MaintenanceEvaluationKind.ResourceScan : MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath));

            Assert.IsFalse(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonReparseFailedCount);
            Assert.AreEqual(0, result.MaintenanceInfoUpsertCount);
            Assert.AreEqual(0, result.ChangedCharts.Count);
            using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
            {
                Assert.AreEqual(0, songDb.Table<LR2SongDBExtended.maintenance>().Count());
            }
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 保存行相当の参照未取得Bmsonは本文を再解析して保守値を求め、終端では参照を解放して、参照欠落の成功扱いや短命データの残存を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonNonFreshRowReparsesResourceReferences()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace30 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace30.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile parsed = ChartTestValues.ReadBmson(bmsonFilePath);
            ChartFile loadedLikeRow = ChartTestValues.Empty(ChartFileKind.Bmson) with
            {
                Path = parsed.Path,
                Folder = parsed.Folder,
                RawTitle = parsed.RawTitle,
                Md5 = parsed.Md5,
                Sha256 = parsed.Sha256,
                LastWriteTimeUtc = parsed.LastWriteTimeUtc
            };
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(loadedLikeRow)],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath));

            loadedLikeRow = result.ChangedCharts.Single();
            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual(1, result.BmsonReparsedCount);
            Assert.AreEqual(0, result.BmsonReparseFailedCount);
            Assert.AreEqual(0, result.BmsonResourceReferenceReusedCount);
            Assert.AreEqual(1, loadedLikeRow.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.IsNull(loadedLikeRow.Resources);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 取得済み参照があってもリソーススキャンならBmson本文を再解析して保守値を更新し、通常再利用への読み替えを検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonResourceScanReparsesFreshResourceReferences()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace31 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace31.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile song = ChartTestValues.ReadBmson(bmsonFilePath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(song)],
                kind: MaintenanceEvaluationKind.ResourceScan,
                CreateDurableWriter(songDbPath));
            if (result.ChangedCharts.Any(chart => chart.Path == song.Path)) { song = result.ChangedCharts.Single(chart => chart.Path == song.Path); }

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual(1, result.BmsonReparsedCount);
            Assert.AreEqual(0, result.BmsonResourceReferenceReusedCount);
            Assert.IsNull(song.Resources);
            Assert.AreEqual(1, song.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 参照取得済み・未取得のBmsonを通常・強制保守した書込みが未適用なら、一件の保存要求後に明示的に失敗させ、保存未確定の成功化を検出する。
    /// </summary>
    // 第一値はリソーススキャン、第二値は元の参照取得有無。更新後本文の保存未適用を同じ境界で拒否する。
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void UpdateMaintenanceInfo_BmsonDurableFailureRejectsUnappliedWrite(bool resourceScan, bool hadResources)
    {

        using var caseWorkspace32 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(caseWorkspace32.RootDirectory, nameof(BmsLibraryMaintenanceServiceTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "chart.bmson");
            File.WriteAllText(path, "{\"info\":{\"title\":\"Before\",\"eyecatch_image\":\"before.png\"},\"sound_channels\":[{\"name\":\"before.wav\",\"notes\":[{\"x\":1,\"y\":0}]}]}");
            ChartFile song = ChartTestValues.ReadBmson(path);
            song = song with { Resources = hadResources ? song.Resources : null };
            ResourceHealthMaintenanceSnapshot originalInfo = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance { path = song.Path, hash = song.Md5, encoding = "utf-8" });
            song = song with { ResourceHealthMaintenanceSnapshot = originalInfo };
            File.WriteAllText(path, "{\"info\":{\"title\":\"After\",\"eyecatch_image\":\"after.png\"},\"sound_channels\":[{\"name\":\"after.wav\",\"notes\":[{\"x\":1,\"y\":0}]}]}");
            File.SetLastWriteTimeUtc(path, song.LastWriteTimeUtc.AddMinutes(1));
            int writeCount = 0;

            InvalidOperationException rejection = Assert.ThrowsExactly<InvalidOperationException>(() =>
                new BmsLibraryMaintenanceService(1).UpdateMaintenanceInfo(
                    [(song)],
                    resourceScan ? MaintenanceEvaluationKind.ResourceScan : MaintenanceEvaluationKind.MissingInformation,
                    request =>
                    {
                        writeCount++;
                        Assert.AreEqual(1, request.MaintenanceInfos.Count);
                        return CatalogMaintenanceWriteReceipt.NotApplied;
                    }));
            Assert.AreEqual("Maintenance changes were not persisted.", rejection.Message, "保存拒否の例外であり、予期しない通知ではありません。");

            Assert.AreEqual(1, writeCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// BMS・Bmson混在の実資源保守を一回の保存へ集め、両形式の不足と短命参照の解放を反映し、BmsonをBMS保存行へ混ぜる誤りや対象別確定を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_MixedBmsAndBmsonResourceHealth_ScansBothButDoesNotCreateBmsonSongRows()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace33 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace33.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string bmsonFilePath = Path.Combine(tempDirectoryPath, "chart.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Bms\r\n#ARTIST Artist\r\n#WAV01 missing-bms.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        File.WriteAllText(
            bmsonFilePath,
            "{ \"info\": { \"title\": \"Bmson\", \"artist\": \"Artist\" }, \"sound_channels\": [{ \"name\": \"missing-bmson.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            ChartFile bmsonSong = ChartTestValues.ReadBmson(bmsonFilePath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            int durableWriteCount = 0;
            Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> durableWriter = request =>
            {
                durableWriteCount++;
                return CreateDurableWriter(songDbPath)(request);
            };
            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(bmsFile), (bmsonSong)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                durableWriter);
            if (result.ChangedCharts.Any(chart => chart.Path == bmsonSong.Path)) { bmsonSong = result.ChangedCharts.Single(chart => chart.Path == bmsonSong.Path); }
            if (result.ChangedCharts.Any(chart => chart.Path == bmsFile.Path)) { bmsFile = result.ChangedCharts.Single(chart => chart.Path == bmsFile.Path); }

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(1, durableWriteCount);
            Assert.AreEqual(1, result.BmsResourceTargetCount);
            Assert.AreEqual(1, result.BmsonResourceTargetCount);
            Assert.AreEqual("Bmson", bmsonSong.RawTitle);
            Assert.AreEqual("Artist", bmsonSong.RawArtist);
            Assert.AreEqual("utf-8", bmsonSong.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.AreEqual(1, bmsonSong.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, bmsonSong.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(1, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.IsNull(bmsFile.Resources);
            Assert.IsNull(bmsonSong.Resources);

            using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
            {
                Assert.AreEqual(2, songDb.Table<LR2SongDBExtended.maintenance>().Count());
                Assert.IsFalse(songDb.Table<LR2SongDB.song>().ToList().Any(song => song.hash == bmsonSong.Md5));
            }
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 非正の指定並列度を一へ正規化して実保守を行い、資源存在fallbackの件数と診断を接続して、不正並列度の未処理や観測欠落を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_NormalizesNonPositiveHealthDegreeAndReportsFallback()
    {

        var service = new BmsLibraryMaintenanceService(0);
        using var caseWorkspace34 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace34.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Bms\r\n#WAV01 missing.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            var lookupContext = new ResourceHealthLookupContext(null);
            var logs = new List<string>();

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath),
                lookupContext,
                progressLogger: logs.Add);
            if (result.ChangedCharts.Any(chart => chart.Path == bmsFile.Path)) { bmsFile = result.ChangedCharts.Single(chart => chart.Path == bmsFile.Path); }

            Assert.AreEqual(1, result.HealthDegree);
            Assert.AreEqual(1, result.HealthTargetCount);
            Assert.IsTrue(result.HealthFileExistsFallbackCount > 0);
            Assert.AreEqual(result.HealthFileExistsFallbackCount, lookupContext.FileExistsFallbackCount);
            Assert.IsTrue(logs.Any(log => log.Contains("maintenance_rescan_chunk") && log.Contains("cacheHit=") && log.Contains("resourceIndexHit=") && log.Contains("fileExistsFallback=")));
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 保守・文字コードが取得済みの実BMSは通常要求で検査・保存件数ゼロと対象なし診断を返し、不要な再保守を検出する。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_NoTargetsReportsSummaryAndSkipsWork()
    {

        var service = new BmsLibraryMaintenanceService(1);
        using var caseWorkspace35 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace35.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Bms\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        List<string> logs = [];
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, new ResourceHealthMaintenanceSnapshot { Path = bmsFile.Path, Hash = bmsFile.Md5, Origin = MaintenanceInfoOrigin.Placeholder });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BgaFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { MovieFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { StagefileDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BackbmpDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BannerDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { Encoding = "shift_jis" });
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath),
                progressLogger: logs.Add);
            if (result.ChangedCharts.Any(chart => chart.Path == bmsFile.Path)) { bmsFile = result.ChangedCharts.Single(chart => chart.Path == bmsFile.Path); }

            Assert.AreEqual(0, result.CheckedFileCount);
            Assert.AreEqual(0, result.HealthTargetCount);
            Assert.AreEqual(0, result.MaintenanceInfoUpsertCount);
            Assert.IsTrue(logs.Any(log => log.Contains("maintenance_target_summary") && log.Contains("total=0")));
            Assert.IsTrue(logs.Any(log => log.Contains("maintenance_update no_targets")));
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 資源保守値がある文字コード未取得BMSは文字コードだけ保存し、資源検査とFS fallbackを始めず、独立した保守条件の混同を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsMissingEncodingReevaluatesResourcesAfterAdoptingText()
    {

        var service = new BmsLibraryMaintenanceService(1);
        using var caseWorkspace36 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace36.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Bms\r\n#WAV01 sub\\missing.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, new ResourceHealthMaintenanceSnapshot { Path = bmsFile.Path, Hash = bmsFile.Md5, Origin = MaintenanceInfoOrigin.Placeholder });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { WavFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BgaFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { MovieFilesDefined = 0 });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { StagefileDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BackbmpDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { BannerDefined = false });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { Encoding = null });
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });
            var lookupContext = new ResourceHealthLookupContext(null);

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath),
                lookupContext);
            if (result.ChangedCharts.Any(chart => chart.Path == bmsFile.Path)) { bmsFile = result.ChangedCharts.Single(chart => chart.Path == bmsFile.Path); }

            Assert.AreEqual(1, result.CheckedFileCount);
            Assert.AreEqual(0, result.MissingInfoTargetCount);
            Assert.AreEqual(1, result.MissingEncodingTargetCount);
            Assert.AreEqual(1, result.HealthTargetCount);
            Assert.AreEqual(1, result.BmsResourceTargetCount);
            Assert.AreEqual(1, result.HealthFileExistsFallbackCount);
            Assert.AreEqual(1, lookupContext.FileExistsFallbackCount);
            Assert.AreEqual(1, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, bmsFile.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual("shift_jis", bmsFile.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.AreEqual(1, result.MaintenanceInfoUpsertCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 未取得の補完とリソーススキャンは無視と既存文字コードを保持し、新規解析だけが無視を引き継がないことを確認して、区分の混同を検出する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsResourceHealthPreservesIgnoredFlagUnlessNewAnalysis()
    {

        var service = new BmsLibraryMaintenanceService(1);
        using var caseWorkspace37 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace37.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n#TITLE Bms\r\n#WAV01 missing.wav\r\n#00111:01\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile bmsFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, new ResourceHealthMaintenanceSnapshot { Path = bmsFile.Path, Hash = bmsFile.Md5, Origin = MaintenanceInfoOrigin.Placeholder });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { Encoding = "shift_jis" });
            bmsFile = ChartFileProjection.WithMaintenance(bmsFile, bmsFile.ResourceHealthMaintenanceSnapshot with { FilesWarningIgnored = true });
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            bmsFile = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.MissingInformation,
                CreateDurableWriter(songDbPath)).ChangedCharts.Single();

            Assert.IsTrue(bmsFile.ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
            Assert.AreEqual("shift_jis", bmsFile.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.IsTrue(bmsFile.ResourceHealthMaintenanceSnapshot.GetWavHealth() < 100);

            File.WriteAllBytes(Path.Combine(tempDirectoryPath, "missing.wav"), []);
            bmsFile = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.ResourceScan,
                CreateDurableWriter(songDbPath)).ChangedCharts.Single();

            Assert.IsTrue(bmsFile.ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
            Assert.AreEqual("shift_jis", bmsFile.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.AreEqual(100, bmsFile.ResourceHealthMaintenanceSnapshot.GetWavHealth());

            bmsFile = service.UpdateMaintenanceInfo(
                [(bmsFile)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath)).ChangedCharts.Single();

            Assert.IsFalse(bmsFile.ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
            Assert.AreEqual("shift_jis", bmsFile.ResourceHealthMaintenanceSnapshot.Encoding);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// BMSとBMSONのリソーススキャンは、無視指定を保ったまま保存値と実配置の差だけで健康度を更新し、実SQLiteの無視列も1のままにする。
    /// 同値の再実行は書込みを呼ばず、保守値のハッシュが現在の譜面と一致しない行は保存値なしと同じく無視を外して文字コードを補完する。
    /// 無視の誤った解除、同値の再保存、不一致行の無視の引継ぎを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void UpdateMaintenanceInfo_ResourceScanKeepsIgnoredFlagAndUpdatesHealthFromPlacement(bool bmson, bool actualExists)
    {
        WithTemporarySongDb(databaseScope, songDbPath =>
        {
            string directory = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException("DBの親が必要です。");
            string path = Path.Combine(directory, bmson ? "chart.bmson" : "chart.bms");
            if (actualExists) { File.WriteAllBytes(Path.Combine(directory, "tone.wav"), []); }
            File.WriteAllText(path, bmson
                ? "{\"version\":\"1.0.0\",\"info\":{\"title\":\"test\",\"mode_hint\":\"beat-7k\"},\"sound_channels\":[{\"name\":\"tone.wav\",\"notes\":[{\"x\":1,\"y\":0,\"l\":0}]}]}"
                : "#TITLE test\r\n#WAV01 tone.wav\r\n#00111:01\r\n", new UTF8Encoding(false));
            ChartFile chart = bmson ? ChartTestValues.ReadBmson(path) : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ResourceHealthMaintenanceSnapshot stored = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart) with
            {
                Encoding = bmson ? "utf-8" : "shift_jis",
                FilesWarningIgnored = true,
                WavFilesDefined = 1,
                WavFilesExisting = actualExists ? 0 : 1
            };
            using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
            {
                db.InsertOrReplace(MaintenanceStorageMapping.ToStorage(stored), typeof(LR2SongDBExtended.maintenance));
            }
            chart = ChartFileProjection.WithMaintenance(chart with { Resources = null }, stored);
            int writes = 0;
            var service = new BmsLibraryMaintenanceService();
            Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> durable = CreateDurableWriter(songDbPath);
            CatalogMaintenanceWriteReceipt Write(CatalogMaintenanceWriteRequest request)
            {
                writes++;
                return durable(request);
            }

            MaintenanceWorkflowResult first = service.UpdateMaintenanceInfo([chart], MaintenanceEvaluationKind.ResourceScan, Write);
            ChartFile current = first.ChangedCharts.Single();
            Assert.AreEqual(1, writes);
            Assert.IsTrue(current.ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
            Assert.AreEqual(actualExists ? 1 : 0, current.ResourceHealthMaintenanceSnapshot.WavFilesExisting);
            Assert.AreEqual(stored.Encoding, current.ResourceHealthMaintenanceSnapshot.Encoding);
            using (LR2SongDBExtended db = databaseScope.OpenSongReadOnly(songDbPath))
            {
                LR2SongDBExtended.maintenance row = db.Table<LR2SongDBExtended.maintenance>().Single();
                Assert.AreEqual(true, row.is_files_warning_ignored);
            }

            MaintenanceWorkflowResult second = service.UpdateMaintenanceInfo([current], MaintenanceEvaluationKind.ResourceScan, Write);
            Assert.AreEqual(1, writes, "健康度が同じなら書込みません。");
            Assert.IsFalse(second.HasUpdates);

            ChartFile mismatched = current with { ResourceHealthMaintenanceSnapshot = current.ResourceHealthMaintenanceSnapshot with { Hash = "ffffffffffffffffffffffffffffffff" } };
            MaintenanceWorkflowResult third = service.UpdateMaintenanceInfo([mismatched], MaintenanceEvaluationKind.ResourceScan, Write);
            ChartFile reset = third.ChangedCharts.Single();
            Assert.IsFalse(reset.ResourceHealthMaintenanceSnapshot.FilesWarningIgnored);
            Assert.AreEqual(bmson ? "utf-8" : "shift_jis", reset.ResourceHealthMaintenanceSnapshot.Encoding);
        });
    }
    /// <summary>
    /// 拡張子別名を含む音声・画像・動画・任意画像の実FS照合と索引照合が同じ健全性を返し、索引利用時はFS fallbackを避けて意味差や二重照合を検出する。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_CacheAwareHealthMatchesFileExistsPathAndAvoidsFallback()
    {

        using var caseWorkspace38 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace38.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        Directory.CreateDirectory(Path.Combine(tempDirectoryPath, "audio"));
        Directory.CreateDirectory(Path.Combine(tempDirectoryPath, "image"));
        Directory.CreateDirectory(Path.Combine(tempDirectoryPath, "movie"));
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(Path.Combine(tempDirectoryPath, "audio", "hit.ogg"), "");
        File.WriteAllText(Path.Combine(tempDirectoryPath, "image", "pic.jpg"), "");
        File.WriteAllText(Path.Combine(tempDirectoryPath, "movie", "clip.mp4"), "");
        File.WriteAllText(Path.Combine(tempDirectoryPath, "stage.jpg"), "");
        File.WriteAllText(Path.Combine(tempDirectoryPath, "banner.bmp"), "");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n"
            + "#WAV01 audio\\hit.wav\r\n"
            + "#WAV02 audio\\missing.wav\r\n#00101:02\r\n"
            + "#BMP01 image\\pic.png\r\n"
            + "#BMP02 movie\\clip.mp4\r\n"
            + "#STAGEFILE stage.png\r\n"
            + "#BANNER banner.png\r\n"
            + "#BACKBMP missing_back.png\r\n"
            + "#00111:01\r\n"
            + "#00104:0102\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile legacyFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            ChartFile cacheAwareFile = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            ResourceHealthMaintenanceSnapshot legacyInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(legacyFile);

            var directoryLookupCache = new DirectoryResourceLookupCache();
            string[] relativeResources =
            [
                "audio\\hit.ogg",
                "image\\pic.jpg",
                "movie\\clip.mp4",
                "stage.jpg",
                "banner.bmp"
            ];
            directoryLookupCache.AddDir(tempDirectoryPath, relativeResources);
            var lookupContext = new ResourceHealthLookupContext(directoryLookupCache);
            ResourceHealthMaintenanceSnapshot cacheInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(cacheAwareFile, lookupContext);

            Assert.AreEqual(legacyInfo.WavFilesDefined, cacheInfo.WavFilesDefined);
            Assert.AreEqual(legacyInfo.WavFilesExisting, cacheInfo.WavFilesExisting);
            Assert.AreEqual(legacyInfo.BgaFilesDefined, cacheInfo.BgaFilesDefined);
            Assert.AreEqual(legacyInfo.BgaFilesExisting, cacheInfo.BgaFilesExisting);
            Assert.AreEqual(legacyInfo.MovieFilesDefined, cacheInfo.MovieFilesDefined);
            Assert.AreEqual(legacyInfo.MovieFilesExisting, cacheInfo.MovieFilesExisting);
            Assert.AreEqual(legacyInfo.StagefileExisting, cacheInfo.StagefileExisting);
            Assert.AreEqual(legacyInfo.BannerExisting, cacheInfo.BannerExisting);
            Assert.AreEqual(legacyInfo.BackbmpExisting, cacheInfo.BackbmpExisting);
            Assert.IsTrue(lookupContext.CacheHitCount >= 6);
            Assert.AreEqual(0, lookupContext.FileExistsFallbackCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 索引がない実資源照合は音声・画像・動画・任意画像ごとのFS fallbackを診断へ残し、種類別の観測欠落を検出する。
    /// </summary>
    [TestMethod]
    public void UpdateMaintenanceInfo_ReportsFallbackKinds()
    {

        using var caseWorkspace39 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace39.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        File.WriteAllText(
            bmsFilePath,
            "#PLAYER 1\r\n"
            + "#WAV01 sub\\missing.wav\r\n"
            + "#BMP01 image\\missing.png\r\n"
            + "#BMP02 movie\\missing.mp4\r\n"
            + "#STAGEFILE missing_stage.png\r\n"
            + "#00111:01\r\n"
            + "#00104:0102\r\n",
            Encoding.GetEncoding("shift_jis", new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(bmsFilePath));
            var lookupContext = new ResourceHealthLookupContext(null);
            ResourceHealthMaintenanceSnapshot info = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(file, lookupContext);

            Assert.IsTrue(lookupContext.FileExistsFallbackCount >= 4);
            Assert.IsTrue(lookupContext.AudioFileExistsFallbackCount >= 1);
            Assert.IsTrue(lookupContext.ImageFileExistsFallbackCount >= 1);
            Assert.IsTrue(lookupContext.MovieFileExistsFallbackCount >= 1);
            Assert.IsTrue(lookupContext.OptionalImageFileExistsFallbackCount >= 1);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 壊れたBmsonと正常Bmsonが混在しても正常対象だけを実保守保存し、解析失敗一件と正常対象の保守値・保存行を確認する。
    /// </summary>
    /// <remarks>実入力の読取りと実SQLite書込みを保ち、保存receiptを通った現在値を観測する。</remarks>
    [TestMethod]
    public void UpdateMaintenanceInfo_BmsonParseFailure_DoesNotAbortMaintenance()
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace40 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace40.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string invalidBmsonPath = Path.Combine(tempDirectoryPath, "invalid.bmson");
        string validBmsonPath = Path.Combine(tempDirectoryPath, "valid.bmson");
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        File.WriteAllText(invalidBmsonPath, "{ \"info\": { \"title\": \"Broken\" }, \"bga\": \"unterminated", new UTF8Encoding(false));
        File.WriteAllText(
            validBmsonPath,
            "{ \"info\": { \"title\": \"Valid\", \"artist\": \"Artist\" }, \"sound_channels\": [{ \"name\": \"missing.wav\", \"notes\": [{\"x\":1,\"y\":0}] }] }",
            new UTF8Encoding(false));
        try
        {
            ChartFile invalidRow = CreateBmsonSong(invalidBmsonPath, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            ChartFile validRow = ChartTestValues.ReadBmson(validBmsonPath);
            BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, songDb =>
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.CreateTable<LR2SongDB.song>();
            });

            MaintenanceWorkflowResult result = service.UpdateMaintenanceInfo(
                [(invalidRow), (validRow)],
                kind: MaintenanceEvaluationKind.NewAnalysis,
                CreateDurableWriter(songDbPath));

            Assert.IsTrue(result.HasUpdates);
            Assert.AreEqual(2, result.BmsonResourceTargetCount);
            Assert.AreEqual(1, result.BmsonReparsedCount);
            Assert.AreEqual(1, result.BmsonReparseFailedCount);
            Assert.AreEqual(1, result.MaintenanceInfoUpsertCount);
            Assert.AreEqual(0, result.SongMetadataUpdateCount);
            validRow = result.ChangedCharts.Single(chart => chart.Path == validRow.Path);
            Assert.AreEqual("Valid", validRow.RawTitle);
            Assert.AreEqual(1, validRow.ResourceHealthMaintenanceSnapshot.WavFilesDefined);
            Assert.AreEqual(0, validRow.ResourceHealthMaintenanceSnapshot.WavFilesExisting);

            using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
            {
                List<LR2SongDBExtended.maintenance> rows = [.. songDb.Table<LR2SongDBExtended.maintenance>()];
                Assert.AreEqual(1, rows.Count);
                Assert.AreEqual(validRow.Path, rows[0].path);
            }
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 実DBの指定した古い保守行だけを削除し、現在BMS・Bmsonの行を保持して、形式や対象範囲を越えた削除を検出する。
    /// </summary>
    [TestMethod]
    public void DeleteMaintenanceRows_DeletesOnlyRequestedRows()
    {
        using var caseWorkspace41 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace41.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string songDbPath = Path.Combine(tempDirectoryPath, "song.db");
        try
        {
            ChartFile bms = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            bms = bms with { Path = Path.Combine(tempDirectoryPath, "chart.bms") };
            ChartFile bmson = CreateBmsonSong(Path.Combine(tempDirectoryPath, "chart.bmson"), "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
            using (LR2SongDBExtended songDb = databaseScope.OpenSongWrite(songDbPath))
            {
                songDb.CreateTable<LR2SongDBExtended.maintenance>();
                songDb.InsertOrReplace(new LR2SongDBExtended.maintenance { path = bms.Path, hash = bms.Md5 }, typeof(LR2SongDBExtended.maintenance));
                songDb.InsertOrReplace(new LR2SongDBExtended.maintenance { path = bmson.Path, hash = bmson.Md5, encoding = "utf-8" }, typeof(LR2SongDBExtended.maintenance));
                songDb.InsertOrReplace(new LR2SongDBExtended.maintenance { path = Path.Combine(tempDirectoryPath, "stale.bms"), hash = "cccccccccccccccccccccccccccccccc" }, typeof(LR2SongDBExtended.maintenance));
            }

            int deleted = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).DeleteMaintenanceRows([Path.Combine(tempDirectoryPath, "stale.bms")]);

            Assert.AreEqual(1, deleted);
            using (LR2SongDBExtended songDb = databaseScope.OpenSongReadOnly(songDbPath))
            {
                Assert.AreEqual(2, songDb.Table<LR2SongDBExtended.maintenance>().Count());
                Assert.IsTrue(songDb.Table<LR2SongDBExtended.maintenance>().Any(info => info.path == bms.Path));
                Assert.IsTrue(songDb.Table<LR2SongDBExtended.maintenance>().Any(info => info.path == bmson.Path));
            }
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// GB2312・Big5・韓国語CP949の実入力を利用者指定文字コードで再読解し、題名・artist・修正済み状態と保存対象へ反映して、指定無視や非ASCII文字の破損を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("gb2312", "\u7b80\u4f53\u6807\u9898", "\u7b80\u4f53\u4f5c\u8005")]
    [DataRow("big5", "\u7e41\u9ad4\u6a19\u984c", "\u7e41\u9ad4\u4f5c\u8005")]
    [DataRow("ks_c_5601-1987", "\ud55c\uad6d\uc5b4\uc81c\ubaa9", "\ud55c\uad6d\uc5b4\uc791\uac00")]
    public void EncodingAssignment_ReloadsRequestedEncodingAndMarksFixed(string encoding, string expectedTitle, string expectedArtist)
    {

        var service = new BmsLibraryMaintenanceService();
        using var caseWorkspace42 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempDirectoryPath = Path.Combine(caseWorkspace42.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectoryPath);
        string bmsFilePath = Path.Combine(tempDirectoryPath, "chart.bms");
        string bmsContent = "#TITLE " + expectedTitle + "\r\n#ARTIST " + expectedArtist + "\r\n#GENRE TEST\r\n";
        File.WriteAllText(
            bmsFilePath,
            bmsContent,
            Encoding.GetEncoding(encoding, new EncoderExceptionFallback(), new DecoderExceptionFallback()));
        try
        {
            ChartFile file = CreateFile("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            file = file with { Path = bmsFilePath };
            var info = new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, Encoding = "unknown", EncodingFixed = false };
            file = ChartFileProjection.WithMaintenance(file, info);

            EncodingAssignmentOutcome result = AssignEncoding(service, [file], encoding);
            if (result.ChangedCharts.Count > 0) { file = result.ChangedCharts.Single(); }

            Assert.AreEqual(expectedTitle, file.Title);
            Assert.AreEqual(expectedArtist, file.Artist);
            Assert.AreEqual(encoding, file.ResourceHealthMaintenanceSnapshot.Encoding);
            Assert.IsTrue(file.ResourceHealthMaintenanceSnapshot.EncodingFixed);
            CollectionAssert.AreEqual(new SongMetadataUpdate[] { SongMetadataUpdate.FromChart(file) }, result.SongMetadataUpdates);
            CollectionAssert.AreEqual(new ResourceHealthMaintenanceSnapshot[] { file.ResourceHealthMaintenanceSnapshot }, result.MaintenanceInfosToUpsert);
        }
        finally
        {
            if (Directory.Exists(tempDirectoryPath))
            {
                Directory.Delete(tempDirectoryPath, recursive: true);
            }
        }
    }

    /// <summary>
    /// 拡張子別名の資源存在結果を共有しても原記述のCP932長でLR2警告を別に判定し、存在キャッシュの再利用による互換長の混同を検出する。
    /// </summary>
    [TestMethod]
    public void BuildResourceHealthSnapshot_SharedExistenceCountsKeepOriginalLr2LengthsDistinct()
    {
        using var caseWorkspace43 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = Path.Combine(caseWorkspace43.RootDirectory, "BeMusicSeekerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string stem = new string('a', 259 - directory.Length - 1 - ".wav".Length);
            var cache = new DirectoryResourceLookupCache();
            cache.AddDir(directory, [stem + ".wav"]);
            var context = new ResourceHealthLookupContext(cache);
            ChartFile Parse(string extension, string hash) => BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(Path.Combine(directory, "chart.bms"),
                Encoding.ASCII.GetBytes("#WAV01 " + stem + extension + "\n#00111:01\n"), DateTime.UnixEpoch, hash, "sha256"));
            ChartFile wav = Parse(".wav", new string('a', 32));
            ChartFile flac = Parse(".flac", new string('b', 32));
            ResourceHealthMaintenanceSnapshot wavInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(wav, context);
            ResourceHealthMaintenanceSnapshot flacInfo = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(flac, context);
            Assert.AreEqual(1, wavInfo.WavFilesExisting);
            Assert.AreEqual(1, flacInfo.WavFilesExisting);
            Assert.AreEqual(1L, context.ResourceHealthSetCacheHitCount);
            Assert.AreEqual((int)Lr2CompatibilityWarningFlags.None, wavInfo.Lr2WarningFlags);
            Assert.AreEqual((int)Lr2CompatibilityWarningFlags.ResourcePathTooLong, flacInfo.Lr2WarningFlags);
            Assert.AreEqual(wavInfo.Lr2ResourceMaxRelativeCp932Bytes + 1, flacInfo.Lr2ResourceMaxRelativeCp932Bytes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ChartFile CreateProjectionOnlyBmsChart(
        string path,
        string md5,
        string stagefile = "",
        string backbmp = "",
        string banner = "",
        IReadOnlyList<string>? audioResourcePaths = null,
        IReadOnlyList<string>? visualResourcePaths = null)
    {
        return new ChartFile(kind: ChartFileKind.Bms, path: path, md5: md5, sha256: new string('a', 64), title: "Title", rawTitle: "Title", artist: "Artist", genre: string.Empty, folder: Path.GetFileName(Path.GetDirectoryName(path)), tag: string.Empty, levelText: string.Empty, level: null, mode: null, chartInfo: null, resources: TestChartResources.Create(audioResourcePaths, visualResourcePaths, stagefile, backbmp, banner), stagefile: stagefile, backbmp: backbmp, banner: banner);
    }

    private static ChartFile CreateResourceHealthChart(
        string path,
        string hash,
        int wavFilesDefined = 0,
        int wavFilesExisting = 0,
        int bgaFilesDefined = 0,
        int bgaFilesExisting = 0,
        int movieFilesDefined = 0,
        int movieFilesExisting = 0,
        bool isIgnored = false)
    {
        ChartFile file = CreateFile(hash);
        file = file with { Path = path };
        file = ChartFileProjection.WithMaintenance(file, new ResourceHealthMaintenanceSnapshot { Origin = MaintenanceInfoOrigin.Calculated, Path = file.Path, Hash = file.Md5, WavFilesDefined = wavFilesDefined, WavFilesExisting = wavFilesExisting, BgaFilesDefined = bgaFilesDefined, BgaFilesExisting = bgaFilesExisting, MovieFilesDefined = movieFilesDefined, MovieFilesExisting = movieFilesExisting, FilesWarningIgnored = isIgnored });
        return (file);
    }

    private static ChartFile CreateBmsonSong(string path, string md5)
    {
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = path,
            Folder = Path.GetDirectoryName(path),
            RawTitle = "Bmson Title",
            RawArtist = "Bmson Artist",
            Md5 = md5,
            Sha256 = new string('b', 64)
        };
        return song;
    }

    private static BeMusicSeeker.Models.ChartDetails CreateChartInfo(string md5, int notes)
    {
        return new BeMusicSeeker.Models.ChartDetails
        {
            md5 = md5,
            sha256 = new string('a', 64),
            parser_version = BmsLibraryDbGateway.CurrentChartInfoParserVersion,
            notes = notes
        };
    }

    private static Func<ChartFile, BeMusicSeeker.Models.ChartDetails> CreateChartInfoResolver(params BeMusicSeeker.Models.ChartDetails[] rows)
    {
        return chart =>
        {
            if (chart == null)
            {
                return null!;
            }
            return (rows ?? [])
                .Where(row => row != null)
                .FirstOrDefault(row => !string.IsNullOrWhiteSpace(chart.Sha256) && string.Equals(row.sha256, chart.Sha256, StringComparison.OrdinalIgnoreCase))
                ?? (rows ?? [])
                    .Where(row => row != null)
                    .FirstOrDefault(row => !string.IsNullOrWhiteSpace(chart.Md5) && string.Equals(row.md5, chart.Md5, StringComparison.OrdinalIgnoreCase))
                ?? null!;
        };
    }

    private static ResourceHealthIndexMutation BuildMaintenanceResourceHealthMutation(
        List<ChartFile> charts,
        ResourceHealthIndexUpdateMode resourceHealthIndexUpdateMode,
        bool resourceHealthIndexCurrent,
        bool workflowHasUpdates)
    {
        var targetSet = ResourceMaintenanceTargetSet.ForSubset(charts);
        return ResourceHealthIndexMutationPlanner.BuildMaintenanceMutation(
            targetSet,
            resourceHealthIndexUpdateMode,
            resourceHealthIndexCurrent,
            workflowHasUpdates);
    }

    private Func<CatalogMaintenanceWriteRequest, CatalogMaintenanceWriteReceipt> CreateDurableWriter(string songDbPath)
    {
        var owner = new CatalogMutationOwner(new CatalogOwnedCollectionOwner(), new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath));
        return owner.ApplyMaintenanceWrite;
    }

}
