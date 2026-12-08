#nullable enable
using System;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>Readyを通過した一回の内蔵再生から、採用譜面と音声の時計を取得します。</summary>
internal sealed class PlaybackViewerPlayback(BMSAutoPlayer player, long generation)
{
    /// <summary>同じ譜面とプレイヤーで再開しても開始を区別する再生世代です。</summary>
    internal long Generation { get; } = generation;

    /// <summary>音声が採用した解析済みの譜面です。</summary>
    internal PlaybackChart Chart => player.Chart;

    /// <summary>最終ノーツ以後の発音も含んだシーク可能な曲長です。</summary>
    internal TimeSpan Duration { get; } = player.Duration;

    /// <summary>音声制御のロックを取得せず、フレームに使う曲内位置を読みます。</summary>
    internal TimeSpan CurrentTime => player.CurrentTime;
}
