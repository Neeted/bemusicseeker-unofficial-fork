#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>入力番号と、レーン内のノーツ・LNを描く範囲および色の対応です。</summary>
internal readonly record struct PlaybackChartViewerLane(int Input, double X, double Width, int Color, bool IsOverlay = false)
{
    /// <summary>PMSで、配置後の上段に対応する偶数列かを示します。</summary>
    internal bool IsPmsUpper { get; init; }

    /// <summary>個別のスキン調整前に、頭と胴の幅率を適用した範囲の左端です。</summary>
    internal double NoteX(PlaybackChartViewerSettings settings) => X + (Width - NoteWidth(settings)) / 2;

    /// <summary>個別のスキン調整前に、ノーツ頭と胴へ共通の幅率を適用した幅です。</summary>
    internal double NoteWidth(PlaybackChartViewerSettings settings) => Width * settings.Skin.NoteWidthPercent / 100;

    /// <summary>各色成分を独立に暗くした、ロングノーツの胴の色です。</summary>
    internal int BodyColor => ScaleColor(Color, 0.42);

    /// <summary>保持している間だけ使う、同じレーン色の明るい胴です。</summary>
    internal int HeldColor => ScaleColor(Color, 0.78);

    /// <summary>RGBの各成分に同じ強度を掛けて四捨五入します。</summary>
    internal static int ScaleColor(int color, double intensity) =>
        Component(color >> 16, intensity) << 16 | Component(color >> 8, intensity) << 8 | Component(color, intensity);

    private static int Component(int color, double intensity) => (int)((color & 0xff) * intensity + 0.5);
}

/// <summary>描画面を塗り分ける縦帯です。</summary>
internal readonly record struct PlaybackChartViewerLaneBand(double X, double Width, int Color);

/// <summary>プレイ面または判定群が占める譜面内の横範囲です。</summary>
internal readonly record struct PlaybackChartViewerLaneSpan(double X, double Width)
{
    /// <summary>横範囲の中央です。</summary>
    internal double Center => X + Width / 2;
}

/// <summary>判定に使う配置先の群と、同時刻での画面左からの順序です。</summary>
internal readonly record struct PlaybackChartViewerJudgmentLane(int Group, int Order);

/// <summary>一回の再生で使う画面左右の元鍵番号を保持する、変更不能な配置です。</summary>
internal sealed class PlaybackChartViewerPlacement
{
    private readonly int[] left;
    private readonly int[] right;

    /// <summary>採用譜面の鍵数と保存済みの設定から、その再生の初期配置を確定します。</summary>
    /// <param name="mode">採用譜面のレーンモードです。</param>
    /// <param name="settings">保存済みの表示設定です。</param>
    /// <param name="memory">RANDOM系の配置を起動中だけ保持する所です。nullなら、この再生のためだけに抽選します。</param>
    internal PlaybackChartViewerPlacement(PlaybackLaneMode mode, PlaybackChartViewerOptions settings,
        PlaybackChartViewerArrangementMemory? memory = null)
        : this(mode, ResolveKeys(memory, false, KeyCount(mode), settings.Left),
            IsDouble(mode) ? ResolveKeys(memory, true, KeyCount(mode), settings.Right) : [])
    {
    }

    private static int[] ResolveKeys(PlaybackChartViewerArrangementMemory? memory, bool isRight, int count, PlaybackChartViewerSideSettings side)
        => memory?.Resolve(isRight, count, side) ?? CreateKeys(count, side);

    private PlaybackChartViewerPlacement(PlaybackLaneMode mode, int[] left, int[] right)
    {
        Mode = mode;
        this.left = left;
        this.right = right;
    }

    /// <summary>置換が対応する譜面モードです。</summary>
    internal PlaybackLaneMode Mode { get; }

    /// <summary>片側で独立して並べ替える鍵数です。皿とホイールは含みません。</summary>
    internal static int KeyCount(PlaybackLaneMode mode) => mode switch
    {
        PlaybackLaneMode.Beat5 or PlaybackLaneMode.Beat10 or PlaybackLaneMode.Popn5 => 5,
        PlaybackLaneMode.Beat7 or PlaybackLaneMode.Beat14 => 7,
        PlaybackLaneMode.Popn9 => 9,
        PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48 => 24,
        _ => 0,
    };

