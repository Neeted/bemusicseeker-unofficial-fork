#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using Vortice;
using Vortice.Direct2D1;

namespace BeMusicSeeker.Views;

/// <summary>デバイスに置いたHowanの元シートから、ボムと判定の必要なセルを描きます。</summary>
internal sealed class PlaybackChartViewerSprites(ID2D1DeviceContext3 target) : IDisposable
{
    /// <summary>既定7鍵の幅198 DIPとHowanの659 pxを対応させる、素材1 pxあたりの固定DIPです。</summary>
    internal const double HowanPixel = 198d / 659;

    private const double HeldLoopSeconds = 0.35;
    private const double ColorSeconds = 0.03;
    private const int ColorCount = 3;
    private static readonly Lazy<BitmapSource> NinthSource = new(() => Load("ninth-bomb.png"));
    private static readonly Lazy<BitmapSource> SmogStarSource = new(() => Load("smog-star-ln-bomb.png"));
    private static readonly Lazy<BitmapSource> DefaultSource = new(() => Load("default-judgment.png"));
    private static readonly Lazy<BitmapSource> TricolorSource = new(() => Load("tricolor-judgment.png"));
    private static readonly BombLayout Ninth = new(269, Columns: 3, Rows: 4);
    private static readonly BombLayout SmogStar = new(265, Columns: 5, Rows: 6);
    private static readonly JudgmentLayout Default = new(
        LabelCellWidth: 343, CellHeight: 127, Label: new(3, 16, 337, 95), Digit: new(0, 9, 83, 102),
        DigitX: 358, TopAboveJudge: 944 - 647);
    private static readonly JudgmentLayout Tricolor = new(
        LabelCellWidth: 390, CellHeight: 172, Label: new(22, 23, 346, 127), Digit: new(0, 23, 84, 127),
        DigitX: 382, TopAboveJudge: 944 - 621);
    private static readonly ResourceManager Resources = new("BeMusicSeeker.g", typeof(PlaybackChartViewerSprites).Assembly);

    private readonly PlaybackViewerBitmap ninthSheet = new(target);
    private readonly PlaybackViewerBitmap smogStarSheet = new(target);
    private readonly PlaybackViewerBitmap defaultSheet = new(target);
    private readonly PlaybackViewerBitmap tricolorSheet = new(target);
    // 判定文字と long の全桁を一度に渡せる配列です。ボムの描画にも先頭を使います。
    private readonly RawRectF[] destinations = new RawRectF[21];
    private readonly RawRect[] sources = new RawRect[21];
    private ID2D1SpriteBatch? batch;

    /// <summary>描画先ができたときに4枚の元シートを転送し、打鍵・曲・スキンの切替をまたいで共有します。</summary>
    internal void Prepare()
    {
        if (batch is not null)
        {
            return;
        }

        ninthSheet.SetSource(NinthSource.Value);
        smogStarSheet.SetSource(SmogStarSource.Value);
        defaultSheet.SetSource(DefaultSource.Value);
        tricolorSheet.SetSource(TricolorSource.Value);
        batch = target.CreateSpriteBatch();
    }

    /// <summary>通常または保持ボムの現在の一コマだけを指定矩形に加算します。</summary>
    internal void DrawBomb(double age, bool held, Rect bounds)
    {
        BombLayout layout = held ? SmogStar : Ninth;
        int frameCount = layout.Columns * layout.Rows;
        double progress = held ? age % HeldLoopSeconds / HeldLoopSeconds : age / PlaybackChartViewerEffectAt.NinthBombSeconds;
        int frame = Math.Min((int)(progress * frameCount), frameCount - 1);
        int x = frame % layout.Columns * layout.Size;
        int y = frame / layout.Columns * layout.Size;
        sources[0] = SourceRect(x, y, layout.Size, layout.Size);
        destinations[0] = DestinationRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        DrawSprites(held ? smogStarSheet : ninthSheet, 1, PrimitiveBlend.Add);
    }

    /// <summary>指定されたビットマップ判定を描きます。図形判定を使う場合はfalseを返します。</summary>
    internal bool DrawJudgment(PlaybackChartViewerJudgmentSkin skin, double age, ReadOnlySpan<char> number,
        double center, double judge, double frameHeight, double scale)
    {
        if (skin is PlaybackChartViewerJudgmentSkin.Default or PlaybackChartViewerJudgmentSkin.DefaultStatic)
        {
            DrawJudgment(defaultSheet, Default, age, skin == PlaybackChartViewerJudgmentSkin.Default,
                number, center, judge, frameHeight, scale);
            return true;
        }

        if (skin is PlaybackChartViewerJudgmentSkin.Tricolor or PlaybackChartViewerJudgmentSkin.TricolorStatic)
        {
            DrawJudgment(tricolorSheet, Tricolor, age, skin == PlaybackChartViewerJudgmentSkin.Tricolor,
                number, center, judge, frameHeight, scale);
            return true;
        }

        return false;
    }

