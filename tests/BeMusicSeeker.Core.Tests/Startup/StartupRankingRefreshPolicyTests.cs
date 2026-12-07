using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class StartupRankingRefreshPolicyTests
{
    /// <summary>
    /// 起動時順位更新がONでも、スコア更新要求、LR2取得元、スコアDBの設定がそろう場合だけ予約します。
    /// </summary>
    [TestMethod]
    public void ShouldQueueRequiresScoreUpdateLr2SourceAndDatabase()
    {
        var options = new BmsLibraryOptionsSnapshot { UpdateLr2IrRankingCacheOnStartup = true };

        Assert.IsTrue(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, true, options));
        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(false, ActiveScoreSource.Lr2, true, options));
        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.None, true, options));
        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Beatoraja, true, options));
        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, false, options));
    }

    /// <summary>
    /// 順位更新設定がOFFなら予約せず、ONなら操作モードやオフライン推定によらず予約します。
    /// </summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ShouldQueueUsesRankingSettingIndependentlyOfModeAndOfflineEstimate(bool linked, bool estimateOffline)
    {
        var disabled = new BmsLibraryOptionsSnapshot
        {
            OperationModeLR2DB = linked,
            EstimateOfflineScoreRanking = estimateOffline,
            UpdateLr2IrRankingCacheOnStartup = false
        };
        var enabled = new BmsLibraryOptionsSnapshot
        {
            OperationModeLR2DB = linked,
            EstimateOfflineScoreRanking = estimateOffline,
            UpdateLr2IrRankingCacheOnStartup = true
        };

        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, true, disabled));
        Assert.IsTrue(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, true, enabled));
    }
}
