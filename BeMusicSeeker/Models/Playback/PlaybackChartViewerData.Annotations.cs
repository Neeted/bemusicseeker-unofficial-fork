#nullable enable
using System;
using System.Collections.Generic;

namespace BeMusicSeeker.Models;

/// <summary>
/// 間引いた後に描く注記の一行です。左は同じ時刻・拍の小節番号・SCROLL・STOPをまとめ、右はBPMだけを持ちます。
/// </summary>
/// <param name="IsRight">レーン右外に描くBPMの行かどうかです。</param>
/// <param name="Y">配置した点の、行へ揃える前のY座標（DIP）です。</param>
/// <param name="Key">配置した点の時刻・拍です。</param>
/// <param name="Measure">小節番号です。</param>
/// <param name="Scroll">SCROLL倍率です。</param>
/// <param name="BpmOrStop">右ではBPM、左ではSTOP秒数です。</param>
internal readonly record struct PlaybackChartViewerAnnotationAt(bool IsRight, double Y, PlaybackChartViewerKey Key,
    int? Measure, double? Scroll, double? BpmOrStop)
{
    /// <summary>注記の文字の高さです。配置する注記どうしはこれ以上離します。</summary>
    internal const double Height = 12;
}

internal sealed partial class PlaybackChartViewerData
{
    private PlaybackChartViewerPointIndex? measureIndex;
    private PlaybackChartViewerPointIndex? scrollIndex;
    private PlaybackChartViewerPointIndex? stopIndex;
    private PlaybackChartViewerPointIndex? bpmIndex;

    /// <summary>
    /// 譜面の先頭から詰めた注記の配置のうち、画面内の行をフレームへ加えます。
    /// 基本配置は表示索引・表示方式・尺度・表示設定が同じ間はフレームに保持し、画面端に必要な範囲まで延ばします。
    /// </summary>
    /// <remarks>
    /// 演奏軸で判定線を過ぎた点や上端の打切りより先の点は描かないだけで、配置には残します。
    /// SP補間中は倍率1での基本配置を共有し、投影後に重なる候補を除いて、空いた位置には画面内のSCROLLだけを補います。
    /// </remarks>
    private void CollectAnnotations(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey upper,
        PlaybackChartViewerFrame frame)
    {
        PlaybackChartViewerSettings settings = frame.Settings;
        (bool Measure, bool Scroll, bool Stop, bool Bpm) shown = (settings.Skin.ShowMeasureNumbers && measureIndex != null,
            settings.Skin.ShowScroll && scrollIndex != null, settings.Skin.ShowStop && stopIndex != null, settings.Skin.ShowBpm && bpmIndex != null);
        if (shown == default)
        {
            // 以前の表示索引の配置を作業領域に残さないようにします。
            frame.AnnotationLayout = null;
            return;
        }

        PlaybackChartViewerPointIndex? scrolls = shown.Scroll ? scrollIndex : null;
        PlaybackChartViewerPointIndex? stops = shown.Stop ? stopIndex : null;
        if (view.Scale == 0)
        {
            // 物理行を集約した後の短線から各側の一行を採ります。SP=0や全閉でも時計・演出には干渉しません。
            PlaybackChartViewerMarkAt? left = null;
            foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
            {
                if (mark.Kind == PlaybackChartViewerMarkKind.Bpm)
                {
                    frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(true, view.Judge, mark.Key, null, null, mark.Value));
                }
                else if (mark.Kind == PlaybackChartViewerMarkKind.Measure && shown.Measure
                    || mark.Kind == PlaybackChartViewerMarkKind.Scroll && left?.Kind != PlaybackChartViewerMarkKind.Measure
                    || mark.Kind == PlaybackChartViewerMarkKind.Stop && left == null)
                {
                    left = mark;
                }
            }
            if (left is { } line)
            {
                AddLeft(view.Judge, line.Key, line.Value, line.Kind == PlaybackChartViewerMarkKind.Measure ? 3
                    : line.Kind == PlaybackChartViewerMarkKind.Scroll ? 2 : 1);
            }
            return;
        }

        double layoutScale = view.Interpolating || !double.IsFinite(view.Scale) ? view.BaseScale : Math.Abs(view.Scale);
        PlaybackChartViewerAnnotationLayout? layout = frame.AnnotationLayout;
        if (layout == null || !layout.Matches(this, view.Mode, layoutScale, shown))
        {
            layout = new PlaybackChartViewerAnnotationLayout(this, view.Mode, layoutScale, shown.Measure ? measureIndex : null,
                scrolls, stops, shown.Bpm ? bpmIndex : null);
            frame.AnnotationLayout = layout;
        }

