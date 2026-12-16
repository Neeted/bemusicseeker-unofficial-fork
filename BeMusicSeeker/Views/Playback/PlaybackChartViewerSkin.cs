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
using SizeI = Vortice.Mathematics.SizeI;

namespace BeMusicSeeker.Views;

/// <summary>判定と打鍵演出の固定素材を準備し、再生位置に応じた絵を描画先に重ねます。</summary>
/// <remarks>
/// 判定文字と標準ボムは、DPI・判定倍率・ボム径から決まる表示の画素数で素材を作り、その画素数が変わったときだけ作り直します。
/// 高解像度の素材を毎フレーム線形補間で大きく縮めると、補間が画素を間引いて輪郭が欠けるためです。
/// </remarks>
internal sealed class PlaybackChartViewerSkin(ID2D1DeviceContext3 target) : IDisposable
{
    private const double BeatLabelWidth = 77, BeatHeight = 35, BeatDigitWidth = 17, BeatGap = 3, BeatTopAboveJudge = 86;
    private const double PopnLabelWidth = 75, PopnDigitWidth = 10.5, PopnTextHeight = 14.25, PopnTopAboveJudge = 67;
    private const double PmsJudgmentBorder = 1.5;
    private const double PmsWeakFlashOpacity = 50d / 255;
    // 案Cのプレビューの明るさになるよう、実描画の補間・丸めを含む中央画素に合わせます。
    private const float PmsStrongLumaLift = 111f / 255;

    private static readonly Color4 PmsBandEdge = new(0.48f, 0.065f, 0.095f, 1);
    private static readonly Color4 PmsBandCenter = new(0.92f, 0.23f, 0.29f, 1);
    private static readonly Color4 PmsFlashEdge = new(0.79f, 0.16f, 0.22f, 1);
    private static readonly Color4 PmsFlashCenter = new(1, 0.57f, 0.60f, 1);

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

    private static readonly Lazy<DrawingGroup> BombDrawing = new(CreateBomb);

    private readonly PlaybackChartViewerSprites sprites = new(target);
    private ID2D1LinearGradientBrush? glow;
    private ID2D1LinearGradientBrush? whiteKeyBeam;
    private ID2D1LinearGradientBrush? blackKeyBeam;
    private ID2D1LinearGradientBrush? scratchBeam;
    private ID2D1LinearGradientBrush? popnBeam;
    private ID2D1LinearGradientBrush? popnCore;
    private ID2D1LinearGradientBrush? popnJudgmentBand;
    private ID2D1LinearGradientBrush? popnJudgmentFlash;
    private ID2D1LinearGradientBrush? popnJudgmentCrest;
    private PlaybackViewerBitmap? bomb;
    private GlyphSet? beatGlyphs;
    private GlyphSet? popnGlyphs;
    private DpiScale dpi = new(1, 1);

