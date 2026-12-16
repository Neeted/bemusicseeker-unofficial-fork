#nullable enable
using System;

namespace BeMusicSeeker.Models;

internal sealed partial class PlaybackChartViewerPointIndex
{
    /// <summary>注記の種類で、演奏軸の時系列と座標順が逆転する場合だけ作る座標順の全点です。それ以外は <see cref="game"/> と同じです。</summary>
    private readonly PlaybackChartViewerMark[] annotationGame = [];

    /// <summary>表示方式の座標が有限な点を、座標、次に時刻・拍の昇順で返します。注記を譜面の先頭から詰めるために使います。</summary>
    internal PlaybackChartViewerMark[] SortedByCoordinate(PlaybackChartViewerMode mode) => mode switch
    {
        PlaybackChartViewerMode.Time => time,
        PlaybackChartViewerMode.Beat => beat,
        _ => annotationGame,
    };

    /// <summary>演奏座標が譜面の時刻順に逆転するかどうかです。</summary>
    internal bool HasReversedGameOrder => blocks != null;

    /// <summary>
    /// 逆走時の注記を補うため、短線の抽出範囲内で、時刻・拍が [start, cutoff)、投影後のYが [minY, maxY] に
    /// 入る点のうち、演奏座標、時刻、拍の順で最初の点を返します。
    /// </summary>
    internal bool TryFindFirstReversedGameMark(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        (double Low, double High) lineRange, double minY, double maxY, out PlaybackChartViewerMark mark)
    {
        mark = default;
        if (blocks == null || minY > maxY)
        {
            return false;
        }

        int first = LowerTime(start);
        int last = LowerTime(cutoff);
        if (first >= last)
        {
            return false;
        }

        (double lineLow, double lineHigh) = lineRange;
        PlaybackChartViewerMark best = default;
        bool found = false;
        for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
        {
            GameBlock block = blocks[i];
            if (block.High < lineLow || block.Low > lineHigh
                || view.Y(block.High) > maxY || view.Y(block.Low) < minY || found && block.Low > best.Point.Game)
            {
                continue;
            }

            int blockStart = i * blockSize;
            int blockEnd = blockStart + block.Marks.Length;
            if (first <= blockStart && blockEnd <= last)
            {
                // 空きの端を譜面座標へ戻すと、丸めでちょうど12 DIPの候補が外れます。
                // 座標順にYは単調に減少するため、短線の座標下限と投影Yの上限を満たす最初の候補を探せます。
                int left = 0;
                int right = block.Marks.Length - 1;
                while (left < right)
                {
                    int mid = left + (right - left) / 2;
                    double coordinate = block.Marks[mid].Point.Game;
                    if (coordinate < lineLow || view.Y(coordinate) > maxY)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }

                Consider(block.Marks[left]);
                continue;
            }

            // 時刻で切った両端のブロックは、時系列の該当区間だけを確認します。
            for (int j = Math.Max(first, blockStart); j < Math.Min(last, blockEnd); j++)
            {
                Consider(game[j]);
            }
        }

        mark = best;
        return found;

        void Consider(PlaybackChartViewerMark candidate)
        {
            double coordinate = candidate.Point.Game;
            double y = view.Y(coordinate);
            if (coordinate >= lineLow && coordinate <= lineHigh && y >= minY && y <= maxY
                && (!found || Compare(candidate, best, PlaybackChartViewerMode.Game) < 0))
            {
                best = candidate;
                found = true;
            }
        }
    }

    /// <summary>同じ時刻・拍にある点の値を返します。複数ある場合は最後の点です。</summary>
    internal bool TryFindValue(PlaybackChartViewerKey key, out double value)
    {
        int left = 0;
        int right = time.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (time[mid].Point.Key.CompareTo(key) <= 0)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        if (left > 0 && time[left - 1].Point.Key == key)
        {
            value = time[left - 1].Value;
            return true;
        }

        value = 0;
        return false;
    }
}
