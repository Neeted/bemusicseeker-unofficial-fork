#nullable enable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>演奏表示のボム、キービーム、判定とグローを描く図形と配色です。</summary>
internal sealed class PlaybackChartViewerSkin
{
    private static readonly Typeface JudgmentTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Black, FontStretches.Normal);
    private static readonly DrawingGroup Bomb = CreateBomb();
    private static readonly Brush WhiteKeyBeam = Beam(0x4f, 0x9f, 0xff);
    private static readonly Brush BlackKeyBeam = Beam(0x9f, 0xfe, 0xff);
    private static readonly Brush ScratchBeam = Beam(0xae, 0xff, 0xff);
    private static readonly Brush PopnBeam = Beam(0xff, 0x50, 0xe9);
    private static readonly Brush Glow = Beam(0x00, 0xe1, 0xd8);
    private static readonly Brush JudgmentBluePink = Gradient(Color.FromRgb(0x59, 0xc9, 0xff), Color.FromRgb(0xff, 0x82, 0xd8));
    private static readonly Brush JudgmentRedGreen = Gradient(Color.FromRgb(0xff, 0x64, 0x70), Color.FromRgb(0xcc, 0xff, 0xad));

    private readonly Geometry?[] digits = new Geometry?[10];
    private (string Text, double Dpi, Geometry Outline)? label;

    /// <summary>判定線上端から上へグローを描き、拍の進行に合わせて明るさを落とします。</summary>
    internal static void DrawGlow(DrawingContext dc, PlaybackChartViewerLanes layout, double left, double xScale,
        double judgmentTop, double phase)
    {
        const double height = 20;
        dc.PushOpacity(1 - 0.77 * Math.Min(1, phase / 0.7));
        foreach (PlaybackChartViewerLaneSpan field in layout.PlayFields)
        {
            dc.DrawRectangle(Glow, null, new Rect(left + field.X * xScale, judgmentTop - height, field.Width * xScale, height));
        }

        dc.Pop();
    }

    /// <summary>レーンの内容幅に判定線まで伸びるキービームを描きます。</summary>
    internal static void DrawBeam(DrawingContext dc, PlaybackChartViewerEffectAt effect, PlaybackChartViewerLane lane,
        PlaybackChartViewerSettings settings, bool popn, double x, double width, double judge)
    {
        if (!double.IsFinite(effect.PressAge))
        {
            return;
        }

        Brush brush = popn ? PopnBeam : lane.Color switch
        {
            0xbebebe => WhiteKeyBeam,
            0x5074fe => BlackKeyBeam,
            _ => ScratchBeam,
        };

        if (!effect.IsHeld)
        {
            dc.PushOpacity(1 - effect.PressAge / PlaybackChartViewerEffectAt.TransientPressSeconds);
        }

        dc.DrawRectangle(brush, null, new Rect(x, judge - settings.KeyBeamLength, width, settings.KeyBeamLength));
        if (!effect.IsHeld)
        {
            dc.Pop();
        }
    }

    /// <summary>曲内時刻に合わせて同心円を広げ、照明を減衰させます。</summary>
    internal static void DrawBomb(DrawingContext dc, double age, double maxDiameter, double center, double judge)
    {
        if (age >= PlaybackChartViewerEffectAt.BombSeconds)
        {
            return;
        }

        double progress = age / PlaybackChartViewerEffectAt.BombSeconds;
        double diameter = maxDiameter * (1 - 0.42 * (1 - progress) * (1 - progress));
        dc.PushOpacity(1 - progress * progress);
        dc.PushTransform(new MatrixTransform(diameter, 0, 0, diameter, center, judge));
        dc.DrawDrawing(Bomb);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>群中央に基準寸法で判定を描き、拡縮や上下補正を適用して譜面の外周に収めます。</summary>
    internal void DrawJudgments(DrawingContext dc, PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout,
        Rect laneBounds, double xScale, string text, double pixelsPerDip)
    {
        if (frame.Judgments.Count == 0 || string.IsNullOrEmpty(text))
        {
            return;
        }

        if (label is not { } cached || text != cached.Text || pixelsPerDip != cached.Dpi)
        {
            if (label is { } previous && previous.Dpi != pixelsPerDip)
            {
                Array.Clear(digits);
            }

            cached = (text, pixelsPerDip, Outline(text, pixelsPerDip));
            label = cached;
        }

        bool popn = layout.IsPopn;
        double labelWidth = popn ? 98 : 77;
        double letterHeight = popn ? 19 : 35;
        double digitWidth = popn ? 16 : 17;
        double offset = popn ? 74 : 86;
        double baseTop = frame.Projection.Judge - offset - frame.Settings.JudgmentOffsetY;
        const double gap = 3;
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            int digitCount = 0;
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out digitCount, provider: CultureInfo.InvariantCulture);
            }

            double digitsWidth = digitWidth * digitCount;
            double width = popn ? Math.Max(labelWidth, digitsWidth) : labelWidth + (digitCount > 0 ? gap + digitsWidth : 0);
            double height = popn && digitCount > 0 ? 20 + letterHeight : letterHeight;
            double centerX = laneBounds.Left + layout.JudgmentGroups[judgment.Group].Center * xScale;
            double centeredWidth = 2 * Math.Min(centerX - laneBounds.Left, laneBounds.Right - centerX);
            double scale = Math.Min(frame.Settings.JudgmentScalePercent / 100,
                Math.Min(centeredWidth / width, laneBounds.Height / height));
            double centerY = baseTop + height / 2;
            double top = Math.Clamp(centerY - height * scale / 2,
                laneBounds.Top, Math.Max(laneBounds.Top, laneBounds.Bottom - height * scale));
            double left = centerX - width * scale / 2;
            Brush brush = ((int)(judgment.Age / 0.0625) & 1) == 0 ? JudgmentBluePink : JudgmentRedGreen;

            DrawGlyph(dc, cached.Outline, brush, left + (popn ? (width - labelWidth) * scale / 2 : 0),
                top, labelWidth * scale, letterHeight * scale);
            double digitLeft = left + (popn ? (width - digitsWidth) / 2 : labelWidth + gap) * scale;
            double digitTop = top + (popn ? 20 * scale : 0);
            foreach (char ch in number[..digitCount])
            {
                int digit = ch - '0';
                Geometry outline = digits[digit] ??= Outline(ch.ToString(), pixelsPerDip);
                DrawGlyph(dc, outline, brush, digitLeft, digitTop, digitWidth * scale, letterHeight * scale);
                digitLeft += digitWidth * scale;
            }
        }
    }

    private static Brush Beam(byte r, byte g, byte b) => Gradient(Color.FromArgb(0, r, g, b), Color.FromRgb(r, g, b));

    private static Brush Gradient(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static DrawingGroup CreateBomb()
    {
        var blue = Color.FromRgb(0x64, 0xde, 0xff);
        var light = new SolidColorBrush(blue);
        var ring = new Pen(light, 0.028);
        var rays = new Pen(light, 0.013);
        var haze = new RadialGradientBrush(Color.FromArgb(176, blue.R, blue.G, blue.B), Color.FromArgb(0, blue.R, blue.G, blue.B));
        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            dc.DrawEllipse(haze, null, new Point(), 0.5, 0.5);
            dc.DrawEllipse(null, ring, new Point(), 0.31, 0.31);
            dc.DrawEllipse(null, rays, new Point(), 0.43, 0.43);
            for (int i = 0; i < 12; i++)
            {
                double angle = i * Math.Tau / 12;
                double cos = Math.Cos(angle);
                double sin = Math.Sin(angle);
                double end = i % 2 == 0 ? 0.485 : 0.39;
                dc.DrawLine(rays, new Point(0.18 * cos, 0.18 * sin), new Point(end * cos, end * sin));
            }

            dc.DrawEllipse(light, null, new Point(), 0.14, 0.14);
            dc.DrawEllipse(Brushes.White, null, new Point(), 0.092, 0.092);
        }

        drawing.Freeze();
        return drawing;
    }

    private static Geometry Outline(string text, double pixelsPerDip)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            JudgmentTypeface, 40, Brushes.White, pixelsPerDip);
        Geometry outline = formatted.BuildGeometry(new Point());
        outline.Freeze();
        return outline;
    }

    private static void DrawGlyph(DrawingContext dc, Geometry outline, Brush brush, double left, double top, double width, double height)
    {
        Rect bounds = outline.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        double xScale = width / bounds.Width;
        double yScale = height / bounds.Height;
        dc.PushTransform(new MatrixTransform(xScale, 0, 0, yScale, left - bounds.X * xScale, top - bounds.Y * yScale));
        dc.DrawGeometry(brush, null, outline);
        dc.Pop();
    }
}
