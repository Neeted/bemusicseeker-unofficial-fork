using System.Collections;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartDirectoryScanBuilderTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>ケース開始後だけ利用できる、可変ファイル領域の所有者です。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>constructorと既存field準備の成功後にケース専有領域を取得します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>既存finallyと接続・Task終端の後にケース専有領域を回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();


    /// <summary>絶対drive rootと通常の子・prefixだけ似た兄弟を分け、root集約と最近傍の自己所有を三種別で保持する。</summary>
    [TestMethod]
    public void BuildFromAbsolutePaths_PreservesDriveRootAndDescendantOwnership()
    {
        const string root = @"C:\";
        const string child = @"C:\Songs";
        const string sibling = @"C:\Songs2";
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [@"C:\root.bms", @"C:\Songs\child.bmson", @"C:\Songs2\sibling.bms"],
            [@"C:\tone.wav", @"C:\Songs\childonly.ogg", @"C:\Songs2\sibling.wav"],
            [@"C:\cover.png", @"C:\Songs\cover.jpg"],
            [@"C:\video.mpg", @"C:\Songs\video.mpg"]);
        CollectionAssert.AreEquivalent(new[] { root, child, sibling }, scan.ChartDirectories.ToArray());
        Check(scan.AudioRelativePathHashesByChartDirectory[root], "tone", @"Songs\childonly", @"Songs2\sibling");
        Check(scan.SelfOwnedAudioRelativePathHashesByChartDirectory[root], "tone");
        Check(scan.AudioRelativePathHashesByChartDirectory[child], "childonly");
        Check(scan.SelfOwnedAudioRelativePathHashesByChartDirectory[child], "childonly");
        Check(scan.AudioRelativePathHashesByChartDirectory[sibling], "sibling");
        Check(scan.ImageRelativePathHashesByChartDirectory[root], "cover", @"Songs\cover");
        Check(scan.SelfOwnedImageRelativePathHashesByChartDirectory[root], "cover");
        Check(scan.ImageRelativePathHashesByChartDirectory[child], "cover");
        Check(scan.SelfOwnedImageRelativePathHashesByChartDirectory[child], "cover");
        Check(scan.MovieRelativePathHashesByChartDirectory[root], "video", @"Songs\video");
        Check(scan.SelfOwnedMovieRelativePathHashesByChartDirectory[root], "video");
        Check(scan.MovieRelativePathHashesByChartDirectory[child], "video");
        Check(scan.SelfOwnedMovieRelativePathHashesByChartDirectory[child], "video");

        static void Check(uint[] actual, params string[] keys) =>
            CollectionAssert.AreEquivalent(keys.Select(ChartResourceKeyHash.GetLookupHash).ToArray(), actual);
    }

    /// <summary>
    /// 譜面の走査は、音声・画像・動画をパスだけで返して日時・サイズを取得せず、譜面・TXTの値とディレクトリの日時は保つ。
    /// 資源の件数分の属性取得が戻る誤りと、差分判定に使う譜面の日時を落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    public void CreateEnumerationGroups_RequestsMetadataOnlyForChartsTextAndDirectories()
    {
        string root = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "groups")).FullName;
        DateTime writeTime = new(2026, 6, 5, 1, 2, 3, DateTimeKind.Utc);
        (string Group, string Path, bool HasMetadata)[] files =
        [
            (ChartDirectoryScanBuilder.ChartGroupName, Path.Combine(root, "chart.bms"), true),
            (ChartDirectoryScanBuilder.AudioGroupName, Path.Combine(root, "tone.wav"), false),
            (ChartDirectoryScanBuilder.ImageGroupName, Path.Combine(root, "bg.png"), false),
            (ChartDirectoryScanBuilder.MovieGroupName, Path.Combine(root, "movie.mp4"), false),
            (ChartDirectoryScanBuilder.TextGroupName, Path.Combine(root, "readme.txt"), true)
        ];
        foreach ((_, string path, _) in files)
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            File.SetLastWriteTimeUtc(path, writeTime);
        }

        RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles([root],
            ChartDirectoryScanBuilder.CreateEnumerationGroups(ChartDirectoryScanBuilder.ChartExtensions, includeDirectoryMetadata: true));

        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(result), result.IncompleteReason);
        foreach ((string group, string path, bool hasMetadata) in files)
        {
            RootFileEnumerationEntry entry = result.GetEntries(group).Single();
            Assert.AreEqual(path, entry.Path);
            Assert.AreEqual(1UL, result.GetQueryHitCount(group), group);
            Assert.AreEqual(hasMetadata ? writeTime : null, entry.LastWriteTimeUtc, group);
            Assert.AreEqual(hasMetadata ? 3L : null, entry.FileSize, group);
        }
        Assert.IsTrue(result.GetEntries(RootFileEnumerationService.DirectoriesGroupName).Single().LastWriteTimeUtc.HasValue);
    }

    /// <summary>保証：空白を含む資源名の所有先と逆引きは、管理側の走査でもEverythingの走査と一致する。</summary>
    [TestMethod]
    public void BuildFromAbsolutePaths_PreservesWhiteSpaceInResourceNames()
    {
        string root = Path.Combine(CaseWorkspace.RootDirectory, "library");
        string sub = Path.Combine(root, "sub");
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [Path.Combine(root, "root.bms"), Path.Combine(sub, "sub.bms")],
            WhiteSpaceResourceNameExpectations.AudioFiles(root, sub), [], []);

        WhiteSpaceResourceNameExpectations.AssertIndex(LibraryResourceIndex.CreateFromScanResult(scan).DirectoryLookupCache, root, sub);
    }

    /// <summary>
    /// 拡張子に似た別親を保持し同一親の末尾aliasだけをまとめ、親子譜面では三種別の集約と自己所有を区別する。
    /// </summary>
    [TestMethod]
    public void BuildFromAbsolutePaths_PreservesDirectoryNamesAndLeafAliasesWithNearestOwnership()
    {
        const string root = @"C:\identity";
        const string child = @"C:\identity\pack.ogg";
        ChartScanResult scan = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [root + @"\root.bms", child + @"\child.bms"],
            [root + @"\audio.ogg\tone.wav", root + @"\audio.ogg\tone.ogg", root + @"\audio.wav\tone.ogg", child + @"\sound.jpg\tone.wav"],
            [root + @"\image.bmp\cover.jpg", root + @"\image.bmp\cover.png", root + @"\image.png\cover.png", child + @"\sound.jpg\cover.jpg"],
            [child + @"\sound.jpg\video.mpg"]);
        AssertHashes(scan.AudioRelativePathHashesByChartDirectory[root], @"audio.ogg\tone", @"audio.wav\tone", @"pack.ogg\sound.jpg\tone");
        AssertHashes(scan.SelfOwnedAudioRelativePathHashesByChartDirectory[root], @"audio.ogg\tone", @"audio.wav\tone");
        AssertHashes(scan.AudioRelativePathHashesByChartDirectory[child], @"sound.jpg\tone");
        AssertHashes(scan.SelfOwnedAudioRelativePathHashesByChartDirectory[child], @"sound.jpg\tone");
        AssertHashes(scan.ImageRelativePathHashesByChartDirectory[root], @"image.bmp\cover", @"image.png\cover", @"pack.ogg\sound.jpg\cover");
        AssertHashes(scan.SelfOwnedImageRelativePathHashesByChartDirectory[root], @"image.bmp\cover", @"image.png\cover");
        AssertHashes(scan.ImageRelativePathHashesByChartDirectory[child], @"sound.jpg\cover");
        AssertHashes(scan.SelfOwnedImageRelativePathHashesByChartDirectory[child], @"sound.jpg\cover");
        AssertHashes(scan.MovieRelativePathHashesByChartDirectory[root], @"pack.ogg\sound.jpg\video");
        AssertHashes(scan.SelfOwnedMovieRelativePathHashesByChartDirectory[root]);
        AssertHashes(scan.MovieRelativePathHashesByChartDirectory[child], @"sound.jpg\video");
        AssertHashes(scan.SelfOwnedMovieRelativePathHashesByChartDirectory[child], @"sound.jpg\video");

        static void AssertHashes(uint[] actual, params string[] literalKeys) =>
            CollectionAssert.AreEquivalent(literalKeys.Select(ChartResourceKeyHash.GetLookupHash).ToArray(), actual);
    }

    /// <summary>
    /// 譜面直下から入れ子の音声・画像を走査し、所有フォルダへ各一件だけ集約して誤分類や重複を検出する。
    /// </summary>
    /// <remarks>実ファイルシステムの列挙結果とメタデータを観測するため、一時フォルダ内の実入力を使用する。</remarks>
    [TestMethod]
    public void BuildFromRoots_AggregatesResourcesIntoOwningChartDirectory()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirScan_" + Guid.NewGuid().ToString("N"));
        string chartDir = Path.Combine(tempRoot, "song");
        string nestedResourceDir = Path.Combine(chartDir, "sound");
        string imageDir = Path.Combine(chartDir, "image");
        Directory.CreateDirectory(nestedResourceDir);
        Directory.CreateDirectory(imageDir);
        File.WriteAllText(Path.Combine(chartDir, "chart.bms"), "#PLAYER 1");
        File.WriteAllText(Path.Combine(nestedResourceDir, "00.wav"), "audio");
        File.WriteAllText(Path.Combine(imageDir, "bg.jpg"), "image");
        try
        {
            ChartScanResult result = ChartDirectoryScanTestSupport.BuildFromRoots([tempRoot]);

            CollectionAssert.Contains(result.ChartDirectories.ToList(), chartDir);
            Assert.AreEqual(1, result.ChartFilePaths.Count);
            Assert.IsTrue(result.AudioRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? audioRelativeHashes));
            Assert.IsTrue(result.ImageRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? imageRelativeHashes));
            Assert.AreEqual(1, audioRelativeHashes!.Length);
            Assert.AreEqual(1, imageRelativeHashes!.Length);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    /// <summary>
    /// 親子双方に譜面があるとき集約キーは各祖先、自己所有キーは最寄りの譜面フォルダだけに属し、所有先の混同を検出する。
    /// </summary>
    /// <remarks>実ファイルシステムの列挙結果とメタデータを観測するため、一時フォルダ内の実入力を使用する。</remarks>
    [TestMethod]
    public void BuildFromRoots_AssignsAggregateOwnershipToAllAncestorChartDirectories_AndSelfOwnedToNearestChartDirectory()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirNearest_" + Guid.NewGuid().ToString("N"));
        string rootChartDir = Path.Combine(tempRoot, "rootchart");
        string nestedChartDir = Path.Combine(rootChartDir, "subchart");
        string nestedSoundDir = Path.Combine(nestedChartDir, "sound");
        Directory.CreateDirectory(nestedSoundDir);
        File.WriteAllText(Path.Combine(rootChartDir, "root.bms"), "#PLAYER 1");
        File.WriteAllText(Path.Combine(nestedChartDir, "sub.bmson"), "{\"version\":\"1.0.0\",\"info\":{\"title\":\"Sub\",\"artist\":\"Artist\"},\"lines\":[{\"y\":0}]}");
        File.WriteAllText(Path.Combine(nestedSoundDir, "01.ogg"), "audio");
        try
        {
            ChartScanResult result = ChartDirectoryScanTestSupport.BuildFromRoots([tempRoot]);

            Assert.IsTrue(result.AudioRelativePathHashesByChartDirectory.TryGetValue(rootChartDir, out uint[]? rootRelativeHashes));
            Assert.IsTrue(result.AudioRelativePathHashesByChartDirectory.TryGetValue(nestedChartDir, out uint[]? nestedRelativeHashes));
            CollectionAssert.Contains(rootRelativeHashes!, ChartResourceKeyHash.GetLookupHash(Path.Combine("subchart", "sound", "01")));
            CollectionAssert.Contains(nestedRelativeHashes!, ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "01")));
            CollectionAssert.Contains(result.SelfOwnedAudioRelativePathHashesByChartDirectory[nestedChartDir], ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "01")));
            Assert.AreEqual(0, result.SelfOwnedAudioRelativePathHashesByChartDirectory[rootChartDir].Length);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    /// <summary>
    /// 同名音声が直下と子フォルダにあるとき相対パスを区別し、画像も譜面基準のキーで引けることから同名衝突を検出する。
    /// </summary>
    /// <remarks>実ファイルシステムの列挙結果とメタデータを観測するため、一時フォルダ内の実入力を使用する。</remarks>
    [TestMethod]
    public void BuildFromRoots_PathAwareResourcesUseChartRelativeKeys()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirRelative_" + Guid.NewGuid().ToString("N"));
        string chartDir = Path.Combine(tempRoot, "song");
        string nestedAudioDir = Path.Combine(chartDir, "sound");
        string nestedImageDir = Path.Combine(chartDir, "clock");
        Directory.CreateDirectory(nestedAudioDir);
        Directory.CreateDirectory(nestedImageDir);
        File.WriteAllText(Path.Combine(chartDir, "chart.bms"), "#PLAYER 1");
        File.WriteAllText(Path.Combine(chartDir, "bgm1.wav"), "flat");
        File.WriteAllText(Path.Combine(nestedAudioDir, "bgm1.wav"), "nested");
        File.WriteAllText(Path.Combine(nestedImageDir, "00_001_00.bmp"), "image");
        try
        {
            ChartScanResult result = ChartDirectoryScanTestSupport.BuildFromRoots([tempRoot]);

            Assert.IsTrue(result.AudioRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? audioRelativeHashes));
            Assert.IsTrue(result.ImageRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? imageRelativeHashes));

            uint flatRelativeHash = ChartResourceKeyHash.GetLookupHash("bgm1");
            uint nestedRelativeHash = ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "bgm1"));
            uint imageRelativeHash = ChartResourceKeyHash.GetLookupHash(Path.Combine("clock", "00_001_00"));

            CollectionAssert.AreEquivalent(new[] { flatRelativeHash, nestedRelativeHash }, audioRelativeHashes!);
            CollectionAssert.Contains(imageRelativeHashes!.ToList(), imageRelativeHash);
            Assert.AreNotEqual(flatRelativeHash, nestedRelativeHash);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    /// <summary>
    /// 直下の説明文だけを譜面フォルダの有無判定に使い、深い階層のfolderinfoと更新日時も保持して説明文との混同を検出する。
    /// </summary>
    /// <remarks>実ファイルシステムの列挙結果とメタデータを観測するため、一時フォルダ内の実入力を使用する。</remarks>
    [TestMethod]
    public void BuildFromRoots_TextGroupUsesOnlyDirectChartDirectoryTxtFiles()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirText_" + Guid.NewGuid().ToString("N"));
        string directChartDir = Path.Combine(tempRoot, "direct");
        string nestedChartDir = Path.Combine(tempRoot, "nested");
        Directory.CreateDirectory(directChartDir);
        Directory.CreateDirectory(Path.Combine(nestedChartDir, "docs"));
        string rootFolderInfo = Path.Combine(tempRoot, "folderinfo.txt");
        string nestedFolderInfo = Path.Combine(nestedChartDir, "docs", "folderinfo.txt");
        File.WriteAllText(Path.Combine(directChartDir, "chart.bms"), "#PLAYER 1");
        File.WriteAllText(Path.Combine(directChartDir, "readme.txt"), "text");
        File.WriteAllText(Path.Combine(nestedChartDir, "chart.bms"), "#PLAYER 1");
        File.WriteAllText(Path.Combine(nestedChartDir, "docs", "readme.txt"), "text");
        File.WriteAllText(rootFolderInfo, "#TITLE Root");
        File.WriteAllText(nestedFolderInfo, "#TITLE Nested");
        DateTime rootFolderInfoTimestamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(rootFolderInfo, rootFolderInfoTimestamp);
        try
        {
            ChartScanResult result = ChartDirectoryScanTestSupport.BuildFromRoots([tempRoot]);

            CollectionAssert.Contains(result.ChartDirectoriesWithTextFiles.ToList(), directChartDir);
            CollectionAssert.DoesNotContain(result.ChartDirectoriesWithTextFiles.ToList(), nestedChartDir);
            CollectionAssert.Contains(result.FolderInfoFilePaths.ToList(), rootFolderInfo);
            CollectionAssert.Contains(result.FolderInfoFilePaths.ToList(), nestedFolderInfo);
            CollectionAssert.DoesNotContain(result.FolderInfoFilePaths.ToList(), Path.Combine(directChartDir, "readme.txt"));
            Assert.IsTrue(result.FolderInfoFileEntriesByPath.TryGetValue(rootFolderInfo, out RootFileEnumerationEntry? rootFolderInfoEntry));
            Assert.AreEqual(rootFolderInfoTimestamp, rootFolderInfoEntry!.LastWriteTimeUtc);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    /// <summary>
    /// 存在しない走査ルートは未完了の失敗理由と結果なしを返し、空の正常走査として扱う誤りを検出する。
    /// </summary>
    [TestMethod]
    public void TryBuildFromRoots_MissingRootReturnsIncompleteFailure()
    {
        string missingRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirMissing_" + Guid.NewGuid().ToString("N"));

        bool succeeded = ChartDirectoryScanBuilder.TryBuildFromRoots([missingRoot], out ChartScanResult result, out string failureReason);

        Assert.IsFalse(succeeded);
        Assert.IsNull(result);
        StringAssert.Contains(failureReason, "root_missing_or_unavailable:");
    }

    /// <summary>
    /// 長い実パスの譜面・音声・画像・説明文を走査結果へ揃え、通常長のパス制約による欠落を検出する。
    /// </summary>
    /// <remarks>実ファイルシステムの列挙結果とメタデータを観測するため、一時フォルダ内の実入力を使用する。</remarks>
    [TestMethod]
    public void TryBuildFromRoots_LongPathChartResourcesAndTextUseLongPathFileSystem()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirLong_" + Guid.NewGuid().ToString("N"));
        string chartDir = BuildLongDirectoryPath(tempRoot, "song");
        string audioDir = Path.Combine(chartDir, "sound");
        string imageDir = Path.Combine(chartDir, "image");
        string chartPath = Path.Combine(chartDir, "chart.bms");
        string audioPath = Path.Combine(audioDir, "hit.wav");
        string imagePath = Path.Combine(imageDir, "bg.png");
        string textPath = Path.Combine(chartDir, "readme.txt");
        LongPathFileSystem.CreateDirectory(audioDir);
        LongPathFileSystem.CreateDirectory(imageDir);
        WriteAllText(chartPath, "#PLAYER 1");
        WriteAllText(audioPath, "audio");
        WriteAllText(imagePath, "image");
        WriteAllText(textPath, "text");

        try
        {
            bool succeeded = ChartDirectoryScanBuilder.TryBuildFromRoots([tempRoot], out ChartScanResult result, out string failureReason);

            Assert.IsTrue(succeeded, failureReason);
            CollectionAssert.Contains(result.ChartFilePaths.ToList(), chartPath);
            CollectionAssert.Contains(result.ChartDirectories.ToList(), chartDir);
            CollectionAssert.Contains(result.ChartDirectoriesWithTextFiles.ToList(), chartDir);
            Assert.IsTrue(result.AudioRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? audioHashes));
            Assert.IsTrue(result.ImageRelativePathHashesByChartDirectory.TryGetValue(chartDir, out uint[]? imageHashes));
            CollectionAssert.Contains(audioHashes!, ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "hit")));
            CollectionAssert.Contains(imageHashes!, ChartResourceKeyHash.GetLookupHash(Path.Combine("image", "bg")));
        }
        finally
        {
            if (LongPathFileSystem.DirectoryExists(tempRoot))
            {
                LongPathFileSystem.DeleteDirectory(tempRoot, recursive: true);
            }
        }
    }

    /// <summary>
    /// 列挙済み入力の譜面・説明文・folderinfo・親フォルダの時刻とサイズを引き継ぎ、再分類時のメタデータ欠落を検出する。
    /// </summary>
    [TestMethod]
    public void BuildFromGroupedPaths_PreservesTextAndFolderInfoEntries()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirGroupedText_" + Guid.NewGuid().ToString("N"));
        string chartDirectory = Path.Combine(tempRoot, "song");
        string chartPath = Path.Combine(chartDirectory, "chart.bms");
        string readmePath = Path.Combine(chartDirectory, "readme.txt");
        string folderInfoPath = Path.Combine(chartDirectory, "folderinfo.txt");
        string parentDirectory = tempRoot;
        DateTime chartTimestamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        DateTime readmeTimestamp = new(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        DateTime folderInfoTimestamp = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        DateTime directoryTimestamp = new(2026, 4, 5, 6, 7, 8, DateTimeKind.Utc);

        var enumerationResult = new RootFileEnumerationResult { Success = true };
        enumerationResult.AddEntry(ChartDirectoryScanBuilder.ChartGroupName, new RootFileEnumerationEntry(chartPath, chartTimestamp, 789));
        enumerationResult.AddEntry(ChartDirectoryScanBuilder.TextGroupName, new RootFileEnumerationEntry(readmePath, readmeTimestamp, 123));
        enumerationResult.AddEntry(ChartDirectoryScanBuilder.TextGroupName, new RootFileEnumerationEntry(folderInfoPath, folderInfoTimestamp, 456));
        enumerationResult.AddEntry(RootFileEnumerationService.DirectoriesGroupName, new RootFileEnumerationEntry(parentDirectory + Path.DirectorySeparatorChar, directoryTimestamp));

        ChartScanResult result = ChartDirectoryScanBuilder.BuildFromGroupedPaths(enumerationResult);

        Assert.IsTrue(result.ChartFileEntriesByPath.TryGetValue(chartPath, out RootFileEnumerationEntry? chartEntry));
        RootFileEnumerationEntry loadedChartEntry = chartEntry!;
        Assert.AreEqual(chartTimestamp, loadedChartEntry.LastWriteTimeUtc);
        Assert.AreEqual((long?)789, loadedChartEntry.FileSize);
        CollectionAssert.Contains(result.ChartDirectoriesWithTextFiles.ToList(), chartDirectory);
        CollectionAssert.Contains(result.FolderInfoFilePaths.ToList(), folderInfoPath);
        Assert.IsTrue(result.TextFileEntriesByPath.TryGetValue(readmePath, out RootFileEnumerationEntry? readmeEntry));
        RootFileEnumerationEntry loadedReadmeEntry = readmeEntry!;
        Assert.AreEqual(readmeTimestamp, loadedReadmeEntry.LastWriteTimeUtc);
        Assert.AreEqual((long?)123, loadedReadmeEntry.FileSize);
        Assert.IsTrue(result.FolderInfoFileEntriesByPath.TryGetValue(folderInfoPath, out RootFileEnumerationEntry? folderInfoEntry));
        RootFileEnumerationEntry loadedFolderInfoEntry = folderInfoEntry!;
        Assert.AreEqual(folderInfoTimestamp, loadedFolderInfoEntry.LastWriteTimeUtc);
        Assert.AreEqual((long?)456, loadedFolderInfoEntry.FileSize);
        Assert.IsTrue(result.DirectoryEntriesByPath.TryGetValue(parentDirectory, out RootFileEnumerationEntry? directoryEntry));
        Assert.AreEqual(directoryTimestamp, directoryEntry!.LastWriteTimeUtc);
    }

    /// <summary>
    /// 説明文の列挙を明示的に省略しても譜面とリソースの群は残り、不要な説明文走査と必要群の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void CreateEnumerationGroups_CanOmitTextGroup()
    {
        IReadOnlyList<RootFileEnumerationGroup> withText = ChartDirectoryScanBuilder.CreateEnumerationGroups(
            ChartDirectoryScanBuilder.ChartExtensions,
            includeTextFiles: true);
        IReadOnlyList<RootFileEnumerationGroup> withoutText = ChartDirectoryScanBuilder.CreateEnumerationGroups(
            ChartDirectoryScanBuilder.ChartExtensions,
            includeTextFiles: false);

        CollectionAssert.Contains(withText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.TextGroupName);
        CollectionAssert.DoesNotContain(withoutText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.TextGroupName);
        CollectionAssert.Contains(withoutText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.ChartGroupName);
        CollectionAssert.Contains(withoutText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.AudioGroupName);
        CollectionAssert.Contains(withoutText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.ImageGroupName);
        CollectionAssert.Contains(withoutText.Select(group => group.Name).ToList(), ChartDirectoryScanBuilder.MovieGroupName);
    }

    /// <summary>
    /// ディレクトリメタデータの取得要求を有効・無効で切り替え、要求した群の欠落や不要な列挙を検出する。
    /// </summary>
    [TestMethod]
    public void CreateEnumerationGroups_CanIncludeDirectoryMetadataGroup()
    {
        IReadOnlyList<RootFileEnumerationGroup> withoutDirectories = ChartDirectoryScanBuilder.CreateEnumerationGroups(
            ChartDirectoryScanBuilder.ChartExtensions,
            includeDirectoryMetadata: false);
        IReadOnlyList<RootFileEnumerationGroup> withDirectories = ChartDirectoryScanBuilder.CreateEnumerationGroups(
            ChartDirectoryScanBuilder.ChartExtensions,
            includeDirectoryMetadata: true);

        CollectionAssert.DoesNotContain(withoutDirectories.Select(group => group.Name).ToList(), RootFileEnumerationService.DirectoriesGroupName);
        CollectionAssert.Contains(withDirectories.Select(group => group.Name).ToList(), RootFileEnumerationService.DirectoriesGroupName);
    }

    /// <summary>
    /// 一度だけ列挙できる説明文入力から説明文とfolderinfoの両方を保持し、二度目の列挙に依存する欠落を検出する。
    /// </summary>
    [TestMethod]
    public void BuildFromAbsolutePaths_PreservesFolderInfoPathsFromSingleUseTextEnumerable()
    {
        string chartDirectory = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_ChartDirTextOnce_" + Guid.NewGuid().ToString("N"));
        string folderInfoPath = Path.Combine(chartDirectory, "folderinfo.txt");
        string readmePath = Path.Combine(chartDirectory, "readme.txt");
        string chartPath = Path.Combine(chartDirectory, "chart.bms");

        ChartScanResult result = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [chartPath],
            [],
            [],
            [],
            new SingleUseEnumerable<string>([folderInfoPath, readmePath]));

        CollectionAssert.Contains(result.ChartDirectoriesWithTextFiles.ToList(), chartDirectory);
        CollectionAssert.Contains(result.FolderInfoFilePaths.ToList(), folderInfoPath);
        CollectionAssert.DoesNotContain(result.FolderInfoFilePaths.ToList(), readmePath);
        Assert.IsTrue(result.TextFileEntriesByPath.ContainsKey(folderInfoPath));
        Assert.IsTrue(result.FolderInfoFileEntriesByPath.ContainsKey(folderInfoPath));
    }

    private sealed class SingleUseEnumerable<T>(IEnumerable<T> values) : IEnumerable<T>
    {
        private bool enumerated;

        public IEnumerator<T> GetEnumerator()
        {
            if (enumerated)
            {
                return Enumerable.Empty<T>().GetEnumerator();
            }

            enumerated = true;
            return (values ?? []).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    private static string BuildLongDirectoryPath(string tempDirectoryPath, string leafName)
    {
        string path = tempDirectoryPath;
        for (int i = 0; path.Length < 285; i++)
        {
            path = Path.Combine(path, "segment_" + i.ToString("00") + "_" + new string('a', 32));
        }
        return Path.Combine(path, leafName);
    }

    private static void WriteAllText(string path, string contents)
    {
        using FileStream stream = LongPathFileSystem.Open(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.Write(contents);
    }
}

/// <summary>空白を含む資源名の、二つの走査で共通の入力と独立して計算した期待値です。</summary>
internal static class WhiteSpaceResourceNameExpectations
{
    /// <summary>譜面ディレクトリと、その直下の子の譜面ディレクトリに置く音声ファイルです。</summary>
    internal static string[] AudioFiles(string root, string sub) =>
    [
        Path.Combine(root, " tone.wav"), Path.Combine(root, "   .wav"), Path.Combine(root, ".wav"),
        Path.Combine(root, @" lead\tone.wav"), Path.Combine(root, @" lead\ tone.wav"),
        Path.Combine(root, "\u3000tone.wav"), Path.Combine(root, "\u3000.wav"), Path.Combine(root, "tone .wav"),
        Path.Combine(sub, " tone.wav"), Path.Combine(sub, "   .wav"), Path.Combine(sub, ".wav"), Path.Combine(sub, "tone.wav")
    ];

    /// <summary>自己所有・祖先を含む所有・逆引きを照合します。</summary>
    internal static void AssertIndex(DirectoryResourceLookupCache cache, string root, string sub)
    {
        // 順に「 TONE」「   」「\u3000TONE」「\u3000」「TONE 」「 LEAD\TONE」「 LEAD\ TONE」。
        uint[] rootSelf = [0xA6EF2A73, 0xE00B7B11, 0xB9410E4B, 0x4CFDF4D7, 0x84AFF857, 0x51FE9134, 0xABDFD0FC];
        // 子の資源は祖先でも「SUB\ TONE」「SUB\   」「SUB\TONE」になる。
        uint[] rootAll = [.. rootSelf, 0xC04386F8, 0x6940BE4B, 0x1D8E79E6];
        uint[] subAll = [0xA6EF2A73, 0xE00B7B11, 0x324026B0];
        CollectionAssert.AreEquivalent(rootSelf, cache.GetEntryOrNull(root).SelfOwnedAudioRelativePathHashes.ToArray());
        CollectionAssert.AreEquivalent(rootAll, cache.GetEntryOrNull(root).AudioRelativePathHashes.ToArray());
        CollectionAssert.AreEquivalent(subAll, cache.GetEntryOrNull(sub).SelfOwnedAudioRelativePathHashes.ToArray());
        CollectionAssert.AreEquivalent(subAll, cache.GetEntryOrNull(sub).AudioRelativePathHashes.ToArray());
        CollectionAssert.AreEquivalent(new[] { sub }, cache.GetDirectoriesByAudioRelativeHash(0x324026B0).ToArray());
        CollectionAssert.AreEquivalent(new[] { root, sub }, cache.GetDirectoriesByAudioRelativeHash(0xA6EF2A73).ToArray());
        CollectionAssert.AreEquivalent(new[] { root }, cache.GetDirectoriesByAudioRelativeHash(0xB9410E4B).ToArray());
        CollectionAssert.AreEquivalent(new[] { root }, cache.GetDirectoriesByAudioRelativeHash(0x4CFDF4D7).ToArray());
    }
}
