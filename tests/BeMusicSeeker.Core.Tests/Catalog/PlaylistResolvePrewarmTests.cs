using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaylistResolvePrewarmTests
{
    /// <summary>
    /// 候補捕捉後の変更・全置換では古い構築結果を破棄し、同期構築一回だけで変更後の代表と候補順を得る。
    /// 同じ版の明示置換の失効漏れ、置換未要求での不要な失効、先行した通常取得の上書きも検出する。
    /// </summary>
    [TestMethod]
    [DataRow("remove", 1)]
    [DataRow("move", 1)]
    [DataRow("digest", 1)]
    [DataRow("replace", 1)]
    [DataRow("same", 1)]
    [DataRow("empty", 1)]
    [DataRow("none", 0)]
    [DataRow("sync", 0)]
    public async Task Prewarm_UsesCurrentCandidatesAtPublication(string change, int expectedRetries)
    {
        var owner = new CatalogOwnedCollectionOwner();
        ChartFile first = ChartTestValues.Empty() with { Token = new OwnedChartToken(), Path = @"C:\Library\a.bms", Md5 = new string('a', 32) };
        ChartFile second = first with { Token = new OwnedChartToken(), Path = @"C:\Library\b.bms" };
        ChartFile replacement = first with { Token = new OwnedChartToken() };
        string changedMd5 = new('b', 32);
        owner.ReplaceCharts(change == "empty" ? [] : [first, second], []);
        int revision = owner.CatalogRevision;
        Assert.AreEqual(change == "empty" ? 0 : 2, owner.BmsRows.Count);
        Assert.IsFalse(owner.IsPlaylistLibraryResolveIndexWarm());

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int captures = 0, builds = 0;
        owner.PlaylistLibraryResolveIndexStoreWorkObserver = phase =>
        {
            if (phase == "playlist_resolve_source_enumeration") { Interlocked.Increment(ref captures); }
            if (phase == "playlist_resolve_full_root_enumeration" && Interlocked.Increment(ref builds) == 1)
            {
                entered.Set();
                release.Wait();
            }
        };
        bool reused = false;
        int retries = -1;
        Task<PlaylistLibraryResolveIndexSnapshot> preparation = ConcurrencyProbe.StartDedicated(() =>
            owner.PrewarmPlaylistLibraryResolveIndex(CancellationToken.None, out reused, out retries));
        Task writer = Task.CompletedTask;
        PlaylistLibraryResolveIndexSnapshot? installed = null;
        try
        {
            ConcurrencyProbe.WaitForSignal(entered, preparation, "候補表の構築");
            writer = ConcurrencyProbe.StartDedicated(() =>
            {
                switch (change)
                {
                    case "remove":
                    case "sync":
                        owner.ApplyMutation([OwnedChartRemoveRequest.FromChart(first)], []);
                        break;
                    case "move":
                        owner.ApplyMutation([], [new LibraryChartPathChange
                        {
                            Chart = first, OldPath = first.Path, NewPath = @"C:\Library\z.bms"
                        }]);
                        break;
                    case "digest":
                        owner.CommitCurrentValues([first], (current, _) => current with { Md5 = changedMd5 });
                        break;
                    case "replace": owner.ReplaceCharts([replacement], []); break;
                    case "same": owner.ReplaceCharts([first, second], []); break;
                    case "empty": owner.ReplaceCharts([], []); break;
                    case "none": owner.ReplaceCharts([], [], false, false); break;
                    default: Assert.Fail(change); break;
                }
                Assert.IsFalse(owner.IsPlaylistLibraryResolveIndexWarm());
                if (change == "sync")
                {
                    installed = owner.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out bool hit, out _);
                    Assert.IsFalse(hit);
                }
            });
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(writer, change, preparation);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(preparation, writer);
        }

        PlaylistLibraryResolveIndexSnapshot result = await preparation;
        Assert.AreEqual(change == "sync", reused);
        if (change == "sync") { Assert.AreSame(installed, result); }
        Assert.AreEqual(expectedRetries, retries);
        Assert.AreEqual(revision + (change is "same" or "empty" or "none" ? 0 : 1), result.CatalogRevision);
        Assert.AreEqual(owner.CatalogRevision, result.CatalogRevision);
        Assert.AreSame(result, owner.GetPlaylistLibraryResolveIndexSnapshot(CancellationToken.None, out bool cached, out _));
        Assert.IsTrue(cached);
        Assert.AreEqual(1 + expectedRetries + (change == "sync" ? 1 : 0), captures);
        Assert.AreEqual(captures, builds);
        OwnedChartToken[] expected = change switch
        {
            "remove" or "digest" or "sync" => [second.Token],
            "move" => [second.Token, first.Token],
            "replace" => [replacement.Token],
            "empty" => [],
            _ => [first.Token, second.Token]
        };
        CollectionAssert.AreEqual(expected, result.GetMd5Candidates(first.Md5).Select(chart => chart.Token).ToArray());
        Assert.AreSame(expected.FirstOrDefault(), result.ResolveChartForPlaylistHash(first.Md5, null)?.Token);
        if (change == "digest") { Assert.AreSame(first.Token, result.ResolveChartForPlaylistHash(changedMd5, null).Token); }
        if (change == "move") { Assert.AreEqual(@"C:\Library\z.bms", result.GetMd5Candidates(first.Md5)[1].Path); }
    }

    /// <summary>所属表と候補表を作り終えた時点の取消・例外では索引を公開せず、次の準備で一度だけ構築する。設置直前の取消漏れを検出する。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Prewarm_FailureBeforeInstallLeavesNextAttemptCold(bool cancel)
    {
        var owner = new CatalogOwnedCollectionOwner();
        owner.ReplaceCharts([ChartTestValues.Empty() with { Path = @"C:\Library\a.bms", Md5 = new string('a', 32) }], []);
        Assert.IsFalse(owner.IsPlaylistLibraryResolveIndexWarm());
        using var cancellation = new CancellationTokenSource();
        var failure = new InvalidOperationException("build");
        int builds = 0;
        owner.PlaylistLibraryResolveIndexStoreWorkObserver = phase =>
        {
            if (phase != "playlist_resolve_root_capture" || ++builds != 1) { return; }
            if (cancel) { cancellation.Cancel(); }
            else { throw failure; }
        };

        void Prepare() => owner.PrewarmPlaylistLibraryResolveIndex(cancellation.Token, out _, out _);
        if (cancel) { Assert.AreEqual(cancellation.Token, Assert.ThrowsExactly<OperationCanceledException>(Prepare).CancellationToken); }
        else { Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(Prepare)); }
        Assert.IsFalse(owner.IsPlaylistLibraryResolveIndexWarm());
        PlaylistLibraryResolveIndexSnapshot result = owner.PrewarmPlaylistLibraryResolveIndex(CancellationToken.None, out bool hit, out int retries);
        Assert.IsFalse(hit);
        Assert.AreEqual(0, retries);
        Assert.AreEqual(2, builds);
        Assert.AreEqual(1, result.Version);
        Assert.AreEqual(1, result.Md5HashCount);
        Assert.IsTrue(owner.IsPlaylistLibraryResolveIndexWarm());
    }
}
