using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.RegularChartListOwnerTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>通常カタログを使う未登録一覧の候補抽出と差分反映を検証します。</summary>
[TestClass]
public sealed class ScoreViewerUnregisteredChartListTests
{
    private const MainViewUpdateMode ViewMode = MainViewUpdateMode.ScoreViewerUnregisteredFilterSelected;

    /// <summary>有効な所持BMSを同一MD5の別パスも含めて並べ、BMSON・保留・無効MD5・公開済み・起動中の登録済み・読込み直した永続除外の同一MD5全行を外します。ファイル未作成の所持行も使い、表示前の実在検査と行VM生成を検出します。</summary>
    [TestMethod]
    public void UnregisteredView_IncludesOwnedBmsPathsWithValidUnregisteredMd5()
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new Fixture(path);
            ChartFile first = fixture.Chart("A first", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            ChartFile second = fixture.Chart("B same hash", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
            ChartFile independent = fixture.Chart("C another hash", Hash(1));
            ChartFile onPublicList = fixture.Chart("D public", "dddddddddddddddddddddddddddddddd");
            ChartFile registered = fixture.Chart("E registered", Hash(2));
            ChartFile excluded = fixture.Chart("F excluded", Hash(3));
            ChartFile excludedCopy = fixture.Chart("F same hash also excluded", excluded.Md5);
            ChartFile missingMd5 = fixture.Chart("G missing MD5", string.Empty) with { Sha256 = new string('a', 64) };
            ChartFile invalidMd5 = fixture.Chart("H invalid MD5", new string('z', 32));
            ChartFile bmson = fixture.Chart("I BMSON", Hash(4), ChartFileKind.Bmson);
            ChartFile pending = fixture.Chart("J pending", Hash(5));

            File.WriteAllText(fixture.ExclusionsPath, excluded.Md5 + "\tInvalidBms\n");
            fixture.Catalogue.LoadExclusions();
            fixture.Catalogue.PublishPublicHashes(new[] { onPublicList.Md5.ToUpperInvariant() }.ToFrozenSet(StringComparer.OrdinalIgnoreCase));
            fixture.Catalogue.Record(registered.Md5);
            fixture.Library.BmsCharts = [invalidMd5, independent, missingMd5, second, registered, excluded, onPublicList, excludedCopy, first];
            fixture.Library.BmsonCharts = [bmson];
            fixture.Library.ChartPackagesPending = [ChartPackageTestExtensions.CreatePackage(pending)];
            fixture.Attach();

            ChartListVirtualView view = fixture.Build();

            AssertOrder(view, [first, second, independent]);
            Assert.IsFalse(File.Exists(first.Path), "実在を検査した場合は表示対象から落ちる所持行です。");
            Assert.AreEqual(0, view.RealizedRowCount);
        });
    }

    /// <summary>登録済みになった同一MD5の二行、永続除外になった一行、実削除した所持一行を局所的に外します。構築中に確定する場合は採用前に同じ差分を反映し、無関係行の再投影・順序の再構築・未描画行のVM生成を検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UnregisteredView_PatchesRegisteredAndRemovedPathsWithoutRebuildingOrder(bool duringBuild)
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new Fixture(path);
            ChartFile[] background = Enumerable.Range(0, 48)
                .Select(index => fixture.Chart("Background " + index.ToString("D2"), Hash(index + 1)))
                .ToArray();
            ChartFile registered = fixture.Chart("Remove registered", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            ChartFile sameHash = fixture.Chart("Remove same hash", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
            ChartFile excluded = fixture.Chart("Remove excluded", Hash(100));
            string deletedPath = Path.ChangeExtension(path, ".bms");
            File.WriteAllText(deletedPath, "#PLAYER 1\n#TITLE Remove owned\n#BPM 120\n#00111:01\n");
            ChartFile deleted = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(deletedPath));
            new BmsLibraryDbGateway(fixture.Library.DatabaseScope, new BmsDatabaseLoadOptions(true, true, true), path).UpsertSongs([deleted]);
            fixture.Library.BmsCharts = [registered, deleted, .. background.Reverse(), sameHash, excluded];
            fixture.Attach();

            ChartListVirtualView applied = fixture.Build();
            Assert.AreEqual(background.Length + 4, applied.Count);
            var retainedRow = (LibraryChartRow)applied[0];
            Assert.AreEqual(background[0].Path, retainedRow.Chart.Path);
            int initialBuffers = 0;
            var work = new Dictionary<string, int>();
            fixture.Table.RowProjection.NormalInputWorkObserver = (kind, count) =>
            {
                if (duringBuild && initialBuffers == 0)
                {
                    if (kind == "order_buffer")
                    {
                        // 初期順序へ旧候補が揃い、採用処理へ進む前に両方の変更を確定します。
                        initialBuffers++;
                        Assert.AreEqual(background.Length + 4, count);
                        ChangeMembership();
                    }
                    return;
                }
                work[kind] = work.GetValueOrDefault(kind) + count;
            };

            if (duringBuild)
            {
                ChartListVirtualView adopted = fixture.Build();
                Assert.AreEqual(1, initialBuffers);
                Assert.AreNotSame(applied, adopted);
                AssertOrder(adopted, background);
                Assert.AreEqual(0, adopted.RealizedRowCount);
            }
            else
            {
                ChangeMembership();
            }

            Assert.AreEqual(0, work.GetValueOrDefault("order_buffer"));
            Assert.AreEqual(0, work.GetValueOrDefault("projection_buffer"));
            Assert.IsTrue(work.GetValueOrDefault("projection") <= 4, "背景の譜面を再投影しません。");
            Assert.IsTrue(work.GetValueOrDefault("source_visit") <= 12, "局所変更は同じMD5の別パスを含む対象行に限ります。");
            Assert.IsTrue(work.GetValueOrDefault("hash_dependency_visit") <= 4, "背景の譜面をhash索引へ登録し直しません。");
            Assert.IsTrue(work.GetValueOrDefault("order_key") <= 4, "背景の譜面から並べ替えキーを再取得しません。");

            void ChangeMembership()
            {
                fixture.Catalogue.Record(registered.Md5);
                fixture.Catalogue.Record(excluded.Md5, ScoreViewerExclusionReason.InvalidBms);
                ChartFile current = fixture.Library.BmsCharts.Single(chart => chart.Path == deleted.Path);
                LibraryChartRemovalOutcome removal = fixture.Library.RemoveLibraryCharts(
                    fixture.Library.PrepareLibraryChartRemoval([LibraryChartRef.FromChartFile(current)]),
                    sendToRecycleBin: false, approvedWholeFolderDeletePaths: [], notices: new LibraryOperationNotices());
                Assert.IsFalse(removal.HasError, removal.RequiredFailure?.ToString());
                Assert.IsTrue(removal.CatalogDurable);
                fixture.DeliverLibraryChanges();
                Assert.AreSame(applied, fixture.Table.Rows);
                AssertOrder(applied, background);
                Assert.AreEqual(1, applied.RealizedRowCount);
                Assert.AreSame(retainedRow, applied[0]);
            }
        });
    }

    private static string Hash(int value) => value.ToString("x32");

    private static void AssertOrder(ChartListVirtualView view, IReadOnlyList<ChartFile> expected)
    {
        CatalogChartCollectionSnapshot snapshot = view.NormalInput.Snapshot;
        string[] paths = Enumerable.Range(0, view.Count).Select(index =>
        {
            Assert.IsTrue(snapshot.TryGetChart(view.GetNormalTokenAt(index), out ChartFile chart, out _));
            return chart.Path;
        }).ToArray();
        CollectionAssert.AreEqual(expected.Select(chart => chart.Path).ToArray(), paths);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root;
        private readonly RegularChartListOwner owner;
        private readonly ScoreViewerRegistrationWorkflowOwner registration;

        internal Fixture(string songDbPath)
        {
            root = Path.GetDirectoryName(songDbPath) ?? throw new InvalidOperationException();
            ExclusionsPath = Path.Combine(root, "exclusions.tsv");
            Catalogue = new ScoreViewerRegistrationCatalogue(ExclusionsPath);
            Library = new TestBmsLibrary(new ApplicationDatabaseScope(), songDbPath);
            var synchronizer = new ChartFileOperationSynchronizer();
            var shell = new PendingPackageWorkflowOwnerTestSupport.TestExternalShellGateway(_ => new(), _ => new());
            var interaction = new WpfScoreViewerRegistrationInteraction((_, _) => { }, shell, new TestUiDialogService());
            registration = new ScoreViewerRegistrationWorkflowOwner(
                new UnusedScoreViewerGateway(), interaction, () => false, (_, _) => { }, synchronizer, Catalogue);
            owner = new RegularChartListOwner(
                Table, CreateWorkspaceForOwner(Table), _ => { }, action => action(), _ => { },
                CreatePendingPackageWorkflowOwner(), synchronizer, new ChartMutationActivityOwner(),
                new NoOpChartMutationPlaybackPort(), new TestUiScheduler(() => null), scoreViewerRegistration: registration);
        }

        internal string ExclusionsPath { get; }
        internal ScoreViewerRegistrationCatalogue Catalogue { get; }
        internal TestBmsLibrary Library { get; }
        internal MainChartListViewModel Table { get; } = new();

        internal ChartFile Chart(string title, string md5, ChartFileKind kind = ChartFileKind.Bms) =>
            ChartTestValues.Empty(kind) with
            {
                Path = Path.Combine(root, title + (kind == ChartFileKind.Bms ? ".bms" : ".bmson")),
                Title = title,
                RawTitle = title,
                Md5 = md5,
            };

        internal void Attach()
        {
            owner.AttachNormalLibraryRefreshSource(Library);
            DeliverLibraryChanges();
        }

        internal void DeliverLibraryChanges() =>
            owner.DeliverPendingLibraryChangesAsync(Library, CancellationToken.None).GetAwaiter().GetResult();

        internal ChartListVirtualView Build()
        {
            Assert.IsTrue(owner.TryApplyVirtualNormalLibrary(new()
            {
                Library = Library,
                IncludeBmsonRows = true,
                ScoreViewerCatalogue = Catalogue,
                ModeFilter = ChartModeFilter.All,
                SortColumnName = nameof(LibraryChartRow.Title),
                SortDirection = ListSortDirection.Ascending,
                ColumnSelection = new MainChartListColumnSelection(
                    new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD), false, 0,
                    ViewMode, Visibility.Collapsed, new PlaylistSummaryColumnSettings()),
                Mode = ViewMode,
                Stopwatch = Stopwatch.StartNew(),
            }).WasCommitted);
            return (ChartListVirtualView)Table.Rows;
        }

        public void Dispose()
        {
            Table.RowProjection.NormalInputWorkObserver = null;
            registration.CloseAdmission();
            owner.StopAsync().GetAwaiter().GetResult();
            registration.WaitForIdleAsync().GetAwaiter().GetResult();
            owner.Dispose();
            Library.RequestShutdown("score_viewer_unregistered_chart_list_test");
        }
    }

    private sealed class UnusedScoreViewerGateway : IScoreViewerRegistrationGateway
    {
        public Task<FrozenSet<string>> GetPublicHashesAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();
        public ScoreViewerChartStatus QueryStatus(string hash) => throw new InvalidOperationException();
        public ScoreViewerUploadResponse Upload(string path) => throw new InvalidOperationException();
    }
}
