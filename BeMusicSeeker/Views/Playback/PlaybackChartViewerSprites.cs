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
    private const double HeldLoopSeconds = 0.35;
    private static readonly Lazy<BitmapSource[]> Ninth = new(() => LoadAdditive("ninth-bomb.png", 269, 3, 4));
    private static readonly Lazy<BitmapSource[]> SmogStar = new(() => LoadAdditive("smog-star-ln-bomb.png", 265, 5, 6));
    private static readonly Lazy<JudgmentFrames> Default = new(() => new JudgmentFrames("default-judgment.png", 343, 127, 83));
    private static readonly Lazy<JudgmentFrames> Tricolor = new(() => new JudgmentFrames("tricolor-judgment.png", 390, 172, 84));

    /// <summary>通常または保持ボムの現在の一コマを指定した位置に描きます。</summary>
    internal static void DrawBomb(DrawingContext dc, double age, bool held, Rect bounds)
    {
        BitmapSource[] frames = held ? SmogStar.Value : Ninth.Value;
        double progress = held ? age % HeldLoopSeconds / HeldLoopSeconds : age / PlaybackChartViewerEffectAt.NinthBombSeconds;
        int frame = Math.Min((int)(progress * frames.Length), frames.Length - 1);
        dc.DrawImage(frames[frame], bounds);
    }

    /// <summary>選択したビットマップ判定の文字と数字を取得します。標準判定は図形描画を使います。</summary>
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

        /// <summary>文字の右三列と、数字の色違い三行を一度だけ切り出します。</summary>
        internal JudgmentFrames(string name, int labelWidth, int height, int digitWidth)
        {
            BitmapSource source = Load(name);
            LabelRatio = (double)labelWidth / height;
            DigitRatio = (double)digitWidth / height;
            for (int color = 0; color < labels.Length; color++)
            {
                labels[color] = Crop(new Int32Rect((color + 1) * labelWidth, 0, labelWidth, height));
                for (int digit = 0; digit < Digits; digit++)
                {
                    digits[color, digit] = Crop(new Int32Rect(digit * digitWidth, (color + 4) * height, digitWidth, height));
                }
            }

            CroppedBitmap Crop(Int32Rect rect)
            {
                var bitmap = new CroppedBitmap(source, rect);
                bitmap.Freeze();
                return bitmap;
            }
        }

        /// <summary>素材上の文字の幅と高さの比です。</summary>
        internal double LabelRatio { get; }

        /// <summary>素材上の一桁の幅と高さの比です。</summary>
        internal double DigitRatio { get; }

        /// <summary>判定からの経過時間に応じた色で文字と数字を横に並べます。</summary>
        internal void Draw(DrawingContext dc, double age, bool animated, Rect labelBounds, Rect digitBounds, ReadOnlySpan<char> number)
        {
            int color = animated ? (int)(age / ColorSeconds) % labels.Length : 0;
            dc.DrawImage(labels[color], labelBounds);
            foreach (char digit in number)
            {
                dc.DrawImage(digits[color, digit - '0'], digitBounds);
                digitBounds.X += digitBounds.Width;
            }
        }
    }
}
