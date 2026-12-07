using System;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models;

/// <summary>一覧の表示、検索、並べ替えで共有する一譜面の個人成績と順位です。</summary>
internal sealed class ChartScoreSnapshot
{
    internal static readonly ChartScoreSnapshot MissingChart = new(ClearType.NO_SONG);
    private static readonly ChartScoreSnapshot UnplayedChart = new(ClearType.NO_PLAY);

    /// <summary>一覧と検索で共通に使う個人成績と順位の表示値を作ります。</summary>
    internal ChartScoreSnapshot(
        ClearType clear,
        RankType rank = RankType.INVALID,
        int? score = null,
        int? rate = null,
        int? totalNotes = null,
        int? minBp = null,
        int? maxCombo = null,
        Lr2IrRanking? ranking = null)
    {
        Clear = clear;
        Rank = rank;
        Score = score;
        Rate = rate;
        RateDouble = score is int exScore && totalNotes is int notes && notes > 0
            ? (double)exScore / 2.0 / notes
            : null;
        TotalNotes = totalNotes;
        MinBp = minBp;
        MaxCombo = maxCombo;
        Ranking = ranking?.Rank;
        RankingNum = ranking?.PlayersNum;
        RankingLastUpdate = ranking?.LastUpdate;
        RankingString = ranking is { Rank: > 0 } ranked
            ? FormatRanking(ranked)
            : string.Empty;
    }

    internal ClearType Clear { get; }

    internal RankType Rank { get; }

    internal int? Score { get; }

    internal int? Rate { get; }

    /// <summary>EXスコアと総ノーツ数から求めた達成率です。未記録または総ノーツ数が正でなければnullを返します。</summary>
    internal double? RateDouble { get; }

    internal int? TotalNotes { get; }

    internal int? MinBp { get; }

    internal int? MaxCombo { get; }

    internal int? Ranking { get; }

    internal int? RankingNum { get; }

    internal string RankingString { get; }

    internal DateTime? RankingLastUpdate { get; }

    /// <summary>個人成績も順位も記録されていない譜面の表示値を、所持の有無に応じて返します。</summary>
    internal static ChartScoreSnapshot NoScore(string chartPath)
        => string.IsNullOrWhiteSpace(chartPath) ? MissingChart : UnplayedChart;

    /// <summary>
    /// ローカル成績と順位を合成します。未記録の個人成績と記録された0点を区別し、本人不在の順位でも参加人数と更新日時を保持します。
    /// 記録済み成績の未記録BPはnull、LR2のBP -1は従来どおり総ノーツ数とします。
    /// </summary>
    internal static ChartScoreSnapshot FromBmsScore(BMSScore score, string chartPath, Lr2IrRanking? ranking = null)
    {
        if (score == null)
        {
            ChartScoreSnapshot empty = NoScore(chartPath);
            return ranking.HasValue ? new ChartScoreSnapshot(empty.Clear, ranking: ranking) : empty;
        }

        RankType rank = score.rank != RankType.INVALID ? score.rank : RankType.F;
        return new ChartScoreSnapshot(
            score.clear,
            rank,
            score.score,
            score.rate,
            score.totalnotes,
            score.minbp == -1 ? score.totalnotes : ScoreValueCalculator.NormalizeMinBp(score.minbp),
            score.maxcombo,
            ranking);
    }

    private static string FormatRanking(Lr2IrRanking ranking)
    {
        string players = ranking.PlayersNum.ToString();
        return ranking.Rank.ToString().PadLeft(players.Length) + "/" + players;
    }
}
