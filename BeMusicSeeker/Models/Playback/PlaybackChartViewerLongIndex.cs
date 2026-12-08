#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;

namespace BeMusicSeeker.Models;

/// <summary>LNの両端です。演奏表示の時刻判定には、投影前の端点を使います。</summary>
internal readonly record struct PlaybackChartViewerLong(
    PlaybackChartViewerPoint Start, PlaybackChartViewerPoint End, PlaybackChartViewerMarkKind Kind);

/// <summary>あるレーンで見えているLN胴の上下端です。</summary>
internal readonly record struct PlaybackChartViewerBody(int Lane, double Top, double Bottom);

/// <summary>画面外から続くLNも、画面内の端点とは独立に取り出します。</summary>
internal sealed class PlaybackChartViewerLongIndex
{
    private readonly int lane;
    private readonly Interval[] time;
    private readonly Interval[] beat;
    private readonly PlaybackChartViewerLong[] game;
    private readonly Interval[][] blocks;
    private readonly int blockSize;

    /// <summary>時間・拍は自然区間の和集合、演奏軸は開始順のブロックごとに和集合を作ります。</summary>
    internal PlaybackChartViewerLongIndex(int lane, List<PlaybackChartViewerLong> notes, CancellationToken cancellationToken)
    {
        this.lane = lane;
        game = notes.ToArray();
        Array.Sort(game, static (a, b) =>
        {
            int startOrder = a.Start.Key.CompareTo(b.Start.Key);
            return startOrder != 0 ? startOrder : a.End.Key.CompareTo(b.End.Key);
        });
        time = Unite(game, PlaybackChartViewerMode.Time, cancellationToken);
        beat = Unite(game, PlaybackChartViewerMode.Beat, cancellationToken);
        blockSize = Math.Max(32, (int)Math.Ceiling(Math.Sqrt(game.Length)));
        blocks = new Interval[(game.Length + blockSize - 1) / blockSize][];
        for (int i = 0; i < blocks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = i * blockSize;
            blocks[i] = Unite(game.AsSpan(start, Math.Min(blockSize, game.Length - start)), PlaybackChartViewerMode.Game, cancellationToken);
        }
    }

    /// <summary>同一レーンで重なる胴は、見えている幾何区間として合成します。</summary>
    internal void Collect(PlaybackChartViewerProjection view, TimeSpan position, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame)
    {
        List<PlaybackChartViewerBody> bodies = frame.BodyScratch;
        bodies.Clear();
        if (view.Mode == PlaybackChartViewerMode.Game)
        {
            CollectGame(view, position, cutoff, frame, bodies);
        }
        else
        {
            AddVisible(view.Mode == PlaybackChartViewerMode.Time ? time : beat, view, bodies);
        }

        if (bodies.Count == 0)
        {
            return;
        }

        bodies.Sort(static (a, b) => a.Top.CompareTo(b.Top));
        PlaybackChartViewerBody current = bodies[0] with { Lane = lane };
        for (int i = 1; i < bodies.Count; i++)
        {
            PlaybackChartViewerBody next = bodies[i];
            if (view.Row(next.Top) <= view.Row(current.Bottom))
            {
                current = current with { Bottom = Math.Max(current.Bottom, next.Bottom) };
            }
            else
            {
                frame.Bodies.Add(current);
                current = next with { Lane = lane };
            }
        }

        frame.Bodies.Add(current);
    }

