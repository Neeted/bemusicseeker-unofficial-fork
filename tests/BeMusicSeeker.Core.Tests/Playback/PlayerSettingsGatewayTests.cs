using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlayerSettingsGatewayTests
{
    private readonly BeMusicSeeker.Properties.Settings testSettings = TestSettingsFactory.CreateIsolatedSettings();
    /// <summary>
    /// 保証：旧DirectSound設定を再生要求へ変換し、捕捉後の音質・並列数変更に影響されず、保存側のドライバー・機器・利用者値は書き換えない。
    /// </summary>
    [TestMethod]
    public void GatewayCapturesRequestedAudioSettingsWithoutNegotiatedWriteBack()
    {
        Settings settings = testSettings;
        BassAudioPlayer.DeviceDriver originalDriver = settings.PlayerDriver;
        string originalDevice = settings.PlayerDevice;
        string originalDeviceName = settings.PlayerDeviceName;
        SampleRate originalRate = settings.PlayerSampleRate;
        SampleFormat originalFormat = settings.PlayerFormat;
        int originalResamplingQuality = settings.PlayerResamplingQuality;
        int originalMixerThreadCount = settings.PlayerMixerThreadCount;
        int originalVolume = settings.uBMplayVolume;
        try
        {
            settings.PlayerDriver = Ribbit.Media.BassAudioPlayer.DeviceDriver.DIRECT_SOUND;
            settings.PlayerDevice = "device-before";
            settings.PlayerDeviceName = "Device before";
            settings.PlayerSampleRate = SampleRate.SAMPLE_RATE_44100Hz;
            settings.PlayerFormat = SampleFormat.SAMPLE_INT_16BIT;
            settings.PlayerResamplingQuality = 2;
            settings.PlayerMixerThreadCount = 3;
            settings.uBMplayVolume = 37;

            var gateway = new SettingsPlayerSettingsGateway(() => settings);
            PlayerSettingsSnapshot snapshot = gateway.CaptureSnapshot();
            settings.PlayerResamplingQuality = 4;
            settings.PlayerMixerThreadCount = 1;

            Assert.AreEqual(AudioDriver.WasapiShared, snapshot.PlayerDriver);
            Assert.IsNull(snapshot.PlayerDevice);
            Assert.IsNull(snapshot.PlayerDeviceName);
            Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, snapshot.PlayerSampleRate);
            Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, snapshot.PlayerFormat);
            Assert.AreEqual(2, snapshot.SampleRateConversionQuality);
            Assert.AreEqual(3, snapshot.PlayerMixerThreadCount);
            Assert.AreEqual(2, snapshot.AudioOutputRequest.SampleRateConversionQuality);
            Assert.AreEqual(3, snapshot.AudioOutputRequest.PlayerMixerThreadCount);
            Assert.AreEqual(37, snapshot.PlayerVolume);

            Assert.AreEqual(Ribbit.Media.BassAudioPlayer.DeviceDriver.DIRECT_SOUND, settings.PlayerDriver);
            Assert.AreEqual("device-before", settings.PlayerDevice);
            Assert.AreEqual("Device before", settings.PlayerDeviceName);
            Assert.AreEqual(SampleRate.SAMPLE_RATE_44100Hz, settings.PlayerSampleRate);
            Assert.AreEqual(SampleFormat.SAMPLE_INT_16BIT, settings.PlayerFormat);
            Assert.AreEqual(4, settings.PlayerResamplingQuality);
            Assert.AreEqual(1, settings.PlayerMixerThreadCount);
        }
        finally
        {
            settings.PlayerDriver = originalDriver;
            settings.PlayerDevice = originalDevice;
            settings.PlayerDeviceName = originalDeviceName;
            settings.PlayerSampleRate = originalRate;
            settings.PlayerFormat = originalFormat;
            settings.PlayerResamplingQuality = originalResamplingQuality;
            settings.PlayerMixerThreadCount = originalMixerThreadCount;
            settings.uBMplayVolume = originalVolume;
        }
    }
}
