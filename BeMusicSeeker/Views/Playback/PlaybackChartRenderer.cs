#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using BeMusicSeeker.Models;
using Ribbit.BMS;
using Vortice;
using Vortice.Direct2D1;

namespace BeMusicSeeker.Views;

/// <summary>完成済みの譜面索引を再生時計から投影し、指定されたDirect2D描画面へ重ねます。</summary>
internal sealed partial class PlaybackChartRenderer : IDisposable
{
    private const int Black = 0x000000;
    private const int White = 0xffffff;
    private const int Mine = 0x880000;
    private const int Invisible = 0xffff00;
    private const int BpmColor = 0x00ff00;
    private const int ScrollColor = 0xffff00;
    private const int StopColor = 0xff00ff;
    private const int JudgmentColor = 0xff0000;
    private const int BeatGridColor = 0x808080;
    private const int SubdivisionGridColor = 0x404040;
    private const double LabelSpace = 84;

    private readonly ID2D1DeviceContext3 target;
    private readonly PlaybackChartViewerFrame frame = new();
    private readonly PlaybackChartViewerSkin skin;
    private readonly PlaybackChartViewerLane[] lanes = new PlaybackChartViewerLane[53];
    private readonly Dictionary<int, ID2D1SolidColorBrush> solidBrushes = [];
    private PlaybackChartViewerData? data;
    private PlaybackChartViewerPlacement? placement;
    private PlaybackChartViewerLanes? layout;
    private PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default;
    private DpiScale dpi;

    /// <summary>描画担当スレッド上で、描画先の資源ドメインを使うレンダラーを作ります。</summary>
    internal PlaybackChartRenderer(ID2D1DeviceContext3 target)
    {
        this.target = target;
        skin = new PlaybackChartViewerSkin(target);
        noteAtlas = new PlaybackViewerBitmap(target);
    }

    /// <summary>索引・設定・鍵配置を受け取り、現在必要な固定スキンと描画資源を最初の提示前に用意します。</summary>
    internal void Prepare(PlaybackChartViewerData? data, PlaybackChartViewerSettings settings,
        PlaybackChartViewerPlacement? placement, string greatLabel, string coolLabel, DpiScale dpi, Size chartSize)
    {
        if (!ReferenceEquals(this.data, data))
        {
            // 配置も索引を参照するため、次の譜面が描けない場合でも切替時に外します。
            frame.AnnotationLayout = null;
            ClearAnnotations();
        }

        // 頭の絵の画素幅は描画時と同じ倍率で求めます。
        this.dpi = dpi;

        if (!ReferenceEquals(this.data, data) || this.settings != settings || !ReferenceEquals(this.placement, placement))
        {
            layout = data is { IsSupported: true } && placement is not null
                ? new PlaybackChartViewerLanes(placement, settings)
                : null;
            if (layout is not null)
            {
                PrepareLanes(layout);
                PrepareAnnotationFormat();
            }
        }

        if (layout is not null)
        {
            if (chartSize.Width > 0)
            {
                PrepareNoteAtlas(layout, settings, chartSize.Width, dpi);
            }

            skin.Prepare(settings, layout.IsPopn, greatLabel, coolLabel, dpi);
        }

        this.data = data;
        this.settings = settings;
        this.placement = placement;
    }

