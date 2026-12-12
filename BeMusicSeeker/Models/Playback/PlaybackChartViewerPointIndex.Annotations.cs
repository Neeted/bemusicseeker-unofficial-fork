#nullable enable
namespace BeMusicSeeker.Models;

internal sealed partial class PlaybackChartViewerPointIndex
{
    /// <summary>注記の種類で、演奏軸の時系列と座標順が逆転する場合だけ作る座標順の全点です。それ以外は <see cref="game"/> と同じです。</summary>
    private readonly PlaybackChartViewerMark[] annotationGame = [];

    /// <summary>表示方式の座標が有限な点を、座標、次に時刻・拍の昇順で返します。注記を譜面の先頭から詰めるために使います。</summary>
    internal PlaybackChartViewerMark[] SortedByCoordinate(PlaybackChartViewerMode mode) => mode switch
    {
        PlaybackChartViewerMode.Time => time,
        PlaybackChartViewerMode.Beat => beat,
        _ => annotationGame,
    };

    /// <summary>同じ時刻・拍にある点の値を返します。複数ある場合は最後の点です。</summary>
    internal bool TryFindValue(PlaybackChartViewerKey key, out double value)
    {
        int left = 0;
        int right = time.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (time[mid].Point.Key.CompareTo(key) <= 0)
            {
                left = mid + 1;
            }
            else
            {
                right = mid;
            }
        }

        if (left > 0 && time[left - 1].Point.Key == key)
        {
            value = time[left - 1].Value;
            return true;
        }

        value = 0;
        return false;
    }
}
