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

    /// <summary>beatとkeyboardに表示する判定文字です。</summary>
    public static readonly DependencyProperty GreatLabelProperty = DependencyProperty.Register(
        nameof(GreatLabel), typeof(string), typeof(PlaybackChartViewerSurface),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>PMSに表示する判定文字です。</summary>
    public static readonly DependencyProperty CoolLabelProperty = DependencyProperty.Register(
        nameof(CoolLabel), typeof(string), typeof(PlaybackChartViewerSurface),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>beatとkeyboardに表示する、リソースから取得した判定文字です。</summary>
    public string GreatLabel
    {
        get => (string)GetValue(GreatLabelProperty);
        set => SetValue(GreatLabelProperty, value);
    }

    /// <summary>PMSに表示する、リソースから取得した判定文字です。</summary>
    public string CoolLabel
    {
        get => (string)GetValue(CoolLabelProperty);
        set => SetValue(CoolLabelProperty, value);
    }

    private readonly PlaybackChartViewerFrame frame = new();
    private readonly PlaybackChartViewerSkin skin = new();
    private readonly PlaybackChartViewerLane[] lanes = new PlaybackChartViewerLane[53];
    private readonly Dictionary<int, Brush> brushes = [];
    private readonly Dictionary<PlaybackChartViewerKey, LabelLine> leftLabels = [];
    private readonly List<LabelLine> labelLines = [];
    private readonly Dictionary<(PlaybackChartViewerMarkKind Kind, double Value), DrawnLabel> annotationText = [];
    private PlaybackChartViewerPlacement? placement;
    private PlaybackChartViewerLanes? layout;
    private DrawingGroup? background;
    private RectangleGeometry frameClip = new();
    private RectangleGeometry laneClip = new();
    private Size backgroundSize;
    private double textPixelsPerDip;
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
                double previousWidth = NaturalLaneWidth;
                data = value;
                if (value is { IsSupported: true } && placement?.Mode != value.LaneMode)
                {
                    placement = new PlaybackChartViewerPlacement(value.LaneMode);
                }
                renderFailed = false;
                UpdateLanes();
                InvalidateChartMeasure(previousWidth);
                InvalidateVisual();
            }
        }
    }

    /// <summary>新しい再生で乱数を確定し直すため、直前の置換を破棄します。</summary>
    internal void ResetPlacement() => placement = null;

    /// <summary>確定した表示設定を現在の時刻へ即時適用します。</summary>
    internal PlaybackChartViewerSettings Settings
    {
        get => settings;
        set
        {
            if (value != settings)
            {
                double previousWidth = NaturalLaneWidth;
                settings = value;
                UpdateLanes();
                InvalidateChartMeasure(previousWidth);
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
        => new(Math.Min(NaturalLaneWidth + 2 * LabelSpace, availableSize.Width), Math.Min(settings.ViewHeight, availableSize.Height));

    private double NaturalLaneWidth
        => layout?.Width ?? (4 * settings.KeyWidth + 3 * settings.BlackKeyWidth + settings.ScratchWidth + 9 * settings.LaneLineThickness);

    private void InvalidateChartMeasure(double previousWidth)
    {
        InvalidateMeasure();
        // 幅を増やしても現在の枠の制約でDesiredSizeが変わらないことがあるため、譜面とBGAの配分も測り直します。
        if (NaturalLaneWidth != previousWidth && VisualTreeHelper.GetParent(this) is FrameworkElement frame
            && VisualTreeHelper.GetParent(frame) is PlaybackChartViewerLayout panel)
        {
            panel.InvalidateMeasure();
        }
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
        data.Collect(position, height, dpi.DpiScaleY, settings, frame, layout);

        if (background is null || backgroundSize != RenderSize)
        {
            backgroundSize = RenderSize;
            frameClip = new RectangleGeometry(new Rect(RenderSize));
            frameClip.Freeze();
            laneClip = new RectangleGeometry(new Rect(left, 0, width, height));
            laneClip.Freeze();
            background = new DrawingGroup();
            using (DrawingContext staticDrawing = background.Open())
            {
                Fill(staticDrawing, 0, 0, 0, ActualWidth, height);
                foreach (PlaybackChartViewerLaneBand band in layout.Bands)
                {
                    Fill(staticDrawing, band.Color, left + band.X * xScale, 0, band.Width * xScale, height);
                }
            }

            background.Freeze();
        }

        dc.PushClip(frameClip);
        dc.DrawDrawing(background);
        if (textPixelsPerDip != dpi.PixelsPerDip || annotationText.Count > 512)
        {
            annotationText.Clear();
            textPixelsPerDip = dpi.PixelsPerDip;
        }

        foreach (PlaybackChartViewerGridLine line in frame.Grid)
        {
            DrawLaneLine(line.IsBeat ? 0x808080 : 0x404040, line.Y, settings.MeasureLineThickness);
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
                    Line(dc, BpmColor, right, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
                case PlaybackChartViewerMarkKind.Scroll:
                    Line(dc, ScrollColor, left - markerWidth, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
                case PlaybackChartViewerMarkKind.Stop:
                    Line(dc, StopColor, left - markerWidth, markerWidth, mark.Y, settings.EventLineThickness);
                    break;
            }
        }

        double judge = frame.Projection.Judge;
        if (frame.GlowPhase is double phase)
        {
            PlaybackChartViewerSkin.DrawGlow(dc, layout, left, xScale, judge - settings.JudgmentLineThickness, phase);
        }

        DrawLaneLine(0xff0000, judge, settings.JudgmentLineThickness);
        DrawBodies(frame.Bodies, false, held: false);
        DrawBodies(frame.HeldLongs, false, held: true);
        DrawBodies(frame.Bodies, true, held: false);
        DrawBodies(frame.HeldLongs, true, held: true);
        foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
        {
            PlaybackChartViewerLane lane = lanes[effect.Lane];
            PlaybackChartViewerSkin.DrawBeam(dc, effect, lane, settings, layout.IsPopn,
                left + lane.X * xScale, lane.Width * xScale, judge);
        }

        DrawHeads(false);
        DrawHeads(true);

        foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
        {
            if (mark.Kind == PlaybackChartViewerMarkKind.Invisible)
            {
                DrawOutline(mark);
            }
        }

        if (settings.ShowHitExplosion && frame.Effects.Count > 0)
        {
            dc.PushClip(laneClip);
            foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
            {
                PlaybackChartViewerLane lane = lanes[effect.Lane];
                double center = left + (lane.X + lane.Width / 2) * xScale;
                PlaybackChartViewerSkin.DrawBomb(dc, effect.HitAge, settings.BombDiameter, center, judge);
            }

            dc.Pop();
        }

        skin.DrawJudgments(dc, frame, layout, laneClip.Rect, xScale,
            layout.IsPopn ? CoolLabel : GreatLabel, dpi.PixelsPerDip);
        DrawAnnotationLabels(dc, left - markerWidth, right + markerWidth, height);
        dc.Pop();

        void DrawLaneLine(int color, double y, double thickness)
        {
            if (layout.HasSeparatedFields)
            {
                foreach (PlaybackChartViewerLaneSpan field in layout.PlayFields)
                {
                    Line(dc, color, left + field.X * xScale, field.Width * xScale, y, thickness);
                }
            }
            else
            {
                Line(dc, color, left, width, y, thickness);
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
                    Fill(dc, held ? lane.HeldColor : lane.BodyColor, x, body.Top, width, body.Bottom - body.Top);
                    if (held)
                    {
                        double edge = Math.Min(1, width / 6);
                        Fill(dc, lane.HeldColor, x - edge, body.Bottom - settings.NoteThickness - edge, width + 2 * edge,
                            settings.NoteThickness + edge);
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
        // 表示面を隠している間も、確定した方式変更を現在の再生に適用します。
        if (data is { IsSupported: true })
        {
            layout = new PlaybackChartViewerLanes(data.LaneMode, settings, placement);
        }
        else
        {
            placement?.Apply(settings);
            layout = null;
        }
        background = null;
        Array.Clear(lanes);
        if (layout != null)
        {
            foreach (PlaybackChartViewerLane lane in layout.Lanes)
            {
                lanes[lane.Input] = lane;
            }
        }
    }

    private void DrawAnnotationLabels(DrawingContext dc, double left, double right, double height)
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
                    DrawLabel(dc, Annotation(PlaybackChartViewerMarkKind.Bpm, line.BpmOrStop.GetValueOrDefault(), BpmColor), edge, y);
                    continue;
                }

                double x = edge;
                if (line.BpmOrStop is double stop)
                {
                    DrawLeft(Annotation(PlaybackChartViewerMarkKind.Stop, stop, StopColor), ref x);
                }

                if (line.Scroll is double scroll)
                {
                    DrawLeft(Annotation(PlaybackChartViewerMarkKind.Scroll, scroll, ScrollColor), ref x);
                }

                if (line.Measure is int measure)
                {
                    DrawLeft(Annotation(PlaybackChartViewerMarkKind.Measure, measure, White), ref x);
                }

                void DrawLeft(DrawnLabel label, ref double rightEdge)
                {
                    rightEdge -= label.Width;
                    DrawLabel(dc, label, rightEdge, y);
                    rightEdge -= 3;
                }
            }

            dc.Pop();
        }

        DrawnLabel Annotation(PlaybackChartViewerMarkKind kind, double value, int color)
        {
            if (!annotationText.TryGetValue((kind, value), out DrawnLabel label))
            {
                string text = kind switch
                {
                    PlaybackChartViewerMarkKind.Measure => "#" + value.ToString("000", CultureInfo.InvariantCulture),
                    PlaybackChartViewerMarkKind.Bpm => value.ToString("0.##", CultureInfo.InvariantCulture),
                    PlaybackChartViewerMarkKind.Stop => value.ToString("0.###", CultureInfo.InvariantCulture) + "s",
                    _ => value.ToString("0.###", CultureInfo.InvariantCulture),
                };
                label = CreateLabel(text, color, 12);
                annotationText.Add((kind, value), label);
            }

            return label;
        }
    }

    private DrawnLabel CreateLabel(string value, int color, double fontSize)
    {
        var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            LabelTypeface, fontSize, GetBrush(color), textPixelsPerDip);
        var drawing = new DrawingGroup();
        using (DrawingContext label = drawing.Open())
        {
            label.DrawText(text, new Point());
        }

        drawing.Freeze();
        return new DrawnLabel(drawing, text.Width, text.Height);
    }

    private static void DrawLabel(DrawingContext dc, DrawnLabel label, double x, double y)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.DrawDrawing(label.Drawing);
        dc.Pop();
    }

    private void Line(DrawingContext dc, int color, double x, double width, double y, double thickness)
        => Fill(dc, color, x, y - thickness, width, thickness);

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

    private readonly record struct DrawnLabel(DrawingGroup Drawing, double Width, double Height);

    private readonly record struct LabelLine(double Y, int? Measure, double? Scroll, double? BpmOrStop);
}