    /// <summary>
    /// 譜面枠を黒で描き、現在位置のノーツ・注記・演出を枠内に描きます。原点は描画先の変換に含まれます。
    /// 原点は描画中だけ最も近い物理画素の境界へ移し、部品の縁を画素の境界へ揃えます。
    /// </summary>
    internal void Draw(PlaybackClockFrame clock, Size size)
    {
        if (data is null || layout is null || size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        (double left, double width, double xScale) = Fit(layout, size.Width);
        double right = left + width;
        double height = size.Height;
        data.Collect(clock, height, dpi.DpiScaleY, settings, frame, layout);

        Matrix3x2 transform = target.Transform;
        target.Transform = transform with
        {
            M31 = (float)(NearestEdge(transform.M31 * dpi.DpiScaleX) / dpi.DpiScaleX),
            M32 = (float)(NearestEdge(transform.M32 * dpi.DpiScaleY) / dpi.DpiScaleY),
        };
        target.PushAxisAlignedClip(Rectangle(0, 0, size.Width, height), AntialiasMode.Aliased);
        try
        {
            Fill(Black, 0, 0, size.Width, height);
            foreach (PlaybackChartViewerLaneBand band in layout.Bands)
            {
                FillColumns(band.Color, Columns(left + band.X * xScale, band.Width * xScale), 0, (int)Math.Ceiling(height * dpi.DpiScaleY));
            }

            foreach (PlaybackChartViewerGridLine line in frame.Grid)
            {
                DrawLaneLine(line.IsBeat ? BeatGridColor : SubdivisionGridColor, line.Y, settings.MeasureLineThickness);
            }

            double markerWidth = 8 * xScale;
            foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
            {
                switch (mark.Kind)
                {
                    case PlaybackChartViewerMarkKind.Measure:
                        DrawLaneLine(White, mark.Y, settings.MeasureLineThickness);
                        break;
                    case PlaybackChartViewerMarkKind.Bpm:
                        Line(BpmColor, right, markerWidth, mark.Y, settings.EventLineThickness);
                        break;
                    case PlaybackChartViewerMarkKind.Scroll:
                        Line(ScrollColor, left - markerWidth, markerWidth, mark.Y, settings.EventLineThickness);
                        break;
                    case PlaybackChartViewerMarkKind.Stop:
                        Line(StopColor, left - markerWidth, markerWidth, mark.Y, settings.EventLineThickness);
                        break;
                }
            }

            // 判定線を基準とする演出も、画素行へ揃えた判定線の下端を使います。
            int judgeRow = frame.Projection.Row(frame.Projection.Judge);
            double judge = judgeRow / dpi.DpiScaleY;
            if (frame.GlowPhase is double phase)
            {
                skin.DrawGlow(layout, left, xScale, (judgeRow - PixelsY(settings.JudgmentLineThickness)) / dpi.DpiScaleY, phase);
            }

            DrawLaneLine(JudgmentColor, frame.Projection.Judge, settings.JudgmentLineThickness);
            foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
            {
                PlaybackChartViewerLane lane = lanes[effect.Lane];
                (int laneLeft, int laneRight) = Columns(left + lane.X * xScale, lane.Width * xScale);
                skin.DrawBeam(effect, lane, settings, layout.IsPopn,
                    laneLeft / dpi.DpiScaleX, (laneRight - laneLeft) / dpi.DpiScaleX, judge);
            }

            spriteCount = 0;
            int unit = PixelsY(settings.NoteThickness);
            DrawBodies(frame.Bodies, false, held: false);
            DrawBodies(frame.HeldLongs, false, held: true);
            DrawBodies(frame.Bodies, true, held: false);
            DrawBodies(frame.HeldLongs, true, held: true);
            DrawHeads(false);
            DrawHeads(true);

            foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
            {
                if (mark.Kind == PlaybackChartViewerMarkKind.Invisible)
                {
                    DrawOutline(mark);
                }
            }

            SubmitNotes();

            if (settings.ShowHitExplosion && frame.Effects.Count > 0)
            {
                foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
                {
                    PlaybackChartViewerLane lane = lanes[effect.Lane];
                    double center = left + (lane.X + lane.Width / 2) * xScale;
                    skin.DrawBomb(effect, settings, center, judge);
                }
            }

            skin.DrawJudgments(frame, layout, left, xScale, judge);
            DrawAnnotationLabels(left - markerWidth, right + markerWidth, size.Width, height);

            void DrawBodies(List<PlaybackChartViewerBody> bodies, bool overlay, bool held)
            {
                foreach (PlaybackChartViewerBody body in bodies)
                {
                    PlaybackChartViewerLane lane = lanes[body.Lane];
                    if (lane.IsOverlay == overlay)
                    {
                        double noteWidth = lane.NoteWidth(settings) * xScale;
                        (int noteLeft, int noteRight) = Columns(left + lane.NoteX(settings) * xScale, noteWidth);
                        int bottom = frame.Projection.Row(body.Bottom);
                        AddSolid(held ? lane.HeldColor : lane.BodyColor, noteLeft, noteRight,
                            Math.Min(frame.Projection.Row(body.Top), bottom - 1), bottom);
                        if (held)
                        {
                            double edge = Math.Min(1, noteWidth / 6);
                            int edgeX = PixelsX(edge);
                            int edgeY = PixelsY(edge);
                            AddSolid(lane.HeldColor, noteLeft - edgeX, noteRight + edgeX, bottom - unit - edgeY, bottom);
                        }
                    }
                }
            }

            void DrawHeads(bool overlay)
            {
                foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
                {
                    if (mark.Kind >= PlaybackChartViewerMarkKind.Invisible)
                    {
                        continue;
                    }

                    PlaybackChartViewerLane lane = lanes[mark.Lane];
                    if (lane.IsOverlay == overlay)
                    {
                        NoteTiles tiles = noteTiles[mark.Lane];
                        bool mine = mark.Kind == PlaybackChartViewerMarkKind.Mine;
                        SpriteRegion sprite = mine ? tiles.Mine : tiles.Head;
                        // PMSの頭は基準位置の上へ厚さの2倍、下へ1倍を描きます。
                        int top = frame.Projection.Row(mark.Y) - unit * (tiles.IsPms && !mine ? 2 : 1);
                        int tint = mine ? Mine : tiles.NeedsTint ? lane.Color : White;
                        AddTile(sprite, tint, NoteLeft(lane), top);
                    }
                }
            }

            void DrawOutline(PlaybackChartViewerMarkAt mark)
            {
                PlaybackChartViewerLane lane = lanes[mark.Lane];
                AddTile(noteTiles[mark.Lane].Outline, Invisible, NoteLeft(lane), frame.Projection.Row(mark.Y) - unit);
            }

            int NoteLeft(PlaybackChartViewerLane lane)
                => Columns(left + lane.NoteX(settings) * xScale, lane.NoteWidth(settings) * xScale).Left;
        }
        finally
        {
            target.PopAxisAlignedClip();
            target.Transform = transform;
        }

        void DrawLaneLine(int color, double y, double thickness)
        {
            if (layout.HasSeparatedFields)
            {
                foreach (PlaybackChartViewerLaneSpan field in layout.PlayFields)
                {
                    Line(color, left + field.X * xScale, field.Width * xScale, y, thickness);
                }
            }
            else
            {
                Line(color, left, width, y, thickness);
            }
        }
    }

    private void PrepareLanes(PlaybackChartViewerLanes nextLayout)
    {
        var colors = new HashSet<int>
        {
            Black, White, BpmColor, ScrollColor, StopColor, JudgmentColor, BeatGridColor, SubdivisionGridColor,
        };
        foreach (PlaybackChartViewerLaneBand band in nextLayout.Bands)
        {
            colors.Add(band.Color);
        }

        foreach (int color in colors)
        {
            if (!solidBrushes.ContainsKey(color))
            {
                solidBrushes.Add(color, target.CreateSolidColorBrush(Rgb(color), null));
            }
        }

        // 強度の変更で過去の背景色を持ち続けません。
        foreach (int color in new List<int>(solidBrushes.Keys))
        {
            if (!colors.Contains(color) && solidBrushes.Remove(color, out ID2D1SolidColorBrush? brush))
            {
                brush.Dispose();
            }
        }

        Array.Clear(lanes);
        foreach (PlaybackChartViewerLane lane in nextLayout.Lanes)
        {
            lanes[lane.Input] = lane;
        }
    }

    /// <summary>譜面幅に収めたレーン全体の左端・幅と、自然幅からの横倍率を返します。</summary>
    private static (double Left, double Width, double XScale) Fit(PlaybackChartViewerLanes lanes, double chartWidth)
    {
        double width = Math.Min(lanes.Width, AvailableLaneWidth(chartWidth));
        return ((chartWidth - width) / 2, width, width / lanes.Width);
    }

    private static double AvailableLaneWidth(double chartWidth)
        => chartWidth - 2 * Math.Min(chartWidth * 0.18, LabelSpace);

    /// <summary>
    /// 0より大きい厚さ・幅を、倍率を掛けて四捨五入した物理画素数にします。最小は1画素、0以下は描かない0画素です。
    /// </summary>
    /// <remarks>位置によって厚さが変わらないよう、両端を個別に丸めずに画素数を先に確定します。</remarks>
    private static int PhysicalLength(double length, double scale)
        => length > 0 ? Math.Max(1, (int)Math.Round(length * scale, MidpointRounding.AwayFromZero)) : 0;

    /// <summary>物理画素の座標に最も近い画素の境界です。中点は正の向きへ丸め、平行移動で丸め方を変えません。</summary>
    private static double NearestEdge(double pixel) => Math.Floor(pixel + 0.5);

    private int PixelsX(double length) => PhysicalLength(length, dpi.DpiScaleX);

    private int PixelsY(double length) => PhysicalLength(length, dpi.DpiScaleY);

    /// <summary>DIPの下端を、頭をまとめる行と同じ規則で物理画素行の境界へ揃えます。</summary>
    private int PhysicalRow(double y) => frame.Projection.Row(y);

    /// <summary>横の範囲の左右端を個別に最も近い画素の境界へ揃えます。正の幅は最小1画素にします。</summary>
    private (int Left, int Right) Columns(double x, double width)
    {
        int left = (int)NearestEdge(x * dpi.DpiScaleX);
        int right = (int)NearestEdge((x + width) * dpi.DpiScaleX);
        return (left, width > 0 ? Math.Max(right, left + 1) : left);
    }

    /// <summary>基準位置を下端として、揃えた行から上へ整数画素の厚さで横線を描きます。</summary>
    private void Line(int color, double x, double width, double y, double thickness)
    {
        int bottom = PhysicalRow(y);
        FillColumns(color, Columns(x, width), bottom - PixelsY(thickness), bottom);
    }

    private void FillColumns(int color, (int Left, int Right) columns, int top, int bottom)
    {
        if (columns.Right > columns.Left && bottom > top)
        {
            target.FillRectangle(new RawRectF((float)(columns.Left / dpi.DpiScaleX), (float)(top / dpi.DpiScaleY),
                (float)(columns.Right / dpi.DpiScaleX), (float)(bottom / dpi.DpiScaleY)), solidBrushes[color]);
        }
    }

    private void Fill(int color, double x, double y, double width, double height)
    {
        if (width > 0 && height > 0)
        {
            target.FillRectangle(Rectangle(x, y, width, height), solidBrushes[color]);
        }
    }

    private static RawRectF Rectangle(double x, double y, double width, double height)
        => new((float)x, (float)y, (float)(x + width), (float)(y + height));

    private static Vortice.Mathematics.Color4 Rgb(int color)
        => new((byte)(color >> 16) / 255f, (byte)(color >> 8) / 255f, (byte)color / 255f, 1);

    /// <summary>譜面が描画先に作成したCOM資源を解放します。描画先は呼出元が所有します。</summary>
    public void Dispose()
    {
        skin.Dispose();
        foreach (ID2D1SolidColorBrush brush in solidBrushes.Values) { brush.Dispose(); }
        noteBatch?.Dispose();
        noteAtlas.Dispose();
        DisposeAnnotations();
    }
}
