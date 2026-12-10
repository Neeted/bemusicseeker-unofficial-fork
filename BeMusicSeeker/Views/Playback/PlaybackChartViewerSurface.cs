#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;
using Ribbit.BMS;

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
    private readonly Brush[] noteBrushes = new Brush[53];
    private readonly Dictionary<int, Brush> brushes = [];
    private readonly Dictionary<int, Brush> pmsNoteBrushes = [];
    private readonly Dictionary<PlaybackChartViewerKey, LabelLine> leftLabels = [];
    private readonly List<LabelLine> labelLines = [];
    private readonly Dictionary<(PlaybackChartViewerMarkKind Kind, double Value), DrawnLabel> annotationText = [];
    private PlaybackChartViewerPlacement? placement;
    private PlaybackChartViewerLanes? layout;
    private DrawingGroup? background;
    private RectangleGeometry frameClip = new();
    private Size backgroundSize;
    private double textPixelsPerDip;
    private PlaybackChartViewerData? data;
    private PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default;
    private PlaybackClockFrame playback = new(TimeSpan.Zero);

    private bool renderFailed;

    /// <summary>表示中の索引の描画に失敗したとき、所有するパネルへ一度だけ通知します。</summary>
    internal event Action<Exception>? RenderFailed;

    /// <summary>パネルから受け取った現在曲の完成済み索引です。</summary>
    internal PlaybackChartViewerData? Data => data;

    /// <summary>現在描画に適用している表示設定です。</summary>
    internal PlaybackChartViewerSettings Settings => settings;

    /// <summary>現在曲の完成済み索引と採用した鍵配置を、表示設定と一緒に受け取ります。</summary>
    internal void SetPresentation(PlaybackChartViewerData? value, PlaybackChartViewerSettings nextSettings,
        PlaybackChartViewerPlacement? nextPlacement)
    {
        if (ReferenceEquals(value, data) && nextSettings == settings && ReferenceEquals(nextPlacement, placement))
        {
            return;
        }

        double previousWidth = NaturalLaneWidth;
        if (!ReferenceEquals(value, data)) { renderFailed = false; }
        data = value;
        settings = nextSettings;
        placement = nextPlacement;
        UpdateLanes();
        InvalidateChartMeasure(previousWidth);
        InvalidateVisual();
    }

    /// <summary>単独の描画用に、等速で表示する曲内時刻を設定します。</summary>
    public void SetPosition(TimeSpan value) => SetPlaybackFrame(new PlaybackClockFrame(value));

    /// <summary>投影と演出に使う時計を更新します。同じ曲内位置にいる一時停止中でも倍率の変更を反映します。</summary>
    internal void SetPlaybackFrame(PlaybackClockFrame value)
    {
        if (value != playback)
        {
            playback = value;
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
        data.Collect(playback, height, dpi.DpiScaleY, settings, frame, layout);

        if (background is null || backgroundSize != RenderSize)
        {
            backgroundSize = RenderSize;
            frameClip = new RectangleGeometry(new Rect(RenderSize));
            frameClip.Freeze();
            background = new DrawingGroup();
            using (DrawingContext staticDrawing = background.Open())
            {
                Fill(staticDrawing, 0, 0, 0, ActualWidth, height);
                // 強度の異なる色は現在の背景にだけ保持します。
                var bandBrushes = new Dictionary<int, Brush>();
                foreach (PlaybackChartViewerLaneBand band in layout.Bands)
                {
                    if (!bandBrushes.TryGetValue(band.Color, out Brush? brush))
                    {
                        brush = CreateSolidBrush(band.Color);
                        bandBrushes.Add(band.Color, brush);
                    }
                    staticDrawing.DrawRectangle(brush, null, new Rect(left + band.X * xScale, 0, band.Width * xScale, height));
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
        foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
        {
            PlaybackChartViewerLane lane = lanes[effect.Lane];
            PlaybackChartViewerSkin.DrawBeam(dc, effect, lane, settings, layout.IsPopn,
                left + lane.X * xScale, lane.Width * xScale, judge);
        }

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

        if (settings.ShowHitExplosion && frame.Effects.Count > 0)
        {
            foreach (PlaybackChartViewerEffectAt effect in frame.Effects)
            {
                PlaybackChartViewerLane lane = lanes[effect.Lane];
                double center = left + (lane.X + lane.Width / 2) * xScale;
                PlaybackChartViewerSkin.DrawBomb(dc, effect, settings, center, judge);
            }
        }

        skin.DrawJudgments(dc, frame, layout, new Rect(left, 0, width, height), xScale,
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
            bool pmsBands = settings.ShowsPmsNoteBands(layout.IsPopn);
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
                    double width = lane.NoteWidth(settings) * xScale;
                    double thickness = settings.NoteThickness;
                    if (mark.Kind == PlaybackChartViewerMarkKind.Mine)
                    {
                        Fill(dc, Mine, x, mark.Y - thickness, width, thickness);
                    }
                    else if (pmsBands)
                    {
                        // 横縮小後の幅で、画面上の角丸半径を決めます。
                        double radius = Math.Min(6, Math.Min(width / 2, 1.5 * thickness));
                        dc.DrawRoundedRectangle(noteBrushes[mark.Lane], null,
                            new Rect(x, mark.Y - 2 * thickness, width, 3 * thickness), radius, radius);
                    }
                    else
                    {
                        dc.DrawRectangle(noteBrushes[mark.Lane], null, new Rect(x, mark.Y - thickness, width, thickness));
                    }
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
        layout = data is { IsSupported: true } && placement is not null
            ? new PlaybackChartViewerLanes(placement, settings)
            : null;
        background = null;
        Array.Clear(lanes);
        if (layout != null)
        {
            PlaybackChartViewerNoteSkin? style = settings.GetBeatNoteSkin(layout.IsPopn);
            bool pmsBands = settings.ShowsPmsNoteBands(layout.IsPopn);
            foreach (PlaybackChartViewerLane lane in layout.Lanes)
            {
                lanes[lane.Input] = lane;
                noteBrushes[lane.Input] = pmsBands ? GetPmsNoteBrush(lane.Color)
                    : style is null or PlaybackChartViewerNoteSkin.Simple ? GetBrush(lane.Color)
                    : PlaybackChartViewerNoteBrushes.GetBeat(style.Value, lane.Color);
            }
        }
    }

    private Brush GetPmsNoteBrush(int color)
    {
        // PMS専用配色の固定五色だけを保持し、描画中はレーンのブラシを直接使います。
        if (!pmsNoteBrushes.TryGetValue(color, out Brush? brush))
        {
            brush = PlaybackChartViewerNoteBrushes.CreatePms(color);
            pmsNoteBrushes.Add(color, brush);
        }

        return brush;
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
            result = CreateSolidBrush(color);
            brushes.Add(color, result);
        }

        return result;
    }

    private static Brush CreateSolidBrush(int color)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        brush.Freeze();
        return brush;
    }

    private readonly record struct DrawnLabel(DrawingGroup Drawing, double Width, double Height);

    private readonly record struct LabelLine(double Y, int? Measure, double? Scroll, double? BpmOrStop);
}
