#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace BeMusicSeeker.Models;

/// <summary>配置表示欄が方式に応じて見せる内容の種類です。</summary>
internal enum PlaybackChartViewerArrangementContent
{
    /// <summary>読取り専用の配置です。数字だけを並べ、空のこともあります。</summary>
    ReadOnly,

    /// <summary>数値指定の編集欄です。</summary>
    Numeric,

    /// <summary>R-RANDOMの循環配置を選ぶ一つの選択欄です。</summary>
    Rotation,

    /// <summary>SPLITの黒鍵・白鍵の並びを別々に選ぶ二つの選択欄です。</summary>
    Split,
}

/// <summary>設定欄の片側の配置表示に必要な、鍵数・内容・選択肢・操作可否を一度に決めた状態です。</summary>
/// <remarks>画面に依存しない判断だけを持ち、再生前や鍵列のない側でも同じ規則で内容を決めます。</remarks>
internal sealed record PlaybackChartViewerArrangementDisplay
{
    /// <summary>表示する鍵数です。鍵列がない側は左側の鍵数、左にもなければ7です。</summary>
    internal int KeyCount { get; init; }

    /// <summary>その側に、操作の対象になる配置があるかです。再生の鍵列がなくても、起動中に保持した配置があれば真です。</summary>
    internal bool HasKeys { get; init; }

    /// <summary>操作の対象になる、左から順の元鍵番号です。再生の鍵列、なければ起動中に保持した配置です。</summary>
    internal IReadOnlyList<int> Current { get; init; } = [];

    /// <summary>表示する方式です。</summary>
    internal PlaybackChartViewerArrangement Arrangement { get; init; }

    /// <summary>表示内容の種類です。</summary>
    internal PlaybackChartViewerArrangementContent Content { get; init; }

    /// <summary>beatの5鍵・7鍵の読取り表示を、鍵番号ごとの色付きで描くかです。数値指定・PMS・24鍵は通常の文字です。</summary>
    internal bool IsColored { get; init; }

    /// <summary>数値指定の並べ替え欄を、beatの5鍵・7鍵と同じく鍵番号ごとの色付きで描くかです。</summary>
    internal bool HasKeyColors { get; init; }

    /// <summary>読取り専用で表示する左から順の元鍵番号です。数値指定では並べ替え欄に表示する保存済みの並びです。空なら空表示です。</summary>
    internal IReadOnlyList<int> Keys { get; init; } = [];

    /// <summary>数値指定の編集欄に表示する、保存済みの数列です。</summary>
    internal string Sequence { get; init; } = "";

    /// <summary>再抽選ボタンを操作できるかです。</summary>
    internal bool CanReroll { get; init; }

    /// <summary>R-RANDOMで選べる循環配置です。他の方式では空です。</summary>
    internal IReadOnlyList<int[]> RotationChoices { get; init; } = [];

    /// <summary>現在の配置に対応するR-RANDOMの選択肢の位置です。なければ-1です。</summary>
    internal int RotationIndex { get; init; } = -1;

    /// <summary>SPLITの左の選択欄が黒鍵なら真、白鍵なら偽です。SPLIT(1P)は黒鍵、SPLIT(2P)は白鍵が左です。</summary>
    internal bool FirstSplitIsBlack => Arrangement != PlaybackChartViewerArrangement.Split2P;

    /// <summary>SPLITの左の選択欄の選択肢です。</summary>
    internal IReadOnlyList<int[]> FirstSplitChoices { get; init; } = [];

    /// <summary>SPLITの右の選択欄の選択肢です。</summary>
    internal IReadOnlyList<int[]> SecondSplitChoices { get; init; } = [];

    /// <summary>現在の配置に対応するSPLITの左の選択欄の位置です。なければ-1です。</summary>
    internal int FirstSplitIndex { get; init; } = -1;

    /// <summary>現在の配置に対応するSPLITの右の選択欄の位置です。なければ-1です。</summary>
    internal int SecondSplitIndex { get; init; } = -1;

    /// <summary>選択欄や再抽選で選べる配置が、現在の再生の鍵列に対して操作できるかです。</summary>
    internal bool CanSelect => HasKeys && Content is PlaybackChartViewerArrangementContent.Rotation or PlaybackChartViewerArrangementContent.Split;

