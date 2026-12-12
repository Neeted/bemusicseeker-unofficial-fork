using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;

/// <summary>本番の表示時刻選択を、画面や実ディスプレイの周期に依存しない同期標本で検証します。</summary>
[TestClass]
public sealed class PlaybackViewerRefreshTimingTests
{
    private static readonly PlaybackViewerRefreshOutput Output = new(1, 0, 0, 640, 480, 640, 480, 1, 1);

    /// <summary>60Hz相当と60000/1001Hz相当で、固有二区間を待ち、飛ばした周期を数えて現在より先の最初の時刻を選びます。</summary>
    [TestMethod]
    [DataRow(1000L)]
    [DataRow(1001L)]
    public void StableSamplesChooseFirstFutureRefreshAcrossSkippedCycles(long period)
    {
        const long origin = 10_000;
        var timing = new PlaybackViewerRefreshTiming();
        Assert.AreEqual(origin - 1, timing.SelectTimestamp(Output, null, origin - 1));
        Assert.AreEqual(origin, timing.SelectTimestamp(Output, (10, origin), origin));
        Assert.AreEqual(origin + period + 1, timing.SelectTimestamp(Output, (11, origin + period), origin + period + 1));
        Assert.AreEqual(origin + 3 * period, timing.SelectTimestamp(Output, (12, origin + 2 * period), origin + 2 * period + 1));

        long lastObserved = origin + 5 * period;
        Assert.AreEqual(lastObserved + 2 * period,
            timing.SelectTimestamp(Output, (15, lastObserved), lastObserved + period),
            "3回進んだ標本を周期3回と扱い、現在と同じ境界の次を選びます。");
    }

    /// <summary>重複はその回だけ現在時刻に戻します。古い統計や取得不能の後は固有区間を取り直します。</summary>
    [TestMethod]
    public void DuplicateStaleAndMissingStatisticsDoNotExtrapolate()
    {
        PlaybackViewerRefreshTiming timing = WarmUp(Output);
        Assert.AreEqual(12_300L, timing.SelectTimestamp(Output, (12, 12_000), 12_300));
        Assert.AreEqual(14_000L, timing.SelectTimestamp(Output, (13, 13_000), 13_300));
        Assert.AreEqual(16_300L, timing.SelectTimestamp(Output, (14, 14_000), 16_300), "進んだ標本でも古ければ予測しません。");
        Assert.AreEqual(17_100L, timing.SelectTimestamp(Output, (17, 17_000), 17_100));
        Assert.AreEqual(18_100L, timing.SelectTimestamp(Output, (18, 18_000), 18_100));
        Assert.AreEqual(20_000L, timing.SelectTimestamp(Output, (19, 19_000), 19_100));

        Assert.AreEqual(20_100L, timing.SelectTimestamp(Output, null, 20_100));
        Assert.AreEqual(21_100L, timing.SelectTimestamp(Output, (21, 21_000), 21_100));
        Assert.AreEqual(22_100L, timing.SelectTimestamp(Output, (22, 22_000), 22_100));
        Assert.AreEqual(24_000L, timing.SelectTimestamp(Output, (23, 23_000), 23_100));
    }

    /// <summary>番号かQPCの片方だけが停滞・逆行した標本を、連続するリフレッシュとして使いません。</summary>
    [TestMethod]
    [DataRow(11, 13_000L)]
    [DataRow(12, 13_000L)]
    [DataRow(13, 12_000L)]
    [DataRow(13, 11_000L)]
    [DataRow(13, 13_200L)]
    public void InconsistentRefreshPairRequiresFreshIntervals(int refresh, long timestamp)
    {
        PlaybackViewerRefreshTiming timing = WarmUp(Output);
        Assert.AreEqual(13_100L, timing.SelectTimestamp(Output, ((uint)refresh, timestamp), 13_100));
        Assert.AreEqual(14_100L, timing.SelectTimestamp(Output, (14, 14_000), 14_100));
        Assert.AreEqual(15_100L, timing.SelectTimestamp(Output, (15, 15_000), 15_100));
        Assert.AreEqual(17_000L, timing.SelectTimestamp(Output, (16, 16_000), 16_100));
    }

