using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.RegularChartListOwnerTestSupport;

namespace BeMusicSeeker.Tests;


/// <summary>実libraryから通常一覧への変更通知、依存失効と停止時の収束を検証します。</summary>
/// <remarks>Windowを使わず実SQLite・package所有者からの通知接続を確認し、表示操作の接続はMainWindowのcompiled画面caseが分担します。</remarks>
[TestClass]
public sealed partial class RegularChartNormalLibraryRefreshTests
{
    public TestContext? TestContext { get; set; }

    /// <summary>起動相当の同Title・同hash BMSON b/aへBMS Zを実導入し、順序だけの既存tokenを再投影せずa/b/Zへ収束します。選択・旧snapshot・代表aを保ち、次の局所保守と構築中候補にも同じ構造差分を渡します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FirstBmsInstall_NormalizesExistingBmsonViewOrderAndKeepsSelection(bool referenceBoundary)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path =>
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            string installedRoot = Path.Combine(root, "installed");
            ChartFile Bmson(string folder)
            {
                string directory = Path.Combine(installedRoot, folder);
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, "chart.bmson");
                File.WriteAllText(file, "{\"info\":{\"title\":\"A\",\"artist\":\"Artist\"},\"sound_channels\":[]}");
                return ChartTestValues.ReadBmson(file);
            }
            ChartFile b = Bmson("b"), a = Bmson("a");
            Assert.AreEqual(a.Md5, b.Md5);
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path);
            gateway.UpsertBmsonSongs([b, a]);
            string pending = Path.Combine(root, "pending");
            Directory.CreateDirectory(pending);
            string sourcePath = Path.Combine(pending, "chart.bms");
            File.WriteAllText(sourcePath, "#PLAYER 1\r\n#TITLE Z\r\n#BPM 120\r\n#00111:01\r\n");
            ChartFile added = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(sourcePath));
            Assert.AreNotEqual(a.Md5, added.Md5);
            string destination = Path.Combine(installedRoot, "Z");
            Directory.CreateDirectory(destination);
            ChartPackage package = ChartPackageTestExtensions.CreatePackage(
                ChartPackageTestExtensions.CreateEntryWithInstallDestination(added, destination));
            package.path = pending;
            package.delete_parent = false;
            var options = new BmsLibraryOptionsSnapshot
            {
                OperationModeLR2DB = false,
                BMSInstallDir = installedRoot,
                FolderNameFormat = "%TITLE%",
                DeletePendingPackageSourceAfterInstall = false,
                EnableSmartComponentOverwrite = false,
                KeepSmartOverwriteProtectedFilesByRenaming = false
            };
            var library = new TestBmsLibrary(databaseScope,
                songDbPath: path,
                getLR2Config: null,
                _lr2ScoreDB: null,
                fileMutationService: new ResilientFileMutationService(),
                dialogService: new BmsLibraryInitializationTestSupport.RecordingDialogService(),
                uiScheduler: new TestUiScheduler(() => null),
                optionsSnapshotProvider: () => options)
            {
                BmsCharts = [],
                BmsonCharts = [b, a],
                ChartPackagesPending = [package],
                ChartPackagesInstalled = []
            };
            var reference = new BMSTable { symbol = "OLD", name = "Reference old", entries = [new BMSTableEntry(added)] };
            if (referenceBoundary) { library.SynchronizeReferenceBMSTables([reference]); }
            bool capturedReferenceBoundary = false;
            var table = new MainChartListViewModel();
            using var scheduler = new ScoreDeliveryUiScheduler();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table), action => action(), scheduler);
            var work = new List<(string Kind, int Count)>();
            int rowsReplacing = 0;
            EventHandler replacing = (_, _) => rowsReplacing++;
            var commits = new List<CatalogCommitReceipt>();
            EventHandler<NormalLibraryRefreshAppliedEventArgs> applied = (_, args) =>
            {
                commits.AddRange(args.NotificationBatch.CatalogCommits);
                Assert.AreNotEqual(MainViewRefreshAction.Refresh, owner.ApplyNotificationPresentation(library, args.NotificationBatch,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, null, ChartListFilterSnapshot.Default, false));
            };
            void Deliver()
            {
                Task delivery = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                while (scheduler.TryTake(out ScheduledScoreOperation? operation)) { operation.Run(); operation.Complete(); }
                delivery.GetAwaiter().GetResult();
            }
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Deliver();
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new()
                {
                    Library = library,
                    IncludeBmsonRows = true,
                    ModeFilter = ChartModeFilter.All,
                    SortColumnName = nameof(LibraryChartRow.Title),
                    SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                    ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                        MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                    Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    Stopwatch = System.Diagnostics.Stopwatch.StartNew()
                }).WasCommitted);
                var rows = (ChartListVirtualView)table.Rows;
                CatalogChartCollectionSnapshot before = rows.NormalInput.Snapshot;
                ChartFile ownedB = before.BmsonRows[0], ownedA = before.BmsonRows[1];
                Assert.IsTrue(rows.NormalInput.TryGetRow(ownedA.Token, out ChartListSourceRow initialA));
                Assert.IsTrue(rows.NormalInput.TryGetRow(ownedB.Token, out ChartListSourceRow initialB));
                CollectionAssert.AreEqual(new[] { b.Path, a.Path }, before.BmsonRows.Select(chart => chart.Path).ToArray());
                var selected = (LibraryChartRow)rows[0];
                table.SelectedIndex = 0;
                PlaylistLibraryResolveIndexSnapshot oldCandidates = library.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out _, out _);
                Assert.AreSame(ownedA.Token, oldCandidates.ResolveChartForPlaylistHash(a.Md5, a.Sha256).Token);
                var candidate = new ChartListVirtualView(rows.NormalInput, ChartListOrder.CreateTitleAscending(rows.NormalInput), LibraryChartRow.FromSourceRow);
                Assert.IsTrue(owner.TryBeginVirtualRequest(library, out RegularChartListRequestLease lease));
                table.RowsReplacing += replacing;
                table.RowProjection.NormalInputWorkObserver = (kind, count) =>
                {
                    work.Add((kind, count));
                    if (referenceBoundary && kind == "reference_dependency_capture" && !capturedReferenceBoundary)
                    {
                        // 新hashをRで捕捉した後、同じUI適用中にSを実登録する。Rを越えてからR値を追加するとFINALへ収束しない。
                        capturedReferenceBoundary = true;
                        library.ApplyPlaylistReferenceEntryCommits([], [new(reference, "FINAL", "Reference final", 0, 0)]);
                    }
                };
                owner.NormalLibraryRefreshApplied += applied;

                PendingInstallBatchResult installed = library.InstallPendingPackagesToEstimatedDestinationsWithReceipt([package], new LibraryOperationNotices());
                Assert.IsTrue(installed.HasDurableCommit);
                Assert.IsFalse(installed.SessionReceipt.HasRequiredFailure);
                Assert.AreEqual(0, installed.FailedPackages.Count);
                if (referenceBoundary) { library.ApplyPlaylistReferenceEntryCommits([], [new(reference, "R", "Reference R", 0, 0)]); }
                Deliver();
                ChartFile ownedZ = rows.NormalInput.Snapshot.BmsRows.Single();
                void CheckOrder(ChartListVirtualView view) => CollectionAssert.AreEqual(new[] { ownedA.Token, ownedB.Token, ownedZ.Token },
                    Enumerable.Range(0, view.Count).Select(view.GetNormalTokenAt).ToArray());
                CheckOrder(rows);
                Assert.AreSame(rows, table.Rows);
                Assert.AreSame(selected, rows[table.SelectedIndex]);
                Assert.AreEqual(1, table.SelectedIndex);
                Assert.AreEqual(1, rows.RealizedRowCount, "順序だけの変更で未訪問のBMSONを実体化しません。");
                Assert.AreEqual(0, rowsReplacing);
                CatalogChartChange[] zChanges = commits.SelectMany(commit => commit.Changes).ToArray();
                TestContext?.WriteLine("first_bms_install referenceBoundary=" + referenceBoundary + " work="
                    + string.Join(",", work.GroupBy(item => item.Kind).OrderBy(group => group.Key).Select(group => group.Key + ":" + group.Sum(item => item.Count)))
                    + " commits=" + string.Join(";", commits.Select(commit => commit.BaseRevision + "->" + commit.Revision
                        + " orderOnly=" + commit.OrderChangedTokens.Count + " values="
                        + string.Join(",", commit.Changes.Select(change => change.Before?.Kind + ":" + change.Before?.Title + "->" + change.After?.Kind + ":" + change.After?.Title
                            + " health=" + change.Before?.WAVHealth + "/" + change.Before?.BGAHealth + "/" + change.Before?.MovieHealth
                            + "->" + change.After?.WAVHealth + "/" + change.After?.BGAHealth + "/" + change.After?.MovieHealth
                            + " encoding=" + change.Before?.EncodingName + "->" + change.After?.EncodingName
                            + " maintenance=" + change.Before?.ResourceHealthMaintenanceSnapshot?.Origin + "->" + change.After?.ResourceHealthMaintenanceSnapshot?.Origin
                            + " chartInfoChanged=" + (change.Before?.ChartInfo != change.After?.ChartInfo)
                            + " difficulty=" + change.Before?.Difficulty + "->" + change.After?.Difficulty
                            + " level=" + change.Before?.Level + "->" + change.After?.Level
                            + " mode=" + change.Before?.Mode + "->" + change.After?.Mode)))));
                Assert.IsTrue(zChanges.Length > 0, "新Zの実追加が同じ配送へ含まれます。");
                Assert.IsTrue(zChanges.All(change => change.After?.Kind == ChartFileKind.Bms && change.Token == ownedZ.Token));
                Assert.IsNull(zChanges[0].Before);
                ChartFile previousZ = zChanges[0].After ?? throw new AssertFailedException("Zの追加値がありません。");
                foreach (CatalogChartChange change in zChanges.Skip(1))
                {
                    ChartFile beforeZ = change.Before ?? throw new AssertFailedException("Zの変更前値がありません。");
                    ChartFile afterZ = change.After ?? throw new AssertFailedException("Zの変更後値がありません。");
                    Assert.AreSame(previousZ, beforeZ, "後段の確定は同じZの直前の不変値を引き継ぎます。");
                    Assert.AreNotEqual(beforeZ, afterZ, "同値の別オブジェクトを実値変更として投影数へ加えません。");
                    previousZ = afterZ;
                }
                Assert.AreSame(ownedZ, previousZ);
                // 段階数はproducer側の責務です。このconsumerでは実receiptのZ値差分を各一回、独立した参照Sだけ追加一回とします。
                int expectedZProjections = zChanges.Length + (referenceBoundary ? 1 : 0);
                Assert.AreEqual(0, work.Where(item => item.Kind == "projection_bmson").Sum(item => item.Count),
                    "順序だけのBMSONを、比較や再配置のために再投影しません。");
                Assert.AreEqual(expectedZProjections, work.Where(item => item.Kind == "projection_bms").Sum(item => item.Count),
                    "Zの実値差分を各一回だけ投影し、trueでは独立した参照Sの一回だけを加えます。");
                Assert.AreEqual(work.Where(item => item.Kind == "projection_bms").Sum(item => item.Count),
                    work.Where(item => item.Kind == "projection").Sum(item => item.Count), "未知の背景形式の投影を含めません。");
                Assert.IsTrue(rows.NormalInput.TryGetRow(ownedA.Token, out ChartListSourceRow currentA));
                Assert.IsTrue(rows.NormalInput.TryGetRow(ownedB.Token, out ChartListSourceRow currentB));
                Assert.AreSame(initialA, currentA);
                Assert.AreSame(initialB, currentB);
                if (referenceBoundary)
                {
                    Assert.IsTrue(capturedReferenceBoundary);
                    Assert.IsTrue(rows.NormalInput.TryGetRow(ownedZ.Token, out ChartListSourceRow projectedZ));
                    Assert.AreEqual("FINAL", projectedZ.RefTablesSymbols);
                    Assert.AreEqual("Reference final", projectedZ.RefTablesNames);
                    Assert.AreEqual(library.CapturePlaylistReferenceReadSnapshot([]).Revision, rows.ReferencePosition);
                }
                CatalogCommitReceipt normalized = commits.Single(commit => commit.OrderChangedTokens.Count > 0);
                CollectionAssert.AreEquivalent(new[] { ownedA.Token, ownedB.Token }, normalized.OrderChangedTokens.ToArray());
                Assert.IsTrue(normalized.Changes.All(change => change.Token != ownedA.Token && change.Token != ownedB.Token));
                string installedPath = Path.Combine(destination, "chart.bms");
                Assert.IsTrue(File.Exists(installedPath));
                using (LR2SongDBExtended db = gateway.OpenSongDbReadOnly())
                {
                    Assert.AreEqual("Z", db.Table<LR2SongDB.song>().Single(chart => chart.path == installedPath).title);
                }
                PlaylistLibraryResolveIndexSnapshot currentCandidates = library.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out bool cacheHit, out _);
                Assert.IsTrue(cacheHit);
                Assert.AreSame(ownedA.Token, currentCandidates.ResolveChartForPlaylistHash(a.Md5, a.Sha256).Token);

                work.Clear();
                library.SetChartResourceWarningsIgnored([ownedZ], unset: false);
                Deliver();
                CheckOrder(rows);
                Assert.AreSame(rows, table.Rows);
                Assert.AreSame(selected, rows[table.SelectedIndex]);
                Assert.AreEqual(0, rowsReplacing);
                Assert.IsTrue(work.Where(item => item.Kind == "projection").Sum(item => item.Count) <= 1);
                Assert.IsTrue(rows.NormalInput.Snapshot.BmsRows.Single().ResourceHealthWarningsIgnored);
                Assert.IsTrue(owner.TryCommitVirtual(lease, CreateVirtualTerminalInput(candidate)).WasCommitted,
                    "構築中候補も同じ順序receiptと次の局所変更を採用前に反映します。");
                CheckOrder(candidate);
                Assert.IsTrue(candidate.NormalInput.Snapshot.BmsRows.Single().ResourceHealthWarningsIgnored);
                if (referenceBoundary)
                {
                    Assert.IsTrue(candidate.NormalInput.TryGetRow(ownedZ.Token, out ChartListSourceRow candidateZ));
                    Assert.AreEqual("FINAL", candidateZ.RefTablesSymbols);
                    Assert.AreEqual(rows.ReferencePosition, candidate.ReferencePosition);
                }
                Assert.AreSame(ownedB.Token, candidate.GetNormalTokenAt(table.SelectedIndex));
                CollectionAssert.AreEqual(new[] { b.Path, a.Path }, before.BmsonRows.Select(chart => chart.Path).ToArray());
                Assert.AreEqual(0, before.BmsRows.Count);
                Assert.AreSame(ownedA.Token, oldCandidates.ResolveChartForPlaylistHash(a.Md5, a.Sha256).Token);
            }
            finally
            {
                owner.NormalLibraryRefreshApplied -= applied;
                table.RowsReplacing -= replacing;
                table.RowProjection.NormalInputWorkObserver = null;
                Task stop = owner.StopAsync();
                scheduler.AbortOutstanding();
                while (scheduler.TryTake(out ScheduledScoreOperation? operation)) { operation.Run(); operation.Complete(); }
                stop.GetAwaiter().GetResult();
                library.RequestShutdown("first_bms_install_bmson_order_test");
            }
        });
    }

    /// <summary>背景16/128件を温めて一件だけ実保守し、配送終端までの投影・確保を対象数へ限定します。未訪問行と無関係行・選択を保持し、旧捕捉値は変更しません。</summary>
    [TestMethod]
    [DataRow(16, false)]
    [DataRow(128, false)]
    [DataRow(16, true)]
    [DataRow(128, true)]
    public void MaintenanceCommit_ChangesOnlyTargetProjectionAndKeepsUnvisitedRows(int count, bool dependOnHealth)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());

        async Task RunAsync(string path)
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            ChartFile[] charts = Enumerable.Range(0, count).Select(index =>
            {
                string file = Path.Combine(root, index.ToString("D3") + ".bms");
                File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Song " + index.ToString("D3") + "\r\n#WAV01 missing.wav\r\n#00111:01\r\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
            }).ToArray();
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).UpsertSongs(charts);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = charts };
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table));
            var request = new RegularVirtualNormalLibraryApplyRequest
            {
                Library = library,
                ModeFilter = ChartModeFilter.All,
                SortColumnName = dependOnHealth ? nameof(LibraryChartRow.WAVHealth) : nameof(LibraryChartRow.Title),
                SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                Reason = "maintenance_target_work"
            };
            var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<NormalLibraryRefreshAppliedEventArgs> handler = (_, args) =>
            {
                try
                {
                    MainViewRefreshAction action = owner.ApplyNotificationPresentation(library, args.NotificationBatch,
                        request.Mode, null, ChartListFilterSnapshot.Default, false);
                    if (action == MainViewRefreshAction.Refresh)
                    {
                        request.Stopwatch = System.Diagnostics.Stopwatch.StartNew();
                        Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(request).WasCommitted);
                    }
                    applied.TrySetResult(true);
                }
                catch (Exception exception) { applied.TrySetException(exception); }
            };
            Task<MaintenanceWorkflowResult>? operation = null;
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                var initialClock = System.Diagnostics.Stopwatch.StartNew();
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(request).WasCommitted);
                initialClock.Stop();
                var rows = (ChartListVirtualView)table.Rows;
                var first = (LibraryChartRow)rows[0];
                var unrelated = (LibraryChartRow)rows[1];
                table.SelectedIndex = 1;
                CatalogChartCollectionSnapshot before = library.CaptureNormalLibraryChartSnapshot(false);
                ChartFile target = before.BmsRows[0];
                var work = new List<(string Kind, int Count)>();
                table.RowProjection.NormalInputWorkObserver = (kind, amount) => work.Add((kind, amount));
                owner.NormalLibraryRefreshApplied += handler;
                var updateClock = System.Diagnostics.Stopwatch.StartNew();
                operation = Task.Run(() => library.RescanResourceHealthCharts([target]));
                await Task.WhenAny(operation, applied.Task);
                await operation;
                await applied.Task;
                updateClock.Stop();
                TestContext?.WriteLine("normal_library count={0} health_sort={1} initial_ms={2:F3} warm_commit_delivery_ms={3:F3}", count,
                    dependOnHealth, initialClock.Elapsed.TotalMilliseconds, updateClock.Elapsed.TotalMilliseconds);
                Assert.IsTrue(work.Where(value => value.Kind is "projection_buffer" or "order_buffer").Sum(value => value.Count) <= 1,
                    "一件の差分で全件長の投影bufferを確保しません。");
                Assert.AreSame(rows, table.Rows);
                Assert.AreSame(first, rows[dependOnHealth ? count - 1 : 0]);
                Assert.AreSame(unrelated, rows[dependOnHealth ? 0 : 1]);
                Assert.AreEqual(dependOnHealth ? 0 : 1, table.SelectedIndex);
                Assert.AreEqual(2, rows.RealizedRowCount);
                Assert.AreEqual(0, first.WAVHealth);
                Assert.IsNull(target.WAVHealth);
                Assert.IsTrue(work.Where(value => value.Kind == "projection").Sum(value => value.Count) <= 1);
                Assert.IsTrue(work.Where(value => value.Kind == "source_visit").Sum(value => value.Count) <= 4,
                    "一件の差分で背景sourceへ訪問しません。");
                Assert.AreEqual(1, work.Where(value => value.Kind == "order_key").Sum(value => value.Count));
                Assert.AreEqual(0, work.Where(value => value.Kind == "hash_dependency_visit").Sum(value => value.Count));
                StringAssert.Contains(first.WarningDigestText, BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing);
                table.RowProjection.NormalInputWorkObserver = null;
                applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
                library.SetChartResourceWarningsIgnored([first.Chart]);
                await applied.Task;
                Assert.IsTrue(first.Chart.ResourceHealthWarningsIgnored);
                Assert.IsTrue(library.TryGetCurrentResourceHealthWarningProjection(first.Chart).IsIgnored);
                StringAssert.Contains(first.WarningDigestText, BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing);
                Assert.AreEqual(0, first.WAVHealth);
                applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
                library.SetChartResourceWarningsIgnored([first.Chart], unset: true);
                await applied.Task;
                Assert.IsFalse(first.Chart.ResourceHealthWarningsIgnored);
                Assert.IsFalse(library.TryGetCurrentResourceHealthWarningProjection(first.Chart).IsIgnored);
                StringAssert.Contains(first.WarningDigestText, BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing);
                File.WriteAllBytes(Path.Combine(root, "missing.wav"), [0]);
                applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
                operation = Task.Run(() => library.RescanResourceHealthCharts([first.Chart]));
                await Task.WhenAny(operation, applied.Task);
                await operation;
                await applied.Task;
                Assert.AreEqual(100, first.WAVHealth);
                Assert.IsFalse(first.WarningDigestText.Contains(BeMusicSeeker.Properties.Resources.WarningDigest_ResourceMissing, StringComparison.Ordinal));
                Assert.AreEqual(2, rows.RealizedRowCount);
                Assert.IsNull(unrelated.WAVHealth);
            }
            finally
            {
                owner.NormalLibraryRefreshApplied -= handler;
                table.RowProjection.NormalInputWorkObserver = null;
                await owner.StopAsync();
                library.RequestShutdown("maintenance_target_work_test");
                if (operation != null) { await operation; }
            }
        }
    }

    /// <summary>
    /// 実ライブラリの変更（無視指定の追加・解除、リソーススキャンでWAVが増減、譜面の削除）に対し、<c>リソース不足チェック</c> と <c>音源不足</c> を
    /// それぞれ表示した状態の通知処理が同じ判断（表示更新か再構築か）を返し、各段で一覧の所属が各モードの所属に一致する。
    /// 再選択するまで古い集合を表示する、表示更新だけで所属を作り直さない、リソース不足チェックと別の判断で更新する誤りを検出する。
    /// 導入による変更は通知の種類が保守・カタログの確定と同じであり、判断の一致は別のケースが全依存で確認する。
    /// </summary>
    [TestMethod]
    public void ResourceMissingSubsets_FollowIgnoreRescanAndDeletionWithSameDecision()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());

        async Task RunAsync(string path)
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            ChartFile Create(string name, string wav)
            {
                string file = Path.Combine(root, name + ".bms");
                File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Song " + name + "\r\n#WAV01 " + wav + "\r\n#00111:01\r\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
            }
            File.WriteAllBytes(Path.Combine(root, "c.wav"), [0]);
            ChartFile[] charts = [Create("a", "a.wav"), Create("b", "b.wav"), Create("c", "c.wav")];
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).UpsertSongs(charts);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = charts };
            Assert.IsFalse((await Task.Run(() => library.RescanResourceHealthCharts(library.BmsCharts))).Canceled);
            ChartFile Current(string name) => library.BmsCharts.Single(chart => chart.Path == Path.Combine(root, name + ".bms"));

            var views = new List<SubsetView>
            {
                new(library, MainViewUpdateMode.FileMissingFilterSelected),
                new(library, MainViewUpdateMode.WavMissingFilterSelected)
            };
            try
            {
                foreach (SubsetView view in views) { view.Show(); }
                AssertViews("初期", ["a", "b"]);

                await Step("無視指定の追加", () => library.SetChartResourceWarningsIgnored([Current("a")]), ["b"]);
                await Step("無視指定の解除", () => library.SetChartResourceWarningsIgnored([Current("a")], unset: true), ["a", "b"]);
                File.WriteAllBytes(Path.Combine(root, "a.wav"), [0]);
                await Step("WAVを置いて再スキャン", () => library.RescanResourceHealthCharts([Current("a")]), ["b"]);
                File.Delete(Path.Combine(root, "a.wav"));
                await Step("WAVを消して再スキャン", () => library.RescanResourceHealthCharts([Current("a")]), ["a", "b"]);
                await Step("譜面の削除", () =>
                {
                    LibraryChartRemovalOutcome removal = library.RemoveLibraryCharts(
                        library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(Current("b"))]),
                        sendToRecycleBin: false, approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
                    Assert.IsFalse(removal.HasError, removal.RequiredFailure?.ToString());
                }, ["a"]);
            }
            finally
            {
                foreach (SubsetView view in views) { await view.DisposeAsync(); }
                library.RequestShutdown("resource_missing_subsets_test");
            }

            void AssertViews(string step, string[] expected)
            {
                foreach (SubsetView view in views)
                {
                    string[] actual = view.Titles();
                    CollectionAssert.AreEquivalent(expected.Select(name => "Song " + name).ToArray(), actual, step + " / " + view.Mode);
                }
            }

            async Task Step(string step, Action change, string[] expected)
            {
                foreach (SubsetView view in views) { view.BeginWait(); }
                await Task.Run(change);
                await Task.WhenAll(views.Select(view => view.Applied));
                Assert.AreEqual(views[0].LastAction, views[1].LastAction, step + ": 二つのモードの判断は同じ。");
                Assert.AreEqual(MainViewRefreshAction.Refresh, views[0].LastAction, step + ": 所属を作り直す。");
                AssertViews(step, expected);
            }
        }
    }

    /// <summary>
    /// 実ライブラリの文字コード操作（修正済みとしてマーク・文字コードの指定・文字コード再判定）に対し、<c>文字化けチェック</c>・<c>修正済み</c>・<c>リソース不足チェック</c>・<c>音源不足</c> を
    /// 表示した状態が追従する。修正済みだけが変わる段（マーク）、文字コードの指定で資源名の復号が変わって不足が解消する段、再判定でCP932の原文へ戻り修正済みから外れる段、
    /// 同値の再判定で通知が増えない段、指定で不足へ戻る段を、入力の役割から決めた所属と照合する。
    /// 修正済みだけの変化で一覧が更新されない、健全性の変化を通常一覧にだけ反映する、同値で通知を増やす、再選択まで古い所属を表示する誤りを検出する。
    /// A: UTF-8で未確定、B: CP932を以前UTF-8で確定、C: ASCIIで別の名前が未確定、D: 日本語の資源名を持つUTF-8でshift_jis指定（音源不足）。
    /// </summary>
    [TestMethod]
    public void EncodingSubsets_FollowAssignMarkAndRedetect()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());

        async Task RunAsync(string path)
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            File.WriteAllBytes(Path.Combine(root, "tone.ogg"), []);
            File.WriteAllBytes(Path.Combine(root, "日本語の音源ファイル名.ogg"), []);
            ChartFile Create(string name, string text, System.Text.Encoding fileEncoding, string decodedAs, string saved, bool savedFixed)
            {
                string file = Path.Combine(root, name + ".bms");
                File.WriteAllText(file, text, fileEncoding);
                File.SetLastWriteTimeUtc(file, new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc));
                ChartFile parsed = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file), decodedAs);
                return ChartFileProjection.WithMaintenance(parsed,
                    BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(parsed) with { Encoding = saved, EncodingFixed = savedFixed });
            }
            var utf8 = new System.Text.UTF8Encoding(false);
            ChartFile a = Create("a", "#PLAYER 1\n#TITLE 日本語A\n#ARTIST 作曲者A\n#WAV01 tone.wav\n#00111:01\n", utf8, "utf-8", "unknown", false);
            ChartFile b = Create("b", "#PLAYER 1\n#TITLE 日本語B\n#ARTIST 作曲者B\n#WAV01 tone.wav\n#00111:01\n", System.Text.Encoding.GetEncoding(932), "utf-8", "utf-8", true);
            ChartFile c = Create("c", "#PLAYER 1\n#TITLE ASCII C\n#ARTIST ASCII\n#WAV01 tone.wav\n#00111:01\n", utf8, "shift_jis", "euc-kr", false);
            ChartFile d = Create("d", "#PLAYER 1\n#TITLE ASCII D\n#ARTIST ASCII\n#WAV01 日本語の音源ファイル名.wav\n#00111:01\n", utf8, "shift_jis", "shift_jis", false);
            Assert.AreNotEqual("日本語B", b.Title, "準備の時点では、Bの現在値はUTF-8で復号した値。");
            Assert.AreEqual(0, d.ResourceHealthMaintenanceSnapshot.WavFilesExisting, "準備の時点では、Dはshift_jis指定の復号で資源名が一致しない。");
            ChartFile[] charts = [a, b, c, d];
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path);
            gateway.UpsertSongs(charts);
            gateway.UpsertMaintenanceInfos(charts.Select(chart => chart.ResourceHealthMaintenanceSnapshot));
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = charts };
            ChartFile Current(string name) => library.BmsCharts.Single(chart => chart.Path == Path.Combine(root, name + ".bms"));

            var views = new Dictionary<string, SubsetView>
            {
                ["garbled"] = new(library, MainViewUpdateMode.GarbledFilterSelected),
                ["fixed"] = new(library, MainViewUpdateMode.GarbleFixedFilterSelected),
                ["resource"] = new(library, MainViewUpdateMode.FileMissingFilterSelected),
                ["wav"] = new(library, MainViewUpdateMode.WavMissingFilterSelected)
            };
            try
            {
                foreach (SubsetView view in views.Values) { view.Show(); }
                string bBefore = b.Title;
                AssertViews("初期", garbled: ["日本語A", "ASCII C"], fixedList: [bBefore], missing: ["ASCII D"]);

                await Step("マーク[C]（修正済みだけが変わる）", () => library.AssignEncoding([Current("c")]),
                    garbled: ["日本語A"], fixedList: [bBefore, "ASCII C"], missing: ["ASCII D"]);
                await Step("指定utf-8[A]", () => library.AssignEncoding([Current("a")], "utf-8"),
                    garbled: [], fixedList: [bBefore, "ASCII C", "日本語A"], missing: ["ASCII D"]);
                await Step("再判定[B]（CP932の原文へ戻り修正済みから外れる）", () => library.RedetectEncoding([Current("b")]),
                    garbled: [], fixedList: ["ASCII C", "日本語A"], missing: ["ASCII D"]);
                await Step("指定utf-8[D]（資源名が一致して不足が解消）", () => library.AssignEncoding([Current("d")], "utf-8"),
                    garbled: [], fixedList: ["ASCII C", "日本語A", "ASCII D"], missing: []);

                // 同値の再判定: 健全性索引を構築済みにしてから実行し、通知の版が変わらず所属も変わらないことを確かめる。
                library.GetResourceHealthIndexSnapshotForView("encoding-subsets-same-value");
                int version = library.NormalLibraryRefreshNotificationVersion;
                await Task.Run(() => library.RedetectEncoding([Current("d")]));
                Assert.AreEqual(version, library.NormalLibraryRefreshNotificationVersion, "同値の再判定は通知を増やさない。");
                AssertViews("同値の再判定[D]", garbled: [], fixedList: ["ASCII C", "日本語A", "ASCII D"], missing: []);

                await Step("指定shift_jis[D]（不足へ戻る）", () => library.AssignEncoding([Current("d")], "shift_jis"),
                    garbled: [], fixedList: ["ASCII C", "日本語A"], missing: ["ASCII D"]);
            }
            finally
            {
                foreach (SubsetView view in views.Values) { await view.DisposeAsync(); }
                library.RequestShutdown("encoding_subsets_test");
            }

            void AssertViews(string step, string[] garbled, string[] fixedList, string[] missing)
            {
                CollectionAssert.AreEquivalent(garbled, views["garbled"].Titles(), step + " / 文字化けチェック");
                CollectionAssert.AreEquivalent(fixedList, views["fixed"].Titles(), step + " / 修正済み");
                CollectionAssert.AreEquivalent(missing, views["resource"].Titles(), step + " / リソース不足チェック");
                CollectionAssert.AreEquivalent(missing, views["wav"].Titles(), step + " / 音源不足");
            }

            async Task Step(string step, Action change, string[] garbled, string[] fixedList, string[] missing)
            {
                foreach (SubsetView view in views.Values) { view.BeginWait(); }
                await Task.Run(change);
                await Task.WhenAll(views.Values.Select(view => view.Applied));
                AssertViews(step, garbled, fixedList, missing);
            }
        }
    }

    /// <summary>一つのライブラリの変更通知を受けて、指定モードの部分集合の一覧を保つ表示の準備です。</summary>
    private sealed class SubsetView
    {
        private readonly BMSLibrary library;
        private readonly MainChartListViewModel table = new();
        private readonly RegularChartListOwner owner;
        private TaskCompletionSource<bool> applied = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal SubsetView(BMSLibrary library, MainViewUpdateMode mode)
        {
            this.library = library;
            Mode = mode;
            owner = CreateOwner(table, CreateWorkspaceForOwner(table));
            owner.AttachNormalLibraryRefreshSource(library);
            owner.NormalLibraryRefreshApplied += OnApplied;
        }

        internal MainViewUpdateMode Mode { get; }

        internal MainViewRefreshAction? LastAction { get; private set; }

        internal Task Applied => applied.Task;

        internal void BeginWait()
        {
            LastAction = null;
            applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal void Show()
        {
            RegularChartListEntryRequest entry = CreateEntryRequest(Mode);
            entry.Library = library;
            Assert.IsTrue(owner.ApplyRegularView(entry).WasCommitted);
        }

        internal string[] Titles() => [.. table.Rows.Cast<LibraryChartRow>().Select(row => row.Title)];

        internal async Task DisposeAsync()
        {
            owner.NormalLibraryRefreshApplied -= OnApplied;
            await owner.StopAsync();
            owner.Dispose();
        }

        private void OnApplied(object? sender, NormalLibraryRefreshAppliedEventArgs args)
        {
            try
            {
                MainViewRefreshAction action = owner.ApplyNotificationPresentation(
                    library, args.NotificationBatch, Mode, null, ChartListFilterSnapshot.Default, false);
                if (action == MainViewRefreshAction.Refresh) { Show(); }
                LastAction = action;
                applied.TrySetResult(true);
            }
            catch (Exception exception) { applied.TrySetException(exception); }
        }
    }

    /// <summary>候補捕捉後の正規保守を配送前で止め、旧値の採用を待機させます。配送後は同じ候補へ対象差分だけを反映し、全構築をやり直しません。候補が表示中と逆の方向でも、表示中の一覧への差分と混ざらず現在値順になります。</summary>
    [TestMethod]
    [DataRow(false, System.ComponentModel.ListSortDirection.Ascending)]
    [DataRow(true, System.ComponentModel.ListSortDirection.Ascending)]
    [DataRow(true, System.ComponentModel.ListSortDirection.Descending)]
    public void CatalogCandidate_WaitsForUndeliveredCommitAndResumesOnlyAffectedRows(bool deliveryBeforeAdoption, System.ComponentModel.ListSortDirection candidateDirection)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path =>
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            string file = Path.Combine(root, "candidate.bms");
            File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Z after あ\r\n", new System.Text.UTF8Encoding(false));
            ChartFile first = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file)) with
            { Title = "A before", RawTitle = "A before" };
            string secondPath = Path.Combine(root, "background.bms");
            File.WriteAllText(secondPath, "#PLAYER 1\r\n#TITLE B background\r\n");
            ChartFile second = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondPath));
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).UpsertSongs([first, second]);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = [first, second] };
            var table = new MainChartListViewModel();
            using var scheduler = new ScoreDeliveryUiScheduler();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table), action => action(),
                scheduler);
            var request = new RegularVirtualNormalLibraryApplyRequest
            {
                Library = library,
                ModeFilter = ChartModeFilter.All,
                SortColumnName = nameof(LibraryChartRow.Title),
                SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                Reason = "undelivered_candidate"
            };
            bool changed = false;
            var work = new List<(string Kind, int Count)>();
            EventHandler captureThenCommit = (_, _) =>
            {
                if (changed) { return; }
                changed = true;
                ChartFile target = library.CaptureNormalLibraryChartSnapshot(false).BmsRows.Single(chart => chart.Path == file);
                library.AssignEncoding([target], "utf-8");
                Assert.AreEqual("Z after あ", library.CaptureCatalogReadSnapshot([LibraryChartRef.FromChartFile(target)]).Resolve(LibraryChartRef.FromChartFile(target)).Title);
                // ここまでが候補の初回仕事です。配送を再開した後の全再構築を独立に観測します。
                work.Clear();
                if (deliveryBeforeAdoption)
                {
                    Task delivery = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                    ScheduledScoreOperation operation = scheduler.NextAsync().GetAwaiter().GetResult();
                    operation.Run(); operation.Complete();
                    delivery.GetAwaiter().GetResult();
                }
            };
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Task initial = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                if (scheduler.TryTake(out ScheduledScoreOperation? pending)) { pending.Run(); pending.Complete(); }
                initial.GetAwaiter().GetResult();
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(request).WasCommitted);
                var originalRows = (ChartListVirtualView)table.Rows;
                var original = (LibraryChartRow)originalRows[0];
                CatalogChartCollectionSnapshot captured = originalRows.NormalInput.Snapshot;
                NormalLibrarySourceRows capturedInput = originalRows.NormalInput;
                var capturedOrder = ChartListOrder.CreateTitleAscending(capturedInput);
                NormalLibrarySortCacheKey capturedKey = owner.CreateVirtualOrderKey(owner.SourceGeneration, owner.SortKeyGeneration,
                    nameof(LibraryChartRow.Title), System.ComponentModel.ListSortDirection.Ascending, capturedInput.Count, new(0, 0, 0));
                table.RowProjection.NormalInputWorkObserver = (kind, amount) => work.Add((kind, amount));
                table.RowsReplacing += captureThenCommit;
                request.Stopwatch = System.Diagnostics.Stopwatch.StartNew();
                request.SortDirection = candidateDirection;
                Assert.AreEqual(deliveryBeforeAdoption, owner.TryApplyVirtualNormalLibrary(request).WasCommitted);
                Assert.IsTrue(changed);
                if (!deliveryBeforeAdoption)
                {
                    Assert.AreSame(originalRows, table.Rows);
                    Assert.AreEqual("A before", original.Title);
                    Assert.AreEqual(1, scheduler.Count, "未配送中は採用待ちに留め、再試行を予約しません。");
                    Task delivery = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                    ScheduledScoreOperation operation = scheduler.NextAsync().GetAwaiter().GetResult();
                    operation.Run(); operation.Complete();
                    delivery.GetAwaiter().GetResult();
                    ScheduledScoreOperation continuation = scheduler.NextAsync().GetAwaiter().GetResult();
                    continuation.Run(); continuation.Complete();
                }
                Assert.AreEqual(0, scheduler.Count);
                Assert.IsFalse(owner.TryPublishVirtualOrder(capturedKey, capturedOrder, new(0, 0, 0), capturedInput),
                    "世代が同じでも、背景構築の旧入力を新版のcacheへ再登録しません。");
                Assert.IsTrue(work.Where(value => value.Kind is "projection_buffer" or "order_buffer").Sum(value => value.Count) <= 1);
                Assert.AreEqual(0, ((ChartListVirtualView)table.Rows).RealizedRowCount);
                CollectionAssert.AreEqual(candidateDirection == System.ComponentModel.ListSortDirection.Ascending
                    ? new[] { "B background", "Z after あ" } : ["Z after あ", "B background"], table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                Assert.AreEqual("A before", captured.BmsRows.Single(chart => chart.Path == file).Title);
                Assert.AreEqual(library.CatalogRevision, ((ChartListVirtualView)table.Rows).NormalInput.Snapshot.CatalogRevision);
            }
            finally
            {
                table.RowsReplacing -= captureThenCommit;
                table.RowProjection.NormalInputWorkObserver = null;
                Task stop = owner.StopAsync();
                scheduler.AbortOutstanding();
                while (scheduler.TryTake(out ScheduledScoreOperation? pending)) { pending.Run(); pending.Complete(); }
                stop.GetAwaiter().GetResult();
                library.RequestShutdown("undelivered_candidate_test");
            }
        });
    }

    /// <summary>配送済みのカタログ確定を持たない旧候補は、採用を試みても範囲不足として候補だけを取消で閉じます。</summary>
    /// <remarks>
    /// 確定結果の登録が版の公開より先になったため、通常の経路では、観測できる版に対して配送で範囲が得られない状況は生じません。この分岐は防御用であり、
    /// 本番での到達は修正前の故障（起動直後の候補が版公開と登録の間に採用を試みた事象）で確認済みなので、ここでは採用境界を直接試します。配送の条件網羅は他のケースが担当します。
    /// 範囲不足はUIスケジューラー上の処理で例外にせず、継続側の既存の失敗経路で閉じます。本番の <c>WpfUiScheduler</c> では処理内の例外が Completion に入らず未処理例外になるため、
    /// 処理が例外を投げずに戻ること、表示が元のままであること、要求の取消、同じ位置の再試行がないこと、診断、StopAsync の完了を確認します。
    /// </remarks>
    [TestMethod]
    public void CatalogCandidate_WithoutDeliveredRangeRejectsCandidateAndStops()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path => RunAsync(path).GetAwaiter().GetResult());
        async Task RunAsync(string path)
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            string file = Path.Combine(root, "candidate.bms");
            File.WriteAllText(file, "#PLAYER 1\r\n#TITLE Z after あ\r\n", new System.Text.UTF8Encoding(false));
            ChartFile first = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file)) with
            { Title = "A before", RawTitle = "A before" };
            string secondPath = Path.Combine(root, "background.bms");
            File.WriteAllText(secondPath, "#PLAYER 1\r\n#TITLE B background\r\n");
            ChartFile second = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondPath));
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path).UpsertSongs([first, second]);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = [first, second] };
            var table = new MainChartListViewModel();
            var warnings = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var scheduler = new ScoreDeliveryUiScheduler();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table), action => action(),
                scheduler, logWarning: warnings.Enqueue);
            var request = new RegularVirtualNormalLibraryApplyRequest
            {
                Library = library,
                ModeFilter = ChartModeFilter.All,
                SortColumnName = nameof(LibraryChartRow.Title),
                SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                Reason = "catalog_range_missing"
            };
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Task initial = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                if (scheduler.TryTake(out ScheduledScoreOperation? pending)) { pending.Run(); pending.Complete(); }
                await initial;
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(request).WasCommitted);
                var displayed = (ChartListVirtualView)table.Rows;
                var oldCandidate = new ChartListVirtualView(displayed.NormalInput, ChartListOrder.CreateTitleAscending(displayed.NormalInput),
                    LibraryChartRow.FromSourceRow, scorePosition: displayed.ScorePosition);
                ChartFile target = library.CaptureNormalLibraryChartSnapshot(false).BmsRows.Single(chart => chart.Path == file);
                library.AssignEncoding([target], "utf-8");
                Task delivered = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                ScheduledScoreOperation operation = await scheduler.NextAsync();
                operation.Run(); operation.Complete();
                await delivered;
                Assert.IsTrue(oldCandidate.NormalInput.Snapshot.CatalogRevision < library.CatalogRevision);
                // 配送済みの確定を持たない旧候補の採用境界を直接試す。
                Assert.IsTrue(owner.TryBeginVirtualRequest(library, out RegularChartListRequestLease lease));
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration registration = lease.Token.Register(() => cancelled.TrySetResult());
                Assert.IsFalse(owner.TryCommitVirtual(lease, CreateVirtualTerminalInput(oldCandidate)).WasCommitted);
                await owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                ScheduledScoreOperation continuation = await scheduler.NextAsync();
                continuation.Run();
                Assert.IsFalse(continuation.Completion.IsFaulted, "範囲不足はUI上の処理の例外にせず、継続の失敗経路で閉じる。");
                continuation.Complete();
                await cancelled.Task;
                Assert.AreSame(displayed, table.Rows);
                Assert.AreEqual(0, scheduler.Count);
                // 製品の失敗経路は取消の後に診断を出すため、候補の配送を待つStopAsyncの完了後に確認する。
                await owner.StopAsync();
                Assert.IsTrue(warnings.Any(message => message.Contains("normal_library_candidate delivery_failed", StringComparison.Ordinal)), "候補の配送失敗の診断が出ていない。");
            }
            finally
            {
                Task stop = owner.StopAsync();
                scheduler.AbortOutstanding();
                while (scheduler.TryTake(out ScheduledScoreOperation? pending)) { pending.Run(); pending.Complete(); }
                await stop;
                library.RequestShutdown("catalog_range_missing_test");
            }
        }
    }

    /// <summary>実SQLiteの追加・同folder内/別folderへの移転・削除から正規commitと実配送を通し、形式範囲・検索・24/48選択の各表示件数、mode変更による加入/離脱、folder数と生存選択を確認します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void CatalogMembershipCommits_UpdateCountsAndDistinctFoldersLocally(bool includeBmson, bool filtered)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path =>
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            ChartFile CreateChart(string folder, string name, string title, bool bmson = false)
            {
                string directory = Path.Combine(root, folder);
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, name + (bmson ? ".bmson" : ".bms"));
                File.WriteAllText(file, bmson
                    ? "{\"info\":{\"title\":\"" + title + "\",\"artist\":\"Artist\"},\"sound_channels\":[]}"
                    : "#PLAYER 1\r\n#TITLE " + title + "\r\n");
                return bmson ? ChartTestValues.ReadBmson(file)
                    : BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file));
            }
            ChartFile first = CreateChart("Shared", "a", "Keep A") with { Mode = 24 };
            ChartFile background = CreateChart("Shared", "b", "Drop B") with { Mode = 48 };
            ChartFile bmson = CreateChart("Other", "z", "Keep Z", bmson: true) with { Mode = 48 };
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path);
            gateway.UpsertSongs([first, background]);
            gateway.UpsertBmsonSongs([bmson]);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = [first, background], BmsonCharts = [bmson] };
            CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library);
            var mutations = new CatalogMutationOwner(catalog, gateway);
            var queue = new Queue<Action>();
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table), action => action(), new ActionQueueUiScheduler(queue.Enqueue));
            var filters = new ChartListFilterSnapshot(filtered ? "Keep" : string.Empty, ChartModeFilter._24KEYS | ChartModeFilter._48KEYS);
            owner.NormalLibraryRefreshApplied += (_, args) => owner.ApplyNotificationPresentation(library, args.NotificationBatch,
                MainViewUpdateMode.FullScanAllChartsFilterSelected, null, filters, false);
            void Deliver()
            {
                Task delivery = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                while (queue.Count > 0) { queue.Dequeue()(); }
                delivery.GetAwaiter().GetResult();
            }
            ChartFile Current(ChartFile value) => library.CaptureCatalogReadSnapshot([LibraryChartRef.FromChartFile(value)]).Resolve(LibraryChartRef.FromChartFile(value));
            ChartFile Move(ChartFile value, string folder, string name)
            {
                ChartFile current = Current(value);
                string directory = Path.Combine(root, folder);
                Directory.CreateDirectory(directory);
                string next = Path.Combine(directory, name + Path.GetExtension(current.Path));
                File.Move(current.Path, next);
                mutations.ApplyCatalogMutation(new(chartPathChanges: [new LibraryChartPathChange { Chart = current, OldPath = current.Path, NewPath = next }],
                    relocatedTextFlags: new Dictionary<string, int> { [next] = 0 }));
                Deliver();
                return Current(value);
            }
            void Check(int expectedRows, int expectedFolders)
            {
                var rows = (ChartListVirtualView)table.Rows;
                Assert.AreEqual(expectedRows, rows.RowCount);
                Assert.AreEqual(expectedFolders, rows.DistinctFolderCount);
                string expectedSummary = "[" + expectedRows + BeMusicSeeker.Properties.Resources.Num_songs
                    + (expectedFolders > 1 ? " / " + expectedFolders + BeMusicSeeker.Properties.Resources.Num_folders : string.Empty) + "]";
                Assert.AreEqual(expectedSummary, table.SummaryText);
            }
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Deliver();
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new()
                {
                    Library = library,
                    IncludeBmsonRows = includeBmson,
                    KeywordFilter = filters.KeywordFilter,
                    ModeFilter = ChartModeFilter._24KEYS | ChartModeFilter._48KEYS,
                    SortColumnName = nameof(LibraryChartRow.Title),
                    SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                    ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                        MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                    Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                    Reason = "catalog_membership_counts"
                }).WasCommitted);
                int initialCount = (filtered ? 1 : 2) + (includeBmson ? 1 : 0);
                Check(initialCount, 1 + (includeBmson ? 1 : 0));
                ChartFile modeTarget = library.CaptureNormalLibraryChartSnapshot().BmsRows.Single(chart => chart.Path == first.Path);
                foreach (int mode in new[] { 5, 48, 5, 24 })
                {
                    modeTarget = modeTarget with { Mode = mode };
                    gateway.UpsertSongs([modeTarget]);
                    Assert.IsTrue(catalog.ApplyCommittedChartUpsert([modeTarget], out _));
                    Deliver();
                    Check(initialCount - (mode == 5 ? 1 : 0), (mode == 5 && filtered ? 0 : 1) + (includeBmson ? 1 : 0));
                    CollectionAssert.AreEqual(mode == 5 ? new string[0] : new[] { "Keep A" },
                        table.Rows.Cast<LibraryChartRow>().Where(row => row.Chart.Path == first.Path).Select(row => row.Title).ToArray());
                }
                var originalRows = (ChartListVirtualView)table.Rows;
                ChartFile ownedFirst = library.CaptureNormalLibraryChartSnapshot().BmsRows.Single(chart => chart.Path == first.Path);
                var selected = (LibraryChartRow)originalRows[originalRows.IndexOfNormalToken(ownedFirst.Token)];
                table.SelectedIndex = originalRows.IndexOf(selected);
                ChartFile added = CreateChart("New", "c", "Keep C") with { Mode = 24 };
                gateway.UpsertSongs([added]);
                Assert.IsTrue(catalog.ApplyCommittedChartUpsert([added], out _));
                Deliver();
                added = library.CaptureNormalLibraryChartSnapshot().BmsRows.Single(chart => chart.Path == added.Path);
                Check(initialCount + 1, 2 + (includeBmson ? 1 : 0));
                added = Move(added, "New", "same-folder");
                Check(initialCount + 1, 2 + (includeBmson ? 1 : 0));
                added = Move(added, "Shared", "other-folder");
                Check(initialCount + 1, 1 + (includeBmson ? 1 : 0));
                ChartFile ownedBmson = library.CaptureNormalLibraryChartSnapshot().BmsonRows[0];
                ownedBmson = Move(ownedBmson, "Shared", "bmson-moved");
                Check(initialCount + 1, 1);
                Assert.AreSame(originalRows, table.Rows);
                Assert.AreSame(selected, table.Rows[table.SelectedIndex]);
                Assert.IsTrue(mutations.ApplyCatalogMutation(new(chartRemoveRequests: [OwnedChartRemoveRequest.FromChart(added)])).Applied);
                Deliver();
                Check(initialCount, 1);
                Assert.IsTrue(mutations.ApplyCatalogMutation(new(chartRemoveRequests: [OwnedChartRemoveRequest.FromChart(ownedFirst)])).Applied);
                Deliver();
                Check(initialCount - 1, !filtered || includeBmson ? 1 : 0);
                Assert.AreEqual(-1, table.SelectedIndex);
                Assert.IsTrue(mutations.ApplyCatalogMutation(new(chartRemoveRequests: [OwnedChartRemoveRequest.FromChart(ownedBmson)])).Applied);
                Deliver();
                Check(filtered ? 0 : 1, filtered ? 0 : 1);
            }
            finally
            {
                while (queue.Count > 0) { queue.Dequeue()(); }
                owner.StopAsync().GetAwaiter().GetResult();
                library.RequestShutdown("catalog_membership_counts_test");
            }
        });
    }

    /// <summary>
    /// 昇順・降順と列を切り替えながら所属・並べ替え値・題名・追加・削除・絞込みの適否を変え、行・順序・件数・フォルダ数が常に現在値から作り直した一覧と同じになることを確認します。
    /// 基準位置と列の値が変わらないフォルダ移動の後に旧い所属を使う誤り、題名を変えた置換の後に旧い題名順を使う誤り、切替後の差分適用の不整合、単純な反転による副キー・同値行の逆転を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SortSwitch_MatchesRebuiltListAcrossCatalogChanges(bool filtered)
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(path =>
        {
            string root = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
            ChartFile CreateChart(string name, string artist, string title, string folder, int mode = 24)
            {
                string directory = Path.Combine(root, folder);
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, name + ".bms");
                File.WriteAllText(file, "#PLAYER 1\r\n#TITLE " + title + "\r\n#ARTIST " + artist + "\r\n#GENRE " + name + "\r\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(file)) with { Mode = mode };
            }
            ChartFile[] charts =
            [
                CreateChart("P", "x", "T1", "F1"), CreateChart("Q", "x", "T1", "F1"), CreateChart("R", "y", "T2", "F2"),
                CreateChart("S", "y", "T0", "F2"), CreateChart("H", "m", "T3", "F4", mode: 5)
            ];
            var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), path);
            gateway.UpsertSongs(charts);
            var library = new TestBmsLibrary(databaseScope, path) { BmsCharts = charts };
            CatalogOwnedCollectionOwner catalog = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library);
            var mutations = new CatalogMutationOwner(catalog, gateway);
            var queue = new Queue<Action>();
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table), action => action(), new ActionQueueUiScheduler(queue.Enqueue));
            ChartModeFilter mode = filtered ? ChartModeFilter._24KEYS : ChartModeFilter.All;
            var filters = new ChartListFilterSnapshot(string.Empty, mode);
            owner.NormalLibraryRefreshApplied += (_, args) => owner.ApplyNotificationPresentation(library, args.NotificationBatch,
                MainViewUpdateMode.FullScanAllChartsFilterSelected, null, filters, false);
            void Deliver()
            {
                Task delivery = owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                while (queue.Count > 0) { queue.Dequeue()(); }
                delivery.GetAwaiter().GetResult();
            }
            ChartFile Current(string name) => library.CaptureNormalLibraryChartSnapshot().BmsRows.Single(chart => Path.GetFileNameWithoutExtension(chart.Path) == name);
            void Upsert(ChartFile value)
            {
                gateway.UpsertSongs([value]);
                Assert.IsTrue(catalog.ApplyCommittedChartUpsert([value], out _));
                Deliver();
            }
            void Move(string name, string folder)
            {
                ChartFile current = Current(name);
                string next = Path.Combine(root, folder, Path.GetFileName(current.Path));
                Directory.CreateDirectory(Path.Combine(root, folder));
                File.Move(current.Path, next);
                mutations.ApplyCatalogMutation(new(chartPathChanges: [new LibraryChartPathChange { Chart = current, OldPath = current.Path, NewPath = next }],
                    relocatedTextFlags: new Dictionary<string, int> { [next] = 0 }));
                Deliver();
            }
            void Show(System.ComponentModel.ListSortDirection direction, string column = nameof(LibraryChartRow.Artist)) => Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new()
            {
                Library = library,
                ModeFilter = mode,
                SortColumnName = column,
                SortDirection = direction,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                Reason = "sort_direction_toggle"
            }).WasCommitted);
            // (H) は絞込みで隠れている間だけ期待値から除きます。
            void Check(string expected, int folders, int filteredFolders)
            {
                string[] names = [.. expected.Split(',').Where(name => !filtered || name != "(H)").Select(name => name.Trim('(', ')'))];
                var rows = (ChartListVirtualView)table.Rows;
                Assert.AreEqual(names.Length, rows.RowCount);
                Assert.AreEqual(filtered ? filteredFolders : folders, rows.DistinctFolderCount);
                CollectionAssert.AreEqual(names.Select(name => Current(name).Path).ToArray(),
                    rows.Cast<LibraryChartRow>().Select(row => row.Chart.Path).ToArray());
            }
            const System.ComponentModel.ListSortDirection ascending = System.ComponentModel.ListSortDirection.Ascending;
            const System.ComponentModel.ListSortDirection descending = System.ComponentModel.ListSortDirection.Descending;
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Deliver();
                Show(ascending); Check("(H),P,Q,S,R", 3, 2);
                Show(descending); Check("S,R,P,Q,(H)", 3, 2);

                ChartFile before = Current("P");
                Move("P", "F3");
                CatalogChartCollectionSnapshot moved = library.CaptureNormalLibraryChartSnapshot();
                Assert.AreEqual("P", Path.GetFileNameWithoutExtension(moved.BmsRows[0].Path), "基準位置が変わらない移動で、所属だけの変化を確かめる前提です。");
                Assert.AreEqual(before.Artist, moved.BmsRows[0].Artist);
                Assert.AreNotEqual(before.Folder, moved.BmsRows[0].Folder);
                Check("S,R,P,Q,(H)", 4, 3);
                Show(ascending); Check("(H),P,Q,S,R", 4, 3);

                Upsert(Current("H") with { Artist = "z" }); Check("P,Q,S,R,(H)", 4, 3);
                Upsert(CreateChart("N", "w", "T4", "F5")); Check("N,P,Q,S,R,(H)", 5, 4);
                Assert.IsTrue(mutations.ApplyCatalogMutation(new(chartRemoveRequests: [OwnedChartRemoveRequest.FromChart(Current("Q"))])).Applied);
                Deliver(); Check("N,P,S,R,(H)", 4, 3);
                Move("P", "F2"); Check("N,P,S,R,(H)", 3, 2);
                Upsert(Current("S") with { Artist = "a" }); Check("S,N,P,R,(H)", 3, 2);
                Show(descending); Check("(H),R,P,N,S", 3, 2);
                Upsert(Current("H") with { Mode = 24 }); Check("H,R,P,N,S", 3, 3);
                Show(ascending); Check("S,N,P,R,H", 3, 3);

                // 全行の鍵盤構成が同じなので、modeの列の並びは題名だけで決まります。
                Show(ascending, nameof(LibraryChartRow.mode)); Check("S,P,R,H,N", 3, 3);
                Upsert(Current("P") with { Title = "T9", RawTitle = "T9" }); Check("S,R,H,N,P", 3, 3);
                Move("N", "F2"); Check("S,R,H,N,P", 2, 2);
                Show(descending, nameof(LibraryChartRow.mode)); Check("S,R,H,N,P", 2, 2);
                Show(ascending, nameof(LibraryChartRow.Title)); Check("S,R,H,N,P", 2, 2);
                Show(descending, nameof(LibraryChartRow.Title)); Check("P,N,H,R,S", 2, 2);
            }
            finally
            {
                while (queue.Count > 0) { queue.Dequeue()(); }
                owner.StopAsync().GetAwaiter().GetResult();
                library.RequestShutdown("sort_direction_toggle_test");
            }
        });
    }

    /// <summary>初回の実保守の文字コード再読解を同tokenの基本値・DB・集合版・温まったplaylist索引と接続済み一覧の順序・絞込みへ反映します。確定UTF-8の同値再スキャンは書込みも通知も発生させず、行・表示・版・索引を維持することを確認します。</summary>
    [TestMethod]
    public void MaintenanceMetadataChange_ReachesAttachedViewAndWarmPlaylistDeltaOnce()
    {
        WithTemporarySongDb(songDbPath => RunAsync(songDbPath).GetAwaiter().GetResult());

        static async Task RunAsync(string songDbPath)
        {
            var databaseScope = new ApplicationDatabaseScope();
            string root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            string firstPath = Path.Combine(root, "first.bms");
            string secondPath = Path.Combine(root, "second.bms");
            string backgroundPath = Path.Combine(root, "background.bms");
            File.WriteAllText(firstPath, "#PLAYER 1\r\n#TITLE Zあ\r\n#ARTIST 作者あ\r\n#GENRE genre\r\n", new System.Text.UTF8Encoding(false));
            File.WriteAllText(secondPath, "#PLAYER 1\r\n#TITLE Bあ\r\n#ARTIST 別作者あ\r\n#GENRE genre\r\n", new System.Text.UTF8Encoding(false));
            File.WriteAllText(backgroundPath, "#PLAYER 1\r\n#TITLE M before\r\n", System.Text.Encoding.ASCII);
            ChartFile first = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(firstPath)) with
            {
                Title = "A before",
                RawTitle = "A before",
                Artist = "old first",
                RawArtist = "old first"
            };
            ChartFile second = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(secondPath)) with
            {
                Title = "C before",
                RawTitle = "C before",
                Artist = "old second",
                RawArtist = "old second"
            };
            ChartFile background = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(backgroundPath));
            new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).UpsertSongs([first, second, background]);
            var library = new TestBmsLibrary(databaseScope, songDbPath) { BmsCharts = [first, second, background] };
            OwnedChartCollectionState collection = OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library).Collection;
            first = collection.ResolveCurrentChart(LibraryChartRef.FromPath(ChartFileKind.Bms, firstPath, null, null));
            second = collection.ResolveCurrentChart(LibraryChartRef.FromPath(ChartFileKind.Bms, secondPath, null, null));
            background = collection.ResolveCurrentChart(LibraryChartRef.FromPath(ChartFileKind.Bms, backgroundPath, null, null));
            var table = new MainChartListViewModel();
            using RegularChartListOwner receiver = CreateOwner(table, CreateWorkspaceForOwner(table));
            var request = new RegularVirtualNormalLibraryApplyRequest
            {
                Library = library,
                KeywordFilter = "before",
                ModeFilter = ChartModeFilter.All,
                SortColumnName = nameof(LibraryChartRow.Title),
                SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                Reason = "maintenance_metadata_connection"
            };
            var applied = new TaskCompletionSource<NormalLibraryRefreshNotificationBatch>(TaskCreationOptions.RunContinuationsAsynchronously);
            int appliedCount = 0;
            int rowsReplacing = 0;
            int displayRefreshes = 0;
            EventHandler replacingHandler = (_, _) => rowsReplacing++;
            EventHandler displayHandler = (_, _) => displayRefreshes++;
            EventHandler<NormalLibraryRefreshAppliedEventArgs> handler = (_, args) =>
            {
                appliedCount++;
                try
                {
                    MainViewRefreshAction action = receiver.ApplyNotificationPresentation(library, args.NotificationBatch,
                        MainViewUpdateMode.FullScanAllChartsFilterSelected, null, new ChartListFilterSnapshot(request.KeywordFilter, ChartModeFilter.All), false);
                    if (action == MainViewRefreshAction.Refresh)
                    {
                        request.Stopwatch = System.Diagnostics.Stopwatch.StartNew();
                        Assert.IsTrue(receiver.TryApplyVirtualNormalLibrary(request).WasCommitted);
                    }
                    applied.TrySetResult(args.NotificationBatch);
                }
                catch (Exception exception)
                {
                    applied.TrySetException(exception);
                }
            };
            Task<MaintenanceWorkflowResult>? operation = null;
            void AssertSavedMetadataAndEncoding()
            {
                using LR2SongDBExtended songDb = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songDbPath).OpenSongDbReadOnly();
                foreach ((string path, string title, string artist) in new[] { (firstPath, "Zあ", "作者あ"), (secondPath, "Bあ", "別作者あ") })
                {
                    LR2SongDB.song row = songDb.Query<LR2SongDB.song>("SELECT * FROM song WHERE path = ?", path).Single();
                    Assert.AreEqual(title, row.title);
                    Assert.AreEqual(artist, row.artist);
                    Assert.AreEqual("", row.subtitle);
                    Assert.AreEqual("", row.subartist);
                    Assert.AreEqual("genre", row.genre);
                    LR2SongDBExtended.maintenance maintenance = songDb.Query<LR2SongDBExtended.maintenance>("SELECT * FROM maintenance WHERE path = ?", path).Single();
                    Assert.AreEqual("utf-8", maintenance.encoding);
                    Assert.IsTrue(maintenance.is_encoding_fixed);
                }
            }
            try
            {
                receiver.AttachNormalLibraryRefreshSource(library);
                Assert.IsTrue(receiver.TryApplyVirtualNormalLibrary(request).WasCommitted);
                CollectionAssert.AreEqual(new[] { "A before", "C before", "M before" }, table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                receiver.NormalLibraryRefreshApplied += handler;
                table.RowsReplacing += replacingHandler;
                table.DisplayRefreshRequested += displayHandler;
                var storeWork = new List<string>();
                library.PlaylistLibraryResolveIndexStoreWorkObserver = storeWork.Add;
                PlaylistLibraryResolveIndexSnapshot beforeIndex = library.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out _, out _);
                CatalogReadSnapshot beforeRead = library.CaptureCatalogReadSnapshot([LibraryChartRef.FromChartFile(first)]);
                storeWork.Clear();
                int version = library.CatalogRevision;
                operation = Task.Run(() => library.RescanResourceHealthCharts([first, second]));
                MaintenanceWorkflowResult result = await operation;
                await receiver.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                Assert.IsTrue(applied.Task.IsCompleted, "初回の変更は配送終端までに一覧へ通知されます。");
                NormalLibraryRefreshNotificationBatch batch = await applied.Task;
                Assert.IsTrue(result.HasUpdates);
                Assert.AreEqual(2, result.ReloadedSongCount);
                Assert.AreEqual(1, appliedCount);
                Assert.AreEqual(version + 1, library.CatalogRevision);
                Assert.IsTrue(batch.HasEffect(LibraryChartRefreshEffects.SourceChanged));
                Assert.AreEqual(version + 1, batch.CatalogRevision);
                Assert.IsTrue(batch.ChangedCharts.Any(chart => chart.Token == first.Token));
                Assert.IsTrue(batch.ChangedCharts.Any(chart => chart.Token == second.Token));
                ChartFile currentFirst = collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(first));
                ChartFile currentSecond = collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(second));
                Assert.AreSame(first.Token, currentFirst.Token);
                Assert.AreSame(second.Token, currentSecond.Token);
                Assert.AreEqual("Zあ", currentFirst.Title);
                Assert.AreEqual("作者あ", currentFirst.Artist);
                Assert.AreEqual("Bあ", currentSecond.Title);
                Assert.AreEqual("別作者あ", currentSecond.Artist);
                Assert.AreEqual("utf-8", currentFirst.EncodingName);
                Assert.AreEqual("utf-8", currentSecond.EncodingName);
                Assert.IsTrue(currentFirst.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.IsTrue(currentSecond.ResourceHealthMaintenanceSnapshot.EncodingFixed);
                Assert.AreEqual("A before", first.Title);
                Assert.AreEqual("old second", second.Artist);
                Assert.AreSame(background, collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(background)));
                CollectionAssert.AreEqual(new[] { "M before" }, table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                PlaylistLibraryResolveIndexSnapshot afterIndex = library.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out bool cacheHit, out _);
                Assert.IsTrue(cacheHit);
                Assert.AreEqual("A before", beforeRead.Resolve(beforeIndex.ResolveChartForPlaylistHash(first.Md5, first.Sha256)).Title);
                Assert.AreEqual("Zあ", library.CaptureCatalogReadSnapshot([afterIndex.ResolveChartForPlaylistHash(first.Md5, first.Sha256)]).Resolve(afterIndex.ResolveChartForPlaylistHash(first.Md5, first.Sha256)).Title);
                Assert.AreEqual("Bあ", library.CaptureCatalogReadSnapshot([afterIndex.ResolveChartForPlaylistHash(second.Md5, second.Sha256)]).Resolve(afterIndex.ResolveChartForPlaylistHash(second.Md5, second.Sha256)).Title);
                Assert.IsFalse(storeWork.Contains("playlist_resolve_delta_apply"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_source_entry_visited"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_source_enumeration"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_full_root_enumeration"));
                AssertSavedMetadataAndEncoding();
                request.KeywordFilter = "";
                request.Stopwatch = System.Diagnostics.Stopwatch.StartNew();
                Assert.IsTrue(receiver.TryApplyVirtualNormalLibrary(request).WasCommitted);
                CollectionAssert.AreEqual(new[] { "Bあ", "M before", "Zあ" }, table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                BmsLibraryInitializationTestSupport.ExecuteSongDbFixtureTransaction(databaseScope, songDbPath, db =>
                {
                    foreach (string tableName in new[] { "song", "maintenance" })
                    {
                        foreach (string writeKind in new[] { "INSERT", "UPDATE", "DELETE" })
                        {
                            db.Execute($"CREATE TRIGGER reject_repeat_{tableName}_{writeKind} BEFORE {writeKind} ON {tableName} BEGIN SELECT RAISE(ABORT, 'unexpected same-value maintenance write'); END;");
                        }
                    }
                });
                int notificationVersion = library.NormalLibraryRefreshNotificationVersion;
                int appliedBeforeRepeat = appliedCount;
                int replacingBeforeRepeat = rowsReplacing;
                int displayBeforeRepeat = displayRefreshes;
                System.Collections.IList rowsBeforeRepeat = table.Rows;
                LibraryChartRow[] visibleRowsBeforeRepeat = table.Rows.Cast<LibraryChartRow>().ToArray();
                storeWork.Clear();
                operation = Task.Run(() => library.RescanResourceHealthCharts([currentFirst, currentSecond]));
                MaintenanceWorkflowResult repeated = await operation;
                // 同値なら通知自体がないので、発生しない通知Taskではなく既存配送の終端を待ちます。
                await receiver.DeliverPendingLibraryChangesAsync(library, CancellationToken.None);
                Assert.IsFalse(repeated.HasUpdates);
                Assert.AreEqual(0, repeated.ReloadedSongCount);
                Assert.AreEqual(0, repeated.SongMetadataUpdateCount);
                Assert.AreEqual(0, repeated.MaintenanceInfoUpsertCount);
                Assert.AreEqual(0, repeated.ChangedCharts.Count);
                Assert.AreEqual(version + 1, library.CatalogRevision);
                Assert.AreEqual(notificationVersion, library.NormalLibraryRefreshNotificationVersion);
                Assert.AreEqual(appliedBeforeRepeat, appliedCount);
                Assert.AreEqual(replacingBeforeRepeat, rowsReplacing);
                Assert.AreEqual(displayBeforeRepeat, displayRefreshes);
                foreach (ChartFile expected in new[] { currentFirst, currentSecond })
                {
                    ChartFile current = collection.ResolveCurrentChart(LibraryChartRef.FromChartFile(expected));
                    Assert.AreSame(expected.Token, current.Token);
                    Assert.AreEqual((expected.Title, expected.Subtitle, expected.Artist, expected.RawTitle, expected.RawSubtitle, expected.RawArtist, expected.Subartist, expected.Genre),
                        (current.Title, current.Subtitle, current.Artist, current.RawTitle, current.RawSubtitle, current.RawArtist, current.Subartist, current.Genre));
                    Assert.AreEqual(expected.EncodingName, current.EncodingName);
                    Assert.AreEqual(expected.ResourceHealthMaintenanceSnapshot, current.ResourceHealthMaintenanceSnapshot);
                }
                AssertSavedMetadataAndEncoding();
                Assert.AreSame(rowsBeforeRepeat, table.Rows);
                CollectionAssert.AreEqual(new[] { "Bあ", "M before", "Zあ" }, table.Rows.Cast<LibraryChartRow>().Select(row => row.Title).ToArray());
                for (int index = 0; index < visibleRowsBeforeRepeat.Length; index++) { Assert.AreSame(visibleRowsBeforeRepeat[index], table.Rows[index]); }
                PlaylistLibraryResolveIndexSnapshot repeatedIndex = library.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out bool repeatedCacheHit, out _);
                Assert.IsTrue(repeatedCacheHit);
                Assert.AreEqual("Zあ", library.CaptureCatalogReadSnapshot([repeatedIndex.ResolveChartForPlaylistHash(first.Md5, first.Sha256)]).Resolve(repeatedIndex.ResolveChartForPlaylistHash(first.Md5, first.Sha256)).Title);
                Assert.AreEqual("Bあ", library.CaptureCatalogReadSnapshot([repeatedIndex.ResolveChartForPlaylistHash(second.Md5, second.Sha256)]).Resolve(repeatedIndex.ResolveChartForPlaylistHash(second.Md5, second.Sha256)).Title);
                Assert.IsFalse(storeWork.Contains("playlist_resolve_delta_apply"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_source_entry_visited"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_source_enumeration"));
                Assert.IsFalse(storeWork.Contains("playlist_resolve_full_root_enumeration"));
            }
            finally
            {
                receiver.NormalLibraryRefreshApplied -= handler;
                table.RowsReplacing -= replacingHandler;
                table.DisplayRefreshRequested -= displayHandler;
                await receiver.StopAsync();
                library.PlaylistLibraryResolveIndexStoreWorkObserver = null;
                library.RequestShutdown("maintenance_metadata_connection_test");
                if (operation != null)
                {
                    await operation;
                }
            }
        }
    }

    /// <summary>表のsort・keyword・mode変更、別package、reset、情報不足を組み合わせ、現在表示へ影響する変更だけ再構築して不要再構築と必要更新漏れを検出します。</summary>
    [TestMethod]
    // 通常タイトル・別packageは表示のみ。path・keyword・mode・reset・情報不足は再構築します。
    [DataRow("Title", "", false, false, false, false, false)]
    [DataRow("path", "", false, false, false, false, true)]
    [DataRow("Title", "before", false, false, false, false, true)]
    [DataRow("Title", "", true, false, false, false, true)]
    [DataRow("Title", "", false, true, false, false, false)]
    [DataRow("Title", "", false, false, true, false, true)]
    [DataRow("Title", "", false, false, false, true, true)]
    public void InstalledBatch_ResolvesCurrentViewDependenciesOnce(string sort, string keyword,
        bool modeChanged, bool unrelatedPackage, bool reset, bool informationMissing, bool rebuild)
    {
        ChartFile before = ChartTestValues.Empty(ChartFileKind.Bms) with
        {
            Token = new OwnedChartToken(),
            Path = @"C:\before\chart.bms",
            Title = "A",
            Mode = 7,
            Md5 = new string('a', 32)
        };
        ChartFile current = before with { Path = @"C:\after\chart.bms", Mode = modeChanged ? 14 : 7 };
        var entry = PackageChartEntry.FromChart(current);
        var package = ChartPackage.FromChartEntries([entry]);
        ChartPackage selected = unrelatedPackage ? ChartPackage.FromChartEntries([PackageChartEntry.FromChart(before with { Token = new OwnedChartToken() })]) : package;
        var batch = new NormalLibraryRefreshNotificationBatch(1, 1,
            LibraryChartRefreshEffects.SourceChanged | LibraryChartRefreshEffects.WarningPresentationChanged
                | LibraryChartRefreshEffects.MaintenancePresentationChanged | LibraryChartRefreshEffects.InstallDestinationOverlayChanged,
            [], reset, changedCharts: [current],
            installedChartChanges: informationMissing ? [] : [new(entry, [package], before, current)]);
        MainViewRefreshAction action = MainViewRefreshDecisionService.BuildNotificationBatch(batch,
            MainViewUpdateMode.NewlyInstalledFolderSelected, selected, false, keyword,
            modeChanged ? ChartModeFilter._7KEYS : ChartModeFilter.All, sort, false);
        Assert.AreEqual(rebuild ? MainViewRefreshAction.Refresh : MainViewRefreshAction.RefreshDisplay, action);
    }

    /// <summary>導入済み項目の表示だけに影響する複数effectをまとめても行参照を保持して表示更新を一回だけ出し、重複更新と行再置換を検出します。</summary>
    [TestMethod]
    public void InstalledBatch_AllPresentationEffectsIssueOneDisplayRequestAndKeepRows()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(songDbPath =>
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table));
            ChartFile before = ChartTestValues.Empty(ChartFileKind.Bmson) with { Token = new OwnedChartToken(), Path = @"C:\before.bmson", Title = "A" };
            var entry = PackageChartEntry.FromChart(before);
            var package = ChartPackage.FromChartEntries([entry]);
            ChartFile current = before with { Path = @"C:\after.bmson" };
            entry.ApplyCurrentChart(current);
            IListRowsForNotification(table, entry);
            System.Collections.IList rows = table.Rows;
            int replacing = 0;
            int display = 0;
            table.RowsReplacing += (_, _) => replacing++;
            table.DisplayRefreshRequested += (_, _) => display++;
            var batch = new NormalLibraryRefreshNotificationBatch(1, 1,
                LibraryChartRefreshEffects.SourceChanged | LibraryChartRefreshEffects.WarningPresentationChanged
                    | LibraryChartRefreshEffects.MaintenancePresentationChanged | LibraryChartRefreshEffects.InstallDestinationOverlayChanged,
                [], false, changedCharts: [current], changedDetailMd5s: ["detail"],
                installedChartChanges: [new(entry, [package], before, current)]);
            Assert.AreEqual(MainViewRefreshAction.RefreshDisplay,
                owner.ApplyNotificationPresentation(library, batch, MainViewUpdateMode.NewlyInstalledFolderSelected,
                    package, ChartListFilterSnapshot.Default, false));
            Assert.AreSame(rows, table.Rows);
            Assert.AreEqual(0, replacing);
            Assert.AreEqual(1, display);
        });
    }

    private static void IListRowsForNotification(MainChartListViewModel table, PackageChartEntry entry)
    {
        table.ApplyRows(new MainChartListRowsApplyRequest
        {
            Rows = new System.Collections.Generic.List<LibraryChartRow> { LibraryChartRow.FromPackageChartEntry(entry) },
            ColumnsSettings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD),
            SelectionPolicy = MainChartListSelectionPolicy.Reset,
            Summary = MainChartListSummaryUpdate.NormalCounts(1, 1),
            Stopwatch = System.Diagnostics.Stopwatch.StartNew()
        });
    }

    /// <summary>保存済み順位を通常一覧の初回に表示し、順位workerによる追加・削除を対象行だけに通知します。対象行のローカル得点と無関係行を保持します。</summary>
    /// <remarks>既存Attachと部分一覧のfixtureを使い、投影値の条件網羅はChartListVirtualViewTestsとsort engineへ分担します。</remarks>
    [TestMethod]
    public void RankingCacheRefresh_AddsAndRemovesRankingOnlyOnMatchingRow()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(songDbPath =>
        {
            string root = Path.GetDirectoryName(songDbPath)!;
            string scorePath = ScoreSnapshotTestSupport.PrepareLr2ScorePath(root);
            const string affectedHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string unrelatedHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            using (LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(scorePath))
            {
                db.RunInTransaction(() =>
                {
                    db.CreateTable<LR2ScoreDB.player>();
                    db.CreateTable<LR2ScoreDB.score>();
                    db.Insert(new LR2ScoreDB.player { id = "row-score", irid = 123 });
                    db.Insert(new LR2ScoreDB.score { hash = affectedHash, perfect = 321, great = 45 });
                    db.Insert(new LR2ScoreDB.score { hash = unrelatedHash, perfect = 100, great = 20 });
                });
            }
            var options = new BmsLibraryOptionsSnapshot { OperationModeLR2DB = true, LR2RootPath = root, UpdateLr2IrRankingCacheOnStartup = true };
            var library = new TestBmsLibrary(databaseScope, songDbPath, null, scorePath, null, () => options,
                TestBmsFactory.IsolatedApplicationPaths);
            library.StartupBackgroundTaskScheduler = (_, _, _, _) => false;
            library.InitializeScoresOnly(null);
            var baseline = new DateTime(2026, 2, 3);
            ScoreSnapshotTestSupport.SaveRankings(databaseScope, songDbPath,
                [new LR2SongDBExtended.ir_data { hash = unrelatedHash, lr2id = 123, rank = 12, players_num = 100, lastupdate = baseline }]);
            ScoreSnapshotTestSupport.RefreshRankingsAsync(library).GetAwaiter().GetResult();
            library.BmsCharts =
            [
                CreateTestableBmsFile(Path.Combine(root, "affected.bms")) with { Title = "Affected" },
                CreateTestableBmsFile(Path.Combine(root, "unrelated.bms")) with { Title = "Unrelated", Md5 = unrelatedHash }
            ];
            var table = new MainChartListViewModel();
            using RegularChartListOwner owner = CreateOwner(table, CreateWorkspaceForOwner(table));
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new RegularVirtualNormalLibraryApplyRequest
                {
                    Library = library,
                    KeywordFilter = string.Empty,
                    ModeFilter = ChartModeFilter.All,
                    SortColumnName = nameof(LibraryChartRow.Title),
                    SortDirection = System.ComponentModel.ListSortDirection.Ascending,
                    ColumnSelection = new MainChartListColumnSelection(new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                        MainViewUpdateMode.FullScanAllChartsFilterSelected, System.Windows.Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                    Mode = MainViewUpdateMode.FullScanAllChartsFilterSelected,
                    Stopwatch = System.Diagnostics.Stopwatch.StartNew(),
                    Reason = "real_score_snapshot_connection"
                }).WasCommitted);
                LibraryChartRow[] rows = table.Rows.Cast<LibraryChartRow>().ToArray();
                Assert.AreEqual(2, rows.Length);
                LibraryChartRow affected = rows.Single(row => row.Title == "Affected");
                LibraryChartRow unrelated = rows.Single(row => row.Title == "Unrelated");
                int affectedNotifications = 0;
                int unrelatedNotifications = 0;
                affected.PropertyChanged += (_, _) => affectedNotifications++;
                unrelated.PropertyChanged += (_, _) => unrelatedNotifications++;
                Assert.IsNull(affected.ranking);
                Assert.AreEqual(12, unrelated.ranking);
                Assert.AreEqual(baseline, unrelated.rankingLastupdate);
                DateTime update = baseline.AddDays(1);
                ScoreSnapshotTestSupport.SaveRankings(databaseScope, songDbPath,
                    [new LR2SongDBExtended.ir_data { hash = affectedHash, lr2id = 123, rank = 7, players_num = 100, lastupdate = update }]);
                ScoreSnapshotTestSupport.RefreshRankingsAsync(library).GetAwaiter().GetResult();
                owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None).GetAwaiter().GetResult();
                Assert.AreEqual(7, affected.ranking);
                Assert.AreEqual(update, affected.rankingLastupdate);
                Assert.AreEqual(687, affected.score);
                Assert.IsTrue(affectedNotifications > 0);
                Assert.AreEqual(0, unrelatedNotifications);
                Assert.AreEqual(220, unrelated.score);

                using (LR2SongDBExtended db = databaseScope.OpenSongWrite(songDbPath))
                { db.Execute("DELETE FROM ir_data WHERE hash = ? AND lr2id = ?", affectedHash, 123); }
                int notificationsBeforeRemoval = affectedNotifications;
                ScoreSnapshotTestSupport.RefreshRankingsAsync(library).GetAwaiter().GetResult();
                owner.DeliverPendingLibraryChangesAsync(library, CancellationToken.None).GetAwaiter().GetResult();
                Assert.IsTrue(affectedNotifications > notificationsBeforeRemoval);
                Assert.IsNull(affected.ranking);
                Assert.IsNull(affected.rankingLastupdate);
                Assert.AreEqual(687, affected.score);
                Assert.AreEqual(0, unrelatedNotifications);
            }
            finally { library.RequestShutdown("row-score-fixture-cleanup"); }
        });
    }

    /// <summary>通知済みlibraryへ接続すると未適用変更へ一回追従して派生cacheを失効させ、同じ版の二重適用を検出します。</summary>
    [TestMethod]
    public void AttachNormalLibraryRefreshSource_CatchesUpOnceAndSuppressesDuplicate()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\catch-up.bms")];
            RegularChartListOwner owner = CreateOwner(new MainChartListViewModel(), CreateWorkspaceForOwner());
            RegularMaterializedChartListApplyResult materialized = owner.TryApplyMaterialized(
                CreateMaterializedApplyRequest(
                [
                    LibraryChartRow.FromChartFile(CreateSourceRow("Old", "old.bms").Chart)
                ]));
            Assert.IsTrue(materialized.WasCommitted);
            Assert.IsTrue(owner.HasFolderRows);
            var applied = new List<NormalLibraryRefreshAppliedEventArgs>();
            owner.NormalLibraryRefreshApplied += (_, args) => applied.Add(args);
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);

                Assert.AreEqual(1, applied.Count);
                Assert.IsTrue(applied[0].NotificationBatch.ResetsPriorNotifications);
                Assert.IsTrue(applied[0].NotificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged));
                Assert.IsTrue(owner.SourceGeneration > 0);
                Assert.AreEqual(
                    applied[0].NotificationBatch.HasEffect(LibraryChartRefreshEffects.WarningPresentationChanged),
                    owner.WarningGeneration > 0);
                Assert.AreEqual(
                    applied[0].NotificationBatch.HasEffect(LibraryChartRefreshEffects.InstallDestinationOverlayChanged)
                        && !applied[0].NotificationBatch.HasEffect(LibraryChartRefreshEffects.SourceChanged),
                    owner.InstallDestinationGeneration > 0);
                Assert.IsFalse(owner.HasFolderRows);
                Assert.AreEqual(1, applied.Count);
            }
            finally
            {
                owner.Dispose();
            }
        });
    }


    /// <summary>接続後の実保存行置換が一覧のreset通知へ一回届き、購読漏れと二重適用を検出します。</summary>
    [TestMethod]
    public void AttachedNormalLibraryRefreshSource_AppliesPublishedStorageReplacement()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            RegularChartListOwner owner = CreateOwner(new MainChartListViewModel(), CreateWorkspaceForOwner());
            using var applied = new ManualResetEventSlim();
            int appliedCount = 0;
            owner.NormalLibraryRefreshApplied += (_, args) =>
            {
                if (args.NotificationBatch.ResetsPriorNotifications)
                {
                    Interlocked.Increment(ref appliedCount);
                    applied.Set();
                }
            };
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);
                library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\published.bms")];

                applied.Wait();
                Assert.AreEqual(1, Volatile.Read(ref appliedCount));
            }
            finally
            {
                owner.Dispose();
            }
        });
    }


    /// <summary>通知callbackを保持して停止workerを開始しても、解放後は集合変更とStopAsyncの実Taskがどちらも終端し、通知が一回に収束することを確認します。</summary>
    /// <remarks>stopStartedはStopAsync呼出し前の合図であり、callback解放まで停止完了が待つ順序は検査しません。未実行通知の停止回収はStopAsync_QueuedNormalLibraryRefreshBecomesNoOpが分担します。</remarks>
    [TestMethod]
    public void StopAsync_DrainsInFlightNormalLibraryRefreshApplication()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            RegularChartListOwner owner = CreateOwner(new MainChartListViewModel(), CreateWorkspaceForOwner());
            owner.AttachNormalLibraryRefreshSource(library);
            using var applyEntered = new ManualResetEventSlim();
            using var releaseApply = new ManualResetEventSlim();
            using var stopStarted = new ManualResetEventSlim();
            using var stopCompleted = new ManualResetEventSlim();
            int appliedCount = 0;
            owner.NormalLibraryRefreshApplied += (_, args) =>
            {
                if (!args.NotificationBatch.ResetsPriorNotifications)
                {
                    return;
                }
                Interlocked.Increment(ref appliedCount);
                applyEntered.Set();
                releaseApply.Wait();
            };

            Task mutationTask = ConcurrencyProbe.StartDedicated(() =>
            {
                library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\in-flight.bms")];
            });
            Task? stopTask = null;
            try
            {
                applyEntered.Wait();
                stopTask = ConcurrencyProbe.StartDedicatedAsync(async delegate
                {
                    stopStarted.Set();
                    await owner.StopAsync();
                    stopCompleted.Set();
                });
                stopStarted.Wait();
                Assert.IsFalse(stopCompleted.IsSet);
                releaseApply.Set();
                Task.WaitAll(mutationTask, stopTask);
                Assert.AreEqual(1, Volatile.Read(ref appliedCount));
            }
            finally
            {
                releaseApply.Set();
                try
                {
                    mutationTask.GetAwaiter().GetResult();
                    stopTask?.GetAwaiter().GetResult();
                }
                finally
                {
                    owner.Dispose();
                }
            }
        });
    }


    /// <summary>接続時のcatch-upを注入execution laneに予約し、実行前は世代を変えず実行後に一回適用することで、呼出laneでの先行適用を検出します。</summary>
    [TestMethod]
    public void AttachedNormalLibraryRefreshSource_MarshalsApplyToExecutionLane()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\queued.bms")];
            var pendingActions = new Queue<Action>();
            RegularChartListOwner owner = CreateOwner(
                new MainChartListViewModel(),
                CreateWorkspaceForOwner(),
                action => action(),
                new ActionQueueUiScheduler(pendingActions.Enqueue));
            int appliedCount = 0;
            owner.NormalLibraryRefreshApplied += (_, _) => appliedCount++;
            try
            {
                owner.AttachNormalLibraryRefreshSource(library);

                Assert.AreEqual(1, pendingActions.Count);
                Assert.AreEqual(0, appliedCount);
                Assert.AreEqual(0L, owner.SourceGeneration);

                pendingActions.Dequeue()();

                Assert.AreEqual(1, appliedCount);
                Assert.IsTrue(owner.SourceGeneration > 0);
            }
            finally
            {
                owner.Dispose();
            }
        });
    }


    /// <summary>catalog writer保持中でも生産側がUI完了を待たず予約して戻り、guard解放後の一回の配送と捕捉が終端することを確認します。</summary>
    [TestMethod]
    public void AttachedNormalLibraryRefreshSource_QueuesUiDeliveryWhileCatalogWriterHeld()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(songDbPath =>
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            var queue = new Queue<Action>();
            using RegularChartListOwner owner = CreateOwner(new MainChartListViewModel(), CreateWorkspaceForOwner(),
                action => action(), new ActionQueueUiScheduler(queue.Enqueue));
            int applied = 0;
            owner.AttachNormalLibraryRefreshSource(library);
            // writerはreceiptを登録し、既存の公開口は登録済み通知の配送だけを起動する。
            OwnedChartCollectionTestSupport.GetOwnedCollectionOwner(library).ReplaceCharts(
                [CreateTestableBmsFile("C:\\Charts\\writer-held.bms")], []);
            owner.NormalLibraryRefreshApplied += (_, args) =>
            {
                if (args.NotificationBatch.ResetsPriorNotifications)
                {
                    library.CaptureNormalLibraryChartSnapshot();
                    applied++;
                }
            };
            Task? producer = null;
            try
            {
                using (GetCatalogStorageRowsWriteGate(library).GetWriterGuard())
                {
                    producer = ConcurrencyProbe.StartDedicated(() => PublishNormalLibraryRefreshResetNotification(library,
                        notifiesBmsFiles: true, notifiesBmsonSongs: false));
                    ConcurrencyProbe.AssertCompletesWhileHeld(
                        producer, "writer保持中でも通知の登録が完了します。");
                    Assert.AreEqual(0, applied);
                    Assert.AreEqual(1, queue.Count);
                }
                queue.Dequeue()();
                Assert.AreEqual(1, applied);
                Assert.AreEqual(0, queue.Count);
            }
            finally
            {
                while (queue.Count > 0) { queue.Dequeue()(); }
                if (producer != null) { producer.GetAwaiter().GetResult(); }
                owner.StopAsync().GetAwaiter().GetResult();
                library.RequestShutdown("catalog_writer_delivery_test");
            }
        });
    }


    /// <summary>未実行通知を持つ停止は予約処理の収束を待ち、実行された旧通知は世代も公開回数も変えず、停止後の状態更新を検出します。</summary>
    [TestMethod]
    public void StopAsync_QueuedNormalLibraryRefreshBecomesNoOp()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\queued-stop.bms")];
            var pendingActions = new Queue<Action>();
            RegularChartListOwner owner = CreateOwner(
                new MainChartListViewModel(),
                CreateWorkspaceForOwner(),
                action => action(),
                new ActionQueueUiScheduler(pendingActions.Enqueue));
            int appliedCount = 0;
            owner.NormalLibraryRefreshApplied += (_, _) => appliedCount++;

            owner.AttachNormalLibraryRefreshSource(library);
            Assert.AreEqual(1, pendingActions.Count);

            Task stopTask = owner.StopAsync();
            Assert.IsFalse(stopTask.IsCompleted);
            pendingActions.Dequeue()();
            stopTask.GetAwaiter().GetResult();

            Assert.AreEqual(0, appliedCount);
            Assert.AreEqual(0L, owner.SourceGeneration);
        });
    }


    /// <summary>受付済みでもexecution laneが取消した通知を停止が回収し、開始されない適用を無期限に待つ誤りを検出します。</summary>
    [TestMethod]
    public void StopAsync_AcceptedButAbortedNormalLibraryRefreshDoesNotHang()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath)
            {
                BmsCharts = [CreateTestableBmsFile("C:\\Charts\\aborted-refresh.bms")]
            };
            using RegularChartListOwner owner = CreateOwner(
                new MainChartListViewModel(),
                CreateWorkspaceForOwner(),
                action => action(),
                new AbortingUiScheduler());

            owner.AttachNormalLibraryRefreshSource(library);

            owner.StopAsync().Wait();
        });
    }


    /// <summary>通知subscriberの例外後にも次の実保存行置換を一回適用し、失敗した版で受付を閉じたままにする誤りを検出します。</summary>
    [TestMethod]
    public void AttachedNormalLibraryRefreshSource_ApplyFailureDoesNotBlockLaterVersion()
    {
        var databaseScope = new ApplicationDatabaseScope();
        WithTemporarySongDb(delegate (string songDbPath)
        {
            var library = new TestBmsLibrary(databaseScope, songDbPath);
            using RegularChartListOwner owner = CreateOwner(
                new MainChartListViewModel(),
                CreateWorkspaceForOwner());
            owner.AttachNormalLibraryRefreshSource(library);
            EventHandler<NormalLibraryRefreshAppliedEventArgs> failingHandler =
                (_, _) => throw new InvalidOperationException("injected refresh apply failure");
            owner.NormalLibraryRefreshApplied += failingHandler;

            library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\failed-refresh.bms")];
            owner.NormalLibraryRefreshApplied -= failingHandler;

            int appliedCount = 0;
            owner.NormalLibraryRefreshApplied += (_, args) =>
            {
                if (args.NotificationBatch.ResetsPriorNotifications)
                {
                    appliedCount++;
                }
            };
            library.BmsCharts = [CreateTestableBmsFile("C:\\Charts\\recovered-refresh.bms")];

            Assert.AreEqual(1, appliedCount);
        });
    }

}
