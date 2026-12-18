#nullable enable
using System;
using System.Collections.Generic;
using Distance = BeMusicSeeker.Models.PlaybackChartViewerDistance;

namespace BeMusicSeeker.Models;

/// <summary>配置した注記の一点です。</summary>
/// <param name="Coordinate">表示方式の軸での譜面座標です。</param>
/// <param name="Key">同じ時刻・拍の注記をまとめ、演奏軸の表示範囲を判定する元の点です。</param>
/// <param name="Value">小節番号、倍率、秒数、BPMの値です。</param>
internal readonly record struct PlaybackChartViewerPlacedAnnotation(Distance Coordinate, PlaybackChartViewerKey Key, double Value);

/// <summary>
/// 注記を種類ごとに譜面の先頭から詰めた基本配置です。譜面・表示方式・尺度・表示設定だけで決まり、
/// 同じ条件の間はビューアの作業領域に置いて、画面端に必要な範囲まで延ばしながら使い回します。
/// </summary>
/// <remarks>
/// 再生位置や画面端を起点に詰めると、起点の入れ替わりで表示する注記がフレームごとに変わるため、起点を譜面の先頭に固定します。
/// 先頭から詰め直すと長い譜面で毎フレームの費用が大きくなるため、条件が変わるまで結果を保持します。
/// </remarks>
internal sealed class PlaybackChartViewerAnnotationLayout
{
    private readonly PlaybackChartViewerData owner;
    private readonly PlaybackChartViewerMode mode;
    private readonly double scale;
    private readonly (bool Measure, bool Scroll, bool Stop, bool Bpm) shown;

    /// <summary>表示する種類の系列から、配置の作業状態を作ります。</summary>
    internal PlaybackChartViewerAnnotationLayout(PlaybackChartViewerData owner, PlaybackChartViewerMode mode, double scale,
        PlaybackChartViewerPointIndex? measures, PlaybackChartViewerPointIndex? scrolls, PlaybackChartViewerPointIndex? stops,
        PlaybackChartViewerPointIndex? bpms)
    {
        this.owner = owner;
        this.mode = mode;
        this.scale = scale;
        shown = (measures != null, scrolls != null, stops != null, bpms != null);
        bool compensated = owner.SupportsDrawStyle && mode == PlaybackChartViewerMode.Game;
        // 残差付きの座標境界は二点を投影した実Yの12 DIPとは丸めが異なります。
        // 候補の検索だけに丸めの余地を残し、実際に置く行は投影後の間隔で厳密に判定します。
        const double height = PlaybackChartViewerAnnotationAt.Height;
        double searchGap = (compensated ? height - Math.ScaleB(height, -40) : height) / scale;
        Measures = Create(measures, []);
        Scrolls = Create(scrolls, Measures == null ? [] : [Measures]);
        Stops = Create(stops, (Measures, Scrolls) switch
        {
            ({ } measure, { } scroll) => [measure, scroll],
            ({ } measure, null) => [measure],
            (null, { } scroll) => [scroll],
            _ => [],
        });
        Bpms = Create(bpms, []);

        Chain? Create(PlaybackChartViewerPointIndex? index, Chain[] higher)
            => index == null ? null : new Chain(index.SortedByCoordinate(mode), mode, searchGap, higher, compensated);
    }

    /// <summary>配置した小節番号です。</summary>
    internal Chain? Measures { get; }

    /// <summary>配置したSCROLLです。</summary>
    internal Chain? Scrolls { get; }

    /// <summary>配置したSTOPです。</summary>
    internal Chain? Stops { get; }

    /// <summary>配置したBPMです。</summary>
    internal Chain? Bpms { get; }

    /// <summary>同じ表示索引・表示方式・尺度・表示設定で作った配置かを返します。</summary>
    internal bool Matches(PlaybackChartViewerData data, PlaybackChartViewerMode currentMode, double currentScale,
        (bool Measure, bool Scroll, bool Stop, bool Bpm) currentShown)
        => ReferenceEquals(owner, data) && mode == currentMode && scale.Equals(currentScale) && shown == currentShown;

    /// <summary>画面端までの基本配置を延ばし、一定倍率のBMS演奏軸では実際の間隔に合わせて今回の行を決めます。</summary>
    internal void Prepare(PlaybackChartViewerProjection view)
    {
        if (view.DrawStyle.HasValue)
        {
            // 画面外の上位行にも譲るので、下位の種類一つにつき一行先まで必要です。
            int stop = Stops == null ? 0 : 1;
            Measures?.PrepareGame(view, stop + (Scrolls == null ? 0 : 1));
            Scrolls?.PrepareGame(view, stop);
            Stops?.PrepareGame(view, 0);
            Bpms?.PrepareGame(view, 0);
            return;
        }

        double end = view.Scale < 0 ? view.Height : 0;
        Distance target = view.Origin.Offset((view.Judge - end) / view.Scale);
        Measures?.ExtendTo(target);
        Scrolls?.ExtendTo(target);
        Stops?.ExtendTo(target);
        Bpms?.ExtendTo(target);
    }

