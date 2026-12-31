using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 導入後に、変更セッションが資源を置いた導入先の既存譜面だけを一回の保守で再評価すること、
/// 資源のみ導入の「新規」表示が保守後の現在値から作られることを、実FS・実SQLiteと本番の入口で確認します。
/// </summary>
[TestClass]
public sealed class BmsLibraryPackageInstallServiceExistingChartMaintenanceTests
{
    private const string ToneReference = "#PLAYER 1\n#TITLE t\n#BPM 120\n#WAV01 tone.wav\n#00111:01";

    /// <summary>保存済みの保守行（定義1・存在 <paramref name="existing"/>）を持つ所持譜面を作ります。</summary>
    private static ChartFile Owned(string path, int existing, bool encodingFixed = false, bool ignored = false, int defined = 1)
    {
        ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
        return ChartFileProjection.WithMaintenance(parsed, new ResourceHealthMaintenanceSnapshot
        {
            Path = path,
            Hash = parsed.Md5,
            Encoding = "utf-8",
            EncodingFixed = encodingFixed,
            FilesWarningIgnored = ignored,
            WavFilesDefined = defined,
            WavFilesExisting = existing,
            BgaFilesDefined = 0,
            BgaFilesExisting = 0,
            MovieFilesDefined = 0,
            MovieFilesExisting = 0,
            StagefileDefined = false,
            StagefileExisting = false,
            BannerDefined = false,
            BannerExisting = false,
            BackbmpDefined = false,
            BackbmpExisting = false,
            Origin = MaintenanceInfoOrigin.DbHydrated
        });
    }

