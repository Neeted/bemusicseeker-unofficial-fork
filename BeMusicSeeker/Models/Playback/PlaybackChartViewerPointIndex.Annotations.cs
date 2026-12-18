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

    /// <summary>逆走や補間中に、短線と同じ時刻・拍・描画範囲で空いたY区間の最下点を探します。</summary>
    internal bool TryFindScrollMark(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        double thickness, double minY, double maxY, out PlaybackChartViewerMark mark)
    {
        mark = default;
        if (minY > maxY)
        {
            return false;
        }
        int first = LowerTime(start);
        int last = LowerTime(cutoff);
        if (first >= last)
        {
            return false;
        }

        bool reverse = view.Scale < 0;
        (double lineLow, double lineHigh) = view.DrawStyle.HasValue || view.Scale == 0
            ? (double.NegativeInfinity, double.PositiveInfinity) : BottomAnchoredCoordinateRange(view, thickness);
        PlaybackChartViewerMark best = default;
        bool found = false;
        if (blocks == null || view.Scale == 0)
        {
            Search(game.AsSpan(first, last - first));
        }
        else
        {
            for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
            {
                GameBlock block = blocks[i];
                int blockStart = i * blockSize;
                int blockEnd = blockStart + block.Marks.Length;
                if (first <= blockStart && blockEnd <= last)
                {
                    Search(block.Marks);
                }
                else
                {
                    for (int j = Math.Max(first, blockStart); j < Math.Min(last, blockEnd); j++)
                    {
                        Consider(game[j]);
                    }
                }
            }
        }
        mark = best;
        return found;

        void Search(ReadOnlySpan<PlaybackChartViewerMark> marks)
        {
            int left = 0;
            int right = marks.Length - 1;
            if (view.Y(At(marks, left, reverse).Point.Game) < minY || view.Y(At(marks, right, reverse).Point.Game) > maxY)
            {
                return;
            }
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                PlaybackChartViewerDistance coordinate = At(marks, mid, reverse).Point.Game;
                if (coordinate.Value < lineLow || view.Y(coordinate) > maxY)
                {
                    left = mid + 1;
                }
                else
                {
                    right = mid;
                }
            }
            int index = reverse ? marks.Length - 1 - left : left;
            PlaybackChartViewerMark firstAtCoordinate = marks[index];
            if (reverse && index > 0 && marks[index - 1].Point.Game.CompareTo(firstAtCoordinate.Point.Game) == 0)
            {
                // 座標を逆順に探しても、同じ座標では時刻・拍が先の点を採ります。
                left = 0;
                right = index;
                while (left < right)
                {
                    int mid = left + (right - left) / 2;
                    if (marks[mid].Point.Game.CompareTo(firstAtCoordinate.Point.Game) < 0)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }
                firstAtCoordinate = marks[left];
            }
            Consider(firstAtCoordinate);
        }

        void Consider(PlaybackChartViewerMark candidate)
        {
            PlaybackChartViewerDistance coordinate = candidate.Point.Game;
            double y = view.Y(coordinate);
            int order = coordinate.CompareTo(best.Point.Game);
            if (coordinate.Value >= lineLow && coordinate.Value <= lineHigh && y >= minY && y <= maxY
                && (!found || (reverse ? order > 0 : order < 0) || order == 0 && candidate.Point.Key.CompareTo(best.Point.Key) < 0))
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