    /// <summary>一つの種類を先頭から詰めた結果と、続きを詰めるための位置です。</summary>
    internal sealed class Chain
    {
        private readonly PlaybackChartViewerMark[] marks;
        private readonly PlaybackChartViewerMode mode;
        private readonly double gap;
        private readonly Chain[] higher;
        private readonly bool compensated;
        private readonly List<PlaybackChartViewerPlacedAnnotation> placed = [];
        private readonly List<PlaybackChartViewerPlacedAnnotation> projected = [];
        private bool corrected;
        private int next;
        private Distance threshold = double.NegativeInfinity;

        /// <summary>座標順の候補と、先に配置して譲る先になる優先の高い種類から作ります。</summary>
        /// <param name="marks">表示方式の座標、次に時刻・拍の昇順に並んだ候補です。</param>
        /// <param name="mode">座標を取る表示方式です。</param>
        /// <param name="gap">文字の高さに当たる候補検索幅です。演奏軸の最終判定は実Yで行います。</param>
        /// <param name="higher">優先の高い種類の配置です。</param>
        /// <param name="compensated">標準時計のBMS演奏軸に限り、積算と同じく間隔を加えた残差も保持します。</param>
        internal Chain(PlaybackChartViewerMark[] marks, PlaybackChartViewerMode mode, double gap, Chain[] higher, bool compensated)
        {
            this.marks = marks;
            this.mode = mode;
            this.gap = gap;
            this.higher = higher;
            this.compensated = compensated;
        }

        private Distance Advance(Distance value) => compensated ? value.Offset(gap) : value.Value + gap;

        /// <summary>座標の昇順に並んだ基本配置です。投影後の採否によって変えません。</summary>
        internal IReadOnlyList<PlaybackChartViewerPlacedAnnotation> Placed => placed;

        /// <summary>今回の描画に使う配置です。実Yで重なる仮の行があった場合だけ、再判定した画面周辺の行を使います。</summary>
        internal IReadOnlyList<PlaybackChartViewerPlacedAnnotation> FrameRows => corrected ? projected : Placed;

        // 譜面座標と同じ向きに増える実Yです。差を判定するまでは画素行や座標に変換しません。
        private static double Position(PlaybackChartViewerProjection view, Distance coordinate)
            => view.Scale < 0 ? view.Y(coordinate) : -view.Y(coordinate);

        /// <summary>今回の行のうち、譜面座標の小さい側の画面端に達した最初の位置です。</summary>
        internal int FirstInView(PlaybackChartViewerProjection view) => LowerProjected(view, view.Scale < 0 ? 0 : -view.Height, 0);

