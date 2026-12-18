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
    // 既定のレーン幅310 DIPに合わせた字形座標。縁の外側まで素材に含めます。
    private const double PopnUnit = 0.448, PopnTopAboveJudge = 71;
    private static readonly Rect PopnLabelBox = new(-2, -2, 167, 39);
    // 7の下端の丸い縁は字形座標の35をわずかに越えます。
    private static readonly Rect PopnDigitBox = new(-4, -2, 35, 37.25);
    private const double PmsJudgmentBorder = 1.5;

    private static readonly Color4 PmsBandEdge = new(0.48f, 0.065f, 0.095f, 1);
    private static readonly Color4 PmsBandCenter = new(0.92f, 0.23f, 0.29f, 1);

    private static readonly Typeface JudgmentTypeface = new(
        new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Black, FontStretches.Normal);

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
    private ID2D1LinearGradientBrush? popnJudgmentDim;
    private ID2D1LinearGradientBrush? popnJudgmentPeak;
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
            // 演奏軸の投影が確定しないフレームでも静止した判定線を描けるようにします。
            popnJudgmentBand ??= CreateGradient(
                [new(0, PmsBandEdge), new(0.5f, PmsBandCenter), new(1, PmsBandEdge)]);
            if (settings.Mode == PlaybackChartViewerMode.Game && settings.Skin.FlashJudgmentLine)
            {
                popnJudgmentDim ??= CreateJudgmentDim();
                popnJudgmentPeak ??= CreateJudgmentPeak();
            }
        }

        if (settings.Mode != PlaybackChartViewerMode.Game)
        {
            return;
        }

        if (settings.Skin.ShowHitGlow)
        {
            glow ??= CreateGradient(
            [
                ColorStop(0, 0, 255, 248, 0),
                ColorStop(.1f, 0, 255, 248, 0),
                ColorStop(.25f, 0, 255, 248, 25),
                ColorStop(.5f, 0, 255, 248, 86),
                ColorStop(.75f, 0, 255, 248, 149),
                ColorStop(1, 0, 255, 248, 181),
            ]);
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
                // 574 DIPの見本の上端を0、判定線を1として、伸長中も同じ比率で色を配置します。
                whiteKeyBeam ??= CreateGradient(
                [
                    ColorStop(0, 0, 0, 0, 0),
                    ColorStop(.14f, 0, 0, 0, 61),
                    ColorStop(.25f, 7, 15, 28, 147),
                    ColorStop(.37f, 20, 40, 74, 229),
                    ColorStop(.435f, 28, 55, 103),
                    ColorStop(.5f, 36, 71, 132),
                    ColorStop(.75f, 62, 124, 223),
                    ColorStop(.86f, 73, 148, 247),
                    ColorStop(1, 81, 167, 255),
                ]);
                blackKeyBeam ??= CreateGradient(
                [
                    ColorStop(0, 0, 0, 0, 0),
                    ColorStop(.14f, 0, 0, 0, 58),
                    ColorStop(.25f, 9, 14, 23, 145),
                    ColorStop(.37f, 24, 37, 60, 228),
                    ColorStop(.435f, 33, 51, 82),
                    ColorStop(.5f, 43, 65, 103),
                    ColorStop(.58f, 55, 84, 127),
                    ColorStop(.65f, 81, 122, 168),
                    ColorStop(.75f, 114, 172, 211),
                    ColorStop(.86f, 140, 210, 234),
                    ColorStop(1, 168, 251, 255),
                ]);
                scratchBeam ??= CreateGradient(
                [
                    ColorStop(0, 0, 0, 0, 0),
                    ColorStop(.14f, 6, 24, 24, 66),
                    ColorStop(.25f, 13, 55, 55, 150),
                    ColorStop(.37f, 21, 92, 92, 230),
                    ColorStop(.435f, 26, 115, 115),
                    ColorStop(.5f, 32, 137, 137),
                    ColorStop(.75f, 55, 211, 211),
                    ColorStop(.87f, 68, 236, 236),
                    ColorStop(.89f, 82, 249, 249),
                    ColorStop(.94f, 132, 252, 252),
                    ColorStop(1, 176, 252, 252),
                ]);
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

    /// <summary>判定線下端から上へグローを描き、拍の進行に合わせて明るさを落とします。</summary>
    internal void DrawGlow(double x, double width, double judge, double phase)
    {
        if (glow is null)
        {
            return;
        }

        const double height = 20;
        SetBeam(glow, judge, height, 1 - 0.77 * Math.Min(1, phase / 0.7));
        FillBeam(glow, x, width, judge, height);
    }

    /// <summary>判定線から伸びるビームを描き、通常押下の末尾と離鍵直後は高さを保って幅と不透明度を同じ割合で減らします。</summary>
    internal void DrawBeam(PlaybackChartViewerEffectAt effect, PlaybackChartViewerLane lane,
        PlaybackChartViewerSettings settings, double x, double width, double judge)
    {
        if (!double.IsFinite(effect.PressAge) && !double.IsFinite(effect.ReleaseAge))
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
            double growth = Math.Min(1, effect.PressAge / 0.05);
            double height = settings.Skin.KeyBeamLength * (1 + 2 * growth) / 3;
            double remaining = double.IsFinite(effect.ReleaseAge)
                ? PlaybackChartViewerEffectAt.BeamShrinkSeconds - effect.ReleaseAge
                : PlaybackChartViewerEffectAt.TransientPressSeconds - effect.PressAge;
            double fraction = effect.IsHeld ? 1 : Math.Clamp(remaining / PlaybackChartViewerEffectAt.BeamShrinkSeconds, 0, 1);
            double beamWidth = width * fraction;
            SetBeam(brush, judge, height, fraction);
            FillBeam(brush, x + (width - beamWidth) / 2, beamWidth, judge, height);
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

    /// <summary>判定線の黒地に、点滅中は総厚いっぱいの明暗、点滅対象外では黒縁を残した赤帯を描きます。</summary>
    /// <remarks>元の太さが3 DIP以下なら、総厚の丸めで隙間ができても赤帯は描きません。</remarks>
    internal void DrawPmsJudgmentBand(double x, double width, double judge, double alignedHeight, double requestedHeight,
        double? flashOpacity)
    {
        double bandHeight = alignedHeight - 2 * PmsJudgmentBorder;
        if (requestedHeight <= 2 * PmsJudgmentBorder || bandHeight <= 0) { return; }

        if (flashOpacity is double amount)
        {
            if (popnJudgmentDim is not { } dim || popnJudgmentPeak is not { } peak) { return; }

            // 山の強さを線全体に適用し、同じ値なら上りでも下りでも同じ濃さにします。
            if (amount < 1) { DrawBand(dim, judge, alignedHeight, 1); }
            if (amount > 0) { DrawBand(peak, judge, alignedHeight, amount); }
        }
        else if (popnJudgmentBand is { } band)
        {
            DrawBand(band, judge - PmsJudgmentBorder, bandHeight, 1);
        }

        void DrawBand(ID2D1LinearGradientBrush brush, double bottom, double height, double opacity)
        {
            SetBeam(brush, bottom, height, opacity);
            FillBeam(brush, x, width, bottom, height);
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

        double judge = judgeLine + 1 - frame.Settings.Skin.JudgmentOffsetY;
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
        double top = judgeLine - PopnTopAboveJudge - frame.Settings.Skin.JudgmentOffsetY - 2 * PopnUnit * scale;
        double digitWidth = glyphs.DigitPixels.Width / dpi.DpiScaleX;
        Span<char> number = stackalloc char[20];
        foreach (PlaybackChartViewerJudgmentAt judgment in frame.Judgments)
        {
            double center = laneLeft + layout.JudgmentGroups[judgment.Group].Center * xScale;
            float opacity = judgment.PmsOpacity;
            glyphs.Labels[0, 0]?.DrawAligned(new Point(center - glyphs.LabelPixels.Width / dpi.DpiScaleX / 2, top), dpi, opacity);
            if (judgment.Combo is long combo)
            {
                combo.TryFormat(number, out int digitCount, provider: CultureInfo.InvariantCulture);
                DrawDigits(glyphs, 0, number[..digitCount],
                    new Point(center - digitWidth * digitCount / 2, top + 46 * PopnUnit * scale), opacity);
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

        SizeI labelPixels = popn ? Pixels(PopnLabelBox.Width, PopnLabelBox.Height, PopnUnit * scale) : Pixels(BeatLabelWidth, BeatHeight, scale);
        SizeI digitPixels = popn ? Pixels(PopnDigitBox.Width, PopnDigitBox.Height, PopnUnit * scale) : Pixels(BeatDigitWidth, BeatHeight, scale);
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
                if (popn)
                {
                    textures[0, index] = PlaybackChartRenderer.CreateTexture(target, isLabel ? PopnLabelBox : PopnDigitBox,
                        pixels.Width, pixels.Height, dc => DrawPopnGlyph(dc, isLabel, index));
                    continue;
                }

                Geometry outline = FormatGlyph(value, JudgmentTypeface, dpi.PixelsPerDip).BuildGeometry(new Point());
                if (outline.Bounds.IsEmpty || outline.Bounds.Width <= 0 || outline.Bounds.Height <= 0)
                {
                    continue;
                }

                for (int palette = 0; palette < textures.GetLength(0); palette++)
                {
                    Brush brush = palette == 0 ? JudgmentBluePink : JudgmentRedGreen;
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

    private static readonly string[] PopnDigits =
    [
        "M0,10 Q0,0 10,0 H17 Q27,0 27,10 V23 Q27,33 17,33 H10 Q0,33 0,23 Z M9,11 Q9,10 11,10 H16 Q18,10 18,11 V22 Q18,23 16,23 H11 Q9,23 9,22 Z",
        "M2,8 L10,1 Q16,-2 16,5 V28 C16,35 6.5,35 6.5,28 V15 C1,17 -2,11 2,8 Z",
        "M5,0 H17 Q27,0 27,11 Q27,21 17,21 H10 Q9,21 9,23 H22 C29,23 29,33 22,33 H5 Q0,33 0,28 V22 Q0,13 10,13 H16 Q20,11 16,10 H5 C-1,10 -1,0 5,0 Z",
        "M5,0 H17 Q26,0 26,10 Q26,14 23,16 Q27,19 27,24 Q27,33 17,33 H5 C-1,33 -1,24 5,24 H16 Q19,22 16,21 H6 C1,21 1,13 6,13 H16 Q19,11 16,10 H5 C-1,10 -1,0 5,0 Z",
        "M0,5 C0,-1.5 10,-1.5 10,5 V12 H16 V5 C16,-1.5 26,-1.5 26,5 V28 C26,35 16,35 16,28 V21 H6 Q0,21 0,15 Z",
        "M5,0 H21 C28,0 28,10 21,10 H9 V12 H17 Q27,12 27,22 Q27,33 17,33 H5 C-1,33 -1,24 5,24 H16 Q20,22 16,21 H5 Q0,21 0,16 V5 Q0,0 5,0 Z",
        "M10,0 H21 C28,0 28,10 21,10 H11 Q9,10 9,12 H17 Q27,12 27,22 Q27,33 17,33 H10 Q0,33 0,23 V10 Q0,0 10,0 Z M10,20 V24 H16 Q19,22 16,20 Z",
        "M5,0 H21 Q29,0 25,8 L12,30 C8,37 0,32 3,26 L13,10 H5 C-1,10 -1,0 5,0 Z",
        "M10,0 H17 Q26,0 26,10 Q26,14 24,16 Q27,19 27,23 Q27,33 17,33 H10 Q0,33 0,23 Q0,19 3,16 Q0,14 0,10 Q0,0 10,0 Z M10,10 V13 H17 V10 Z M10,21 V24 H17 V21 Z",
        "M10,0 H16 Q26,0 26,10 V23 Q26,33 16,33 H5 C-1,33 -1,24 5,24 H15 Q17,24 17,21 H10 Q0,21 0,11 Q0,0 10,0 Z M10,10 Q7,12 10,13 H17 V10 Z",
    ];

    private static void DrawPopnGlyph(DrawingContext dc, bool label, int index)
    {
        var border = new Pen(Brushes.Black, 3.5) { LineJoin = PenLineJoin.Round };
        if (label)
        {
            const string o = "M0,10 Q0,0 10,0 H20 Q30,0 30,10 V25 Q30,35 20,35 H10 Q0,35 0,25 Z M11,11 Q11,9 13,9 H17 Q19,9 19,11 V24 Q19,26 17,26 H13 Q11,26 11,24 Z";
            const string bang = "M0,0 H12 L11.5,21 H.5 Z M0,24 H12 V34 H0 Z";
            Brush[] colors = PopnLetters.Value;
            Draw(0, "M26,0 V9 H14 Q12,9 12,11 V23 Q12,25 14,25 H26 V34 H10 Q0,34 0,24 V10 Q0,0 10,0 Z", colors[0]);
            Draw(30, o, colors[1]);
            Draw(65, o, colors[2]);
            Draw(100, "M0,0 H11 V25 H17 V15 H28 V34 H0 Z", colors[3]);
            Draw(133, bang, colors[4]);
            Draw(151, bang, colors[5]);
        }
        else
        {
            // 細い1も他の数字と同じ送り幅の中央に置きます。
            Draw(index == 1 ? 5.5 : 0, PopnDigits[index], Brushes.White);
        }

        void Draw(double x, string path, Brush fill)
        {
            var shape = Geometry.Parse(path);
            dc.PushTransform(new TranslateTransform(x, 0));
            dc.DrawGeometry(null, border, shape);
            dc.DrawGeometry(fill, null, shape);
            dc.Pop();
        }
    }

    private static FormattedText FormatGlyph(string text, Typeface typeface, double pixelsPerDip)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 40, Brushes.White, pixelsPerDip);

    /// <summary>数字を物理画素に揃えた先頭から、素材の画素数ずつ送って並べます。桁が増えても各桁の間隔は一定です。</summary>
    private void DrawDigits(GlyphSet glyphs, int palette, ReadOnlySpan<char> number, Point start, float opacity = 1)
    {
        Point position = PlaybackViewerBitmap.AlignToPixel(target, start, dpi);
        double advance = glyphs.DigitPixels.Width / dpi.DpiScaleX;
        foreach (char digit in number)
        {
            glyphs.Digits[palette, digit - '0']?.DrawAligned(position, dpi, opacity);
            position.X += advance;
        }
    }

    private ID2D1LinearGradientBrush CreateBeam(byte red, byte green, byte blue)
    {
        var color = new Color4(red / 255f, green / 255f, blue / 255f, 0);
        return CreateGradient([new(0, color), new(1, new Color4(color.R, color.G, color.B, 1))]);
    }

    private ID2D1LinearGradientBrush CreateGradient(Vortice.Direct2D1.GradientStop[] gradient)
    {
        using ID2D1GradientStopCollection stops = target.CreateGradientStopCollection(gradient);
        return target.CreateLinearGradientBrush(new(default, Vector2.UnitY), stops);
    }

    // 最低時は上下対称で、両端に黒に近い赤をわずかに残します。
    private ID2D1LinearGradientBrush CreateJudgmentDim()
    {
        Vortice.Direct2D1.GradientStop[] half =
        [
            ColorStop(0f, 17, 4, 3),
            ColorStop(.09f, 42, 2, 1),
            ColorStop(.18f, 99, 1, 1),
            ColorStop(.27f, 164, 5, 3),
            ColorStop(.34f, 191, 14, 10),
            ColorStop(.41f, 212, 28, 20),
            ColorStop(.47f, 222, 42, 33),
            ColorStop(.50f, 224, 50, 43),
        ];
        var gradient = new Vortice.Direct2D1.GradientStop[2 * half.Length - 1];
        half.CopyTo(gradient, 0);
        for (int i = 0; i < half.Length - 1; i++)
        {
            gradient[gradient.Length - 1 - i] = new(1 - half[i].Position, half[i].Color);
        }
        return CreateGradient(gradient);
    }

    // 最大時は中央付近に橙寄りの細い芯を置き、上下端でも赤を消しません。
    private ID2D1LinearGradientBrush CreateJudgmentPeak() =>
        CreateGradient(
        [
            ColorStop(0f, 119, 19, 14),
            ColorStop(.11f, 185, 43, 35),
            ColorStop(.24f, 236, 78, 70),
            ColorStop(.34f, 252, 108, 95),
            ColorStop(.46f, 251, 171, 150),
            ColorStop(.545f, 255, 188, 171),
            ColorStop(.65f, 255, 139, 132),
            ColorStop(.76f, 245, 92, 83),
            ColorStop(.89f, 189, 53, 44),
            ColorStop(1f, 128, 36, 31),
        ]);

    private static Vortice.Direct2D1.GradientStop ColorStop(float position, byte red, byte green, byte blue, byte alpha = 255) =>
        new(position, new Color4(red / 255f, green / 255f, blue / 255f, alpha / 255f));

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
        popnJudgmentDim?.Dispose();
        popnJudgmentPeak?.Dispose();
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
