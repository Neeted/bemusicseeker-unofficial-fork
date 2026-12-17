#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Distance = BeMusicSeeker.Models.PlaybackChartViewerDistance;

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
    /// <param name="supportsBmz">BMZ風の両端が必要な譜面だけ、非単調ブロックの集約索引を準備します。</param>
    internal PlaybackChartViewerLongIndex(int lane, List<PlaybackChartViewerLong> notes, bool usesLr2Clock,
        CancellationToken cancellationToken, bool supportsBmz)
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
            Distance minHead = double.PositiveInfinity;
            Distance minTail = double.PositiveInfinity;
            Distance maxTail = double.NegativeInfinity;
            bool ordered = true;
            foreach (PlaybackChartViewerLong note in blockNotes)
            {
                ordered &= note.Kind == blockNotes[0].Kind && maxTail.CompareTo(note.Start.Game) <= 0
                    && note.Start.Game.CompareTo(note.End.Game) <= 0;
                if (double.IsFinite(note.Start.Game.Value) && note.Start.Game.CompareTo(minHead) < 0)
                {
                    minHead = note.Start.Game;
                }
                if (note.End.Game.CompareTo(minTail) < 0)
                {
                    minTail = note.End.Game;
                }
                if (note.End.Game.CompareTo(maxTail) > 0)
                {
                    maxTail = note.End.Game;
                }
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
                Unite(blockNotes, PlaybackChartViewerMode.Game, allowReversed: false, cancellationToken, reversedOnly: true),
                earliestEnd, latestEnd, latestEndThroughBlock, minHead, minTail, maxTail, ordered,
                supportsBmz && !ordered ? BuildCaps(start, blockNotes.Length, cancellationToken) : null);
        }
    }

    /// <summary>同一レーンで重なる胴を合成し、BMZ風では保持と未来の端を外観に合わせて置きます。</summary>
    /// <returns>BMZ風の未来端で調べた候補範囲・個別対の合計です。集約した範囲は一件とし、尾の採否の境界を探した分は個別に数えます。</returns>
    internal int Collect(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame, bool centered)
    {
        List<PlaybackChartViewerBody> bodies = frame.BodyScratch;
        bodies.Clear();
        int capVisits = 0;
        if (view.Mode == PlaybackChartViewerMode.Game)
        {
            capVisits = CollectGame(view, start, cutoff, frame, bodies, centered);
        }
        else
        {
            AddVisible(view.Mode == PlaybackChartViewerMode.Time ? time : beat, view, bodies, view.Height);
        }

        if (bodies.Count == 0)
        {
            return capVisits;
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
        return capVisits;
    }

    private int CollectGame(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        PlaybackChartViewerFrame frame, List<PlaybackChartViewerBody> bodies, bool centered)
    {
        bool hasCutoff = !view.DrawStyle.HasValue && cutoff != PlaybackChartViewerGameCutoff.NoCutoff;
        bool open = view.DrawStyle == PlaybackChartViewerDrawStyle.OpenLr2;
        bool bmz = view.DrawStyle == PlaybackChartViewerDrawStyle.Bmz;
        double bottomLimit = open || bmz ? view.Judge : view.Height;
        double firstHeadY = centered ? frame.Head.FirstVisibleCenter(view.Dpi) : 0;
        TimeSpan displayStart = start.Time;
        int firstFuture = LowerBoundStart(start);
        // 縮退時の未来の頭は点索引が一括で扱い、ここでは保持中の候補だけを残します。
        int last = view.Scale == 0 ? firstFuture : LowerBoundStart(cutoff);
        // 負STOPがあると早い頭のLNが先に終わるとは限りません。
        // 頭が過去のブロックは、末端の最大時刻で保持中の候補を飛ばします。
        int firstBlock = Math.Min(firstFuture / blockSize, FindFirstBlockWithEndAfter(displayStart));
        int blockLimit = (int)((last + (long)blockSize - 1) / blockSize);
        int capVisits = 0;
        for (int blockIndex = firstBlock; blockIndex < blockLimit; blockIndex++)
        {
            int blockStart = blockIndex * blockSize;
            int blockEnd = blockStart + Math.Min(blockSize, game.Length - blockStart);
            GameBlock block = blocks[blockIndex];
            if (blockEnd <= firstFuture && block.LatestEnd.Time <= displayStart)
            {
                continue;
            }

            if (bmz && view.Scale != 0 && view.Y(block.MinHead) >= firstHeadY
                && (view.Y(block.MaxTail) <= view.Judge || !double.IsFinite(view.Y(block.MinTail))))
            {
                // 判定線下の有限な尾で対を除きます。範囲の両極で非有限な尾の可能性があれば頭だけの候補も調べます。
                int firstCap = Math.Max(blockStart, firstFuture);
                capVisits += firstCap == blockStart && block.Caps is { } caps
                    ? CollectGroupedCaps(caps, view, frame, firstHeadY, centered)
                    : CollectBmzCaps(view, frame, firstCap, blockEnd, block.Ordered, firstHeadY, centered);
            }

            if (blockStart >= firstFuture && blockEnd <= last
                && (usesLr2Clock || block.EarliestEnd > displayStart) && (!hasCutoff || block.LatestEnd.CompareTo(cutoff) < 0))
            {
                // 新方式は頭の採否と尾までの距離を分離します。負SPでは座標順が逆の区間だけが正の胴です。
                if (view.Scale > 0)
                {
                    AddVisible(block.Intervals, view, bodies, bottomLimit);
                }
                if (view.Scale < 0 || open)
                {
                    AddVisible(block.Reversed, view, bodies, bottomLimit);
                }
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
                    double tail = endBeyondCutoff ? 0 : view.Y(note.End.Game);
                    if (bmz)
                    {
                        if (double.IsFinite(tail) && tail > view.Judge)
                        {
                            continue;
                        }
                        AddBmzTail(frame, note, tail, firstHeadY, centered);
                    }
                    frame.AddMark(new PlaybackChartViewerMarkAt(lane, note.Kind, view.Judge, start, 0));
                    AddClipped(tail, view.Judge, view.Height, bodies);
                }
                else
                {
                    double head = view.Y(note.Start.Game);
                    double tail = endBeyondCutoff ? 0 : view.Y(note.End.Game);
                    if (open && tail > head)
                    {
                        (tail, head) = (head, tail);
                    }
                    AddClipped(tail, head, bottomLimit, bodies);
                }
            }
        }
        return capVisits;
    }

    // 上端に掛かる頭は実座標で残します。有限な尾が判定線より下なら対を除き、表現できない尾は頭の採否に使いません。
    private int CollectBmzCaps(PlaybackChartViewerProjection view, PlaybackChartViewerFrame frame, int first, int end, bool ordered,
        double firstHeadY, bool centered)
    {
        int visits = 0;
        for (int i = first; i < end; i++)
        {
            visits++;
            PlaybackChartViewerLong note = game[i];
            double head = view.Y(note.Start.Game);
            if (head < firstHeadY && ordered)
            {
                break;
            }
            if (head < firstHeadY || !double.IsFinite(head))
            {
                continue;
            }

            double tail = view.Y(note.End.Game);
            bool finiteTail = double.IsFinite(tail);
            if ((finiteTail ? tail : head) > view.Judge)
            {
                continue;
            }
            frame.AddMark(new PlaybackChartViewerMarkAt(lane, note.Kind, Math.Min(head, view.Judge), note.Start.Key, 0), centered);
            AddBmzTail(frame, note, tail, firstHeadY, centered);

            // 単調なブロックでは両端が同じ画素行に収まる後続の対を飛ばします。
            if (ordered && i + 1 < end && finiteTail && tail >= firstHeadY && view.Row(head) == view.Row(tail))
            {
                int row = view.Row(tail);
                int left = i + 1;
                int right = end;
                while (left < right)
                {
                    int mid = left + (right - left) / 2;
                    double y = view.Y(game[mid].End.Game);
                    if (y >= firstHeadY && view.Row(y) == row)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }
                i = left - 1;
            }
        }
        return visits;
    }

    private void AddBmzTail(PlaybackChartViewerFrame frame, PlaybackChartViewerLong note, double tail, double firstHeadY, bool centered)
    {
        // 枠外の尾を上端へ寄せず、実際に掛かる部分だけを描画側に渡します。
        if (note.Kind != PlaybackChartViewerMarkKind.Long && double.IsFinite(tail) && (centered ? tail >= firstHeadY : tail > 0))
        {
            frame.AddMark(new PlaybackChartViewerMarkAt(lane, note.Kind, tail, note.End.Key, 0), centered);
        }
    }

    private CapBlock BuildCaps(int first, int count, CancellationToken cancellationToken)
    {
        var shapes = new HashSet<(Distance Head, Distance Tail, PlaybackChartViewerMarkKind Kind)>();
        var distinct = new List<int>(count);
        bool foldedTails = false;
        for (int i = first; i < first + count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerLong note = game[i];
            // ブロック全体が未来なら、同じ形・種別の後続対は最初と同じ描画行になります。
            if (shapes.Add((note.Start.Game, note.End.Game, note.Kind)))
            {
                foldedTails |= distinct.Count > 0 && game[distinct[^1]].End.Game.CompareTo(note.End.Game) > 0;
                distinct.Add(i);
            }
        }

        int[] pairs = distinct.ToArray();
        CapRange root = Build(0, pairs.Length);
        CapBounds all = root.Bounds;
        if (!foldedTails || root.Before == null || all.Kind == null || !double.IsFinite(all.MinHead.Value)
            || !double.IsFinite(all.MaxHead.Value) || !double.IsFinite(all.MinTail.Value) || !double.IsFinite(all.MaxTail.Value))
        {
            return new CapBlock(pairs, root, []);
        }

        // 判定線の上下に尾が交互に並ぶと、時刻順の木だけでは全対まで降りてしまいます。
        // 尾の座標順で採用範囲を求め、その範囲で時刻順が最初の対を取り出せるようにします。
        distinct.Sort((a, b) => game[a].End.Game.CompareTo(game[b].End.Game));
        var tails = new CapTail[distinct.Count];
        int earliest = int.MaxValue;
        for (int i = distinct.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            earliest = Math.Min(earliest, distinct[i]);
            tails[i] = new CapTail(distinct[i], earliest);
        }
        return new CapBlock(pairs, root, tails);

        CapRange Build(int start, int end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackChartViewerLong note = game[pairs[start]];
            var bounds = new CapBounds(note.Start.Game, note.Start.Game, note.End.Game, note.End.Game, note.Kind);
            if (end - start <= 8)
            {
                for (int i = start + 1; i < end; i++)
                {
                    note = game[pairs[i]];
                    bounds = bounds.Merge(new CapBounds(note.Start.Game, note.Start.Game, note.End.Game, note.End.Game, note.Kind));
                }
                return new CapRange(start, end, bounds, null, null);
            }

            int middle = start + (end - start) / 2;
            CapRange before = Build(start, middle);
            CapRange after = Build(middle, end);
            return new CapRange(start, end, before.Bounds.Merge(after.Bounds), before, after);
        }
    }

    // 未来ブロック内の時系列を保ちながら、両端の投影が行ごとに一定の範囲をまとめます。
    private int CollectGroupedCaps(CapBlock block, PlaybackChartViewerProjection view, PlaybackChartViewerFrame frame,
        double firstHeadY, bool centered)
    {
        return Visit(block.Root);

        int Visit(CapRange range)
        {
            CapBounds bounds = range.Bounds;
            double headBottom = view.Y(bounds.MinHead);
            double headTop = view.Y(bounds.MaxHead);
            double tailBottom = view.Y(bounds.MinTail);
            double tailTop = view.Y(bounds.MaxTail);

            if (headBottom < firstHeadY || double.IsFinite(tailBottom) && tailTop > view.Judge)
            {
                return 1;
            }

            bool unprojectableTail = bounds.MinTail == bounds.MaxTail && !double.IsFinite(tailTop);
            bool oneHeadRow = double.IsFinite(headBottom) && headTop >= firstHeadY
                && view.Row(Math.Min(headTop, view.Judge)) == view.Row(Math.Min(headBottom, view.Judge));
            bool allEligible = unprojectableTail ? headBottom <= view.Judge : double.IsFinite(tailTop) && tailBottom <= view.Judge;

            bool tailVisible = bounds.Kind != PlaybackChartViewerMarkKind.Long && !unprojectableTail && TailInView(tailBottom);
            if (bounds.Kind is { } kind && oneHeadRow && allEligible
                && (!tailVisible || TailInView(tailTop) && view.Row(tailTop) == view.Row(tailBottom)))
            {
                int candidateVisits = 1;
                bool sameEdgeRow = centered && headBottom < 0 && tailVisible && view.Row(headBottom) == view.Row(tailBottom);
                int head = !sameEdgeRow || headBottom >= tailBottom
                    ? Representative(range, tail: false, headBottom, ref candidateVisits) : int.MaxValue;
                int tail = tailVisible && (!sameEdgeRow || tailBottom >= headBottom)
                    ? Representative(range, tail: true, tailBottom, ref candidateVisits) : int.MaxValue;

                // 負Y行では最も見える端、ほかは時系列の先頭を元の点のまま残します。
                // 頭と尾が同じ行に重なる場合も、対の順序と同じ対では頭が先という規則を保ちます。
                if (tail < head)
                {
                    AddBmzTail(frame, game[tail], view.Y(game[tail].End.Game), firstHeadY, centered);
                }
                if (head != int.MaxValue)
                {
                    PlaybackChartViewerLong note = game[head];
                    frame.AddMark(new PlaybackChartViewerMarkAt(lane, kind, Math.Min(view.Y(note.Start.Game), view.Judge), note.Start.Key, 0), centered);
                }
                if (tail != int.MaxValue && tail >= head)
                {
                    AddBmzTail(frame, game[tail], view.Y(game[tail].End.Game), firstHeadY, centered);
                }
                return candidateVisits;
            }

            int visits = 1;
            if (ReferenceEquals(range, block.Root) && block.Tails.Length > 0 && oneHeadRow && double.IsFinite(headTop) && (!centered || headTop >= 0)
                && view.Scale > 0 && double.IsFinite(view.Scale) && double.IsFinite(tailBottom) && double.IsFinite(tailTop)
                && tailBottom > view.Judge && tailTop <= view.Judge)
            {
                int left = 0;
                int right = block.Tails.Length - 1;
                while (left < right)
                {
                    visits++;
                    int mid = left + (right - left) / 2;
                    if (view.Y(game[block.Tails[mid].Pair].End.Game) > view.Judge)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }

                // 尾は判定線へ丸めず、実際に残る最下点の行を使います。負Yの中心基準は従来の最も見える端の探索へ戻します。
                visits++;
                CapTail first = block.Tails[left];
                double bottom = view.Y(game[first.Pair].End.Game);
                if (bounds.Kind == PlaybackChartViewerMarkKind.Long || !TailInView(bottom)
                    || TailInView(tailTop) && (!centered || tailTop >= 0) && view.Row(tailTop) == view.Row(bottom))
                {
                    int pair = first.Earliest;
                    return visits + CollectBmzCaps(view, frame, pair, pair + 1, ordered: false, firstHeadY, centered);
                }
            }

            if (range.Before is { } before && range.After is { } after)
            {
                return visits + Visit(before) + Visit(after);
            }

            for (int i = range.Start; i < range.End; i++)
            {
                int pair = block.Pairs[i];
                visits += CollectBmzCaps(view, frame, pair, pair + 1, ordered: false, firstHeadY, centered);
            }
            return visits;
        }

        int Representative(CapRange range, bool tail, double maximumY, ref int visits)
        {
            int index = block.Pairs[range.Start];
            if (!centered || maximumY >= 0)
            {
                return index;
            }

            // PMSで負Yの行は、等しい最大Yを持つ対のうち最初を、範囲の上界から探します。
            while (range.Before is { } before && range.After is { } after)
            {
                visits++;
                double beforeMaximum = view.Y(tail ? before.Bounds.MinTail : before.Bounds.MinHead);
                range = beforeMaximum == maximumY ? before : after;
            }
            for (int i = range.Start; i < range.End; i++)
            {
                visits++;
                index = block.Pairs[i];
                if (view.Y(tail ? game[index].End.Game : game[index].Start.Game) == maximumY)
                {
                    break;
                }
            }
            return index;
        }

        bool TailInView(double y) => centered ? y >= firstHeadY : y > 0;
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

    private static Interval[] Unite(ReadOnlySpan<PlaybackChartViewerLong> notes, PlaybackChartViewerMode mode,
        bool allowReversed, CancellationToken cancellationToken, bool reversedOnly = false)
    {
        var intervals = new List<Interval>(notes.Length);
        foreach (PlaybackChartViewerLong note in notes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Distance start = note.Start.Coordinate(mode);
            Distance end = note.End.Coordinate(mode);
            if (reversedOnly || allowReversed && end.CompareTo(start) < 0)
            {
                (start, end) = (end, start);
            }
            if (double.IsFinite(start.Value) && double.IsFinite(end.Value) && end.CompareTo(start) > 0)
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
            if (count == 0 || intervals[count - 1].End.CompareTo(interval.Start) < 0)
            {
                intervals[count++] = interval;
            }
            else if (interval.End.CompareTo(intervals[count - 1].End) > 0)
            {
                intervals[count - 1] = intervals[count - 1] with { End = interval.End };
            }
        }

        return intervals.GetRange(0, count).ToArray();
    }

    private static void AddVisible(Interval[] intervals, PlaybackChartViewerProjection view,
        List<PlaybackChartViewerBody> bodies, double bottomLimit)
    {
        bool reverse = view.Scale < 0;
        double Bottom(int i) => view.Y(reverse ? intervals[^(i + 1)].End : intervals[i].Start);
        double Top(int i) => view.Y(reverse ? intervals[^(i + 1)].Start : intervals[i].End);

        int i = 0;
        int right = intervals.Length;
        while (i < right)
        {
            int mid = i + (right - i) / 2;
            if (Top(mid) >= bottomLimit)
            {
                i = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        while (i < intervals.Length && Bottom(i) > 0)
        {
            double bottom = Bottom(i);
            double top = Top(i++);
            while (top > 0 && i < intervals.Length)
            {
                double rowTop = view.Row(top) / view.Dpi;
                if (Bottom(i) < rowTop || Bottom(i) <= 0)
                {
                    break;
                }

                // 同一物理行の微小区間はYでまとめて飛ばし、大きな演奏座標への逆変換を避けます。
                int left = i + 1;
                right = intervals.Length;
                while (left < right)
                {
                    int mid = left + (right - left) / 2;
                    if (Bottom(mid) >= rowTop && Bottom(mid) > 0)
                    {
                        left = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }

                top = Top(left - 1);
                i = left;
            }

            AddClipped(top, bottom, bottomLimit, bodies);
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

    private readonly record struct GameBlock(Interval[] Intervals, Interval[] Reversed, TimeSpan EarliestEnd,
        PlaybackChartViewerKey LatestEnd, TimeSpan LatestEndThroughBlock, Distance MinHead, Distance MinTail, Distance MaxTail, bool Ordered, CapBlock? Caps);

    private sealed record CapBlock(int[] Pairs, CapRange Root, CapTail[] Tails);

    private readonly record struct CapTail(int Pair, int Earliest);

    private sealed record CapRange(int Start, int End, CapBounds Bounds, CapRange? Before, CapRange? After);

    private readonly record struct CapBounds(Distance MinHead, Distance MaxHead, Distance MinTail, Distance MaxTail, PlaybackChartViewerMarkKind? Kind)
    {
        /// <summary>二つの時系列範囲を覆う座標と、共通ならノーツ種別を返します。</summary>
        internal CapBounds Merge(CapBounds other) => new(
            Min(MinHead, other.MinHead), Max(MaxHead, other.MaxHead), Min(MinTail, other.MinTail), Max(MaxTail, other.MaxTail),
            Kind == other.Kind ? Kind : null);

        private static Distance Min(Distance a, Distance b) => a.CompareTo(b) <= 0 ? a : b;
        private static Distance Max(Distance a, Distance b) => a.CompareTo(b) >= 0 ? a : b;
    }

    private readonly record struct Interval(Distance Start, Distance End);
}
