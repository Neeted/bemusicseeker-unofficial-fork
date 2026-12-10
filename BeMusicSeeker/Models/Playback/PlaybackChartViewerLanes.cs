#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Ribbit.BMS;

namespace BeMusicSeeker.Models;

/// <summary>入力番号と、レーン内のノーツ・LNを描く範囲および色の対応です。</summary>
internal readonly record struct PlaybackChartViewerLane(int Input, double X, double Width, int Color, bool IsOverlay = false)
{
    /// <summary>幅の割合を適用した頭と胴の左端です。</summary>
    internal double NoteX(PlaybackChartViewerSettings settings) => X + (Width - NoteWidth(settings)) / 2;

    /// <summary>幅の割合を適用した頭と胴の幅です。</summary>
    internal double NoteWidth(PlaybackChartViewerSettings settings) => Width * settings.NoteWidthPercent / 100;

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
    internal PlaybackChartViewerPlacement(PlaybackLaneMode mode, PlaybackChartViewerSettings settings)
        : this(mode, CreateKeys(KeyCount(mode), settings.Left),
            IsDouble(mode) ? CreateKeys(KeyCount(mode), settings.Right) : [])
    {
    }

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

    /// <summary>単独の皿またはホイールを左右へ動かせる譜面モードです。</summary>
    internal static bool SupportsScratchSide(PlaybackLaneMode mode)
        => mode is PlaybackLaneMode.Beat5 or PlaybackLaneMode.Beat7 or PlaybackLaneMode.Keyboard24;

    /// <summary>保存された変更を適用します。方式または使用中の数値指定が変わった側だけを確定し直します。</summary>
    internal PlaybackChartViewerPlacement WithSettings(PlaybackChartViewerSettings previous, PlaybackChartViewerSettings next)
    {
        int[] nextLeft = ApplySide(left, previous.Left, next.Left);
        int[] nextRight = ApplySide(right, previous.Right, next.Right);
        return ReferenceEquals(nextLeft, left) && ReferenceEquals(nextRight, right)
            ? this
            : new PlaybackChartViewerPlacement(Mode, nextLeft, nextRight);

        static int[] ApplySide(int[] keys, PlaybackChartViewerSideSettings previousSide, PlaybackChartViewerSideSettings nextSide)
        {
            int count = keys.Length;
            if (count == 0 || previousSide == nextSide)
            {
                return keys;
            }

            return previousSide.Arrangement != nextSide.Arrangement
                || (nextSide.Arrangement == PlaybackChartViewerArrangement.Numeric && previousSide.Sequence(count) != nextSide.Sequence(count))
                ? CreateKeys(count, nextSide)
                : keys;
        }
    }

    /// <summary>画面の片側にある鍵列だけに対応する元鍵番号です。対応する鍵列がなければ空を返します。</summary>
    internal ReadOnlySpan<int> SourceKeys(bool isRight) => isRight ? right : left;

    /// <summary>確定した鍵列を表示・保存用の書式で返します。</summary>
    internal string Sequence(bool isRight) => PlaybackChartViewerSideSettings.FormatSequence(isRight ? right : left);

    /// <summary>鍵列のある側で数値指定に切り替えた際に、表示中の列をその鍵数の設定に引き継ぎます。</summary>
    internal PlaybackChartViewerSideSettings CaptureSequence(bool isRight, PlaybackChartViewerSideSettings settings)
    {
        int[] keys = isRight ? right : left;
        return keys.Length > 0 ? settings.CaptureSequence(keys) : settings;
    }

    /// <summary>対象側で自動配置を選んでいる場合、そこだけを直前と異なる配置へ変更します。</summary>
    internal PlaybackChartViewerPlacement Reroll(bool isRight, PlaybackChartViewerSideSettings settings)
    {
        ReadOnlySpan<int> keys = SourceKeys(isRight);
        if (keys.IsEmpty || !settings.UsesRandomArrangement) { return this; }

        int[] next = CreateKeys(keys.Length, settings, keys);
        return isRight
            ? new PlaybackChartViewerPlacement(Mode, left, next)
            : new PlaybackChartViewerPlacement(Mode, next, right);
    }

    private static int[] CreateKeys(int count, PlaybackChartViewerSideSettings settings, ReadOnlySpan<int> excluded = default)
    {
        if (count == 0) { return []; }
        if (settings.Arrangement == PlaybackChartViewerArrangement.Numeric)
        {
            return settings.SourceKeys(count);
        }

        int[] keys = Enumerable.Range(1, count).ToArray();
        switch (settings.Arrangement)
        {
            case PlaybackChartViewerArrangement.Mirror:
                Array.Reverse(keys);
                break;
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
                    for (int i = 0; i < count; i++)
                    {
                        int rotated = (i + shift) % count;
                        keys[i] = reverse ? count - rotated : rotated + 1;
                    }
                }
                while (excluded.SequenceEqual(keys));
                break;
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
    private const int Border = 0x404040;
    private const int KeyboardDark = 0x000030;
    private const int KeyboardLight = 0x1a1a45;
    private static readonly int[] PopnColors = [0xc4c4c4, 0xfff500, 0x99ff67, 0x30b9f9, 0xff6c6c, 0x30b9f9, 0x99ff67, 0xfff500, 0xc4c4c4];
    private static readonly int[] PopnBackgrounds = [0x383838, 0x483008, 0x183c18, 0x18384c, 0x582020, 0x18384c, 0x183c18, 0x483008, 0x383838];
    private readonly Dictionary<int, PlaybackChartViewerJudgmentLane> judgmentLanes = [];
    private static readonly bool[] WhiteKeys = [true, false, true, false, true, true, false, true, false, true, false, true];

    /// <summary>初期の寸法はDIPで、狭いビューに合わせる横縮小は描画面に委ねます。</summary>
    internal PlaybackChartViewerLanes(PlaybackChartViewerPlacement placement, PlaybackChartViewerSettings settings)
    {
        PlaybackLaneMode mode = placement.Mode;
        double x = settings.LaneLineThickness;
        var lanes = new List<PlaybackChartViewerLane>();
        var bands = new List<PlaybackChartViewerLaneBand>();
        int borderColor = PlaybackChartViewerLane.ScaleColor(Border, settings.LaneLineIntensity / 100);
        double backgroundIntensity = settings.LaneBackgroundIntensity / 100;
        AddBand(0, x, borderColor);

        bool isDouble = PlaybackChartViewerPlacement.IsDouble(mode);
        bool flip = isDouble && settings.FlipDouble;
        IsPopn = PlaybackChartViewerPlacement.IsPms(mode);
        HasSeparatedFields = mode is PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14;
        double leftFieldEnd = 0;
        double rightFieldStart = 0;
        int rightLaneStart = 0;
        if (mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48)
        {
            if (isDouble || !settings.ScratchOnRight)
            {
                Wheel(flip ? 51 : 25);
            }
            Keys(flip ? 27 : 1, placement.SourceKeys(false));
            if (isDouble)
            {
                AddBand(x - settings.LaneLineThickness, settings.LaneLineThickness, 0xffffff);
                leftFieldEnd = rightFieldStart = x - settings.LaneLineThickness / 2;
                rightLaneStart = lanes.Count;
                Keys(flip ? 1 : 27, placement.SourceKeys(true));
                Wheel(flip ? 25 : 51);
            }
            else if (settings.ScratchOnRight)
            {
                Wheel(25);
            }
        }
        else if (IsPopn)
        {
            ReadOnlySpan<int> keys = placement.SourceKeys(false);
            bool usesBeatColors = settings.GetBeatNoteSkin(IsPopn).HasValue;
            for (int i = 0; i < keys.Length; i++)
            {
                bool white = i % 2 == 0;
                double width = white ? settings.KeyWidth : settings.BlackKeyWidth;
                int color = usesBeatColors ? BeatNoteColor(white) : PopnColors[i];
                lanes.Add(new PlaybackChartViewerLane(keys[i], Column(width, PopnBackgrounds[i]), width, color));
            }
        }
        else if (mode != PlaybackLaneMode.Unsupported)
        {
            if (isDouble || !settings.ScratchOnRight)
            {
                Disc(flip ? 16 : 8);
            }
            BeatKeys(flip ? 8 : 0, placement.SourceKeys(false));
            if (isDouble)
            {
                leftFieldEnd = x;
                x += settings.BeatDoubleGap;
                rightFieldStart = x;
                rightLaneStart = lanes.Count;
                AddBand(x, settings.LaneLineThickness, borderColor);
                x += settings.LaneLineThickness;
                BeatKeys(flip ? 0 : 8, placement.SourceKeys(true));
                Disc(flip ? 8 : 16);
            }
            else if (settings.ScratchOnRight)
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
            double firstBreak = lanes[outerCount].X - settings.LaneLineThickness / 2;
            double secondBreak = lanes[lastGroupStart].X - settings.LaneLineThickness / 2;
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
            AddBand(x, settings.LaneLineThickness, borderColor);
            x += settings.LaneLineThickness;
            return left;
        }

        void Disc(int input)
        {
            lanes.Add(new PlaybackChartViewerLane(input, Column(settings.ScratchWidth, BeatDark), settings.ScratchWidth, ScratchNote));
        }

        void BeatKeys(int inputOffset, ReadOnlySpan<int> keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                bool white = i % 2 == 0;
                double width = white ? settings.KeyWidth : settings.BlackKeyWidth;
                lanes.Add(new PlaybackChartViewerLane(inputOffset + keys[i], Column(width, white ? BeatLight : BeatDark), width, BeatNoteColor(white)));
            }
        }

        void Wheel(int upInput)
        {
            double left = Column(settings.ScratchWidth, KeyboardDark);
            lanes.Add(new PlaybackChartViewerLane(upInput, left, settings.ScratchWidth, WheelUpNote));
            lanes.Add(new PlaybackChartViewerLane(upInput + 1, left, settings.ScratchWidth, WheelDownNote));
        }

        void Keys(int firstInput, ReadOnlySpan<int> keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                int semitone = i % 12;
                bool white = WhiteKeys[semitone];
                double width = white ? settings.KeyWidth : settings.BlackKeyWidth;
                double left = white
                    ? Column(width, semitone < 5 ? KeyboardLight : KeyboardDark)
                    : x - (settings.LaneLineThickness + width) / 2;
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
