#nullable enable
using System;

namespace BeMusicSeeker.Models;

/// <summary>
/// 間引いた後に描く注記の一行です。左は同じ時刻・拍の小節番号・SCROLL・STOPをまとめ、右はBPMだけを持ちます。
/// </summary>
/// <param name="IsRight">レーン右外に描くBPMの行かどうかです。</param>
/// <param name="Y">代表の点の、行へ揃える前のY座標（DIP）です。</param>
/// <param name="Key">代表の点の時刻・拍です。</param>
/// <param name="Measure">小節番号です。</param>
/// <param name="Scroll">SCROLL倍率です。</param>
/// <param name="BpmOrStop">右ではBPM、左ではSTOP秒数です。</param>
internal readonly record struct PlaybackChartViewerAnnotationAt(bool IsRight, double Y, PlaybackChartViewerKey Key,
    int? Measure, double? Scroll, double? BpmOrStop)
{
    /// <summary>注記の文字の高さです。代表どうしがこれ未満に近づくと片方を表示しません。</summary>
    internal const double Height = 12;
}

internal sealed partial class PlaybackChartViewerData
{
    private const int MeasurePriority = 3;
    private const int ScrollPriority = 2;
    private const int StopPriority = 1;

    private PlaybackChartViewerPointIndex? measureIndex;
    private PlaybackChartViewerPointIndex? scrollIndex;
    private PlaybackChartViewerPointIndex? stopIndex;
    private PlaybackChartViewerPointIndex? bpmIndex;

    /// <summary>
    /// 注記を譜面座標で固定した区間ごとの代表に絞り、画面内の行をフレームへ加えます。
    /// 表示の有無を再生位置・画面端・物理画素行から独立させ、密集したSTOPやSCROLLでも注記が入れ替わらないようにします。
    /// </summary>
    /// <remarks>
    /// 画面の上下端の外にある隣の区間も候補に含め、注記が画面へ入るときに表示中の注記を消しません。
    /// 区間の数は画面の高さを文字の高さで割った程度で、譜面の注記数によらず各系列を区間ごとの二分探索で飛びます。
    /// </remarks>
    private void CollectAnnotations(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey upper,
        PlaybackChartViewerFrame frame)
    {
        PlaybackChartViewerSettings settings = frame.Settings;
        PlaybackChartViewerPointIndex? measures = settings.ShowMeasureNumbers ? measureIndex : null;
        PlaybackChartViewerPointIndex? scrolls = settings.ShowScroll ? scrollIndex : null;
        PlaybackChartViewerPointIndex? stops = settings.ShowStop ? stopIndex : null;
        PlaybackChartViewerPointIndex? bpms = settings.ShowBpm ? bpmIndex : null;
        if (measures == null && scrolls == null && stops == null && bpms == null)
        {
            return;
        }

        double bucketsPerUnit = view.Scale / PlaybackChartViewerAnnotationAt.Height;
        double firstBucket = Math.Floor(view.Coordinate(view.Height) * bucketsPerUnit) - 1;
        double lastBucket = Math.Floor(view.Coordinate(0) * bucketsPerUnit) + 1;
        if (!double.IsFinite(firstBucket) || !double.IsFinite(lastBucket) || lastBucket - firstBucket >= Array.MaxLength)
        {
            return;
        }

        int count = (int)(lastBucket - firstBucket) + 1;
        if (frame.AnnotationBuckets.Length < count)
        {
            frame.AnnotationBuckets = new PlaybackChartViewerAnnotationCandidate[count];
        }

        Span<PlaybackChartViewerAnnotationCandidate> buckets = frame.AnnotationBuckets.AsSpan(0, count);
        if (measures != null || scrolls != null || stops != null)
        {
            buckets.Clear();
            measures?.CollectAnnotations(view, start, upper, PlaybackChartViewerAnnotationAt.Height, firstBucket, MeasurePriority, buckets);
            scrolls?.CollectAnnotations(view, start, upper, PlaybackChartViewerAnnotationAt.Height, firstBucket, ScrollPriority, buckets);
            stops?.CollectAnnotations(view, start, upper, PlaybackChartViewerAnnotationAt.Height, firstBucket, StopPriority, buckets);
            AddVisible(isRight: false, buckets);
        }

        if (bpms != null)
        {
            buckets.Clear();
            bpms.CollectAnnotations(view, start, upper, PlaybackChartViewerAnnotationAt.Height, firstBucket, 1, buckets);
            AddVisible(isRight: true, buckets);
        }

        void AddVisible(bool isRight, ReadOnlySpan<PlaybackChartViewerAnnotationCandidate> candidates)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                PlaybackChartViewerAnnotationCandidate candidate = candidates[i];
                double y = view.Y(candidate.Coordinate);
                if (candidate.Priority == 0 || y < 0 || y > view.Height
                    // 隠れた代表も隣を抑えるため、表示の連鎖で結果が窓の端から変わることはありません。
                    || i + 1 < candidates.Length && Hides(candidates[i + 1], candidate, sameWins: true)
                    || i > 0 && Hides(candidates[i - 1], candidate, sameWins: false))
                {
                    continue;
                }

                frame.Annotations.Add(isRight
                    ? new PlaybackChartViewerAnnotationAt(true, y, candidate.Key, null, null, candidate.Value)
                    : Merge(candidate, y));
            }
        }

        bool Hides(PlaybackChartViewerAnnotationCandidate neighbor, PlaybackChartViewerAnnotationCandidate candidate, bool sameWins)
            => neighbor.Priority != 0
                && Math.Abs(neighbor.Coordinate - candidate.Coordinate) * view.Scale < PlaybackChartViewerAnnotationAt.Height
                && (neighbor.Priority > candidate.Priority || sameWins && neighbor.Priority == candidate.Priority);

        PlaybackChartViewerAnnotationAt Merge(PlaybackChartViewerAnnotationCandidate candidate, double y)
        {
            int? measure = candidate.Priority == MeasurePriority ? (int)candidate.Value : null;
            double? scroll = candidate.Priority == ScrollPriority ? candidate.Value
                : candidate.Priority > ScrollPriority && scrolls != null && scrolls.TryFindValue(candidate.Key, out double s) ? s : null;
            double? stop = candidate.Priority == StopPriority ? candidate.Value
                : stops != null && stops.TryFindValue(candidate.Key, out double t) ? t : null;
            return new PlaybackChartViewerAnnotationAt(false, y, candidate.Key, measure, scroll, stop);
        }
    }
}
