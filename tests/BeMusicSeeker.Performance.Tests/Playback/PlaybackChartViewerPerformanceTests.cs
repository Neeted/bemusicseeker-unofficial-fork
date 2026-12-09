#nullable enable
using System.Diagnostics;
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

/// <summary>同じ座標へ集まる可視打点を増やし、索引準備と最新フレームの抽出を分けて測ります。</summary>
[TestClass]
[DoNotParallelize]
public sealed class PlaybackChartViewerPerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>0倍・逆走・画面をまたぐ保持LNを含み、入力件数と無関係な描画件数を照合します。</summary>
    [TestMethod]
    [TestCategory("Suite.audio")]
    [DataRow(4096)]
    [DataRow(524288)]
    public void ConcentratedVisibleHeadsAndLongBodies_ReportPreparationAndFrameCosts(int generated)
    {
        PlaybackDisplayPoint Point(double beat) => new(beat, TimeSpan.FromSeconds(beat / 2));
        var notes = new PlaybackDisplayNote[generated + 3];
        notes[0] = new PlaybackDisplayNote(2, PlaybackNoteKind.Long, Point(0.1), Point(8));
        notes[1] = new PlaybackDisplayNote(3, PlaybackNoteKind.Normal, Point(0.2), Point(0.2));
        notes[2] = new PlaybackDisplayNote(5, PlaybackNoteKind.Long, Point(0.44), Point(0.46));
        for (int i = 0; i < generated; i++)
        {
            double offset = 0.001 * i / generated;
            PlaybackDisplayPoint point = Point(0.3 + offset);
            notes[i + 3] = i % 2 == 0
                ? new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, point, point)
                : new PlaybackDisplayNote(4, PlaybackNoteKind.Long, Point(0.241 + offset), Point(0.241 + offset + 0.001 / generated));
        }

        var source = new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, notes,
            [new PlaybackMeasureLine(0, Point(0)), new PlaybackMeasureLine(1, Point(6))],
            [new PlaybackDisplayControl(Point(0.25), PlaybackDisplayControlKind.Scroll, 0),
             new PlaybackDisplayControl(Point(0.45), PlaybackDisplayControlKind.Scroll, -1),
             new PlaybackDisplayControl(Point(0.8), PlaybackDisplayControlKind.Scroll, 1)]);
        long start = Stopwatch.GetTimestamp();
        var data = new PlaybackChartViewerData(source);
        TestContext.WriteLine($"notes={notes.Length}, preparationMs={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3}");
        Assert.AreEqual(generated + 3, data.Density.GetColumn(TimeSpan.FromSeconds(4), 0, 4).Total);

        var frame = new PlaybackChartViewerFrame();
        foreach (PlaybackChartViewerMode mode in Enum.GetValues<PlaybackChartViewerMode>())
        {
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
            {
                Mode = mode,
                JudgmentPercent = 75,
                TimePixelsPerSecond = 80,
                BeatPixelsPerBeat = 32,
                // 既存の可視幾何抽出と同じ条件で測定します。
                HighlightHeldLong = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                ShowJudgmentText = false,
                ShowHitGlow = false,
            };
            double[] times = new double[60];
            for (int i = -5; i < times.Length; i++)
            {
                var position = TimeSpan.FromSeconds(i % 2 == 0 ? 0.114 : 0.117);
                start = Stopwatch.GetTimestamp();
                data.Collect(position, 256, 1.25, settings, frame);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.AreEqual(1, frame.Marks.Count(mark => mark.Lane == 1));
                Assert.AreEqual(1, frame.Bodies.Count(body => body.Lane == 2));
                Assert.AreEqual(1, frame.Bodies.Count(body => body.Lane == 4));
                Assert.AreEqual(mode == PlaybackChartViewerMode.Game ? 0 : 1, frame.Bodies.Count(body => body.Lane == 5));
                if (i >= 0)
                {
                    times[i] = elapsed;
                }
            }

            Array.Sort(times);
            double Percentile(double fraction) => times[(int)Math.Ceiling(times.Length * fraction) - 1];
            TestContext.WriteLine($"mode={mode}, p50ms={Percentile(0.50):F3}, p95ms={Percentile(0.95):F3}, "
                + $"p99ms={Percentile(0.99):F3}, maxMs={times[^1]:F3}");
        }
    }
}