    /// <summary>現在の表示で使う全コマ・文字・数字と配色を初回描画の前に用意します。</summary>
    internal void Prepare(PlaybackChartViewerSettings settings, bool popn, string greatLabel, string coolLabel, DpiScale dpi)
    {
        this.dpi = dpi;
        sprites.Prepare(settings, popn, dpi);
        if (popn && settings.Skin.JudgmentLineThickness > 2 * PmsJudgmentBorder)
        {
            popnJudgmentBand ??= CreateJudgmentBand(PmsBandEdge, PmsBandCenter);
            if (settings.Mode == PlaybackChartViewerMode.Game && settings.Skin.FlashJudgmentLine)
            {
                popnJudgmentFlash ??= CreateJudgmentBand(PmsFlashEdge, PmsFlashCenter);
                popnJudgmentCrest ??= CreateJudgmentCrest();
            }
        }

        if (settings.Mode != PlaybackChartViewerMode.Game)
        {
            return;
        }

        if (settings.Skin.ShowHitGlow)
        {
            glow ??= CreateBeam(0x00, 0xe1, 0xd8);
        }

        if (settings.Skin.ShowKeyBeam)
        {
            if (popn)
            {
                popnBeam ??= CreateBeam(0xff, 0x50, 0xe9);
                popnCore ??= CreateBeam(0xff, 0xff, 0xff);
            }
            else
            {
                whiteKeyBeam ??= CreateBeam(0x4f, 0x9f, 0xff);
                blackKeyBeam ??= CreateBeam(0x9f, 0xfe, 0xff);
                scratchBeam ??= CreateBeam(0xae, 0xff, 0xff);
            }
        }

        if (settings.Skin.ShowHitExplosion && settings.Skin.HitExplosionSkin != PlaybackChartViewerHitExplosionSkin.Ninth)
        {
            PrepareBomb(settings.Skin.BombDiameter);
        }

        if (settings.Skin.ShowJudgmentText && (popn || settings.Skin.JudgmentSkin == PlaybackChartViewerJudgmentSkin.Standard))
        {
            PrepareGlyphs(popn, popn ? coolLabel : greatLabel, settings.Skin.JudgmentScalePercent / 100);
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
        PlaybackChartViewerSettings settings, double x, double width, double judge)
    {
        if (!double.IsFinite(effect.PressAge))
        {
            return;
        }

        ID2D1LinearGradientBrush? brush = lane.Color switch
        {
            PlaybackChartViewerLanes.WhiteNote => whiteKeyBeam,
            PlaybackChartViewerLanes.BlueNote => blackKeyBeam,
            _ => scratchBeam,
        };
        if (brush is not null)
        {
            double opacity = effect.IsHeld ? 1 : 1 - effect.PressAge / PlaybackChartViewerEffectAt.TransientPressSeconds;
            SetBeam(brush, judge, settings.Skin.KeyBeamLength, opacity);
            FillBeam(brush, x, width, judge, settings.Skin.KeyBeamLength);
        }
    }

    /// <summary>PMSのビームはピンクの縁と下端の白い芯を保ったまま、確定した列幅に収めます。</summary>
    internal void DrawPmsBeam(double x, double width, double judge, double length)
    {
        if (popnBeam is null || popnCore is null) { return; }
        SetBeam(popnBeam, judge, length, 1);
        FillBeam(popnBeam, x, width, judge, length);
        double edge = Math.Min(width / 4, 2);
        double coreLength = length * 0.55;
        SetBeam(popnCore, judge, coreLength, 1);
        FillBeam(popnCore, x + edge, width - 2 * edge, judge, coreLength);
    }

    /// <summary>画素に揃えた判定線の黒地に、上下各1.5 DIPを除いた赤帯と発光を描きます。</summary>
    /// <remarks>元の太さが3 DIP以下なら、総厚の丸めで隙間ができても赤帯は描きません。</remarks>
    internal void DrawPmsJudgmentBand(double x, double width, double judge, double alignedHeight, double requestedHeight,
        double flashOpacity)
    {
        double bandHeight = alignedHeight - 2 * PmsJudgmentBorder;
        if (requestedHeight <= 2 * PmsJudgmentBorder || bandHeight <= 0 || popnJudgmentBand is not { } band) { return; }

        double bottom = judge - PmsJudgmentBorder;
        SetBeam(band, bottom, bandHeight, 1);
        FillBeam(band, x, width, bottom, bandHeight);
        if (flashOpacity <= 0 || popnJudgmentFlash is not { } flash) { return; }

        // 弱い山までは元の合成を保ち、それを超える分だけ、強い頂点の帯へ移行します。
        SetBeam(flash, bottom, bandHeight, Math.Min(flashOpacity, PmsWeakFlashOpacity));
        FillBeam(flash, x, width, bottom, bandHeight);
        if (flashOpacity > PmsWeakFlashOpacity && popnJudgmentCrest is { } crest)
        {
            double amount = Math.Min(1, (flashOpacity - PmsWeakFlashOpacity) / PmsWeakFlashOpacity);
            SetBeam(crest, bottom, bandHeight, amount);
            FillBeam(crest, x, width, bottom, bandHeight);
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

        double maxDiameter = settings.Skin.BombDiameter;
        // 素材の中心と判定線下端の差は両ボムとも8.5 pxです。直径の調整とは独立です。
        double centerY = judge - 8.5 * PlaybackChartViewerSprites.HowanPixel;
        if (held || settings.Skin.HitExplosionSkin == PlaybackChartViewerHitExplosionSkin.Ninth)
        {
            double size = held ? maxDiameter * (265d / 269) : maxDiameter;
            sprites.DrawBomb(held ? effect.HeldBombAge : effect.HitAge, held,
                new Rect(center - size / 2, centerY - size / 2, size, size));
            return;
        }

        // 最大径の素材を毎フレーム58～100%へ縮めます。2倍未満の縮小なので線形補間でも輪郭は欠けません。
        double progress = effect.HitAge / PlaybackChartViewerEffectAt.BombSeconds;
        double diameter = maxDiameter * (1 - 0.42 * (1 - progress) * (1 - progress));
        bomb?.Draw(new Rect(center - diameter / 2, centerY - diameter / 2, diameter, diameter),
            (float)(1 - progress * progress));
    }

    /// <summary>
    /// 面・群の中央に判定を描きます。位置は判定線から素材ごとの基準位置と上下補正で決め、譜面枠の外へ出た部分は枠で切れます。
    /// </summary>
    /// <param name="judgeLine">物理画素行へ揃えた判定線の下端のDIP座標です。</param>
    internal void DrawJudgments(PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout, double laneLeft, double xScale,
        double judgeLine)
    {
        if (frame.Judgments.Count == 0)
        {
            return;
        }

        if (layout.IsPopn)
        {
            DrawPopnJudgments(frame, layout, laneLeft, xScale, judgeLine);
            return;
        }

        PlaybackChartViewerJudgmentSkin style = frame.Settings.Skin.JudgmentSkin;
        if (style == PlaybackChartViewerJudgmentSkin.Standard && beatGlyphs is null)
        {
            return;
        }

        double judge = judgeLine - frame.Settings.Skin.JudgmentOffsetY;
        double scale = frame.Settings.Skin.JudgmentScalePercent / 100;
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            int digitCount = 0;
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out digitCount, provider: CultureInfo.InvariantCulture);
            }

            double center = laneLeft + layout.JudgmentGroups[judgment.Group].Center * xScale;
            if (sprites.DrawJudgment(style, judgment.Age, number[..digitCount], center, judge, scale) || beatGlyphs is not { } glyphs)
            {
                continue;
            }

            // 文字と数字を合わせた中心を、倍率によらず基準の中心に保ちます。
            double width = BeatLabelWidth + (digitCount > 0 ? BeatGap + BeatDigitWidth * digitCount : 0);
            double left = center - width * scale / 2;
            double top = judge - BeatTopAboveJudge + BeatHeight / 2 - BeatHeight * scale / 2;
            int palette = (int)(judgment.Age / 0.0625) & 1;
            glyphs.Labels[palette, 0]?.DrawAligned(new Point(left, top), dpi);
            DrawDigits(glyphs, palette, number[..digitCount], new Point(left + (BeatLabelWidth + BeatGap) * scale, top));
        }
    }

    private void DrawPopnJudgments(PlaybackChartViewerFrame frame, PlaybackChartViewerLanes layout, double laneLeft, double xScale,
        double judgeLine)
    {
        if (popnGlyphs is not { } glyphs)
        {
            return;
        }

        // コンボが移動しても全群の判定文字の上端と倍率を保ちます。
        double scale = frame.Settings.Skin.JudgmentScalePercent / 100;
        double top = judgeLine - PopnTopAboveJudge - frame.Settings.Skin.JudgmentOffsetY;
        double digitWidth = glyphs.DigitPixels.Width / dpi.DpiScaleX;
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            double center = laneLeft + layout.JudgmentGroups[judgment.Group].Center * xScale;
            glyphs.Labels[0, 0]?.DrawAligned(new Point(center - PopnLabelWidth * scale / 2, top), dpi);
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out int digitCount, provider: CultureInfo.InvariantCulture);
                DrawDigits(glyphs, 0, number[..digitCount],
                    new Point(center - digitWidth * digitCount / 2, top + PopnTextHeight * scale));
            }
        }
    }

    private void PrepareBomb(double diameter)
    {
        var pixels = new SizeI(PlaybackChartRenderer.PixelLength(diameter * dpi.DpiScaleX),
            PlaybackChartRenderer.PixelLength(diameter * dpi.DpiScaleY));
        if (bomb is not null && bomb.PixelSize == pixels)
        {
            return;
        }

        DrawingGroup drawing = BombDrawing.Value;
        PlaybackViewerBitmap replacement = PlaybackChartRenderer.CreateTexture(target, drawing.Bounds, pixels.Width, pixels.Height,
            dc => dc.DrawDrawing(drawing));
        bomb?.Dispose();
        bomb = replacement;
    }

    private void PrepareGlyphs(bool popn, string label, double scale)
    {
        ref GlyphSet? glyphs = ref (popn ? ref popnGlyphs : ref beatGlyphs);
        if (string.IsNullOrEmpty(label))
        {
            glyphs?.Dispose();
            glyphs = null;
            return;
        }

        SizeI labelPixels = popn ? Pixels(PopnLabelWidth, PopnTextHeight, scale) : Pixels(BeatLabelWidth, BeatHeight, scale);
        SizeI digitPixels = popn ? Pixels(PopnDigitWidth, PopnTextHeight, scale) : Pixels(BeatDigitWidth, BeatHeight, scale);
        if (glyphs is not null && glyphs.Label == label && glyphs.LabelPixels == labelPixels && glyphs.DigitPixels == digitPixels)
        {
            return;
        }

        PlaybackViewerBitmap?[,] labels = CreateGlyphs([label], popn, isLabel: true, labelPixels);
        PlaybackViewerBitmap?[,] digits;
        try
        {
            digits = CreateGlyphs(["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"], popn, isLabel: false, digitPixels);
        }
        catch
        {
            DisposeTextures(labels);
            throw;
        }

        glyphs?.Dispose();
        glyphs = new GlyphSet(label, labelPixels, digitPixels, labels, digits);
    }

    private SizeI Pixels(double width, double height, double scale)
        => new(PlaybackChartRenderer.PixelLength(width * scale * dpi.DpiScaleX),
            PlaybackChartRenderer.PixelLength(height * scale * dpi.DpiScaleY));

    private PlaybackViewerBitmap?[,] CreateGlyphs(string[] values, bool popn, bool isLabel, SizeI pixels)
    {
        var textures = new PlaybackViewerBitmap?[popn ? 1 : 2, values.Length];
        try
        {
            for (int index = 0; index < values.Length; index++)
            {
                string value = values[index];
                if (popn && isLabel)
                {
                    DrawingGroup drawing = BuildPopnLabel(value, dpi.PixelsPerDip);
                    if (!drawing.Bounds.IsEmpty && drawing.Bounds.Width > 0 && drawing.Bounds.Height > 0)
                    {
                        textures[0, index] = PlaybackChartRenderer.CreateTexture(target, drawing.Bounds, pixels.Width, pixels.Height,
                            dc => dc.DrawDrawing(drawing));
                    }

                    continue;
                }

                Geometry outline = FormatGlyph(value, popn ? PopnTypeface : JudgmentTypeface, dpi.PixelsPerDip).BuildGeometry(new Point());
                if (outline.Bounds.IsEmpty || outline.Bounds.Width <= 0 || outline.Bounds.Height <= 0)
                {
                    continue;
                }

                for (int palette = 0; palette < textures.GetLength(0); palette++)
                {
                    Brush brush = popn ? Brushes.White : palette == 0 ? JudgmentBluePink : JudgmentRedGreen;
                    textures[palette, index] = PlaybackChartRenderer.CreateTexture(target, outline.Bounds, pixels.Width, pixels.Height,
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

    /// <summary>数字を物理画素に揃えた先頭から、素材の画素数ずつ送って並べます。桁が増えても各桁の間隔は一定です。</summary>
    private void DrawDigits(GlyphSet glyphs, int palette, ReadOnlySpan<char> number, Point start)
    {
        Point position = PlaybackViewerBitmap.AlignToPixel(target, start, dpi);
        double advance = glyphs.DigitPixels.Width / dpi.DpiScaleX;
        foreach (char digit in number)
        {
            glyphs.Digits[palette, digit - '0']?.DrawAligned(position, dpi);
            position.X += advance;
        }
    }

    private ID2D1LinearGradientBrush CreateBeam(byte red, byte green, byte blue)
    {
        var color = new Color4(red / 255f, green / 255f, blue / 255f, 0);
        using ID2D1GradientStopCollection stops = target.CreateGradientStopCollection(
            [new(0, color), new(1, new Color4(color.R, color.G, color.B, 1))]);
        return target.CreateLinearGradientBrush(new(default, Vector2.UnitY), stops);
    }

    private ID2D1LinearGradientBrush CreateJudgmentBand(Color4 edge, Color4 center)
    {
        using ID2D1GradientStopCollection stops = target.CreateGradientStopCollection(
            [new(0, edge), new(0.5f, center), new(1, edge)]);
        return target.CreateLinearGradientBrush(new(default, Vector2.UnitY), stops);
    }

    private ID2D1LinearGradientBrush CreateJudgmentCrest()
    {
        // 元の強い頂点のRGBから、赤帯の各点で同じだけ表示上の輝度を上げる。
        // 白への補間で色相を保ち、中央を明るくする元の縦方向の濃淡を残します。
        const float oldPeakOpacity = (float)(2 * PmsWeakFlashOpacity);
        Color4 oldEdge = Mix(PmsBandEdge, PmsFlashEdge, oldPeakOpacity);
        Color4 oldCenter = Mix(PmsBandCenter, PmsFlashCenter, oldPeakOpacity);
        Color4 white = new(1, 1, 1, 1);
        var gradient = new Vortice.Direct2D1.GradientStop[9];
        for (int i = 0; i < gradient.Length; i++)
        {
            float position = (float)i / (gradient.Length - 1);
            float center = 1 - Math.Abs(2 * position - 1);
            Color4 color = Mix(oldEdge, oldCenter, center);
            float luma = 0.2126f * color.R + 0.7152f * color.G + 0.0722f * color.B;
            gradient[i] = new(position, Mix(color, white, Math.Min(1, PmsStrongLumaLift / (1 - luma))));
        }

        using ID2D1GradientStopCollection stops = target.CreateGradientStopCollection(gradient);
        return target.CreateLinearGradientBrush(new(default, Vector2.UnitY), stops);

        static Color4 Mix(Color4 from, Color4 to, float amount) =>
            new(from.R + (to.R - from.R) * amount, from.G + (to.G - from.G) * amount, from.B + (to.B - from.B) * amount, 1);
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

    /// <summary>描画先が所有する資源ドメインから、このスキンの資源を解放します。</summary>
    public void Dispose()
    {
        sprites.Dispose();
        glow?.Dispose();
        whiteKeyBeam?.Dispose();
        blackKeyBeam?.Dispose();
        scratchBeam?.Dispose();
        popnBeam?.Dispose();
        popnCore?.Dispose();
        popnJudgmentBand?.Dispose();
        popnJudgmentFlash?.Dispose();
        popnJudgmentCrest?.Dispose();
        bomb?.Dispose();
        beatGlyphs?.Dispose();
        popnGlyphs?.Dispose();
        beatGlyphs = popnGlyphs = null;
    }

    /// <summary>一つの判定文字と数字0～9を、同じ表示の画素数で作った組です。</summary>
    private sealed record GlyphSet(string Label, SizeI LabelPixels, SizeI DigitPixels,
        PlaybackViewerBitmap?[,] Labels, PlaybackViewerBitmap?[,] Digits) : IDisposable
    {
        public void Dispose()
        {
            DisposeTextures(Labels);
            DisposeTextures(Digits);
        }
    }
}
