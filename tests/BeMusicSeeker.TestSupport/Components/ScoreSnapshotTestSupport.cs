using System.ComponentModel;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実成績・順位の準備と、通常の変更通知の観測を共用します。</summary>
internal static class ScoreSnapshotTestSupport
{
    internal static PropertyChangedEventHandler CreateChangeHandler(BMSLibrary library, Action<ScoreSnapshotChange> observe)
    {
        int handled = library.NormalLibraryRefreshNotificationVersion;
        return (_, args) =>
        {
            if (args.PropertyName != nameof(BMSLibrary.NormalLibraryRefreshNotificationVersion)) { return; }
            NormalLibraryRefreshNotificationBatch batch = library.GetNormalLibraryRefreshNotificationsAfter(handled);
            handled = batch.LatestVersion;
            foreach (ScoreSnapshotChange change in batch.ScoreChanges) { observe(change); }
        };
    }

    /// <summary>順位workerが辿るLR2のディレクトリ構成を専有領域に用意します。</summary>
    internal static string PrepareLr2ScorePath(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Ir"));
        string database = Directory.CreateDirectory(Path.Combine(root, "LR2files", "Database")).FullName;
        return Path.Combine(database, "score.db");
    }

    /// <summary>順位だけの既存DB行を用意し、採用と通知は本番workerに任せます。</summary>
    internal static void SaveRankings(ApplicationDatabaseScope databaseScope, string songPath, IEnumerable<LR2SongDBExtended.ir_data> rankings)
    {
        var gateway = new BmsLibraryDbGateway(databaseScope, new BmsDatabaseLoadOptions(true, true, true), songPath);
        using (LR2SongDBExtended db = gateway.OpenSongDb()) { BmsLibraryDbGateway.EnsureIrDataSchema(db); }
        gateway.UpsertIrData(rankings);
    }

    /// <summary>成績取得後と同じ受付から順位workerを起動し、採用・通常通知を含む実終端を返します。</summary>
    internal static Task RefreshRankingsAsync(BMSLibrary library)
    {
        Func<string, string, string, Func<Task>, bool>? scheduler = library.StartupBackgroundTaskScheduler;
        Func<Task>? rankWorker = null;
        library.StartupBackgroundTaskScheduler = (name, _, _, work) =>
        {
            if (name != "ranking_refresh_deferred") { return false; }
            rankWorker = work;
            return true;
        };
        try { library.ScheduleInitializationFollowUp(new LibraryInitializationFollowUp("ranking_delivery_test", false, 0)); }
        finally { library.StartupBackgroundTaskScheduler = scheduler; }
        return (rankWorker ?? throw new AssertFailedException("順位workerが受理されませんでした。"))();
    }

    /// <summary>並べ替え用の独立した更新日を作ります。個人成績の値は変更しません。</summary>
    internal static DateTime RankingDate(int dayOffset) => new DateTime(2026, 1, 1).AddDays(dayOffset);
}
