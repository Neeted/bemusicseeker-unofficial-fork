using System.Security.Cryptography;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;


/// <summary>生成したLR2カスタムフォルダの物理反映・同期項目・進捗を検証する。</summary>
/// <remarks>専用実ファイルで未変更・書換え・不要出力・ロックを観測する。出力定義の組立てとLR2 DB同期はそれぞれの下位・上位所有者へ分担する。</remarks>
[TestClass]
public sealed class PlaylistCustomFolderOutputOwnerTests
{
    /// <summary>共有祖先を持つ複数の枝と入れ子の表を逆順でも列挙し、従来の署名形式、祖先の重複排除、所有境界と空出力の扱いを検証します。</summary>
    [TestMethod]
    public void PhysicalSignature_PreservesStoredFormatAndNestedOwnership()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.RootDirectory;
        string output = Path.Combine(root, "Main");
        string shared = Path.Combine(output, "Shared");
        string left = Path.Combine(shared, "a");
        string right = Path.Combine(shared, "B");
        string child = Path.Combine(output, "Child");
        string empty = Path.Combine(root, "Empty");
        DateTime stamp = new(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        string[] directories = [output, shared, left, right, child, empty];
        foreach (string path in directories) { Directory.CreateDirectory(path); }
        foreach (string path in directories)
        {
            Directory.SetLastWriteTimeUtc(path, stamp);
            Assert.AreEqual(stamp, Directory.GetLastWriteTimeUtc(path));
        }

        string first = Path.Combine(left, "1.lr2folder");
        string second = Path.Combine(left, "2.lr2folder");
        string third = Path.Combine(right, "3.lr2folder");
        string nested = Path.Combine(child, "4.lr2folder");
        RootFileEnumerationEntry[] entries = [
            new(third), new(nested, stamp), new(second, stamp), new(first, stamp),
            new(Path.Combine(root, "outside.lr2folder"), stamp)
        ];
        static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        string expected = Digest($"F\t{first}\t{stamp.Ticks}\nF\t{second}\t{stamp.Ticks}\nF\t{third}\tmissing\n"
            + $"O\t{output}\t{stamp.Ticks}\nD\t{shared}\t{stamp.Ticks}\nD\t{left}\t{stamp.Ticks}\nD\t{right}\t{stamp.Ticks}\n");
        string[] owners = [output, child, empty];
        PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex index = PlaylistCustomFolderOutputOwner.CreatePhysicalMtimeSignatureIndex(owners,
            CustomFolderOutputPhysicalSurface.FromEntries(entries, true));
        Assert.IsTrue(index.TryGetSignature(output, out string actual));
        Assert.AreEqual(expected, actual);
        Assert.IsTrue(index.TryGetSignature(child, out string childSignature));
        Assert.AreEqual(Digest($"F\t{nested}\t{stamp.Ticks}\nO\t{child}\t{stamp.Ticks}\n"), childSignature);
        Assert.IsTrue(index.TryGetSignature(empty, out string emptySignature));
        Assert.AreEqual(Digest($"O\t{empty}\t{stamp.Ticks}\n"), emptySignature);

        PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex subset = PlaylistCustomFolderOutputOwner.CreatePhysicalMtimeSignatureIndex([output],
            CustomFolderOutputPhysicalSurface.FromEntries(entries.Reverse(), true), owners);
        Assert.IsTrue(subset.TryGetSignature(output, out string reordered));
        Assert.AreEqual(expected, reordered);
        Assert.IsFalse(subset.TryGetSignature(child, out _));
    }

