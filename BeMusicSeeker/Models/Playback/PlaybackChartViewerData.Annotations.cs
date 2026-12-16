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
    /// 配置は表示索引・表示方式・尺度・表示設定が同じ間はフレームに保持し、画面の上端に必要な範囲まで延ばします。
    /// </summary>
    /// <remarks>
    /// 演奏軸で判定線を過ぎた点や上端の打切りより先の点は描かないだけで、配置には残します。
    /// 元の行はそのままに、逆走で注記が欠けるときだけ、画面内にあるSCROLLを空いた位置に補います。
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
        PlaybackChartViewerAnnotationLayout? layout = frame.AnnotationLayout;
        if (layout == null || !layout.Matches(this, view.Mode, view.Scale, shown))
        {
            layout = new PlaybackChartViewerAnnotationLayout(this, view.Mode, view.Scale, shown.Measure ? measureIndex : null,
                scrolls, stops, shown.Bpm ? bpmIndex : null);
            frame.AnnotationLayout = layout;
        }

        double top = view.Coordinate(0);
        double bottom = view.Coordinate(view.Height);
        if (!double.IsFinite(top) || !double.IsFinite(bottom))
        {
            return;
        }

        PlaybackChartViewerPointIndex? reversedScrolls = view.Mode == PlaybackChartViewerMode.Game && scrolls is { HasReversedGameOrder: true }
            ? scrolls : null;
        List<double> occupied = frame.LeftAnnotationRows;
        layout.ExtendTo(top);
        AddRows(layout.Measures, priority: 3);
        AddRows(layout.Scrolls, priority: 2);
        AddRows(layout.Stops, priority: 1);
        AddRows(layout.Bpms, priority: 0);
        if (reversedScrolls != null)
        {
            AddScrollSupplements(reversedScrolls);
        }

        void AddScrollSupplements(PlaybackChartViewerPointIndex index)
        {
            occupied.Sort();
            (double Low, double High) lineRange = PlaybackChartViewerPointIndex.BottomAnchoredCoordinateRange(view, settings.Skin.EventLineThickness);
            double maxY = view.Height;
            const double height = PlaybackChartViewerAnnotationAt.Height;
            // 画面の下から順に、既に表示する行から上下に文字の高さ分を空けて探します。
            for (int i = occupied.Count - 1; i >= -1 && maxY >= 0; i--)
            {
                double minY = i >= 0 ? ClearYBelow(occupied[i]) : 0;
                while (index.TryFindFirstReversedGameMark(view, start, upper, lineRange, minY, maxY, out PlaybackChartViewerMark mark))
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

            IReadOnlyList<PlaybackChartViewerPlacedAnnotation> placed = chain.Placed;
            for (int i = chain.LowerPlaced(bottom); i < placed.Count && placed[i].Coordinate <= top; i++)
            {
                PlaybackChartViewerPlacedAnnotation annotation = placed[i];
                double y = view.Y(annotation.Coordinate);
                if (y < 0 || y > view.Height
                    || view.Mode == PlaybackChartViewerMode.Game
                        && (annotation.Key.CompareTo(start) < 0 || annotation.Key.CompareTo(upper) >= 0))
                {
                    continue;
                }

                if (priority == 0)
                {
                    frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(true, y, annotation.Key, null, null, annotation.Value));
                    continue;
                }

                if (reversedScrolls != null)
                {
                    occupied.Add(y);
                }

                // 配置した点と同じ時刻・拍の優先の低い注記は、その点に重なるため配置されず、同じ行にまとめて示します。
                double? scroll = priority == 2 ? annotation.Value
                    : priority > 2 && scrolls != null && scrolls.TryFindValue(annotation.Key, out double s) ? s : null;
                double? stop = priority == 1 ? annotation.Value
                    : stops != null && stops.TryFindValue(annotation.Key, out double t) ? t : null;
                frame.Annotations.Add(new PlaybackChartViewerAnnotationAt(false, y, annotation.Key,
                    priority == 3 ? (int)annotation.Value : null, scroll, stop));
            }
        }
    }
}