    /// <summary>PMSの鍵配置を使う譜面モードです。</summary>
    internal static bool IsPms(PlaybackLaneMode mode) => mode is PlaybackLaneMode.Popn5 or PlaybackLaneMode.Popn9;

    /// <summary>左右のパートを持つ譜面モードです。</summary>
    internal static bool IsDouble(PlaybackLaneMode mode)
        => mode is PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14 or PlaybackLaneMode.Keyboard48;

    /// <summary>保存された変更を適用します。方式または使用中の数値指定が変わった側だけを確定し直します。</summary>
    /// <remarks>方式が変わった側のRANDOM系は、呼出元が <paramref name="memory"/> の保持値を捨てた後の値を使います。</remarks>
    internal PlaybackChartViewerPlacement WithSettings(PlaybackChartViewerOptions previous, PlaybackChartViewerOptions next,
        PlaybackChartViewerArrangementMemory? memory = null)
    {
        int[] nextLeft = ApplySide(left, false, previous.Left, next.Left, memory);
        int[] nextRight = ApplySide(right, true, previous.Right, next.Right, memory);
        return ReferenceEquals(nextLeft, left) && ReferenceEquals(nextRight, right)
            ? this
            : new PlaybackChartViewerPlacement(Mode, nextLeft, nextRight);

        static int[] ApplySide(int[] keys, bool isRight, PlaybackChartViewerSideSettings previousSide, PlaybackChartViewerSideSettings nextSide,
            PlaybackChartViewerArrangementMemory? memory)
        {
            int count = keys.Length;
            if (count == 0 || previousSide == nextSide)
            {
                return keys;
            }

            return previousSide.Arrangement != nextSide.Arrangement
                || (nextSide.Arrangement == PlaybackChartViewerArrangement.Numeric && previousSide.Sequence(count) != nextSide.Sequence(count))
                ? ResolveKeys(memory, isRight, count, nextSide)
                : keys;
        }
    }

    /// <summary>画面の片側にある鍵列だけに対応する元鍵番号です。対応する鍵列がなければ空を返します。</summary>
    internal ReadOnlySpan<int> SourceKeys(bool isRight) => isRight ? right : left;

    /// <summary>確定した鍵列を表示・保存用の書式で返します。</summary>
    internal string Sequence(bool isRight) => PlaybackChartViewerSideSettings.FormatSequence(isRight ? right : left);

    /// <summary>対象側で自動配置を選んでいる場合、そこだけを直前と異なる配置へ変更します。</summary>
    /// <remarks>変更した配置は <paramref name="memory"/> にも保持し、次の再生でも使います。</remarks>
    internal PlaybackChartViewerPlacement Reroll(bool isRight, PlaybackChartViewerSideSettings settings,
        PlaybackChartViewerArrangementMemory? memory = null)
    {
        ReadOnlySpan<int> keys = SourceKeys(isRight);
        if (keys.IsEmpty || !CanRandomize(settings.Arrangement, keys.Length)) { return this; }

        int[] next = CreateKeys(keys.Length, settings, keys);
        memory?.Remember(isRight, next);
        return WithSide(isRight, next);
    }

    /// <summary>R-RANDOMまたはSPLITの選択欄で選んだ配置を、保存せずにその再生の対象側へ反映します。</summary>
    /// <remarks>鍵列がない側、選択中の方式で選べない配置、現在と同じ配置は変更しません。反映した配置は <paramref name="memory"/> にも保持します。</remarks>
    internal PlaybackChartViewerPlacement WithSelectedKeys(bool isRight, PlaybackChartViewerSideSettings settings, ReadOnlySpan<int> selected,
        PlaybackChartViewerArrangementMemory? memory = null)
    {
        ReadOnlySpan<int> keys = SourceKeys(isRight);
        if (keys.IsEmpty || keys.SequenceEqual(selected) || !IsSelectable(settings.Arrangement, selected))
        {
            return this;
        }

        int[] next = selected.ToArray();
        memory?.Remember(isRight, next);
        return WithSide(isRight, next);
    }

