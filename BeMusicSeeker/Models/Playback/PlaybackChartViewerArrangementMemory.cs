#nullable enable
using System.Collections.Generic;

namespace BeMusicSeeker.Models;

/// <summary>RANDOM系の方式で確定した配置を、画面の左右と鍵数ごとにアプリの起動中だけ保持します。</summary>
/// <remarks>
/// 自動配置は再生ごとに抽選せず、方式を選んだ後に初めて必要になった時点で一度だけ抽選し、再抽選・選択欄・方式の変更まで保ちます。
/// 保存はしません。スレッド安全ではないため、所有者（再生パネル）が配置の差替えと同じ境界で排他して使います。
/// </remarks>
internal sealed class PlaybackChartViewerArrangementMemory
{
    private readonly Dictionary<(bool IsRight, int Count), int[]> remembered = [];

    /// <summary>その側・鍵数の配置を返します。RANDOM系で値がなければ、この時点で抽選して保持します。</summary>
    /// <remarks>正規・MIRROR・数値指定と、抽選できない鍵数のRANDOM系は、設定から決まる配置を返して保持しません。</remarks>
    internal int[] Resolve(bool isRight, int count, PlaybackChartViewerSideSettings side)
    {
        if (count == 0) { return []; }
        if (!PlaybackChartViewerPlacement.CanRandomize(side.Arrangement, count))
        {
            return PlaybackChartViewerPlacement.CreateKeys(count, side);
        }

        if (remembered.TryGetValue((isRight, count), out int[]? keys)) { return keys; }
        keys = PlaybackChartViewerPlacement.CreateKeys(count, side);
        remembered[(isRight, count)] = keys;
        return keys;
    }

    /// <summary>その側・鍵数で保持している配置です。抽選前ならnullです。</summary>
    internal int[]? Peek(bool isRight, int count) => remembered.GetValueOrDefault((isRight, count));

    /// <summary>再抽選または選択欄で確定した配置を、その側・鍵数の値として保持します。</summary>
    internal void Remember(bool isRight, int[] keys)
    {
        if (keys.Length > 0) { remembered[(isRight, keys.Length)] = keys; }
    }

    /// <summary>その側の方式が変わったとき、全鍵数の保持値を捨てます。次に必要になった時点で新しい方式で抽選します。</summary>
    internal void Forget(bool isRight)
    {
        foreach ((bool IsRight, int Count) key in new List<(bool IsRight, int Count)>(remembered.Keys))
        {
            if (key.IsRight == isRight) { remembered.Remove(key); }
        }
    }
}
