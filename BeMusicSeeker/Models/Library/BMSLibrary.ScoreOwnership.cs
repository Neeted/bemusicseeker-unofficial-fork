using System;
using System.Collections.Generic;
using System.Linq;

namespace BeMusicSeeker.Models;

/// <summary>score正本で確定した変更範囲と実キーです。全score値の不変snapshotではなく、表示の反映済み位置を進める結果です。</summary>
internal sealed record ScoreSnapshotChange
{
    /// <summary>確定前後の既存版と対象キーを固定します。空キーでも確定版の位置を保持します。</summary>
    internal ScoreSnapshotChange(int baseVersion, int version, IReadOnlyList<string> md5Keys, IReadOnlyList<string> sha256Keys)
    {
        BaseVersion = baseVersion;
        Version = version;
        Md5Keys = Array.AsReadOnly((md5Keys ?? []).ToArray());
        Sha256Keys = Array.AsReadOnly((sha256Keys ?? []).ToArray());
    }
    /// <summary>この変更の直前まで確定したscore版です。</summary>
    internal int BaseVersion { get; }
    /// <summary>このキー集合を反映して覆えるscore版です。</summary>
    internal int Version { get; }
    /// <summary>変更・削除・全lookup置換で影響するMD5です。</summary>
    internal IReadOnlyList<string> Md5Keys { get; }
    /// <summary>変更・削除・全lookup置換で影響するSHA-256です。</summary>
    internal IReadOnlyList<string> Sha256Keys { get; }
}

public partial class BMSLibrary
{
    /// <summary>スコアの照合・列挙・複写の実行箇所を観測します。callbackはモデルへ再入しません。</summary>
    internal Action<string> ScoreSnapshotWorkObserver { get; set; }

    /// <summary>準備した順位と直前の順位を比較し、変わったMD5だけを通常の表示配送に登録します。</summary>
    private bool AdoptRankingSnapshot(IReadOnlyDictionary<string, Lr2IrRanking> rankings)
    {
        lock (lockScoreSnapshot)
        {
            ScoreSnapshot previous = scoreSnapshot;
            IReadOnlyDictionary<string, Lr2IrRanking> oldRankings = previous.RankingsByHash;
            List<string> changed = [];
            foreach ((string hash, Lr2IrRanking ranking) in rankings)
            {
                if (!oldRankings.TryGetValue(hash, out Lr2IrRanking old) || old != ranking) { changed.Add(hash); }
            }
            foreach (string hash in oldRankings.Keys)
            {
                if (!rankings.ContainsKey(hash)) { changed.Add(hash); }
            }
            if (changed.Count == 0) { return false; }

            int version = ++scoreSnapshotVersion;
            scoreSnapshot = previous with { Version = version, RankingsByHash = rankings };
            normalLibraryRefreshPublisher.Register(new ScoreSnapshotChange(previous.Version, version, changed, []));
            return true;
        }
    }

    /// <summary>受付解放後に、確定済みの成績版と対象キーの変更をそれぞれ通知します。</summary>
    private void NotifyScoreSnapshotChanged()
    {
        TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(ScoreSnapshotVersion)), "score_snapshot_version_notification_failed");
        TryInvokePostLeaseNotification(() => RaisePropertyChanged(nameof(NormalLibraryRefreshNotificationVersion)), "score_snapshot_change_notification_failed");
    }
}
