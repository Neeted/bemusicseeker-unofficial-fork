using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.RegularChartListOwnerTestSupport;
using static BeMusicSeeker.TestSupport.Components.RegularChartRefreshViewTestFixture;

namespace BeMusicSeeker.Tests;

public sealed partial class RegularChartNormalLibraryRefreshTests
{
    /// <summary>
    /// 保証：全置換の後、通常一覧の再表示が済む前に警告と参照の変更が続けて届いても、どの配送も成功し、
    /// 再表示後の一覧は全置換後の所属と最新の警告・参照を示して、その後の変更も同じ一覧へ局所反映する。
    /// 旧い一覧へ当てられない差分を配送の失敗にする誤りと、旧い入力を次の一覧へ再利用する誤りを検出する。
    /// </summary>
    /// <remarks>このfixtureは再表示の通知を購読しないため、再表示前の状態をテスト側の要求まで保てます。所属は件数を変えずに一件を入れ替えます。</remarks>
    /// <param name="timing">後続の変更が届く時機。before_redisplay は全置換の配送後、switched_away は再表示の前に対象集合の一覧へ切り替えた場合、rebuilt_first は全置換の確定後・配送前に一覧を作った場合、during_adoption は再表示の行差し替えの途中。</param>
    [TestMethod]
    [DataRow("before_redisplay")]
    [DataRow("switched_away")]
    [DataRow("rebuilt_first")]
    [DataRow("during_adoption")]
    public void FullReplacement_FollowingChangesAreDeliveredAndRedisplayIsCurrent(string timing)
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            ChartFile[] before = [.. fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows];
            BMSTable table = new() { symbol = "OLD", name = "Ready" };
            fixture.Library.PublishPlaylistReferenceTables([ReferenceTable(table, before[0])], []);
            DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
            Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty));
            ReplaceLastChart(fixture, path, before);

            void ChangeCatalog() => fixture.Library.SearchDuplicateChartGroups();
            void ChangeReference(string symbol) => fixture.Library.ApplyPlaylistReferenceEntryCommits([], [new(table, symbol, "Ready", 0, 0)]);
            switch (timing)
            {
                case "before_redisplay":
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    ChangeCatalog();
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    ChangeReference("NEW");
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty));
                    break;
                case "switched_away":
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    ChangeReference("MID");
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    Assert.IsTrue(BuildReferenceView(fixture, subset: true, string.Empty));
                    ChangeCatalog();
                    ChangeReference("NEW");
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty));
                    break;
                case "rebuilt_first":
                    Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty));
                    ChartListVirtualView rebuilt = fixture.View;
                    ChangeCatalog();
                    ChangeReference("MID");
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    ChangeReference("NEW");
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    Assert.AreSame(rebuilt, fixture.Table.Rows, "全置換後の入力で作った一覧は、再表示を待つ旧い一覧として扱いません。");
                    break;
                default:
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    bool changed = false;
                    void ChangeOnce(object? sender, EventArgs args)
                    {
                        if (changed) { return; }
                        changed = true;
                        ChangeCatalog();
                        ChangeReference("NEW");
                        DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                    }
                    fixture.Table.RowsReplacing += ChangeOnce;
                    try { Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty)); }
                    finally { fixture.Table.RowsReplacing -= ChangeOnce; }
                    Assert.IsTrue(changed);
                    break;
            }

            AssertCurrent("NEW");
            ChartListVirtualView current = fixture.View;
            ChangeReference("LAST");
            DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
            Assert.AreSame(current, fixture.Table.Rows);
            AssertCurrent("LAST");

            void AssertCurrent(string symbol)
            {
                var rows = fixture.Table.Rows.Cast<LibraryChartRow>().ToDictionary(row => row.Title);
                CollectionAssert.AreEquivalent(new[] { "A", "B", "N" }, rows.Keys.ToArray());
                Assert.AreEqual(symbol, rows["A"].RefTablesSymbols);
                Assert.AreEqual(fixture.Library.CatalogRevision, fixture.View.NormalInput.Snapshot.CatalogRevision);
                Assert.AreEqual(fixture.Library.CapturePlaylistReferenceReadSnapshot([]).Revision, fixture.View.ReferencePosition);
                foreach (ChartFile chart in fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows)
                {
                    Assert.IsTrue(fixture.View.NormalInput.Snapshot.TryGetChart(chart.Token, out ChartFile displayed, out _));
                    Assert.AreEqual(chart.Title != "A", displayed.Warnings.Any(warning => warning.Kind == ChartWarningKind.DuplicateChart), chart.Title);
                }
            }
        });
    }

    /// <summary>
    /// 保証：全置換と同じまとまりで届いた参照の変更を、表示が続く対象集合へ反映し、次の参照の変更の配送も成功する。
    /// 参照の変更を全置換とともに捨て、以後の範囲がつながらなくなる誤りを検出する。
    /// </summary>
    [TestMethod]
    public void FullReplacement_ReferenceChangeInSameBatchReachesDisplayedSubset()
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            ChartFile[] before = [.. fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows];
            BMSTable table = new() { symbol = "OLD", name = "Ready" };
            fixture.Library.PublishPlaylistReferenceTables([ReferenceTable(table, before[0])], []);
            DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
            Assert.IsTrue(BuildReferenceView(fixture, subset: true, string.Empty));
            ChartListVirtualView rows = fixture.View;
            ReplaceLastChart(fixture, path, before);
            foreach (string symbol in new[] { "MID", "NEW" })
            {
                fixture.Library.ApplyPlaylistReferenceEntryCommits([], [new(table, symbol, "Ready", 0, 0)]);
                DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                Assert.AreSame(rows, fixture.Table.Rows);
                Assert.AreEqual(symbol, rows.Cast<LibraryChartRow>().Single(row => row.Title == "A").RefTablesSymbols);
            }
        });
    }

    /// <summary>
    /// 保証：一覧の初回の参照捕捉中に、全置換と参照の変更が一つのまとまりで届き、さらに参照の変更が続いても、
    /// どの配送も成功し、次の要求までに一覧が全置換後の所属と最新の参照になる。
    /// 構築中の要求へ参照の変更を渡さない誤りと、全置換前の入力を採用する誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FullReplacement_DuringInitialCaptureConvergesToCurrentReferences(bool subset)
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            ChartFile[] before = [.. fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows];
            BMSTable table = new() { symbol = "OLD", name = "Ready" };
            fixture.Library.PublishPlaylistReferenceTables([ReferenceTable(table, before[0])], []);
            DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
            bool captured = false;
            fixture.Table.RowProjection.NormalInputWorkObserver = (kind, _) =>
            {
                if (kind != "reference_capture" || captured) { return; }
                captured = true;
                ReplaceLastChart(fixture, path, before);
                foreach (string symbol in new[] { "MID", "NEW" })
                {
                    fixture.Library.ApplyPlaylistReferenceEntryCommits([], [new(table, symbol, "Ready", 0, 0)]);
                    DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
                }
            };
            try { _ = BuildReferenceView(fixture, subset, string.Empty); }
            finally { fixture.Table.RowProjection.NormalInputWorkObserver = null; }
            Assert.IsTrue(captured);
            Assert.IsTrue(BuildReferenceView(fixture, subset, string.Empty));
            var rows = fixture.Table.Rows.Cast<LibraryChartRow>().ToDictionary(row => row.Title);
            CollectionAssert.AreEquivalent(new[] { "A", "B", "N" }, rows.Keys.ToArray());
            Assert.AreEqual("NEW", rows["A"].RefTablesSymbols);
            Assert.AreEqual(fixture.Library.CapturePlaylistReferenceReadSnapshot([]).Revision, fixture.View.ReferencePosition);
        });
    }

    /// <summary>
    /// 保証：全置換を伴わずに参照またはカタログの確定結果が一つ欠けた場合は、次の確定の配送を失敗にする。
    /// 再表示を待つ一覧の扱いを広げて、差分の欠落まで成功にする誤りを検出する。
    /// </summary>
    /// <param name="catalog">カタログの確定を欠落させるか。falseなら参照の確定を欠落させる。</param>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MissingCommitWithoutFullReplacement_FailsDelivery(bool catalog)
    {
        WithTemporarySongDb(path =>
        {
            using var fixture = new RegularScoreDeliveryTestFixture(path);
            ChartFile[] charts = [.. fixture.Library.CaptureNormalLibraryChartSnapshot().BmsRows];
            BMSTable table = new() { symbol = "OLD", name = "Ready" };
            fixture.Library.PublishPlaylistReferenceTables([ReferenceTable(table, charts[0])], []);
            DeliverReferencesAsync(fixture).GetAwaiter().GetResult();
            Assert.IsTrue(BuildReferenceView(fixture, subset: false, string.Empty));

            Commit(first: true);
            // 処理済みとして読み取られた通知は登録側から消えるため、この確定結果だけが配送から欠ける。
            _ = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(fixture.Library.NormalLibraryRefreshNotificationVersion);
            Commit(first: false);
            Assert.ThrowsExactly<InvalidOperationException>(() => DeliverReferencesAsync(fixture).GetAwaiter().GetResult());

            void Commit(bool first)
            {
                if (!catalog)
                {
                    fixture.Library.ApplyPlaylistReferenceEntryCommits([], [new(table, first ? "LOST" : "NEXT", "Ready", 0, 0)]);
                    return;
                }
                int notification = fixture.Library.NormalLibraryRefreshNotificationVersion;
                int revision = fixture.Library.CatalogRevision;
                fixture.Library.SetChartResourceWarningsIgnored([charts[0]], unset: !first);
                CatalogCommitReceipt commit = fixture.Library.GetNormalLibraryRefreshNotificationsAfter(notification).CatalogCommits.Single();
                Assert.IsFalse(commit.IsFullReplacement);
                Assert.AreEqual(revision, commit.BaseRevision);
                Assert.IsTrue(commit.Revision > revision);
            }
        });
    }
    /// <summary>件数を変えずに末尾の一件を別の譜面へ入れ替える全置換です。新しい譜面はBと同じMD5を持ち、重複の警告の対象になります。</summary>
    private static void ReplaceLastChart(RegularScoreDeliveryTestFixture fixture, string songDb, ChartFile[] before)
    {
        string added = Path.Combine(Path.GetDirectoryName(songDb) ?? throw new AssertFailedException(), "replacement", "n.bms");
        fixture.Library.BmsCharts = [before[0], before[1], CreateTestableBmsFile(added) with { Md5 = before[1].Md5, Title = "N" }];
    }
}
