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
    private readonly GameBlock[] blocks;
    private readonly int blockSize;
    private readonly bool usesLr2Clock;

    /// <summary>時間・拍は両端の区間、演奏は実時刻の開始順に区切った各ブロックの区間を索引にします。</summary>
    /// <param name="lane">物理レーンです。</param>
    /// <param name="notes">譜面順で対にしたLNの両端です。</param>
    /// <param name="usesLr2Clock">負STOPによる同時刻・逆順の端点も描画対象にします。</param>
    /// <param name="cancellationToken">準備の取消を受け取ります。</param>
    internal PlaybackChartViewerLongIndex(int lane, List<PlaybackChartViewerLong> notes, bool usesLr2Clock,
        CancellationToken cancellationToken)
    {
        this.lane = lane;
        this.usesLr2Clock = usesLr2Clock;
        game = notes.ToArray();
        Array.Sort(game, static (a, b) =>
        {
            int startOrder = a.Start.Key.CompareTo(b.Start.Key);
            return startOrder != 0 ? startOrder : a.End.Key.CompareTo(b.End.Key);
        });
        time = Unite(game, PlaybackChartViewerMode.Time, usesLr2Clock, cancellationToken);
        beat = Unite(game, PlaybackChartViewerMode.Beat, allowReversed: false, cancellationToken);
        blockSize = Math.Max(32, (int)Math.Ceiling(Math.Sqrt(game.Length)));
        blocks = new GameBlock[(game.Length + blockSize - 1) / blockSize];
        TimeSpan latestEndThroughBlock = TimeSpan.MinValue;
        for (int i = 0; i < blocks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = i * blockSize;
            ReadOnlySpan<PlaybackChartViewerLong> blockNotes = game.AsSpan(start, Math.Min(blockSize, game.Length - start));
            PlaybackChartViewerKey latestEnd = blockNotes[0].End.Key;
            TimeSpan earliestEnd = latestEnd.Time;
            foreach (PlaybackChartViewerLong note in blockNotes)
            {
                PlaybackChartViewerKey end = note.End.Key;
                if (end.CompareTo(latestEnd) > 0)
                {
                    latestEnd = end;
                }
                if (end.Time < earliestEnd)
                {
                    earliestEnd = end.Time;
                }
            }

            if (latestEnd.Time > latestEndThroughBlock)
            {
                latestEndThroughBlock = latestEnd.Time;
            }

            blocks[i] = new GameBlock(
                Unite(blockNotes, PlaybackChartViewerMode.Game, allowReversed: false, cancellationToken),
                earliestEnd, latestEnd, latestEndThroughBlock);
        }
    }

    /// <summary>同一レーンで重なる胴は、見えている幾何区間として合成します。</summary>
    internal void Collect(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame)
    {
        List<PlaybackChartViewerBody> bodies = frame.BodyScratch;
        bodies.Clear();
        if (view.Mode == PlaybackChartViewerMode.Game)
        {
            CollectGame(view, start, cutoff, frame, bodies);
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

    private void CollectGame(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame, List<PlaybackChartViewerBody> bodies)
    {
        bool hasCutoff = cutoff != PlaybackChartViewerGameCutoff.NoCutoff;
        TimeSpan displayStart = start.Time;
        int firstFuture = LowerBoundStart(start);
        int last = LowerBoundStart(cutoff);
        // 負STOPがあると早い頭のLNが先に終わるとは限りません。
        // 頭が過去のブロックは、末端の最大時刻で保持中の候補を飛ばします。
        int firstBlock = Math.Min(firstFuture / blockSize, FindFirstBlockWithEndAfter(displayStart));
        int blockLimit = (int)((last + (long)blockSize - 1) / blockSize);
        for (int blockIndex = firstBlock; blockIndex < blockLimit; blockIndex++)
        {
            int blockStart = blockIndex * blockSize;
            int blockEnd = blockStart + Math.Min(blockSize, game.Length - blockStart);
            GameBlock block = blocks[blockIndex];
            if (blockEnd <= firstFuture && block.LatestEnd.Time <= displayStart)
            {
                continue;
            }

            if (blockStart >= firstFuture && blockEnd <= last
                && (usesLr2Clock || block.EarliestEnd > displayStart) && block.LatestEnd.CompareTo(cutoff) < 0)
            {
                AddVisible(block.Intervals, view, bodies);
                continue;
            }

            for (int index = blockStart; index < Math.Min(blockEnd, last); index++)
            {
                PlaybackChartViewerLong note = game[index];
                bool held = index < firstFuture;
                if (note.End.Key.Time <= displayStart && (held || !usesLr2Clock))
                {
                    continue;
                }

                bool endBeyondCutoff = hasCutoff && note.End.Key.CompareTo(cutoff) >= 0;
                if (held)
                {
                    frame.AddMark(new PlaybackChartViewerMarkAt(lane, note.Kind, view.Judge, start, 0));
                    AddClipped(endBeyondCutoff ? 0 : view.Y(note.End.Game), view.Judge, view.Height, bodies);
                }
                else if (endBeyondCutoff || IsNatural(note.Start.Game, note.End.Game))
                {
                    AddClipped(endBeyondCutoff ? 0 : view.Y(note.End.Game), view.Y(note.Start.Game), view.Height, bodies);
                }
            }
        }
    }

    /// <summary>配送された頭から終端までのLNのうち、最後に押されたものを取得します。</summary>
    internal PlaybackChartViewerLong? FindHeldLong(TimeSpan position, TimeSpan? reverseTime)
    {
        TimeSpan latestDeliveredStart = reverseTime is TimeSpan reverse && reverse < position ? reverse : position;
        int last = LowerBoundStart(PlaybackChartViewerKey.EndOf(latestDeliveredStart)) - 1;

        // 末端時刻が交差しても、保持中のうち最後に始まったLNだけを返します。
        for (int blockIndex = last >= 0 ? last / blockSize : -1; blockIndex >= 0; blockIndex--)
        {
            GameBlock block = blocks[blockIndex];
            if (block.LatestEndThroughBlock <= position)
            {
                break;
            }
            if (block.LatestEnd.Time <= position)
            {
                continue;
            }

            int first = blockIndex * blockSize;
            int lastInBlock = Math.Min(last, first + Math.Min(blockSize, game.Length - first) - 1);
            for (int index = lastInBlock; index >= first; index--)
            {
                PlaybackChartViewerLong note = game[index];
                if (position < note.End.Key.Time)
                {
                    return note;
                }
            }
        }

        return null;
    }

    private int LowerBoundStart(PlaybackChartViewerKey key)
    {
        int left = 0;
        int right = game.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (game[mid].Start.Key.CompareTo(key) < 0)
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

    private int FindFirstBlockWithEndAfter(TimeSpan position)
    {
        int left = 0;
        int right = blocks.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (blocks[mid].LatestEndThroughBlock <= position)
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
        bool allowReversed, CancellationToken cancellationToken)
    {
        var intervals = new List<Interval>(notes.Length);
        foreach (PlaybackChartViewerLong note in notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double start = note.Start.Coordinate(mode);
            double end = note.End.Coordinate(mode);
            if (allowReversed && end < start)
            {
                (start, end) = (end, start);
            }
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

    private readonly record struct GameBlock(Interval[] Intervals, TimeSpan EarliestEnd,
        PlaybackChartViewerKey LatestEnd, TimeSpan LatestEndThroughBlock);

    private readonly record struct Interval(double Start, double End);
}
