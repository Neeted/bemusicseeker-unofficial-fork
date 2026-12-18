#nullable enable
using System.Diagnostics;
using BeMusicSeeker.Models;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

/// <summary>集中する可視打点や描画範囲外の打点を増やし、索引準備とフレーム抽出を分けて測ります。</summary>
[TestClass]
[DoNotParallelize]
public sealed class PlaybackChartViewerPerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>0倍・逆走・画面をまたぐLNを含み、打点とLN胴を抽出しつつ集中した入力を間引けることを確認して時間と割当を測ります。</summary>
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
            // 同じレーンの頭を0倍区間と逆走区間へ置き、密集する座標自体を非単調にします。
            PlaybackDisplayPoint point = Point((i < generated / 2 ? 0.3 : 0.45) + offset);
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
                TimePixelsPerSecond = 80,
                BeatPixelsPerBeat = 32,
                // 既存の可視幾何抽出と同じ条件で測定します。
                Skin = PlaybackViewerSkin.Default with
                {
                    NoteThickness = 4,
                    LiftDip = 64,
                    HighlightHeldLong = false,
                    ShowHitExplosion = false,
                    ShowKeyBeam = false,
                    ShowJudgmentText = skin,
                    ShowHitGlow = skin,
                },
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
                int heads = frame.Marks.Count(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal);
                Assert.IsTrue(heads > 0 && frame.Bodies.Count > 0, "可視の打点またはLN胴が抽出されていません。");
                Assert.IsTrue(heads + frame.Bodies.Count < generated / 2,
                    "集中した打点やLN胴が入力件数に近いまま描画へ渡されています。");
                if (skin)
                {
                    Assert.IsTrue(frame.Judgments.Any(judgment => judgment.Combo == 1L), "直近の判定が抽出されていません。");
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

    /// <summary>単調な演奏軸で、遠い将来にある上端外の頭を増やし、見える3点を保ったまま準備とフレーム抽出の費用を測ります。</summary>
    [TestMethod]
    [TestCategory("Suite.audio")]
    [DataRow(4096)]
    [DataRow(524288)]
    public void MonotoneHeads_ReportCostsWithDifferentOffscreenCounts(int offscreen)
    {
        var notes = new PlaybackDisplayNote[offscreen + 3];
        notes[0] = Tap(0.25);
        notes[1] = Tap(0.5);
        notes[2] = Tap(0.75);
        for (int i = 0; i < offscreen; i++)
        {
            // 判定線から見える範囲の外側かつ演奏軸の打切り猶予の内側に留めます。
            notes[i + 3] = Tap(4 + 128d * i / offscreen);
        }

        var source = new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, notes, [],
            [new PlaybackDisplayControl(Point(1.125), PlaybackDisplayControlKind.Scroll, 0)]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var data = new PlaybackChartViewerData(source);
        double preparationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long preparationBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.WriteLine($"offscreen={offscreen}, preparationMs={preparationMs:F3}, preparationBytes={preparationBytes}");

        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Mode = PlaybackChartViewerMode.Game,
            GameTravelMilliseconds = 500,
            Skin = PlaybackViewerSkin.Default with { LiftDip = 64, NoteThickness = 4, ShowScroll = false },
        };
        var frame = new PlaybackChartViewerFrame();
        double[] times = new double[128];
        long[] allocated = new long[times.Length];
        for (int i = -8; i < times.Length; i++)
        {
            before = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            data.Collect(TimeSpan.Zero, 256, 1.25, settings, frame);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.HasCount(3, frame.Marks);
            Assert.AreEqual(144, frame.Marks[0].Y, 0.0001);
            Assert.AreEqual(96, frame.Marks[1].Y, 0.0001);
            Assert.AreEqual(48, frame.Marks[2].Y, 0.0001);
            if (i >= 0)
            {
                times[i] = elapsed;
                allocated[i] = bytes;
            }
        }

        Report($"offscreen={offscreen}", times, allocated);

        static PlaybackDisplayNote Tap(double beat)
        {
            PlaybackDisplayPoint point = Point(beat);
            return new PlaybackDisplayNote(1, PlaybackNoteKind.Normal, point, point);
        }

        static PlaybackDisplayPoint Point(double beat) => new(beat, TimeSpan.FromSeconds(beat / 2));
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
            Skin = PlaybackViewerSkin.Default with
            {
                ShowJudgmentText = true,
                ShowHitGlow = true,
                HighlightHeldLong = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
            },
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
            Assert.IsTrue(frame.Marks.Any(mark => mark.Kind == PlaybackChartViewerMarkKind.Normal),
                "直近の打点が抽出されていません。");
            Assert.IsTrue(frame.Judgments.Any(judgment => judgment.Combo == history + 2L),
                "過去の打点を含む直近のコンボが抽出されていません。");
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

    /// <summary>
    /// 曲の長さと配置する注記の数をほぼ同じにし、譲って表示しないSTOPの総数だけを4,096件から524,288件に増やします。
    /// 終端付近での初回の配置、続くフレーム、巻戻し後のフレームの時間と割当を報告し、配置の費用が全注記数に比例しないことを比べます。
    /// </summary>
    [TestMethod]
    [TestCategory("Suite.audio")]
    [DataRow(4096)]
    [DataRow(524288)]
    public void DenseAnnotations_ReportPlacementCostsWithDifferentHiddenCounts(int hidden)
    {
        const double beats = 600;
        var measures = new PlaybackMeasureLine[(int)beats / 4];
        for (int i = 0; i < measures.Length; i++)
        {
            measures[i] = new PlaybackMeasureLine(i, Point(i * 4));
        }

        var controls = new PlaybackDisplayControl[hidden];
        for (int i = 0; i < hidden; i++)
        {
            controls[i] = new PlaybackDisplayControl(Point(beats * i / hidden), PlaybackDisplayControlKind.Stop, 0);
        }

        var data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, [], measures, controls));
        PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with
        {
            Mode = PlaybackChartViewerMode.Beat,
            BeatPixelsPerBeat = 64,
            Skin = PlaybackViewerSkin.Default with { LiftDip = 64 },
        };
        var frame = new PlaybackChartViewerFrame();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        data.Collect(TimeSpan.FromSeconds(beats / 2 - 4), 256, 1.25, settings, frame);
        double firstMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long firstBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(frame.Annotations.Any(row => row.Measure != null), "小節番号が表示されていません。");
        TestContext.WriteLine($"hidden={hidden}, firstPlacementMs={firstMs:F3}, firstPlacementBytes={firstBytes}");

        foreach ((string label, double from) in new[] { ("following", beats / 2 - 3.9), ("rewound", 10.0) })
        {
            double[] times = new double[128];
            long[] allocated = new long[times.Length];
            for (int i = -8; i < times.Length; i++)
            {
                var position = TimeSpan.FromSeconds(from + i * 0.004);
                before = GC.GetAllocatedBytesForCurrentThread();
                start = Stopwatch.GetTimestamp();
                data.Collect(position, 256, 1.25, settings, frame);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.IsTrue(frame.Annotations.Any(row => row.Measure != null), "小節番号が表示されていません。");
                if (i >= 0)
                {
                    times[i] = elapsed;
                    allocated[i] = bytes;
                }
            }

            Report($"hidden={hidden}, frames={label}", times, allocated);
        }

        static PlaybackDisplayPoint Point(double beat) => new(beat, TimeSpan.FromSeconds(beat / 2));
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