    private PlaybackChartViewerPlacement WithSide(bool isRight, int[] keys)
        => isRight
            ? new PlaybackChartViewerPlacement(Mode, left, keys)
            : new PlaybackChartViewerPlacement(Mode, keys, right);

    /// <summary>再抽選に対応する自動配置が、その鍵数で抽選できるかを判定します。7鍵以外のRANDOM(2356)とSPLITは正規配置になります。</summary>
    internal static bool CanRandomize(PlaybackChartViewerArrangement arrangement, int count) => arrangement switch
    {
        PlaybackChartViewerArrangement.Random or PlaybackChartViewerArrangement.RotationalRandom => count > 1,
        PlaybackChartViewerArrangement.Random2356 or PlaybackChartViewerArrangement.Split1P or PlaybackChartViewerArrangement.Split2P
            => count == SplitKeyCount,
        _ => false,
    };

    /// <summary>RANDOM(2356)とSPLITが対象とする鍵数です。</summary>
    internal const int SplitKeyCount = 7;

    private static readonly int[] SplitBlackKeys = [2, 4, 6];
    private static readonly int[] SplitWhiteKeys = [1, 3, 5, 7];

    /// <summary>7鍵のSPLITで黒鍵の並べ替えを選べる全配置を、辞書順に返します。</summary>
    internal static IReadOnlyList<int[]> SplitBlackChoices { get; } = Permutations(SplitBlackKeys);

    /// <summary>7鍵のSPLITで白鍵の並べ替えを選べる全配置を、辞書順に返します。</summary>
    internal static IReadOnlyList<int[]> SplitWhiteChoices { get; } = Permutations(SplitWhiteKeys);

    /// <summary>R-RANDOMで選べる、正規とMIRRORを除く循環配置です。順方向を左端の鍵番号の昇順、続いて逆方向を左端の鍵番号の昇順で返します。</summary>
    internal static IReadOnlyList<int[]> RotationChoices(int count)
    {
        var choices = new List<int[]>(Math.Max(0, 2 * (count - 1)));
        for (int shift = 1; shift < count; shift++)
        {
            choices.Add(Rotate(count, shift, reverse: false));
        }

        for (int shift = count - 1; shift >= 1; shift--)
        {
            choices.Add(Rotate(count, shift, reverse: true));
        }

        return choices;
    }

    private static int[] Rotate(int count, int shift, bool reverse)
    {
        int[] keys = new int[count];
        for (int i = 0; i < count; i++)
        {
            int rotated = (i + shift) % count;
            keys[i] = reverse ? count - rotated : rotated + 1;
        }

        return keys;
    }

    /// <summary>SPLITまたはRANDOM(2356)で、黒鍵を置く位置です。0から数えます。</summary>
    internal static ReadOnlySpan<int> BlackPositions(PlaybackChartViewerArrangement arrangement) => arrangement switch
    {
        PlaybackChartViewerArrangement.Random2356 => [0, 3, 6],
        PlaybackChartViewerArrangement.Split1P => [0, 1, 2],
        PlaybackChartViewerArrangement.Split2P => [4, 5, 6],
        _ => [],
    };

    private static int[] WhitePositions(PlaybackChartViewerArrangement arrangement)
    {
        ReadOnlySpan<int> black = BlackPositions(arrangement);
        var positions = new List<int>(4);
        for (int i = 0; i < SplitKeyCount; i++)
        {
            if (!black.Contains(i)) { positions.Add(i); }
        }

        return positions.ToArray();
    }

