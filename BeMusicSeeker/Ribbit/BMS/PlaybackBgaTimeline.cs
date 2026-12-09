#nullable enable
using System;

namespace Ribbit.BMS;

/// <summary>同じ音声時計で確定したBGAの発火です。</summary>
/// <param name="Start">素材の先頭を表示する曲内時刻です。</param>
/// <param name="FileName">譜面が宣言した素材名です。未定義の参照はnullで、その層を空にします。</param>
internal readonly record struct PlaybackBgaEvent(TimeSpan Start, string? FileName);

/// <summary>現在の曲内時刻から各層の発火を引くための時系列です。</summary>
internal sealed class PlaybackBgaTimeline
{
    private readonly PlaybackBgaEvent[][] layers;

    /// <summary>表示イベントがない譜面の既定値です。</summary>
    internal static PlaybackBgaTimeline Empty { get; } = new(false, [], [], []);

    /// <summary>時刻順の3層を所有します。同時刻の発火は後の要素を採用します。</summary>
    internal PlaybackBgaTimeline(bool blackKeyLayers, PlaybackBgaEvent[] baseEvents,
        PlaybackBgaEvent[] layerEvents, PlaybackBgaEvent[] upperLayerEvents)
    {
        BlackKeyLayers = blackKeyLayers;
        layers = [baseEvents, layerEvents, upperLayerEvents];
    }

    /// <summary>BMSの上2層の静止画に黒抜きを適用するかを示します。動画は黒を保持します。</summary>
    internal bool BlackKeyLayers { get; }

    /// <summary>空にする発火も含め、いずれかの層にイベントがあるかを示します。</summary>
    internal bool HasEvents => layers[0].Length != 0 || layers[1].Length != 0 || layers[2].Length != 0;

    /// <summary>0のベース、1のレイヤー、2の追加レイヤーについて、指定時刻までの最後の発火を返します。</summary>
    internal PlaybackBgaEvent? GetEvent(int layer, TimeSpan position) => GetEvents(layer, position).Current;

    /// <summary>指定時刻で有効な発火と、その次に有効になる発火を、同時刻の最後の要素から取得します。</summary>
    internal (PlaybackBgaEvent? Current, PlaybackBgaEvent? Next) GetEvents(int layer, TimeSpan position)
    {
        PlaybackBgaEvent[] events = layers[layer];
        int end = FindEnd(events, position, 0);
        return (end == 0 ? null : events[end - 1],
            end == events.Length ? null : events[FindEnd(events, events[end].Start, end + 1) - 1]);
    }

    private static int FindEnd(PlaybackBgaEvent[] events, TimeSpan position, int lower)
    {
        int upper = events.Length;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (events[middle].Start <= position)
            {
                lower = middle + 1;
            }
            else
            {
                upper = middle;
            }
        }
        return lower;
    }
}