        PlaybackChartViewerPointIndex? supplements = view.Mode == PlaybackChartViewerMode.Game && scrolls != null
            && (view.Interpolating || scrolls.HasReversedGameOrder) ? scrolls : null;
        List<double> occupied = frame.LeftAnnotationRows;
        layout.Prepare(view);
        AddRows(layout.Measures, priority: 3);
        AddRows(layout.Scrolls, priority: 2);
        AddRows(layout.Stops, priority: 1);
        AddRows(layout.Bpms, priority: 0);
        if (supplements != null)
        {
            AddScrollSupplements(supplements);
        }

        void AddLeft(double y, PlaybackChartViewerKey key, double value, int priority)
        {
            // 優先の低い注記も同じ時刻・拍なら同じ行で示します。
            double? scroll = priority == 2 ? value
                : priority > 2 && scrolls != null && scrolls.TryFindValue(key, out double s) ? s : null;
            double? stop = priority == 1 ? value
                : stops != null && stops.TryFindValue(key, out double t) ? t : null;
            frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(false, y, key, priority == 3 ? (int)value : null, scroll, stop));
        }

        void AddScrollSupplements(PlaybackChartViewerPointIndex index)
        {
            double maxY = view.Height;
            const double height = PlaybackChartViewerAnnotationAt.Height;
            // 画面の下から順に、既に表示する行から上下に文字の高さ分を空けて探します。
            for (int i = occupied.Count - 1; i >= -1 && maxY >= 0; i--)
            {
                double minY = i >= 0 ? ClearYBelow(occupied[i]) : 0;
                while (index.TryFindScrollMark(view, start, upper, settings.Skin.EventLineThickness, minY, maxY, out PlaybackChartViewerMark mark))
                {
                    double y = view.Y(mark.Point.Game);
                    frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(false, y, mark.Point.Key, null, mark.Value, null));
                    maxY = ClearYAbove(y);
                }

                if (i >= 0)
                {
                    maxY = Math.Min(maxY, ClearYAbove(occupied[i]));
                }
            }

            // 間隔が丸めで文字の高さを下回る場合だけ、一つ外側の表現可能なYまで離します。
            static double ClearYBelow(double y)
            {
                double boundary = y + height;
                return boundary - y < height ? Math.BitIncrement(boundary) : boundary;
            }

            static double ClearYAbove(double y)
            {
                double boundary = y - height;
                return y - boundary < height ? Math.BitDecrement(boundary) : boundary;
            }
        }

        void AddRows(PlaybackChartViewerAnnotationLayout.Chain? chain, int priority)
        {
            if (chain == null)
            {
                return;
            }

            IReadOnlyList<PlaybackChartViewerPlacedAnnotation> placed = chain.FrameRows;
            double previousY = double.PositiveInfinity;
            int i = chain.FirstInView(view);
            while (i < placed.Count)
            {
                PlaybackChartViewerPlacedAnnotation annotation = placed[i++];
                double y = view.Y(annotation.Coordinate);
                if (y < 0 || y > view.Height)
                {
                    break;
                }
                if (view.Mode == PlaybackChartViewerMode.Game && (annotation.Key.CompareTo(start) < 0 || annotation.Key.CompareTo(upper) >= 0))
                {
                    continue;
                }

                if (view.DrawStyle.HasValue && Math.Abs(y - previousY) < PlaybackChartViewerAnnotationAt.Height)
                {
                    // 0に近いSPでも同じ文字幅に集まる候補を逐一処理しません。
                    int right = placed.Count;
                    while (i < right)
                    {
                        int mid = i + (right - i) / 2;
                        if (Math.Abs(view.Y(placed[mid].Coordinate) - previousY) < PlaybackChartViewerAnnotationAt.Height)
                        {
                            i = mid + 1;
                        }
                        else
                        {
                            right = mid;
                        }
                    }
                    continue;
                }
                if (priority == 0)
                {
                    frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(true, y, annotation.Key, null, null, annotation.Value));
                    previousY = y;
                    continue;
                }

                if (supplements != null || view.DrawStyle.HasValue)
                {
                    int index = occupied.BinarySearch(y);
                    if (index >= 0)
                    {
                        continue;
                    }
                    index = ~index;
                    if (view.DrawStyle.HasValue && (index > 0 && y - occupied[index - 1] < PlaybackChartViewerAnnotationAt.Height
                        || index < occupied.Count && occupied[index] - y < PlaybackChartViewerAnnotationAt.Height))
                    {
                        continue;
                    }
                    occupied.Insert(index, y);
                }
                previousY = y;
                AddLeft(y, annotation.Key, annotation.Value, priority);
            }
        }
    }
}
