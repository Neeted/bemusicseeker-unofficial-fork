using BeMusicSeeker.Models;
using Ribbit.BMS;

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
