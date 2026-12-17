#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Distance = BeMusicSeeker.Models.PlaybackChartViewerDistance;

namespace BeMusicSeeker.Models;

/// <summary>点索引の各系列を描画する際の意味です。</summary>
internal enum PlaybackChartViewerMarkKind
{
    Normal,
    Long,
    Charge,
    HellCharge,
    ChargeEnd,
    HellChargeEnd,
    Mine,
    Invisible,
    Measure,
    Bpm,
    Stop,
    Scroll,
}

/// <summary>ノーツ頭、小節線、または値をもつ制御一点です。</summary>
internal readonly record struct PlaybackChartViewerMark(PlaybackChartViewerPoint Point, double Value = 0);

/// <summary>DIPでの位置と、同位置の注記を合わせるための元の点です。</summary>
internal readonly record struct PlaybackChartViewerMarkAt(int Lane, PlaybackChartViewerMarkKind Kind,
    double Y, PlaybackChartViewerKey Key, double Value);

/// <summary>画面に入る点を、レーン・種別から物理画素行ごとに取り出します。</summary>
internal sealed partial class PlaybackChartViewerPointIndex
{
    private readonly PlaybackChartViewerMark[] time;
    private readonly PlaybackChartViewerMark[] beat;
    private readonly PlaybackChartViewerMark[] game;
    private readonly GameBlock[]? blocks;
    private readonly int blockSize;
    /// <summary>OpenLR2風で参照する打切りのレーン番号です。小節・制御は0です。</summary>
    internal int Lane { get; }
    private readonly PlaybackChartViewerMarkKind kind;
    private readonly bool paired;

    /// <summary>座標順の点を索引し、演奏軸で時系列と座標順が逆転する系列だけをブロックに分けます。</summary>
    internal PlaybackChartViewerPointIndex(int lane, PlaybackChartViewerMarkKind kind, bool paired, List<PlaybackChartViewerMark> marks, CancellationToken cancellationToken)
    {
        Lane = lane;
        this.kind = kind;
        this.paired = paired;
        time = marks.ToArray();
        Array.Sort(time, static (a, b) => a.Point.Key.CompareTo(b.Point.Key));
        beat = Sorted(marks, PlaybackChartViewerMode.Beat, cancellationToken);

        int finiteCount = 0;
        Distance previousGame = double.NegativeInfinity;
        bool gameIsMonotone = true;
        foreach (PlaybackChartViewerMark mark in time)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Distance coordinate = mark.Point.Game;
            if (double.IsFinite(coordinate.Value))
            {
                finiteCount++;
                gameIsMonotone &= coordinate.CompareTo(previousGame) >= 0;
                previousGame = coordinate;
            }
        }

