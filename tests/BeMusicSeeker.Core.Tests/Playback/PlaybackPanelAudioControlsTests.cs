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
    public async Task VolumeCommitAndShutdownPersistLevelsButDoNotPersistTuning()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.uBMplayVolume), 42),
            (nameof(Settings.InternalPlayerKeyVolume), 58), (nameof(Settings.InternalPlayerBgmVolume), 76));
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(settings, new FakeBmsPlayer());
        Assert.AreEqual((1d, 0d, false), (panel.PlaybackSpeed, panel.PlaybackPitch, panel.LinkSpeedAndPitch));

        panel.KeyVolume = -3;
        panel.PlaybackSpeed = 1.424d;
        panel.PlaybackPitch = 20d;
        Assert.AreEqual((0, 1.4d, 12d), (panel.KeyVolume, panel.PlaybackSpeed, panel.PlaybackPitch));
        panel.PlaybackSpeed = double.NaN;
        Assert.AreEqual(1.4d, panel.PlaybackSpeed);
        Assert.AreEqual(58, TestSettingsFactory.OpenSettings(files.Path).InternalPlayerKeyVolume, "操作中の候補はディスクへ公開しません。");

        Settings concurrent = TestSettingsFactory.OpenSettings(files.Path);
        concurrent.Commit((nameof(Settings.uBMplayVolume), 63));
        panel.CompleteVolumeAdjustment();
        Assert.AreEqual(0, settings.InternalPlayerKeyVolume);
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Settings reopened = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(63, reopened.uBMplayVolume, "変更していないマスターを別の確定値へ戻しません。");
        Assert.AreEqual(0, reopened.InternalPlayerKeyVolume);

        panel.PlayerVolume = 36;
        panel.BgmVolume = 71;
        Assert.AreEqual(76, TestSettingsFactory.OpenSettings(files.Path).InternalPlayerBgmVolume);
        panel.BeginShutdown();
        panel.BgmVolume = 20;
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        PlaybackPanelViewModel restarted = PlaybackPanelTestSupport.CreatePanel(TestSettingsFactory.OpenSettings(files.Path), new FakeBmsPlayer());
        Assert.AreEqual((36, 0, 71), (restarted.PlayerVolume, restarted.KeyVolume, restarted.BgmVolume));
        Assert.AreEqual((1d, 0d, false), (restarted.PlaybackSpeed, restarted.PlaybackPitch, restarted.LinkSpeedAndPitch));
    }

    /// <summary>連動時は操作した側の刻みと相手側の精度を保ち、各変更通知が同じ実効値の組を公開します。</summary>
    [TestMethod]
    public void LinkedSpeedAndPitchUsesOnlyTheEditedControlSteps()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(settings, new FakeBmsPlayer());
        panel.PlaybackSpeed = 1.05d;
        panel.PlaybackPitch = -4d;
        var changes = new List<(string? Property, double Speed, double Pitch, bool Link)>();
        panel.PropertyChanged += (_, args) => changes.Add((args.PropertyName, panel.PlaybackSpeed, panel.PlaybackPitch, panel.LinkSpeedAndPitch));

        panel.LinkSpeedAndPitch = true;
        AssertTuning(1.05d, 0.8446719346967759d, true, nameof(panel.PlaybackPitch), nameof(panel.LinkSpeedAndPitch));

        panel.PlaybackSpeed = 1.11d;
        AssertTuning(1.10d, 1.6500422849992202d, true, nameof(panel.PlaybackSpeed), nameof(panel.PlaybackPitch));

        panel.PlaybackPitch = 0.8d;
        AssertTuning(1.0594630943592953d, 1d, true, nameof(panel.PlaybackSpeed), nameof(panel.PlaybackPitch));

        panel.PlaybackSpeed = 2.5d;
        AssertTuning(2d, 12d, true, nameof(panel.PlaybackSpeed), nameof(panel.PlaybackPitch));
        panel.PlaybackPitch = -13d;
        AssertTuning(0.5d, -12d, true, nameof(panel.PlaybackSpeed), nameof(panel.PlaybackPitch));

        panel.PlaybackSpeed = 1.10d;
        AssertTuning(1.10d, 1.6500422849992202d, true, nameof(panel.PlaybackSpeed), nameof(panel.PlaybackPitch));
        panel.LinkSpeedAndPitch = false;
        AssertTuning(1.10d, 1.6500422849992202d, false, nameof(panel.LinkSpeedAndPitch));

        panel.PlaybackSpeed = 1.24d;
        AssertTuning(1.25d, 1.6500422849992202d, false, nameof(panel.PlaybackSpeed));

        void AssertTuning(double speed, double pitch, bool link, params string[] properties)
        {
            Assert.AreEqual(speed, panel.PlaybackSpeed, 1e-12);
            Assert.AreEqual(pitch, panel.PlaybackPitch, 1e-12);
            Assert.AreEqual(link, panel.LinkSpeedAndPitch);
            foreach (string property in properties)
            {
                Assert.IsTrue(changes.Any(change => change.Property == property), property);
            }
            foreach ((string? Property, double Speed, double Pitch, bool Link) change in changes)
            {
                Assert.AreEqual(speed, change.Speed, 1e-12, change.Property);
                Assert.AreEqual(pitch, change.Pitch, 1e-12, change.Property);
                Assert.AreEqual(link, change.Link, change.Property);
            }
            changes.Clear();
        }
    }

    /// <summary>連動の設定だけが再読込み後も残り、速度・音程は起動時の値に戻ります。別に確定した音量と操作中の候補にも影響しません。</summary>
    [TestMethod]
    public async Task LinkSettingSurvivesReopenAndPersistsIndependently()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.InternalPlayerKeyVolume), 58));
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(settings, new FakeBmsPlayer());
        Assert.IsFalse(panel.LinkSpeedAndPitch);
        panel.KeyVolume = 63;
        panel.PlaybackSpeed = 1.10d;

        TestSettingsFactory.OpenSettings(files.Path).Commit((nameof(Settings.uBMplayVolume), 72));
        panel.LinkSpeedAndPitch = true;
        Assert.IsTrue(await settings.Deferred.FlushAsync());

        Settings reopened = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual((72, 58), (reopened.uBMplayVolume, reopened.InternalPlayerKeyVolume));
        Assert.AreEqual(63, panel.KeyVolume);
        PlaybackPanelViewModel restarted = PlaybackPanelTestSupport.CreatePanel(reopened, new FakeBmsPlayer());
        Assert.AreEqual((1d, 0d, true), (restarted.PlaybackSpeed, restarted.PlaybackPitch, restarted.LinkSpeedAndPitch));
        restarted.LinkSpeedAndPitch = false;
        Assert.IsTrue(await reopened.Deferred.FlushAsync());
        Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).InternalPlayerLinkSpeedAndPitch);
    }

    /// <summary>連動を有効にした後に媒体保存が失敗しても実効値を維持し、再試行後に確定した設定を復元します。</summary>
    [TestMethod]
    public async Task LinkSettingSaveFailureKeepsAppliedTuningAndCanRetry()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.InternalPlayerKeyVolume), 58));
        byte[] before = File.ReadAllBytes(files.Path);
        PlaybackPanelViewModel panel = PlaybackPanelTestSupport.CreatePanel(settings, new FakeBmsPlayer());
        panel.PlaybackSpeed = 1.10d;
        panel.PlaybackPitch = -4d;

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        try
        {
            panel.LinkSpeedAndPitch = true;
            Assert.IsFalse(await settings.Deferred.FlushAsync());
            Assert.IsTrue(settings.Deferred.HasFailure);
            Assert.IsTrue(panel.LinkSpeedAndPitch);
            Assert.AreEqual(1.10d, panel.PlaybackSpeed);
            Assert.AreEqual(1.6500422849992202d, panel.PlaybackPitch, 1e-12);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        }
        finally { File.SetAttributes(files.Path, FileAttributes.Normal); }

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).InternalPlayerLinkSpeedAndPitch);
    }

    /// <summary>操作終端で確定した3音量を実保存の失敗後も使用し、媒体を復旧すれば同じ設定を再試行できます。</summary>
    [TestMethod]
    public async Task VolumeSaveFailureKeepsAppliedLevelsAndCanRetry()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Commit((nameof(Settings.uBMplayVolume), 47),
            (nameof(Settings.InternalPlayerKeyVolume), 56), (nameof(Settings.InternalPlayerBgmVolume), 74));
        byte[] before = File.ReadAllBytes(files.Path);
        var events = new List<string>();
        var runtime = new AudioContractFixture.RecordingAudioPlaybackRuntime(events);
        var player = new InternalBMSAutoPlayerSoundOnly(new SettingsPlayerSettingsGateway(() => settings), runtime);
        var panel = new PlaybackPanelViewModel(player, new ImmediatePlaybackUiDispatcher(),
            new MainChartListPlaybackQueue(new MainChartListViewModel()), new SettingsPlaybackSettingsStore(() => settings),
            new FakePlaybackDialogService(), _ => Assert.Fail("再生失敗"), new ChartFileOperationSynchronizer());
        panel.PlayerVolume = 29;
        panel.KeyVolume = 60;
        panel.BgmVolume = 50;
        Assert.AreEqual("volume:29", events.Last());

        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        try
        {
            panel.CompleteVolumeAdjustment();
            Assert.IsFalse(await settings.Deferred.FlushAsync());
            Assert.IsTrue(settings.Deferred.HasFailure);
            Assert.AreEqual((29, 60, 50), (panel.PlayerVolume, panel.KeyVolume, panel.BgmVolume));
            Assert.AreEqual("volume:29", events.Last());
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        }
        finally { File.SetAttributes(files.Path, FileAttributes.Normal); }

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Settings reopened = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual((29, 60, 50), (reopened.uBMplayVolume, reopened.InternalPlayerKeyVolume, reopened.InternalPlayerBgmVolume));
    }
}
