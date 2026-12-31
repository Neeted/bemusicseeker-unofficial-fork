using System.Collections.ObjectModel;
using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class BmsLibraryMutationBoundaryTests
{
    /// <summary>
    /// 保証：モデルのOKだけの警告は、操作の収集先へ重複を除いて加わり、モデルの窓口へは同期にも待たない投函でも届かない。
    /// 実通知には対象パスを保持する。
    /// </summary>
    /// <remarks>実ライブラリのフォルダ変更から警告を生産し、収集先への実接続と重複の除去を確認する。同期の即時表示や投函へ落ちる誤りを検出する。</remarks>
    [TestMethod]
    public void RenameChartFolder_AddsOkNoticeToOperationCollectorWithoutModelDisplay()
    {
        var databaseScope = new ApplicationDatabaseScope();

        WithTemporarySongDb(delegate (string songDbPath)
        {
            var dialogService = new RecordingDialogService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null!, null, null!, dialogService);
            string missingDirectoryPath = Path.Combine(Path.GetTempPath(), "BeMusicSeeker_MutationBoundary_" + Guid.NewGuid().ToString("N"));
            var notices = new LibraryOperationNotices();

            library.RenameChartFolder(missingDirectoryPath, "RenamedFolder", notices);
            library.RenameChartFolder(missingDirectoryPath, "RenamedFolder", notices);

            Assert.AreEqual(0, dialogService.CallCount, "モデルの窓口へ同期に表示しない。");
            Assert.AreEqual(0, dialogService.Posted.Count, "モデルの窓口へ投函しない。");
            IReadOnlyList<BMSLibrary.OperationDialogMessage> collected = notices.Snapshot();
            Assert.AreEqual(1, collected.Count, "同じ警告は一件へまとめる。");
            StringAssert.Contains(collected[0].MessageBoxText, missingDirectoryPath);
        });
    }

    private static ObservableCollection<ChartPackage> CreatePackageCollection(IEnumerable<ChartPackage> packages)
    {
        return new ObservableCollection<ChartPackage>([.. (packages ?? [])]);
    }

    /// <summary>
    /// 保証：保存済み通常・追加・ルート形式の管理出力と移動元・移動先・祖先が交差する変更だけをP活動中に拒否し、非交差は確定する。
    /// </summary>
    /// <remarks>実ディレクトリ移動とDB更新を使い、交差拒否時の無副作用およびP解放後の明示再要求成功を観測する。</remarks>
    [TestMethod]
    [DataRow("normal", "source")]
    [DataRow("normal", "destination")]
    [DataRow("normal", "ancestor")]
    [DataRow("normal", "disjoint")]
    [DataRow("root", "source")]
    [DataRow("additional", "source")]
    public void FolderMutation_UsesPlaylistAdmissionOnlyForActualManagedIntersection(string role, string intersection)
    {
        var databaseScope = new ApplicationDatabaseScope();

        OwnedChartCollectionTestSupport.WithTemporarySongDb(songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string baseDirectory = Path.Combine(root, "Managed");
            string sourceDirectory = intersection switch
            {
                "source" => Path.Combine(baseDirectory, "Pack"),
                "ancestor" => Path.Combine(root, "Container"),
                _ => Path.Combine(root, "Source")
            };
            if (intersection == "ancestor") { baseDirectory = Path.Combine(sourceDirectory, "Managed"); }
            string newName = intersection == "destination" ? "Managed" : "Moved";
            string destinationDirectory = Path.Combine(Path.GetDirectoryName(sourceDirectory) ?? root, newName);
            Directory.CreateDirectory(sourceDirectory);
            string path = Path.Combine(sourceDirectory, "chart.bms");
            File.WriteAllText(path, "#PLAYER 1\n#TITLE Scope\n");
            BmsLibraryOptionsSnapshot options = new()
            {
                OperationModeLR2DB = true,
                LR2CustomFolderOutputBaseDir = role == "normal" ? baseDirectory : Path.Combine(root, "OtherNormal"),
                LR2CustomFolderOutputBaseDirRootType = role == "root" ? baseDirectory : Path.Combine(root, "OtherRoot"),
                LR2CustomFolderAdditionalOutputBaseDirs = role == "additional" ? [baseDirectory] : []
            };
            var dialogs = new RecordingDialogService();
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, dialogs,
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => options,
                settings: TestBmsFactory.CreateRootSettings([], lr2: true))
            { BmsCharts = [OwnedChartCollectionTestSupport.CreateFile(new string('a', 32), path)], BmsonCharts = [] };
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs(library.BmsCharts);
            Assert.IsTrue(library.Lr2Synchronization.PlaylistOperationAdmission.TryEnter(out IDisposable playlistLease));
            try
            {
                var notices = new LibraryOperationNotices();
                LibraryMutationSessionReceipt receipt = library.RenameChartFolderWithReceipt(sourceDirectory, newName, notices);
                if (intersection == "disjoint")
                {
                    Assert.AreEqual(1, receipt.ConfirmedChangeCount);
                    Assert.IsFalse(File.Exists(path));
                    Assert.IsTrue(File.Exists(Path.Combine(destinationDirectory, "chart.bms")));
                }
                else
                {
                    Assert.AreEqual(0, receipt.ConfirmedChangeCount);
                    Assert.IsTrue(File.Exists(path));
                    Assert.IsFalse(Directory.Exists(destinationDirectory));
                    Assert.IsTrue(notices.Snapshot().Count > 0, "拒否の理由は操作の収集先へ加わる。");
                    Assert.AreEqual(0, dialogs.CallCount, "モデルの窓口へ同期に表示しない。");
                    Assert.AreEqual(0, dialogs.Posted.Count, "モデルの窓口へ投函しない。");
                    using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                    { Assert.AreEqual(path, db.Table<LR2SongDB.song>().Single().path); }
                    playlistLease.Dispose();
                    receipt = library.RenameChartFolderWithReceipt(sourceDirectory, newName, new LibraryOperationNotices());
                    Assert.AreEqual(1, receipt.ConfirmedChangeCount);
                    Assert.IsFalse(File.Exists(path));
                    Assert.IsTrue(File.Exists(Path.Combine(destinationDirectory, "chart.bms")));
                }
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly())
                { Assert.AreEqual(Path.Combine(destinationDirectory, "chart.bms"), db.Table<LR2SongDB.song>().Single().path); }
            }
            finally { playlistLease.Dispose(); library.RequestShutdown("managed-intersection-test"); }
        });
    }

    /// <summary>
    /// 保証：song.dbを読めなくても、管理出力との交差判定は捕捉した出力基点だけで成立する。判定がDBや表の一覧を読む実装への退行を検出する。
    /// </summary>
    /// <remarks>改名などの操作全体では後続のDB処理も同じsong.dbで失敗し判定段階を区別できないため、全操作が共有する受付の入口を直接使う。</remarks>
    [TestMethod]
    public void ManagedOutputAdmission_DoesNotReadSongDatabase()
    {
        var databaseScope = new ApplicationDatabaseScope();

        OwnedChartCollectionTestSupport.WithTemporarySongDb(songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string managed = Path.Combine(root, "Managed");
            BmsLibraryOptionsSnapshot options = new() { OperationModeLR2DB = true, LR2CustomFolderOutputBaseDir = managed };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, null, null, new RecordingDialogService(),
                new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher), () => options,
                settings: TestBmsFactory.CreateRootSettings([], lr2: true))
            { BmsCharts = [], BmsonCharts = [] };
            byte[] original = File.ReadAllBytes(songDbPath);
            ChartFileOperationSynchronizer playlistAdmission = library.Lr2Synchronization.PlaylistOperationAdmission;
            Assert.IsTrue(playlistAdmission.TryEnter(out IDisposable held));
            LibraryFileMutationLease? acquired = null;
            try
            {
                File.WriteAllBytes(songDbPath, [.. Enumerable.Repeat((byte)'x', 4096)]);
                Assert.Throws<SQLite.SQLiteException>(() =>
                {
                    using LR2SongDBExtended db = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                    _ = db.ExecuteScalar<long>("SELECT COUNT(1) FROM sqlite_master;");
                }, "前提：song.dbを読めない。");

                string[] outside = [Path.Combine(root, "Source"), Path.Combine(root, "Destination")];
                Assert.IsTrue(library.Lr2Synchronization.TryEnterManagedOutputMutation(outside, out acquired));
                Assert.IsNull(acquired, "非交差ではPを取得しない。");

                string[] crossing = [Path.Combine(root, "Source"), Path.Combine(managed, "Pack")];
                Assert.IsFalse(library.Lr2Synchronization.TryEnterManagedOutputMutation(crossing, out acquired));
                Assert.IsNull(acquired);

                held.Dispose();
                Assert.IsTrue(library.Lr2Synchronization.TryEnterManagedOutputMutation(crossing, out acquired));
                Assert.IsNotNull(acquired);
                Assert.IsTrue(playlistAdmission.IsActive);
                acquired.Dispose();
                Assert.IsFalse(playlistAdmission.IsActive);
            }
            finally
            {
                acquired?.Dispose();
                held.Dispose();
                File.WriteAllBytes(songDbPath, original);
                library.RequestShutdown("managed-output-admission-test");
            }
        });
    }

    private static void WithTemporarySongDb(Action<string> testAction)
    {
        using var caseWorkspace2 = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string tempRootPath = Path.Combine(caseWorkspace2.RootDirectory, "BeMusicSeeker_MutationBoundaryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRootPath);
        string songDbPath = Path.Combine(tempRootPath, "song.db");
        File.WriteAllBytes(songDbPath, []);
        try
        {
            testAction(songDbPath);
        }
        finally
        {
            if (Directory.Exists(tempRootPath))
            {
                Directory.Delete(tempRootPath, recursive: true);
            }
        }
    }

    private sealed class RecordingDialogService : IBmsLibraryDialogService
    {
        private readonly object lockObject = new();

        public List<DialogCall> Calls { get; } = [];

        public MessageBoxResult ResultToReturn { get; set; } = MessageBoxResult.OK;

        public int CallCount
        {
            get
            {
                lock (lockObject)
                {
                    return Calls.Count;
                }
            }
        }

        public DialogCall GetCall(int index)
        {
            lock (lockObject)
            {
                return Calls[index];
            }
        }

        public MessageBoxResult Confirm(string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            lock (lockObject)
            {
                Calls.Add(new DialogCall
                {
                    Message = messageBoxText,
                    Caption = caption,
                    Button = button,
                    Icon = icon,
                    DefaultResult = defaultResult
                });
            }
            return ResultToReturn;
        }

        public List<BMSLibrary.OperationDialogMessage> Posted { get; } = [];

        public void Post(IReadOnlyList<BMSLibrary.OperationDialogMessage> messages, Func<bool> shouldSuppress)
        {
            lock (lockObject)
            {
                Posted.AddRange(messages);
            }
        }
    }

    private sealed class DialogCall
    {
        public string Message { get; set; } = string.Empty;

        public string Caption { get; set; } = string.Empty;

        public MessageBoxButton Button { get; set; }

        public MessageBoxImage Icon { get; set; }

        public MessageBoxResult DefaultResult { get; set; }
    }

}
