using System;

namespace Ribbit.BMS;

/// <summary>現曲だけに属するA・Bの候補、反復状態、端点設定と小節移動の可否です。</summary>
internal sealed record BMSPlaybackPracticeState(
    TimeSpan? LoopStart, TimeSpan? LoopEnd, bool IsLoopEnabled,
    bool CanSetLoopPoint, bool CanSeekPreviousMeasure, bool CanSeekNextMeasure)
{
    /// <summary>反復候補と操作を利用できない状態です。</summary>
    internal static BMSPlaybackPracticeState Empty { get; } = new(null, null, false, false, false, false);

    /// <summary>A・Bの候補が両方あり、反復区間として使用できる順序であることを示します。</summary>
    internal bool HasLoopRange => LoopStart.HasValue && LoopEnd.HasValue && LoopStart < LoopEnd;
}
