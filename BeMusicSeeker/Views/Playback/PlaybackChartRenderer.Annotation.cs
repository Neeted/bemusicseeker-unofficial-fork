#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using BeMusicSeeker.Models;
using Vortice.Direct2D1;
using Vortice.DirectWrite;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackChartRenderer
{
    private const int AnnotationCacheLimit = 512;

    private readonly Dictionary<(PlaybackChartViewerMarkKind Kind, double Value), DrawnLabel> annotationText = [];
    private IDWriteFactory? textFactory;
    private IDWriteTextFormat? annotationFormat;

    /// <summary>表示索引が間引いた注記の行を、そのまま線と同じ物理画素行へ描きます。</summary>
    private void DrawAnnotationLabels(double left, double right, double width, double height)
    {
        DrawSide(true, right + 3);
        DrawSide(false, left - 3);

        void DrawSide(bool isRight, double edge)
        {
            if (edge <= 0 || edge >= width)
            {
                return;
            }

            target.PushAxisAlignedClip(isRight ? Rectangle(edge, 0, width - edge, height)
                : Rectangle(0, 0, edge, height), AntialiasMode.Aliased);
            try
            {
                foreach (PlaybackChartViewerAnnotationAt line in frame.Annotations)
                {
                    if (line.IsRight != isRight)
                    {
                        continue;
                    }

                    // 文字は線と同じ物理画素行に揃えて一緒に動かし、譜面の上下端では枠で切ります。
                    double bottom = PhysicalRow(line.Y) / dpi.DpiScaleY;
                    if (isRight)
                    {
                        DrawLabel(Annotation(PlaybackChartViewerMarkKind.Bpm, line.BpmOrStop.GetValueOrDefault(), BpmColor), edge, bottom);
                        continue;
                    }

                    double x = edge;
                    if (line.BpmOrStop is double stop)
                    {
                        DrawLeft(Annotation(PlaybackChartViewerMarkKind.Stop, stop, StopColor), ref x);
                    }

                    if (line.Scroll is double scroll)
                    {
                        DrawLeft(Annotation(PlaybackChartViewerMarkKind.Scroll, scroll, ScrollColor), ref x);
                    }

                    if (line.Measure is int measure)
                    {
                        DrawLeft(Annotation(PlaybackChartViewerMarkKind.Measure, measure, White), ref x);
                    }

                    void DrawLeft(DrawnLabel label, ref double rightEdge)
                    {
                        rightEdge -= label.Width;
                        DrawLabel(label, rightEdge, bottom);
                        rightEdge -= 3;
                    }
                }
            }
            finally
            {
                target.PopAxisAlignedClip();
            }
        }

        DrawnLabel Annotation(PlaybackChartViewerMarkKind kind, double value, int color)
        {
            if (!annotationText.TryGetValue((kind, value), out DrawnLabel label))
            {
                string text = kind switch
                {
                    PlaybackChartViewerMarkKind.Measure => "#" + value.ToString("000", CultureInfo.InvariantCulture),
                    PlaybackChartViewerMarkKind.Bpm => value.ToString("0.##", CultureInfo.InvariantCulture),
                    PlaybackChartViewerMarkKind.Stop => value.ToString("0.###", CultureInfo.InvariantCulture) + "s",
                    _ => value.ToString("0.###", CultureInfo.InvariantCulture),
                };
                if (annotationText.Count == AnnotationCacheLimit)
                {
                    ClearAnnotations();
                }

                label = CreateLabel(text, color);
                annotationText.Add((kind, value), label);
            }

            return label;
        }
    }

    private void PrepareAnnotationFormat()
    {
        textFactory ??= DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        if (annotationFormat is null)
        {
            annotationFormat = textFactory.CreateTextFormat("Consolas", 12);
            annotationFormat.WordWrapping = WordWrapping.NoWrap;
        }
    }

    private DrawnLabel CreateLabel(string value, int color)
    {
        if (textFactory is null || annotationFormat is null)
        {
            throw new InvalidOperationException("注記の書式が準備されていません。");
        }

        IDWriteTextLayout text = textFactory.CreateTextLayout(value, annotationFormat, 8192, (float)PlaybackChartViewerAnnotationAt.Height);
        try
        {
            TextMetrics metrics = text.Metrics;
            // 下側のはみ出し量は、レイアウト枠の内側に余白があると負になります。
            float inkBottom = metrics.LayoutHeight + text.OverhangMetrics.Bottom;
            return new DrawnLabel(text, metrics.Width, inkBottom, color);
        }
        catch
        {
            text.Dispose();
            throw;
        }
    }

    private void DrawLabel(DrawnLabel label, double x, double bottom)
        => target.DrawTextLayout(new Vector2((float)x, (float)(bottom - label.InkBottom)), label.Layout, solidBrushes[label.Color]);

    private void ClearAnnotations()
    {
        foreach (DrawnLabel label in annotationText.Values)
        {
            label.Layout.Dispose();
        }

        annotationText.Clear();
    }

    private void DisposeAnnotations()
    {
        ClearAnnotations();
        annotationFormat?.Dispose();
        textFactory?.Dispose();
    }

    private readonly record struct DrawnLabel(IDWriteTextLayout Layout, float Width, float InkBottom, int Color);
}