    /// <summary>ファイル日時、共有祖先日時、欠落のいずれか一つで対象表だけを再確認に戻し、列挙未完では保存済み署名を現行と誤認しないことを確認します。</summary>
    [TestMethod]
    public void PhysicalSignature_RequiresRecheckForChangedOwnerOrIncompleteDiscovery()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string output = Path.Combine(workspace.RootDirectory, "Main");
        string shared = Directory.CreateDirectory(Path.Combine(output, "Shared")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "Sibling")).FullName;
        string first = Path.Combine(shared, "1.lr2folder");
        string second = Path.Combine(shared, "2.lr2folder");
        DateTime stamp = new(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        foreach (string file in new[] { first, second })
        {
            File.WriteAllText(file, "");
            File.SetLastWriteTimeUtc(file, stamp);
        }
        Directory.SetLastWriteTimeUtc(shared, stamp);
        Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(first));
        Assert.AreEqual(stamp, Directory.GetLastWriteTimeUtc(shared));

        PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex Capture(bool complete = true)
            => PlaylistCustomFolderOutputOwner.CreatePhysicalMtimeSignatureIndex([output, sibling],
                CustomFolderOutputPhysicalSurface.FromEntries(Directory.GetFiles(shared)
                    .Select(path => new RootFileEnumerationEntry(path, File.GetLastWriteTimeUtc(path))), complete));

        PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex baseline = Capture();
        Assert.IsTrue(baseline.TryGetSignature(output, out string saved));
        Assert.IsTrue(baseline.TryGetSignature(sibling, out string other));
        var status = new CustomFolderOutputStatusRow { PhysicalMtimeSignature = saved };
        var siblingStatus = new CustomFolderOutputStatusRow { PhysicalMtimeSignature = other };
        void AssertCurrent(bool current)
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex captured = Capture();
            Assert.AreEqual(current, PlaylistCustomFolderOutputStatusOwner.IsPhysicalCurrent(output, status, captured));
            Assert.IsTrue(PlaylistCustomFolderOutputStatusOwner.IsPhysicalCurrent(sibling, siblingStatus, captured));
        }

        AssertCurrent(true);
        PlaylistCustomFolderOutputOwner.CustomFolderOutputPhysicalMtimeSignatureIndex incomplete = Capture(complete: false);
        Assert.IsFalse(incomplete.TryGetSignature(output, out _));
        Assert.IsFalse(PlaylistCustomFolderOutputStatusOwner.IsPhysicalCurrent(output, status, incomplete));
        File.SetLastWriteTimeUtc(first, stamp.AddDays(1));
        AssertCurrent(false);
        File.SetLastWriteTimeUtc(first, stamp);
        AssertCurrent(true);
        Directory.SetLastWriteTimeUtc(shared, stamp.AddDays(1));
        AssertCurrent(false);
        Directory.SetLastWriteTimeUtc(shared, stamp);
        AssertCurrent(true);
        File.Delete(first);
        Directory.SetLastWriteTimeUtc(shared, stamp);
        AssertCurrent(false);
    }

    /// <summary>2表の生成・未変更・不要ファイル削除をまとめて反映し、実ファイル3件の有限進捗と同期項目を返す。観測先が正常・例外の両方で出力を完了し、誤った総数や観測失敗による処理中断を検出する。</summary>
    [TestMethod]
    // 専用の進捗観測先が正常な場合と例外を投げる場合で、物理反映は同じ結果を維持する。
    [DataRow(false)]
    [DataRow(true)]
    public void Materialization_Lr2StageCountsActualFilesIncludingUnchangedAndIgnoresDedicatedObserverFailure(bool throwObserver)
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, "bmseeker-custom-folder-progress-" + Guid.NewGuid().ToString("N"));
        var settings = new CustomFolderOutputSettingsSnapshot
        {
            LR2RootPath = root,
            LR2CustomFolderOutputBaseDir = root,
            LR2CustomFolderOutputBaseDirRootType = root,
            OperationModeLR2DB = true
        };
        var owner = new PlaylistCustomFolderOutputOwner(
            () => settings,
            table => Enumerable.Range(0, table.playlist_id == 1 ? 2 : 1)
                .Select(index => new PlaylistCustomFolderOutputOwner.CustomFolderDefinition
                {
                    RelativeDirectory = string.Empty,
                    Definition = new Lr2FolderFileDefinition { Title = "Fixed " + table.playlist_id + "-" + index }
                }).ToArray(),
            (table, _) => Path.Combine(root, table.Output_dir),
            (_, _) => CustomFolderOutputPhysicalSurface.Empty,
            (directory, _, _) => [directory],
            _ => { });
        var events = new List<(string Stage, int Processed, int Total)>();
        try
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection first = owner.CreateProjection(new BMSTable
            {
                playlist_id = 1,
                name = "First",
                Output_dir = "First"
            });
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection second = owner.CreateProjection(new BMSTable
            {
                playlist_id = 2,
                name = "Second",
                Output_dir = "Second"
            });
            Directory.CreateDirectory(first.OutputDirectory);
            string unchangedPath = first.Files[0].FilePath;
            string unchangedText = "#COMMAND \r\n#MAXTRACKS 0\r\n#CATEGORY \r\n#TITLE Fixed 1-0\r\n#INFORMATION_A \r\n#INFORMATION_B \r\n\r\n";
            File.WriteAllText(unchangedPath, unchangedText, Encoding.GetEncoding("shift_jis"));
            DateTime unchangedAt = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(unchangedPath, unchangedAt);
            string obsoletePath = Path.Combine(first.OutputDirectory, "0009.lr2folder");
            File.WriteAllText(obsoletePath, "#TITLE Obsolete", Encoding.ASCII);
            string emptyChild = Path.Combine(first.OutputDirectory, "EmptyChild");
            Directory.CreateDirectory(emptyChild);
            first.PhysicalSurface = CustomFolderOutputPhysicalSurface.FromEntries(
                [new RootFileEnumerationEntry(unchangedPath, unchangedAt, new FileInfo(unchangedPath).Length)], true);
            second.PhysicalSurface = CustomFolderOutputPhysicalSurface.Empty;
            PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult result = owner.MaterializeBatch(
                [first, second],
                stageProgressReporter: (stage, processed, total) =>
                {
                    events.Add((stage, processed, total));
                    if (throwObserver)
                    {
                        throw new InvalidOperationException("dedicated observer failure");
                    }
                });

            Assert.AreEqual(2, result.WrittenFileCount);
            Assert.AreEqual(1, result.UnchangedFileCount);
            Assert.AreEqual(1, result.DeletedFileCount);
            Assert.IsFalse(File.Exists(obsoletePath));
            Assert.IsFalse(Directory.Exists(emptyChild));
            CollectionAssert.Contains(result.EmptyOutputDirectories, emptyChild);
            Assert.IsFalse(result.HasUnverifiedFiles);
            Assert.AreEqual(3, result.SyncItems.Count);
            Assert.AreEqual(unchangedAt, File.GetLastWriteTimeUtc(unchangedPath));
            Assert.AreEqual(unchangedText, File.ReadAllText(unchangedPath, Encoding.GetEncoding("shift_jis")));
            CollectionAssert.AreEquivalent(new[] { unchangedPath, Path.Combine(root, "First", "0001.lr2folder"), Path.Combine(root, "Second", "0000.lr2folder") },
                result.SyncItems.Select(item => item.FilePath).ToArray());
            Assert.IsTrue(result.SyncItems.All(item => File.Exists(item.FilePath) && item.LastWriteTimeUtc != null));
            Assert.IsTrue(result.SyncItems.All(item => item.DatabasePath == item.FilePath && item.FolderType == 2));
            Assert.AreEqual("Fixed 1-1", result.SyncItems.Single(item => item.FilePath == first.Files[1].FilePath).Definition.Title);
            (string Stage, int Processed, int Total)[] counts = events.Where(value => value.Stage == "playlist_files").ToArray();
            Assert.IsTrue(counts.Length > 0);
            Assert.IsTrue(counts.All(value => value.Total == 3 && value.Processed >= 0 && value.Processed <= 3));
            Assert.AreEqual(3, counts.Last().Processed);
            Assert.IsTrue(events.Any(value => value.Stage == "playlist_output_discovery" && value.Total == 0));
            int cleanupIndex = events.FindIndex(value => value.Stage == "playlist_output_cleanup");
            Assert.IsTrue(cleanupIndex >= 0);
            Assert.IsTrue(events.Where(value => value.Stage == "playlist_output_cleanup")
                .All(value => value.Processed == 0 && value.Total == 0));
            Assert.IsTrue(events.Skip(cleanupIndex + 1).Any(value => value.Stage == "playlist_files"
                && value.Total == 3 && value.Processed == 2), "次の表の出力は同じ実ファイル総数の有限段階へ戻る。");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>出力定義が空なら書込みと同期項目を作らず、件数付きファイル段階を発行しない。0件作業の架空進捗を検出する。</summary>
    [TestMethod]
    public void Materialization_EmptyFileProjectionOmitsCountedStage()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, "bmseeker-custom-folder-empty-" + Guid.NewGuid().ToString("N"));
        var settings = new CustomFolderOutputSettingsSnapshot
        {
            LR2RootPath = root,
            LR2CustomFolderOutputBaseDir = root,
            LR2CustomFolderOutputBaseDirRootType = root,
            OperationModeLR2DB = true
        };
        var owner = new PlaylistCustomFolderOutputOwner(
            () => settings,
            _ => [],
            (_, _) => root,
            (_, _) => CustomFolderOutputPhysicalSurface.Empty,
            (_, _, _) => [root],
            _ => { });
        var events = new List<(string Stage, int Processed, int Total)>();
        try
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection projection = owner.CreateProjection(
                new BMSTable { playlist_id = 3, name = "Empty", Output_dir = root });
            PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult result = owner.MaterializeBatch(
                [projection], stageProgressReporter: (stage, processed, total) => events.Add((stage, processed, total)));

            Assert.AreEqual(0, result.SyncItems.Count);
            Assert.AreEqual(0, result.WrittenFileCount);
            Assert.IsFalse(events.Any(value => value.Stage == "playlist_files"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>指定した出力基点と子フォルダに定義テキストを書き、同期項目を1件返す。出力先の取り違えと物理結果の配送漏れを検出する。</summary>
    [TestMethod]
    public void ProjectionAndMaterialization_CreateExpectedLr2FolderFileAndSyncItem()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, "bmseeker-custom-folder-owner-" + Guid.NewGuid().ToString("N"));
        var settings = new CustomFolderOutputSettingsSnapshot
        {
            LR2RootPath = root,
            LR2CustomFolderOutputBaseDir = root,
            LR2CustomFolderOutputBaseDirRootType = root,
            OperationModeLR2DB = true
        };
        var table = new BMSTable
        {
            playlist_id = 42,
            name = "Owner test",
            Output_dir = "owner-output"
        };
        var owner = new PlaylistCustomFolderOutputOwner(
            () => settings,
            _ =>
            [
                new PlaylistCustomFolderOutputOwner.CustomFolderDefinition
                {
                    RelativeDirectory = "nested",
                    Definition = new Lr2FolderFileDefinition { Command = "song.hash = 'abc'", Title = "Owner test" },
                    IsRandomVariant = false
                }
            ],
            (currentTable, currentSettings) => Path.Combine(currentSettings.LR2CustomFolderOutputBaseDir, currentTable.Output_dir),
            (directories, reason) => CustomFolderOutputPhysicalSurface.Empty,
            (directory, currentTable, currentSettings) => [directory],
            _ => { });

        try
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection projection = owner.CreateProjection(table);

            PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult result = owner.MaterializeBatch([projection]);
            Assert.AreEqual(1, result.WrittenFileCount);
            Assert.AreEqual(1, result.SyncItems.Count);
            Assert.IsTrue(File.Exists(Path.Combine(root, "owner-output", "nested", "0000.lr2folder")));
            StringAssert.Contains(File.ReadAllText(projection.Files[0].FilePath), "#TITLE Owner test");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>古い内容を修復した後、同内容の捕捉済みファイルは書き直さずShift_JISバイト列と時刻を保持する。更新の未反映と不要な再書込みを検出する。</summary>
    [TestMethod]
    public void Materialization_RepairsStaleFileAndDoesNotRewriteExplicitlyCapturedCurrentFile()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, "bmseeker-custom-folder-owner-" + Guid.NewGuid().ToString("N"));
        var settings = new CustomFolderOutputSettingsSnapshot
        {
            LR2RootPath = root,
            LR2CustomFolderOutputBaseDir = root,
            LR2CustomFolderOutputBaseDirRootType = root,
            OperationModeLR2DB = true
        };
        var table = new BMSTable
        {
            playlist_id = 43,
            name = "Owner idempotence test",
            Output_dir = "owner-output"
        };
        var owner = new PlaylistCustomFolderOutputOwner(
            () => settings,
            _ =>
            [
                new PlaylistCustomFolderOutputOwner.CustomFolderDefinition
                {
                    RelativeDirectory = string.Empty,
                    Definition = new Lr2FolderFileDefinition { Command = "song.hash = 'def'", Title = "Owner idempotence test" },
                    IsRandomVariant = false
                }
            ],
            (currentTable, currentSettings) => Path.Combine(currentSettings.LR2CustomFolderOutputBaseDir, currentTable.Output_dir),
            (directories, reason) => CustomFolderOutputPhysicalSurface.Empty,
            (directory, currentTable, currentSettings) => [directory],
            _ => { });

        try
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection projection = owner.CreateProjection(table);
            string filePath = projection.Files[0].FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, "stale content", System.Text.Encoding.GetEncoding("shift_jis"));
            PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult first = owner.MaterializeBatch([projection]);
            DateTime expectedTimestamp = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(filePath, expectedTimestamp);
            projection.PhysicalSurface = CustomFolderOutputPhysicalSurface.FromEntries(
                [new RootFileEnumerationEntry(filePath, expectedTimestamp, new FileInfo(filePath).Length)],
                discoveryComplete: true);

            PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult second = owner.MaterializeBatch([projection]);

            Assert.AreEqual(1, first.WrittenFileCount);
            Assert.AreEqual(0, second.WrittenFileCount);
            Assert.AreEqual(1, second.UnchangedFileCount);
            Assert.AreEqual(expectedTimestamp, File.GetLastWriteTimeUtc(filePath));
            CollectionAssert.AreEqual(
                System.Text.Encoding.GetEncoding("shift_jis").GetBytes("#COMMAND song.hash = 'def'\r\n#MAXTRACKS 0\r\n#CATEGORY \r\n#TITLE Owner idempotence test\r\n#INFORMATION_A \r\n#INFORMATION_B \r\n\r\n"),
                File.ReadAllBytes(filePath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>捕捉結果から欠けたファイルが排他ロック中なら未検証として返し、書込み・未変更扱い・同期項目化を行わず元内容を保つ。検証失敗を成功へ隠す誤りを検出する。</summary>
    [TestMethod]
    public void Materialization_LeavesLockedOmittedFileUnverified()
    {
        using var migrationWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(migrationWorkspace.RootDirectory, "bmseeker-custom-folder-owner-" + Guid.NewGuid().ToString("N"));
        var settings = new CustomFolderOutputSettingsSnapshot
        {
            LR2RootPath = root,
            LR2CustomFolderOutputBaseDir = root,
            LR2CustomFolderOutputBaseDirRootType = root,
            OperationModeLR2DB = true
        };
        var table = new BMSTable
        {
            playlist_id = 44,
            name = "Owner locked file test",
            Output_dir = "owner-locked-output"
        };
        var owner = new PlaylistCustomFolderOutputOwner(
            () => settings,
            _ =>
            [
                new PlaylistCustomFolderOutputOwner.CustomFolderDefinition
                {
                    RelativeDirectory = string.Empty,
                    Definition = new Lr2FolderFileDefinition { Command = "song.hash = 'ghi'", Title = "Owner locked file test" },
                    IsRandomVariant = false
                }
            ],
            (currentTable, currentSettings) => Path.Combine(currentSettings.LR2CustomFolderOutputBaseDir, currentTable.Output_dir),
            (directories, reason) => CustomFolderOutputPhysicalSurface.Empty,
            (directory, currentTable, currentSettings) => [directory],
            _ => { });

        try
        {
            PlaylistCustomFolderOutputOwner.CustomFolderOutputProjection projection = owner.CreateProjection(table);
            string filePath = projection.Files[0].FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, projection.Files[0].Text, System.Text.Encoding.GetEncoding("shift_jis"));
            projection.PhysicalSurface = CustomFolderOutputPhysicalSurface.FromEntries([], discoveryComplete: true);
            byte[] originalBytes = File.ReadAllBytes(filePath);

            using (var locked = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                PlaylistCustomFolderOutputOwner.CustomFolderBatchMaterializationResult result = owner.MaterializeBatch([projection]);

                Assert.IsTrue(result.HasUnverifiedFiles);
                CollectionAssert.Contains(result.UnverifiedFilePaths, filePath);
                Assert.AreEqual(0, result.WrittenFileCount);
                Assert.AreEqual(0, result.UnchangedFileCount);
                Assert.AreEqual(0, result.SyncItems.Count);
            }

            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(filePath));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

}
