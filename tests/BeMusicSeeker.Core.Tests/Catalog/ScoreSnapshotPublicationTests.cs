using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Tests;

/// <summary>確定した成績の変更範囲を、通常一覧への通知キューで保持します。</summary>
[TestClass]
public sealed class ScoreSnapshotPublicationTests
{
    /// <summary>カタログ全置換と補助通知破棄があっても、逆順に届く通知から成績の変更範囲を確定順に一度だけ取得します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Publisher_ResetAndLegacyClearPreserveIndependentScoreRangesAcrossReversedWake(bool scoreFirst)
    {
        var publisher = new NormalLibraryRefreshPublisher();
        var first = new ScoreSnapshotChange(4, 5, ["a"], []);
        var second = new ScoreSnapshotChange(5, 6, ["b"], []);
        int firstNotification = scoreFirst ? publisher.Register(first) : 0;
        publisher.Publish(new NormalLibraryRefreshPublishRequest { ResetsPriorNotifications = true });
        if (!scoreFirst) { firstNotification = publisher.Register(first); }
        int secondNotification = publisher.Register(second);
        int legacy = publisher.Publish(new NormalLibraryRefreshPublishRequest());
        publisher.ClearLegacyNotification(legacy);
        publisher.ClearLegacyNotification(firstNotification);

        int handled = 0;
        NormalLibraryRefreshNotificationBatch Wake()
        {
            NormalLibraryRefreshNotificationBatch batch = publisher.GetNotificationsAfter(handled);
            handled = batch.LatestVersion;
            return batch;
        }
        NormalLibraryRefreshNotificationBatch newest = Wake();
        Assert.IsTrue(newest.ResetsPriorNotifications);
        CollectionAssert.AreEqual(new[] { first, second }, newest.ScoreChanges.ToArray());
        Assert.AreEqual(secondNotification, newest.LatestVersion);
        NormalLibraryRefreshNotificationBatch delayed = Wake();
        Assert.IsFalse(delayed.HasRefreshNotification);
        Assert.IsEmpty(delayed.ScoreChanges);
    }

}
