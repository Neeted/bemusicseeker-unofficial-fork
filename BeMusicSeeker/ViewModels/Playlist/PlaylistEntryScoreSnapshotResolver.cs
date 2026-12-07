using System;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>詳細の捕捉済みの譜面とエントリから、ローカル成績とLR2IR順位を独立に照合します。</summary>
internal static class PlaylistEntryScoreSnapshotResolver
{
    /// <summary>
    /// LR2は所持譜面またはentryのMD5、beatorajaは所持譜面、entry、未所持譜面の解析詳細の順でSHA-256を照合します。
    /// 初回と差分で同じ表示値を作り、元の成績やentryは変更しません。
    /// </summary>
    internal static ChartScoreSnapshot Resolve(
        PlaylistEntryValue entry,
        ChartFile resolvedChart,
        ChartDetails entryChartInfo,
        BMSLibrary.ScoreSnapshot scoreSnapshot,
        Action<string> observeWork = null)
    {
        if (entry == null || scoreSnapshot == null)
        {
            return ChartScoreSnapshot.NoScore(resolvedChart?.Path);
        }

        BMSScore score = null;
        Lr2IrRanking? ranking = null;
        if (scoreSnapshot.ActiveScoreSource == ActiveScoreSource.Lr2)
        {
            string md5 = FirstNonEmpty(resolvedChart?.Md5, entry.Md5);
            observeWork?.Invoke("score_projection_lookup");
            scoreSnapshot.ScoresByHash?.TryGetValue(md5, out score);
            if (scoreSnapshot.RankingsByHash.TryGetValue(md5, out Lr2IrRanking found))
            {
                ranking = found;
            }
        }
        else if (scoreSnapshot.ActiveScoreSource == ActiveScoreSource.Beatoraja && scoreSnapshot.ScoresBySha256 != null)
        {
            string sha256 = FirstNonEmpty(resolvedChart?.Sha256, entry.Sha256, entryChartInfo?.sha256);
            observeWork?.Invoke("score_projection_lookup");
            scoreSnapshot.ScoresBySha256.TryGetValue(sha256, out score);
        }

        var projection = ChartScoreSnapshot.FromBmsScore(score, resolvedChart?.Path, ranking);
        if (score != null || ranking.HasValue)
        {
            observeWork?.Invoke("score_projection_value_copied");
        }
        return projection;
    }

    private static string FirstNonEmpty(string first, string second, string third = null)
        => !string.IsNullOrWhiteSpace(first) ? first
            : !string.IsNullOrWhiteSpace(second) ? second
            : !string.IsNullOrWhiteSpace(third) ? third
            : string.Empty;
}
