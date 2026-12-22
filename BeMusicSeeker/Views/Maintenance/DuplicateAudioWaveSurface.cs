#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using BeMusicSeeker.Models;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Views;

/// <summary>同じ秒軸・縦倍率の音声包絡線を描きます。再生位置の移動では図形を作り直しません。</summary>
public sealed class DuplicateAudioWaveSurface : FrameworkElement
{
    private DuplicateAudioWaveforms? data;
    private int mode;
    private int selectedSide;
    private double fraction;
    private Size geometrySize;
    private List<(Geometry Shape, int Color)>? geometry;
    private readonly List<(double X, double Y, string Label)> labels = [];
    private readonly List<Rect> shaded = [];

    /// <summary>非公開のPCMデータとは独立した描画用サーフェスを作成します。</summary>
    public DuplicateAudioWaveSurface()
    {
        SetResourceReference(ForegroundProperty, "App.TextBrush");
        SetResourceReference(BorderProperty, "App.BorderBrush");
        SetResourceReference(WavProperty, "App.AccentSubtleBrush");
        SetResourceReference(OggProperty, "App.SuccessTextBrush");
        SetResourceReference(DifferenceProperty, "App.ErrorTextBrush");
    }

    private static DependencyProperty BrushProperty(string name) => DependencyProperty.Register(name, typeof(Brush),
        typeof(DuplicateAudioWaveSurface), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty ForegroundProperty = BrushProperty("PlotForeground");
    private static readonly DependencyProperty BorderProperty = BrushProperty("PlotBorder");
    private static readonly DependencyProperty WavProperty = BrushProperty("PlotWav");
    private static readonly DependencyProperty OggProperty = BrushProperty("PlotOgg");
    private static readonly DependencyProperty DifferenceProperty = BrushProperty("PlotDifference");

    internal void SetPlot(DuplicateAudioWaveforms? waves, int viewMode)
    {
        data = waves;
        mode = viewMode;
        geometry = null;
        Height = Math.Max(92, Math.Max(data?.A?.Layout.ChannelCount ?? 0, data?.B?.Layout.ChannelCount ?? 0) * 25 + 20);
        InvalidateVisual();
    }

    internal void SetPosition(double seconds)
    {
        fraction = data is { Duration: > 0 } waves ? Math.Clamp(seconds / waves.Duration, 0, 1) : 0;
        InvalidateVisual();
    }

    /// <summary>波形のモードや図形を変えず、選択中の試聴側を示す見出しと前面に描く側を移します。</summary>
    internal void SetSide(bool sideB)
    {
        int side = sideB ? 1 : 0;
        if (selectedSide == side) { return; }
        selectedSide = side;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (data == null || RenderSize.Width < 32 || RenderSize.Height < 24) { return; }
        Size size = RenderSize;
        if (geometry == null || geometrySize != size) { BuildGeometry(size); }
        var text = (Brush)GetValue(ForegroundProperty);
        var border = (Brush)GetValue(BorderProperty);
        Brush[] colors = [(Brush)GetValue(WavProperty), (Brush)GetValue(OggProperty), (Brush)GetValue(DifferenceProperty), border];
        drawingContext.PushOpacity(0.34);
        foreach (Rect rect in shaded) { drawingContext.DrawRectangle(border, null, rect); }
        drawingContext.Pop();
        if (geometry != null)
        {
            // 選択側は見出しで示し、線の太さは変えません。重ね合わせでは選択側を最後に描いて前面に出します。
            foreach ((Geometry path, int color) in geometry.Where(item => item.Color != selectedSide).Concat(geometry.Where(item => item.Color == selectedSide)))
            {
                drawingContext.DrawGeometry(null, new Pen(colors[color], color == 3 ? 0.65 : 1.05), path);
            }
        }
        foreach ((double x, double y, string label) in labels) { DrawLabel(drawingContext, label, x, y, text); }
        var cursor = new Pen(text, 1) { DashStyle = DashStyles.Dash };
        double plotWidth = mode == 0 ? size.Width / 2 : size.Width;
        if (mode == 2)
        {
            DrawLabel(drawingContext, "B − A", 26, 0, text);
            DrawLabel(drawingContext, selectedSide == 0 ? "● A" : "● B", 62, 0, colors[selectedSide], selected: true);
        }
        else
        {
            DrawCaption(drawingContext, 0, 26, text);
            DrawCaption(drawingContext, 1, mode == 0 ? plotWidth + 26 : 100, text);
        }
        for (int pane = 0; pane < (mode == 0 ? 2 : 1); pane++)
        {
            double x = plotWidth * pane + 26 + Math.Max(0, plotWidth - 33) * fraction;
            drawingContext.DrawLine(cursor, new Point(x, 12), new Point(x, size.Height - 13));
        }
    }

    private void DrawCaption(DrawingContext draw, int side, double x, Brush brush)
    {
        bool selected = side == selectedSide;
        string title = side == 0 ? "A · WAV" : "B · OGG";
        DrawLabel(draw, (selected ? "● " : "") + title, x, 0, brush, selected);
    }

    private void DrawLabel(DrawingContext draw, string caption, double x, double y, Brush brush, bool selected = false)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
            selected ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var word = new FormattedText(caption, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, 10, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        draw.DrawText(word, new Point(x, y));
    }

    private void BuildGeometry(Size size)
    {
        geometry = [];
        geometrySize = size;
        labels.Clear();
        shaded.Clear();
        if (data is not { } waves) { return; }

        if (mode == 0)
        {
            double width = size.Width / 2;
            int lanes = Math.Max(waves.A?.Layout.ChannelCount ?? 0, waves.B?.Layout.ChannelCount ?? 0);
            MakePane(0, width, [(waves.A, 0)], waves, lanes);
            MakePane(width, width, [(waves.B, 1)], waves, lanes);
        }
        else
        {
            MakePane(0, size.Width, mode == 1 ? [(waves.A, 0), (waves.B, 1)] : [(waves.Difference, 2)], waves);
        }
    }

    private void MakePane(double pane, double width, (DuplicateAudioEnvelope? Envelope, int Color)[] series,
        DuplicateAudioWaveforms waves, int sharedLaneCount = 0)
    {
        double left = pane + 26, plotWidth = Math.Max(0, width - 33), height = RenderSize.Height;
        labels.Add((left, height - 13, "0"));
        labels.Add((Math.Max(left, left + plotWidth - 38), height - 13, waves.Duration.ToString("0.##", CultureInfo.CurrentCulture) + " s"));
        AudioSpeakerPosition[] lanes = [.. series.Where(item => item.Envelope != null)
            .SelectMany(item => Enumerable.Range(0, item.Envelope!.Layout.ChannelCount).Select(ch => item.Envelope!.Layout[ch])).Distinct()];
        // モノラルとステレオを並べても同じ振幅を同じ高さで描きます。
        int laneCount = Math.Max(sharedLaneCount, lanes.Length);
        double laneHeight = (height - 27) / Math.Max(1, laneCount);
        double laneTop = 13 + (laneCount - lanes.Length) * laneHeight / 2;
        double end = series.Min(item => item.Envelope?.DurationFraction ?? 0);
        if (end < 1)
        {
            shaded.Add(new Rect(left + plotWidth * end, 13, plotWidth * (1 - end), height - 26));
        }
        var grid = new StreamGeometry();
        using (StreamGeometryContext draw = grid.Open())
        {
            for (int tick = 0; tick <= 4; tick++)
            {
                double x = left + tick * plotWidth / 4;
                Line(draw, x, 13, x, height - 13);
            }
            for (int lane = 0; lane < lanes.Length; lane++)
            {
                double y = laneTop + (lane + 0.5) * laneHeight;
                labels.Add((pane + 2, y - 6, Speaker(lanes[lane])));
                Line(draw, left, y, left + plotWidth, y);
            }
        }
        grid.Freeze();
        geometry?.Add((grid, 3));

        foreach ((DuplicateAudioEnvelope? env, int color) in series)
        {
            if (env == null) { continue; }
            var path = new StreamGeometry();
            using (StreamGeometryContext draw = path.Open())
            {
                for (int ch = 0; ch < env.Layout.ChannelCount; ch++)
                {
                    double y = laneTop + (Array.IndexOf(lanes, env.Layout[ch]) + 0.5) * laneHeight;
                    double gain = laneHeight * 0.43 / waves.Scale;
                    for (int bucket = 0; bucket < DuplicateAudioEnvelope.BucketCount * env.DurationFraction; bucket++)
                    {
                        (double low, double high) = env.Buckets[ch, bucket];
                        if (double.IsPositiveInfinity(low)) { continue; }
                        double x = left + (bucket + 0.5) * plotWidth / DuplicateAudioEnvelope.BucketCount;
                        Line(draw, x, y - high * gain, x, y - low * gain + 0.5);
                    }
                }
            }
            path.Freeze();
            geometry?.Add((path, color));
        }
    }

    private static void Line(StreamGeometryContext draw, double x1, double y1, double x2, double y2)
    {
        draw.BeginFigure(new Point(x1, y1), isFilled: false, isClosed: false);
        draw.LineTo(new Point(x2, y2), isStroked: true, isSmoothJoin: false);
    }

    /// <summary>右左を含むスピーカー配置の表示用記号。音源のチャンネル順を変更しません。</summary>
    internal static string Speaker(AudioSpeakerPosition position) => position switch
    {
        AudioSpeakerPosition.FrontLeft => "L",
        AudioSpeakerPosition.FrontRight => "R",
        AudioSpeakerPosition.FrontCenter => "C",
        AudioSpeakerPosition.LowFrequency => "LFE",
        AudioSpeakerPosition.BackLeft => "BL",
        AudioSpeakerPosition.BackRight => "BR",
        AudioSpeakerPosition.SideLeft => "SL",
        AudioSpeakerPosition.SideRight => "SR",
        AudioSpeakerPosition.BackCenter => "BC",
        _ => ((uint)position).ToString("X", CultureInfo.InvariantCulture)
    };
}