    /// <summary>黒鍵・白鍵を置く位置に、それぞれ指定した並びを入れた7鍵の配置を作ります。</summary>
    internal static int[] ComposeSplit(PlaybackChartViewerArrangement arrangement, ReadOnlySpan<int> black, ReadOnlySpan<int> white)
    {
        int[] keys = new int[SplitKeyCount];
        ReadOnlySpan<int> blackPositions = BlackPositions(arrangement);
        for (int i = 0; i < blackPositions.Length; i++) { keys[blackPositions[i]] = black[i]; }
        int[] whitePositions = WhitePositions(arrangement);
        for (int i = 0; i < whitePositions.Length; i++) { keys[whitePositions[i]] = white[i]; }
        return keys;
    }

    /// <summary>R-RANDOMまたはSPLITの選択欄で、その方式に選べる配置かを判定します。</summary>
    internal static bool IsSelectable(PlaybackChartViewerArrangement arrangement, ReadOnlySpan<int> keys)
    {
        if (arrangement == PlaybackChartViewerArrangement.RotationalRandom)
        {
            foreach (int[] choice in RotationChoices(keys.Length))
            {
                if (keys.SequenceEqual(choice)) { return true; }
            }

            return false;
        }

        if (arrangement is not (PlaybackChartViewerArrangement.Split1P or PlaybackChartViewerArrangement.Split2P)
            || keys.Length != SplitKeyCount)
        {
            return false;
        }

        // 鍵番号が1～7の並べ替えで、黒鍵を置く位置がすべて黒鍵なら、白鍵は残りの位置に収まる。
        int occupied = 0;
        foreach (int key in keys)
        {
            if (key < 1 || key > SplitKeyCount || (occupied & (1 << key)) != 0) { return false; }
            occupied |= 1 << key;
        }

        foreach (int position in BlackPositions(arrangement))
        {
            if (keys[position] % 2 != 0) { return false; }
        }

        return true;
    }

    /// <summary>辞書順に並べた全順列を作ります。</summary>
    private static int[][] Permutations(int[] source)
    {
        var results = new List<int[]>();
        var current = new List<int>(source.Length);
        bool[] used = new bool[source.Length];
        Build();
        return results.ToArray();

        void Build()
        {
            if (current.Count == source.Length)
            {
                results.Add(current.ToArray());
                return;
            }

            for (int i = 0; i < source.Length; i++)
            {
                if (used[i]) { continue; }
                used[i] = true;
                current.Add(source[i]);
                Build();
                current.RemoveAt(current.Count - 1);
                used[i] = false;
            }
        }
    }

    /// <summary>設定欄が表示する鍵数です。その側に鍵列があればその鍵数、なければ左側の鍵数、左にもなければ7鍵です。</summary>
    internal static int DisplayKeyCount(PlaybackChartViewerPlacement? placement, bool isRight)
    {
        if (placement is null) { return SplitKeyCount; }
        int own = placement.SourceKeys(isRight).Length;
        if (own > 0) { return own; }
        int leftCount = placement.SourceKeys(false).Length;
        return leftCount > 0 ? leftCount : SplitKeyCount;
    }

    /// <summary>設定からその鍵数の配置を作ります。RANDOM系では <paramref name="excluded"/> と異なる配置を新たに抽選します。</summary>
    internal static int[] CreateKeys(int count, PlaybackChartViewerSideSettings settings, ReadOnlySpan<int> excluded = default)
    {
        if (count == 0) { return []; }
        if (settings.Arrangement == PlaybackChartViewerArrangement.Numeric)
        {
            return settings.SourceKeys(count);
        }

        int[] keys = Enumerable.Range(1, count).ToArray();
        if (settings.Arrangement == PlaybackChartViewerArrangement.Mirror)
        {
            Array.Reverse(keys);
        }
        else if (CanRandomize(settings.Arrangement, count))
        {
            switch (settings.Arrangement)
            {
                case PlaybackChartViewerArrangement.Random:
                    do { Random.Shared.Shuffle(keys); }
                    while (excluded.SequenceEqual(keys));
                    break;
                case PlaybackChartViewerArrangement.RotationalRandom:
                    // 正規とMIRRORを除いた、両方向の循環配置から選びます。
                    do
                    {
                        int shift = Random.Shared.Next(1, count);
                        bool reverse = Random.Shared.Next(2) == 0;
                        keys = Rotate(count, shift, reverse);
                    }
                    while (excluded.SequenceEqual(keys));
                    break;
                default:
                    // 黒鍵と白鍵を別々に並べ替え、直前と異なる配置になるまで引き直す。
                    int[] black = [.. SplitBlackKeys];
                    int[] white = [.. SplitWhiteKeys];
                    do
                    {
                        Random.Shared.Shuffle(black);
                        Random.Shared.Shuffle(white);
                        keys = ComposeSplit(settings.Arrangement, black, white);
                    }
                    while (excluded.SequenceEqual(keys));
                    break;
            }
        }

        return keys;
    }
}

