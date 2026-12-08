using System.Diagnostics;
using System.IO;
using System.Text;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

/// <summary>同じ長音を復元するシークの前に置く可視打点だけを増やして測ります。</summary>
[TestClass]
[DoNotParallelize]
public sealed class BmsPlayerSeekPerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>曲の前半に集中した可視打点をまたぐ前進と、後半の二地点へのシークを、表示更新・音声予約・一時停止中の全操作で測ります。</summary>
    /// <remarks>無音デバイスと実PCMを使用します。各シーク先でコンボと密度を確認し、前半の件数を変えても同じ長音が残る条件で比較します。</remarks>
    [TestMethod]
    [TestCategory("Suite.audio")]
    [DataRow(1024)]
    [DataRow(65536)]
    public async Task VisibleNoteHistory_ReportsForwardAndSeekCosts(int notesPerMeasure)
    {
        const int measures = 8;
        const int rate = 48000;
        const int repetitions = 40;
        using var directory = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var shortWave = AudioMixerSignalFixture.TemporaryFloatWave.Create(rate, 1, _ => 0.125f);
        using var music = AudioMixerSignalFixture.TemporaryFloatWave.Create(rate, rate * 16, _ => 0.0625f);
        File.Copy(shortWave.Path, directory.GetPath("short.wav"));
        File.Copy(music.Path, directory.GetPath("music.wav"));
        string chartPath = directory.GetPath("visible-history.bms");
        var chart = new StringBuilder("#PLAYER 1\n#TITLE visible history\n#BPM 240\n#WAV01 short.wav\n#WAV02 short.wav\n#WAV03 music.wav\n#00001:03\n");
        string line = string.Concat(Enumerable.Repeat("0102", notesPerMeasure / 2));
        for (int measure = 0; measure < measures; measure++)
        {
            chart.Append('#').Append(measure.ToString("D3")).Append("11:").AppendLine(line);
        }
        File.WriteAllText(chartPath, chart.ToString(), Encoding.ASCII);
        using var graph = AudioMixerSignalFixture.NativeAudioGraph.Start(rate);
        long start = Stopwatch.GetTimestamp();
        using var player = new SeekPlayer(new BMSFile(chartPath));
        player.LoadResources();
        TimeSpan preparation = Stopwatch.GetElapsedTime(start);
        int expectedCombo = measures * notesPerMeasure;
        Assert.AreEqual(expectedCombo + 1, player.AudioSchedule.Events.Count);
        var first = TimeSpan.FromSeconds(10);
        var second = TimeSpan.FromSeconds(14);
        double[] forward = new double[repetitions];
        double[] display = new double[repetitions];
        double[] audio = new double[repetitions];
        double[] pausedSeek = new double[repetitions];
        for (int i = -1; i < repetitions; i++)
        {
            player.CurrentTime = TimeSpan.Zero;
            start = Stopwatch.GetTimestamp();
            player.Advance(first);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            if (i >= 0)
            {
                forward[i] = elapsed.TotalMilliseconds;
            }

            CheckPosition(player, first, expectedCombo);

            TimeSpan position = i % 2 == 0 ? first : second;
            start = Stopwatch.GetTimestamp();
            player.CurrentTime = position;
            elapsed = Stopwatch.GetElapsedTime(start);
            if (i >= 0)
            {
                display[i] = elapsed.TotalMilliseconds;
            }

            CheckPosition(player, position, expectedCombo);

            start = Stopwatch.GetTimestamp();
            using var segment = new BmsRealtimeAudioScheduler(player.AudioSchedule, player.AudioResourcesByIndex,
                player.ResourceSession, new BassMixerSourceNativeBoundary(), player.Duration,
                (long)position.TotalSeconds * rate, 1f, i + 1, directVoices: player.DirectVoices);
            elapsed = Stopwatch.GetElapsedTime(start);
            if (i >= 0)
            {
                audio[i] = elapsed.TotalMilliseconds;
            }
        }

        Task playback = player.Start();
        TimeSpan stopTime;
        try
        {
            player.Pause();
            Assert.AreEqual(PlayState.Paused, player.PlayState);
            for (int i = -1; i < repetitions; i++)
            {
                TimeSpan position = i % 2 == 0 ? first : second;
                start = Stopwatch.GetTimestamp();
                player.CurrentTime = position;
                TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
                if (i >= 0)
                {
                    pausedSeek[i] = elapsed.TotalMilliseconds;
                }

                CheckPosition(player, position, expectedCombo);
            }
            Assert.IsFalse(player.ResourceSession.HasCallbackOutputFailure);
        }
        finally
        {
            start = Stopwatch.GetTimestamp();
            player.Stop();
            stopTime = Stopwatch.GetElapsedTime(start);
            try { await playback; }
            catch (OperationCanceledException) { }
        }

        Assert.AreEqual(PlayState.Stopped, player.PlayState);
        using var process = Process.GetCurrentProcess();
        TestContext.WriteLine($"notes={expectedCombo}, preparationMs={preparation.TotalMilliseconds:F3}, "
            + $"forward={Distribution(forward)}, displaySeek={Distribution(display)}, "
            + $"audioSegment={Distribution(audio)}, pausedSeek={Distribution(pausedSeek)}, "
            + $"stopMs={stopTime.TotalMilliseconds:F3}, processPeakWorkingSetMiB={process.PeakWorkingSet64 / 1048576d:F1}");
    }

    private static void CheckPosition(SeekPlayer player, TimeSpan position, int expectedCombo)
    {
        Assert.AreEqual(position, player.CurrentTime);
        Assert.AreEqual(expectedCombo, player.Combo);
        Assert.AreEqual(0d, player.NoteDensity);
    }

    private static string Distribution(double[] milliseconds)
    {
        Array.Sort(milliseconds);
        double Percentile(double fraction) => milliseconds[(int)Math.Ceiling(milliseconds.Length * fraction) - 1];
        return $"p50/p95/p99/max(ms)={Percentile(0.50):F3}/{Percentile(0.95):F3}/{Percentile(0.99):F3}/{milliseconds[^1]:F3}";
    }

    private sealed class SeekPlayer(BMSFile bms) : BMSAutoPlayer(bms)
    {
        internal void Advance(TimeSpan position) => ForwardTo(position);
    }
}
