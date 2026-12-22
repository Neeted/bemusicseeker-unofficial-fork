using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlayerSettingsGatewayTests
{
    // PORTABLE-SETTINGS-FAILURE-20260905 P08d: stop capture is memory-only, including no Save request.
    /// <summary>
    /// 保証：停止時のウィンドウ配置をメモリへ反映しても保存イベントもディスク書込みも起こさず、保存済み配置を維持する。
    /// </summary>
    [TestMethod]
    public void CapturedPlacementUpdatesMemoryWithoutRequestingOrWritingSettingsSave()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string directory = workspace.RootDirectory;
        System.IO.Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory, "user.config");

        Settings settings = TestSettingsFactory.OpenSettings(path);
        var first = new WindowPlacement(0, 1, 0, 0, 0, 0, 10, 20, 810, 620);
        var captured = new WindowPlacement(0, 1, 0, 0, 0, 0, 30, 40, 830, 640);
        settings.LR2bodyWindowPlacement = BeMusicSeeker.Models.Utils.Win32WindowPlacementAdapter.ToNative(first);
        settings.Save();
        byte[] before = System.IO.File.ReadAllBytes(path);
        int saves = 0;
        settings.SettingsSaving += (_, _) => saves++;

        new SettingsPlayerSettingsGateway(() => settings).UpdateWindowPlacement(captured);

        Assert.AreEqual(0, saves);
        Assert.AreEqual(Win32WindowPlacementAdapter.ToNative(captured), settings.LR2bodyWindowPlacement);
        CollectionAssert.AreEqual(before, System.IO.File.ReadAllBytes(path));
        Assert.AreEqual(Win32WindowPlacementAdapter.ToNative(first), TestSettingsFactory.OpenSettings(path).LR2bodyWindowPlacement);

    }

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
        System.Windows.Point originalResolution = settings.LR2bodyResolution;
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
            settings.LR2bodyResolution = new System.Windows.Point(1234.5, 678.25);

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
            Assert.AreEqual(1234.5, snapshot.LR2bodyResolution.Width);
            Assert.AreEqual(678.25, snapshot.LR2bodyResolution.Height);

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
            settings.LR2bodyResolution = originalResolution;
        }
    }

    /// <summary>
    /// 旧 user.config に保存された小数の座標を再生開始時に読み取り、幅と高さの順番と精度を保ちます。
    /// </summary>
    [TestMethod]
    public void GatewayReadsFractionalResolutionFromExistingConfig()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, """
            <configuration>
              <userSettings>
                <BeMusicSeeker.Properties.Settings>
                  <setting name="LR2bodyResolution" serializeAs="String"><value>1111.5,777.25</value></setting>
                </BeMusicSeeker.Properties.Settings>
              </userSettings>
            </configuration>
            """);
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);

        PlayerResolution captured = new SettingsPlayerSettingsGateway(() => settings).CaptureSnapshot().LR2bodyResolution;

        Assert.AreEqual(new PlayerResolution(1111.5, 777.25), captured);
    }
}