        // 演奏に投影できる点だけなら、時間軸の時系列を共有して終端分の索引の複製を避けます。
        game = time;
        if (finiteCount < time.Length)
        {
            game = new PlaybackChartViewerMark[finiteCount];
            int i = 0;
            foreach (PlaybackChartViewerMark mark in time)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (double.IsFinite(mark.Point.Game.Value))
                {
                    game[i++] = mark;
                }
            }
        }
        annotationGame = game;
        if (gameIsMonotone)
        {
            return;
        }

        if (kind >= PlaybackChartViewerMarkKind.Measure)
        {
            // 注記は譜面の先頭から座標順に詰めるため、時系列とは別に座標順の全点を持ちます。
            annotationGame = Sorted(marks, PlaybackChartViewerMode.Game, cancellationToken);
        }

        blockSize = Math.Max(32, (int)Math.Ceiling(Math.Sqrt(game.Length)));
        blocks = new GameBlock[(game.Length + blockSize - 1) / blockSize];
        for (int i = 0; i < blocks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = i * blockSize;
            int end = Math.Min(start + blockSize, game.Length);
            PlaybackChartViewerMark[] block = game[start..end];
            Array.Sort(block, static (a, b) => Compare(a, b, PlaybackChartViewerMode.Game));
            blocks[i] = new GameBlock(block);
        }
    }

    /// <summary>各頭・線の描画範囲で点を集め、同じ物理画素行に集中した点を二分探索で飛びます。</summary>
    internal void Collect(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame, bool centeredHeads)
    {
        // BMZ風のLNは両端を一緒に範囲判定し、胴と同じ索引から頭・尾を置きます。終端なしのLNは単独の頭です。
        if (paired && view.DrawStyle == PlaybackChartViewerDrawStyle.Bmz && view.Scale != 0
            || kind == PlaybackChartViewerMarkKind.Invisible && !frame.Settings.Skin.ShowInvisible
            || kind == PlaybackChartViewerMarkKind.Bpm && !frame.Settings.Skin.ShowBpm
            || kind == PlaybackChartViewerMarkKind.Stop && !frame.Settings.Skin.ShowStop
            || kind == PlaybackChartViewerMarkKind.Scroll && !frame.Settings.Skin.ShowScroll)
        {
            return;
        }

        // CN・HCNの始端と終端は同じ頭として画素行を共有します。
        PlaybackChartViewerMarkKind displayed = kind switch
        {
            PlaybackChartViewerMarkKind.ChargeEnd => PlaybackChartViewerMarkKind.Charge,
            PlaybackChartViewerMarkKind.HellChargeEnd => PlaybackChartViewerMarkKind.HellCharge,
            _ => kind,
        };
        double thickness = kind switch
        {
            PlaybackChartViewerMarkKind.Measure => frame.Settings.Skin.MeasureLineThickness,
            PlaybackChartViewerMarkKind.Bpm or PlaybackChartViewerMarkKind.Scroll or PlaybackChartViewerMarkKind.Stop
                => frame.Settings.Skin.EventLineThickness,
            _ => view.HeadThickness,
        };
        bool centered = centeredHeads && kind < PlaybackChartViewerMarkKind.Mine;
        bool gameMode = view.Mode == PlaybackChartViewerMode.Game;
        bool headMark = kind < PlaybackChartViewerMarkKind.Measure;
        bool clamp = headMark && view.DrawStyle == PlaybackChartViewerDrawStyle.OpenLr2;
        double minY = 0;
        double maxY = thickness > 0 ? Math.BitDecrement(view.Height + thickness) : view.Height;
        if (centered)
        {
            // 描画基準は投影値そのものではなく切り下げた行。最大拡大時に交わる行を丸ごと検索する。
            PlaybackHeadGeometry head = frame.Head;
            minY = head.FirstVisibleCenter(view.Dpi);
            maxY = Math.BitDecrement(Math.Ceiling(view.Height * view.Dpi + head.Above + head.MaxExtra) / view.Dpi);
        }

        if (headMark && view.DrawStyle == PlaybackChartViewerDrawStyle.Bmz)
        {
            maxY = view.Judge;
        }
        var range = new Range(minY, maxY, clamp);
        if (!view.DrawStyle.HasValue && view.Scale > 0)
        {
            // 既存のbmson・LR2・調査軸では、逆変換時の画面端の丸め規則も含めて従来の範囲を使います。
            (double low, double high) = centered
                ? (Math.BitIncrement(view.Coordinate(Math.BitIncrement(maxY))), view.Coordinate(minY))
                : BottomAnchoredCoordinateRange(view, thickness);
            range = new Range(low, high, false, ByCoordinate: true);
        }
        if (!gameMode)
        {
            CollectRows(view.Mode == PlaybackChartViewerMode.Time ? time : beat, range, view, frame, displayed, centered);
            return;
        }

        if (view.Scale == 0)
        {
            // 全点が判定線に重なるので、積算値が表現できない位置も含めて先頭の一点だけを採ります。
            int index = LowerTime(start, time);
            if (index < time.Length && time[index].Point.Key.CompareTo(cutoff) < 0)
            {
                Add(time[index], view.Judge, frame, displayed, centered);
            }
            return;
        }

        int first = LowerTime(start);
        int last = LowerTime(cutoff);
        if (first >= last)
        {
            return;
        }

        if (blocks == null)
        {
            CollectRows(game.AsSpan(first, last - first), range, view, frame, displayed, centered);
            return;
        }

        for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
        {
            int blockStart = i * blockSize;
            int blockEnd = Math.Min(blockStart + blockSize, game.Length);
            if (first <= blockStart && last >= blockEnd)
            {
                CollectRows(blocks[i].Marks, range, view, frame, displayed, centered);
            }
            else
            {
                // 時刻範囲をまたぐ両端だけは、ブロック内の時系列から厳密に取得します。
                for (int j = Math.Max(first, blockStart); j < Math.Min(last, blockEnd); j++)
                {
                    PlaybackChartViewerMark mark = game[j];
                    if (range.Compare(mark, view) == 0)
                    {
                        Add(mark, range.Y(mark, view), frame, displayed, centered);
                    }
                }
            }
        }
    }

    /// <summary>従来の正の尺度で投影位置を下端とする短線と補足注記に共通の抽出範囲です。</summary>
    internal static (double Low, double High) BottomAnchoredCoordinateRange(PlaybackChartViewerProjection view, double thickness)
    {
        double low = view.Coordinate(view.Height + thickness);
        if (thickness > 0) { low = Math.BitIncrement(low); }
        return (low, view.Coordinate(0));
    }

    private readonly record struct Range(double Low, double High, bool Clamp, bool ByCoordinate = false)
    {
        // 下から上へ走査します。演奏軸では負SPや巨大な積算値を逆変換せず投影後に比較します。
        internal int Compare(PlaybackChartViewerMark mark, PlaybackChartViewerProjection view)
        {
            if (ByCoordinate)
            {
                double value = mark.Point.Coordinate(view.Mode).Value;
                return value < Low ? -1 : value > High ? 1 : 0;
            }

            double y = Y(mark, view);
            return y > High ? -1 : y < Low ? 1 : 0;
        }

        internal double Y(PlaybackChartViewerMark mark, PlaybackChartViewerProjection view)
        {
            double y = view.Y(mark.Point.Coordinate(view.Mode));
            return Clamp ? Math.Min(y, view.Judge) : y;
        }
    }

    private static PlaybackChartViewerMark At(ReadOnlySpan<PlaybackChartViewerMark> marks, int index, bool reverse)
        => reverse ? marks[^(index + 1)] : marks[index];

    private void CollectRows(ReadOnlySpan<PlaybackChartViewerMark> marks, Range range, PlaybackChartViewerProjection view,
        PlaybackChartViewerFrame frame, PlaybackChartViewerMarkKind displayed, bool centered)
    {
        bool reverse = view.Scale < 0;
        if (marks.IsEmpty || range.Compare(At(marks, marks.Length - 1, reverse), view) < 0
            || range.Compare(At(marks, 0, reverse), view) > 0)
        {
            return;
        }

        int i = 0;
        int right = marks.Length;
        while (i < right)
        {
            int mid = i + (right - i) / 2;
            if (range.Compare(At(marks, mid, reverse), view) < 0)
            {
                i = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        while (i < marks.Length)
        {
            PlaybackChartViewerMark mark = At(marks, i, reverse);
            if (range.Compare(mark, view) > 0)
            {
                break;
            }
            double y = range.Y(mark, view);
            int row = view.Row(y);
            int next = i + 1;
            if (next < marks.Length && view.Row(range.Y(At(marks, next, reverse), view)) == row)
            {
                right = marks.Length;
                while (next < right)
                {
                    int mid = next + (right - next) / 2;
                    if (view.Row(range.Y(At(marks, mid, reverse), view)) == row)
                    {
                        next = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }
            }

            // 下端の外にある頭は行の最後を選び、先頭候補で同じ行の見える頭が消えるのを防ぎます。
            if (centered && y > view.Height && next > i + 1)
            {
                mark = At(marks, next - 1, reverse);
                y = range.Y(mark, view);
            }
            Add(mark, y, frame, displayed, centered);
            i = next;
        }
    }

    private void Add(PlaybackChartViewerMark mark, double y, PlaybackChartViewerFrame frame, PlaybackChartViewerMarkKind displayed,
        bool centered) => frame.AddMark(new PlaybackChartViewerMarkAt(Lane, displayed, y, mark.Point.Key, mark.Value), centered);

    private int LowerTime(PlaybackChartViewerKey key, PlaybackChartViewerMark[]? marks = null)
    {
        marks ??= game;
        int left = 0;
        int right = marks.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (marks[mid].Point.Key.CompareTo(key) < 0)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        return left;
    }

    private static PlaybackChartViewerMark[] Sorted(List<PlaybackChartViewerMark> marks, PlaybackChartViewerMode mode,
        CancellationToken cancellationToken)
    {
        var result = new List<PlaybackChartViewerMark>(marks.Count);
        foreach (PlaybackChartViewerMark mark in marks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (double.IsFinite(mark.Point.Coordinate(mode).Value))
            {
                result.Add(mark);
            }
        }

        PlaybackChartViewerMark[] sorted = result.ToArray();
        Array.Sort(sorted, (a, b) => Compare(a, b, mode));
        return sorted;
    }

    private static int Compare(PlaybackChartViewerMark a, PlaybackChartViewerMark b, PlaybackChartViewerMode mode)
    {
        int coordinate = a.Point.Coordinate(mode).CompareTo(b.Point.Coordinate(mode));
        return coordinate != 0 ? coordinate : a.Point.Key.CompareTo(b.Point.Key);
    }

    private readonly record struct GameBlock(PlaybackChartViewerMark[] Marks);
}

/// <summary>演奏表示で上端を最初に越えた譜面位置を探す時系列索引です。</summary>
internal sealed class PlaybackChartViewerGameCutoff
{
    /// <summary>上端を越える譜面位置がない場合の範囲上限です。</summary>
    internal static PlaybackChartViewerKey NoCutoff { get; } = PlaybackChartViewerKey.EndOf(TimeSpan.MaxValue);

    // 各ブロックの両極を保持し、SPで向きが入れ替わっても、時系列では必ず最初の越境行を探します。
    private const int BlockSize = 32;
    private readonly PlaybackChartViewerPoint[] rows;
    private readonly Distance[] maximum;
    private readonly Distance[] minimum;
    private readonly int leafCount;

    /// <summary>打切り候補の時刻と拍をまとめ、描画スイッチとは独立に索引します。</summary>
    internal PlaybackChartViewerGameCutoff(List<PlaybackChartViewerPoint> points, CancellationToken cancellationToken)
    {
        points.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        int count = 0;
        for (int i = 0; i < points.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerPoint point = points[i];
            if (double.IsFinite(point.Game.Value) && (count == 0 || points[count - 1].Key != point.Key))
            {
                points[count++] = point;
            }
        }
        rows = new PlaybackChartViewerPoint[count];
        points.CopyTo(0, rows, 0, count);
        leafCount = 1;
        while (leafCount * BlockSize < count)
        {
            leafCount *= 2;
        }
        maximum = new Distance[leafCount * 2];
        minimum = new Distance[leafCount * 2];
        Array.Fill(maximum, new Distance(double.NegativeInfinity));
        Array.Fill(minimum, new Distance(double.PositiveInfinity));
        for (int i = 0; i < count; i++)
        {
            int leaf = leafCount + i / BlockSize;
            Distance value = rows[i].Game;
            if (value.CompareTo(maximum[leaf]) > 0)
            {
                maximum[leaf] = value;
            }
            if (value.CompareTo(minimum[leaf]) < 0)
            {
                minimum[leaf] = value;
            }
        }

        for (int i = leafCount - 1; i > 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int a = i * 2;
            maximum[i] = maximum[a].CompareTo(maximum[a + 1]) >= 0 ? maximum[a] : maximum[a + 1];
            minimum[i] = minimum[a].CompareTo(minimum[a + 1]) <= 0 ? minimum[a] : minimum[a + 1];
        }
    }

    /// <summary>時刻・拍で指定する排他上限です。標準は越境行も処理し、OpenLR2風は頭の厚さを含めて判定します。</summary>
    internal PlaybackChartViewerKey Find(PlaybackChartViewerKey start, PlaybackChartViewerProjection view)
    {
        if (rows.Length == 0 || view.Scale == 0)
        {
            return NoCutoff;
        }
        int left = 0;
        int right = rows.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (rows[mid].Key.CompareTo(start) < 0)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }
        int first = FindFirst(1, 0, leafCount * BlockSize);
        if (first < 0)
        {
            return NoCutoff;
        }
        PlaybackChartViewerKey key = rows[first].Key;
        return view.DrawStyle == PlaybackChartViewerDrawStyle.Standard ? key with { Beat = Math.BitIncrement(key.Beat) } : key;

        bool Exits(Distance point) => view.DrawStyle switch
        {
            PlaybackChartViewerDrawStyle.Standard => view.Y(point) < 0,
            PlaybackChartViewerDrawStyle.OpenLr2 => view.Y(point) <= -view.HeadThickness,
            _ => point.Value > view.Coordinate(-view.HeadThickness - 24),
        };

        int FindFirst(int node, int begin, int end)
        {
            if (end <= left || begin >= rows.Length || !Exits(view.Scale < 0 ? minimum[node] : maximum[node]))
            {
                return -1;
            }
            if (node >= leafCount)
            {
                for (int i = Math.Max(begin, left); i < Math.Min(end, rows.Length); i++)
                {
                    if (Exits(rows[i].Game))
                    {
                        return i;
                    }
                }
                return -1;
            }

            int mid = begin + (end - begin) / 2;
            int index = FindFirst(node * 2, begin, mid);
            return index >= 0 ? index : FindFirst(node * 2 + 1, mid, end);
        }
    }
}
