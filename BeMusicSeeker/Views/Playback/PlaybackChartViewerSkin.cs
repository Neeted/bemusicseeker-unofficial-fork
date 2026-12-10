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
    private static readonly Typeface PopnTypeface = new(
        JudgmentTypeface.FontFamily, FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
    private static readonly Lazy<DrawingGroup> Bomb = new(CreateBomb);
    private static readonly Brush WhiteKeyBeam = Beam(0x4f, 0x9f, 0xff);
    private static readonly Brush BlackKeyBeam = Beam(0x9f, 0xfe, 0xff);
    private static readonly Brush ScratchBeam = Beam(0xae, 0xff, 0xff);
    private static readonly Brush PopnBeam = Beam(0xff, 0x50, 0xe9);
    private static readonly Brush Glow = Beam(0x00, 0xe1, 0xd8);
    private static readonly Brush JudgmentBluePink = Gradient(Color.FromRgb(0x59, 0xc9, 0xff), Color.FromRgb(0xff, 0x82, 0xd8));
    private static readonly Brush JudgmentRedGreen = Gradient(Color.FromRgb(0xff, 0x64, 0x70), Color.FromRgb(0xcc, 0xff, 0xad));

    private static readonly Lazy<Brush[]> PopnLetters = new(() =>
    [
        Gradient(Color.FromRgb(0x24, 0xff, 0x2b), Colors.White),
        Gradient(Color.FromRgb(0xff, 0xec, 0x21), Colors.White),
        Gradient(Color.FromRgb(0xff, 0x32, 0x42), Colors.White),
        Gradient(Color.FromRgb(0x27, 0xd8, 0xff), Colors.White),
        Gradient(Color.FromRgb(0xba, 0x52, 0xff), Colors.White),
        Gradient(Color.FromRgb(0xa0, 0xa0, 0xa0), Colors.White),
    ]);

    private readonly Geometry?[] digits = new Geometry?[10];
    private readonly Geometry?[] popnDigits = new Geometry?[10];
    private (string Text, Geometry Outline)? label;
    private (string Text, DrawingGroup Outline)? popnLabel;
    private double glyphDpi;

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

    /// <summary>現在の配送点または保持中のLNに対応するボムを描きます。</summary>
    internal static void DrawBomb(DrawingContext dc, PlaybackChartViewerEffectAt effect, PlaybackChartViewerSettings settings,
        double center, double judge)
    {
        bool held = double.IsFinite(effect.HeldBombAge);
        if (!held && !double.IsFinite(effect.HitAge))
        {
            return;
        }

        double maxDiameter = settings.BombDiameter;
        // 素材の中心と判定線下端の差は両ボムとも8.5 pxです。直径の調整とは独立です。
        double centerY = judge - 8.5 * PlaybackChartViewerSprites.HowanPixel;
        if (held || settings.HitExplosionSkin == PlaybackChartViewerHitExplosionSkin.Ninth)
        {
            double size = held ? maxDiameter * (265d / 269) : maxDiameter;
            PlaybackChartViewerSprites.DrawBomb(dc, held ? effect.HeldBombAge : effect.HitAge, held,
                new Rect(center - size / 2, centerY - size / 2, size, size));
            return;
        }

        double progress = effect.HitAge / PlaybackChartViewerEffectAt.BombSeconds;
        double diameter = maxDiameter * (1 - 0.42 * (1 - progress) * (1 - progress));
        dc.PushOpacity(1 - progress * progress);
        dc.PushTransform(new MatrixTransform(diameter, 0, 0, diameter, center, centerY));
        dc.DrawDrawing(Bomb.Value);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>面・群の中央に判定を描きます。倍率と上下補正を適用し、横方向は譜面枠まで広がります。</summary>
    internal void DrawJudgments(DrawingContext dc, PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout,
        Rect laneBounds, double xScale, string text, double pixelsPerDip)
    {
        if (frame.Judgments.Count == 0)
        {
            return;
        }

        if (glyphDpi != pixelsPerDip)
        {
            glyphDpi = pixelsPerDip;
            Array.Clear(digits);
            Array.Clear(popnDigits);
            label = null;
            popnLabel = null;
        }

        if (layout.IsPopn)
        {
            DrawPopnJudgments(dc, frame, layout, laneBounds, xScale, text);
            return;
        }

        PlaybackChartViewerJudgmentSkin style = frame.Settings.JudgmentSkin;
        PlaybackChartViewerSprites.JudgmentFrames? sprites = PlaybackChartViewerSprites.Judgment(style);
        if (sprites is null && string.IsNullOrEmpty(text))
        {
            return;
        }

        double judge = frame.Projection.Judge - frame.Settings.JudgmentOffsetY;
        double scale = frame.Settings.JudgmentScalePercent / 100;
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            int digitCount = 0;
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out digitCount, provider: CultureInfo.InvariantCulture);
            }

            double center = laneBounds.Left + layout.JudgmentGroups[judgment.Group].Center * xScale;
            if (sprites != null)
            {
                bool animated = style is PlaybackChartViewerJudgmentSkin.Default or PlaybackChartViewerJudgmentSkin.Tricolor;
                sprites.Draw(dc, judgment.Age, animated, number[..digitCount], center, judge, laneBounds.Height, scale);
                continue;
            }

            if (label is not { } cached || text != cached.Text)
            {
                cached = (text, Outline(text, JudgmentTypeface));
                label = cached;
            }

            const double height = 35, labelWidth = 77, digitWidth = 17, gap = 3;
            double glyphScale = Math.Min(scale, laneBounds.Height / height);
            double width = labelWidth + (digitCount > 0 ? gap + digitWidth * digitCount : 0);
            double left = center - width * glyphScale / 2;
            double centerY = judge - 86 + height / 2;
            double top = Math.Clamp(centerY - height * glyphScale / 2, 0, Math.Max(0, laneBounds.Height - height * glyphScale));
            Brush brush = ((int)(judgment.Age / 0.0625) & 1) == 0 ? JudgmentBluePink : JudgmentRedGreen;
            DrawGlyph(dc, cached.Outline, brush, new Rect(left, top, labelWidth * glyphScale, height * glyphScale));
            DrawDigits(dc, number[..digitCount], brush,
                new Rect(left + (labelWidth + gap) * glyphScale, top, digitWidth * glyphScale, height * glyphScale), false);
        }
    }

    private void DrawPopnJudgments(DrawingContext dc, PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout,
        Rect laneBounds, double xScale, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (popnLabel is not { } cached || text != cached.Text)
        {
            cached = (text, BuildPopnLabel(text));
            popnLabel = cached;
        }

        const double labelWidth = 58.8, letterHeight = 11.4;
        const double digitWidth = 8.8, digitHeight = 10.45, digitTop = 12.475;
        const double fullHeight = digitTop + digitHeight;
        // コンボが移動しても全群の判定文字の上端と倍率を保ちます。
        double scale = Math.Min(frame.Settings.JudgmentScalePercent / 100, laneBounds.Height / fullHeight);
        double top = Math.Clamp(frame.Projection.Judge - 54 - frame.Settings.JudgmentOffsetY, 0,
            Math.Max(0, laneBounds.Height - fullHeight * scale));
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            double center = laneBounds.Left + layout.JudgmentGroups[judgment.Group].Center * xScale;
            var labelBounds = new Rect(center - labelWidth * scale / 2, top, labelWidth * scale, letterHeight * scale);
            if (PushFit(dc, cached.Outline.Bounds, labelBounds))
            {
                dc.DrawDrawing(cached.Outline);
                dc.Pop();
            }

            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out int digitCount, provider: CultureInfo.InvariantCulture);
                double width = digitWidth * scale;
                DrawDigits(dc, number[..digitCount], Brushes.White,
                    new Rect(center - width * digitCount / 2, top + digitTop * scale, width, digitHeight * scale), true);
            }
        }
    }

    private DrawingGroup BuildPopnLabel(string text)
    {
        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            double x = 0;
            for (int i = 0; i < text.Length; i++)
            {
                FormattedText letter = FormatGlyph(text[i].ToString(), text[i] == '!' ? JudgmentTypeface : PopnTypeface);
                Brush brush = PopnLetters.Value[Math.Min(i, PopnLetters.Value.Length - 1)];
                dc.DrawGeometry(brush, null, letter.BuildGeometry(new Point(x, 0)));
                x += letter.WidthIncludingTrailingWhitespace;
            }
        }

        drawing.Freeze();
        return drawing;
    }

    private void DrawDigits(DrawingContext dc, ReadOnlySpan<char> number, Brush brush, Rect bounds, bool popn)
    {
        Geometry?[] cache = popn ? popnDigits : digits;
        foreach (char digit in number)
        {
            Geometry outline = cache[digit - '0'] ??= Outline(digit.ToString(), popn ? PopnTypeface : JudgmentTypeface);
            DrawGlyph(dc, outline, brush, bounds);
            bounds.X += bounds.Width;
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

    private FormattedText FormatGlyph(string text, Typeface typeface)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 40, Brushes.White, glyphDpi);

    private Geometry Outline(string text, Typeface typeface)
    {
        Geometry outline = FormatGlyph(text, typeface).BuildGeometry(new Point());
        outline.Freeze();
        return outline;
    }

    private static void DrawGlyph(DrawingContext dc, Geometry outline, Brush brush, Rect bounds)
    {
        if (PushFit(dc, outline.Bounds, bounds))
        {
            dc.DrawGeometry(brush, null, outline);
            dc.Pop();
        }
    }

    private static bool PushFit(DrawingContext dc, Rect source, Rect target)
    {
        if (source.IsEmpty || source.Width <= 0 || source.Height <= 0)
        {
            return false;
        }

        double xScale = target.Width / source.Width;
        double yScale = target.Height / source.Height;
        dc.PushTransform(new MatrixTransform(xScale, 0, 0, yScale, target.X - source.X * xScale, target.Y - source.Y * yScale));
        return true;
    }
}
