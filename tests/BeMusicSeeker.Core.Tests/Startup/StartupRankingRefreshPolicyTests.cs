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
    /// 順位更新設定の既定値OFFでは予約せず、ONでは操作モードによらず予約します。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ShouldQueueUsesRankingSettingIndependentlyOfMode(bool linked)
    {
        var disabled = new BmsLibraryOptionsSnapshot { OperationModeLR2DB = linked };
        var enabled = new BmsLibraryOptionsSnapshot
        {
            OperationModeLR2DB = linked,
            UpdateLr2IrRankingCacheOnStartup = true
        };

        Assert.IsFalse(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, true, disabled));
        Assert.IsTrue(StartupRankingRefreshPolicy.ShouldQueue(true, ActiveScoreSource.Lr2, true, enabled));
    }
}
