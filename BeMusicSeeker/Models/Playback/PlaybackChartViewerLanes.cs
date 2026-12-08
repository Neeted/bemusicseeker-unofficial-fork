#nullable enable
using System.Collections.Generic;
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
    internal int BodyColor => Dim(Color >> 16) << 16 | Dim(Color >> 8) << 8 | Dim(Color);

    private static int Dim(int color) => (int)((color & 0xff) * 0.42 + 0.5);
}

/// <summary>描画面を塗り分ける縦帯です。</summary>
internal readonly record struct PlaybackChartViewerLaneBand(double X, double Width, int Color);

/// <summary>譜面モードに従い、物理入力を描画列へ写像します。</summary>
internal sealed class PlaybackChartViewerLanes
{
    private const int Light = 0xbebebe;
    private const int Blue = 0x5074fe;
    private const int Scratch = 0xe04a4a;
    private const int Border = 0x404040;
    private const int KeyboardDark = 0x000030;
    private const int KeyboardLight = 0x1a1a45;
    private static readonly int[] PopnColors = [0xc4c4c4, 0xfff500, 0x99ff67, 0x30b9f9, 0xff6c6c, 0x30b9f9, 0x99ff67, 0xfff500, 0xc4c4c4];
    private static readonly bool[] WhiteKeys = [true, false, true, false, true, true, false, true, false, true, false, true];

    /// <summary>初期の寸法はDIPで、狭いビューに合わせる横縮小は描画面に委ねます。</summary>
    internal PlaybackChartViewerLanes(PlaybackLaneMode mode, PlaybackChartViewerSettings settings)
    {
        double x = settings.LaneLineThickness;
        var lanes = new List<PlaybackChartViewerLane>();
        var bands = new List<PlaybackChartViewerLaneBand>();
        AddBand(0, x, Border);

        if (mode is PlaybackLaneMode.Keyboard24 or PlaybackLaneMode.Keyboard48)
        {
            Wheel(25);
            Keys(1);
            if (mode == PlaybackLaneMode.Keyboard48)
            {
                AddBand(x - settings.LaneLineThickness, settings.LaneLineThickness, 0xffffff);
                Keys(27);
                Wheel(51);
            }
        }
        else if (mode is PlaybackLaneMode.Popn5 or PlaybackLaneMode.Popn9)
        {
            int count = mode == PlaybackLaneMode.Popn5 ? 5 : 9;
            for (int i = 0; i < count; i++)
            {
                lanes.Add(new PlaybackChartViewerLane(i + 1, Column(settings.KeyWidth), settings.KeyWidth, PopnColors[i]));
            }
        }
        else if (mode != PlaybackLaneMode.Unsupported)
        {
            int count = mode is PlaybackLaneMode.Beat5 or PlaybackLaneMode.Beat10 ? 5 : 7;
            lanes.Add(new PlaybackChartViewerLane(8, Column(settings.ScratchWidth), settings.ScratchWidth, Scratch));
            BeatKeys(1, count);
            if (mode is PlaybackLaneMode.Beat10 or PlaybackLaneMode.Beat14)
            {
                double gap = settings.KeyWidth * 1.2;
                AddBand(x, gap, 0x808080);
                x += gap;
                BeatKeys(9, count);
                lanes.Add(new PlaybackChartViewerLane(16, Column(settings.ScratchWidth), settings.ScratchWidth, Scratch));
            }
        }

        Width = lanes.Count > 0 ? x : 0;
        Lanes = lanes.AsReadOnly();
        Bands = bands.AsReadOnly();

        void AddBand(double left, double width, int color)
        {
            if (width > 0)
            {
                bands.Add(new PlaybackChartViewerLaneBand(left, width, color));
            }
        }

        double Column(double width, int background = 0)
        {
            double left = x;
            AddBand(left, width, background);
            x += width;
            AddBand(x, settings.LaneLineThickness, Border);
            x += settings.LaneLineThickness;
            return left;
        }

        void BeatKeys(int firstInput, int count)
        {
            for (int i = 0; i < count; i++)
            {
                lanes.Add(new PlaybackChartViewerLane(firstInput + i, Column(settings.KeyWidth), settings.KeyWidth, i % 2 == 0 ? Light : Blue));
            }
        }

        void Wheel(int upInput)
        {
            double left = Column(settings.ScratchWidth, KeyboardDark);
            lanes.Add(new PlaybackChartViewerLane(upInput, left, settings.ScratchWidth, 0x0000ff));
            lanes.Add(new PlaybackChartViewerLane(upInput + 1, left, settings.ScratchWidth, 0xff0000));
        }

        void Keys(int firstInput)
        {
            double stride = settings.KeyWidth + settings.LaneLineThickness;
            for (int i = 0; i < 24; i++)
            {
                int semitone = i % 12;
                bool white = WhiteKeys[semitone];
                double left = white ? Column(settings.KeyWidth, semitone < 5 ? KeyboardLight : KeyboardDark) : x - stride / 2;
                lanes.Add(new PlaybackChartViewerLane(firstInput + i, left, settings.KeyWidth, white ? Light : Blue, IsOverlay: !white));
            }
        }
    }

    /// <summary>左右の境界を含む全レーン幅です。</summary>
    internal double Width { get; }

    /// <summary>個々の入力の描画範囲です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLane> Lanes { get; }

    /// <summary>黒鍵を重ねる前に描く背景と境界線です。</summary>
    internal IReadOnlyList<PlaybackChartViewerLaneBand> Bands { get; }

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