/// <summary>譜面モードに従い、物理入力を描画列へ写像します。</summary>
internal sealed class PlaybackChartViewerLanes
{
    /// <summary>白鍵の単色ノーツです。</summary>
    internal const int WhiteNote = 0xbebebe;

    /// <summary>黒鍵の単色ノーツです。</summary>
    internal const int BlueNote = 0x5074fe;

    /// <summary>皿の単色ノーツです。</summary>
    internal const int ScratchNote = 0xe04a4a;

    /// <summary>上ホイールの単色ノーツと、装飾ノーツの青鍵系列を識別する色です。</summary>
    internal const int WheelUpNote = 0x0000ff;

    /// <summary>下ホイールの単色ノーツと、装飾ノーツの皿系列を識別する色です。</summary>
    internal const int WheelDownNote = 0xff0000;

    private const int BeatDark = 0x0a0a0a;
    private const int BeatLight = 0x1e1e1e;
    private const int Border = 0x595959;
    private const int KeyboardDark = 0x000030;
    private const int KeyboardLight = 0x1a1a45;
    private static readonly int[] PopnColors = [0xc4c4c4, 0xfff500, 0x99ff67, 0x30b9f9, 0xff6c6c, 0x30b9f9, 0x99ff67, 0xfff500, 0xc4c4c4];
    private static readonly int[] PopPigments = [0xe2e7ef, 0xf8e52b, 0x20d34f, 0x27abf8, 0xff3544, 0x27abf8, 0x20d34f, 0xf8e52b, 0xe2e7ef];
    private static readonly int[] PopnBackgrounds = [0x383838, 0x483008, 0x183c18, 0x18384c, 0x582020, 0x18384c, 0x183c18, 0x483008, 0x383838];
    private readonly Dictionary<int, PlaybackChartViewerJudgmentLane> judgmentLanes = [];
    private static readonly bool[] WhiteKeys = [true, false, true, false, true, true, false, true, false, true, false, true];

