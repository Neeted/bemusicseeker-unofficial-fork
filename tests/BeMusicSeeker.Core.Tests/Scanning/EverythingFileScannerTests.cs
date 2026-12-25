using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>
/// Everythingの応答から、譜面・資源の所有・照合値の索引を作り、健康度と配置推定が同じ索引を使えることを確かめます。
/// 期待する照合値は、大文字化した相対キーのUTF-16LEに対するxxHash32を別の実装で求めた定数です。
/// </summary>
[TestClass]
public sealed class EverythingFileScannerTests
{
    private TestWorkspace? ownedWorkspace;

    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>
    /// 保証：順不同の応答から、祖先を含む総所有と最寄りだけの自己所有、照合値、逆引き、ヒット数、テキストの対応を作り、
    /// 譜面・テキスト・folderinfoの各項目へ、その行の更新日時を対応付ける。
    /// 健康度と配置推定がファイルを確認し直さずに同じ索引を使える。ドライブルートの譜面も <c>C:\</c> として扱う。
    /// 検出する誤り：拡張子付きの親フォルダ名の切詰め、同じ接頭辞の兄弟への割当て、孤立した資源の登録、Windowsの大文字変換の混在、
    /// 日時の欠落と別の行の日時の登録、種別や所有者を取り違えた逆引き。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Scan_BuildsOwnershipHashesAndReverseLookupForConsumers(bool driveRoot)
    {
        string root = driveRoot ? @"C:\" : Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "library")).FullName;
        string looseRoot = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "loose")).FullName;
        string child = Path.Combine(root, "pack.ogg");
        string songs = Path.Combine(root, "Songs");
        // FILETIMEと日時の対応は、1601年からの100ナノ秒数として別に計算した定数です。
        TimedPath[] charts =
        [
            new(Path.Combine(songs, "s.bms"), 126256467061234567uL, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc).AddTicks(1234567)),
            new(Path.Combine(root, "root.bms"), 128940987040000000uL, new DateTime(2009, 8, 7, 6, 5, 4, DateTimeKind.Utc)),
            new(Path.Combine(child, "child.bms"), 130960799999999999uL, new DateTime(2015, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9999999))
        ];
        var readme = new TimedPath(Path.Combine(root, @"Songs2\readme.txt"), 132274532960000007uL, new DateTime(2020, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(7));
        var folderInfo = new TimedPath(Path.Combine(child, "folderinfo.txt"), 133414597235000000uL, new DateTime(2023, 10, 11, 1, 2, 3, DateTimeKind.Utc).AddTicks(5000000));
        // ドライブルートの配下では、どの資源も孤立しない。
        string[] orphans = driveRoot ? [] : [Path.Combine(looseRoot, "orphan.ogg")];
        EverythingFileScanner scanner = CreateScanner(query => GetExtensions(query) switch
        {
            string value when value.Contains("bms") => RespondWithTimes(folders: false, charts),
            string value when value.Contains("ogg") => EverythingResponseBuilder.ForFiles(false,
            [
                Path.Combine(root, @"Songs2\tone.wav"), Path.Combine(root, @"audio.ogg\tone.wav"), .. orphans, Path.Combine(root, @"audio.wav\tone.ogg"),
                Path.Combine(child, @"sound.jpg\tone.wav"), Path.Combine(root, @"audio.ogg\tone.ogg"), Path.Combine(root, "a.b.ogg")
            ]),
            string value when value.Contains("png") => EverythingResponseBuilder.ForFiles(false,
                Path.Combine(child, @"sound.jpg\cover.jpg"), Path.Combine(root, "\u01CB.png"), Path.Combine(root, @"audio.ogg\cover.png")),
            string value when value.Contains("txt") => RespondWithTimes(folders: false, readme, folderInfo),
            _ => EverythingResponseBuilder.ForFiles(false, Path.Combine(child, @"sound.jpg\video.mpg"), Path.Combine(root, @"audio.ogg\video.mpg"))
        });

        ChartScanExecutionResult execution = scanner.Scan([root, looseRoot], ChartDirectoryScanBuilder.ChartExtensions);

        Assert.IsTrue(execution.Success, execution.ErrorReason);
        Assert.AreEqual(ChartScanSource.Everything, execution.ScanSource);
        CollectionAssert.AreEquivalent(charts.Select(chart => chart.Path).ToArray(), execution.Result.ChartFilePaths.ToArray());
        AssertEntries(execution.Result.ChartFileEntriesByPath, charts);
        AssertEntries(execution.Result.TextFileEntriesByPath, readme, folderInfo);
        AssertEntries(execution.Result.FolderInfoFileEntriesByPath, folderInfo);
        CollectionAssert.AreEquivalent(new[] { root, child, songs }, execution.Result.ChartDirectories.ToArray());
        CollectionAssert.AreEqual(new[] { child }, execution.Result.ChartDirectoriesWithTextFiles.ToArray());
        CollectionAssert.AreEqual(new[] { folderInfo.Path }, execution.Result.FolderInfoFilePaths.ToArray());
        Assert.AreEqual(0, execution.Result.AudioRelativePathHashesByChartDirectory.Count, "資源の照合値は索引だけが持ちます。");
        Assert.AreEqual(6UL + (ulong)orphans.Length, execution.AudioQueryHitCount);
        Assert.AreEqual(6UL, execution.AudioAssignedCount);
        Assert.AreEqual(3UL, execution.ImageQueryHitCount);
        Assert.AreEqual(2UL, execution.MovieQueryHitCount);
        Assert.AreEqual(2UL, execution.TextQueryHitCount);

        DirectoryResourceLookupCache cache = execution.ResourceIndex.DirectoryLookupCache;
        Assert.AreEqual(3, cache.Count);
        Assert.IsTrue(cache.IsFullReverseLookupBuilt);
        DirectoryResourceLookupCache.Entry rootEntry = cache.GetEntryOrNull(root);
        AssertHashes(rootEntry.AudioRelativePathHashes, 0x4E880B6C, 0xCD9DC06C, 0xD3AA72EA, 0xC0821887, 0xE01C0DC5);
        AssertHashes(rootEntry.SelfOwnedAudioRelativePathHashes, 0x4E880B6C, 0xCD9DC06C, 0xC0821887, 0xE01C0DC5);
        AssertHashes(rootEntry.ImageRelativePathHashes, 0x064FF08E, 0x5C9056A9, 0x745CF05C);
        AssertHashes(rootEntry.SelfOwnedImageRelativePathHashes, 0x064FF08E, 0x745CF05C);
        AssertHashes(rootEntry.MovieRelativePathHashes, 0xF5E7743D, 0xCE65FD42);
        AssertHashes(rootEntry.SelfOwnedMovieRelativePathHashes, 0xF5E7743D);
        DirectoryResourceLookupCache.Entry childEntry = cache.GetEntryOrNull(child);
        AssertHashes(childEntry.AudioRelativePathHashes, 0x040EA5B9);
        AssertHashes(childEntry.SelfOwnedAudioRelativePathHashes, 0x040EA5B9);
        AssertHashes(childEntry.ImageRelativePathHashes, 0xA98283ED);
        AssertHashes(childEntry.SelfOwnedImageRelativePathHashes, 0xA98283ED);
        AssertHashes(childEntry.MovieRelativePathHashes, 0x86741D76);
        AssertHashes(childEntry.SelfOwnedMovieRelativePathHashes, 0x86741D76);
        DirectoryResourceLookupCache.Entry songsEntry = cache.GetEntryOrNull(songs);
        AssertHashes(songsEntry.AudioRelativePathHashes);
        AssertHashes(songsEntry.SelfOwnedAudioRelativePathHashes);
        AssertHashes(songsEntry.ImageRelativePathHashes);
        AssertHashes(songsEntry.SelfOwnedImageRelativePathHashes);
        AssertHashes(songsEntry.MovieRelativePathHashes);
        AssertHashes(songsEntry.SelfOwnedMovieRelativePathHashes);

        // どの種別でも、他の種別だけにある照合値からは候補を返しません。
        uint[] rootAudio = [0x4E880B6C, 0xCD9DC06C, 0xD3AA72EA, 0xC0821887, 0xE01C0DC5];
        uint[] rootImage = [0x064FF08E, 0x5C9056A9, 0x745CF05C];
        uint[] rootMovie = [0xF5E7743D, 0xCE65FD42];
        foreach (uint hash in (uint[])[.. rootAudio, .. rootImage, .. rootMovie, 0x040EA5B9, 0xA98283ED, 0x86741D76])
        {
            CollectionAssert.AreEqual(ExpectedDirectories(rootAudio, 0x040EA5B9), cache.GetDirectoriesByAudioRelativeHash(hash).ToArray(), $"音声 {hash:X8}");
            CollectionAssert.AreEqual(ExpectedDirectories(rootImage, 0xA98283ED), cache.GetDirectoriesByImageRelativeHash(hash).ToArray(), $"画像 {hash:X8}");
            CollectionAssert.AreEqual(ExpectedDirectories(rootMovie, 0x86741D76), cache.GetDirectoriesByMovieRelativeHash(hash).ToArray(), $"動画 {hash:X8}");

            string[] ExpectedDirectories(uint[] rootHashes, uint childHash)
                => rootHashes.Contains(hash) ? [root] : hash == childHash ? [child] : [];
        }

        AssertConsumersUseIndex(cache, root);
    }

    private static void AssertConsumersUseIndex(DirectoryResourceLookupCache cache, string root)
    {
        var context = new ResourceHealthLookupContext(cache);
        ChartFile chart = ChartTestValues.Empty() with
        {
            Path = Path.Combine(root, "root.bms"),
            Resources = TestChartResources.Create([@"audio.ogg\tone.wav", @"other.ogg\tone.wav"], ["\u01CB.png"])
        };
        ResourceHealthMaintenanceSnapshot health = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(chart, context);
        Assert.AreEqual(2, health.WavFilesDefined);
        Assert.AreEqual(1, health.WavFilesExisting, "親フォルダ名が違う資源は存在しません。");
        Assert.AreEqual(1, health.BgaFilesExisting, "索引と参照は同じ大文字変換を使います。");
        Assert.AreEqual(0, context.FileExistsFallbackCount);

        ChartFile target = ChartTestValues.Empty() with
        {
            Path = @"C:\pending\target.bms",
            Md5 = "target",
            RawTitle = "Song",
            RawArtist = "Artist",
            Artist = "Artist",
            Resources = TestChartResources.Create([@"audio.ogg\tone.wav"], [])
        };
        PackageInstallEstimationSnapshot snapshot = PackageInstallEstimationSnapshotBuilder.BuildForLooseEntries([PackageChartEntry.FromChart(target)]);
        InstallEstimationResult estimate = new BmsLibraryInstallEstimationService(new BmsLibraryOptionsSnapshot()).EstimateInstallationDirectory(
            snapshot, cache, false, ChartInstallationEstimateMode.Normal,
            _ => InstallEstimationMetadataNormalizer.BuildProfile([("Song", "Artist", "base.bms")]));
        Assert.AreEqual(root, estimate.SelectedCandidate?.DirectoryPath);
        Assert.AreEqual(1, estimate.CandidateDirectoryCountAfterBroadFilter);
    }

    /// <summary>
    /// 保証：譜面からの相対キーの先頭の空白だけを除き、途中の空白は残す。拡張子を除いた名前が空のファイルと、
    /// 譜面と同じディレクトリにある空白だけの名前は索引に入れない。譜面参照の正規化と同じ規則なので、参照から資源を引ける。
    /// 検出する誤り：譜面と同じディレクトリでの空白の残存、下位のディレクトリにある名前の空白の除去、空の名前の登録。
    /// </summary>
    [TestMethod]
    public void Scan_TrimsOnlyLeadingWhiteSpaceOfRelativeKey()
    {
        string root = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "library")).FullName;
        string sub = Path.Combine(root, "sub");
        EverythingFileScanner scanner = CreateScanner(query => GetExtensions(query) switch
        {
            string value when value.Contains("bms") => EverythingResponseBuilder.ForFiles(true, Path.Combine(root, "root.bms"), Path.Combine(sub, "sub.bms")),
            string value when value.Contains("ogg") => EverythingResponseBuilder.ForFiles(false,
                Path.Combine(root, " tone.wav"), Path.Combine(root, "   .wav"), Path.Combine(root, ".wav"),
                Path.Combine(sub, " tone.wav"), Path.Combine(sub, "   .wav"), Path.Combine(sub, ".wav"),
                Path.Combine(root, @" lead\tone.wav"), Path.Combine(root, @" lead\ tone.wav")),
            string value => EverythingResponseBuilder.ForFiles(value.Contains("txt"))
        });

        ChartScanExecutionResult execution = scanner.Scan([root], ChartDirectoryScanBuilder.ChartExtensions);

        Assert.IsTrue(execution.Success, execution.ErrorReason);
        Assert.AreEqual(8UL, execution.AudioQueryHitCount);
        DirectoryResourceLookupCache cache = execution.ResourceIndex.DirectoryLookupCache;
        // 順に「TONE」「LEAD\TONE」「LEAD\ TONE」「SUB\ TONE」「SUB\   」。
        AssertHashes(cache.GetEntryOrNull(root).AudioRelativePathHashes, 0x324026B0, 0x5AAE63D0, 0x2FD871D3, 0xC04386F8, 0x6940BE4B);
        AssertHashes(cache.GetEntryOrNull(root).SelfOwnedAudioRelativePathHashes, 0x324026B0, 0x5AAE63D0, 0x2FD871D3);
        AssertHashes(cache.GetEntryOrNull(sub).AudioRelativePathHashes, 0x324026B0);
        AssertHashes(cache.GetEntryOrNull(sub).SelfOwnedAudioRelativePathHashes, 0x324026B0);
        CollectionAssert.AreEqual(new[] { root, sub }, cache.GetDirectoriesByAudioRelativeHash(0x324026B0).ToArray());
        CollectionAssert.AreEqual(new[] { root }, cache.GetDirectoriesByAudioRelativeHash(0xC04386F8).ToArray());
    }

    /// <summary>保証：共有フォルダのルートでも、所有者の探索が共有名の手前で終わり、相対キーに共有名を含めない。</summary>
    [TestMethod]
    public void AssignOwners_HandlesUncRoot()
    {
        const string root = @"\\host\share";
        const string song = @"\\host\share\Songs";
        var names = new EverythingResourceNames();
        AddName(names, @"\\host\share\Songs\tone.wav");
        AddName(names, @"\\host\other\tone.wav");

        EverythingResourceOwnership ownership = EverythingResourceIndexBuilder.AssignOwners([root, song], names, maximumParallelism: 1);

        AssertHashes(ownership.Hashes[0], 0x739BD3F0);
        AssertHashes(ownership.SelfOwnedHashes[0]);
        AssertHashes(ownership.Hashes[1], 0x324026B0);
        AssertHashes(ownership.SelfOwnedHashes[1], 0x324026B0);
        Assert.AreEqual(1UL, ownership.AssignedCount);
    }

    /// <summary>保証：テキストを求めれば五つ、求めなければ四つの検索だけを行う。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Scan_RunsOnlyRequestedQueries(bool includeText)
    {
        string root = CaseWorkspace.RootDirectory;
        var queries = new System.Collections.Concurrent.ConcurrentQueue<string>();
        EverythingFileScanner scanner = CreateScanner(query =>
        {
            queries.Enqueue(query);
            return RespondWithOneFile(root, query);
        });

        ChartScanExecutionResult execution = scanner.Scan([root], ChartDirectoryScanBuilder.ChartExtensions, includeTextSurface: includeText);

        Assert.IsTrue(execution.Success, execution.ErrorReason);
        Assert.IsTrue(execution.IsComplete);
        Assert.AreEqual(includeText ? 5 : 4, queries.Count);
        Assert.AreEqual(includeText, execution.TextQueryMs.HasValue);
    }

    /// <summary>
    /// 保証：どの検索が失敗しても、部分結果のない失敗を返す。
    /// 他の四つの検索が一件ずつの応答を読み終えた後に失敗させ、結果がまだないために公開されなかっただけの成功を避ける。
    /// </summary>
    [TestMethod]
    [DataRow("bms")]
    [DataRow("ogg")]
    [DataRow("png")]
    [DataRow("mpg")]
    [DataRow("txt")]
    public void Scan_PublishesNothingWhenOneQueryFails(string failingExtension)
    {
        string root = CaseWorkspace.RootDirectory;
        var script = new LateFailureEverythingScript(
            otherQueryCount: 4,
            fails: query => GetExtensions(query).Contains(failingExtension),
            respond: query => RespondWithOneFile(root, query));

        ChartScanExecutionResult execution = new EverythingFileScanner(script.CreateClient()).Scan([root], ChartDirectoryScanBuilder.ChartExtensions);

        Assert.IsTrue(script.OthersWereRead, "他の検索の応答を読み終える前に失敗しました: " + execution.ErrorReason);
        Assert.IsFalse(execution.Success);
        Assert.IsFalse(execution.IsComplete);
        Assert.AreEqual(LateFailureEverythingScript.FailureReason, execution.ErrorReason);
        Assert.IsNull(execution.Result);
        Assert.IsNull(execution.ResourceIndex);
    }

    /// <summary>
    /// 保証：ディレクトリの追加照会は、成功なら応答を、失敗なら管理側の列挙を一回使う。両方が失敗したら走査全体を失敗とし、両方の原因を残す。
    /// 照会は、譜面の検索と同じ接続先で行い、応答の更新日時を各ディレクトリへ対応付ける。
    /// </summary>
    [TestMethod]
    [DataRow("everything")]
    [DataRow("fast")]
    [DataRow("both-fail")]
    public void Scan_DirectorySurfaceFallsBackOnce(string scenario)
    {
        string root = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "root")).FullName;
        string indexed = Path.Combine(root, "Indexed");
        string actual = Directory.CreateDirectory(Path.Combine(root, "Actual")).FullName;
        TimedPath[] answered =
        [
            new(root, 129383136010000003uL, new DateTime(2011, 1, 1, 0, 0, 1, DateTimeKind.Utc).AddTicks(3)),
            new(indexed, 129835301500000001uL, new DateTime(2012, 6, 7, 8, 9, 10, DateTimeKind.Utc).AddTicks(1))
        ];
        var transport = ScriptedEverythingTransport.CreateWithLateSessionPipe(query =>
        {
            if (!query.StartsWith("folder:", StringComparison.Ordinal))
            {
                string extensions = GetExtensions(query);
                return EverythingResponseBuilder.ForFiles(extensions.Contains("bms") || extensions.Contains("txt"));
            }
            if (scenario == "everything")
            {
                return RespondWithTimes(folders: true, answered);
            }
            if (scenario == "both-fail")
            {
                Directory.Delete(root, recursive: true);
            }
            return [];
        });

        ChartScanExecutionResult execution = new EverythingFileScanner(transport.CreateClient())
            .Scan([root], ChartDirectoryScanBuilder.ChartExtensions, includeDirectorySurface: true);

        // 不在だった優先名、5つの検索、追加の照会。
        Assert.AreEqual(7, transport.OpenedNames.Count);
        Assert.IsTrue(transport.OpenedNames.Skip(1).All(name => name == ScriptedEverythingTransport.LegacyPipeName));
        if (scenario == "both-fail")
        {
            Assert.IsFalse(execution.Success);
            Assert.IsNull(execution.Result);
            StringAssert.Contains(execution.ErrorReason, root);
            StringAssert.Contains(execution.ErrorReason, "(everything: ");
            return;
        }
        Assert.IsTrue(execution.Success, execution.ErrorReason);
        if (scenario == "everything")
        {
            AssertEntries(execution.Result.DirectoryEntriesByPath, answered);
        }
        else
        {
            CollectionAssert.AreEquivalent(new[] { root, actual }, execution.Result.DirectoryEntriesByPath.Keys.ToArray());
        }
        Assert.AreEqual(scenario == "everything", execution.DirectoryQueryMs.HasValue);
    }

    /// <summary>
    /// 保証：照合値の区間の境界と16ビットを超えるディレクトリ番号でも、並列度によらず、単純な辞書と同じキー・候補・順序の逆引きを作る。
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(4)]
    public void BuildReverseLookup_MatchesSimpleDictionaryAcrossBoundaries(int parallelism)
    {
        uint[] boundaries = [0x00000001, 0x00FFFFFF, 0x01000000, 0x7FFFFFFF, 0x80000000, 0xFEFFFFFF, 0xFF000000, 0xFFFFFFFF];
        foreach (int directoryCount in new[] { 0, 1, 65535, 65536, 65537 })
        {
            string[] directories = [.. Enumerable.Range(0, directoryCount).Select(index => @"C:\" + index.ToString("D5"))];
            uint[][] hashes = new uint[directoryCount][];
            Array.Fill(hashes, []);
            for (int index = 0; index < directoryCount; index++)
            {
                // 端のディレクトリは境界値をすべて共有し、途中は一つの境界値と固有の値だけを持つ。
                if (index == 0 || index >= directoryCount - 2)
                {
                    hashes[index] = boundaries;
                }
                else if (index % 4096 == 0)
                {
                    hashes[index] = [.. new[] { boundaries[index / 4096 % boundaries.Length], 0x40000000u + (uint)index }.Order()];
                }
            }
            var expected = new SortedDictionary<uint, List<string>>();
            for (int index = 0; index < directoryCount; index++)
            {
                foreach (uint hash in hashes[index])
                {
                    if (!expected.TryGetValue(hash, out List<string>? candidates))
                    {
                        expected.Add(hash, candidates = []);
                    }
                    candidates.Add(directories[index]);
                }
            }

            Dictionary<uint, string[]> actual = EverythingResourceIndexBuilder.BuildReverseLookup(directories, hashes, parallelism);

            CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray(), $"directories={directoryCount}");
            foreach ((uint hash, List<string> candidates) in expected)
            {
                CollectionAssert.AreEqual(candidates, actual[hash], $"directories={directoryCount} hash={hash:X8}");
            }
        }
    }

    private static EverythingFileScanner CreateScanner(Func<string, byte[]> respond)
        => new(new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(respond)).CreateClient());

    /// <param name="FileTime">応答に入れるFILETIME。</param>
    /// <param name="Expected"><paramref name="FileTime"/> が表す日時。製品の変換を使わずに求めた値です。</param>
    private sealed record TimedPath(string Path, ulong FileTime, DateTime Expected);

    private static byte[] RespondWithTimes(bool folders, params TimedPath[] paths)
        => new EverythingResponseBuilder
        {
            Folders = folders,
            Properties = EverythingResponseBuilder.PathAndTime,
            Items = [.. paths.Select(path => new EverythingResponseBuilder.Item(System.Text.Encoding.UTF8.GetBytes(path.Path), path.FileTime))]
        }.ToResponse();

    /// <summary>登録したキー、項目のパス、更新日時の組が、過不足なく一致することを確かめます。</summary>
    private static void AssertEntries(Dictionary<string, RootFileEnumerationEntry> actual, params TimedPath[] expected)
        => CollectionAssert.AreEquivalent(
            expected.Select(path => (path.Path, path.Path, (DateTime?)path.Expected)).ToArray(),
            actual.Select(pair => (pair.Key, pair.Value.Path, pair.Value.LastWriteTimeUtc)).ToArray());

    /// <summary>検索ごとに、対象の種類のファイルを一件返します。</summary>
    private static byte[] RespondWithOneFile(string root, string query)
    {
        string extensions = GetExtensions(query);
        string name = new[] { "a.bms", "a.ogg", "a.png", "a.mpg", "a.txt" }.Single(candidate => extensions.Contains(candidate[2..]));
        return EverythingResponseBuilder.ForFiles(name is "a.bms" or "a.txt", Path.Combine(root, name));
    }

    /// <summary>ルートのパスに含まれる文字を拡張子と取り違えないよう、検索式の拡張子の部分だけを返します。</summary>
    private static string GetExtensions(string query) => query[query.LastIndexOf("<ext:", StringComparison.Ordinal)..];

    private static void AddName(EverythingResourceNames names, string path)
        => names.Add(new EverythingRow(System.Text.Encoding.UTF8.GetBytes(path), System.Text.Encoding.UTF8.GetByteCount(path[..(path.LastIndexOf('\\') + 1)]), null));

    private static void AssertHashes(IEnumerable<uint> actual, params uint[] expected)
        => CollectionAssert.AreEquivalent(expected, actual.ToArray());
}
