#nullable enable
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackChartViewerTests
{
    private static readonly PlaybackChartViewerArrangement[] SevenKeyAutomatic =
        [PlaybackChartViewerArrangement.Random2356, PlaybackChartViewerArrangement.Split1P, PlaybackChartViewerArrangement.Split2P];

    /// <summary>
    /// RANDOM(2356)・SPLIT(1P)・SPLIT(2P)は、Beat7の左とBeat14の左右で、初期配置も連続した再抽選もそれぞれの規則を満たします。
    /// 再抽選は直前と異なる配置になり、他方の側は変わりません（C1）。
    /// </summary>
    [TestMethod]
    public void SevenKeyAutomaticArrangementsFollowTheirRulesAndRerollOnlyTheirSide()
    {
        foreach (PlaybackChartViewerArrangement arrangement in SevenKeyAutomatic)
        {
            var automatic = new PlaybackChartViewerSideSettings { Arrangement = arrangement };
            var other = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Mirror };

            PlaybackChartViewerSettings leftOnly = PlaybackChartViewerSettings.Default with { Left = automatic, Right = other };
            PlaybackChartViewerPlacement single = new(PlaybackLaneMode.Beat7, leftOnly);
            int[] previous = single.SourceKeys(false).ToArray();
            AssertSevenKeyRule(arrangement, previous);
            Assert.IsTrue(single.SourceKeys(true).IsEmpty, arrangement.ToString());
            for (int i = 0; i < 100; i++)
            {
                single = single.Reroll(false, automatic);
                int[] next = single.SourceKeys(false).ToArray();
                AssertSevenKeyRule(arrangement, next);
                CollectionAssert.AreNotEqual(previous, next, arrangement.ToString());
                previous = next;
            }

            foreach (bool automaticIsRight in new[] { false, true })
            {
                PlaybackChartViewerSettings both = PlaybackChartViewerSettings.Default with
                {
                    Left = automaticIsRight ? other : automatic,
                    Right = automaticIsRight ? automatic : other,
                };
                PlaybackChartViewerPlacement dual = new(PlaybackLaneMode.Beat14, both);
                int[] changing = dual.SourceKeys(automaticIsRight).ToArray();
                int[] untouched = dual.SourceKeys(!automaticIsRight).ToArray();
                AssertSevenKeyRule(arrangement, changing);
                for (int i = 0; i < 100; i++)
                {
                    dual = dual.Reroll(automaticIsRight, automatic);
                    int[] next = dual.SourceKeys(automaticIsRight).ToArray();
                    AssertSevenKeyRule(arrangement, next);
                    CollectionAssert.AreNotEqual(changing, next, arrangement.ToString());
                    CollectionAssert.AreEqual(untouched, dual.SourceKeys(!automaticIsRight).ToArray());
                    changing = next;
                }
            }
        }
    }

    /// <summary>SPLITの黒鍵6通り×白鍵24通りを本番の合成処理へ与えると、規則を満たす相異なる144通りになります。RANDOM(2356)の合成も同じです（C2）。</summary>
    [TestMethod]
    public void SevenKeyCompositionCoversAllOneHundredFortyFourArrangements()
    {
        Assert.HasCount(6, PlaybackChartViewerPlacement.SplitBlackChoices);
        Assert.HasCount(24, PlaybackChartViewerPlacement.SplitWhiteChoices);
        foreach (PlaybackChartViewerArrangement arrangement in SevenKeyAutomatic)
        {
            var seen = new HashSet<string>();
            foreach (int[] black in PlaybackChartViewerPlacement.SplitBlackChoices)
            {
                foreach (int[] white in PlaybackChartViewerPlacement.SplitWhiteChoices)
                {
                    int[] keys = PlaybackChartViewerPlacement.ComposeSplit(arrangement, black, white);
                    AssertSevenKeyRule(arrangement, keys);
                    Assert.IsTrue(seen.Add(Join(keys)), arrangement + " " + string.Concat(keys));
                }
            }

            Assert.HasCount(144, seen, arrangement.ToString());
        }
    }

    /// <summary>SPLITの選択肢は黒鍵・白鍵とも辞書順で、R-RANDOMの選択肢は順方向、続いて逆方向を左端の鍵番号の昇順に並べます（C3・C4）。</summary>
    [TestMethod]
    public void SelectionChoicesUseTheContractOrder()
    {
        CollectionAssert.AreEqual(new[] { "246", "264", "426", "462", "624", "642" },
            PlaybackChartViewerPlacement.SplitBlackChoices.Select(Join).ToArray());
        string[] white = PlaybackChartViewerPlacement.SplitWhiteChoices.Select(Join).ToArray();
        Assert.AreEqual("1357", white[0]);
        Assert.AreEqual("1375", white[1]);
        Assert.AreEqual("7531", white[^1]);
        CollectionAssert.AreEqual(white.Order(StringComparer.Ordinal).ToArray(), white);

        CollectionAssert.AreEqual(
            new[] { "2345671", "3456712", "4567123", "5671234", "6712345", "7123456", "1765432", "2176543", "3217654", "4321765", "5432176", "6543217" },
            PlaybackChartViewerPlacement.RotationChoices(7).Select(Join).ToArray());
        CollectionAssert.AreEqual(
            new[] { "23451", "34512", "45123", "51234", "15432", "21543", "32154", "43215" },
            PlaybackChartViewerPlacement.RotationChoices(5).Select(Join).ToArray());
        foreach (int count in new[] { 9, 24 })
        {
            IReadOnlyList<int[]> choices = PlaybackChartViewerPlacement.RotationChoices(count);
            Assert.HasCount(2 * (count - 1), choices);
            Assert.HasCount(choices.Count, choices.Select(Join).Distinct().ToArray());
            foreach (int[] choice in choices)
            {
                CollectionAssert.AreEquivalent(Enumerable.Range(1, count).ToArray(), choice);
            }
        }
    }

    /// <summary>
    /// R-RANDOMとSPLITの選択欄の項目はそのままその再生のその側の配置になり、現在の配置が選択状態になります。
    /// 選べない配置・鍵列がない側・同じ配置では何も変わりません（C4・D2）。
    /// </summary>
    [TestMethod]
    public void SelectingAChoiceReplacesOnlyThatSidePlacement()
    {
        var rotational = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.RotationalRandom };
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Left = rotational,
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Split1P },
        };
        var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat14, settings);
        int[] right = placement.SourceKeys(true).ToArray();
        foreach (int[] choice in PlaybackChartViewerPlacement.RotationChoices(7))
        {
            PlaybackChartViewerPlacement selected = placement.WithSelectedKeys(false, rotational, choice);
            CollectionAssert.AreEqual(choice, selected.SourceKeys(false).ToArray());
            CollectionAssert.AreEqual(right, selected.SourceKeys(true).ToArray());
            var display = PlaybackChartViewerArrangementDisplay.Create(selected, settings, false);
            CollectionAssert.AreEqual(choice, display.RotationChoices[display.RotationIndex]);
        }

        // 正規や任意の並べ替えは、R-RANDOMの選択肢ではない。
        Assert.AreSame(placement, placement.WithSelectedKeys(false, rotational, new[] { 1, 2, 3, 4, 5, 6, 7 }));
        Assert.AreSame(placement, placement.WithSelectedKeys(false, rotational, new[] { 2, 1, 3, 4, 5, 6, 7 }));
        Assert.AreSame(placement, placement.WithSelectedKeys(false, rotational, placement.SourceKeys(false)));

        PlaybackChartViewerSideSettings split = settings.Right;
        foreach (int[] black in PlaybackChartViewerPlacement.SplitBlackChoices)
        {
            int[] keys = PlaybackChartViewerPlacement.ComposeSplit(PlaybackChartViewerArrangement.Split1P, black, PlaybackChartViewerPlacement.SplitWhiteChoices[5]);
            PlaybackChartViewerPlacement selected = placement.WithSelectedKeys(true, split, keys);
            CollectionAssert.AreEqual(keys, selected.SourceKeys(true).ToArray());
            var display = PlaybackChartViewerArrangementDisplay.Create(selected, settings, true);
            CollectionAssert.AreEqual(black, display.FirstSplitChoices[display.FirstSplitIndex]);
            CollectionAssert.AreEqual(PlaybackChartViewerPlacement.SplitWhiteChoices[5], display.SecondSplitChoices[display.SecondSplitIndex]);
        }

        // 黒鍵の位置に白鍵を置く並びは、SPLIT(1P)の選択肢ではない。
        Assert.AreSame(placement, placement.WithSelectedKeys(true, split, new[] { 1, 2, 3, 4, 5, 6, 7 }));
        // SP譜面の右側は鍵列がなく、選択しても変わらない。
        PlaybackChartViewerPlacement single = new(PlaybackLaneMode.Beat7, settings);
        Assert.AreSame(single, single.WithSelectedKeys(true, split, PlaybackChartViewerPlacement.ComposeSplit(PlaybackChartViewerArrangement.Split1P, [2, 4, 6], [1, 3, 5, 7])));

        // SPLIT(2P)の左は白鍵、右は黒鍵で、選択欄の順もそれに従う。
        var split2P = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Split2P };
        PlaybackChartViewerSettings second = PlaybackChartViewerSettings.Default with { Left = split2P };
        var display2P = PlaybackChartViewerArrangementDisplay.Create(new(PlaybackLaneMode.Beat7, second), second, false);
        Assert.IsFalse(display2P.FirstSplitIsBlack);
        Assert.HasCount(24, display2P.FirstSplitChoices);
        Assert.HasCount(6, display2P.SecondSplitChoices);
    }

    /// <summary>7鍵以外ではRANDOM(2356)・SPLITは正規の配置になり、再抽選は何もしません。保存した方式は変わりません（C5）。</summary>
    [TestMethod]
    public void SevenKeyArrangementsFallBackToNormalForOtherKeyCounts()
    {
        foreach (PlaybackChartViewerArrangement arrangement in SevenKeyAutomatic)
        {
            var side = new PlaybackChartViewerSideSettings { Arrangement = arrangement };
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { Left = side, Right = side };
            foreach ((PlaybackLaneMode mode, int count) in new[]
            {
                (PlaybackLaneMode.Beat5, 5), (PlaybackLaneMode.Beat10, 5), (PlaybackLaneMode.Popn5, 5),
                (PlaybackLaneMode.Popn9, 9), (PlaybackLaneMode.Keyboard24, 24), (PlaybackLaneMode.Keyboard48, 24),
            })
            {
                var placement = new PlaybackChartViewerPlacement(mode, settings);
                CollectionAssert.AreEqual(Enumerable.Range(1, count).ToArray(), placement.SourceKeys(false).ToArray(), $"{arrangement} {mode}");
                Assert.AreSame(placement, placement.Reroll(false, side));
                Assert.AreSame(placement, placement.Reroll(true, side));
                Assert.AreEqual(arrangement, settings.Left.Arrangement);
                var display = PlaybackChartViewerArrangementDisplay.Create(placement, settings, false);
                Assert.IsFalse(display.CanReroll);
                Assert.AreEqual(PlaybackChartViewerArrangementContent.ReadOnly, display.Content);
                CollectionAssert.AreEqual(Enumerable.Range(1, count).ToArray(), display.Keys.ToArray());
            }
        }
    }

    /// <summary>設定欄が表示する鍵数は、その側の鍵列、左側の鍵列、7鍵の順で決まります（D1）。</summary>
    [TestMethod]
    public void ArrangementDisplayKeyCountFollowsTheSideThenTheLeftThenSeven()
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default;
        Assert.AreEqual(7, PlaybackChartViewerArrangementDisplay.Create(null, settings, false).KeyCount);
        Assert.AreEqual(7, PlaybackChartViewerArrangementDisplay.Create(null, settings, true).KeyCount);
        foreach ((PlaybackLaneMode mode, int count) in new[]
        {
            (PlaybackLaneMode.Beat7, 7), (PlaybackLaneMode.Beat5, 5), (PlaybackLaneMode.Beat14, 7),
            (PlaybackLaneMode.Popn9, 9), (PlaybackLaneMode.Keyboard24, 24),
        })
        {
            var placement = new PlaybackChartViewerPlacement(mode, settings);
            Assert.AreEqual(count, PlaybackChartViewerArrangementDisplay.Create(placement, settings, false).KeyCount, mode.ToString());
            Assert.AreEqual(count, PlaybackChartViewerArrangementDisplay.Create(placement, settings, true).KeyCount, mode.ToString());
        }
    }

    /// <summary>
    /// 方式ごとの表示内容・読取り専用・再抽選の有効状態を確認します。
    /// 鍵列がない側（再生前・SP再生中の右）は、起動中に保持した配置を渡すとそれを表示・操作の対象にし、
    /// RANDOM系は配置を表示して再抽選でき、R-RANDOMとSPLITは保持した配置を選択状態にして操作できます。
    /// 鍵列のある側は、保持した配置より再生の鍵列を優先します（D2・U5）。
    /// </summary>
    /// <remarks>再生前を空欄・操作不可にする旧仕様へ戻る誤り、保持した配置より再生の鍵列を後にする誤りを検出します。</remarks>
    [TestMethod]
    public void ArrangementDisplayStateFollowsTheArrangementAndTheAvailableKeys()
    {
        PlaybackChartViewerSettings For(PlaybackChartViewerArrangement arrangement) =>
            PlaybackChartViewerSettings.Default with { Left = new() { Arrangement = arrangement, Keys7 = "7654321" }, Right = new() { Arrangement = arrangement, Keys7 = "7654321" } };
        PlaybackChartViewerArrangementDisplay Show(PlaybackChartViewerSettings settings, PlaybackLaneMode? mode, bool isRight, int[]? remembered = null) =>
            PlaybackChartViewerArrangementDisplay.Create(mode is { } m ? new PlaybackChartViewerPlacement(m, settings) : null, settings, isRight, remembered);

        PlaybackChartViewerSettings normal = For(PlaybackChartViewerArrangement.Normal);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }, Show(normal, null, true).Keys.ToArray());
        Assert.IsFalse(Show(normal, PlaybackLaneMode.Beat7, true).CanReroll);
        Assert.IsTrue(Show(normal, PlaybackLaneMode.Beat7, true).IsColored);
        PlaybackChartViewerArrangementDisplay mirror = Show(For(PlaybackChartViewerArrangement.Mirror), PlaybackLaneMode.Beat7, false);
        CollectionAssert.AreEqual(new[] { 7, 6, 5, 4, 3, 2, 1 }, mirror.Keys.ToArray());
        Assert.IsFalse(Show(normal, PlaybackLaneMode.Popn5, false).IsColored);
        Assert.IsFalse(Show(normal, PlaybackLaneMode.Keyboard24, false).IsColored);

        PlaybackChartViewerSettings numeric = For(PlaybackChartViewerArrangement.Numeric);
        foreach (PlaybackLaneMode? mode in new PlaybackLaneMode?[] { null, PlaybackLaneMode.Beat7 })
        {
            foreach (bool isRight in new[] { false, true })
            {
                PlaybackChartViewerArrangementDisplay display = Show(numeric, mode, isRight);
                Assert.AreEqual(PlaybackChartViewerArrangementContent.Numeric, display.Content);
                Assert.AreEqual("7654321", display.Sequence);
                // 並べ替え欄は保存済みの数列の元鍵番号を並べ、beatの7鍵は色付きで描く。数列欄は通常の文字。
                CollectionAssert.AreEqual(new[] { 7, 6, 5, 4, 3, 2, 1 }, display.Keys.ToArray());
                Assert.IsTrue(display.HasKeyColors);
                Assert.IsFalse(display.CanReroll);
                Assert.IsFalse(display.IsColored);
            }
        }

        int[] remembered = [3, 1, 4, 7, 5, 2, 6];
        int[] split1P = PlaybackChartViewerPlacement.ComposeSplit(PlaybackChartViewerArrangement.Split1P, [6, 2, 4], [5, 1, 7, 3]);
        foreach (PlaybackChartViewerArrangement arrangement in new[] { PlaybackChartViewerArrangement.Random, PlaybackChartViewerArrangement.Random2356 })
        {
            PlaybackChartViewerSettings random = For(arrangement);
            // 鍵列のある側は保持値ではなく、その再生の鍵列を表示する。
            var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, random);
            var playing = PlaybackChartViewerArrangementDisplay.Create(placement, random, false, remembered);
            Assert.AreEqual(PlaybackChartViewerArrangementContent.ReadOnly, playing.Content);
            CollectionAssert.AreEqual(placement.SourceKeys(false).ToArray(), playing.Keys.ToArray());
            Assert.IsTrue(playing.CanReroll);
            int[] rememberedForRule = arrangement == PlaybackChartViewerArrangement.Random ? remembered
                : PlaybackChartViewerPlacement.ComposeSplit(PlaybackChartViewerArrangement.Random2356, [2, 4, 6], [1, 3, 5, 7]);
            foreach ((PlaybackLaneMode? mode, bool isRight) in new (PlaybackLaneMode?, bool)[] { (PlaybackLaneMode.Beat7, true), (null, false) })
            {
                PlaybackChartViewerArrangementDisplay missing = Show(random, mode, isRight, rememberedForRule);
                CollectionAssert.AreEqual(rememberedForRule, missing.Keys.ToArray(), arrangement.ToString());
                CollectionAssert.AreEqual(rememberedForRule, missing.Current.ToArray());
                Assert.IsTrue(missing.CanReroll, arrangement.ToString());
            }
        }

        PlaybackChartViewerSettings rotational = For(PlaybackChartViewerArrangement.RotationalRandom);
        PlaybackChartViewerArrangementDisplay active = Show(rotational, PlaybackLaneMode.Beat7, false);
        Assert.AreEqual(PlaybackChartViewerArrangementContent.Rotation, active.Content);
        Assert.IsTrue(active.CanReroll && active.CanSelect);
        int[] rotation = PlaybackChartViewerPlacement.RotationChoices(7)[4];
        PlaybackChartViewerArrangementDisplay missingRotation = Show(rotational, PlaybackLaneMode.Beat7, true, rotation);
        Assert.IsTrue(missingRotation.CanReroll && missingRotation.CanSelect);
        Assert.AreEqual(4, missingRotation.RotationIndex);
        Assert.AreEqual(7, missingRotation.KeyCount);
        Assert.AreEqual(4, Show(rotational, null, false, rotation).RotationIndex);

        foreach (PlaybackChartViewerArrangement arrangement in new[] { PlaybackChartViewerArrangement.Split1P, PlaybackChartViewerArrangement.Split2P })
        {
            PlaybackChartViewerSettings split = For(arrangement);
            PlaybackChartViewerArrangementDisplay splitActive = Show(split, PlaybackLaneMode.Beat7, false);
            Assert.AreEqual(PlaybackChartViewerArrangementContent.Split, splitActive.Content);
            Assert.IsTrue(splitActive.CanReroll && splitActive.CanSelect);
            Assert.IsTrue(splitActive.FirstSplitIndex >= 0 && splitActive.SecondSplitIndex >= 0);
            int[] keys = arrangement == PlaybackChartViewerArrangement.Split1P ? split1P
                : PlaybackChartViewerPlacement.ComposeSplit(PlaybackChartViewerArrangement.Split2P, [6, 2, 4], [5, 1, 7, 3]);
            foreach ((PlaybackLaneMode? mode, bool isRight) in new (PlaybackLaneMode?, bool)[] { (PlaybackLaneMode.Beat7, true), (null, false) })
            {
                PlaybackChartViewerArrangementDisplay splitMissing = Show(split, mode, isRight, keys);
                Assert.AreEqual(PlaybackChartViewerArrangementContent.Split, splitMissing.Content);
                Assert.IsTrue(splitMissing.CanReroll && splitMissing.CanSelect);
                IReadOnlyList<int[]> black = PlaybackChartViewerPlacement.SplitBlackChoices;
                IReadOnlyList<int[]> white = PlaybackChartViewerPlacement.SplitWhiteChoices;
                IReadOnlyList<int[]> first = splitMissing.FirstSplitIsBlack ? black : white;
                IReadOnlyList<int[]> second = splitMissing.FirstSplitIsBlack ? white : black;
                CollectionAssert.AreEqual(splitMissing.FirstSplitIsBlack ? new[] { 6, 2, 4 } : new[] { 5, 1, 7, 3 }, first[splitMissing.FirstSplitIndex]);
                CollectionAssert.AreEqual(splitMissing.FirstSplitIsBlack ? new[] { 5, 1, 7, 3 } : new[] { 6, 2, 4 }, second[splitMissing.SecondSplitIndex]);
            }
            // 7鍵以外では正規の配置を読取り専用で表示し、選択欄は使わない。
            PlaybackChartViewerArrangementDisplay five = Show(split, PlaybackLaneMode.Beat5, false);
            Assert.AreEqual(PlaybackChartViewerArrangementContent.ReadOnly, five.Content);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, five.Keys.ToArray());
            Assert.IsFalse(five.CanReroll || five.CanSelect);
        }
    }

    /// <summary>
    /// RANDOM系の配置は、画面の左右と鍵数の組ごとに独立して保持され、同じ組は同じ配置を返します。
    /// その側を捨てると、その側の全鍵数だけが抽選前に戻り、反対側は保たれます。
    /// 正規・MIRROR・数値指定と抽選できない鍵数のSPLITは、設定から決まる配置を返して保持しません。
    /// 保持値を渡した配置の生成・再抽選・選択欄の選択は、その保持値を使い、更新します（A1・A4）。
    /// </summary>
    /// <remarks>
    /// 24鍵のRANDOMは24!通りあるため、再生ごとに抽選し直す誤りや、捨てた後に古い配置を返す誤りを偶然の一致なしに検出します。
    /// </remarks>
    [TestMethod]
    public void ArrangementMemoryKeepsEachSideAndKeyCountUntilThatSideIsForgotten()
    {
        var random = new PlaybackChartViewerSideSettings { Arrangement = PlaybackChartViewerArrangement.Random };
        var memory = new PlaybackChartViewerArrangementMemory();
        int[] left7 = memory.Resolve(false, 7, random);
        int[] left24 = memory.Resolve(false, 24, random);
        int[] right24 = memory.Resolve(true, 24, random);
        Assert.AreSame(left7, memory.Resolve(false, 7, random));
        Assert.AreSame(left24, memory.Resolve(false, 24, random));
        Assert.AreSame(right24, memory.Resolve(true, 24, random));
        CollectionAssert.AreNotEqual(left24, right24);
        CollectionAssert.AreEquivalent(Enumerable.Range(1, 24).ToArray(), left24);

        memory.Forget(false);
        Assert.IsNull(memory.Peek(false, 7));
        Assert.IsNull(memory.Peek(false, 24));
        Assert.AreSame(right24, memory.Peek(true, 24));
        CollectionAssert.AreNotEqual(left24, memory.Resolve(false, 24, random));

        foreach ((PlaybackChartViewerSideSettings side, int count, int[] expected) in new (PlaybackChartViewerSideSettings, int, int[])[]
        {
            (new() { Arrangement = PlaybackChartViewerArrangement.Normal }, 7, [1, 2, 3, 4, 5, 6, 7]),
            (new() { Arrangement = PlaybackChartViewerArrangement.Mirror }, 5, [5, 4, 3, 2, 1]),
            (new() { Arrangement = PlaybackChartViewerArrangement.Numeric, Keys7 = "2345671" }, 7, [2, 3, 4, 5, 6, 7, 1]),
            (new() { Arrangement = PlaybackChartViewerArrangement.Split1P }, 5, [1, 2, 3, 4, 5]),
        })
        {
            var fresh = new PlaybackChartViewerArrangementMemory();
            CollectionAssert.AreEqual(expected, fresh.Resolve(true, count, side), side.Arrangement.ToString());
            Assert.IsNull(fresh.Peek(true, count), side.Arrangement.ToString());
        }

        // 配置の生成は保持値を使い、再抽選と選択欄は保持値を更新する。
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Left = random,
            Right = new() { Arrangement = PlaybackChartViewerArrangement.RotationalRandom },
        };
        var shared = new PlaybackChartViewerArrangementMemory();
        var first = new PlaybackChartViewerPlacement(PlaybackLaneMode.Keyboard48, settings, shared);
        var second = new PlaybackChartViewerPlacement(PlaybackLaneMode.Keyboard48, settings, shared);
        CollectionAssert.AreEqual(first.SourceKeys(false).ToArray(), second.SourceKeys(false).ToArray());
        CollectionAssert.AreEqual(first.SourceKeys(true).ToArray(), second.SourceKeys(true).ToArray());
        PlaybackChartViewerPlacement rerolled = first.Reroll(false, random, shared);
        CollectionAssert.AreEqual(rerolled.SourceKeys(false).ToArray(), shared.Peek(false, 24));
        int[] choice = PlaybackChartViewerPlacement.RotationChoices(24).First(keys => !keys.AsSpan().SequenceEqual(first.SourceKeys(true)));
        first.WithSelectedKeys(true, settings.Right, choice, shared);
        CollectionAssert.AreEqual(choice, shared.Peek(true, 24));
        CollectionAssert.AreEqual(choice, new PlaybackChartViewerPlacement(PlaybackLaneMode.Keyboard48, settings, shared).SourceKeys(true).ToArray());
    }

    /// <summary>
    /// 7鍵で再抽選の対象になるのは、RANDOM・R-RANDOM・RANDOM(2356)・SPLIT(1P)・SPLIT(2P)だけです。
    /// 正規・MIRROR・数値指定では、再抽選の可否の判定も、再抽選の操作も、配置と表示の再抽選ボタンを変えません。
    /// </summary>
    /// <remarks>
    /// 全方式を列挙し、判定（CanRandomize）と、それを使う再抽選（Reroll）・配置表示の再抽選ボタンが一致することを確かめます。
    /// 方式を追加したときに対象の分類を誤る、または判定と操作が食い違う誤りを検出します。
    /// </remarks>
    [TestMethod]
    public void AutomaticArrangementsAreRerollable()
    {
        foreach (PlaybackChartViewerArrangement arrangement in Enum.GetValues<PlaybackChartViewerArrangement>())
        {
            bool automatic = arrangement is PlaybackChartViewerArrangement.Random or PlaybackChartViewerArrangement.RotationalRandom
                or PlaybackChartViewerArrangement.Random2356 or PlaybackChartViewerArrangement.Split1P or PlaybackChartViewerArrangement.Split2P;
            var side = new PlaybackChartViewerSideSettings { Arrangement = arrangement };
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { Left = side };
            var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, settings);
            Assert.AreEqual(automatic, PlaybackChartViewerPlacement.CanRandomize(arrangement, 7), arrangement.ToString());
            Assert.AreEqual(automatic, PlaybackChartViewerArrangementDisplay.Create(placement, settings, false).CanReroll, arrangement.ToString());

            PlaybackChartViewerPlacement rerolled = placement.Reroll(false, side);
            if (automatic)
            {
                CollectionAssert.AreNotEqual(placement.SourceKeys(false).ToArray(), rerolled.SourceKeys(false).ToArray(), arrangement.ToString());
            }
            else
            {
                Assert.AreSame(placement, rerolled, arrangement.ToString());
            }
        }
    }

    private static string Join(int[] keys) => string.Concat(keys);

    private static void AssertSevenKeyRule(PlaybackChartViewerArrangement arrangement, int[] keys)
    {
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3, 4, 5, 6, 7 }, keys);
        int[] blackPositions = arrangement switch
        {
            PlaybackChartViewerArrangement.Random2356 => [0, 3, 6],
            PlaybackChartViewerArrangement.Split1P => [0, 1, 2],
            PlaybackChartViewerArrangement.Split2P => [4, 5, 6],
            _ => throw new ArgumentOutOfRangeException(nameof(arrangement)),
        };
        for (int position = 0; position < keys.Length; position++)
        {
            bool expectBlack = blackPositions.Contains(position);
            Assert.AreEqual(expectBlack, keys[position] is 2 or 4 or 6, $"{arrangement} {string.Concat(keys)} position {position + 1}");
        }
    }

    /// <summary>緑数字はミリ秒の3/5を四捨五入（中点は0から遠い方）で整数にし、2進浮動小数の誤差で中点を取り違えません（B1）。</summary>
    [TestMethod]
    public void GreenNumberRoundsMillisecondsAwayFromZeroAtTheMidpoint()
    {
        foreach ((double milliseconds, int green) in new[]
        {
            (500d, 300), (1d, 1), (5000d, 3000), (7.5, 5), (17.5, 11), (2.5, 2), (501.67, 301), (500.3, 300),
        })
        {
            Assert.AreEqual(green, PlaybackChartViewerGreenNumber.FromMilliseconds(milliseconds), milliseconds.ToString());
        }
    }

    /// <summary>確定した緑数字はミリ秒×5/3を小数第2位に丸めて保存でき、保存範囲に収まらない値は換算できません（B2・B3・B4）。</summary>
    [TestMethod]
    public void GreenNumberConvertsToMillisecondsWithinTheStorableRange()
    {
        foreach ((int green, double milliseconds) in new[] { (300, 500d), (301, 501.67), (3000, 5000d), (1, 1.67), (2999, 4998.33) })
        {
            Assert.IsTrue(PlaybackChartViewerGreenNumber.TryToMilliseconds(green, out double converted), green.ToString());
            Assert.AreEqual(milliseconds, converted, green.ToString());
        }

        foreach (int outOfRange in new[] { 3001, 0, -1, int.MaxValue })
        {
            Assert.IsFalse(PlaybackChartViewerGreenNumber.TryToMilliseconds(outOfRange, out _), outOfRange.ToString());
        }
    }
}
