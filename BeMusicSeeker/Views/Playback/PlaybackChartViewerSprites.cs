#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.Views;

/// <summary>同梱したHowanの譜面演出を読み込み、同じ絵を各フレームで共有します。</summary>
internal static class PlaybackChartViewerSprites
{
    /// <summary>既定7鍵の幅198 DIPとHowanの659 pxを対応させる、素材1 pxあたりの固定DIPです。</summary>
    internal const double HowanPixel = 198d / 659;

    private const double HeldLoopSeconds = 0.35;
    private static readonly Lazy<BitmapSource[]> Ninth = new(() => LoadAdditive("ninth-bomb.png", 269, 3, 4));
    private static readonly Lazy<BitmapSource[]> SmogStar = new(() => LoadAdditive("smog-star-ln-bomb.png", 265, 5, 6));
    private static readonly Lazy<JudgmentFrames> Default = new(() => new JudgmentFrames("default-judgment.png",
        labelCellWidth: 343, cellHeight: 127, labelCrop: new(3, 16, 337, 95), digitCrop: new(0, 9, 83, 102),
        digitX: 358, topAboveJudge: 944 - 647));
    private static readonly Lazy<JudgmentFrames> Tricolor = new(() => new JudgmentFrames("tricolor-judgment.png",
        labelCellWidth: 390, cellHeight: 172, labelCrop: new(22, 23, 346, 127), digitCrop: new(0, 23, 84, 127),
        digitX: 382, topAboveJudge: 944 - 621));

    /// <summary>通常または保持ボムの現在の一コマを指定した位置に描きます。</summary>
    internal static void DrawBomb(DrawingContext dc, double age, bool held, Rect bounds)
    {
        BitmapSource[] frames = held ? SmogStar.Value : Ninth.Value;
        double progress = held ? age % HeldLoopSeconds / HeldLoopSeconds : age / PlaybackChartViewerEffectAt.NinthBombSeconds;
        int frame = Math.Min((int)(progress * frames.Length), frames.Length - 1);
        dc.DrawImage(frames[frame], bounds);
    }

    /// <summary>選択したビットマップ判定の文字と数字を取得します。Originalは図形描画を使います。</summary>
    internal static JudgmentFrames? Judgment(PlaybackChartViewerJudgmentSkin skin) => skin switch
    {
        PlaybackChartViewerJudgmentSkin.Default or PlaybackChartViewerJudgmentSkin.DefaultStatic => Default.Value,
        PlaybackChartViewerJudgmentSkin.Tricolor or PlaybackChartViewerJudgmentSkin.TricolorStatic => Tricolor.Value,
        _ => null,
    };

    private static BitmapSource Load(string name)
    {
        var uri = new Uri($"/BeMusicSeeker;component/Assets/Images/Playback/{name}", UriKind.Relative);
        using Stream stream = Application.GetResourceStream(uri)?.Stream ?? throw new FileNotFoundException(name);
        return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private static BitmapSource[] LoadAdditive(string name, int size, int columns, int rows)
    {
        var source = new FormatConvertedBitmap(Load(name), PixelFormats.Bgra32, null, 0);
        var frames = new BitmapSource[columns * rows];
        int stride = size * 4;
        byte[] pixels = new byte[size * stride];
        for (int i = 0; i < frames.Length; i++)
        {
            source.CopyPixels(new Int32Rect(i % columns * size, i / columns * size, size, size), pixels, stride, 0);
            // Howanのblend=2に合わせます。Pbgra32のRGBを保持してAを0にすると、
            // WPFの同一描画面へのONE/INVSRCALPHA合成で背後を暗くせずRGBを足せます。
            for (int alpha = 3; alpha < pixels.Length; alpha += 4)
            {
                pixels[alpha] = 0;
            }

            var frame = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            frame.Freeze();
            frames[i] = frame;
        }

        return frames;
    }

    /// <summary>判定文字と0～9の数字を三つの色で持つ素材です。非点滅版は同じ素材の先頭を使います。</summary>
    internal sealed class JudgmentFrames
    {
        private const int Digits = 10;
        private const double ColorSeconds = 0.03;

        private readonly BitmapSource[] labels = new BitmapSource[3];
        private readonly BitmapSource[,] digits = new BitmapSource[3, Digits];

        private readonly int digitOffsetX;
        private readonly int bottomAboveJudge;

        /// <summary>同梱素材の各色を固定矩形で切り出します。数字は一桁のセル幅をすべて使い、文字と数字は素材の共通の下端に揃えます。</summary>
        internal JudgmentFrames(string name, int labelCellWidth, int cellHeight, Int32Rect labelCrop, Int32Rect digitCrop,
            int digitX, int topAboveJudge)
        {
            digitOffsetX = digitX - labelCrop.X;
            bottomAboveJudge = topAboveJudge - (labelCrop.Y + labelCrop.Height);
            BitmapSource source = Load(name);
            for (int color = 0; color < labels.Length; color++)
            {
                labels[color] = Crop(labelCrop, (color + 1) * labelCellWidth, 0);
                for (int digit = 0; digit < Digits; digit++)
                {
                    digits[color, digit] = Crop(digitCrop, digit * digitCrop.Width, (color + 4) * cellHeight);
                }
            }

            CroppedBitmap Crop(Int32Rect rect, int cellX, int cellY)
            {
                rect.X += cellX;
                rect.Y += cellY;
                var bitmap = new CroppedBitmap(source, rect);
                bitmap.Freeze();
                return bitmap;
            }
        }

        /// <summary>判定文字の左端から末尾の数字セルの右端までを面中央に揃えます。コンボがなければ文字だけを中央に置きます。</summary>
        internal void Draw(DrawingContext dc, double age, bool animated, ReadOnlySpan<char> number,
            double center, double judge, double frameHeight, double scale)
        {
            int color = animated ? (int)(age / ColorSeconds) % labels.Length : 0;
            BitmapSource label = labels[color];
            BitmapSource cell = digits[color, 0];
            int width = number.IsEmpty ? label.PixelWidth : digitOffsetX + number.Length * cell.PixelWidth;
            int height = number.IsEmpty ? label.PixelHeight : Math.Max(label.PixelHeight, cell.PixelHeight);
            double pixel = Math.Min(HowanPixel * scale, frameHeight / height);
            double left = center - width * pixel / 2;
            double centerY = judge - (bottomAboveJudge + height / 2d) * HowanPixel;
            double top = Math.Clamp(centerY - height * pixel / 2, 0, Math.Max(0, frameHeight - height * pixel));
            Draw(label, left);
            for (int i = 0; i < number.Length; i++)
            {
                Draw(digits[color, number[i] - '0'], left + (digitOffsetX + i * cell.PixelWidth) * pixel);
            }

            void Draw(BitmapSource image, double x) =>
                dc.DrawImage(image, new Rect(x, top + (height - image.PixelHeight) * pixel, image.PixelWidth * pixel, image.PixelHeight * pixel));
        }
    }
}
