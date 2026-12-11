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
    private const double LabelGap = 12;
    private const int AnnotationCacheLimit = 512;

    private readonly Dictionary<PlaybackChartViewerKey, LabelLine> leftLabels = [];
    private readonly List<LabelLine> labelLines = [];
    private readonly Dictionary<(PlaybackChartViewerMarkKind Kind, double Value), DrawnLabel> annotationText = [];
    private IDWriteFactory? textFactory;
    private IDWriteTextFormat? annotationFormat;

    private void DrawAnnotationLabels(double left, double right, double width, double height)
    {
        leftLabels.Clear();
        labelLines.Clear();
        foreach (PlaybackChartViewerMarkAt mark in frame.Marks)
        {
            if (mark.Kind < PlaybackChartViewerMarkKind.Measure || mark.Y < 0 || mark.Y > height
                || (mark.Kind == PlaybackChartViewerMarkKind.Measure && !settings.ShowMeasureNumbers))
            {
                continue;
            }

            if (mark.Kind == PlaybackChartViewerMarkKind.Bpm)
            {
                labelLines.Add(new LabelLine(mark.Y, null, null, mark.Value));
            }
            else
            {
                leftLabels.TryGetValue(mark.Key, out LabelLine line);
                line = mark.Kind switch
                {
                    PlaybackChartViewerMarkKind.Measure => line with { Measure = (int)mark.Value },
                    PlaybackChartViewerMarkKind.Scroll => line with { Scroll = mark.Value },
                    _ => line with { BpmOrStop = mark.Value },
                };
                leftLabels[mark.Key] = line with { Y = mark.Y };
            }
        }

        DrawSide(true, right + 3);
        labelLines.Clear();
        labelLines.AddRange(leftLabels.Values);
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
                labelLines.Sort(static (a, b) => a.Y.CompareTo(b.Y));
                double previous = double.NegativeInfinity;
                foreach (LabelLine line in labelLines)
                {
                    // 重なりは丸める前の位置で判定し、行へ揃えた位置の差でフレームごとに表示を切り替えません。
                    double unaligned = line.Y - LabelGap / 2;
                    if (unaligned - previous < LabelGap)
                    {
                        continue;
                    }

                    previous = unaligned;
                    // 文字は線と同じ物理画素行に揃えて一緒に動かし、譜面の上下端では枠で切ります。
                    double y = PhysicalRow(line.Y) / dpi.DpiScaleY - LabelGap / 2;
                    if (isRight)
                    {
                        DrawLabel(Annotation(PlaybackChartViewerMarkKind.Bpm, line.BpmOrStop.GetValueOrDefault(), BpmColor), edge, y);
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
                        DrawLabel(label, rightEdge, y);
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

        IDWriteTextLayout text = textFactory.CreateTextLayout(value, annotationFormat, 8192, (float)LabelGap);
        try
        {
            return new DrawnLabel(text, text.Metrics.Width, color);
        }
        catch
        {
            text.Dispose();
            throw;
        }
    }

    private void DrawLabel(DrawnLabel label, double x, double y)
        => target.DrawTextLayout(new Vector2((float)x, (float)y), label.Layout, solidBrushes[label.Color]);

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

    private readonly record struct DrawnLabel(IDWriteTextLayout Layout, float Width, int Color);

    private readonly record struct LabelLine(double Y, int? Measure, double? Scroll, double? BpmOrStop);
}
