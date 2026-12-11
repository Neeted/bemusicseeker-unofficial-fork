#nullable enable
using System;

namespace BeMusicSeeker.Models;

/// <summary>注記の区間ごとに選んだ代表の候補です。<see cref="Priority"/> が0の要素は空です。</summary>
/// <param name="Priority">同じ側での種類の優先です。大きいほど優先します。</param>
/// <param name="Coordinate">表示方式の軸での譜面座標です。</param>
/// <param name="Key">同じ時刻・拍の注記をまとめるための元の点です。</param>
/// <param name="Value">小節番号、倍率、秒数、BPMの値です。</param>
internal readonly record struct PlaybackChartViewerAnnotationCandidate(int Priority, double Coordinate,
    PlaybackChartViewerKey Key, double Value)
{
    /// <summary>同じ区間で、優先が高いか、同じ優先で上（座標、次に時刻・拍が大きい）にある候補を選びます。</summary>
    internal bool Precedes(PlaybackChartViewerAnnotationCandidate other)
    {
        if (Priority != other.Priority)
        {
            return Priority > other.Priority;
        }

        int coordinate = Coordinate.CompareTo(other.Coordinate);
        return coordinate != 0 ? coordinate > 0 : Key.CompareTo(other.Key) > 0;
    }
}

internal sealed partial class PlaybackChartViewerPointIndex
{
    /// <summary>
    /// 譜面座標を尺度でDIPへ換算し、<paramref name="bucketWidth"/> ごとの区間で最も上にある点を候補へ加えます。
    /// 区間は再生位置によらず譜面座標だけで決まるため、スクロール中も同じ点が代表になります。
    /// </summary>
    /// <param name="view">現在の投影です。座標の尺度と演奏軸の範囲だけを使います。</param>
    /// <param name="start">演奏軸で判定線を過ぎた点を除く下限です。</param>
    /// <param name="cutoff">演奏軸で上端の打切りより先の点を除く上限です。</param>
    /// <param name="bucketWidth">区間の幅（DIP）です。</param>
    /// <param name="firstBucket"><paramref name="buckets"/> の先頭要素に対応する区間の番号です。</param>
    /// <param name="priority">この系列の候補の優先です。1以上です。</param>
    /// <param name="buckets">区間ごとの候補です。より優先する候補だけを上書きします。</param>
    internal void CollectAnnotations(PlaybackChartViewerProjection view, PlaybackChartViewerKey start, PlaybackChartViewerKey cutoff,
        double bucketWidth, double firstBucket, int priority, Span<PlaybackChartViewerAnnotationCandidate> buckets)
    {
        double lastBucket = firstBucket + buckets.Length - 1;
        var range = new AnnotationRange(view.Mode, view.Scale / bucketWidth, firstBucket, lastBucket, priority);
        if (view.Mode != PlaybackChartViewerMode.Game)
        {
            CollectBuckets(view.Mode == PlaybackChartViewerMode.Time ? time : beat, range, buckets);
            return;
        }

        int first = LowerTime(start);
        int last = LowerTime(cutoff);
        if (first >= last)
        {
            return;
        }

        if (blocks == null)
        {
            CollectBuckets(game.AsSpan(first, last - first), range, buckets);
            return;
        }

        for (int i = first / blockSize; i <= (last - 1) / blockSize; i++)
        {
            int blockStart = i * blockSize;
            int blockEnd = Math.Min(blockStart + blockSize, game.Length);
            if (first <= blockStart && last >= blockEnd)
            {
                CollectBuckets(blocks[i].Marks, range, buckets);
            }
            else
            {
                // 時刻範囲をまたぐ両端だけは、ブロック内の時系列から厳密に取得します。
                for (int j = Math.Max(first, blockStart); j < Math.Min(last, blockEnd); j++)
                {
                    range.Offer(game[j], buckets);
                }
            }
        }
    }

    /// <summary>同じ時刻・拍にある点の値を返します。複数ある場合は最後の点です。</summary>
    internal bool TryFindValue(PlaybackChartViewerKey key, out double value)
    {
        int index = UpperKey(time, key) - 1;
        if (index >= 0 && time[index].Point.Key == key)
        {
            value = time[index].Value;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>座標順の系列を上から区間ごとに飛び、各区間で最後（最も上）の点だけを調べます。</summary>
    private static void CollectBuckets(ReadOnlySpan<PlaybackChartViewerMark> marks, AnnotationRange range,
        Span<PlaybackChartViewerAnnotationCandidate> buckets)
    {
        int i = LowerBucket(marks, range.LastBucket + 1, range) - 1;
        while (i >= 0)
        {
            double bucket = range.Bucket(marks[i]);
            if (bucket < range.FirstBucket)
            {
                return;
            }

            range.Offer(marks[i], buckets);
            i = LowerBucket(marks[..i], bucket, range) - 1;
        }
    }

    /// <summary>区間の番号が <paramref name="bucket"/> 以上になる最初の位置です。</summary>
    private static int LowerBucket(ReadOnlySpan<PlaybackChartViewerMark> marks, double bucket, AnnotationRange range)
    {
        int left = 0;
        int right = marks.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (range.Bucket(marks[mid]) < bucket)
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

    /// <summary>時刻・拍が <paramref name="key"/> より大きくなる最初の位置です。</summary>
    private static int UpperKey(PlaybackChartViewerMark[] marks, PlaybackChartViewerKey key)
    {
        int left = 0;
        int right = marks.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (marks[mid].Point.Key.CompareTo(key) <= 0)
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

    /// <summary>区間の番号の計算と、範囲内の候補の更新です。</summary>
    private readonly record struct AnnotationRange(PlaybackChartViewerMode Mode, double BucketsPerUnit, double FirstBucket,
        double LastBucket, int Priority)
    {
        // 譜面座標から直接求め、再生位置を引いた値の丸め誤差で区間が変わらないようにします。
        internal double Bucket(PlaybackChartViewerMark mark) => Math.Floor(mark.Point.Coordinate(Mode) * BucketsPerUnit);

        internal void Offer(PlaybackChartViewerMark mark, Span<PlaybackChartViewerAnnotationCandidate> buckets)
        {
            double bucket = Bucket(mark);
            if (bucket < FirstBucket || bucket > LastBucket)
            {
                return;
            }

            var candidate = new PlaybackChartViewerAnnotationCandidate(Priority, mark.Point.Coordinate(Mode), mark.Point.Key, mark.Value);
            ref PlaybackChartViewerAnnotationCandidate current = ref buckets[(int)(bucket - FirstBucket)];
            if (current.Priority == 0 || candidate.Precedes(current))
            {
                current = candidate;
            }
        }
    }
}
