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
internal sealed class PlaybackChartViewerPointIndex
{
    private readonly PlaybackChartViewerMark[] time;
    private readonly PlaybackChartViewerMark[] beat;
    private readonly PlaybackChartViewerMark[] game;
    private readonly GameBlock[] blocks;
    private readonly int blockSize;
    private readonly int lane;
    private readonly PlaybackChartViewerMarkKind kind;

    /// <summary>単調な二軸のほか、演奏軸は時系列ブロック内を投影座標で索引します。</summary>
    internal PlaybackChartViewerPointIndex(int lane, PlaybackChartViewerMarkKind kind, List<PlaybackChartViewerMark> marks, CancellationToken cancellationToken)
    {
        this.lane = lane;
        this.kind = kind;
        time = Sorted(marks, PlaybackChartViewerMode.Time, cancellationToken);
        beat = Sorted(marks, PlaybackChartViewerMode.Beat, cancellationToken);

        var gamePoints = new List<PlaybackChartViewerMark>(marks.Count);
        foreach (PlaybackChartViewerMark mark in marks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (double.IsFinite(mark.Point.Game))
            {
                gamePoints.Add(mark);
            }
        }

        game = gamePoints.ToArray();
        Array.Sort(game, static (a, b) => a.Point.Key.CompareTo(b.Point.Key));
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

    /// <summary>点が同一画素行へ集中しても、次の画素行の開始まで二分探索で飛びます。</summary>
    internal void Collect(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame)
    {
        if (kind == PlaybackChartViewerMarkKind.Invisible && !frame.Settings.ShowInvisible
            || kind == PlaybackChartViewerMarkKind.Bpm && !frame.Settings.ShowBpm
            || kind == PlaybackChartViewerMarkKind.Stop && !frame.Settings.ShowStop
            || kind == PlaybackChartViewerMarkKind.Scroll && !frame.Settings.ShowScroll)
        {
            return;
        }

        if (view.Mode != PlaybackChartViewerMode.Game)
        {
            // 小節線とイベント線は中心から両側へ、ノーツ頭は判定位置から上側へ描きます。
            double halfLine = kind switch
            {
                PlaybackChartViewerMarkKind.Measure => frame.Settings.MeasureLineThickness / 2,
                PlaybackChartViewerMarkKind.Bpm or PlaybackChartViewerMarkKind.Scroll or PlaybackChartViewerMarkKind.Stop
                    => frame.Settings.EventLineThickness / 2,
                _ => 0,
            };
            double bottom = view.Height + (kind < PlaybackChartViewerMarkKind.Measure ? view.HeadThickness : halfLine);
            CollectRows(view.Mode == PlaybackChartViewerMode.Time ? time : beat, view.Coordinate(bottom), view.Coordinate(-halfLine), view, frame);
            return;
        }

        int first = LowerTime(start);
        int last = LowerTime(cutoff);
        if (first >= last)
        {
            return;
        }

        double low = view.Coordinate(view.Height + view.HeadThickness);
        double high = view.Coordinate(-view.HeadThickness - 24);
        for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
        {
            int blockStart = i * blockSize;
            int blockEnd = Math.Min(blockStart + blockSize, game.Length);
            if (first <= blockStart && last >= blockEnd)
            {
                GameBlock block = blocks[i];
                if (block.High >= low && block.Low <= high)
                {
                    CollectRows(block.Marks, low, high, view, frame);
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
                        Add(mark, view.Y(mark.Point.Game), frame);
                    }
                }
            }
        }
    }

    private void CollectRows(PlaybackChartViewerMark[] marks, double low, double high, PlaybackChartViewerProjection view,
        PlaybackChartViewerFrame frame)
    {
        PlaybackChartViewerMode mode = view.Mode;
        int i = LowerCoordinate(marks, low, mode);
        while (i < marks.Length)
        {
            PlaybackChartViewerMark mark = marks[i];
            double coordinate = mark.Point.Coordinate(mode);
            if (coordinate > high)
            {
                break;
            }

            double y = view.Y(coordinate);
            Add(mark, y, frame);
            i = NextRow(marks, i + 1, view.Row(y), view);
        }
    }

    private void Add(PlaybackChartViewerMark mark, double y, PlaybackChartViewerFrame frame)
        => frame.AddMark(new PlaybackChartViewerMarkAt(lane, kind, y, mark.Point.Key, mark.Value));

    private static int NextRow(PlaybackChartViewerMark[] marks, int left, int row, PlaybackChartViewerProjection view)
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

    private static int LowerCoordinate(PlaybackChartViewerMark[] marks, double coordinate, PlaybackChartViewerMode mode)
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
