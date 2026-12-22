using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;

namespace BeMusicSeeker.Tests;

/// <summary>投影Taskの収集役が、待機中に観測した失敗を正しく返すことを確認します。</summary>
[TestClass]
public sealed class ProjectionTaskCollectorTests
{
    /// <summary>待機中に加わった次の投影まで待ち、取消と本当の失敗の両方があれば順序によらず失敗を返し、取消だけなら取消を返します。取り消された投影で後続や先行の失敗を隠す誤りを検出します。</summary>
    [TestMethod]
    [DataRow("canceled", "failed", true)]
    [DataRow("failed", "canceled", true)]
    [DataRow("canceled", "canceled", false)]
    public void DrainPrior_PrefersFailureOverCancellation(string first, string second, bool expectsFailure)
    {
        var failure = new InvalidOperationException("projection failure");
        var tasks = new RegularChartNavigationTestFixture.ProjectionTaskCollector(new TestUiScheduler(() => null));
        Task Terminal(string outcome) => outcome == "failed" ? Task.FromException(failure) : Task.FromCanceled(new CancellationToken(canceled: true));
        _ = tasks.InvokeAsync(() => Terminal(first));
        bool added = false;
        Task drain = tasks.DrainPriorAsync((_, _) =>
        {
            if (added) { return; }
            added = true;
            _ = tasks.InvokeAsync(() => Terminal(second));
        });
        if (expectsFailure) { Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(() => drain.GetAwaiter().GetResult())); }
        else { Assert.ThrowsExactly<TaskCanceledException>(() => drain.GetAwaiter().GetResult()); }
        Assert.IsTrue(added);
        Assert.IsFalse(tasks.HasPrior);
    }
}
