using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaybackPanelTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackPanelAudioControlsTests
{
    /// <summary>実設定へ変更した音量だけを確定し、終了時の候補も引き継ぎます。新しいパネルは速度と音程を既定値から開始します。</summary>
    [TestMethod]
    public void VolumeCommitAndShutdownPersistLevelsButDoNotPersistTuning()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.uBMplayVolume), 42),
            (nameof(Settings.InternalPlayerKeyVolume), 58), (nameof(Settings.InternalPlayerBgmVolume), 76));
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(settings, new FakeBmsPlayer());
        (double PlaybackSpeed, int PlaybackPitch) initialTuning = (panel.PlaybackSpeed, panel.PlaybackPitch);
        (double speedInput, double expectedSpeed) = initialTuning.PlaybackSpeed == 1.4d ? (0.824d, 0.8d) : (1.424d, 1.4d);
        (int pitchInput, int expectedPitch) = initialTuning.PlaybackPitch == 12 ? (-20, -12) : (20, 12);

        panel.KeyVolume = -3;
        panel.PlaybackSpeed = speedInput;
        panel.PlaybackPitch = pitchInput;
        Assert.AreEqual((0, expectedSpeed, expectedPitch), (panel.KeyVolume, panel.PlaybackSpeed, panel.PlaybackPitch));
        panel.PlaybackSpeed = double.NaN;
        Assert.AreEqual(expectedSpeed, panel.PlaybackSpeed);
        Assert.AreEqual(58, TestSettingsFactory.OpenSettings(files.Path).InternalPlayerKeyVolume, "操作中の候補はディスクへ公開しません。");

        Settings concurrent = TestSettingsFactory.OpenSettings(files.Path);
        concurrent.Commit((nameof(Settings.uBMplayVolume), 63));
        panel.CompleteVolumeAdjustment();
        Settings reopened = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(63, reopened.uBMplayVolume, "変更していないマスターを別の確定値へ戻しません。");
        Assert.AreEqual(0, reopened.InternalPlayerKeyVolume);

        panel.PlayerVolume = 36;
        panel.BgmVolume = 71;
        Assert.AreEqual(76, TestSettingsFactory.OpenSettings(files.Path).InternalPlayerBgmVolume);
        panel.BeginShutdown();
        panel.BgmVolume = 20;
        PlaybackPanelViewModel restarted = PlaybackPanelTestSupport.CreatePanel(TestSettingsFactory.OpenSettings(files.Path), new FakeBmsPlayer());
        Assert.AreEqual((36, 0, 71), (restarted.PlayerVolume, restarted.KeyVolume, restarted.BgmVolume));
        Assert.AreEqual(initialTuning, (restarted.PlaybackSpeed, restarted.PlaybackPitch));
    }

    /// <summary>実保存が失敗すると、3音量の候補を捨てて確定値を通知し、マスターを現在の内蔵ランタイムへ再適用します。</summary>
    [TestMethod]
    public void SaveFailureDiscardsAllVolumePreviewsAndRestoresBindings()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.uBMplayVolume), 47),
            (nameof(Settings.InternalPlayerKeyVolume), 56), (nameof(Settings.InternalPlayerBgmVolume), 74));
        byte[] before = File.ReadAllBytes(files.Path);
        var events = new List<string>();
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime(events);
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), runtime);
        Exception? reported = null;
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(new MainChartListViewModel()), new SettingsPlaybackSettingsStore(() => settings),
            new PlaybackPanelTestSupport.FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"),
            new ChartFileOperationSynchronizer(), reportSettingsSaveFailure: error => reported = error);
        panel.PlayerVolume = 29;
        panel.KeyVolume = 60;
        panel.BgmVolume = 50;
        Assert.AreEqual("volume:29", events.Last());
        var restored = new HashSet<string?>();
        panel.PropertyChanged += (_, args) => restored.Add(args.PropertyName);

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        panel.CompleteVolumeAdjustment();
        Assert.IsInstanceOfType<PortableSettingsException>(reported);
        Assert.AreEqual((47, 56, 74), (panel.PlayerVolume, panel.KeyVolume, panel.BgmVolume));
        Assert.IsTrue(restored.IsSupersetOf([
            nameof(PlaybackPanelViewModel.PlayerVolume), nameof(PlaybackPanelViewModel.KeyVolume), nameof(PlaybackPanelViewModel.BgmVolume)]));
        Assert.AreEqual("volume:47", events.Last());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));

        reported = null;
        panel.CompleteVolumeAdjustment();
        Assert.IsNull(reported, "重複する終端では捨てた候補を再保存しません。");
    }
}
