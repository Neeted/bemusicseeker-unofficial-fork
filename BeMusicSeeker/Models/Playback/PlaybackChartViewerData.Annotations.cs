#nullable enable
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
    /// 描かない点を配置から外すと、それに譲っていた注記が現れ、再生位置で表示が入れ替わるためです。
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

        layout.ExtendTo(top);
        AddRows(layout.Measures, priority: 3);
        AddRows(layout.Scrolls, priority: 2);
        AddRows(layout.Stops, priority: 1);
        AddRows(layout.Bpms, priority: 0);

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
