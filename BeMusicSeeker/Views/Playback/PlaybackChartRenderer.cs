#nullable enable
using System;
using System.Collections.Generic;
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
            ClearAnnotations();
        }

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
                PrepareNoteAtlas(layout, settings, Math.Min(1, AvailableLaneWidth(chartSize.Width) / layout.Width), dpi);
            }

            skin.Prepare(settings, layout.IsPopn, greatLabel, coolLabel, dpi);
        }

        this.data = data;
        this.settings = settings;
        this.placement = placement;
        this.dpi = dpi;
    }

    /// <summary>譜面枠を黒で描き、現在位置のノーツ・注記・演出を枠内に描きます。原点は描画先の変換に含まれます。</summary>
    internal void Draw(PlaybackClockFrame clock, Size size)
    {
        if (data is null || layout is null || size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        double width = Math.Min(layout.Width, AvailableLaneWidth(size.Width));
        double xScale = width / layout.Width;
        double left = (size.Width - width) / 2;
        double right = left + width;
        double height = size.Height;
        double chartOriginY = target.Transform.M32;
        data.Collect(clock, height, dpi.DpiScaleY, settings, frame, layout);

        target.PushAxisAlignedClip(Rectangle(0, 0, size.Width, height), AntialiasMode.Aliased);
        try
        {
            Fill(Black, 0, 0, size.Width, height);
            foreach (PlaybackChartViewerLaneBand band in layout.Bands)
            {
                Fill(band.Color, left + band.X * xScale, 0, band.Width * xScale, height);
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

            double judge = frame.Projection.Judge;
            if (frame.GlowPhase is double phase)
            {
                skin.DrawGlow(layout, left, xScale, judge - settings.JudgmentLineThickness, phase);
            }

            DrawLaneLine(JudgmentColor, judge, settings.JudgmentLineThickness);
            foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
            {
                PlaybackChartViewerLane lane = lanes[effect.Lane];
                skin.DrawBeam(effect, lane, settings, layout.IsPopn,
                    left + lane.X * xScale, lane.Width * xScale, judge);
            }

            spriteCount = 0;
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

            skin.DrawJudgments(frame, layout, new Rect(left, 0, width, height), xScale);
            DrawAnnotationLabels(left - markerWidth, right + markerWidth, size.Width, height);
        }
        finally
        {
            target.PopAxisAlignedClip();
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

        void DrawBodies(List<PlaybackChartViewerBody> bodies, bool overlay, bool held)
        {
            foreach (PlaybackChartViewerBody body in bodies)
            {
                PlaybackChartViewerLane lane = lanes[body.Lane];
                if (lane.IsOverlay == overlay)
                {
                    double x = left + lane.NoteX(settings) * xScale;
                    double width = lane.NoteWidth(settings) * xScale;
                    AddSolid(held ? lane.HeldColor : lane.BodyColor, x, width, body.Top, body.Bottom, chartOriginY);
                    if (held)
                    {
                        double edge = Math.Min(1, width / 6);
                        AddSolid(lane.HeldColor, x - edge, width + 2 * edge, body.Bottom - settings.NoteThickness - edge,
                            body.Bottom, chartOriginY);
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
                    double x = left + lane.NoteX(settings) * xScale;
                    NoteTiles tiles = noteTiles[mark.Lane];
                    bool mine = mark.Kind == PlaybackChartViewerMarkKind.Mine;
                    SpriteRegion sprite = mine ? tiles.Mine : tiles.Head;
                    double top = mark.Y - settings.NoteThickness * (tiles.IsPms && !mine ? 2 : 1);
                    int tint = mine ? Mine : tiles.NeedsTint ? lane.Color : White;
                    AddTile(sprite, tint, x, top);
                }
            }
        }

        void DrawOutline(PlaybackChartViewerMarkAt mark)
        {
            PlaybackChartViewerLane lane = lanes[mark.Lane];
            double x = left + lane.NoteX(settings) * xScale;
            AddTile(noteTiles[mark.Lane].Outline, Invisible, x, mark.Y - settings.NoteThickness);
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

    private static double AvailableLaneWidth(double chartWidth)
        => chartWidth - 2 * Math.Min(chartWidth * 0.18, LabelSpace);

    private void Line(int color, double x, double width, double y, double thickness)
        => Fill(color, x, y - thickness, width, thickness);

    private void Fill(int color, double x, double y, double width, double height)
    {
        if (width > 0 && height > 0)
        {
            target.FillRectangle(Rectangle(x, y, width, height), solidBrushes[color]);
        }
    }

    private static RawRectF Rectangle(double x, double y, double width, double height)
        => new((float)x, (float)y, (float)(x + width), (float)(y + height));

    private static Vortice.Mathematics.Color4 Rgb(int color, float opacity = 1)
        => new((byte)(color >> 16) / 255f, (byte)(color >> 8) / 255f, (byte)color / 255f, opacity);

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
