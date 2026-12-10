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
    private static readonly Lazy<JudgmentFrames> Default = new(() => new JudgmentFrames("default-judgment.png", 343, 127, 83, digitX: 358, topAboveJudge: 944 - 647));
    private static readonly Lazy<JudgmentFrames> Tricolor = new(() => new JudgmentFrames("tricolor-judgment.png", 390, 172, 84, digitX: 382, topAboveJudge: 944 - 621));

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

        private readonly Rect labelInk;
        private readonly Rect[] digitInk = new Rect[Digits];
        private readonly int digitX;
        private readonly int topAboveJudge;

        /// <summary>三色の文字・数字を切り出し、素材上の配置と透明余白を除いた範囲を保持します。</summary>
        internal JudgmentFrames(string name, int labelWidth, int height, int digitWidth, int digitX, int topAboveJudge)
        {
            this.digitX = digitX;
            this.topAboveJudge = topAboveJudge;
            BitmapSource source = Load(name);
            for (int color = 0; color < labels.Length; color++)
            {
                labels[color] = Crop(new Int32Rect((color + 1) * labelWidth, 0, labelWidth, height));
                for (int digit = 0; digit < Digits; digit++)
                {
                    digits[color, digit] = Crop(new Int32Rect(digit * digitWidth, (color + 4) * height, digitWidth, height));
                }
            }

            // 色違いは同じ輪郭です。描画中に画素を走査せず、同じセルでも数字ごとに異なる余白を除きます。
            uint[] pixels = new uint[labelWidth * height];
            labelInk = MeasureInk(labels[0], pixels);
            for (int digit = 0; digit < Digits; digit++)
            {
                digitInk[digit] = MeasureInk(digits[0, digit], pixels);
            }

            CroppedBitmap Crop(Int32Rect rect)
            {
                var bitmap = new CroppedBitmap(source, rect);
                bitmap.Freeze();
                return bitmap;
            }
        }

        private static Rect MeasureInk(BitmapSource bitmap, uint[] pixels)
        {
            var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            int width = bitmap.PixelWidth;
            bgra.CopyPixels(pixels, width * sizeof(uint), 0);
            int left = width, right = 0, top = bitmap.PixelHeight, bottom = 0;
            for (int y = 0; y < bitmap.PixelHeight; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if ((pixels[y * width + x] >> 24) != 0)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x + 1);
                        top = Math.Min(top, y);
                        bottom = y + 1;
                    }
                }
            }

            return new Rect(left, top, right - left, bottom - top);
        }

        /// <summary>文字と実際の各桁を素材の間隔で並べ、可視範囲の中心を面の中央に合わせます。</summary>
        internal void Draw(DrawingContext dc, double age, bool animated, ReadOnlySpan<char> number,
            double center, double judge, double frameHeight, double scale)
        {
            int color = animated ? (int)(age / ColorSeconds) % labels.Length : 0;
            int advance = digits[color, 0].PixelWidth;
            Rect ink = labelInk;
            for (int i = 0; i < number.Length; i++)
            {
                Rect digit = digitInk[number[i] - '0'];
                digit.Offset(digitX + i * advance, 0);
                ink.Union(digit);
            }

            double pixel = Math.Min(HowanPixel * scale, frameHeight / ink.Height);
            double centerY = judge - (topAboveJudge - ink.Top - ink.Height / 2) * HowanPixel;
            double left = center - (ink.Left + ink.Width / 2) * pixel;
            double top = Math.Clamp(centerY - ink.Height * pixel / 2, 0, Math.Max(0, frameHeight - ink.Height * pixel)) - ink.Top * pixel;
            Draw(labels[color], left);
            for (int i = 0; i < number.Length; i++)
            {
                Draw(digits[color, number[i] - '0'], left + (digitX + i * advance) * pixel);
            }

            void Draw(BitmapSource image, double x) =>
                dc.DrawImage(image, new Rect(x, top, image.PixelWidth * pixel, image.PixelHeight * pixel));
        }
    }
}