    /// <summary>初期の寸法はDIPで、狭いビューに合わせる横縮小は描画面に委ねます。</summary>
    internal PlaybackChartViewerLanes(PlaybackChartViewerPlacement placement, PlaybackChartViewerSettings settings)
    {
        PlaybackLaneMode mode = placement.Mode;
        double x = settings.Skin.LaneLineThickness;
        var lanes = new List<PlaybackChartViewerLane>();
        var bands = new List<PlaybackChartViewerLaneBand>();
        IsPopn = PlaybackChartViewerPlacement.IsPms(mode);
        int borderColor = PlaybackChartViewerLane.ScaleColor(IsPopn ? 0x404040 : Border, settings.Skin.LaneLineIntensity / 100);
        double backgroundIntensity = settings.Skin.LaneBackgroundIntensity / 100;
        AddBand(0, x, borderColor);

        bool isDouble = PlaybackChartViewerPlacement.IsDouble(mode);
        bool flip = isDouble && settings.FlipDouble;
        HasSeparatedFields = mode is PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14;
        double leftFieldEnd = 0;
        double rightFieldStart = 0;
        int rightLaneStart = 0;
        if (mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48)
        {
            if (isDouble || settings.Playside != PlaybackChartViewerPlayside.P2)
            {
                Wheel(flip ? 51 : 25);
            }
            Keys(flip ? 27 : 1, placement.SourceKeys(false));
            if (isDouble)
            {
                AddBand(x - settings.Skin.LaneLineThickness, settings.Skin.LaneLineThickness, 0xffffff);
                leftFieldEnd = rightFieldStart = x - settings.Skin.LaneLineThickness / 2;
                rightLaneStart = lanes.Count;
                Keys(flip ? 1 : 27, placement.SourceKeys(true));
                Wheel(flip ? 25 : 51);
            }
            else if (settings.Playside == PlaybackChartViewerPlayside.P2)
            {
                Wheel(25);
            }
        }
        else if (IsPopn)
        {
            ReadOnlySpan<int> keys = placement.SourceKeys(false);
            bool pop = settings.Skin.NoteSkin is PlaybackChartViewerNoteSkin.Pop or PlaybackChartViewerNoteSkin.PopStatic;
            // 5列のPOPも中央を赤にした鏡像にする。従来の単色・beat系は左5列のまま。
            int offset = pop ? (PopPigments.Length - keys.Length) / 2 : 0;
            for (int i = 0; i < keys.Length; i++)
            {
                bool lower = i % 2 == 0;
                double width = lower ? settings.Skin.KeyWidth : settings.Skin.BlackKeyWidth;
                int color = settings.Skin.NoteSkin switch
                {
                    PlaybackChartViewerNoteSkin.PmsSimple => PopnColors[i],
                    PlaybackChartViewerNoteSkin.Pop or PlaybackChartViewerNoteSkin.PopStatic => PopPigments[i + offset],
                    PlaybackChartViewerNoteSkin.PmsBeat or PlaybackChartViewerNoteSkin.PmsBeatPulse => lower ? 0xe2e7ec : 0x68cdfb,
                    _ => BeatNoteColor(lower),
                };
                lanes.Add(new PlaybackChartViewerLane(keys[i], Column(width, PopnBackgrounds[i + offset]), width, color) { IsPmsUpper = !lower });
            }
        }
        else if (mode != PlaybackLaneMode.Unsupported)
        {
            if (isDouble || settings.Playside != PlaybackChartViewerPlayside.P2)
            {
                Disc(flip ? 16 : 8);
            }
            BeatKeys(flip ? 8 : 0, placement.SourceKeys(false));
            if (isDouble)
            {
                leftFieldEnd = x;
                x += settings.Skin.BeatDoubleGap;
                rightFieldStart = x;
                rightLaneStart = lanes.Count;
                AddBand(x, settings.Skin.LaneLineThickness, borderColor);
                x += settings.Skin.LaneLineThickness;
                BeatKeys(flip ? 0 : 8, placement.SourceKeys(true));
                Disc(flip ? 8 : 16);
            }
            else if (settings.Playside == PlaybackChartViewerPlayside.P2)
            {
                Disc(8);
            }
        }

        Width = lanes.Count > 0 ? x : 0;
        Lanes = lanes.AsReadOnly();
        Bands = bands.AsReadOnly();
        PlayFields = isDouble
            ? [new(0, leftFieldEnd), new(rightFieldStart, Width - rightFieldStart)]
            : [new(0, Width)];
        if (IsPopn)
        {
            int outerCount = mode == PlaybackLaneMode.Popn9 ? 3 : 2;
            int lastGroupStart = lanes.Count - outerCount;
            double firstBreak = lanes[outerCount].X - settings.Skin.LaneLineThickness / 2;
            double secondBreak = lanes[lastGroupStart].X - settings.Skin.LaneLineThickness / 2;
            JudgmentGroups = [new(0, firstBreak), new(firstBreak, secondBreak - firstBreak), new(secondBreak, Width - secondBreak)];
            for (int i = 0; i < lanes.Count; i++)
            {
                int group = i < outerCount ? 0 : i < lastGroupStart ? 1 : 2;
                judgmentLanes.Add(lanes[i].Input, new(group, i));
            }
        }
        else
        {
            JudgmentGroups = PlayFields;
            for (int i = 0; i < lanes.Count; i++)
            {
                // 上下ホイールは同じ中央位置なので、追加順の上→下で判定します。
                judgmentLanes.Add(lanes[i].Input, new(isDouble && i >= rightLaneStart ? 1 : 0, i));
            }
        }

        void AddBand(double left, double width, int color)
        {
            if (width > 0)
            {
                bands.Add(new PlaybackChartViewerLaneBand(left, width, color));
            }
        }

        double Column(double width, int background)
        {
            double left = x;
            AddBand(left, width, PlaybackChartViewerLane.ScaleColor(background, backgroundIntensity));
            x += width;
            AddBand(x, settings.Skin.LaneLineThickness, borderColor);
            x += settings.Skin.LaneLineThickness;
            return left;
        }

        void Disc(int input)
        {
            lanes.Add(new PlaybackChartViewerLane(input, Column(settings.Skin.ScratchWidth, BeatDark), settings.Skin.ScratchWidth, ScratchNote));
        }

        void BeatKeys(int inputOffset, ReadOnlySpan<int> keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                bool white = i % 2 == 0;
                double width = white ? settings.Skin.KeyWidth : settings.Skin.BlackKeyWidth;
                lanes.Add(new PlaybackChartViewerLane(inputOffset + keys[i], Column(width, white ? BeatLight : BeatDark), width, BeatNoteColor(white)));
            }
        }

