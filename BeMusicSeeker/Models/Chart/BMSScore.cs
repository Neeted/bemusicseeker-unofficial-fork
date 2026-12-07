using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models;

/// <summary>ローカルの個人成績を保持し、判定数からEXスコアを算出します。</summary>
public class BMSScore : LR2ScoreDB.score
{
    /// <summary>PGを2点、GRを1点として合計したEXスコアです。</summary>
    public int score => base.perfect * 2 + base.great;

    /// <summary>このローカル成績を譜面のMD5へ対応付けた、独立したコピーを作ります。</summary>
    internal BMSScore WithFileHash(string fileHash)
    {
        return new BMSScore
        {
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