        private int LowerProjected(PlaybackChartViewerProjection view, double origin, double distance)
        {
            IReadOnlyList<PlaybackChartViewerPlacedAnnotation> rows = FrameRows;
            int left = 0;
            int right = rows.Count;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (Position(view, rows[mid].Coordinate) - origin < distance)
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

        /// <summary>投影した画面端まで基本配置を延ばし、上位を含む仮の配置に重なりがあれば、周辺だけ実Yで詰め直します。</summary>
        /// <param name="view">標準時計のBMSの演奏軸です。</param>
        /// <param name="lookAhead">下位の配置に影響する画面外の行数です。</param>
        internal void PrepareGame(PlaybackChartViewerProjection view, int lookAhead)
        {
            const double height = PlaybackChartViewerAnnotationAt.Height;
            corrected = false;
            bool constant = !view.Interpolating && double.IsFinite(view.Scale);
            double margin = constant ? height * lookAhead : 0;
            double high = (view.Scale < 0 ? view.Height : 0) + margin;

            // 画面端の逆変換では、実Yが端と等しい残差付きの点を初回だけ落とすことがあります。
            int end = 0;
            int right = marks.Length;
            while (end < right)
            {
                int mid = end + (right - end) / 2;
                if (Position(view, marks[mid].Point.Game) <= high)
                {
                    end = mid + 1;
                }
                else
                {
                    right = mid;
                }
            }
            if (end == 0)
            {
                return;
            }
            ExtendTo(marks[end - 1].Point.Game);
            if (!constant)
            {
                // SP補間中は等倍の基本配置に対して、表示するSCROLLだけを別途補います。
                return;
            }

            // 直前の行と上位の行には画面外・打切り後でも譲ります。基本配置の続きには今回の採否を持ち込みません。
            double low = (view.Scale < 0 ? 0 : -view.Height) - margin - height;
            int first = LowerProjected(view, low, 0);
            double previous = first == 0 ? double.NegativeInfinity : Position(view, placed[first - 1].Coordinate);
            int keep = first;
            foreach (Chain chain in higher)
            {
                corrected |= chain.corrected;
            }
            while (!corrected && keep < placed.Count)
            {
                double position = Position(view, placed[keep].Coordinate);
                if (position > high)
                {
                    return;
                }
                if (position - previous < height || position - LastHigher(position) < height)
                {
                    corrected = true;
                    break;
                }
                previous = position;
                keep++;
            }
            if (!corrected)
            {
                return;
            }

            projected.Clear();
            for (int i = first; i < keep; i++)
            {
                projected.Add(placed[i]);
            }

            // 仮の行が落ちたら、それに譲っていた同種・下位の点も候補に戻します。
            // 同じ高さに密集しても、採用した行または上位の行から12 DIP以上離れる点まで一度に飛びます。
            int nextMark = 0;
            while (nextMark < end)
            {
                right = end;
                while (nextMark < right)
                {
                    int mid = nextMark + (right - nextMark) / 2;
                    double position = Position(view, marks[mid].Point.Game);
                    if (position < low || position - previous < height)
                    {
                        nextMark = mid + 1;
                    }
                    else
                    {
                        right = mid;
                    }
                }
                if (nextMark == end)
                {
                    break;
                }

                PlaybackChartViewerMark mark = marks[nextMark++];
                double current = Position(view, mark.Point.Game);
                double blocker = LastHigher(current);
                if (current - blocker < height)
                {
                    previous = blocker;
                    continue;
                }
                projected.Add(new PlaybackChartViewerPlacedAnnotation(mark.Point.Game, mark.Point.Key, mark.Value));
                previous = current;
            }

            double LastHigher(double position)
            {
                double last = double.NegativeInfinity;
                foreach (Chain chain in higher)
                {
                    int i = chain.LowerProjected(view, position, height) - 1;
                    if (i >= 0)
                    {
                        last = Math.Max(last, Position(view, chain.FrameRows[i].Coordinate));
                    }
                }
                return last;
            }
        }

        /// <summary>座標 <paramref name="target"/> 以下の候補を配置し終えるまで、先頭からの続きを詰めます。</summary>
        internal void ExtendTo(Distance target)
        {
            // 優先の高い種類は、この種類の候補から上へ文字の高さ分先まで確定している必要があります。
            foreach (Chain chain in higher)
            {
                chain.ExtendTo(Advance(target));
            }

            while (true)
            {
                next = Math.Max(next, LowerCoordinate(threshold));
                if (next >= marks.Length)
                {
                    return;
                }

                PlaybackChartViewerMark mark = marks[next];
                Distance coordinate = mark.Point.Coordinate(mode);
                if (coordinate.CompareTo(target) > 0)
                {
                    return;
                }

                Distance blocker = double.NegativeInfinity;
                foreach (Chain chain in higher)
                {
                    Distance previous = chain.LastBefore(Advance(coordinate));
                    if (previous.CompareTo(blocker) > 0)
                    {
                        blocker = previous;
                    }
                }

                // 重なりの判定と次の探索位置を同じ式で求め、丸め誤差で同じ候補を探し直し続けないようにします。
                Distance clear = Advance(blocker);
                if (coordinate.CompareTo(clear) < 0)
                {
                    // 優先の高い注記と重なる候補は飛ばし、その注記から文字の高さ分先で次を探します。
                    threshold = clear;
                    continue;
                }

                placed.Add(new PlaybackChartViewerPlacedAnnotation(coordinate, mark.Point.Key, mark.Value));
                threshold = Advance(coordinate);
                next++;
            }
        }

        /// <summary>配置済みの注記のうち、座標が <paramref name="low"/> 以上の最初の位置です。</summary>
        internal int LowerPlaced(Distance low)
        {
            int left = 0;
            int right = placed.Count;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (placed[mid].Coordinate.CompareTo(low) < 0)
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

        /// <summary>座標が <paramref name="limit"/> 未満で最も上にある配置済みの注記の座標です。なければ負の無限大です。</summary>
        private Distance LastBefore(Distance limit)
        {
            int index = LowerPlaced(limit) - 1;
            return index >= 0 ? placed[index].Coordinate : double.NegativeInfinity;
        }

        private int LowerCoordinate(Distance coordinate)
        {
            int left = 0;
            int right = marks.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (marks[mid].Point.Coordinate(mode).CompareTo(coordinate) < 0)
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
    }
}
