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
        foreach ((PlaybackChartViewerMode mode, bool skin) in new[]
        {
            (PlaybackChartViewerMode.Game, false), (PlaybackChartViewerMode.Time, false),
            (PlaybackChartViewerMode.Beat, false), (PlaybackChartViewerMode.Game, true),
        })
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
                ShowJudgmentText = skin,
                ShowHitGlow = skin,
            };
            var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, settings);
            var layout = new PlaybackChartViewerLanes(placement, settings);
            double[] times = new double[60];
            long[] allocated = new long[times.Length];
            for (int i = -5; i < times.Length; i++)
            {
                var position = TimeSpan.FromSeconds(i % 2 == 0 ? 0.114 : 0.117);
                long before = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                data.Collect(position, 256, 1.25, settings, frame, layout);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.AreEqual(1, frame.Marks.Count(mark => mark.Lane == 1));
                Assert.AreEqual(1, frame.Bodies.Count(body => body.Lane == 2));
                Assert.AreEqual(1, frame.Bodies.Count(body => body.Lane == 4));
                Assert.AreEqual(mode == PlaybackChartViewerMode.Game ? 0 : 1, frame.Bodies.Count(body => body.Lane == 5));
                if (skin)
                {
                    Assert.AreEqual(1L, frame.Judgments.Single().Combo);
                    Assert.AreEqual(2 * position.TotalSeconds, frame.GlowPhase.GetValueOrDefault(-1), 1e-8);
                }

                if (i >= 0)
                {
                    times[i] = elapsed;
                    allocated[i] = bytes;
                }
            }

            Report($"mode={mode}, judgmentAndGlow={skin}", times, allocated);
        }
    }

    /// <summary>同一の可視打点と直近判定を使い、過去の打点が4,096件から524,288件に増えた際のコンボとフレーム抽出時間・割当を比較します。</summary>
    [TestMethod]
    [TestCategory("Suite.audio")]
    [DataRow(4096)]
    [DataRow(524288)]
    public void RecentJudgment_ReportCostsWithDifferentHitHistories(int history)
    {
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            ShowJudgmentText = true,
            ShowHitGlow = true,
            HighlightHeldLong = false,
            ShowHitExplosion = false,
            ShowKeyBeam = false,
        };
        var placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat14, settings);
        var layout = new PlaybackChartViewerLanes(placement, settings);
        var notes = new PlaybackDisplayNote[history + 3];
        for (int i = 0; i < history; i++)
        {
            notes[i] = Tap(i % 2 == 0 ? 1 : 9, (i + 1) * (4d / history));
        }

        notes[history] = Tap(9, 10);
        notes[history + 1] = Tap(1, 10);
        notes[history + 2] = Tap(3, 10.25);
        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat14, 120, 120, notes, [], []));
        var frame = new PlaybackChartViewerFrame();
        double[] times = new double[128];
        long[] allocated = new long[times.Length];
        for (int i = -8; i < times.Length; i++)
        {
            var position = TimeSpan.FromSeconds(10.0625 + (i % 2) * 0.03125);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            data.Collect(position, 256, 1.25, settings, frame, layout);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.HasCount(1, frame.Marks);
            Assert.AreEqual(3, frame.Marks[0].Lane);
            Assert.HasCount(2, frame.Judgments);
            Assert.AreEqual(history + 1L, frame.Judgments[0].Combo);
            Assert.AreEqual(history + 2L, frame.Judgments[1].Combo);
            Assert.AreEqual(2 * (position.TotalSeconds - 10), frame.GlowPhase.GetValueOrDefault(-1), 1e-8);
            if (i >= 0)
            {
                times[i] = elapsed;
                allocated[i] = bytes;
            }
        }

        Report($"history={history}", times, allocated);

        static PlaybackDisplayNote Tap(int lane, double seconds)
        {
            var point = new PlaybackDisplayPoint(2 * seconds, TimeSpan.FromSeconds(seconds));
            return new PlaybackDisplayNote(lane, PlaybackNoteKind.Normal, point, point);
        }
    }

    private void Report(string label, double[] times, long[] allocated)
    {
        Array.Sort(times);
        Array.Sort(allocated);
        int Percentile(double fraction) => (int)Math.Ceiling(times.Length * fraction) - 1;
        TestContext.WriteLine($"{label}, p50ms={times[Percentile(0.50)]:F3}, p95ms={times[Percentile(0.95)]:F3}, "
            + $"p99ms={times[Percentile(0.99)]:F3}, maxMs={times[^1]:F3}, allocatedBytesPerFrame p50={allocated[Percentile(0.50)]}, "
            + $"p95={allocated[Percentile(0.95)]}, max={allocated[^1]}");
    }
}
