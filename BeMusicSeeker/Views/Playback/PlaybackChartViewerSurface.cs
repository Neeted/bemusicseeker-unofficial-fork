#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>可視ノーツと注記を一枚の描画面に描く譜面ビューアーです。</summary>
public sealed class PlaybackChartViewerSurface : FrameworkElement
{
    private const int White = 0xffffff;
    private const int Mine = 0x880000;
    private const int Invisible = 0xffff00;
    private const int BpmColor = 0x00ff00;
    private const int ScrollColor = 0xffff00;
    private const int StopColor = 0xff00ff;
    private const double LabelGap = 12;
    private const double LabelSpace = 84;
    private static readonly Typeface LabelTypeface = new("Consolas");

    private readonly PlaybackChartViewerFrame frame = new();
    private readonly PlaybackChartViewerLane[] lanes = new PlaybackChartViewerLane[53];
    private readonly Dictionary<int, Brush> brushes = [];
    private readonly Dictionary<PlaybackChartViewerKey, LabelLine> leftLabels = [];
    private readonly List<LabelLine> labelLines = [];
    private PlaybackChartViewerLanes? layout;
    private PlaybackChartViewerData? data;
    private PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default;
    private TimeSpan position;

    private bool renderFailed;

    /// <summary>表示中の索引の描画に失敗したとき、所有するパネルへ一度だけ通知します。</summary>
    internal event Action<Exception>? RenderFailed;

    /// <summary>パネルが現在曲に対応する完成済みの索引を渡します。</summary>
    internal PlaybackChartViewerData? Data
    {
        get => data;
        set
        {
            if (!ReferenceEquals(value, data))
            {
                data = value;
                renderFailed = false;
                UpdateLanes();
                InvalidateMeasure();
                InvalidateVisual();
            }
        }
    }

    /// <summary>確定した表示設定を現在の時刻へ即時適用します。</summary>
    internal PlaybackChartViewerSettings Settings
    {
        get => settings;
        set
        {
            if (value != settings)
            {
                settings = value;
                UpdateLanes();
                InvalidateMeasure();
                InvalidateVisual();
            }
        }
    }

    /// <summary>最新の音声時刻を設定します。描画までに届いた更新は最後の時刻にまとまります。</summary>
    public void SetPosition(TimeSpan value)
    {
        if (value != position)
        {
            position = value;
            InvalidateVisual();
        }
    }

