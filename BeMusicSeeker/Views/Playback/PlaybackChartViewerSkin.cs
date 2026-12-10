#nullable enable
using System;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;
using Vortice;
using Vortice.Direct2D1;
using Color4 = Vortice.Mathematics.Color4;
using Rect = System.Windows.Rect;

namespace BeMusicSeeker.Views;

/// <summary>判定と打鍵演出の固定素材を準備し、再生位置に応じた絵を描画先に重ねます。</summary>
internal sealed class PlaybackChartViewerSkin(ID2D1DeviceContext3 target) : IDisposable
{
    private static readonly Typeface JudgmentTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Black, FontStretches.Normal);
    private static readonly Typeface PopnTypeface = new(
        JudgmentTypeface.FontFamily, FontStyles.Normal, FontWeights.Black, FontStretches.Normal);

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

    private readonly PlaybackChartViewerSprites sprites = new(target);
    private ID2D1LinearGradientBrush? glow;
    private ID2D1LinearGradientBrush? whiteKeyBeam;
    private ID2D1LinearGradientBrush? blackKeyBeam;
    private ID2D1LinearGradientBrush? scratchBeam;
    private ID2D1LinearGradientBrush? popnBeam;
    private PlaybackViewerBitmap? bomb;
    private PlaybackViewerBitmap?[,]? beatDigits;
    private PlaybackViewerBitmap?[,]? popnDigits;
    private PlaybackViewerBitmap?[,]? beatLabel;
    private PlaybackViewerBitmap?[,]? popnLabel;
    private string? preparedGreatLabel;
    private string? preparedCoolLabel;
    private DpiScale glyphDpi;

    /// <summary>現在の表示で使う全コマ・文字・数字と配色を初回描画の前に用意します。</summary>
    internal void Prepare(PlaybackChartViewerSettings settings, bool popn, string greatLabel, string coolLabel, DpiScale dpi)
    {
        sprites.Prepare();
        if (settings.Mode != PlaybackChartViewerMode.Game)
        {
            return;
        }

        if (settings.ShowHitGlow)
        {
            glow ??= CreateBeam(0x00, 0xe1, 0xd8);
        }

        if (settings.ShowKeyBeam)
        {
            if (popn)
            {
                popnBeam ??= CreateBeam(0xff, 0x50, 0xe9);
            }
            else
            {
                whiteKeyBeam ??= CreateBeam(0x4f, 0x9f, 0xff);
                blackKeyBeam ??= CreateBeam(0x9f, 0xfe, 0xff);
                scratchBeam ??= CreateBeam(0xae, 0xff, 0xff);
            }
        }

        if (settings.ShowHitExplosion && settings.HitExplosionSkin != PlaybackChartViewerHitExplosionSkin.Ninth && bomb is null)
        {
            DrawingGroup drawing = CreateBomb();
            bomb = PlaybackChartRenderer.CreateTexture(target, drawing.Bounds, 512, dc => dc.DrawDrawing(drawing));
        }

        if (settings.ShowJudgmentText && (popn || settings.JudgmentSkin == PlaybackChartViewerJudgmentSkin.Standard))
        {
            PrepareGlyphs(popn, popn ? coolLabel : greatLabel, dpi);
        }
    }

    /// <summary>判定線上端から上へグローを描き、拍の進行に合わせて明るさを落とします。</summary>
    internal void DrawGlow(PlaybackChartViewerLanes layout, double left, double xScale, double judgmentTop, double phase)
    {
        if (glow is null)
        {
            return;
        }

        const double height = 20;
        SetBeam(glow, judgmentTop, height, 1 - 0.77 * Math.Min(1, phase / 0.7));
        foreach (PlaybackChartViewerLaneSpan field in layout.PlayFields)
        {
            double x = left + field.X * xScale;
            FillBeam(glow, x, field.Width * xScale, judgmentTop, height);
        }
    }

    /// <summary>レーンの内容幅に判定線まで伸びるキービームを描きます。</summary>
    internal void DrawBeam(PlaybackChartViewerEffectAt effect, PlaybackChartViewerLane lane,
        PlaybackChartViewerSettings settings, bool popn, double x, double width, double judge)
    {
        if (!double.IsFinite(effect.PressAge))
        {
            return;
        }

        ID2D1LinearGradientBrush? brush = popn ? popnBeam : lane.Color switch
        {
            PlaybackChartViewerLanes.WhiteNote => whiteKeyBeam,
            PlaybackChartViewerLanes.BlueNote => blackKeyBeam,
            _ => scratchBeam,
        };
        if (brush is not null)
        {
            double opacity = effect.IsHeld ? 1 : 1 - effect.PressAge / PlaybackChartViewerEffectAt.TransientPressSeconds;
            SetBeam(brush, judge, settings.KeyBeamLength, opacity);
            FillBeam(brush, x, width, judge, settings.KeyBeamLength);
        }
    }

    /// <summary>現在の配送点または保持中のLNに対応するボムを描きます。</summary>
    internal void DrawBomb(PlaybackChartViewerEffectAt effect, PlaybackChartViewerSettings settings, double center, double judge)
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
            sprites.DrawBomb(held ? effect.HeldBombAge : effect.HitAge, held,
                new Rect(center - size / 2, centerY - size / 2, size, size));
            return;
        }

        double progress = effect.HitAge / PlaybackChartViewerEffectAt.BombSeconds;
        double diameter = maxDiameter * (1 - 0.42 * (1 - progress) * (1 - progress));
        bomb?.Draw(new Rect(center - diameter / 2, centerY - diameter / 2, diameter, diameter),
            (float)(1 - progress * progress));
    }

    /// <summary>面・群の中央に判定を描きます。倍率と上下補正を適用し、横方向は譜面枠まで広がります。</summary>
    internal void DrawJudgments(PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout, Rect laneBounds, double xScale)
    {
        if (frame.Judgments.Count == 0)
        {
            return;
        }

        if (layout.IsPopn)
        {
            DrawPopnJudgments(frame, layout, laneBounds, xScale);
            return;
        }

        PlaybackChartViewerJudgmentSkin style = frame.Settings.JudgmentSkin;
        if (style == PlaybackChartViewerJudgmentSkin.Standard && string.IsNullOrEmpty(preparedGreatLabel))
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
            if (sprites.DrawJudgment(style, judgment.Age, number[..digitCount], center, judge, laneBounds.Height, scale))
            {
                continue;
            }

            const double height = 35, labelWidth = 77, digitWidth = 17, gap = 3;
            double glyphScale = Math.Min(scale, laneBounds.Height / height);
            double width = labelWidth + (digitCount > 0 ? gap + digitWidth * digitCount : 0);
            double left = center - width * glyphScale / 2;
            double centerY = judge - 86 + height / 2;
            double top = Math.Clamp(centerY - height * glyphScale / 2, 0, Math.Max(0, laneBounds.Height - height * glyphScale));
            int palette = (int)(judgment.Age / 0.0625) & 1;
            beatLabel?[palette, 0]?.Draw(new Rect(left, top, labelWidth * glyphScale, height * glyphScale));
            DrawDigits(beatDigits, palette, number[..digitCount],
                new Rect(left + (labelWidth + gap) * glyphScale, top, digitWidth * glyphScale, height * glyphScale));
        }
    }

    private void DrawPopnJudgments(PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout, Rect laneBounds, double xScale)
    {
        if (string.IsNullOrEmpty(preparedCoolLabel))
        {
            return;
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
            popnLabel?[0, 0]?.Draw(new Rect(center - labelWidth * scale / 2, top, labelWidth * scale, letterHeight * scale));
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out int digitCount, provider: CultureInfo.InvariantCulture);
                double width = digitWidth * scale;
                DrawDigits(popnDigits, 0, number[..digitCount],
                    new Rect(center - width * digitCount / 2, top + digitTop * scale, width, digitHeight * scale));
            }
        }
    }

    private void PrepareGlyphs(bool popn, string label, DpiScale dpi)
    {
        if (glyphDpi.DpiScaleX != dpi.DpiScaleX || glyphDpi.DpiScaleY != dpi.DpiScaleY)
        {
            ReleaseGlyphs();
            glyphDpi = dpi;
        }

        ref PlaybackViewerBitmap?[,]? labelTextures = ref (popn ? ref popnLabel : ref beatLabel);
        ref string? preparedLabel = ref (popn ? ref preparedCoolLabel : ref preparedGreatLabel);
        if (label != preparedLabel)
        {
            PlaybackViewerBitmap?[,] replacement = CreateGlyphs([label], popn, isLabel: true);
            DisposeTextures(labelTextures);
            labelTextures = replacement;
            preparedLabel = label;
        }

        if (!string.IsNullOrEmpty(label))
        {
            ref PlaybackViewerBitmap?[,]? digits = ref (popn ? ref popnDigits : ref beatDigits);
            digits ??= CreateGlyphs(["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"], popn, isLabel: false);
        }
    }

    private PlaybackViewerBitmap?[,] CreateGlyphs(string[] values, bool popn, bool isLabel)
    {
        // 既定より大きい判定倍率でも輪郭を保つため、素材の字形より高い解像度で用意します。
        double scale = 4 * Math.Max(glyphDpi.DpiScaleX, glyphDpi.DpiScaleY);
        var textures = new PlaybackViewerBitmap?[popn ? 1 : 2, values.Length];
        try
        {
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index];
                if (popn && isLabel)
                {
                    DrawingGroup drawing = BuildPopnLabel(value, glyphDpi.PixelsPerDip);
                    if (!drawing.Bounds.IsEmpty && drawing.Bounds.Width > 0 && drawing.Bounds.Height > 0)
                    {
                        textures[0, index] = PlaybackChartRenderer.CreateTexture(target, drawing.Bounds, scale,
                            dc => dc.DrawDrawing(drawing));
                    }

                    continue;
                }

                Geometry outline = FormatGlyph(value, popn ? PopnTypeface : JudgmentTypeface, glyphDpi.PixelsPerDip).BuildGeometry(new Point());
                if (outline.Bounds.IsEmpty || outline.Bounds.Width <= 0 || outline.Bounds.Height <= 0)
                {
                    continue;
                }

                for (int palette = 0; palette < textures.GetLength(0); palette++)
                {
                    Brush brush = popn ? Brushes.White : palette == 0 ? JudgmentBluePink : JudgmentRedGreen;
                    textures[palette, index] = PlaybackChartRenderer.CreateTexture(target, outline.Bounds, scale,
                        dc => dc.DrawGeometry(brush, null, outline));
                }
            }

            return textures;
        }
        catch
        {
            DisposeTextures(textures);
            throw;
        }
    }

    private DrawingGroup BuildPopnLabel(string text, double pixelsPerDip)
    {
        var drawing = new DrawingGroup();
        using (DrawingContext dc = drawing.Open())
        {
            double x = 0;
            for (int i = 0; i < text.Length; i++)
            {
                FormattedText letter = FormatGlyph(text[i].ToString(), text[i] == '!' ? JudgmentTypeface : PopnTypeface, pixelsPerDip);
                Brush brush = PopnLetters.Value[Math.Min(i, PopnLetters.Value.Length - 1)];
                dc.DrawGeometry(brush, null, letter.BuildGeometry(new Point(x, 0)));
                x += letter.WidthIncludingTrailingWhitespace;
            }
        }

        drawing.Freeze();
        return drawing;
    }

    private static FormattedText FormatGlyph(string text, Typeface typeface, double pixelsPerDip)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 40, Brushes.White, pixelsPerDip);

    private static void DrawDigits(PlaybackViewerBitmap?[,]? digits, int palette, ReadOnlySpan<char> number, Rect bounds)
    {
        if (digits is not null)
        {
            foreach (char digit in number)
            {
                digits[palette, digit - '0']?.Draw(bounds);
                bounds.X += bounds.Width;
            }
        }
    }

    private ID2D1LinearGradientBrush CreateBeam(byte red, byte green, byte blue)
    {
        var color = new Color4(red / 255f, green / 255f, blue / 255f, 0);
        using ID2D1GradientStopCollection stops = target.CreateGradientStopCollection(
            [new(0, color), new(1, new Color4(color.R, color.G, color.B, 1))]);
        return target.CreateLinearGradientBrush(new(default, Vector2.UnitY), stops);
    }

    private static void SetBeam(ID2D1LinearGradientBrush brush, double bottom, double height, double opacity)
    {
        brush.StartPoint = new Vector2(0, (float)(bottom - height));
        brush.EndPoint = new Vector2(0, (float)bottom);
        brush.Opacity = (float)opacity;
    }

    private void FillBeam(ID2D1Brush brush, double x, double width, double bottom, double height)
        => target.FillRectangle(new RawRectF((float)x, (float)(bottom - height), (float)(x + width), (float)bottom), brush);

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

    private static void DisposeTextures(PlaybackViewerBitmap?[,]? textures)
    {
        if (textures is not null)
        {
            foreach (PlaybackViewerBitmap? texture in textures)
            {
                texture?.Dispose();
            }
        }
    }

    private void ReleaseGlyphs()
    {
        DisposeTextures(beatDigits);
        DisposeTextures(popnDigits);
        DisposeTextures(beatLabel);
        DisposeTextures(popnLabel);
        beatDigits = popnDigits = beatLabel = popnLabel = null;
        preparedGreatLabel = preparedCoolLabel = null;
    }

    /// <summary>描画先が所有する資源ドメインから、このスキンの資源を解放します。</summary>
    public void Dispose()
    {
        sprites.Dispose();
        glow?.Dispose();
        whiteKeyBeam?.Dispose();
        blackKeyBeam?.Dispose();
        scratchBeam?.Dispose();
        popnBeam?.Dispose();
        bomb?.Dispose();
        ReleaseGlyphs();
    }
}
