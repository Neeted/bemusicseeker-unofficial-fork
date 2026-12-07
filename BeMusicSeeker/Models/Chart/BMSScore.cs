using System;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models;

public class BMSScore : LR2ScoreDB.score
{
    private sealed class PropertyChangedSuppressionScope : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (!disposed)
            {
                disposed = true;
                if (suppressPropertyChangedDepth > 0)
                {
                    suppressPropertyChangedDepth--;
                }
            }
        }
    }

    [ThreadStatic]
    private static int suppressPropertyChangedDepth;

    private int _ranking;

    private int _rankingNum;

    private DateTime? _rankingLastupdate;

    private double? _stddevVal;

    private double? _scoreDifficulty;

    internal static IDisposable SuppressPropertyChangedScope()
    {
        suppressPropertyChangedDepth++;
        return new PropertyChangedSuppressionScope();
    }

    protected new void RaisePropertyChanged(string propertyName)
    {
        if (suppressPropertyChangedDepth == 0)
        {
            base.RaisePropertyChanged(propertyName);
        }
    }

    public int score => base.perfect * 2 + base.great;

    public int ranking
    {
        get
        {
            return _ranking;
        }
        set
        {
            if (_ranking != value)
            {
                _ranking = value;
                RaisePropertyChanged("ranking");
            }
        }
    }

    public int rankingNum
    {
        get
        {
            return _rankingNum;
        }
        set
        {
            if (_rankingNum != value)
            {
                _rankingNum = value;
                RaisePropertyChanged("rankingNum");
            }
        }
    }

    public DateTime? rankingLastupdate
    {
        get
        {
            return _rankingLastupdate;
        }
        set
        {
            if (!(_rankingLastupdate == value))
            {
                _rankingLastupdate = value;
                RaisePropertyChanged("rankingLastupdate");
            }
        }
    }

    public double? stddevVal
    {
        get
        {
            return _stddevVal;
        }
        set
        {
            if (_stddevVal != value)
            {
                _stddevVal = value;
                RaisePropertyChanged("stddevVal");
            }
        }
    }

    public double? scoreDifficulty
    {
        get
        {
            return _scoreDifficulty;
        }
        set
        {
            if (_scoreDifficulty != value)
            {
                _scoreDifficulty = value;
                RaisePropertyChanged("scoreDifficulty");
            }
        }
    }

    public BMSScore()
    {
    }

    /// <summary>順位cacheの成績と順位を採用し、その得点・ノート数に対応するDJレベルと整数率を持つ成績を作ります。</summary>
    public BMSScore(LR2IRData _lr2irData)
    {
        Overwrite(_lr2irData);
    }

    public void SetStdDevVal(double average, double sigma)
    {
        if (score == 0)
        {
            stddevVal = null;
        }
        else
        {
            stddevVal = 10.0 * ((double)score - average) / sigma + 50.0;
        }
    }

    public void SetScoreDiffic(double average, double sigma)
    {
        if (average == 0.0 && sigma == 0.0)
        {
            scoreDifficulty = null;
        }
        else
        {
            scoreDifficulty = 100.0 * (1.0 - (average + sigma) / (double)(2 * base.totalnotes));
        }
    }

    /// <summary>順位cacheの成績と順位を採用し、採用後の得点・ノート数からDJレベルと整数率を揃えます。</summary>
    public void Overwrite(LR2IRData _lr2irData)
    {
        base.hash = _lr2irData.hash;
        base.clear = _lr2irData.clear;
        base.totalnotes = _lr2irData.notes;
        base.maxcombo = _lr2irData.combo;
        base.perfect = _lr2irData.pg;
        base.great = _lr2irData.gr;
        base.minbp = _lr2irData.minbp;
        base.op_history = ClearTypeStorageConverter.GetLr2IrDataOptionHistory(_lr2irData.clear);
        UpdateDerivedScoreValues();
        ranking = _lr2irData.rank;
        rankingNum = _lr2irData.players_num;
        rankingLastupdate = _lr2irData.lastupdate;
        SetStdDevVal(_lr2irData.average, _lr2irData.sigma);
        SetScoreDiffic(_lr2irData.average, _lr2irData.sigma);
    }

    /// <summary>受理済みの得点・ノート数を共通計算へ渡します。無効なノート数は補完せず、既存の非nullable整数率では0で表します。</summary>
    private void UpdateDerivedScoreValues()
    {
        base.rate = ScoreValueCalculator.CalculateRatePercent(score, base.totalnotes) ?? 0;
        base.rank = ScoreValueCalculator.CalculateRank(score, base.totalnotes);
    }
}
