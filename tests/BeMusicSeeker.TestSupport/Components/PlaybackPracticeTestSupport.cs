using System.Diagnostics;
using BeMusicSeeker.Models;
using Ribbit.BMS;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実内蔵アダプターと譜面・制御時計を使い、音声出力を端点と小節の画面検証から外します。</summary>
internal static class PlaybackPracticeTestSupport
{
    /// <summary>実解析した譜面を使い、指定した通知まで出力準備を待つ内蔵アダプターです。</summary>
    internal static InternalBMSAutoPlayerSoundOnly CreatePlayer(Func<Task>? outputReady = null)
    {
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime([])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = outputReady
        };
        return new InternalBMSAutoPlayerSoundOnly(new RecordingPlayerSettingsGateway(), runtime,
            autoPlayerFactory: path => new PracticePlayer(PlaybackChart.Load(path)));
    }

    /// <summary>実シークの座標と時刻を比較するため、自然経過で進まない時計を使う内蔵アダプターです。</summary>
    internal static (InternalBMSAutoPlayerSoundOnly Player, SeekClockPlayer Clock) CreateSeekPlayer(
        string path, Func<Task>? outputReady = null, Action? beforeReady = null, List<string>? audioEvents = null)
    {
        var clock = new SeekClockPlayer(PlaybackChart.Load(path), beforeReady);
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime(audioEvents ?? [])
        {
            InitializeResult = AudioContractFixture.CreatePlaybackInitializationResult(),
            OutputReady = outputReady
        };
        var player = new InternalBMSAutoPlayerSoundOnly(new RecordingPlayerSettingsGateway(), runtime, autoPlayerFactory: _ => clock);
        return (player, clock);
    }

    /// <summary>曲内時刻は実シークで変更し、検証中に進行した実時間の誤差を入れません。</summary>
    internal sealed class SeekClockPlayer(PlaybackChart chart, Action? beforeReady)
        : BMSAutoPlayer(chart, new BassMixerSourceNativeBoundary(), () => 0L)
    {
        /// <summary>同じ演奏の開始操作が重複しないことを観測します。</summary>
        internal int Starts { get; private set; }

        /// <summary>エンジンへ実際に届いた一時停止・再開の回数です。</summary>
        internal int PauseToggles { get; private set; }

        /// <inheritdoc/>
        public override void LoadResources() => Duration = TimeSpan.FromSeconds(120);

        /// <inheritdoc/>
        public override void Pause()
        {
            lock (playbackControlSync)
            {
                PauseToggles++;
                base.Pause();
            }
        }

        /// <inheritdoc/>
        protected override void OnPlaybackStarting()
        {
            Starts++;
            beforeReady?.Invoke();
        }

        /// <inheritdoc/>
        protected override void OnPlaybackTick(TimeSpan playbackTime) { }

        /// <inheritdoc/>
        protected override void OnPlaybackStopping() { }
    }

    private sealed class PracticePlayer(PlaybackChart chart) : BMSAutoPlayer(chart)
    {
        /// <inheritdoc/>
        public override void LoadResources() => Duration = Chart.Duration;

        /// <inheritdoc/>
        protected override void OnPlaybackStarting() { }

        /// <inheritdoc/>
        protected override void OnPlaybackTick(TimeSpan playbackTime) { }

        /// <inheritdoc/>
        protected override void OnPlaybackStopping() { }
    }
}


/// <summary>実再生時計に与える単調なStopwatch tickを、制御tickと独立に進めます。</summary>
internal sealed class ManualPlaybackTimestamp
{
    private long timestamp;

    /// <summary>現在設定されている単調時刻を取得します。</summary>
    internal long Read() => Interlocked.Read(ref timestamp);

    /// <summary>検証で指定した経過時間に相当するStopwatch tickを加えます。</summary>
    internal void Advance(TimeSpan elapsed) =>
        Interlocked.Add(ref timestamp, (long)decimal.Round((decimal)elapsed.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond));
}
