using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class RootFileEnumerationTests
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

    /// <summary>実返却面の同所prefixを採用し、drive/UNC/root自身・兄弟境界と、親子双方の確認表記が登録順によらず残ることを確認する。実共有やdrive列挙は行わない。</summary>
    [TestMethod]
    [DataRow(@"c:\Songs", @"C:\Songs\Pack", @"C:\Songs", false, false)]
    [DataRow(@"c:\", @"C:\Song", @"C:\", false, false)]
    [DataRow(@"\\host\share\songs", @"\\HOST\SHARE\Songs", @"\\HOST\SHARE\Songs", false, false)]
    [DataRow(@"\\host\share\", @"\\HOST\SHARE\", @"\\HOST\SHARE\", false, false)]
    [DataRow(@"C:\Songs", @"c:\SongsOther\Pack", @"C:\Songs", false, false)]
    [DataRow(@"\\host\share", @"\\host\shareOther\Pack", @"\\host\share", false, false)]
    [DataRow(@"C:\songs", @"C:\Songs\Child", @"C:\Songs", true, false)]
    [DataRow(@"C:\songs", @"C:\Songs\Child", @"C:\Songs", true, true)]
    public void ConfirmScanRoots_AdoptsOnlyObservedSameLocationPrefix(string root, string observed, string expected, bool nested, bool reverseOrder)
    {
        var raw = new ChartScanResult();
        raw.ChartDirectories.Add(observed);
        var scan = new ChartScanExecutionResult { Success = true, ScanSource = ChartScanSource.Everything, Result = raw };
        string[] beforeRoots = nested ? [root, root + @"\child"] : [root];
        string[] expectedRoots = nested ? [expected, observed] : [expected];
        if (reverseOrder) { Array.Reverse(beforeRoots); Array.Reverse(expectedRoots); }
        List<string> actualRoots = LibraryFileScanPipelineOwner.ConfirmScanRootSpelling(beforeRoots, scan);
        CollectionAssert.AreEqual(expectedRoots, actualRoots);
        Assert.AreEqual(observed, raw.ChartDirectories.Single(), false);
        BmsLibraryOptionsSnapshot input = new() { StandaloneBmsRootPaths = beforeRoots };
        BmsLibraryOptionsSnapshot confirmed = input.WithConfirmedRootPrefixes(beforeRoots, actualRoots);
        CollectionAssert.AreEqual(expectedRoots, confirmed.StandaloneBmsRootPaths.ToArray());
        if (!nested)
        {
            string missing = root.TrimEnd('\\') + @"\MissingChild";
            Assert.AreEqual(expected.TrimEnd('\\') + @"\MissingChild",
                BmsLibraryOptionsSnapshot.ApplyConfirmedRootPrefixes(missing, beforeRoots, actualRoots), false);
        }
    }

    /// <summary>空のFast root Entryを実在表記の証拠にせず、Everythingのディレクトリの問い合わせが返した完全な面だけを空成功の根拠にする。不完全面は採用しない。</summary>
    [TestMethod]
    public void ConfirmScanRoots_DistinguishesReturnedEmptyDirectoryFromSyntheticFastRoot()
    {
        const string root = @"c:\Songs";
        var surface = new ChartScanResult();
        surface.DirectoryEntriesByPath[@"C:\Songs"] = new RootFileEnumerationEntry(@"C:\Songs", DateTime.UtcNow);
        var scan = new ChartScanExecutionResult { Success = true, Result = surface };
        Assert.AreEqual(root, LibraryFileScanPipelineOwner.ConfirmScanRootSpelling([root], scan).Single(), false);
        scan.ScanSource = ChartScanSource.Everything;
        scan.DirectoryQueryHitCount = 1;
        Assert.AreEqual(@"C:\Songs", LibraryFileScanPipelineOwner.ConfirmScanRootSpelling([root], scan).Single(), false);
        scan.IsComplete = false;
        Assert.AreEqual(root, LibraryFileScanPipelineOwner.ConfirmScanRootSpelling([root], scan).Single(), false);
    }

    /// <summary>空ディレクトリも各実在要素の綴りを取得し、未確認の欠落入力は元表記を保持します。全ディスク走査を使いません。</summary>
    [TestMethod]
    public void ConfirmRootSpelling_UsesExistingComponentsAndPreservesUnconfirmedInput()
    {
        string root = Path.Combine(CaseWorkspace.RootDirectory, nameof(RootFileEnumerationTests), Guid.NewGuid().ToString("N"));
        string actual = Directory.CreateDirectory(Path.Combine(root, "MixedParent", "EmptyChild")).FullName;
        try
        {
            string requested = Path.Combine(root, "mixedparent", "EMPTYCHILD");
            string confirmed = LongPathFileSystem.ConfirmDirectoryPathSpelling(requested);
            Assert.AreEqual(actual, confirmed);
            string missing = Path.Combine(root, "mixedparent", "MISSING");
            Assert.AreEqual(missing, LongPathFileSystem.ConfirmDirectoryPathSpelling(missing));
            string driveRoot = Path.GetPathRoot(actual) ?? throw new AssertFailedException();
            Assert.AreEqual(driveRoot, LongPathFileSystem.ConfirmDirectoryPathSpelling(driveRoot));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// 実ファイルのパス・更新日時・サイズを同じ列挙で返し、パス互換入口とメタデータ入口の不一致を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ReturnsFileMetadataEntriesAndPathCompatibility()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnum_" + Guid.NewGuid().ToString("N"));
        string chartPath = Path.Combine(tempRoot, "song.bms");
        DateTime lastWriteTimeUtc = new(2026, 6, 5, 1, 2, 3, DateTimeKind.Utc);
        Directory.CreateDirectory(tempRoot);
        File.WriteAllText(chartPath, "#PLAYER 1");
        File.SetLastWriteTimeUtc(chartPath, lastWriteTimeUtc);

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"])]);

            Assert.IsTrue(result.Success);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).ToList(), chartPath);
            RootFileEnumerationEntry entry = result.GetEntry(ChartDirectoryScanBuilder.ChartGroupName, chartPath);
            Assert.IsNotNull(entry);
            Assert.AreEqual(chartPath, entry.Path);
            Assert.IsTrue(entry.LastWriteTimeUtc.HasValue);
            Assert.AreEqual(
                ToUnixSeconds(File.GetLastWriteTimeUtc(chartPath)),
                entry.LastWriteTimeUnixSeconds);
            Assert.AreEqual(new FileInfo(chartPath).Length, entry.FileSize);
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
    /// 長い実パスから譜面・説明文・LR2フォルダファイル・ディレクトリを拾い、パス長による一部群の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ReturnsLongPathChartTextLr2FolderAndDirectoryEntries()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumLong_" + Guid.NewGuid().ToString("N"));
        string longDirectoryPath = BuildLongDirectoryPath(tempRoot, "charts");
        string chartPath = Path.Combine(longDirectoryPath, "long-chart.bms");
        string textPath = Path.Combine(longDirectoryPath, "folderinfo.txt");
        string lr2FolderPath = Path.Combine(longDirectoryPath, "custom.lr2folder");
        DateTime lastWriteTimeUtc = new(2026, 6, 24, 1, 2, 3, DateTimeKind.Utc);
        LongPathFileSystem.CreateDirectory(longDirectoryPath);
        WriteAllText(chartPath, "#PLAYER 1\r\n#TITLE LongRoot\r\n");
        WriteAllText(textPath, "#TITLE Long Folder\r\n");
        WriteAllText(lr2FolderPath, "#TITLE Long Custom\r\n");
        File.SetLastWriteTimeUtc(LongPathFileSystem.ToExtendedPath(chartPath), lastWriteTimeUtc);

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [
                    new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"]),
                    new RootFileEnumerationGroup(ChartDirectoryScanBuilder.TextGroupName, ChartDirectoryScanBuilder.TextExtensions),
                    new RootFileEnumerationGroup("lr2folder", [".lr2folder"]),
                    new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true)
                ]);

            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.IsComplete);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).ToList(), chartPath);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.TextGroupName).ToList(), textPath);
            CollectionAssert.Contains(result.GetPaths("lr2folder").ToList(), lr2FolderPath);
            CollectionAssert.Contains(result.GetPaths(RootFileEnumerationService.DirectoriesGroupName).ToList(), longDirectoryPath);
            RootFileEnumerationEntry entry = result.GetEntry(ChartDirectoryScanBuilder.ChartGroupName, chartPath);
            Assert.IsNotNull(entry);
            Assert.AreEqual(chartPath, entry.Path);
            Assert.AreEqual(ToUnixSeconds(lastWriteTimeUtc), entry.LastWriteTimeUnixSeconds);
            Assert.IsTrue(entry.FileSize > 0);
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
    /// 高速・上限付き列挙ともに初めから存在しないルートを成功や権威ある完了にせず、完全な空結果へ置き換える誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OsEnumerator_MissingRootIsIncompleteAndNotSuccessful(bool bounded)
    {
        string missingRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumMissing_" + Guid.NewGuid().ToString("N"));

        IRootFileEnumerator enumerator = bounded
            ? new BoundedSourceSurfaceEnumerator(maxVisitedFileSystemEntryCount: 100)
            : new FastRootFileEnumerator();
        RootFileEnumerationResult result = enumerator.EnumerateFiles(
            [missingRoot],
            [new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"])]);

        Assert.IsFalse(result.Success);
        Assert.IsFalse(result.IsComplete);
        StringAssert.Contains(result.IncompleteReason, "root_missing_or_unavailable:");
        StringAssert.Contains(result.IncompleteReason, missingRoot);
        Assert.IsFalse(result.ScanLimitExceeded);
        Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(result));
    }

    /// <summary>
    /// 存在確認後に所有ルートを削除して実列挙を失敗させ、原因の段階・パスと不完全性を保ったまま独立ルートの譜面・音声を返すことを確認する。
    /// </summary>
    [TestMethod]
    public void BoundedEnumerator_DisappearingRootPreservesIndependentPathsAndReportsIncomplete()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_BoundedRootDisappearance_" + Guid.NewGuid().ToString("N"));
        string survivingRoot = Path.Combine(tempRoot, "Surviving");
        string disappearingRoot = Path.Combine(tempRoot, "Gone");
        string chartPath = Path.Combine(survivingRoot, "chart.bms");
        string audioPath = Path.Combine(survivingRoot, "00.wav");
        try
        {
            Directory.CreateDirectory(survivingRoot);
            Directory.CreateDirectory(disappearingRoot);
            File.WriteAllText(chartPath, "#PLAYER 1");
            File.WriteAllText(audioPath, "audio");
            RootFileEnumerationResult result = new BoundedSourceSurfaceEnumerator(maxVisitedFileSystemEntryCount: 100).EnumerateFiles(
                EnumerateRoots(),
                [
                    new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"]),
                    new RootFileEnumerationGroup(ChartDirectoryScanBuilder.AudioGroupName, [".wav"])
                ]);

            Assert.IsFalse(result.Success);
            Assert.IsFalse(result.IsComplete);
            Assert.IsFalse(result.ScanLimitExceeded);
            Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(result));
            Assert.IsTrue(result.IncompleteReasons.Any(reason => reason.Contains("file_enumeration_failed:") && reason.Contains(disappearingRoot)));
            Assert.IsTrue(result.IncompleteReasons.Any(reason => reason.Contains("directory_enumeration_failed:") && reason.Contains(disappearingRoot)));
            StringAssert.Contains(RootFileEnumerationService.GetNonAuthoritativeReason(result), disappearingRoot);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).ToList(), chartPath);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.AudioGroupName).ToList(), audioPath);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }

        IEnumerable<string> EnumerateRoots()
        {
            yield return disappearingRoot;
            // NormalizeExecutionRootsが直前のルートを確認した次のMoveNextで削除し、実走査前の外部消失順序を固定する。
            Directory.Delete(disappearingRoot, recursive: true);
            yield return survivingRoot;
        }
    }

    /// <summary>
    /// 保証：Everythingの問い合わせが成功した結果は0件でもそのまま採用して管理側の列挙を実行せず、
    /// 失敗は種類によらず管理側の列挙へ一回だけ切り替える。
    /// 0件を理由にした歩き直しと、失敗時の切替えの欠落を検出する。
    /// </summary>
    /// <remarks>条件差：成功・0件、成功・1件、接続の失敗、応答の失敗。</remarks>
    [TestMethod]
    [DataRow(true, 0, "", false)]
    [DataRow(true, 1, "", false)]
    [DataRow(false, 0, "everything_not_running", true)]
    [DataRow(false, 0, "everything_response_invalid_text", true)]
    public void SelectFallbackResult_AdoptsSuccessfulEverythingResultAndFallsBackOnceOnFailure(
        bool everythingSucceeded, int everythingHitCount, string everythingFailureReason, bool expectsManagedFallback)
    {
        const string groupName = "lr2folder";
        const string managedOnlyPath = @"C:\temp\managed-only.lr2folder";
        var everythingResult = new RootFileEnumerationResult
        {
            BackendName = EverythingRootFileEnumerator.EverythingBackendName,
            TotalFileCount = everythingHitCount
        };
        everythingResult.InitializeGroup(groupName);
        for (int index = 0; index < everythingHitCount; index++)
        {
            everythingResult.AddEntry(groupName, new RootFileEnumerationEntry(@"C:\temp\indexed-" + index + ".lr2folder"));
        }
        if (everythingSucceeded)
        {
            everythingResult.Success = true;
        }
        else
        {
            everythingResult.MarkFailed(everythingFailureReason);
        }
        var managedResult = new RootFileEnumerationResult
        {
            Success = true,
            BackendName = "fast",
            TotalFileCount = 1
        };
        managedResult.AddEntry(groupName, new RootFileEnumerationEntry(managedOnlyPath));
        int managedEnumerationCount = 0;

        RootFileEnumerationResult selected = RootFileEnumerationService.SelectFallbackResult(
            everythingResult,
            () =>
            {
                managedEnumerationCount++;
                return managedResult;
            });

        Assert.AreEqual(expectsManagedFallback ? 1 : 0, managedEnumerationCount);
        Assert.AreSame(expectsManagedFallback ? managedResult : everythingResult, selected);
        Assert.AreEqual(expectsManagedFallback, selected.GetPaths(groupName).Contains(managedOnlyPath));
        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(selected));
    }

    /// <summary>保証：Everythingと管理側の列挙がどちらも失敗したら、結果は不完全のまま、両方の原因を理由に残す。</summary>
    [TestMethod]
    public void SelectFallbackResult_KeepsBothCausesWhenBothFail()
    {
        var everything = new RootFileEnumerationResult();
        everything.MarkFailed("everything_not_running");
        var managed = new RootFileEnumerationResult();
        managed.MarkFailed("managed_root_unavailable");

        RootFileEnumerationResult selected = RootFileEnumerationService.SelectFallbackResult(everything, () => managed);

        Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(selected));
        string reason = RootFileEnumerationService.GetNonAuthoritativeReason(selected);
        StringAssert.Contains(reason, "everything_not_running");
        StringAssert.Contains(reason, "managed_root_unavailable");
    }

    /// <summary>
    /// 保証：管理側の列挙は、リンクではない登録ルートが存在確認の後・実列挙の前に消えた場合、成功や権威ある完了にしない。
    /// 登録ルート自身の不存在を飛ばして、残りのルートだけの完全な結果へ読み替える誤りを検出する。
    /// </summary>
    /// <remarks>
    /// 条件差：譜面のグループだけの要求と、ディレクトリのグループも含む要求。前者は、ルートのディレクトリ項目の取得失敗に頼らず、
    /// 列挙の失敗だけで不完全になることを確認する。
    /// 登録ルートより下の対象が再解析ポイントかどうかの判定は、このケースでは区別しない。
    /// リンク切れの再解析ポイントを飛ばす側の保証は、実リンクが必要なためCompatibilityのJunction suiteが分担する。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FastEnumerator_DisappearingNonLinkRootRemainsIncomplete(bool includeDirectoryGroup)
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_FastRootDisappearance_" + Guid.NewGuid().ToString("N"));
        string survivingRoot = Path.Combine(tempRoot, "Surviving");
        string disappearingRoot = Path.Combine(tempRoot, "Gone");
        string chartPath = Path.Combine(survivingRoot, "chart.bms");
        try
        {
            Directory.CreateDirectory(survivingRoot);
            Directory.CreateDirectory(disappearingRoot);
            File.WriteAllText(chartPath, "#PLAYER 1");
            List<RootFileEnumerationGroup> groups = [new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"])];
            if (includeDirectoryGroup)
            {
                groups.Add(new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true));
            }
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(EnumerateRoots(), groups);

            Assert.IsFalse(result.Success);
            Assert.IsFalse(result.IsComplete);
            Assert.IsFalse(result.ScanLimitExceeded);
            Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(result));
            StringAssert.Contains(RootFileEnumerationService.GetNonAuthoritativeReason(result), disappearingRoot);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }

        IEnumerable<string> EnumerateRoots()
        {
            yield return disappearingRoot;
            // NormalizeExecutionRootsが直前のルートを確認した次のMoveNextで削除し、実走査前の外部消失順序を固定する。
            Directory.Delete(disappearingRoot, recursive: true);
            yield return survivingRoot;
        }
    }

    /// <summary>
    /// 保証：入れ子の実行ルートは最も外側だけへ縮約し、名前の先頭が共通なだけの兄弟は残す。
    /// 重複した列挙と、兄弟の列挙漏れを検出する。
    /// </summary>
    /// <remarks>条件差：直下・孫の入れ子、大小文字と末尾区切りだけの差、名前の先頭が共通な兄弟、ドライブのルート。</remarks>
    [TestMethod]
    public void NormalizeExecutionRoots_KeepsOnlyOutermostRootsAndPrefixSiblings()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "BeMusicSeeker_roots_" + Guid.NewGuid().ToString("N"));
        string song = Path.Combine(tempRoot, "Song");
        string sibling = Path.Combine(tempRoot, "Song 2");
        string nested = Path.Combine(song, "sub", "deep");
        try
        {
            Directory.CreateDirectory(nested);
            Directory.CreateDirectory(sibling);

            CollectionAssert.AreEqual(
                new[] { song, sibling },
                RootFileEnumerationService.NormalizeExecutionRoots(
                    [nested, sibling, song, Path.Combine(song, "sub"), song.ToUpperInvariant() + Path.DirectorySeparatorChar])
                    .Select(root => root.TrimEnd(Path.DirectorySeparatorChar)).ToArray(),
                StringComparer.OrdinalIgnoreCase);
            string? drive = Path.GetPathRoot(tempRoot);
            Assert.IsNotNull(drive);
            CollectionAssert.AreEqual(new[] { drive }, RootFileEnumerationService.NormalizeExecutionRoots([song, drive]));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) { Directory.Delete(tempRoot, recursive: true); }
        }
    }

    /// <summary>
    /// 走査上限到達の結果を成功・完了フラグだけで権威ある全件結果とせず、不完全な走査による削除判定を検出する。
    /// </summary>
    [TestMethod]
    public void RootFileEnumerationResult_WithScanLimitExceededIsNotAuthoritativeComplete()
    {
        var result = new RootFileEnumerationResult
        {
            Success = true,
            IsComplete = true,
            ScanLimitExceeded = true
        };

        Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(result));
        Assert.AreEqual("scan_limit_exceeded", RootFileEnumerationService.GetNonAuthoritativeReason(result));
    }

    /// <summary>
    /// ローカル時刻の入力をUTCとUnix秒へ変換して保存用時刻を揃え、タイムゾーン分のずれを検出する。
    /// </summary>
    [TestMethod]
    public void RootFileEnumerationEntry_NormalizesLocalTimestampToUtcUnixSeconds()
    {
        DateTime utc = new(2026, 6, 5, 1, 2, 3, DateTimeKind.Utc);
        DateTime local = utc.ToLocalTime();

        var entry = new RootFileEnumerationEntry(@"D:\song.bms", local);

        Assert.AreEqual(utc, entry.LastWriteTimeUtc);
        Assert.AreEqual(ToUnixSeconds(utc), entry.LastWriteTimeUnixSeconds);
    }

    /// <summary>
    /// ドライブのルート末尾区切りを維持して絶対パスのまま子孫を照合し、相対パス化する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void TrimTrailingDirectorySeparators_PreservesDriveRootAsAbsolutePath()
    {
        string root = Path.GetPathRoot(CaseWorkspace.RootDirectory)!;
        string trimmed = LongPathFileSystem.TrimTrailingDirectorySeparators(root);

        Assert.AreEqual(root.TrimEnd(Path.AltDirectorySeparatorChar), trimmed);
        Assert.AreNotEqual(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), trimmed);
        Assert.IsTrue(LongPathFileSystem.IsSameOrDescendantNormalizedDirectoryPath(Path.Combine(trimmed, "child"), trimmed));
    }

    /// <summary>
    /// 大文字小文字だけが異なる譜面パスを別件として保持し、辞書と走査結果で片方を失う誤りを検出する。
    /// </summary>
    [TestMethod]
    public void RootFileEnumerationResult_KeepsCaseOnlyChartPathsDistinct()
    {
        string upperPath = @"D:\BMS\Pack\Song\Chart.bms";
        string lowerPath = @"D:\BMS\Pack\Song\chart.bms";
        var upperEntry = new RootFileEnumerationEntry(upperPath);
        var lowerEntry = new RootFileEnumerationEntry(lowerPath);
        var enumeration = new RootFileEnumerationResult();
        enumeration.InitializeGroup(ChartDirectoryScanBuilder.ChartGroupName);

        enumeration.AddEntry(ChartDirectoryScanBuilder.ChartGroupName, upperEntry);
        enumeration.AddEntry(ChartDirectoryScanBuilder.ChartGroupName, lowerEntry);

        Assert.AreEqual(2, enumeration.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).Count);
        Assert.AreSame(upperEntry, enumeration.GetEntry(ChartDirectoryScanBuilder.ChartGroupName, upperPath));
        Assert.AreSame(lowerEntry, enumeration.GetEntry(ChartDirectoryScanBuilder.ChartGroupName, lowerPath));

        ChartScanResult scanResult = ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            [upperEntry, lowerEntry],
            [],
            [],
            [],
            []);
        Assert.AreEqual(2, scanResult.ChartFilePaths.Count);
        Assert.IsTrue(scanResult.ChartFileEntriesByPath.ContainsKey(upperPath));
        Assert.IsTrue(scanResult.ChartFileEntriesByPath.ContainsKey(lowerPath));
    }

    /// <summary>
    /// 実ルートと子ディレクトリの更新日時を列挙結果へ渡し、フォルダのメタデータ欠落を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ReturnsDirectoryMetadataEntries()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumDirs_" + Guid.NewGuid().ToString("N"));
        string nestedDirectory = Path.Combine(tempRoot, "Pack", "Song");
        DateTime rootWriteTimeUtc = new(2026, 6, 5, 3, 0, 0, DateTimeKind.Utc);
        DateTime nestedWriteTimeUtc = new(2026, 6, 5, 4, 0, 0, DateTimeKind.Utc);
        Directory.CreateDirectory(nestedDirectory);
        Directory.SetLastWriteTimeUtc(tempRoot, rootWriteTimeUtc);
        Directory.SetLastWriteTimeUtc(nestedDirectory, nestedWriteTimeUtc);

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true)]);

            Assert.IsTrue(result.Success);
            RootFileEnumerationEntry rootEntry = result.GetEntry(RootFileEnumerationService.DirectoriesGroupName, tempRoot);
            RootFileEnumerationEntry nestedEntry = result.GetEntry(RootFileEnumerationService.DirectoriesGroupName, nestedDirectory);
            Assert.IsNotNull(rootEntry);
            Assert.IsNotNull(nestedEntry);
            Assert.AreEqual(ToUnixSeconds(rootWriteTimeUtc), rootEntry.LastWriteTimeUnixSeconds);
            Assert.AreEqual(ToUnixSeconds(nestedWriteTimeUtc), nestedEntry.LastWriteTimeUnixSeconds);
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
    /// 保証：検索式は、ファイルでは同じ接頭辞の兄弟を含めないよう区切りで終え、フォルダではルート自身を含めるため区切りを付けない。
    /// ドライブルートの区切りは残し、空白と引用符を引用し、除外は部分木単位で表す。
    /// 検出する誤り：引用漏れ、範囲の拡大・縮小、除外の対象違い。
    /// </summary>
    [TestMethod]
    public void QueryBuilder_ExpressesRequestedScope()
    {
        (string Label, string Actual, string Expected)[] table =
        [
            ("ファイル・複数ルート・拡張子列", EverythingQueryBuilder.BuildFilesQuery([@"C:\Songs", @"D:\My Songs\"], [".wav", "ogg"]),
                @"file: <path:""C:\Songs\""|path:""D:\My Songs\""> <ext:wav;ogg>"),
            ("ファイル・ドライブルート", EverythingQueryBuilder.BuildFilesQuery([@"C:\"], [".bms"]), @"file: <path:""C:\""> <ext:bms>"),
            ("ファイル・UNCと除外", EverythingQueryBuilder.BuildFilesQuery([@"\\host\share\Songs"], [".lr2folder"], [@"\\host\share\Songs\Output"]),
                @"file: <path:""\\host\share\Songs\""> !<path:""\\host\share\Songs\Output\""> <ext:lr2folder>"),
            ("すべてのファイル・複数の除外", EverythingQueryBuilder.BuildAllFilesQuery([@"C:\Songs"], [@"C:\Songs\A", @"C:\Songs\B\"]),
                @"file: <path:""C:\Songs\""> !<path:""C:\Songs\A\""|path:""C:\Songs\B\"">"),
            ("引用符", EverythingQueryBuilder.BuildAllFilesQuery([@"C:\a""b"]), @"file: <path:""C:\a""""b\"">"),
            ("フォルダ・末尾の区切りと除外", EverythingQueryBuilder.BuildDirectoriesQuery([@"C:\Songs\"], [@"C:\Songs\Output\"]),
                @"folder: <path:""C:\Songs""> !<path:""C:\Songs\Output"">"),
            ("フォルダ・ドライブルートとUNC", EverythingQueryBuilder.BuildDirectoriesQuery([@"C:\", @"\\host\share\Songs\"]),
                @"folder: <path:""C:\""|path:""\\host\share\Songs"">")
        ];

        foreach ((string label, string actual, string expected) in table)
        {
            Assert.AreEqual(expected, actual, label);
        }
    }

    /// <summary>
    /// 保証：グループごとに応答のパス・日時・ヒット数を返す。複数のグループに現れるファイルは総数で一度だけ数え、
    /// 大文字小文字だけが違うパスは別のファイルとし、すべてのファイルのグループがあればその件数を総数とする。
    /// グループごとに件数が異なるため、別のグループのヒット数を返す誤りも検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false, 4)]
    [DataRow(true, 5)]
    public void EverythingEnumerator_ReturnsGroupsWithoutMixingThem(bool includeAllFiles, int expectedTotal)
    {
        string root = CaseWorkspace.RootDirectory;
        string upper = Path.Combine(root, "A.txt");
        string lower = Path.Combine(root, "a.txt");
        string folder = Path.Combine(root, "x.lr2folder");
        string secondFolder = Path.Combine(root, "z.lr2folder");
        string other = Path.Combine(root, "y.dat");
        EverythingRootFileEnumerator enumerator = CreateEverythingEnumerator(query => EverythingResponseBuilder.ForFiles(true,
            query.EndsWith("<ext:txt>", StringComparison.Ordinal) ? [upper, lower]
            : query.EndsWith("<ext:txt;lr2folder>", StringComparison.Ordinal) ? [folder, lower, secondFolder]
            : [other, folder, upper, lower, secondFolder]));
        List<RootFileEnumerationGroup> groups = [new("text", [".txt"]), new("mixed", [".txt", ".lr2folder"])];
        if (includeAllFiles)
        {
            groups.Add(new RootFileEnumerationGroup(RootFileEnumerationService.AllFilesGroupName, [], includeAllFiles: true));
        }

        RootFileEnumerationResult result = enumerator.EnumerateFiles([root], groups);

        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(result), result.ErrorReason);
        Assert.AreEqual(EverythingRootFileEnumerator.EverythingBackendName, result.BackendName);
        CollectionAssert.AreEquivalent(new[] { upper, lower }, result.GetPaths("text").ToArray());
        CollectionAssert.AreEquivalent(new[] { folder, lower, secondFolder }, result.GetPaths("mixed").ToArray());
        Assert.AreEqual(2UL, result.GetQueryHitCount("text"));
        Assert.AreEqual(3UL, result.GetQueryHitCount("mixed"));
        Assert.AreEqual(expectedTotal, result.TotalFileCount);
        Assert.AreEqual(ToUnixSeconds(DateTime.FromFileTimeUtc((long)EverythingResponseBuilder.DefaultFileTime)),
            result.GetEntries("mixed").Single(entry => entry.Path == folder).LastWriteTimeUnixSeconds);
    }

    /// <summary>
    /// 保証：一つのグループでも失敗したら、先に成功したグループの結果も公開しない。
    /// もう一方の応答が末尾まで読まれた後に失敗させ、結果がまだないために公開されなかっただけの成功を避ける。
    /// </summary>
    [TestMethod]
    public void EverythingEnumerator_PublishesNothingWhenOneGroupFails()
    {
        string root = CaseWorkspace.RootDirectory;
        var script = new LateFailureEverythingScript(
            otherQueryCount: 1,
            fails: query => query.EndsWith("<ext:dat>", StringComparison.Ordinal),
            respond: _ => EverythingResponseBuilder.ForFiles(true, Path.Combine(root, "a.txt")));

        RootFileEnumerationResult result = new EverythingRootFileEnumerator(script.CreateClient())
            .EnumerateFiles([root], [new("text", [".txt"]), new("broken", [".dat"])]);

        Assert.IsTrue(script.OthersWereRead, "先行グループの応答を読み終える前に失敗しました: " + result.ErrorReason);
        Assert.AreEqual(LateFailureEverythingScript.FailureReason, result.ErrorReason);
        Assert.IsFalse(RootFileEnumerationService.IsAuthoritativeComplete(result));
        Assert.AreEqual(0, result.TotalFileCount);
        Assert.AreEqual(0, result.GetPaths("text").Count);
        Assert.AreEqual(0, result.GetPaths("broken").Count);
    }

    /// <summary>
    /// 保証：全体が0件なら、全ルートのフォルダをまとめて一度だけ照会し、索引に見えれば0件の成功、見えなければ失敗とする。
    /// 照会は、0件を返した検索と同じ接続先で行う。
    /// 検出する誤り：索引に登録されていないルートの0件を採用して譜面を削除済みとみなす誤り、ルートごとの照会、別の索引での可視性の確認。
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EverythingEnumerator_EmptyResultRequiresIndexedRoots(bool indexed)
    {
        string first = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "First")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "Second")).FullName;
        var folderQueries = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var transport = ScriptedEverythingTransport.CreateWithLateSessionPipe(query =>
        {
            if (!query.StartsWith("folder:", StringComparison.Ordinal))
            {
                return EverythingResponseBuilder.ForFiles(true);
            }
            folderQueries.Enqueue(query);
            return EverythingResponseBuilder.ForFolders(false, indexed ? [second] : []);
        });

        RootFileEnumerationResult result = new EverythingRootFileEnumerator(transport.CreateClient())
            .EnumerateFiles([first, second], [new("text", [".txt"]), new("lr2folder", [".lr2folder"])]);

        Assert.AreEqual(indexed, RootFileEnumerationService.IsAuthoritativeComplete(result));
        string folderQuery = folderQueries.Single();
        StringAssert.Contains(folderQuery, first);
        StringAssert.Contains(folderQuery, second);
        Assert.AreEqual(4, transport.OpenedNames.Count);
        Assert.IsTrue(transport.OpenedNames.Skip(1).All(name => name == ScriptedEverythingTransport.LegacyPipeName));
    }

    /// <summary>
    /// 保証：0件の後の照会でも全行のパスを検査し、不正な文字列を含む応答を、索引にあるルートの完全な0件として扱わない。
    /// 対にならないサロゲートは、Everythingが返す有効な名前として受理する。
    /// 検出する誤り：照会での検査の欠落、先頭の有効行での打切り、通常の列挙より厳しい検査への置換。
    /// </summary>
    [TestMethod]
    [DataRow("invalid", false)]
    [DataRow("valid,invalid", false)]
    [DataRow("surrogate", true)]
    public void EverythingEnumerator_EmptyResultProbeValidatesEveryFolderPath(string rows, bool accepted)
    {
        string root = CaseWorkspace.RootDirectory;
        EverythingResponseBuilder.Item[] items = [.. rows.Split(',').Select(row => new EverythingResponseBuilder.Item(row switch
        {
            "valid" => System.Text.Encoding.UTF8.GetBytes(root),
            "invalid" => [0x43, 0x3A, 0x5C, 0xFF],
            _ => [0x43, 0x3A, 0x5C, 0x61, 0xED, 0xA0, 0x80]
        }))];
        int folderQueries = 0;
        var transport = new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(query =>
        {
            if (!query.StartsWith("folder:", StringComparison.Ordinal))
            {
                return EverythingResponseBuilder.ForFiles(true);
            }
            Interlocked.Increment(ref folderQueries);
            return new EverythingResponseBuilder { Folders = true, Items = items }.ToResponse();
        }));

        RootFileEnumerationResult result = new EverythingRootFileEnumerator(transport.CreateClient())
            .EnumerateFiles([root], [new("lr2folder", [".lr2folder"])]);

        Assert.AreEqual(1, folderQueries);
        Assert.AreEqual(accepted, RootFileEnumerationService.IsAuthoritativeComplete(result));
        Assert.AreEqual(accepted, result.Success);
        Assert.AreEqual(accepted, result.IsComplete);
        Assert.AreEqual(accepted ? string.Empty : "everything_response_invalid_text", result.ErrorReason ?? string.Empty);
    }

    /// <summary>
    /// 保証：ドライブ自体のフォルダは、応答の末尾に区切りがあってもなくても <c>C:\</c> として返す。
    /// 検出する誤り：現在のディレクトリを表す <c>C:</c> を後段へ渡す誤り、区切りの二重付加。
    /// </summary>
    [TestMethod]
    [DataRow("C:")]
    [DataRow(@"C:\")]
    public void EverythingEnumerator_NormalizesDriveRootFolder(string folder)
    {
        EverythingRootFileEnumerator enumerator = CreateEverythingEnumerator(_ => EverythingResponseBuilder.ForFolders(true, folder));

        RootFileEnumerationResult result = enumerator.EnumerateFiles([@"C:\"], [new("directory", [], includeDirectories: true)]);

        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(result));
        CollectionAssert.AreEqual(new[] { @"C:\" }, result.GetPaths("directory").ToArray());
    }

    /// <summary>保証：ルートまたはグループがない要求は、Everythingへ接続せずに空の成功を返す。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EverythingEnumerator_EmptyRequestDoesNotConnect(bool hasRoot)
    {
        var transport = new ScriptedEverythingTransport(_ => throw new InvalidOperationException("接続は不要です。"));

        RootFileEnumerationResult result = new EverythingRootFileEnumerator(transport.CreateClient()).EnumerateFiles(
            hasRoot ? [CaseWorkspace.RootDirectory] : [], hasRoot ? [] : [new RootFileEnumerationGroup("text", [".txt"])]);

        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(result));
        Assert.AreEqual(0, transport.OpenedNames.Count);
    }

    private static EverythingRootFileEnumerator CreateEverythingEnumerator(Func<string, byte[]> respond)
        => new(new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(respond)).CreateClient());

    /// <summary>
    /// 設定された実部分木だけを除外し、同接頭辞の兄弟と別ルートを残すことで走査範囲の過剰除外を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ExcludesConfiguredSubtreeAndKeepsPrefixSibling()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumExclude_" + Guid.NewGuid().ToString("N"));
        string excludedDirectory = Path.Combine(tempRoot, "Output", "Table");
        string prefixSiblingDirectory = Path.Combine(tempRoot, "Output", "TableOther");
        string externalPath = Path.Combine(tempRoot, "External.lr2folder");
        string excludedPath = Path.Combine(excludedDirectory, "Managed.lr2folder");
        string siblingPath = Path.Combine(prefixSiblingDirectory, "Sibling.lr2folder");
        Directory.CreateDirectory(excludedDirectory);
        Directory.CreateDirectory(prefixSiblingDirectory);
        File.WriteAllText(externalPath, "#TITLE External");
        File.WriteAllText(excludedPath, "#TITLE Managed");
        File.WriteAllText(siblingPath, "#TITLE Sibling");

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [new RootFileEnumerationGroup("lr2folder", [".lr2folder"], excludedDirectories: [excludedDirectory])]);

            Assert.IsTrue(result.Success);
            CollectionAssert.Contains(result.GetPaths("lr2folder").ToList(), externalPath);
            CollectionAssert.Contains(result.GetPaths("lr2folder").ToList(), siblingPath);
            CollectionAssert.DoesNotContain(result.GetPaths("lr2folder").ToList(), excludedPath);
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
    /// 日時・サイズを使わないグループと使うグループの両方に一致するファイルは、どちらの項目でも実際の値を持つ。
    /// グループの順序や先に一致した指定だけで取得を省く誤りと、全ファイル指定を見落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FastEnumerator_FileAlsoMatchedByMetadataGroupKeepsMetadata(bool includeAllFiles)
    {
        string root = Directory.CreateDirectory(Path.Combine(CaseWorkspace.RootDirectory, "metadata")).FullName;
        string pathOnly = Path.Combine(root, "tone.wav"), both = Path.Combine(root, "both.ogg");
        File.WriteAllBytes(pathOnly, [1]);
        File.WriteAllBytes(both, [1, 2]);

        RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles([root],
        [
            new RootFileEnumerationGroup("paths", [".wav", ".ogg"], requiresFileMetadata: false),
            new RootFileEnumerationGroup("values", [".ogg"], includeAllFiles)
        ]);

        Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(result), result.IncompleteReason);
        Assert.AreEqual(2, result.TotalFileCount);
        CollectionAssert.AreEquivalent(new[] { pathOnly, both }, result.GetPaths("paths").ToList());
        foreach (string group in new[] { "paths", "values" })
        {
            RootFileEnumerationEntry entry = result.GetEntry(group, both);
            Assert.AreEqual(2, entry.FileSize, group);
            Assert.AreEqual(File.GetLastWriteTimeUtc(both), entry.LastWriteTimeUtc, group);
        }
        RootFileEnumerationEntry single = result.GetEntry("paths", pathOnly);
        Assert.AreEqual(includeAllFiles ? 1L : null, single.FileSize);
        Assert.AreEqual(includeAllFiles, single.LastWriteTimeUtc.HasValue);
    }

    /// <summary>
    /// 走査ルート自体が除外対象ならディレクトリも返さず、除外設定を部分的に無視する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ExcludedRootReturnsNoDirectoryEntries()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumExcludeRoot_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tempRoot, "Nested"));

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true, excludedDirectories: [tempRoot])]);

            Assert.IsTrue(result.Success);
            Assert.AreEqual(0, result.GetPaths(RootFileEnumerationService.DirectoriesGroupName).Count);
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
    /// 説明文・LR2フォルダファイル・ディレクトリの実時刻とファイルサイズを同じ結果に揃え、群ごとの情報欠落を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_ReturnsUnifiedMetadataSurfaceForTextLr2FolderAndDirectories()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumUnified_" + Guid.NewGuid().ToString("N"));
        string packDirectory = Path.Combine(tempRoot, "Pack");
        string folderInfoPath = Path.Combine(packDirectory, "folderinfo.txt");
        string lr2FolderPath = Path.Combine(tempRoot, "Custom.lr2folder");
        DateTime folderInfoTimeUtc = new(2026, 6, 5, 5, 0, 0, DateTimeKind.Utc);
        DateTime lr2FolderTimeUtc = new(2026, 6, 5, 6, 0, 0, DateTimeKind.Utc);
        DateTime directoryTimeUtc = new(2026, 6, 5, 7, 0, 0, DateTimeKind.Utc);
        Directory.CreateDirectory(packDirectory);
        File.WriteAllText(folderInfoPath, "#TITLE Pack");
        File.WriteAllText(lr2FolderPath, "#TITLE Custom");
        File.SetLastWriteTimeUtc(folderInfoPath, folderInfoTimeUtc);
        File.SetLastWriteTimeUtc(lr2FolderPath, lr2FolderTimeUtc);
        Directory.SetLastWriteTimeUtc(packDirectory, directoryTimeUtc);

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [tempRoot],
                [
                    new RootFileEnumerationGroup(ChartDirectoryScanBuilder.TextGroupName, ChartDirectoryScanBuilder.TextExtensions),
                    new RootFileEnumerationGroup("lr2folder", [".lr2folder"]),
                    new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true)
                ]);

            Assert.IsTrue(result.Success);
            RootFileEnumerationEntry folderInfoEntry = result.GetEntry(ChartDirectoryScanBuilder.TextGroupName, folderInfoPath);
            RootFileEnumerationEntry lr2FolderEntry = result.GetEntry("lr2folder", lr2FolderPath);
            RootFileEnumerationEntry directoryEntry = result.GetEntry(RootFileEnumerationService.DirectoriesGroupName, packDirectory);
            Assert.IsNotNull(folderInfoEntry);
            Assert.IsNotNull(lr2FolderEntry);
            Assert.IsNotNull(directoryEntry);
            Assert.AreEqual(ToUnixSeconds(folderInfoTimeUtc), folderInfoEntry.LastWriteTimeUnixSeconds);
            Assert.AreEqual(ToUnixSeconds(lr2FolderTimeUtc), lr2FolderEntry.LastWriteTimeUnixSeconds);
            Assert.AreEqual(ToUnixSeconds(directoryTimeUtc), directoryEntry.LastWriteTimeUnixSeconds);
            Assert.IsTrue(folderInfoEntry.FileSize > 0);
            Assert.IsTrue(lr2FolderEntry.FileSize > 0);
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
    /// 要求したディレクトリ情報を高速走査へ接続し、実行していない問い合わせの時間の捏造を検出する。
    /// </summary>
    [TestMethod]
    public void FastDirectoryFileScanner_ReturnsDirectorySurfaceWhenRequested()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_FastScannerDirs_" + Guid.NewGuid().ToString("N"));
        string nestedDirectory = Path.Combine(tempRoot, "Pack", "Song");
        string chartPath = Path.Combine(nestedDirectory, "chart.bms");
        DateTime rootWriteTimeUtc = new(2026, 6, 7, 1, 0, 0, DateTimeKind.Utc);
        DateTime nestedWriteTimeUtc = new(2026, 6, 7, 2, 0, 0, DateTimeKind.Utc);
        Directory.CreateDirectory(nestedDirectory);
        File.WriteAllText(chartPath, "#TITLE Test");
        Directory.SetLastWriteTimeUtc(tempRoot, rootWriteTimeUtc);
        Directory.SetLastWriteTimeUtc(nestedDirectory, nestedWriteTimeUtc);

        try
        {
            ChartScanExecutionResult result = new FastDirectoryFileScanner().Scan(
                [tempRoot],
                ChartDirectoryScanBuilder.ChartExtensions,
                includeTextSurface: true,
                includeDirectorySurface: true);

            Assert.IsTrue(result.Success);
            Assert.IsNull(result.ScanSource);
            Assert.IsTrue(result.DirectoryQueryHitCount >= 2UL);
            Assert.IsNull(result.DirectoryQueryMs);
            CollectionAssert.Contains(result.Result.ChartFilePaths.ToList(), chartPath);
            Assert.IsTrue(result.Result.DirectoryEntriesByPath.TryGetValue(tempRoot, out RootFileEnumerationEntry? rootEntry));
            Assert.IsTrue(result.Result.DirectoryEntriesByPath.TryGetValue(nestedDirectory, out RootFileEnumerationEntry? nestedEntry));
            Assert.AreEqual(ToUnixSeconds(rootWriteTimeUtc), rootEntry!.LastWriteTimeUnixSeconds);
            Assert.AreEqual(ToUnixSeconds(nestedWriteTimeUtc), nestedEntry!.LastWriteTimeUnixSeconds);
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
    /// 高速列挙と上限付き列挙では実列挙時間だけを測り、ディレクトリ問い合わせ時間と取り違える誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OsEnumerator_MeasuresEnumerationWithoutInventingDirectoryQuery(bool bounded)
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_EnumerationTiming_" + Guid.NewGuid().ToString("N"));
        string nestedDirectory = Path.Combine(tempRoot, "Song");
        Directory.CreateDirectory(nestedDirectory);
        File.WriteAllText(Path.Combine(nestedDirectory, "chart.bms"), "#TITLE Timing");
        try
        {
            IRootFileEnumerator enumerator = bounded
                ? new BoundedSourceSurfaceEnumerator(maxVisitedFileSystemEntryCount: 100)
                : new FastRootFileEnumerator();
            RootFileEnumerationResult enumeration = enumerator.EnumerateFiles(
                [tempRoot],
                [new RootFileEnumerationGroup(RootFileEnumerationService.DirectoriesGroupName, [], includeDirectories: true)]);

            Assert.IsTrue(RootFileEnumerationService.IsAuthoritativeComplete(enumeration));
            CollectionAssert.Contains(enumeration.GetPaths(RootFileEnumerationService.DirectoriesGroupName).ToList(), nestedDirectory);
            Assert.IsTrue(enumeration.MeasuredEnumerationMs.HasValue);
            Assert.IsTrue(enumeration.MeasuredEnumerationMs >= 0L);
            Assert.IsNull(enumeration.GetMeasuredQueryMs(RootFileEnumerationService.DirectoriesGroupName));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// 問い合わせ時間の未測定と実測の0を区別したまま引き継ぎ、未測定を0とする誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("fast", null)]
    [DataRow(EverythingRootFileEnumerator.EverythingBackendName, null)]
    [DataRow(EverythingRootFileEnumerator.EverythingBackendName, 0)]
    [DataRow(EverythingRootFileEnumerator.EverythingBackendName, 7)]
    public void ChartScannerResult_DistinguishesUnmeasuredQueryFromZero(string backend, int? queryMs)
    {
        var enumeration = new RootFileEnumerationResult
        {
            Success = true,
            BackendName = backend,
            EnumerationMs = 13L
        };
        enumeration.InitializeGroup(RootFileEnumerationService.DirectoriesGroupName);
        enumeration.AddEntry(RootFileEnumerationService.DirectoriesGroupName, new RootFileEnumerationEntry(@"C:\BMS\Song"));
        if (queryMs.HasValue)
        {
            enumeration.QueryMsByGroup[RootFileEnumerationService.DirectoriesGroupName] = queryMs.Value;
        }

        ChartScanExecutionResult result = ChartFileScannerResultBuilder.Build(enumeration);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(queryMs.HasValue ? (long?)queryMs.Value : null,
            enumeration.GetMeasuredQueryMs(RootFileEnumerationService.DirectoriesGroupName));
        Assert.AreEqual(queryMs.HasValue ? (long?)queryMs.Value : null, result.DirectoryQueryMs);
        Assert.AreEqual(13L, enumeration.MeasuredEnumerationMs);
        Assert.IsTrue(result.Result.DirectoryEntriesByPath.ContainsKey(@"C:\BMS\Song"));
    }

    /// <summary>
    /// 重なる親子ルートから各譜面のパスを重複なく返し、結果集合の欠落や重複を検出する。
    /// </summary>
    [TestMethod]
    public void FastEnumerator_CollapsesDescendantExecutionRoots()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeeker_RootEnumCollapse_" + Guid.NewGuid().ToString("N"));
        string nestedDirectory = Path.Combine(tempRoot, "Output", "Table");
        string rootChartPath = Path.Combine(tempRoot, "root.bms");
        string nestedChartPath = Path.Combine(nestedDirectory, "nested.bms");
        Directory.CreateDirectory(nestedDirectory);
        File.WriteAllText(rootChartPath, "#PLAYER 1");
        File.WriteAllText(nestedChartPath, "#PLAYER 1");

        try
        {
            RootFileEnumerationResult result = new FastRootFileEnumerator().EnumerateFiles(
                [nestedDirectory, tempRoot, Path.Combine(tempRoot, "Output")],
                [new RootFileEnumerationGroup(ChartDirectoryScanBuilder.ChartGroupName, [".bms"])]);

            Assert.IsTrue(result.Success);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).ToList(), rootChartPath);
            CollectionAssert.Contains(result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).ToList(), nestedChartPath);
            Assert.AreEqual(2, result.GetPaths(ChartDirectoryScanBuilder.ChartGroupName).Count);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static int ToUnixSeconds(DateTime timestampUtc)
    {
        DateTime utc = timestampUtc.Kind == DateTimeKind.Utc ? timestampUtc : timestampUtc.ToUniversalTime();
        return (int)Math.Floor((utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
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