    /// <summary>物理出力・位置・サイズ・DPIが変わる回以降は、旧配置の観測を引き継ぎません。</summary>
    [TestMethod]
    public void OutputAndPhysicalGeometryChangesStartNewObservation()
    {
        AssertResetOnChange(Output with { Monitor = 2 });
        AssertResetOnChange(Output with { Left = 1, Right = 641 });
        AssertResetOnChange(Output with { Right = 641, Width = 641 });
        AssertResetOnChange(Output with { ScaleX = 1.5, ScaleY = 1.5 });

        void AssertResetOnChange(PlaybackViewerRefreshOutput changedOutput)
        {
            PlaybackViewerRefreshTiming timing = WarmUp(Output);
            Assert.AreEqual(13_100L, timing.SelectTimestamp(changedOutput, (13, 13_000), 13_100));
            Assert.AreEqual(13_200L, timing.SelectTimestamp(changedOutput, (13, 13_000), 13_200), "旧配置の時刻を取り込みません。");
            Assert.AreEqual(14_100L, timing.SelectTimestamp(changedOutput, (14, 14_000), 14_100));
            Assert.AreEqual(15_100L, timing.SelectTimestamp(changedOutput, (15, 15_000), 15_100));
            Assert.AreEqual(17_000L, timing.SelectTimestamp(changedOutput, (16, 16_000), 16_100));
        }
    }

    /// <summary>出力が不明または休止していた場合は、同じ配置に戻っても周期と位相を取り直します。</summary>
    [TestMethod]
    public void UnknownOutputAndResumeDoNotReuseEarlierPhase()
    {
        PlaybackViewerRefreshTiming timing = WarmUp(Output);
        Assert.AreEqual(13_100L, timing.SelectTimestamp(null, (13, 13_000), 13_100));
        foreach (long origin in new[] { 14_000L, 20_000L })
        {
            Assert.AreEqual(origin, timing.SelectTimestamp(Output, null, origin));
            Assert.AreEqual(origin + 300, timing.SelectTimestamp(Output, (14, origin + 200), origin + 300));
            Assert.AreEqual(origin + 1_300, timing.SelectTimestamp(Output, (15, origin + 1_200), origin + 1_300));
            Assert.AreEqual(origin + 3_200, timing.SelectTimestamp(Output, (16, origin + 2_200), origin + 2_300));
            timing.Reset();
        }
    }

    /// <summary>周期が交互に変わる標本では現在時刻を選び、同じ新周期が続いてからその位相へ進みます。</summary>
    [TestMethod]
    public void VariableIntervalsFallBackUntilNewCadenceStabilizes()
    {
        PlaybackViewerRefreshTiming timing = WarmUp(Output);
        Assert.AreEqual(13_300L, timing.SelectTimestamp(Output, (13, 13_200), 13_300));
        Assert.AreEqual(14_300L, timing.SelectTimestamp(Output, (14, 14_200), 14_300));
        Assert.AreEqual(15_500L, timing.SelectTimestamp(Output, (15, 15_400), 15_500));
        Assert.AreEqual(17_800L, timing.SelectTimestamp(Output, (16, 16_600), 16_700));
    }

    private static PlaybackViewerRefreshTiming WarmUp(PlaybackViewerRefreshOutput output)
    {
        var timing = new PlaybackViewerRefreshTiming();
        Assert.AreEqual(9_900L, timing.SelectTimestamp(output, null, 9_900));
        Assert.AreEqual(10_100L, timing.SelectTimestamp(output, (10, 10_000), 10_100));
        Assert.AreEqual(11_100L, timing.SelectTimestamp(output, (11, 11_000), 11_100));
        Assert.AreEqual(13_000L, timing.SelectTimestamp(output, (12, 12_000), 12_100));
        return timing;
    }
}
