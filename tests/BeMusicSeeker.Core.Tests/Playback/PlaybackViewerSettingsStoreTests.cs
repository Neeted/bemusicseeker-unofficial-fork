using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackViewerSettingsStoreTests
{
    /// <summary>譜面の寸法・注記と3方式の独立した速度を、一件の表示設定として新しい設定インスタンスから復元します。他の再生設定への上書きを検出します。</summary>
    [TestMethod]
    public void ViewerSettingsRoundTripPreservesAllModesAndOtherPlaybackSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        Settings settings = TestSettingsFactory.OpenSettings(path);
        settings.uBMplayVolume = 29;
        settings.PlayerPanelState = PlayerPanelState.TITLE_SMALL | PlayerPanelState.BMS_PLAYER;
        settings.Save();

        var store = new SettingsPlaybackSettingsStore(() => settings);
        Assert.AreEqual(PlaybackViewerPreferences.Default, store.LoadViewerPreferences());
        var requested = new PlaybackViewerPreferences
        {
            UseDensity = true,
            Chart = new PlaybackChartViewerSettings
            {
                Mode = PlaybackChartViewerMode.Beat,
                KeyWidth = 13.5,
                ScratchWidth = 29.25,
                NoteWidthPercent = 85,
                NoteThickness = 3.25,
                LaneLineThickness = 0.5,
                MeasureLineThickness = 1.5,
                EventLineThickness = 2.5,
                JudgmentLineThickness = 3.5,
                ViewHeight = 501.5,
                JudgmentPercent = 83.5,
                GameTravelMilliseconds = 123.25,
                TimePixelsPerSecond = 176.5,
                BeatPixelsPerBeat = 65.75,
                ShowMeasureNumbers = false,
                ShowBpm = false,
                ShowScroll = false,
                ShowStop = false,
                ShowInvisible = true,
            },
        };

        store.CommitViewerPreferences(requested);
        Settings fresh = TestSettingsFactory.OpenSettings(path);
        var freshStore = new SettingsPlaybackSettingsStore(() => fresh);
        Assert.AreEqual(requested, freshStore.LoadViewerPreferences());
        Assert.AreEqual(29, fresh.uBMplayVolume);
        Assert.AreEqual(PlayerPanelState.TITLE_SMALL | PlayerPanelState.BMS_PLAYER, fresh.PlayerPanelState);
    }
}