    /// <summary>レーンと両側の注記欄を含む幅を要求します。準備中と非対応譜面には7鍵幅を使います。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        double laneWidth = layout?.Width ?? (7 * settings.KeyWidth + settings.ScratchWidth + 9 * settings.LaneLineThickness);
        return new Size(Math.Min(laneWidth + 2 * LabelSpace, availableSize.Width), Math.Min(settings.ViewHeight, availableSize.Height));
    }

    /// <summary>異なるDPIのディスプレイへ移動したら、画素行を取り直します。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    /// <summary>判定線とイベントの印の上にノーツを描き、不可視枠を重ねます。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (renderFailed) { return; }
        try { DrawFrame(dc); }
        catch (Exception failure)
        {
            renderFailed = true;
            RenderFailed?.Invoke(failure);
        }
    }

    private void DrawFrame(DrawingContext dc)
    {
        if (data is not { IsSupported: true } || layout is null || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        double padding = Math.Min(ActualWidth * 0.18, LabelSpace);
        double width = Math.Min(layout.Width, ActualWidth - 2 * padding);
        double xScale = width / layout.Width;
        double left = (ActualWidth - width) / 2;
        double right = left + width;
        double height = ActualHeight;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        data.Collect(position, height, dpi.DpiScaleY, settings, frame);

        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        Fill(dc, 0, 0, 0, ActualWidth, height);
        foreach (PlaybackChartViewerLaneBand band in layout.Bands)
        {
            Fill(dc, band.Color, left + band.X * xScale, 0, band.Width * xScale, height);
        }

        foreach (PlaybackChartViewerGridLine line in frame.Grid)
        {
            Line(dc, line.IsBeat ? 0x808080 : 0x404040, left, width, line.Y, settings.MeasureLineThickness);
        }

        double markerWidth = 8 * xScale;
        foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
        {
            switch (mark.Kind)
            {
                case PlaybackChartViewerMarkKind.Measure:
                    Line(dc, White, left, width, mark.Y, settings.MeasureLineThickness);
                    break;
                case PlaybackChartViewerMarkKind.Bpm:
                    Line(dc, BpmColor, right - markerWidth, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
                case PlaybackChartViewerMarkKind.Scroll:
                    Line(dc, ScrollColor, left, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
                case PlaybackChartViewerMarkKind.Stop:
                    Line(dc, StopColor, left, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
            }
        }

        Line(dc, 0xff0000, left, width, frame.Projection.Judge, settings.JudgmentLineThickness);
        DrawBodies(false);
        DrawBodies(true);
        DrawHeads(false);
        DrawHeads(true);

        foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
        {
            if (mark.Kind == PlaybackChartViewerMarkKind.Invisible)
            {
                DrawOutline(mark);
            }
        }

        DrawAnnotationLabels(dc, left, right, height, dpi.PixelsPerDip);
        dc.Pop();

        void DrawBodies(bool overlay)
        {
            foreach (PlaybackChartViewerBody body in frame.Bodies)
            {
                PlaybackChartViewerLane lane = lanes[body.Lane];
                if (lane.IsOverlay == overlay)
                {
                    Fill(dc, lane.BodyColor, left + lane.NoteX(settings) * xScale, body.Top,
                        lane.NoteWidth(settings) * xScale, body.Bottom - body.Top);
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
                    Fill(dc, mark.Kind == PlaybackChartViewerMarkKind.Mine ? Mine : lane.Color,
                        left + lane.NoteX(settings) * xScale, mark.Y - settings.NoteThickness,
                        lane.NoteWidth(settings) * xScale, settings.NoteThickness);
                }
            }
        }

        void DrawOutline(PlaybackChartViewerMarkAt mark)
        {
            PlaybackChartViewerLane lane = lanes[mark.Lane];
            double x = left + lane.NoteX(settings) * xScale;
            double w = lane.NoteWidth(settings) * xScale;
            double h = settings.NoteThickness;
            double y = mark.Y - h;
            double dx = Math.Min(xScale, w / 3);
            double dy = Math.Min(1, h / 3);
            Fill(dc, Invisible, x, y, w, dy);
            Fill(dc, Invisible, x, mark.Y - dy, w, dy);
            Fill(dc, Invisible, x, y + dy, dx, h - 2 * dy);
            Fill(dc, Invisible, x + w - dx, y + dy, dx, h - 2 * dy);
        }
    }

    private void UpdateLanes()
    {
        layout = data is { IsSupported: true } ? new PlaybackChartViewerLanes(data.LaneMode, settings) : null;
        Array.Clear(lanes);
        if (layout != null)
        {
            foreach (PlaybackChartViewerLane lane in layout.Lanes)
            {
                lanes[lane.Input] = lane;
            }
        }
    }

    private void DrawAnnotationLabels(DrawingContext dc, double left, double right, double height, double pixelsPerDip)
    {
        leftLabels.Clear();
        labelLines.Clear();
        foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
        {
            if (mark.Kind < PlaybackChartViewerMarkKind.Measure || mark.Y < 0 || mark.Y > height
                || (mark.Kind == PlaybackChartViewerMarkKind.Measure && !settings.ShowMeasureNumbers))
            {
                continue;
            }

            if (mark.Kind == PlaybackChartViewerMarkKind.Bpm)
            {
                labelLines.Add(new LabelLine(mark.Y, null, null, mark.Value));
            }
            else
            {
                leftLabels.TryGetValue(mark.Key, out LabelLine line);
                line = mark.Kind switch
                {
                    PlaybackChartViewerMarkKind.Measure => line with { Measure = (int)mark.Value },
                    PlaybackChartViewerMarkKind.Scroll => line with { Scroll = mark.Value },
                    _ => line with { BpmOrStop = mark.Value },
                };
                leftLabels[mark.Key] = line with { Y = mark.Y };
            }
        }

        DrawSide(true, right + 3);
        labelLines.Clear();
        labelLines.AddRange(leftLabels.Values);
        DrawSide(false, left - 3);

        void DrawSide(bool isRight, double edge)
        {
            if (height < LabelGap || edge <= 0 || edge >= ActualWidth)
            {
                return;
            }

            dc.PushClip(new RectangleGeometry(isRight
                ? new Rect(edge, 0, ActualWidth - edge, height)
                : new Rect(0, 0, edge, height)));
            labelLines.Sort(static (a, b) => a.Y.CompareTo(b.Y));
            double previous = double.NegativeInfinity;
            foreach (LabelLine line in labelLines)
            {
                double y = Math.Clamp(line.Y - LabelGap / 2, 0, height - LabelGap);
                if (y - previous < LabelGap)
                {
                    continue;
                }

                previous = y;
                if (isRight)
                {
                    dc.DrawText(Label(line.BpmOrStop.GetValueOrDefault().ToString("0.##", CultureInfo.InvariantCulture), BpmColor), new Point(edge, y));
                    continue;
                }

                double x = edge;
                if (line.BpmOrStop is double stop)
                {
                    DrawLeft(stop.ToString("0.###", CultureInfo.InvariantCulture) + "s", StopColor, ref x);
                }

                if (line.Scroll is double scroll)
                {
                    DrawLeft(scroll.ToString("0.###", CultureInfo.InvariantCulture), ScrollColor, ref x);
                }

                if (line.Measure is int measure)
                {
                    DrawLeft("#" + measure.ToString("D3", CultureInfo.InvariantCulture), White, ref x);
                }

                void DrawLeft(string text, int color, ref double rightEdge)
                {
                    FormattedText label = Label(text, color);
                    rightEdge -= label.Width;
                    dc.DrawText(label, new Point(rightEdge, y));
                    rightEdge -= 3;
                }
            }

            dc.Pop();
        }

        FormattedText Label(string value, int color) => new(value, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, LabelTypeface, 12, GetBrush(color), pixelsPerDip);
    }

    private void Line(DrawingContext dc, int color, double x, double width, double y, double thickness)
        => Fill(dc, color, x, y - thickness / 2, width, thickness);

    private void Fill(DrawingContext dc, int color, double x, double y, double width, double height)
    {
        if (width > 0 && height > 0)
        {
            dc.DrawRectangle(GetBrush(color), null, new Rect(x, y, width, height));
        }
    }

    private Brush GetBrush(int color)
    {
        if (!brushes.TryGetValue(color, out Brush? result))
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
            brush.Freeze();
            result = brush;
            brushes.Add(color, result);
        }

        return result;
    }

    private readonly record struct LabelLine(double Y, int? Measure, double? Scroll, double? BpmOrStop);
}