    private void DrawJudgment(PlaybackViewerBitmap sheet, JudgmentLayout layout, double age, bool animated, ReadOnlySpan<char> number,
        double center, double judge, double frameHeight, double scale)
    {
        int color = animated ? (int)(age / ColorSeconds) % ColorCount : 0;
        Int32Rect label = layout.Label;
        Int32Rect digit = layout.Digit;
        int digitOffsetX = layout.DigitX - label.X;
        int bottomAboveJudge = layout.TopAboveJudge - (label.Y + label.Height);
        int width = number.IsEmpty ? label.Width : digitOffsetX + number.Length * digit.Width;
        int height = number.IsEmpty ? label.Height : Math.Max(label.Height, digit.Height);
        double pixel = Math.Min(HowanPixel * scale, frameHeight / height);
        // 切り出した文字の左端から最後の数字セルの右端までを面中央に揃えます。
        double left = center - width * pixel / 2;
        double centerY = judge - (bottomAboveJudge + height / 2d) * HowanPixel;
        double top = Math.Clamp(centerY - height * pixel / 2, 0, Math.Max(0, frameHeight - height * pixel));
        sources[0] = SourceRect((color + 1) * layout.LabelCellWidth + label.X, label.Y, label.Width, label.Height);
        destinations[0] = DestinationRect(left, top + (height - label.Height) * pixel, label.Width * pixel, label.Height * pixel);
        int sourceY = (color + 4) * layout.CellHeight + digit.Y;
        double digitTop = top + (height - digit.Height) * pixel;
        for (int i = 0; i < number.Length; i++)
        {
            int digitIndex = number[i] - '0';
            sources[i + 1] = SourceRect(digitIndex * digit.Width + digit.X, sourceY, digit.Width, digit.Height);
            destinations[i + 1] = DestinationRect(left + (digitOffsetX + i * digit.Width) * pixel,
                digitTop, digit.Width * pixel, digit.Height * pixel);
        }

        DrawSprites(sheet, number.Length + 1, PrimitiveBlend.SourceOver);
    }

    private void DrawSprites(PlaybackViewerBitmap sheet, int count, PrimitiveBlend blend)
    {
        if (batch is not { } sprites || sheet.Bitmap is not { } image)
        {
            throw new InvalidOperationException("譜面演出の元シートが準備されていません。");
        }

        const uint rectangleStride = 4 * sizeof(float);
        sprites.Clear();
        sprites.AddSprites((uint)count, destinations, sources, [], [], rectangleStride, rectangleStride, 0, 0);
        AntialiasMode previousAntialias = target.AntialiasMode;
        PrimitiveBlend previousBlend = target.PrimitiveBlend;
        try
        {
            target.AntialiasMode = AntialiasMode.Aliased;
            target.PrimitiveBlend = blend;
            // 拡大時も線形補間に隣のセルが入らないようにします。
            target.DrawSpriteBatch(sprites, 0, (uint)count, image, BitmapInterpolationMode.Linear, SpriteOptions.ClampToSourceRectangle);
        }
        finally
        {
            target.PrimitiveBlend = previousBlend;
            target.AntialiasMode = previousAntialias;
        }
    }

    private static RawRect SourceRect(int x, int y, int width, int height)
        => new(x, y, x + width, y + height);

    private static RawRectF DestinationRect(double x, double y, double width, double height)
        => new((float)x, (float)y, (float)(x + width), (float)(y + height));

    /// <summary>描画先に属するバッチと4枚のテクスチャを解放します。</summary>
    public void Dispose()
    {
        batch?.Dispose();
        ninthSheet.Dispose();
        smogStarSheet.Dispose();
        defaultSheet.Dispose();
        tricolorSheet.Dispose();
    }

    private static BitmapSource Load(string name)
    {
        using Stream stream = Resources.GetStream("assets/images/playback/" + name, CultureInfo.InvariantCulture)
            ?? throw new FileNotFoundException(name);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    private readonly record struct BombLayout(int Size, int Columns, int Rows);

    private readonly record struct JudgmentLayout(int LabelCellWidth, int CellHeight, Int32Rect Label, Int32Rect Digit,
        int DigitX, int TopAboveJudge);
}