        void Wheel(int upInput)
        {
            double left = Column(settings.Skin.ScratchWidth, KeyboardDark);
            lanes.Add(new PlaybackChartViewerLane(upInput, left, settings.Skin.ScratchWidth, WheelUpNote));
            lanes.Add(new PlaybackChartViewerLane(upInput + 1, left, settings.Skin.ScratchWidth, WheelDownNote));
        }

        void Keys(int firstInput, ReadOnlySpan<int> keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                int semitone = i % 12;
                bool white = WhiteKeys[semitone];
                double width = white ? settings.Skin.KeyWidth : settings.Skin.BlackKeyWidth;
                double left = white
                    ? Column(width, semitone < 5 ? KeyboardLight : KeyboardDark)
                    : x - (settings.Skin.LaneLineThickness + width) / 2;
                lanes.Add(new PlaybackChartViewerLane(firstInput - 1 + keys[i], left, width, BeatNoteColor(white), IsOverlay: !white));
            }
        }
    }

    private static int BeatNoteColor(bool white) => white ? WhiteNote : BlueNote;

    /// <summary>左右の境界を含む全レーン幅です。</summary>
    internal double Width { get; }

    /// <summary>個々の入力の描画範囲です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLane> Lanes { get; }

    /// <summary>黒鍵を重ねる前に描く背景と境界線です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLaneBand> Bands { get; }

    /// <summary>beat DPは両面の間で横線を分けます。間隔ゼロでも両面の縁を保ちます。</summary>
    internal bool HasSeparatedFields { get; }

    /// <summary>PMS系ではプレイ面の判定位置を三群に分けます。</summary>
    internal bool IsPopn { get; }

    /// <summary>左右の境界を含む各プレイ面の横範囲です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLaneSpan> PlayFields { get; }

    /// <summary>配置先の判定文字を中心揃えする横範囲です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLaneSpan> JudgmentGroups { get; }

    /// <summary>配置済みの入力について、判定群と群をまたぐ同時打鍵の順序を取得します。</summary>
    internal bool TryGetJudgmentLane(int input, out PlaybackChartViewerJudgmentLane lane)
        => judgmentLanes.TryGetValue(input, out lane);

    /// <summary>物理入力のうち鍵と分けて密度を数える皿またはホイールです。</summary>
    internal static bool IsScratch(PlaybackLaneMode mode, int input) => mode switch
    {
        PlaybackLaneMode.Beat5 or PlaybackLaneMode.Beat7 => input == 8,
        PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14 => input is 8 or 16,
        PlaybackLaneMode.Keyboard24 => input is 25 or 26,
        PlaybackLaneMode.Keyboard48 => input is 25 or 26 or 51 or 52,
        _ => false,
    };
}
