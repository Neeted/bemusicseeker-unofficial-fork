#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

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
    private readonly int lane;
    private readonly PlaybackChartViewerMarkKind kind;

    /// <summary>座標順の点を索引し、演奏軸で時系列と座標順が逆転する系列だけをブロックに分けます。</summary>
    internal PlaybackChartViewerPointIndex(int lane, PlaybackChartViewerMarkKind kind, List<PlaybackChartViewerMark> marks, CancellationToken cancellationToken)
    {
        this.lane = lane;
        this.kind = kind;
        time = marks.ToArray();
        Array.Sort(time, static (a, b) => a.Point.Key.CompareTo(b.Point.Key));
        beat = Sorted(marks, PlaybackChartViewerMode.Beat, cancellationToken);

        int finiteCount = 0;
        double previousGame = double.NegativeInfinity;
        bool gameIsMonotone = true;
        foreach (PlaybackChartViewerMark mark in time)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double coordinate = mark.Point.Game;
            if (double.IsFinite(coordinate))
            {
                finiteCount++;
                gameIsMonotone &= coordinate >= previousGame;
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
                if (double.IsFinite(mark.Point.Game))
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
        if (kind == PlaybackChartViewerMarkKind.Invisible && !frame.Settings.Skin.ShowInvisible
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
        double low;
        double high;
        if (centered)
        {
            // 描画基準は投影値そのものではなく切り下げた行。最大拡大時に交わる行を丸ごと検索する。
            PlaybackHeadGeometry head = frame.Head;
            double firstRow = Math.Floor(-head.Below - head.MaxExtra) + 1;
            double endRow = Math.Ceiling(view.Height * view.Dpi + head.Above + head.MaxExtra);
            low = Math.BitIncrement(view.Coordinate(endRow / view.Dpi));
            high = view.Coordinate(firstRow / view.Dpi);
        }
        else
        {
            (low, high) = BottomAnchoredCoordinateRange(view, thickness);
        }
        if (view.Mode != PlaybackChartViewerMode.Game)
        {
            CollectRows(view.Mode == PlaybackChartViewerMode.Time ? time : beat, low, high, view, frame, displayed, centered);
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
            // 等しい演奏座標でも開始と打切りを正しく適用できるよう、時刻範囲を先に切ります。
            CollectRows(game.AsSpan(first, last - first), low, high, view, frame, displayed, centered);
            return;
        }

        for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
        {
            int blockStart = i * blockSize;
            int blockEnd = Math.Min(blockStart + blockSize, game.Length);
            if (first <= blockStart && last >= blockEnd)
            {
                GameBlock block = blocks[i];
                if (block.High >= low && block.Low <= high)
                {
                    CollectRows(block.Marks, low, high, view, frame, displayed, centered);
                }
            }
            else
            {
                // 時刻範囲をまたぐ両端だけは、ブロック内の時系列から厳密に取得します。
                for (int j = Math.Max(first, blockStart); j < Math.Min(last, blockEnd); j++)
                {
                    PlaybackChartViewerMark mark = game[j];
                    if (mark.Point.Game >= low && mark.Point.Game <= high)
                    {
                        Add(mark, view.Y(mark.Point.Game), frame, displayed, centered);
                    }
                }
            }
        }
    }

    /// <summary>
    /// 投影位置を下端とする点の座標抽出範囲を返します。短線と、その注記を補う候補とで同じ端点を使います。
    /// </summary>
    internal static (double Low, double High) BottomAnchoredCoordinateRange(PlaybackChartViewerProjection view, double thickness)
    {
        double low = view.Coordinate(view.Height + thickness);
        if (thickness > 0) { low = Math.BitIncrement(low); }
        return (low, view.Coordinate(0));
    }

    private void CollectRows(ReadOnlySpan<PlaybackChartViewerMark> marks, double low, double high, PlaybackChartViewerProjection view,
        PlaybackChartViewerFrame frame, PlaybackChartViewerMarkKind displayed, bool centered)
    {
        PlaybackChartViewerMode mode = view.Mode;
        if (!marks.IsEmpty && marks[^1].Point.Coordinate(mode) > high)
        {
            marks = marks[..LowerCoordinate(marks, Math.BitIncrement(high), mode)];
        }

        int i = LowerCoordinate(marks, low, mode);
        while (i < marks.Length)
        {
            PlaybackChartViewerMark mark = marks[i];
            double coordinate = mark.Point.Coordinate(mode);
            double y = view.Y(coordinate);
            int row = view.Row(y);
            int next = NextRow(marks, i + 1, row, view);
            // 座標順では画面の下側から走査します。下端の外にある頭は行の最後を選び、
            // ほとんど画面に掛からない先頭の候補で、同じ行の見える頭が消えるのを防ぎます。
            if (centered && y > view.Height && next > i + 1)
            {
                mark = marks[next - 1];
                y = view.Y(mark.Point.Coordinate(mode));
            }
            Add(mark, y, frame, displayed, centered);
            i = next;
        }
    }

    private void Add(PlaybackChartViewerMark mark, double y, PlaybackChartViewerFrame frame, PlaybackChartViewerMarkKind displayed,
        bool centered) => frame.AddMark(new PlaybackChartViewerMarkAt(lane, displayed, y, mark.Point.Key, mark.Value), centered);

    private static int NextRow(ReadOnlySpan<PlaybackChartViewerMark> marks, int left, int row, PlaybackChartViewerProjection view)
    {
        int right = marks.Length;
        if (left == right || view.Row(view.Y(marks[left].Point.Coordinate(view.Mode))) < row)
        {
            return left;
        }

        left++;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (view.Row(view.Y(marks[mid].Point.Coordinate(view.Mode))) >= row)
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

    private int LowerTime(PlaybackChartViewerKey key)
    {
        int left = 0;
        int right = game.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (game[mid].Point.Key.CompareTo(key) < 0)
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

    private static int LowerCoordinate(ReadOnlySpan<PlaybackChartViewerMark> marks, double coordinate, PlaybackChartViewerMode mode)
    {
        int left = 0;
        int right = marks.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            double value = marks[mid].Point.Coordinate(mode);
            if (value < coordinate)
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
            if (double.IsFinite(mark.Point.Coordinate(mode)))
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

    private readonly record struct GameBlock(PlaybackChartViewerMark[] Marks)
    {
        internal double Low => Marks[0].Point.Game;
        internal double High => Marks[^1].Point.Game;
    }
}

/// <summary>演奏表示で上端を最初に越えた譜面位置を探す時系列索引です。</summary>
internal sealed class PlaybackChartViewerGameCutoff
{
    /// <summary>上端を越える譜面位置がない場合の範囲上限です。</summary>
    internal static PlaybackChartViewerKey NoCutoff { get; } = PlaybackChartViewerKey.EndOf(TimeSpan.MaxValue);

    private readonly PlaybackChartViewerKey[] keys;
    private readonly double[] maximum;
    private readonly int leafCount;

    /// <summary>描画スイッチとは独立に、小節・制御・全種の頭とLN終端を登録します。</summary>
    internal PlaybackChartViewerGameCutoff(List<PlaybackChartViewerPoint> points, CancellationToken cancellationToken)
    {
        points.Sort(static (a, b) => a.Key.CompareTo(b.Key));
        var distinct = new List<PlaybackChartViewerPoint>(points.Count);
        foreach (PlaybackChartViewerPoint point in points)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (double.IsFinite(point.Game) && (distinct.Count == 0 || distinct[^1].Key != point.Key))
            {
                distinct.Add(point);
            }
        }

        keys = new PlaybackChartViewerKey[distinct.Count];
        leafCount = 1;
        while (leafCount < distinct.Count)
        {
            leafCount *= 2;
        }

        maximum = new double[leafCount * 2];
        Array.Fill(maximum, double.NegativeInfinity);
        for (int i = 0; i < distinct.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            keys[i] = distinct[i].Key;
            maximum[leafCount + i] = distinct[i].Game;
        }

        for (int i = leafCount - 1; i > 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            maximum[i] = Math.Max(maximum[2 * i], maximum[2 * i + 1]);
        }
    }

    /// <summary>現在以後に上端の猶予を厳密に越える最初の点です。</summary>
    internal PlaybackChartViewerKey Find(PlaybackChartViewerKey start, double upper)
    {
        int index = Array.BinarySearch(keys, start);
        int first = FindFirst(1, 0, leafCount, index >= 0 ? index : ~index, upper);
        return first < 0 ? NoCutoff : keys[first];
    }

    private int FindFirst(int node, int left, int right, int start, double upper)
    {
        if (right <= start || maximum[node] <= upper)
        {
            return -1;
        }

        if (right - left == 1)
        {
            return left;
        }

        int mid = left + (right - left) / 2;
        int first = FindFirst(node * 2, left, mid, start, upper);
        return first >= 0 ? first : FindFirst(node * 2 + 1, mid, right, start, upper);
    }
}
