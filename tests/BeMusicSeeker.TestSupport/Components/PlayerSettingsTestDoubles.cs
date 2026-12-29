using BeMusicSeeker.Models;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>ケースが指定した再生設定をそのまま返します。</summary>
internal sealed class RecordingPlayerSettingsGateway : IPlayerSettingsGateway
{
    private readonly PlayerSettingsSnapshot snapshot;

    internal RecordingPlayerSettingsGateway(PlayerSettingsSnapshot? snapshot = null)
    {
        this.snapshot = snapshot ?? new PlayerSettingsSnapshot(
            AudioDriver.Invalid,
            string.Empty,
            string.Empty,
            SampleRate.AUTO,
            SampleFormat.AUTO,
            0,
            false,
            100);
    }

    public PlayerSettingsSnapshot CaptureSnapshot() => snapshot;
}