    /// <summary>現在の設定と再生中の実配置から、片側の表示状態を決めます。</summary>
    /// <param name="placement">現在の再生の配置です。再生前はnullです。</param>
    /// <param name="settings">保存済みの表示設定です。</param>
    /// <param name="isRight">画面右側かです。</param>
    /// <param name="remembered">その側に再生の鍵列がないとき、代わりに表示・操作する起動中の配置です。</param>
    internal static PlaybackChartViewerArrangementDisplay Create(
        PlaybackChartViewerPlacement? placement, PlaybackChartViewerOptions settings, bool isRight, IReadOnlyList<int>? remembered = null)
    {
        PlaybackChartViewerSideSettings side = isRight ? settings.Right : settings.Left;
        int count = PlaybackChartViewerPlacement.DisplayKeyCount(placement, isRight);
        int[] actual = placement is null ? [] : placement.SourceKeys(isRight).ToArray();
        if (actual.Length == 0 && remembered is { } fallback && fallback.Count == count)
        {
            actual = [.. fallback];
        }
        bool hasKeys = actual.Length > 0;
        bool isPms = placement is not null && PlaybackChartViewerPlacement.IsPms(placement.Mode);
        bool colored = !isPms && count is 5 or 7;
        PlaybackChartViewerArrangement arrangement = side.Arrangement;
        var display = new PlaybackChartViewerArrangementDisplay
        {
            KeyCount = count,
            HasKeys = hasKeys,
            Current = actual,
            Arrangement = arrangement,
            IsColored = colored,
            HasKeyColors = colored,
        };

        switch (arrangement)
        {
            case PlaybackChartViewerArrangement.Normal:
                return display with { Keys = Enumerable.Range(1, count).ToArray() };
            case PlaybackChartViewerArrangement.Mirror:
                return display with { Keys = Enumerable.Range(1, count).Reverse().ToArray() };
            case PlaybackChartViewerArrangement.Numeric:
                return display with
                {
                    Content = PlaybackChartViewerArrangementContent.Numeric,
                    IsColored = false,
                    Sequence = side.Sequence(count),
                    Keys = side.SourceKeys(count),
                };
            case PlaybackChartViewerArrangement.RotationalRandom:
                {
                    IReadOnlyList<int[]> choices = PlaybackChartViewerPlacement.RotationChoices(count);
                    return display with
                    {
                        Content = PlaybackChartViewerArrangementContent.Rotation,
                        CanReroll = hasKeys,
                        RotationChoices = choices,
                        RotationIndex = hasKeys ? IndexOf(choices, actual) : -1,
                    };
                }
            case PlaybackChartViewerArrangement.Split1P or PlaybackChartViewerArrangement.Split2P
                when count == PlaybackChartViewerPlacement.SplitKeyCount:
                {
                    bool blackFirst = arrangement == PlaybackChartViewerArrangement.Split1P;
                    IReadOnlyList<int[]> black = PlaybackChartViewerPlacement.SplitBlackChoices;
                    IReadOnlyList<int[]> white = PlaybackChartViewerPlacement.SplitWhiteChoices;
                    return display with
                    {
                        Content = PlaybackChartViewerArrangementContent.Split,
                        CanReroll = hasKeys,
                        FirstSplitChoices = blackFirst ? black : white,
                        SecondSplitChoices = blackFirst ? white : black,
                        FirstSplitIndex = hasKeys ? IndexOf(blackFirst ? black : white, SplitPart(arrangement, actual, blackFirst)) : -1,
                        SecondSplitIndex = hasKeys ? IndexOf(blackFirst ? white : black, SplitPart(arrangement, actual, !blackFirst)) : -1,
                    };
                }
            default:
                // RANDOM・RANDOM(2356)と、7鍵以外のSPLITは、確定した配置（7鍵以外は正規）をそのまま見せる。
                return display with
                {
                    Keys = actual,
                    CanReroll = hasKeys && PlaybackChartViewerPlacement.CanRandomize(arrangement, actual.Length),
                };
        }
    }

    /// <summary>SPLITの選択欄で選んだ並びを現在の配置へ差し替えた、その側の新しい配置を返します。</summary>
    /// <param name="current">現在の配置です。</param>
    /// <param name="firstSelect">差し替えるのが左の選択欄なら真です。</param>
    /// <param name="choice">選んだ黒鍵または白鍵の並びです。</param>
    internal int[] WithSplitChoice(ReadOnlySpan<int> current, bool firstSelect, ReadOnlySpan<int> choice)
    {
        bool replaceBlack = firstSelect == FirstSplitIsBlack;
        ReadOnlySpan<int> black = replaceBlack ? choice : SplitPart(Arrangement, current, black: true);
        ReadOnlySpan<int> white = replaceBlack ? SplitPart(Arrangement, current, black: false) : choice;
        return PlaybackChartViewerPlacement.ComposeSplit(Arrangement, black, white);
    }

    private static int[] SplitPart(PlaybackChartViewerArrangement arrangement, ReadOnlySpan<int> keys, bool black)
    {
        var part = new List<int>(4);
        ReadOnlySpan<int> blackPositions = PlaybackChartViewerPlacement.BlackPositions(arrangement);
        for (int i = 0; i < keys.Length; i++)
        {
            if (blackPositions.Contains(i) == black) { part.Add(keys[i]); }
        }

        return part.ToArray();
    }

    private static int IndexOf(IReadOnlyList<int[]> choices, ReadOnlySpan<int> keys)
    {
        for (int i = 0; i < choices.Count; i++)
        {
            if (keys.SequenceEqual(choices[i])) { return i; }
        }

        return -1;
    }
}
