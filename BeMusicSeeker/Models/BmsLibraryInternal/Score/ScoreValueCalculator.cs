using System;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal static class ScoreValueCalculator
{
    /// <summary>
    /// 未記録BPの特殊値を表示・検索共通の欠損値へ変換し、実績値と既存の欠損値は保持します。
    /// </summary>
    /// <param name="minBp">保存成績または履歴のBP。LR2の-1は呼出元で総ノーツ数へ変換します。</param>
    /// <returns>int.MaxValueならnull、それ以外は入力値。</returns>
    internal static int? NormalizeMinBp(int? minBp)
    {
        return minBp == int.MaxValue ? null : minBp;
    }

    internal static int CalculateExScore(int perfect, int great)
    {
        return Math.Max(0, perfect) * 2 + Math.Max(0, great);
    }

    /// <summary>EXスコアから、表示・検索に使う整数の達成率を求めます。</summary>
    /// <param name="exScore">記録されたEXスコア。負数は0点として扱います。</param>
    /// <param name="totalNotes">採点対象のノーツ数。1ノーツの満点は2点です。</param>
    /// <returns>小数点以下を切り捨てた0～100の百分率。入力が欠損するかノーツ数が0以下ならnull。</returns>
    internal static int? CalculateRatePercent(int? exScore, int? totalNotes)
    {
        if (exScore is not int score || totalNotes is not int notes || notes <= 0)
        {
            return null;
        }
        return (int)Math.Clamp(score * 50L / notes, 0L, 100L);
    }

    internal static double? CalculateRateDouble(int? exScore, int? totalNotes)
    {
        if (!exScore.HasValue || !totalNotes.HasValue || totalNotes.Value <= 0)
        {
            return null;
        }
        return Math.Max(0, exScore.Value) / 2.0 / totalNotes.Value;
    }

    internal static RankType CalculateRank(int? exScore, int? totalNotes)
    {
        if (!exScore.HasValue || !totalNotes.HasValue || totalNotes.Value <= 0)
        {
            return RankType.INVALID;
        }

        int score = Math.Max(0, exScore.Value);
        int notes = totalNotes.Value;
        long scaledScore = (long)score * 27L;
        long maxScore = (long)notes * 2L;
        if (score >= notes * 2)
        {
            return RankType.MAX;
        }
        if (scaledScore >= maxScore * 24L)
        {
            return RankType.AAA;
        }
        if (scaledScore >= maxScore * 21L)
        {
            return RankType.AA;
        }
        if (scaledScore >= maxScore * 18L)
        {
            return RankType.A;
        }
        if (scaledScore >= maxScore * 15L)
        {
            return RankType.B;
        }
        if (scaledScore >= maxScore * 12L)
        {
            return RankType.C;
        }
        if (scaledScore >= maxScore * 9L)
        {
            return RankType.D;
        }
        if (scaledScore >= maxScore * 6L)
        {
            return RankType.E;
        }

        return RankType.F;
    }
}
