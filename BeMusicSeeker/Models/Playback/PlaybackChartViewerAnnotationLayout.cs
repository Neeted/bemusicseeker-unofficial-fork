#nullable enable
using System;
using System.Collections.Generic;

namespace BeMusicSeeker.Models;

/// <summary>配置した注記の一点です。</summary>
/// <param name="Coordinate">表示方式の軸での譜面座標です。</param>
/// <param name="Key">同じ時刻・拍の注記をまとめ、演奏軸の表示範囲を判定する元の点です。</param>
/// <param name="Value">小節番号、倍率、秒数、BPMの値です。</param>
internal readonly record struct PlaybackChartViewerPlacedAnnotation(double Coordinate, PlaybackChartViewerKey Key, double Value);

/// <summary>
/// 注記を種類ごとに譜面の先頭から詰めた配置です。結果は譜面・表示方式・尺度・表示設定だけで決まり、
/// 同じ条件の間はビューアの作業領域に置いて、画面の上端に必要な範囲まで延ばしながら使い回します。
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
        double gap = PlaybackChartViewerAnnotationAt.Height / scale;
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
            => index == null ? null : new Chain(index.SortedByCoordinate(mode), mode, gap, higher);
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

    /// <summary>座標 <paramref name="target"/> 以下の注記をすべての種類で配置済みにします。</summary>
    internal void ExtendTo(double target)
    {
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
        private readonly List<PlaybackChartViewerPlacedAnnotation> placed = [];
        private int next;
        private double threshold = double.NegativeInfinity;

        /// <summary>座標順の候補と、先に配置して譲る先になる優先の高い種類から作ります。</summary>
        /// <param name="marks">表示方式の座標、次に時刻・拍の昇順に並んだ候補です。</param>
        /// <param name="mode">座標を取る表示方式です。</param>
        /// <param name="gap">文字の高さに当たる座標の幅です。</param>
        /// <param name="higher">優先の高い種類の配置です。</param>
        internal Chain(PlaybackChartViewerMark[] marks, PlaybackChartViewerMode mode, double gap, Chain[] higher)
        {
            this.marks = marks;
            this.mode = mode;
            this.gap = gap;
            this.higher = higher;
        }

        /// <summary>座標の昇順に並んだ配置済みの注記です。</summary>
        internal IReadOnlyList<PlaybackChartViewerPlacedAnnotation> Placed => placed;

        /// <summary>座標 <paramref name="target"/> 以下の候補を配置し終えるまで、先頭からの続きを詰めます。</summary>
        internal void ExtendTo(double target)
        {
            // 優先の高い種類は、この種類の候補から上へ文字の高さ分先まで確定している必要があります。
            foreach (Chain chain in higher)
            {
                chain.ExtendTo(target + gap);
            }

            while (true)
            {
                next = Math.Max(next, LowerCoordinate(threshold));
                if (next >= marks.Length)
                {
                    return;
                }

                PlaybackChartViewerMark mark = marks[next];
                double coordinate = mark.Point.Coordinate(mode);
                if (coordinate > target)
                {
                    return;
                }

                double blocker = double.NegativeInfinity;
                foreach (Chain chain in higher)
                {
                    blocker = Math.Max(blocker, chain.LastBefore(coordinate + gap));
                }

                // 重なりの判定と次の探索位置を同じ式で求め、丸め誤差で同じ候補を探し直し続けないようにします。
                double clear = blocker + gap;
                if (coordinate < clear)
                {
                    // 優先の高い注記と重なる候補は飛ばし、その注記から文字の高さ分先で次を探します。
                    threshold = clear;
                    continue;
                }

                placed.Add(new PlaybackChartViewerPlacedAnnotation(coordinate, mark.Point.Key, mark.Value));
                threshold = coordinate + gap;
                next++;
            }
        }

        /// <summary>配置済みの注記のうち、座標が <paramref name="low"/> 以上の最初の位置です。</summary>
        internal int LowerPlaced(double low)
        {
            int left = 0;
            int right = placed.Count;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (placed[mid].Coordinate < low)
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
        private double LastBefore(double limit)
        {
            int index = LowerPlaced(limit) - 1;
            return index >= 0 ? placed[index].Coordinate : double.NegativeInfinity;
        }

        private int LowerCoordinate(double coordinate)
        {
            int left = 0;
            int right = marks.Length;
            while (left < right)
            {
                int mid = left + (right - left) / 2;
                if (marks[mid].Point.Coordinate(mode) < coordinate)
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
