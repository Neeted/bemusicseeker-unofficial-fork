using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models;

/// <summary>ローカルの個人成績を保持します。保存形式に応じて判定数または独立ベストを参照します。</summary>
public class BMSScore : LR2ScoreDB.score
{
    /// <summary>判定数からEXスコアを算出するLR2・beatoraja用の成績を作ります。</summary>
    public BMSScore()
    {
    }

    /// <summary>独立した数値ベストを作ります。保存のない値はnullで保持します。</summary>
    internal BMSScore(int? exScore, int? totalNotes, int? minBp, int? maxCombo)
    {
        IndependentBest = (exScore, totalNotes, minBp, maxCombo);
        totalnotes = totalNotes.GetValueOrDefault();
        minbp = minBp ?? int.MaxValue;
        maxcombo = maxCombo.GetValueOrDefault();
        rate = ScoreValueCalculator.CalculateRatePercent(exScore, totalNotes).GetValueOrDefault();
        rank = ScoreValueCalculator.CalculateRank(exScore, totalNotes);
    }

    /// <summary>独立して保存されたEXスコア、またはPGを2点・GRを1点として合計したEXスコアです。</summary>
    public int score => IndependentBest is { } best ? best.ExScore.GetValueOrDefault() : base.perfect * 2 + base.great;

    /// <summary>独立ベストを使う取得元の数値です。各値の未記録はnullです。</summary>
    internal (int? ExScore, int? TotalNotes, int? MinBp, int? MaxCombo)? IndependentBest { get; private init; }

    /// <summary>このローカル成績を譜面のMD5へ対応付けた、独立したコピーを作ります。</summary>
    internal BMSScore WithFileHash(string fileHash)
    {
        return new BMSScore
        {
            IndependentBest = IndependentBest,
            hash = fileHash,
            clear = clear,
            perfect = perfect,
            great = great,
            good = good,
            bad = bad,
            poor = poor,
            totalnotes = totalnotes,
            maxcombo = maxcombo,
            minbp = minbp,
            playcount = playcount,
            clearcount = clearcount,
            failcount = failcount,
            rank = rank,
            rate = rate,
            clear_db = clear_db,
            op_history = op_history,
            scorehash = scorehash,
            ghost = ghost,
            clear_sd = clear_sd,
            clear_ex = clear_ex,
            op_best = op_best,
            rseed = rseed,
            complete = complete
        };
    }
}