    private void CollectGame(PlaybackChartViewerProjection view, TimeSpan position, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame, List<PlaybackChartViewerBody> bodies)
    {
        // BMSは各レーンの始端と次の終端を対応付け、bmsonは重なる判定区間を除外済みです。
        // 採用されたLNの始端順は終端順でもあるため、現在を含むLNと打切りをまたぐLNは各一件です。
        bool hasCutoff = cutoff != PlaybackChartViewerGameCutoff.NoCutoff;
        int firstFuture = LowerBound(PlaybackChartViewerKey.StartOf(position), byEnd: false);
        if (firstFuture > 0 && game[firstFuture - 1].End.Key.Time > position)
        {
            PlaybackChartViewerLong held = game[firstFuture - 1];
            frame.AddMark(new PlaybackChartViewerMarkAt(lane, held.Kind, view.Judge, PlaybackChartViewerKey.StartOf(position), 0));
            double top = hasCutoff && held.End.Key.CompareTo(cutoff) >= 0 ? 0 : view.Y(held.End.Game);
            AddClipped(top, view.Judge, view.Height, bodies);
        }

        int first = Math.Max(firstFuture, LowerBound(PlaybackChartViewerKey.EndOf(position), byEnd: true));
        int end = LowerBound(cutoff, byEnd: true);
        for (int index = first; index < end;)
        {
            int blockEnd = Math.Min(game.Length, (index / blockSize + 1) * blockSize);
            if (index % blockSize == 0 && blockEnd <= end)
            {
                AddVisible(blocks[index / blockSize], view, bodies);
                index = blockEnd;
            }
            else
            {
                // 時刻の境界にかかるブロックだけ、索引を作る前の端点を照合します。
                PlaybackChartViewerLong note = game[index++];
                if (IsNatural(note.Start.Game, note.End.Game))
                {
                    AddClipped(view.Y(note.End.Game), view.Y(note.Start.Game), view.Height, bodies);
                }
            }
        }

        int crossing = Math.Max(first, end);
        if (hasCutoff && crossing < game.Length && game[crossing].Start.Key.CompareTo(cutoff) < 0)
        {
            AddClipped(0, view.Y(game[crossing].Start.Game), view.Height, bodies);
        }
    }

    private int LowerBound(PlaybackChartViewerKey key, bool byEnd)
    {
        int left = 0;
        int right = game.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            PlaybackChartViewerKey candidate = byEnd ? game[mid].End.Key : game[mid].Start.Key;
            if (candidate.CompareTo(key) < 0)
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

    private static bool IsNatural(double start, double end) => double.IsFinite(start) && double.IsFinite(end) && end > start;

    private static Interval[] Unite(ReadOnlySpan<PlaybackChartViewerLong> notes, PlaybackChartViewerMode mode,
        CancellationToken cancellationToken)
    {
        var intervals = new List<Interval>(notes.Length);
        foreach (PlaybackChartViewerLong note in notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double start = note.Start.Coordinate(mode);
            double end = note.End.Coordinate(mode);
            if (IsNatural(start, end))
            {
                intervals.Add(new Interval(start, end));
            }
        }

        intervals.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        int count = 0;
        for (int i = 0; i < intervals.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interval interval = intervals[i];
            if (count == 0 || intervals[count - 1].End < interval.Start)
            {
                intervals[count++] = interval;
            }
            else if (interval.End > intervals[count - 1].End)
            {
                intervals[count - 1] = intervals[count - 1] with { End = interval.End };
            }
        }

        return intervals.GetRange(0, count).ToArray();
    }

    private static void AddVisible(Interval[] intervals, PlaybackChartViewerProjection view, List<PlaybackChartViewerBody> bodies)
    {
        double low = view.Coordinate(view.Height);
        double high = view.Coordinate(0);
        int i = 0;
        int right = intervals.Length;
        while (i < right)
        {
            int mid = i + (right - i) / 2;
            if (intervals[mid].End <= low)
            {
                i = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        while (i < intervals.Length && intervals[i].Start < high)
        {
            double start = intervals[i].Start;
            double end = intervals[i++].End;
            while (end < high && i < intervals.Length)
            {
                double rowTop = view.Coordinate(view.Row(view.Y(end)) / view.Dpi);
                if (intervals[i].Start > rowTop || intervals[i].Start >= high)
                {
                    break;
                }

                // 一画素に離れた微小区間が集中しているときは、画素内の終端まで二分探索します。
                int left = i;
                right = intervals.Length;
                while (left < right)
                {
                    int mid = left + (right - left) / 2;
                    if (intervals[mid].Start <= rowTop)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }

                end = intervals[left - 1].End;
                i = left;
            }

            AddClipped(view.Y(end), view.Y(start), view.Height, bodies);
        }
    }

    private static void AddClipped(double top, double bottom, double height, List<PlaybackChartViewerBody> bodies)
    {
        if (!double.IsFinite(top) || !double.IsFinite(bottom))
        {
            return;
        }

        top = Math.Max(0, top);
        bottom = Math.Min(height, bottom);
        if (bottom > top)
        {
            bodies.Add(new PlaybackChartViewerBody(0, top, bottom));
        }
    }

    private readonly record struct Interval(double Start, double End);
}
