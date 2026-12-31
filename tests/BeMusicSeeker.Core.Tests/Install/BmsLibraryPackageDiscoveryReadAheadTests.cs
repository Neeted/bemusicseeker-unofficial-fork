using System.Collections.Concurrent;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class BmsLibraryPackageInstallServiceTests
{
    /// <summary>最初の譜面の読取りが最後に終わっても、パッケージ・項目・失敗を列挙順に返し、各譜面を一回だけ読むことを確認します。完了順での追加と二重の読取りを検出します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DiscoverPendingPackageNormalizations_ReversedReadCompletionKeepsListingOrder(bool firstFails)
    {
        AssertParallelReadAheadAvailable();
        WithTemporaryDirectory(root =>
        {
            for (int index = 0; index < 4; index++) { CreateReadAheadChart(Path.Combine(root, "unit" + index), "chart.bms", "Song " + index); }
            // 役割は実際の列挙順で割り当て、ファイルシステムの並びを仮定しません。
            string[] directories = Directory.GetDirectories(root);
            string[] charts = [.. directories.Select(directory => Path.Combine(directory, "chart.bms"))];
            var firstFailure = new InvalidOperationException("first");
            var thirdFailure = new InvalidOperationException("third");
            var reads = new ConcurrentQueue<string>();
            using var release = new ManualResetEventSlim();
            using var othersRead = new CountdownEvent(3);
            using var othersArrived = new ManualResetEventSlim();
            ChartFile Observe(ChartFileSnapshot snapshot)
            {
                reads.Enqueue(snapshot.Path);
                if (snapshot.Path == charts[0])
                {
                    release.Wait();
                    if (firstFails) { throw firstFailure; }
                    return null!;
                }
                if (othersRead.Signal()) { othersArrived.Set(); }
                if (snapshot.Path == charts[2]) { throw thirdFailure; }
                return null!;
            }

            Task<PendingPackageNormalizationGroup> discovery = StartReadAheadDiscovery(root, directories[0], Observe, CancellationToken.None);
            try { ConcurrencyProbe.AssertSignalsWhileHeld(othersArrived, discovery, "先頭の譜面の保持中の後続の読取り"); }
            finally { release.Set(); }
            ChartPackageDiscoveryResult result = discovery.GetAwaiter().GetResult().Discovery;

            Assert.IsFalse(result.IsComplete);
            CollectionAssert.AreEqual(firstFails ? new[] { directories[1], directories[3] } : [directories[0], directories[1], directories[3]],
                result.Packages.Select(package => package.path).ToArray());
            CollectionAssert.AreEqual(firstFails ? new[] { charts[1], charts[3] } : [charts[0], charts[1], charts[3]],
                result.ObservedEntries.Select(entry => entry.Chart.Path).ToArray());
            CollectionAssert.AreEqual(firstFails ? new[] { firstFailure, thirdFailure } : [thirdFailure], result.Failures.ToArray());
            CollectionAssert.AreEqual(firstFails ? new[] { directories[0], directories[2] } : [directories[2]], result.IncompleteScopes.ToArray());
            CollectionAssert.AreEquivalent(charts, reads.ToArray(), "各譜面をちょうど一回だけ読みます。");
        });
    }

    /// <summary>取消後は新しい譜面を読み始めず、読取り中の譜面が終わるまで発見を終えないことを確認します。残りの読取りの継続と、先読みを残したままの終了を検出します。</summary>
    [TestMethod]
    public void DiscoverPendingPackageNormalizations_CancellationStopsNewReadsAndJoinsActiveReads()
    {
        AssertParallelReadAheadAvailable();
        WithTemporaryDirectory(root =>
        {
            const int chartCount = 12;
            for (int index = 0; index < chartCount; index++) { CreateReadAheadChart(root, $"chart{index:00}.bms", "Song " + index); }
            string first = Directory.GetFiles(root)[0];
            var started = new ConcurrentQueue<string>();
            int active = 0;
            using var cancellation = new CancellationTokenSource();
            using var releaseFirst = new ManualResetEventSlim();
            using var releaseOthers = new ManualResetEventSlim();
            using var firstArrived = new ManualResetEventSlim();
            using var otherArrived = new ManualResetEventSlim();
            ChartFile Observe(ChartFileSnapshot snapshot)
            {
                Interlocked.Increment(ref active);
                started.Enqueue(snapshot.Path);
                bool isFirst = snapshot.Path == first;
                (isFirst ? firstArrived : otherArrived).Set();
                (isFirst ? releaseFirst : releaseOthers).Wait();
                Interlocked.Decrement(ref active);
                return null!;
            }

            int activeAtReturn = -1;
            Task<PendingPackageNormalizationGroup> discovery = ConcurrencyProbe.StartDedicated(() =>
            {
                PendingPackageNormalizationGroup group = DiscoverWithReadAhead(root, first, Observe, cancellation.Token);
                activeAtReturn = Volatile.Read(ref active);
                return group;
            });
            try
            {
                ConcurrencyProbe.AssertSignalsWhileHeld(firstArrived, discovery, "先頭の譜面の読取り");
                ConcurrencyProbe.AssertSignalsWhileHeld(otherArrived, discovery, "先頭以外の譜面の読取り");
                cancellation.Cancel();
                releaseFirst.Set();
                // 誤って早く戻る実装だけを検出する短い観測です。正しい実装は保持中に完了しないため、長さは合否に影響しません。
                Assert.IsFalse(discovery.Wait(TimeSpan.FromMilliseconds(200)), "読取り中の譜面が残る間は発見を終えません。");
            }
            finally
            {
                releaseFirst.Set();
                releaseOthers.Set();
            }
            ChartPackageDiscoveryResult result = discovery.GetAwaiter().GetResult().Discovery;

            Assert.AreEqual(0, activeAtReturn, "発見が戻る時点で先読みを残しません。");
            Assert.IsFalse(result.IsComplete);
            CollectionAssert.AreEqual(new[] { root }, result.IncompleteScopes.ToArray());
            Assert.AreEqual(0, result.Packages.Count);
            string[] startedPaths = [.. started];
            CollectionAssert.AllItemsAreUnique(startedPaths);
            // 取消前に着手できるのは、先読みの4本と判定側の1件までです。
            Assert.IsLessThanOrEqualTo(5, startedPaths.Length);
        });
    }

    /// <summary>直接選んだ譜面と複数のフォルダを一度に渡しても、パッケージ・失敗・進捗を入力順に返すことを確認します。フォルダをまたぐ先読みでの結果の取違えと並べ替えを検出します。</summary>
    [TestMethod]
    public void PrepareAutoInstallWorkflow_MultipleInputsKeepInputOrderForResultsFailuresAndProgress()
    {
        WithTemporaryDirectory(root =>
        {
            string input = Path.Combine(root, "Input");
            string chartA = CreateReadAheadChart(input, "a.bms", "Direct A");
            string chartB = CreateReadAheadChart(input, "b.bms", "Direct B");
            // 未選択の項目を残し、親フォルダの全項目選択とは別の経路にします。
            File.WriteAllText(Path.Combine(input, "readme.txt"), "unselected");
            string[] directories = [.. new[] { "z", "m", "a", "k" }.Select(name => Path.Combine(input, name))];
            string[] charts = [.. directories.Select(directory => CreateReadAheadChart(directory, "chart.bms", "Folder " + Path.GetFileName(directory)))];
            var progress = new RecordingPackageInstallProgressWriter();
            AutoInstallWorkflowResult result;
            using (new FileStream(charts[0], FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(charts[2], FileMode.Open, FileAccess.Read, FileShare.None))
            {
                result = new BmsLibraryPackageInstallService().PrepareAutoInstallWorkflow(
                    [chartB, chartA, .. directories], [], [], _ => false, progressWriter: progress);
            }

            CollectionAssert.AreEqual(new[] { chartB, chartA, directories[1], directories[3] }, result.DiscoveredPackages.Select(package => package.path).ToArray());
            Assert.AreEqual(2, result.DiscoveryFailures.Count);
            StringAssert.Contains(result.DiscoveryFailures[0].Message, charts[0]);
            StringAssert.Contains(result.DiscoveryFailures[1].Message, charts[2]);
            CollectionAssert.AreEqual(
                new[] { (chartA, 2), (directories[0], 2), (directories[1], 3), (directories[2], 3), (directories[3], 4), (directories[3], 4) },
                progress.Updates.Where(update => update.Kind == PackageInstallProgressKind.Discover).Select(update => (update.Path, update.Index)).ToArray());
        });
    }

    /// <summary>取消で先読みが動かない場合も、結果を求めた側が自分で一回だけ読み、待ち続けないことを確認します。</summary>
    [TestMethod]
    public void PackageChartReadAhead_WhenWorkersAreCanceled_CallerReadsTheChartItself()
    {
        WithTemporaryDirectory(root =>
        {
            string first = CreateReadAheadChart(root, "a.bms", "A");
            string second = CreateReadAheadChart(root, "b.bms", "B");
            int reads = 0;
            using var readAhead = new PackageChartReadAhead([first, second], _ => { Interlocked.Increment(ref reads); return null!; }, new CancellationToken(canceled: true));

            Task<PackageChartReadResult[]> probe = ConcurrencyProbe.StartDedicated(() => new[] { readAhead.Read(second), readAhead.Read(second) });
            ConcurrencyProbe.AssertCompletesWhileHeld(probe, "先読みが止まった状態の読取り");

            foreach (PackageChartReadResult result in probe.GetAwaiter().GetResult())
            {
                Assert.IsNull(result.Failure);
                Assert.AreEqual(second, result.Entry.Chart.Path);
            }
            Assert.AreEqual(1, reads);
        });
    }

    // 論理CPUが2以下では先読みが1本になり、先頭の譜面を保持したまま後続を観測できません。
    private static void AssertParallelReadAheadAvailable()
        => Assert.IsGreaterThanOrEqualTo(3, Environment.ProcessorCount, "先読みの並行を観測するには論理CPUが3以上必要です。");

    private static string CreateReadAheadChart(string directory, string fileName, string title)
        => CreateBmsFile(directory, fileName, "#TITLE " + title + "\n#WAV01 missing.wav\n#00111:01\n");

    private static Task<PendingPackageNormalizationGroup> StartReadAheadDiscovery(string root, string child, Func<ChartFileSnapshot, ChartFile> observe, CancellationToken token)
        => ConcurrencyProbe.StartDedicated(() => DiscoverWithReadAhead(root, child, observe, token));

    // 重なる二つの保留を渡し、製品の重複整理と同じ入口で最上位のフォルダを一回発見させます。
    private static PendingPackageNormalizationGroup DiscoverWithReadAhead(string root, string child, Func<ChartFileSnapshot, ChartFile> observe, CancellationToken token)
        => new BmsLibraryPackageInstallService().DiscoverPendingPackageNormalizations(
            [new ChartPackage { path = root }, new ChartPackage { path = child }], token: token, fixedEncodingSource: observe).Single();
}