    private static void Seed(ApplicationDatabaseScope scope, string songDb, IEnumerable<ChartFile> charts, params ChartPackage[] pending)
    {
        new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).EnsureLibraryStartupSchema();
        BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(scope, songDb, db =>
        {
            foreach (ChartFile chart in charts)
            {
                db.InsertOrReplace(ChartSongStorageMapping.ToBmsRow(chart), typeof(LR2SongDB.song));
                db.InsertOrReplace(MaintenanceStorageMapping.ToStorage(chart.ResourceHealthMaintenanceSnapshot), typeof(LR2SongDBExtended.maintenance));
            }
            foreach (ChartPackage package in pending) { db.InsertOrReplace(package, typeof(LR2SongDBExtended.install)); }
        });
    }

    private static TestBmsLibrary CreateLibrary(ApplicationDatabaseScope scope, string songDb, string root, IRootFileEnumerator? enumerator,
        IEnumerable<ChartFile> charts, IEnumerable<ChartPackage> pending, bool deleteSource = false, string? installDir = null,
        IBmsLibraryDialogService? dialogs = null, bool smartOverwrite = false, params string[] indexRoots)
    {
        var library = new TestBmsLibrary(scope, songDb, null, null, new RealFileMutationService(), dialogs ?? new RecordingDialogService(),
            new TestUiScheduler(() => null), () => new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                BMSInstallDir = installDir ?? root,
                FolderNameFormat = "%TITLE%",
                DeletePendingPackageSourceAfterInstall = deleteSource,
                EnableSmartComponentOverwrite = smartOverwrite
            }, settings: TestBmsFactory.CreateRootSettings([root]), rootFileEnumerator: enumerator)
        {
            BmsCharts = [.. charts],
            BmsonCharts = [],
            ChartPackagesPending = CreatePackageCollection(pending),
            ChartPackagesInstalled = CreatePackageCollection([])
        };
        if (indexRoots.Length > 0)
        {
            Assert.IsTrue(ChartDirectoryScanBuilder.TryBuildFromRoots(indexRoots, out ChartScanResult scan, out _));
            LibraryResourceIndexTestSupport.GetOwner(library).Replace(LibraryResourceIndex.CreateFromScanResult(scan));
        }
        return library;
    }

    private static ChartPackage Package(string source, string? destination, params string[] relativeCharts)
    {
        List<PackageChartEntry> entries = [];
        foreach (string relative in relativeCharts)
        {
            ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(Path.Combine(source, relative)));
            entries.Add(destination == null ? PackageChartEntry.FromChart(chart) : ChartPackageTestExtensions.CreateEntryWithInstallDestination(chart, destination));
        }
        ChartPackage package = ChartPackageTestExtensions.CreatePackage(entries.ToArray());
        package.path = source;
        package.delete_parent = false;
        return package;
    }

    private static LR2SongDBExtended.maintenance? ReadMaintenance(ApplicationDatabaseScope scope, string songDb, string path)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
        return db.Find<LR2SongDBExtended.maintenance>(path);
    }

    private static int ChartInfoCount(ApplicationDatabaseScope scope, string songDb, string sha256)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
        return db.ExecuteScalar<int>("SELECT COUNT(1) FROM chart_info WHERE sha256 = ?;", sha256);
    }

    private static string? ReadSongTitle(ApplicationDatabaseScope scope, string songDb, string path)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
        return db.Find<LR2SongDB.song>(path)?.title;
    }

    private static void CreateAudit(ApplicationDatabaseScope scope, string songDb)
    {
        using LR2SongDBExtended db = scope.OpenSongWrite(songDb);
        db.Execute("CREATE TABLE audit(tbl TEXT, path TEXT)");
        foreach (string table in new[] { "maintenance", "song" })
        {
            db.Execute($"CREATE TRIGGER audit_{table}_ins AFTER INSERT ON {table} BEGIN INSERT INTO audit VALUES('{table}', NEW.path); END;");
            db.Execute($"CREATE TRIGGER audit_{table}_upd AFTER UPDATE ON {table} BEGIN INSERT INTO audit VALUES('{table}', NEW.path); END;");
        }
    }

    private static int AuditCount(ApplicationDatabaseScope scope, string songDb, string table, string? path = null)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
        return path == null
            ? db.ExecuteScalar<int>("SELECT COUNT(*) FROM audit WHERE tbl = ?", table)
            : db.ExecuteScalar<int>("SELECT COUNT(*) FROM audit WHERE tbl = ? AND path = ?", table, path);
    }

    /// <summary>
    /// 通常一覧の更新通知（<see cref="BMSLibrary.NormalLibraryRefreshNotificationVersion"/> の変更）の回数と、
    /// 各通知の時点で変更の受付を新しく取得できる（操作の排他を解放済み）かを記録します。
    /// </summary>
    private sealed class NotificationProbe : IDisposable
    {
        private readonly BMSLibrary library;
        private readonly System.ComponentModel.PropertyChangedEventHandler handler;

        internal NotificationProbe(BMSLibrary library)
        {
            this.library = library;
            handler = (_, args) =>
            {
                if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion)) { return; }
                Count++;
                try
                {
                    using LibraryFileMutationLease? probe = library.Lr2Synchronization.TryBeginMutation("existing_maintenance_notification_probe");
                    ReleasedAtEveryNotification &= probe != null;
                }
                catch (Exception exception) { Failure = exception; }
            };
            library.PropertyChanged += handler;
        }

        internal int Count { get; private set; }

        internal bool ReleasedAtEveryNotification { get; private set; } = true;

        internal Exception? Failure { get; private set; }

        public void Dispose() => library.PropertyChanged -= handler;
    }

    /// <summary>失敗の連鎖に、テストが注入した印が含まれることを確認します。</summary>
    private static void AssertFailureCause(Exception? failure, string marker)
    {
        Assert.IsNotNull(failure, "必須反映失敗の原因を保持する。");
        StringAssert.Contains(failure.ToString(), marker, "注入した失敗を原因として保持する。");
    }

    private static bool HasWavMissing(ResourceHealthIndexSnapshot snapshot, ChartFile chart)
        => snapshot.GetProjection(chart.Kind, chart.Path, chart.Md5).Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing);

    /// <summary>指定した走査要求だけを失敗させ、それ以外は実FSを列挙します。</summary>
    private sealed class FailingEnumerator(string failingRoot, bool throwFailure) : IRootFileEnumerator
    {
        internal int Failures { get; private set; }

        public RootFileEnumerationResult EnumerateFiles(IEnumerable<string> rootDirectories, IEnumerable<RootFileEnumerationGroup> groups, bool verboseLog = false)
        {
            string[] roots = rootDirectories.ToArray();
            if (roots.Contains(failingRoot, StringComparer.OrdinalIgnoreCase))
            {
                Failures++;
                if (throwFailure) { throw new IOException("injected enumeration failure"); }
                return new RootFileEnumerationResult { Success = false, IsComplete = true, ErrorReason = "injected" };
            }
            return new FastRootFileEnumerator().EnumerateFiles(roots, groups, verboseLog);
        }
    }

    /// <summary>
    /// 推定先導入で、資源を置いた導入先の配下（直下・子階層）と、資源索引に Entry がある祖先の直下の所持譜面だけを再評価し、
    /// 導入先を含まない別の子階層・Entry のない祖先の直下・無関係なフォルダの所持譜面を評価しない。追加した譜面は新規解析で保存し、
    /// 既存譜面の文字コード・修正済み状態・無視指定は変えない。配下を集めない・祖先を見ない・全所持を走査する誤りを、古い保守行の直りと残りで検出する。
    /// </summary>
    /// <remarks>
    /// 古い保守行（存在数を実配置と逆にした行）で評価の有無を観測する。保守行の書込み回数は監査トリガーで数える。
    /// 導入先の子階層と、登録ルート直下の無関係なフォルダに、ファイルを削除した読めない所持譜面を一件ずつ置き、読取りの有無を案内で観測する。
    /// 複数パッケージ・重なる範囲・保留の譜面は <see cref="EstimatedInstall_TwoPackagesIntoOverlappingDirectories_EvaluatesSharedExistingChartsOnce"/> が分担する。
    /// </remarks>
    [TestMethod]
    public void EstimatedInstall_ReevaluatesExistingChartsUnderInstallDirectoryAndIndexedAncestorOnly()
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), parent = Path.Combine(lib, "P"), dest = Path.Combine(parent, "D"), other = Path.Combine(parent, "O"), unrelated = Path.Combine(lib, "Q");
            string p = CreateBmsFile(parent, "p.bms", "#TITLE p\n#BPM 120\n#WAV01 D/tone.wav\n#00111:01");
            string d = CreateBmsFile(dest, "d.bms", ToneReference);
            string s = CreateBmsFile(Path.Combine(dest, "sub"), "s.bms", ToneReference);
            string m = CreateBmsFile(Path.Combine(dest, "sub"), "m.bms", ToneReference + "\n#COMMENT m");
            string o = CreateBmsFile(other, "o.bms", ToneReference);
            string r = CreateBmsFile(lib, "r.bms", ToneReference);
            string q = CreateBmsFile(unrelated, "q.bms", ToneReference);
            string x = CreateBmsFile(unrelated, "x.bms", ToneReference + "\n#COMMENT x");
            string source = Path.Combine(root, "Pending");
            CreateBmsFile(source, "n.bms", ToneReference + "\n#COMMENT n");
            File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllBytes(Path.Combine(source, "sub", "tone.wav"), [1]);
            ChartFile[] owned =
            [
                Owned(p, 0), Owned(d, 0, encodingFixed: true, ignored: true), Owned(s, 0),
                Owned(o, 1), Owned(r, 1), Owned(q, 1), Owned(m, 1), Owned(x, 1)
            ];
            File.Delete(m);
            File.Delete(x);
            ChartPackage package = Package(source, dest, "n.bms");
            Seed(scope, songDb, owned, package);
            CreateAudit(scope, songDb);
            // 索引の走査範囲は P の配下だけにして、ライブラリ直下 Lib を Entry のない祖先にする。
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, [package], indexRoots: [parent]);
            try
            {
                OwnedChartCollectionTestSupport.EnsureCurrentResourceHealthIndex(library);
                ResourceHealthIndexSnapshot beforeIndex = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, beforeIndex);
                Assert.IsTrue(HasWavMissing(beforeIndex, owned[0]) && HasWavMissing(beforeIndex, owned[2]), "評価前の索引は古い保守行の不足を投影している。");
                var notices = new LibraryOperationNotices();
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], notices);

                Assert.IsTrue(result.SessionReceipt.DurableCommit, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                foreach (string path in new[] { p, d, s })
                {
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, path)!.wav_files_existing, path);
                    Assert.AreEqual(100, library.BmsCharts.Single(chart => chart.Path == path).WAVHealth, path + " の現在値は実配置へ直る。");
                }
                foreach (string path in new[] { o, r, q })
                {
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, path)!.wav_files_existing, path + " は評価しない");
                    Assert.AreEqual(100, library.BmsCharts.Single(chart => chart.Path == path).WAVHealth, path + " の現在値は変えない。");
                }
                Assert.AreEqual(1, AuditCount(scope, songDb, "maintenance", d), "既存譜面の保守行は一回だけ書く。");
                Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance", o) + AuditCount(scope, songDb, "maintenance", r) + AuditCount(scope, songDb, "maintenance", q));
                Assert.AreEqual(0, AuditCount(scope, songDb, "song", d), "再評価は song を書かない。");
                LR2SongDBExtended.maintenance dRow = ReadMaintenance(scope, songDb, d)!;
                Assert.IsTrue(dRow.is_encoding_fixed);
                Assert.AreEqual(true, dRow.is_files_warning_ignored);
                foreach (string path in new[] { p, s })
                {
                    LR2SongDBExtended.maintenance row = ReadMaintenance(scope, songDb, path)!;
                    Assert.IsFalse(row.is_encoding_fixed, path);
                    Assert.AreEqual(false, row.is_files_warning_ignored, path);
                }
                LR2SongDBExtended.maintenance added = ReadMaintenance(scope, songDb, Path.Combine(dest, "n.bms"))!;
                Assert.IsNotNull(added, "追加した譜面は新規解析で保存する。");
                Assert.AreEqual(1, added.wav_files_existing);
                Assert.IsFalse(string.IsNullOrWhiteSpace(added.encoding), "追加した譜面は新規解析で文字コードを判定する。");
                BMSLibrary.OperationDialogMessage[] readFailures = [.. notices.Snapshot().Where(message => message.MessageBoxText.Contains(m, StringComparison.Ordinal))];
                Assert.AreEqual(1, readFailures.Length, "導入先の子階層の読めない譜面は読まれ、案内は1件分。");
                StringAssert.StartsWith(readFailures[0].MessageBoxText, Resources.Error_BmsLoadFailedSkip.Split("{0}", StringSplitOptions.None)[0]);
                Assert.IsFalse(notices.Snapshot().Any(message => message.MessageBoxText.Contains(x, StringComparison.Ordinal)), "無関係なフォルダの譜面は読まない。");
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, m)!.wav_files_existing, "読めない既存譜面の保守行は変えない。");
                foreach (ChartFile before in owned)
                {
                    Assert.AreEqual(0, ChartInfoCount(scope, songDb, before.Sha256), before.Path + " の詳細情報は作らない。");
                    Assert.AreEqual(before.Title, ReadSongTitle(scope, songDb, before.Path), before.Path + " のタイトルは変えない。");
                    ChartFile current = library.BmsCharts.Single(chart => chart.Path == before.Path);
                    Assert.AreEqual(before.RawTitle, current.RawTitle);
                    Assert.AreEqual("utf-8", ReadMaintenance(scope, songDb, before.Path)!.encoding, before.Path + " の判定済みの文字コードは変えない。");
                    Assert.AreEqual(before.EncodingName, current.EncodingName, before.Path);
                }
                ChartFile addedChart = library.BmsCharts.Single(chart => chart.Path == Path.Combine(dest, "n.bms"));
                Assert.AreEqual(1, ChartInfoCount(scope, songDb, addedChart.Sha256), "詳細情報は追加した譜面だけに作る。");
                ResourceHealthIndexSnapshot afterIndex = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, afterIndex, "構築済みの健全性索引を保つ。");
                foreach (string path in new[] { p, s })
                {
                    Assert.IsFalse(HasWavMissing(afterIndex, library.BmsCharts.Single(chart => chart.Path == path)), path + " の索引の投影は直った値になる。");
                }
            }
            finally { library.RequestShutdown("existing-maintenance-scope"); }
        });
    }

    /// <summary>
    /// 新しいフォルダへの導入では、導入先の既存譜面が0件で、所持譜面を読まず保守行を書かない。Entry がある祖先の直下だけを再評価し、
    /// 兄弟フォルダ・Entry のない祖先は対象外。強制導入・自動導入・推定先導入のどれでも同じになる。入口ごとの登録漏れと、0件でも全体を読む誤りを検出する。
    /// </summary>
    /// <remarks>
    /// 兄弟の譜面はファイルを削除して読めなくし、読まれれば案内が出る状態にする。自動導入は入力フォルダを登録してそのまま導入し、
    /// フォルダごと移動する強制・自動導入では、置いた資源の有無を確定できないため再評価する。導入先は書式 %TITLE% でライブラリ直下の New になる。強制導入と同じ終端処理を別の呼出し箇所で登録するため、自動導入の行で登録漏れを検出する。
    /// 自動導入では再検査と詳細解析の実通知も記録する。Entry がある場合に異なる分母と対象、評価後の不定の反映への切替を確認し、
    /// 追加譜面以外を詳細解析の件数に混ぜる誤りや終端で再検査へ戻る誤りを検出する。
    /// </remarks>
    [TestMethod]
    [DataRow("estimated", true)]
    [DataRow("force", true)]
    [DataRow("auto", true)]
    [DataRow("estimated", false)]
    [DataRow("force", false)]
    [DataRow("auto", false)]
    public void Install_ToNewFolder_ReevaluatesOnlyIndexedAncestorDirectChildren(string entry, bool ancestorIndexed)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), dest = Path.Combine(lib, "New");
            string top = CreateBmsFile(lib, "top.bms", "#TITLE top\n#BPM 120\n#WAV01 New/tone.wav\n#00111:01");
            string sibling = CreateBmsFile(Path.Combine(lib, "Sib"), "sib.bms", ToneReference);
            string gone = CreateBmsFile(Path.Combine(lib, "Gone"), "gone.bms", ToneReference);
            ChartFile[] owned = [Owned(top, 0), Owned(sibling, 1), Owned(gone, 1)];
            File.Delete(gone);
            string source = Path.Combine(root, "Pending");
            CreateBmsFile(source, "New.bms", "#TITLE New\n#BPM 120\n#WAV01 tone.wav\n#00111:01");
            File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
            bool estimated = entry == "estimated", auto = entry == "auto";
            if (estimated) { Directory.CreateDirectory(dest); }
            ChartPackage? package = auto ? null : Package(source, estimated ? dest : null, "New.bms");
            ChartPackage[] pending = package == null ? [] : [package];
            Seed(scope, songDb, owned, pending);
            CreateAudit(scope, songDb);
            // 兄弟だけを索引の走査範囲に入れ、Lib を Entry のない祖先にするか、Lib を含めて Entry のある祖先にする。
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, pending,
                indexRoots: ancestorIndexed ? [Path.Combine(lib, "Sib"), lib] : [Path.Combine(lib, "Sib")]);
            try
            {
                var notices = new LibraryOperationNotices();
                var progress = new RecordingPackageInstallProgressWriter();
                LibraryMutationSessionReceipt? receipt = entry switch
                {
                    "force" => library.ForceInstallPendingPackagesWithReceipt([package!], approveNormalInstallOverride: true, approvedNormalInstallOverridePackages: null, notices),
                    "auto" => library.InstallChartPackagesAutoWithProgressAsync([source], CancellationToken.None, progress, notices)
                        .GetAwaiter().GetResult().SessionReceipt,
                    _ => library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package!], notices).SessionReceipt
                };

                Assert.IsNotNull(receipt, "導入の変更セッションを確定した。");
                Assert.IsTrue(receipt.DurableCommit, receipt.PrimaryFailure?.ToString());
                Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
                Assert.AreEqual(ancestorIndexed ? 1 : 0, ReadMaintenance(scope, songDb, top)!.wav_files_existing, "Entry がある祖先の直下だけを再評価する。");
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, sibling)!.wav_files_existing);
                Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance", sibling));
                Assert.AreEqual(ancestorIndexed ? 1 : 0, AuditCount(scope, songDb, "maintenance", top));
                Assert.IsFalse(notices.Snapshot().Any(message => message.MessageBoxText.Contains(gone, StringComparison.Ordinal)), "対象外の譜面は読まない。");
                string installedPath = Path.Combine(dest, "New.bms");
                Assert.IsNotNull(ReadMaintenance(scope, songDb, installedPath), "追加した譜面は新規解析で保存する。");
                if (auto)
                {
                    int rescanEnd = AssertCompletedChartStage(progress.Updates, PackageInstallProgressKind.Rescan,
                        ancestorIndexed ? [installedPath, top] : [installedPath]);
                    int analyzeEnd = AssertCompletedChartStage(progress.Updates, PackageInstallProgressKind.Analyze, [installedPath]);
                    int analyzeStart = progress.Updates.FindIndex(update => update.Kind == PackageInstallProgressKind.Analyze);
                    Assert.IsLessThan(analyzeStart, rescanEnd, "再検査と反映の後に詳細解析を開始する。");
                    Assert.AreEqual(PackageInstallProgressKind.FinalizeInstall, progress.Updates[^1].Kind);
                    Assert.IsLessThan(progress.Updates.Count - 1, analyzeEnd);
                    ChartFile installed = library.BmsCharts.Single(chart => chart.Path == installedPath);
                    Assert.AreEqual(1, ChartInfoCount(scope, songDb, installed.Sha256));
                }
            }
            finally { library.RequestShutdown("existing-maintenance-new-folder"); }
        });
    }

    /// <summary>評価の開始と全件処理を実際の譜面単位で通知し、その直後の保存では分母を引き継がないことを確認します。</summary>
    private static int AssertCompletedChartStage(
        List<PackageInstallProgressUpdate> updates, PackageInstallProgressKind kind, string[] targetPaths)
    {
        PackageInstallProgressUpdate[] stage = [.. updates.Where(update => update.Kind == kind)];
        Assert.IsTrue(stage.Length >= 2, "評価の開始と処理済みを通知する。");
        Assert.AreEqual(0, stage[0].Index);
        Assert.AreEqual(targetPaths.Length, stage[^1].Index);
        Assert.IsTrue(stage.All(update => update.Total == targetPaths.Length && targetPaths.Contains(update.Path)),
            "工程の分母と表示対象を実際に処理する譜面に限る。");
        Assert.IsTrue(stage.Zip(stage.Skip(1), (first, second) => first.Index < second.Index).All(increases => increases),
            "並列処理でも処理済み件数は逆戻りしない。");
        int stageEnd = updates.FindLastIndex(update => update.Kind == kind);
        Assert.IsLessThan(updates.Count - 1, stageEnd);
        Assert.AreEqual(new PackageInstallProgressUpdate(PackageInstallProgressKind.Apply, string.Empty, 0, 0),
            updates[stageEnd + 1], "評価完了後は保存中の不定表示へ切り替える。");
        return stageEnd;
    }

    /// <summary>
    /// 追加した譜面と導入先の既存譜面が混在しても、保守の保存は一回で、既存譜面は文字コード・修正済み状態・無視指定・タイトルを保ったまま健康度だけが更新される。
    /// 既存譜面の保存が失敗した場合は必須反映失敗になり、追加した譜面の保守行も保存されず、表示パッケージも公開しない。読めない既存譜面の案内は届く。
    /// </summary>
    /// <remarks>
    /// 同じハッシュの既存譜面が導入先にあり、入力は新しい譜面と共通の音源を持つ。既存譜面の保守行の書込みだけをトリガーで拒否する。
    /// 失敗なしの行では、同じ入力で既存譜面の保存済みの値が導入後の値と一致する（健康度が変わらない）対照を別の所有領域で実行し、
    /// 通常一覧の更新通知の回数と所持集合の版の増分が対照と同じ（既存譜面の変化で公開が増えない）ことを確認する。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EstimatedInstall_MixedPackage_SavesOnceAndFailureIsRequiredFailure(bool rejectExistingWrite)
    {
        (int Notifications, int RevisionDelta) changed = RunMixedPackageInstall(rejectExistingWrite, existingHealthChanges: true);
        if (rejectExistingWrite) { return; }
        (int Notifications, int RevisionDelta) control = RunMixedPackageInstall(rejectExistingWrite: false, existingHealthChanges: false);
        Assert.IsTrue(changed.Notifications > 0, "導入の公開を観測した。");
        Assert.AreEqual(control.Notifications, changed.Notifications, "既存譜面の変化があっても、通常一覧の更新通知は健康度が変わらない対照と同じ回数。");
        Assert.AreEqual(control.RevisionDelta, changed.RevisionDelta, "既存譜面の変化があっても、所持集合の版の増分は対照と同じ。");
    }

    /// <summary>混在パッケージの推定先導入を一つの所有領域で実行して表明し、通知回数と所持集合の版の増分を返します。</summary>
    /// <param name="existingHealthChanges">false なら既存譜面の保存済みの値を導入後の実配置と一致させ、既存譜面の保守行が変わらない対照にします。</param>
    private static (int Notifications, int RevisionDelta) RunMixedPackageInstall(bool rejectExistingWrite, bool existingHealthChanges)
    {
        const string marker = "forced existing write failure";
        (int, int) observed = default;
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), dest = Path.Combine(lib, "D");
            string o = CreateBmsFile(dest, "o.bms", ToneReference);
            string gone = CreateBmsFile(dest, "gone.bms", ToneReference + "\n#COMMENT gone");
            ChartFile[] owned = [Owned(o, 0, encodingFixed: true, ignored: true), Owned(gone, 1)];
            File.Delete(gone);
            string source = Path.Combine(root, "Pending");
            File.Copy(o, CreateBmsFile(source, "o.bms", ToneReference), true);
            CreateBmsFile(source, "n.bms", ToneReference + "\n#COMMENT n");
            File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
            ChartPackage package = Package(source, dest, "o.bms", "n.bms");
            Seed(scope, songDb, owned, package);
            if (!existingHealthChanges)
            {
                // 導入後と同じ配置で既存譜面を一度リソーススキャンし、保存済みの保守行を導入後の評価結果と一致させてから配置を戻す。
                string tone = Path.Combine(dest, "tone.wav");
                File.WriteAllBytes(tone, [1]);
                TestBmsLibrary warm = CreateLibrary(scope, songDb, lib, null, owned, []);
                try { warm.RescanResourceHealthCharts([.. warm.BmsCharts.Where(chart => chart.Path == o)]); }
                finally { warm.RequestShutdown("existing-maintenance-mixed-warm"); }
                File.Delete(tone);
                owned = [ReadStored(scope, songDb, o), owned[1]];
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, o)!.wav_files_existing, "対照の保存済みの値は導入後の実配置と一致する。");
            }
            CreateAudit(scope, songDb);
            if (rejectExistingWrite)
            {
                using LR2SongDBExtended db = scope.OpenSongWrite(songDb);
                string escaped = o.Replace("'", "''");
                db.Execute($"CREATE TRIGGER reject_o BEFORE UPDATE ON maintenance WHEN NEW.path = '{escaped}' BEGIN SELECT RAISE(ABORT, '{marker}'); END;");
                db.Execute($"CREATE TRIGGER reject_o_ins BEFORE INSERT ON maintenance WHEN NEW.path = '{escaped}' BEGIN SELECT RAISE(ABORT, '{marker}'); END;");
            }
            var dialogs = new FileDbReportRecordingDialogs();
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, [package], dialogs: dialogs, indexRoots: [lib]);
            try
            {
                var notices = new LibraryOperationNotices();
                int revision = library.CatalogRevision;
                PendingInstallBatchResult result;
                using (var probe = new NotificationProbe(library))
                {
                    result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], notices);
                    Assert.IsNull(probe.Failure, probe.Failure?.ToString());
                    observed = (probe.Count, library.CatalogRevision - revision);
                }
                LibraryMutationSessionReceipt receipt = result.SessionReceipt;
                Assert.IsTrue(receipt.DurableCommit);
                Assert.AreEqual(rejectExistingWrite, receipt.HasDurableFinalizationFailure);
                string added = Path.Combine(dest, "n.bms");
                Assert.IsTrue(notices.Snapshot().Any(message => message.MessageBoxText.Contains(gone, StringComparison.Ordinal)), "読めない既存譜面の案内は届く。");
                Assert.AreEqual(0, dialogs.ModelMessages, "案内は操作の収集先へ渡し、モデルの窓口へ即時に表示しない。");
                Assert.IsTrue(File.Exists(added), "物理配置は保つ。");
                Assert.IsNotNull(ReadSongTitle(scope, songDb, added), "確定済みの song は保つ。");
                if (rejectExistingWrite)
                {
                    AssertFailureCause(receipt.FinalizationFailure ?? receipt.PrimaryFailure, marker);
                    Assert.AreEqual(0, ReadMaintenance(scope, songDb, o)!.wav_files_existing, "既存譜面の古い保守行は変えない。");
                    Assert.AreEqual(0, library.BmsCharts.Single(chart => chart.Path == o).WAVHealth, "既存譜面の現在値は変えない。");
                    Assert.IsNull(ReadMaintenance(scope, songDb, added), "一回の保存なので追加した譜面の保守行も保存されない。");
                    Assert.AreEqual(0, library.ChartPackagesInstalled.Count, "完全成功の表示を公開しない。");
                    using LR2SongDBExtended committed = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
                    Assert.AreEqual(0, committed.Table<LR2SongDBExtended.install>().Count(), "確定済みの導入行の反映（保留行の削除）は保つ。");
                    return;
                }
                Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
                LR2SongDBExtended.maintenance existing = ReadMaintenance(scope, songDb, o)!;
                Assert.AreEqual(1, existing.wav_files_existing);
                Assert.AreEqual("utf-8", existing.encoding, "判定済みの文字コードは変えない。");
                Assert.IsTrue(existing.is_encoding_fixed);
                Assert.AreEqual(true, existing.is_files_warning_ignored, "再評価は無視指定を外さない。");
                LR2SongDBExtended.maintenance? addedRow = ReadMaintenance(scope, songDb, added);
                Assert.IsNotNull(addedRow);
                Assert.IsFalse(string.IsNullOrWhiteSpace(addedRow.encoding), "追加した譜面は新規解析で文字コードを判定する。");
                Assert.AreEqual(existingHealthChanges ? 1 : 0, AuditCount(scope, songDb, "maintenance", o), "既存譜面は変化した場合だけ一回保存する。");
                Assert.AreEqual(0, AuditCount(scope, songDb, "song", o));
                Assert.AreEqual(owned[0].Title, ReadSongTitle(scope, songDb, o), "既存譜面のタイトルは変えない。");
                ChartFile current = library.BmsCharts.Single(chart => chart.Path == o);
                Assert.AreEqual(owned[0].RawTitle, current.RawTitle);
                Assert.AreEqual(owned[0].EncodingName, current.EncodingName);
                Assert.AreEqual(100, current.WAVHealth);
                Assert.AreEqual(0, ChartInfoCount(scope, songDb, owned[0].Sha256), "既存譜面の詳細情報は作らない。");
                Assert.AreEqual(1, ChartInfoCount(scope, songDb, library.BmsCharts.Single(chart => chart.Path == added).Sha256), "詳細情報は追加した譜面だけに作る。");
            }
            finally { library.RequestShutdown("existing-maintenance-mixed"); }
        });
        return observed;
    }

    /// <summary>
    /// 既所持資源の上書きでも導入先の既存譜面を再評価し、健康度が変わらない場合は保守行・song を書かず所持集合の版を増やさない。
    /// 既存譜面の読込み失敗は必須反映失敗にせず案内へ集め、保守の保存失敗は必須反映失敗として成功件数を公開しない。
    /// 上書きで保守を行わない・同値でも保存する・失敗を無視する誤りを検出する。
    /// </summary>
    /// <remarks>
    /// mode: changed は健康度が変わる、unchanged は参照されない資源だけ、readFailure は一件が読めない、writeFailure は保存を拒否する。
    /// 健全性索引は事前に構築し、同値では取得結果が同じ（差分反映をしない）ことを確認する。通知の時点の状態は通知の購読の中で記録する。
    /// 二つの導入先への一回の上書きは <see cref="OverwriteInstalledOnlyResources_TwoDestinations_PublishesOnce"/> が分担する。
    /// </remarks>
    [TestMethod]
    [DataRow("changed")]
    [DataRow("unchanged")]
    [DataRow("readFailure")]
    [DataRow("writeFailure")]
    public void OverwriteInstalledOnlyResources_ReevaluatesExistingCharts(string mode)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string dest = Path.Combine(root, "Song");
            string d = CreateBmsFile(dest, "d.bms", ToneReference);
            string c = CreateBmsFile(Path.Combine(dest, "sub"), "c.bms", ToneReference + "\n#COMMENT c");
            string source = Path.Combine(root, "Pack");
            File.Copy(d, CreateBmsFile(source, "d.bms", ToneReference), true);
            File.Copy(c, CreateBmsFile(Path.Combine(source, "sub"), "c.bms", ToneReference), true);
            bool changed = mode != "unchanged";
            if (changed)
            {
                File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
                File.WriteAllBytes(Path.Combine(source, "sub", "tone.wav"), [1]);
            }
            else
            {
                File.WriteAllBytes(Path.Combine(dest, "tone.wav"), [1]);
                File.WriteAllBytes(Path.Combine(dest, "sub", "tone.wav"), [1]);
                File.WriteAllBytes(Path.Combine(source, "extra.wav"), [1]);
            }
            string? gone = null;
            if (mode == "readFailure") { gone = CreateBmsFile(dest, "gone.bms", ToneReference + "\n#COMMENT gone"); }
            List<ChartFile> owned = [Owned(d, changed ? 0 : 1), Owned(c, changed ? 0 : 1)];
            if (gone != null) { owned.Add(Owned(gone, 1)); File.Delete(gone); }
            ChartPackage package = Package(source, null, "d.bms", "sub/c.bms");
            Seed(scope, songDb, owned, package);
            if (!changed)
            {
                // 保守行を実配置と一致させる。
                TestBmsLibrary warm = CreateLibrary(scope, songDb, root, null, owned, [package]);
                try { warm.RescanResourceHealthCharts(warm.BmsCharts.ToList()); } finally { warm.RequestShutdown("existing-maintenance-warm"); }
                owned = [.. owned.Select(chart => ReadStored(scope, songDb, chart.Path))];
            }
            CreateAudit(scope, songDb);
            if (mode == "writeFailure")
            {
                using LR2SongDBExtended db = scope.OpenSongWrite(songDb);
                db.Execute($"CREATE TRIGGER reject_d BEFORE UPDATE ON maintenance WHEN NEW.path = '{d.Replace("'", "''")}' BEGIN SELECT RAISE(ABORT, 'forced existing write failure'); END;");
                db.Execute($"CREATE TRIGGER reject_d_ins BEFORE INSERT ON maintenance WHEN NEW.path = '{d.Replace("'", "''")}' BEGIN SELECT RAISE(ABORT, 'forced existing write failure'); END;");
            }
            TestBmsLibrary library = CreateLibrary(scope, songDb, root, null, owned, [package]);
            library.ChartPackagesInstalled = CreatePackageCollection([ChartPackage.FromChartEntries([PackageChartEntry.FromChart(library.BmsCharts.First(chart => chart.Path == d))])]);
            try
            {
                OwnedChartCollectionTestSupport.EnsureCurrentResourceHealthIndex(library);
                ResourceHealthIndexSnapshot beforeIndex = library.TryGetCurrentResourceHealthIndexSnapshotForView();
                Assert.AreNotSame(ResourceHealthIndexSnapshot.Empty, beforeIndex);
                int revision = library.CatalogRevision;
                int handled = library.NormalLibraryRefreshNotificationVersion;
                var notices = new LibraryOperationNotices();
                PendingInstalledOnlyResourceOverwriteResult result;
                bool released;
                int notifications;
                using (var probe = new NotificationProbe(library))
                {
                    result = library.OverwritePendingInstalledOnlyPackagesResources([package], notices);
                    Assert.IsNull(probe.Failure, probe.Failure?.ToString());
                    released = probe.ReleasedAtEveryNotification;
                    notifications = probe.Count;
                }

                Assert.IsTrue(result.HasDurableCommit);
                if (mode == "writeFailure")
                {
                    Assert.IsTrue(result.HasDurableFinalizationFailure);
                    AssertFailureCause(result.SessionReceipt.FinalizationFailure ?? result.SessionReceipt.PrimaryFailure, "forced existing write failure");
                    Assert.AreEqual(0, result.SucceededInstall);
                    Assert.AreEqual(1, library.ChartPackagesInstalled.Count, "表示パッケージを公開しない。");
                    Assert.AreEqual(0, ReadMaintenance(scope, songDb, d)!.wav_files_existing);
                    return;
                }
                Assert.IsFalse(result.HasDurableFinalizationFailure);
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(1, result.SucceededInstall);
                NormalLibraryRefreshNotificationBatch batch = library.GetNormalLibraryRefreshNotificationsAfter(handled);
                if (mode == "unchanged")
                {
                    Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance"), "同値は保守行を書かない。");
                    Assert.AreEqual(0, AuditCount(scope, songDb, "song"));
                    Assert.AreEqual(revision, library.CatalogRevision, "同値は所持集合の版を増やさない。");
                    Assert.AreSame(beforeIndex, library.TryGetCurrentResourceHealthIndexSnapshotForView(), "同値は健全性索引を変えない。");
                    Assert.IsFalse(batch.HasEffect(LibraryChartRefreshEffects.WarningPresentationChanged), "同値は警告の効果を出さない。");
                    Assert.IsFalse(batch.HasEffect(LibraryChartRefreshEffects.MaintenancePresentationChanged), "同値は保守の効果を出さない。");
                    Assert.IsFalse(batch.HasEffect(LibraryChartRefreshEffects.SourceChanged), "同値は Source の効果を出さない。");
                    return;
                }
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, d)!.wav_files_existing);
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, c)!.wav_files_existing);
                Assert.AreEqual(100, library.BmsCharts.Single(chart => chart.Path == d).WAVHealth);
                Assert.AreEqual(100, library.BmsCharts.Single(chart => chart.Path == c).WAVHealth);
                Assert.AreEqual(1, AuditCount(scope, songDb, "maintenance", d));
                Assert.AreEqual(revision + 1, library.CatalogRevision, "変化があっても所持集合の版の増分は一回。");
                Assert.IsTrue(notifications > 0, "保守の結果を通知する。");
                Assert.IsTrue(released, "通知の時点で変更の受付を解放済み。");
                Assert.IsTrue(batch.HasEffect(LibraryChartRefreshEffects.WarningPresentationChanged));
                Assert.IsTrue(batch.HasEffect(LibraryChartRefreshEffects.MaintenancePresentationChanged));
                Assert.IsFalse(batch.HasEffect(LibraryChartRefreshEffects.SourceChanged), "資源のみの上書きで Source の効果を出さない。");
                if (gone != null)
                {
                    Assert.IsTrue(notices.Snapshot().Any(message => message.MessageBoxText.Contains(gone, StringComparison.Ordinal)));
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, gone)!.wav_files_existing, "読めない既存譜面の保守行は変えない。");
                    Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance", gone));
                    Assert.AreEqual(100, library.BmsCharts.Single(chart => chart.Path == gone).WAVHealth, "読めない既存譜面の現在値は変えない。");
                }
                ChartPackage display = library.ChartPackagesInstalled.Single(value => value.ChartEntries.Count > 1 || value.path == dest);
                CollectionAssert.AreEquivalent(new[] { d, c }, display.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
                Assert.IsTrue(display.ChartEntries.All(entry => entry.Chart.WAVHealth == 100), "表示は保守後の現在値から作る。");
            }
            finally { library.RequestShutdown("existing-maintenance-overwrite"); }
        });
    }

    /// <summary>
    /// 同じ導入先へ資源を置くパッケージ2件と、導入先が重なる（D と D/sub）状況で、同じ既存譜面が複数の範囲に入っても、
    /// 全パッケージの物理処理の後に一度だけ評価・保存し、保存値は最終配置に一致する。読めない所持譜面の案内は1件分（個別の書式）で、
    /// 保留の譜面は評価も保存もせず保留の行を変えない。パッケージごとの評価で中間値を保存する誤りと、重なる範囲ごとの評価・案内の重複を検出する。
    /// </summary>
    /// <remarks>d.bms は1件目の資源（D/tone.wav）と2件目の資源（D/sub/two.wav）の両方を参照するので、中間値は最終値と異なる。</remarks>
    [TestMethod]
    public void EstimatedInstall_TwoPackagesIntoOverlappingDirectories_EvaluatesSharedExistingChartsOnce()
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), parent = Path.Combine(lib, "P"), dest = Path.Combine(parent, "D"), sub = Path.Combine(dest, "sub");
            string p = CreateBmsFile(parent, "p.bms", "#TITLE p\n#BPM 120\n#WAV01 D/tone.wav\n#00111:01");
            string d = CreateBmsFile(dest, "d.bms", "#TITLE d\n#BPM 120\n#WAV01 tone.wav\n#WAV02 sub/two.wav\n#00111:01\n#00112:02");
            string s = CreateBmsFile(sub, "s.bms", "#TITLE s\n#BPM 120\n#WAV01 two.wav\n#00111:01");
            string gone = CreateBmsFile(sub, "gone.bms", ToneReference + "\n#COMMENT gone");
            ChartFile[] owned = [Owned(p, 0), Owned(d, 0, defined: 2), Owned(s, 0), Owned(gone, 1)];
            File.Delete(gone);
            string pendingChart = CreateBmsFile(Path.Combine(dest, "pending"), "pending.bms", ToneReference + "\n#COMMENT pending");
            ChartPackage pending = Package(Path.Combine(dest, "pending"), null, "pending.bms");
            string source1 = Path.Combine(root, "Pending1"), source2 = Path.Combine(root, "Pending2");
            CreateBmsFile(source1, "n1.bms", ToneReference + "\n#COMMENT n1");
            File.WriteAllBytes(Path.Combine(source1, "tone.wav"), [1]);
            CreateBmsFile(source2, "n2.bms", ToneReference + "\n#COMMENT n2");
            File.WriteAllBytes(Path.Combine(source2, "two.wav"), [2]);
            ChartPackage package1 = Package(source1, dest, "n1.bms");
            ChartPackage package2 = Package(source2, sub, "n2.bms");
            Seed(scope, songDb, owned, package1, package2, pending);
            CreateAudit(scope, songDb);
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, [package1, package2, pending], indexRoots: [parent]);
            try
            {
                var notices = new LibraryOperationNotices();
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package1, package2], notices);

                Assert.IsTrue(result.SessionReceipt.DurableCommit, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                LR2SongDBExtended.maintenance dRow = ReadMaintenance(scope, songDb, d)!;
                Assert.AreEqual(2, dRow.wav_files_defined);
                Assert.AreEqual(2, dRow.wav_files_existing, "保存値は全パッケージ後の最終配置に一致する。");
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, s)!.wav_files_existing);
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, p)!.wav_files_existing);
                foreach (string path in new[] { d, s, p })
                {
                    Assert.AreEqual(1, AuditCount(scope, songDb, "maintenance", path), path + " は一度だけ保存する。");
                }
                BMSLibrary.OperationDialogMessage[] failureNotices = [.. notices.Snapshot().Where(message => message.MessageBoxText.Contains(gone, StringComparison.Ordinal))];
                Assert.AreEqual(1, failureNotices.Length, "重なる範囲でも読めない譜面の案内は1件分。");
                StringAssert.StartsWith(failureNotices[0].MessageBoxText, Resources.Error_BmsLoadFailedSkip.Split("{0}", StringSplitOptions.None)[0]);
                Assert.IsNull(ReadMaintenance(scope, songDb, pendingChart), "保留の譜面は評価・保存しない。");
                Assert.AreEqual(0, AuditCount(scope, songDb, "song", pendingChart));
                Assert.IsTrue(library.ChartPackagesPending.Contains(pending));
                using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
                Assert.AreEqual(1, db.Table<LR2SongDBExtended.install>().Count(), "保留の行は変えない。");
                Assert.AreEqual(pending.path, db.Table<LR2SongDBExtended.install>().Single().path);
            }
            finally { library.RequestShutdown("existing-maintenance-overlap"); }
        });
    }

    /// <summary>
    /// 一回の推定先導入で、音声・画像・動画を一件でも置いた導入先の配下と、その資源へ届く祖先の直下だけを再評価し、
    /// 譜面とTXTだけを置いた導入先の配下・祖先直下・別の子階層は評価しない。資源を置かない導入先でも走査と索引の更新は行い、追加した譜面を最終配置で評価する。
    /// 操作全体での一括判定、同じ導入先での先勝ち・後勝ち、資源を置いた子階層を参照する親の漏れ、走査ごと省く誤りを検出する。
    /// </summary>
    /// <remarks>
    /// 保守行を実配置より少ない存在数で保存し、直りと残りで評価の有無を観測する。P と P2 は資源索引にあり、Lib はない。
    /// P2/F の音源は索引の構築後に外から置き、追加した譜面の充足で走査の実行を観測する。
    /// </remarks>
    [TestMethod]
    public void EstimatedInstall_MixedDestinations_ReevaluatesOnlyChartsReachableFromPlacedResources()
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), parent = Path.Combine(lib, "P"), dest = Path.Combine(parent, "D"), sub = Path.Combine(dest, "sub"), other = Path.Combine(dest, "other");
            string parent2 = Path.Combine(lib, "P2"), textOnly = Path.Combine(parent2, "F"), image = Path.Combine(lib, "I"), movie = Path.Combine(lib, "V");
            string p = CreateBmsFile(parent, "p.bms", "#TITLE p\n#BPM 120\n#WAV01 D/sub/two.wav\n#00111:01");
            string d = CreateBmsFile(dest, "d.bms", "#TITLE d\n#BPM 120\n#WAV01 sub/two.wav\n#00111:01");
            string s = CreateBmsFile(sub, "s.bms", "#TITLE s\n#BPM 120\n#WAV01 two.wav\n#00111:01");
            string o = CreateBmsFile(other, "o.bms", ToneReference + "\n#COMMENT o");
            string q = CreateBmsFile(parent2, "q.bms", "#TITLE q\n#BPM 120\n#WAV01 F/tone.wav\n#00111:01");
            string f = CreateBmsFile(textOnly, "f.bms", ToneReference + "\n#COMMENT f");
            string i = CreateBmsFile(image, "i.bms", ToneReference + "\n#COMMENT i");
            string v = CreateBmsFile(movie, "v.bms", ToneReference + "\n#COMMENT v");
            foreach (string directory in new[] { other, image, movie }) { File.WriteAllBytes(Path.Combine(directory, "tone.wav"), [1]); }
            string[] evaluated = [p, d, s, i, v], skipped = [o, q, f];
            ChartFile[] owned = [.. evaluated.Concat(skipped).Select(path => Owned(path, 0))];
            (string Destination, string? Resource)[] inputs =
            [
                (dest, null), (sub, null), (sub, "two.wav"), (sub, null), (textOnly, "readme.txt"), (image, "bg.PNG"), (movie, "movie.mp4")
            ];
            List<ChartPackage> packages = [];
            List<string> added = [];
            for (int index = 0; index < inputs.Length; index++)
            {
                string source = Path.Combine(root, "Pending" + index), name = $"n{index}.bms";
                CreateBmsFile(source, name, ToneReference + "\n#COMMENT n" + index);
                if (inputs[index].Resource is { } resource) { File.WriteAllBytes(Path.Combine(source, resource), [1]); }
                packages.Add(Package(source, inputs[index].Destination, name));
                added.Add(Path.Combine(inputs[index].Destination, name));
            }
            Seed(scope, songDb, owned, [.. packages]);
            CreateAudit(scope, songDb);
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, packages, indexRoots: [parent, parent2]);
            File.WriteAllBytes(Path.Combine(textOnly, "tone.wav"), [1]);
            try
            {
                Assert.IsTrue(owned.All(chart => ReadMaintenance(scope, songDb, chart.Path)!.wav_files_existing == 0), "全ての既存譜面の保守行は古い。");
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([.. packages], new LibraryOperationNotices());

                Assert.IsTrue(result.SessionReceipt.DurableCommit, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                foreach (string path in evaluated)
                {
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, path)!.wav_files_existing, path + " は再評価する。");
                    Assert.AreEqual(1, AuditCount(scope, songDb, "maintenance", path), path + " の保存は一回。");
                }
                foreach (string path in skipped)
                {
                    Assert.AreEqual(0, ReadMaintenance(scope, songDb, path)!.wav_files_existing, path + " は再評価しない。");
                    Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance", path), path + " は保存しない。");
                }
                foreach (string path in added) { Assert.IsNotNull(ReadMaintenance(scope, songDb, path), path + " は新規解析で保存する。"); }
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, added[4])!.wav_files_existing, "資源を置かない導入先でも走査し、追加譜面を最終配置で評価する。");
            }
            finally { library.RequestShutdown("existing-maintenance-placed-resources"); }
        });
    }

    /// <summary>
    /// 単独ファイルの強制導入と、スマート上書きで資源が配置計画から落ちた既所持資源の上書きでも、資源を置かなければ既存譜面を再評価しない。
    /// 追加した譜面の保存、確定、「新規」表示は行う。入口ごとの既定値への取り違えと、入力側の資源の有無で判定する誤りを検出する。
    /// </summary>
    /// <remarks>上書きの行では、最後に手動の再スキャンで値が直ることを確認し、保守行が古かったことの対照とする。</remarks>
    [TestMethod]
    [DataRow("forceSingleFile")]
    [DataRow("overwriteDropped")]
    public void Install_WithoutPlacedResources_DoesNotReevaluateExistingCharts(string entry)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            bool overwrite = entry == "overwriteDropped";
            string lib = Path.Combine(root, "Lib"), source = Path.Combine(root, "Pending");
            string existing = CreateBmsFile(lib, "existing.bms", ToneReference), tone = Path.Combine(lib, "tone.wav");
            File.WriteAllBytes(tone, [1]);
            ChartPackage package;
            if (overwrite)
            {
                File.Copy(existing, CreateBmsFile(source, "existing.bms", ToneReference), true);
                File.Copy(tone, Path.Combine(source, "tone.wav"));
                File.SetLastWriteTimeUtc(Path.Combine(source, "tone.wav"), File.GetLastWriteTimeUtc(tone));
                package = Package(source, null, "existing.bms");
            }
            else
            {
                CreateBmsFile(source, "New.bms", "#TITLE New\n#BPM 120\n#WAV01 tone.wav\n#00111:01");
                package = Package(source, null, "New.bms");
                package.path = Path.Combine(source, "New.bms");
            }
            ChartFile[] owned = [Owned(existing, 0)];
            Seed(scope, songDb, owned, package);
            CreateAudit(scope, songDb);
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, [package], smartOverwrite: overwrite, indexRoots: [lib]);
            try
            {
                var notices = new LibraryOperationNotices();
                LibraryMutationSessionReceipt? receipt;
                if (overwrite)
                {
                    PendingInstalledOnlyResourceOverwriteResult result = library.OverwritePendingInstalledOnlyPackagesResources([package], notices);
                    Assert.AreEqual(1, result.SucceededInstall);
                    receipt = result.SessionReceipt;
                }
                else
                {
                    receipt = library.ForceInstallPendingPackagesWithReceipt([package], approveNormalInstallOverride: true, approvedNormalInstallOverridePackages: null, notices);
                }

                Assert.IsNotNull(receipt);
                Assert.IsTrue(receipt.DurableCommit, receipt.PrimaryFailure?.ToString());
                Assert.IsFalse(receipt.HasRequiredFailure, receipt.PrimaryFailure?.ToString());
                Assert.IsFalse(library.ChartPackagesPending.Contains(package), "導入に成功して保留を解除する。");
                Assert.AreEqual(0, ReadMaintenance(scope, songDb, existing)!.wav_files_existing, "資源を置いていないので再評価しない。");
                Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance", existing));
                ChartFile current = library.BmsCharts.Single(chart => chart.Path == existing);
                if (overwrite)
                {
                    PackageChartEntry shown = library.ChartPackagesInstalled.Single().ChartEntries.Single();
                    Assert.AreSame(current.Token, shown.Chart.Token, "「新規」は所持の現在値を表示する。");
                    library.RescanResourceHealthCharts([current]);
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, existing)!.wav_files_existing, "手動の再スキャンで直る。");
                    return;
                }
                string added = library.BmsCharts.Single(chart => chart.Path != existing).Path;
                Assert.IsNotNull(ReadMaintenance(scope, songDb, added), "追加した譜面は新規解析で保存する。");
            }
            finally { library.RequestShutdown("existing-maintenance-no-resource"); }
        });
    }

    /// <summary>
    /// 既所持資源の上書きで、二つの導入先へ二つのパッケージを一回で上書きしても、両方の既存譜面の保守行は一回ずつ保存し、
    /// 所持集合の版の増分は1で、更新通知は警告・保守の効果を含み Source の効果を含まない。
    /// 導入先ごとの保存・公開を行う誤りと、資源だけの上書きを譜面の追加として通知する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void OverwriteInstalledOnlyResources_TwoDestinations_PublishesOnce()
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string dest1 = Path.Combine(root, "Song1"), dest2 = Path.Combine(root, "Song2");
            string d1 = CreateBmsFile(dest1, "d1.bms", ToneReference + "\n#COMMENT d1");
            string d2 = CreateBmsFile(dest2, "d2.bms", ToneReference + "\n#COMMENT d2");
            string source1 = Path.Combine(root, "Pack1"), source2 = Path.Combine(root, "Pack2");
            File.Copy(d1, CreateBmsFile(source1, "d1.bms", ToneReference), true);
            File.Copy(d2, CreateBmsFile(source2, "d2.bms", ToneReference), true);
            File.WriteAllBytes(Path.Combine(source1, "tone.wav"), [1]);
            File.WriteAllBytes(Path.Combine(source2, "tone.wav"), [2]);
            ChartFile[] owned = [Owned(d1, 0), Owned(d2, 0)];
            ChartPackage package1 = Package(source1, null, "d1.bms"), package2 = Package(source2, null, "d2.bms");
            Seed(scope, songDb, owned, package1, package2);
            CreateAudit(scope, songDb);
            TestBmsLibrary library = CreateLibrary(scope, songDb, root, null, owned, [package1, package2]);
            try
            {
                int revision = library.CatalogRevision;
                int handled = library.NormalLibraryRefreshNotificationVersion;
                PendingInstalledOnlyResourceOverwriteResult result = library.OverwritePendingInstalledOnlyPackagesResources([package1, package2], new LibraryOperationNotices());

                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsFalse(result.HasDurableFinalizationFailure);
                Assert.AreEqual(2, result.SucceededInstall);
                foreach (string path in new[] { d1, d2 })
                {
                    Assert.AreEqual(1, ReadMaintenance(scope, songDb, path)!.wav_files_existing, path);
                    Assert.AreEqual(1, AuditCount(scope, songDb, "maintenance", path), path + " の保存は一回。");
                }
                Assert.AreEqual(revision + 1, library.CatalogRevision, "二つの導入先でも所持集合の版の増分は1。");
                NormalLibraryRefreshNotificationBatch batch = library.GetNormalLibraryRefreshNotificationsAfter(handled);
                Assert.IsTrue(batch.HasEffect(LibraryChartRefreshEffects.WarningPresentationChanged));
                Assert.IsTrue(batch.HasEffect(LibraryChartRefreshEffects.MaintenancePresentationChanged));
                Assert.IsFalse(batch.HasEffect(LibraryChartRefreshEffects.SourceChanged), "資源のみの上書きで Source の効果を出さない。");
            }
            finally { library.RequestShutdown("existing-maintenance-overwrite-two"); }
        });
    }

    /// <summary>
    /// 既所持資源の上書きでも、「新規」は入力の相対ディレクトリを導入先へ写した直下の所持譜面（子階層と別名の同じハッシュを含み、無関係な所持譜面を含まない）を
    /// 一件ずつ表示し、入力元の削除設定の有無で同じになる。表示の値は保守後の保存値で、通常一覧と一致する。
    /// </summary>
    /// <remarks>
    /// 上書きは入力の各ハッシュが一つのディレクトリにだけ所持されている必要があり、導入先は所持譜面の共通根になるため、
    /// 別ディレクトリの同じハッシュと解決結果0件の導入は到達できない。この二つは
    /// <see cref="EstimatedResourceOnlyInstall_DisplaysMappedDirectoryChartsFromCurrentValues"/> が分担する。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OverwriteInstalledOnlyResources_DisplaysMappedDirectoryChartsFromCurrentValues(bool deleteSource)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string dest = Path.Combine(root, "Song");
            string a = CreateBmsFile(dest, "a.bms", ToneReference + "\n#COMMENT a");
            string alias = CreateBmsFile(dest, "a_alias.bms", ToneReference + "\n#COMMENT a");
            string c = CreateBmsFile(Path.Combine(dest, "sub"), "c.bms", "#TITLE c\n#BPM 120\n#WAV01 missing.wav\n#00111:01");
            string y = CreateBmsFile(dest, "y.bms", ToneReference + "\n#COMMENT x");
            string u = CreateBmsFile(dest, "u.bms", ToneReference + "\n#COMMENT u");
            ChartFile[] owned = [Owned(a, 0), Owned(alias, 0), Owned(c, 0), Owned(y, 0), Owned(u, 0)];
            string source = Path.Combine(root, "Pack");
            CreateBmsFile(source, "a.bms", ToneReference + "\n#COMMENT a");
            CreateBmsFile(source, "a_dup.bms", ToneReference + "\n#COMMENT a");
            CreateBmsFile(Path.Combine(source, "sub"), "c.bms", "#TITLE c\n#BPM 120\n#WAV01 missing.wav\n#00111:01");
            CreateBmsFile(source, "x.bms", ToneReference + "\n#COMMENT x");
            File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
            ChartPackage package = Package(source, null, "a.bms", "a_dup.bms", "sub/c.bms", "x.bms");
            Seed(scope, songDb, owned, package);
            TestBmsLibrary library = CreateLibrary(scope, songDb, root, null, owned, [package], deleteSource);
            try
            {
                PendingInstalledOnlyResourceOverwriteResult result = library.OverwritePendingInstalledOnlyPackagesResources([package], new LibraryOperationNotices());

                Assert.IsTrue(result.HasDurableCommit);
                Assert.IsFalse(result.HasDurableFinalizationFailure);
                Assert.AreEqual(1, result.SucceededInstall);
                ChartPackage display = library.ChartPackagesInstalled.Single();
                CollectionAssert.AreEquivalent(new[] { a, alias, c, y }, display.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
                Assert.AreEqual(4, display.ChartEntries.Count, "入力側の重複は同じ所持譜面の一件にまとめる。");
                foreach (PackageChartEntry entry in display.ChartEntries)
                {
                    ChartFile current = library.BmsCharts.Single(chart => chart.Path == entry.Chart.Path);
                    Assert.AreSame(current.Token, entry.Chart.Token, "表示項目は所持の現役の項目。");
                    Assert.AreEqual(current.WAVHealth, entry.Chart.WAVHealth, entry.Chart.Path + " の健康度は所持現在値と一致する。");
                }
                Assert.AreEqual(100, display.ChartEntries.Single(entry => entry.Chart.Path == a).Chart.WAVHealth);
                Assert.AreEqual(0, display.ChartEntries.Single(entry => entry.Chart.Path == c).Chart.WAVHealth);
                AssertNewAndNormalRows(library, scope, songDb, display);
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, u)!.wav_files_existing, "導入先の配下の無関係な所持譜面は再評価するが、表示には含めない。");
            }
            finally { library.RequestShutdown("existing-maintenance-overwrite-display"); }
        });
    }

    private static ChartFile ReadStored(ApplicationDatabaseScope scope, string songDb, string path)
    {
        using LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly();
        return ChartFileProjection.WithMaintenance(ChartSongStorageMapping.FromBmsRow(db.Find<LR2SongDB.song>(path)),
            MaintenanceStorageMapping.ToCommon(db.Find<LR2SongDBExtended.maintenance>(path), MaintenanceInfoOrigin.DbHydrated));
    }

    /// <summary>
    /// 必須の祖先走査が不完全または例外で失敗したとき、導入後の保守を呼ばず（追加・既存とも保守行を書かない）、
    /// 必須反映失敗にして資源索引の世代を変えず、表示を公開しない。失敗しても保守を走らせる誤りを検出する。
    /// 任意の導入先走査が失敗した場合は、その導入先の既存譜面だけを対象から外し、追加した譜面は新規解析し、必須反映失敗にしない。
    /// </summary>
    /// <remarks>requiredWithoutResource は資源を置かない導入で required と同じ失敗にし、再評価の省略が走査まで省く誤りを検出する。
    /// mode: required は Entry がある祖先を含む走査要求を不完全にする、requiredThrow は同じ要求で例外にする、optional は祖先がない導入先の走査を失敗させる。</remarks>
    [TestMethod]
    [DataRow("required")]
    [DataRow("requiredThrow")]
    [DataRow("requiredWithoutResource")]
    [DataRow("optional")]
    public void EstimatedInstall_ScanFailure_FollowsRequiredAndOptionalScanContract(string mode)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), parent = Path.Combine(lib, "P"), dest = Path.Combine(parent, "D");
            bool optional = mode == "optional";
            if (optional) { dest = Path.Combine(Path.Combine(root, "Free"), "D"); }
            string d = CreateBmsFile(dest, "d.bms", ToneReference);
            string p = CreateBmsFile(parent, "p.bms", "#TITLE p\n#BPM 120\n#WAV01 D/tone.wav\n#00111:01");
            string source = Path.Combine(root, "Pending");
            CreateBmsFile(source, "n.bms", ToneReference + "\n#COMMENT n");
            if (mode != "requiredWithoutResource") { File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]); }
            ChartFile[] owned = [Owned(d, 0), Owned(p, 0)];
            ChartPackage package = Package(source, dest, "n.bms");
            Seed(scope, songDb, owned, package);
            CreateAudit(scope, songDb);
            var enumerator = new FailingEnumerator(optional ? dest : parent, mode == "requiredThrow");
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, enumerator, owned, [package], indexRoots: optional ? [root] : [parent]);
            try
            {
                LibraryResourceIndexOwner index = LibraryResourceIndexTestSupport.GetOwner(library);
                long generation = index.CaptureSnapshot().Generation;
                var notices = new LibraryOperationNotices();
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], notices);
                string added = Path.Combine(dest, "n.bms");

                Assert.IsTrue(result.SessionReceipt.DurableCommit);
                Assert.IsTrue(enumerator.Failures > 0, "注入した走査失敗に到達する。");
                if (optional)
                {
                    Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                    Assert.AreEqual(0, ReadMaintenance(scope, songDb, d)!.wav_files_existing, "任意走査の対象だった導入先の既存譜面は対象から外す。");
                    Assert.IsNotNull(ReadMaintenance(scope, songDb, added), "追加した譜面は新規解析する。");
                    return;
                }
                Assert.IsTrue(result.SessionReceipt.HasDurableFinalizationFailure);
                Assert.AreEqual(0, AuditCount(scope, songDb, "maintenance"), "保守の終端処理を呼ばない。");
                Assert.IsNull(ReadMaintenance(scope, songDb, added));
                Assert.AreEqual(0, ReadMaintenance(scope, songDb, d)!.wav_files_existing, "導入先の既存譜面の古い保守行が残る。");
                Assert.AreEqual(0, ReadMaintenance(scope, songDb, p)!.wav_files_existing, "祖先直下の既存譜面の古い保守行が残る。");
                Assert.AreEqual(generation, index.CaptureSnapshot().Generation);
                Assert.AreEqual(0, library.ChartPackagesInstalled.Count);
            }
            finally { library.RequestShutdown("existing-maintenance-scan-failure"); }
        });
    }

    /// <summary>「新規」と通常一覧の行が、表示項目の保守後の値（DBの保守行・所持現在値）と一致することを、本番の一覧管理主体で確認します。</summary>
    private static void AssertNewAndNormalRows(TestBmsLibrary library, ApplicationDatabaseScope scope, string songDb, ChartPackage display)
    {
        var table = new MainChartListViewModel();
        PlaylistWorkspaceViewModel workspace = RegularChartListOwnerTestSupport.CreateWorkspaceForOwner(table);
        using RegularChartListOwner owner = RegularChartListOwnerTestSupport.CreateOwner(table, workspace);
        ChartListRefreshRoute Route(MainViewUpdateMode mode) => new(ChartListRefreshRouteKind.ContinueMainLibrary, mode, mode, mode,
            isPlaylistTreeActive: false, includeBmsonRows: false);
        Assert.IsTrue(owner.ApplyMainLibraryViewAsync(Route(MainViewUpdateMode.NewlyInstalledFolderSelected), library, parameter: null,
            treeParameter: display, preserveSummary: false, System.Diagnostics.Stopwatch.StartNew()).GetAwaiter().GetResult().WasCommitted);
        LibraryChartRow[] newRows = [.. table.Rows.Cast<LibraryChartRow>()];
        Assert.AreEqual(display.ChartEntries.Count, newRows.Length);
        Assert.IsTrue(owner.ApplyMainLibraryView(Route(MainViewUpdateMode.FolderFilterSelected), library, parameter: null,
            treeParameter: null, preserveSummary: false, System.Diagnostics.Stopwatch.StartNew()).WasCommitted);
        var normalRows = table.Rows.Cast<LibraryChartRow>().ToDictionary(row => row.Chart.Path);
        foreach (LibraryChartRow row in newRows)
        {
            LR2SongDBExtended.maintenance stored = ReadMaintenance(scope, songDb, row.Chart.Path)!;
            int? expected = stored.wav_files_defined > 0 ? stored.wav_files_existing * 100 / stored.wav_files_defined : null;
            Assert.AreEqual(expected, row.WAVHealth, row.Chart.Path + " の充足値は保存された保守行から出る。");
            bool missing = row.WarningDigestText.Contains(Resources.WarningDigest_ResourceMissing, StringComparison.Ordinal);
            Assert.AreEqual(expected < 100, missing, row.Chart.Path + " のリソース不足の警告。");
            LibraryChartRow normal = normalRows[row.Chart.Path];
            Assert.AreEqual(normal.WAVHealth, row.WAVHealth);
            Assert.AreEqual(normal.WarningDigestText, row.WarningDigestText, "通常一覧と同じ警告の要約。");
        }
    }

    /// <summary>
    /// 資源のみ導入の「新規」は、入力の相対ディレクトリを導入先へ写した直下の所持譜面を主ハッシュで解決して表示し、子階層の対応譜面と別名の同じハッシュを含め、
    /// 別ディレクトリの同じハッシュと無関係な所持譜面を含めない。入力側の重複は一件にまとめ、解決結果が0件の導入は表示パッケージを加えない。
    /// 入力元の削除設定が変わっても結果は同じで、表示の健康度は保守後の値になる。導入先直下だけを見る・ファイル名から推測する・配下全体をハッシュで探す誤りを検出する。
    /// </summary>
    /// <remarks>元のファイル名と違う名前の所持譜面、同じ導入先の同ハッシュの別名、別ディレクトリの同ハッシュを同時に置く。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EstimatedResourceOnlyInstall_DisplaysMappedDirectoryChartsFromCurrentValues(bool deleteSource)
    {
        var scope = new ApplicationDatabaseScope();
        WithTemporarySongDb((songDb, root) =>
        {
            string lib = Path.Combine(root, "Lib"), dest = Path.Combine(lib, "D");
            string a = CreateBmsFile(dest, "a.bms", ToneReference + "\n#COMMENT a");
            string alias = CreateBmsFile(dest, "a_alias.bms", ToneReference + "\n#COMMENT a");
            string c = CreateBmsFile(Path.Combine(dest, "sub"), "c.bms", "#TITLE c\n#BPM 120\n#WAV01 missing.wav\n#00111:01");
            string y = CreateBmsFile(dest, "y.bms", ToneReference + "\n#COMMENT x");
            string u = CreateBmsFile(dest, "u.bms", ToneReference + "\n#COMMENT u");
            string a3 = CreateBmsFile(Path.Combine(dest, "other"), "a3.bms", ToneReference + "\n#COMMENT a");
            string a2 = CreateBmsFile(Path.Combine(lib, "E"), "a2.bms", ToneReference + "\n#COMMENT a");
            string z = CreateBmsFile(Path.Combine(lib, "E"), "z.bms", ToneReference + "\n#COMMENT z");
            ChartFile[] owned = [Owned(a, 0), Owned(alias, 0), Owned(c, 0), Owned(y, 0), Owned(u, 0), Owned(a3, 0), Owned(a2, 0), Owned(z, 0)];
            string source = Path.Combine(root, "Pack");
            string[] inputs = ["a.bms", "a_dup.bms", "sub/c.bms", "x.bms"];
            CreateBmsFile(source, "a.bms", ToneReference + "\n#COMMENT a");
            CreateBmsFile(source, "a_dup.bms", ToneReference + "\n#COMMENT a");
            CreateBmsFile(Path.Combine(source, "sub"), "c.bms", "#TITLE c\n#BPM 120\n#WAV01 missing.wav\n#00111:01");
            CreateBmsFile(source, "x.bms", ToneReference + "\n#COMMENT x");
            File.WriteAllBytes(Path.Combine(source, "tone.wav"), [1]);
            ChartPackage package = Package(source, dest, inputs);
            string zeroSource = Path.Combine(root, "ZeroPack");
            CreateBmsFile(zeroSource, "z.bms", ToneReference + "\n#COMMENT z");
            File.WriteAllBytes(Path.Combine(zeroSource, "zres.wav"), [1]);
            ChartPackage zeroPackage = Package(zeroSource, dest, "z.bms");
            Seed(scope, songDb, owned, package, zeroPackage);
            TestBmsLibrary library = CreateLibrary(scope, songDb, lib, null, owned, [package, zeroPackage], deleteSource, indexRoots: [lib]);
            try
            {
                var notices = new LibraryOperationNotices();
                PendingInstallBatchResult result = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package, zeroPackage], notices);

                Assert.IsTrue(result.SessionReceipt.DurableCommit, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.IsFalse(result.SessionReceipt.HasRequiredFailure, result.SessionReceipt.PrimaryFailure?.ToString());
                Assert.AreEqual(0, library.ChartPackagesPending.Count);
                // 解決結果が0件の資源のみ導入も、表示パッケージを加えないこと以外は通常の資源のみ導入と同じ結果になる。
                Assert.AreEqual(0, result.FailedPackages.Count);
                Assert.IsTrue(result.PendingPackagesToRemove.Contains(zeroPackage), "0件の導入も成功として保留から外す。");
                Assert.IsTrue(File.Exists(Path.Combine(dest, "zres.wav")), "0件の導入の資源も配置する。");
                Assert.AreEqual(0, notices.Snapshot().Count, "0件の導入でも案内を増やさない。");
                using (LR2SongDBExtended db = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), songDb).OpenSongDbReadOnly())
                {
                    Assert.AreEqual(0, db.Table<LR2SongDBExtended.install>().Count(), "0件の導入も保留の行を削除する。");
                }
                ChartPackage display = library.ChartPackagesInstalled.Single();
                CollectionAssert.AreEquivalent(new[] { a, alias, c, y }, display.ChartEntries.Select(entry => entry.Chart.Path).ToArray());
                Assert.AreEqual(4, display.ChartEntries.Count, "同じ所持譜面は一件にまとめる。");
                foreach (PackageChartEntry entry in display.ChartEntries)
                {
                    ChartFile current = library.BmsCharts.Single(chart => chart.Path == entry.Chart.Path);
                    Assert.AreSame(current.Token, entry.Chart.Token);
                    Assert.AreEqual(current.WAVHealth, entry.Chart.WAVHealth, entry.Chart.Path);
                }
                Assert.AreEqual(100, display.ChartEntries.Single(entry => entry.Chart.Path == a).Chart.WAVHealth, "導入で不足が解消した値。");
                Assert.AreEqual(0, display.ChartEntries.Single(entry => entry.Chart.Path == c).Chart.WAVHealth, "不足が残る値。");
                Assert.IsFalse(display.ChartEntries.Single(entry => entry.Chart.Path == a).Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing));
                Assert.IsTrue(display.ChartEntries.Single(entry => entry.Chart.Path == c).Chart.Warnings.Any(warning => warning.Kind == ChartWarningKind.ResourceWavMissing), "残る不足は警告として出る。");
                Assert.AreEqual(1, ReadMaintenance(scope, songDb, u)!.wav_files_existing, "導入先の配下なので再評価するが、表示には含めない。");
                Assert.AreEqual(0, ReadMaintenance(scope, songDb, a3)!.wav_files_existing, "導入先の配下でも tone.wav は直下にないので不足のまま。");
                AssertNewAndNormalRows(library, scope, songDb, display);
                Assert.AreEqual(0, ReadMaintenance(scope, songDb, a2)!.wav_files_existing, "導入先の外は評価しない。");
            }
            finally { library.RequestShutdown("resource-only-display"); }
        });
    }
}
