using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackViewerSettingsStoreTests
{
    /// <summary>
    /// 譜面の寸法・注記、3方式の速度とBGAの明示的なオフを保存し、新しい設定インスタンスから復元します。
    /// BGAと密度の項目がない旧設定は表示を既定のオンとし、明示保存した密度と他の再生設定を保ちます。
    /// </summary>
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
        PlaybackViewerPreferences initial = store.LoadViewerPreferences();
        Assert.AreEqual(PlaybackViewerPreferences.Default, initial);
        Assert.IsTrue(initial.ShowBga);
        Assert.IsTrue(initial.UseDensity);
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"Chart":{"KeyWidth":15,"ScratchWidth":30,"JudgmentPercent":75,"TimePixelsPerSecond":80}}
            """));
        Settings legacy = TestSettingsFactory.OpenSettings(path);
        PlaybackViewerPreferences legacyPreferences = new SettingsPlaybackSettingsStore(() => legacy).LoadViewerPreferences();
        Assert.IsTrue(legacyPreferences.UseDensity);
        Assert.IsTrue(legacyPreferences.ShowBga);
        Assert.IsTrue(legacyPreferences.ShowSpeedLines);
        Assert.IsFalse(legacyPreferences.WidescreenBga || legacyPreferences.SwapBga);
        Assert.AreEqual(50d, legacyPreferences.OuterBackgroundTransparency);
        Assert.AreEqual(BmsPlaybackTimingMode.Standard, store.BmsTimingMode);
        Assert.AreEqual(15d, legacyPreferences.Chart.KeyWidth);
        Assert.AreEqual(17d, legacyPreferences.Chart.BlackKeyWidth);
        Assert.AreEqual(30d, legacyPreferences.Chart.ScratchWidth);
        Assert.AreEqual(75d, legacyPreferences.Chart.JudgmentPercent);
        Assert.AreEqual(80d, legacyPreferences.Chart.TimePixelsPerSecond);
        Assert.AreEqual(PlaybackChartViewerReferenceBpm.Main, legacyPreferences.Chart.ReferenceBpm);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, legacyPreferences.Chart.Left.Arrangement);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, legacyPreferences.Chart.Right.Arrangement);
        Assert.AreEqual("1234567", legacyPreferences.Chart.Left.Sequence(7));
        Assert.IsFalse(legacyPreferences.Chart.ScratchOnRight || legacyPreferences.Chart.FlipDouble);
        Assert.IsTrue(legacyPreferences.Chart.HighlightHeldLong && legacyPreferences.Chart.ShowHitExplosion && legacyPreferences.Chart.ShowKeyBeam);
        Assert.IsFalse(legacyPreferences.Chart.ShowJudgmentText || legacyPreferences.Chart.ShowHitGlow);
        Assert.AreEqual(42d, legacyPreferences.Chart.BeatDoubleGap);
        Assert.AreEqual(100d, legacyPreferences.Chart.BombDiameter);
        Assert.AreEqual(255d, legacyPreferences.Chart.KeyBeamLength);
        Assert.AreEqual(0d, legacyPreferences.Chart.JudgmentOffsetY);
        Assert.AreEqual(100d, legacyPreferences.Chart.JudgmentScalePercent);
        Assert.AreEqual(22d, initial.Chart.KeyWidth);
        Assert.AreEqual(41d, initial.Chart.ScratchWidth);
        Assert.AreEqual(321d, initial.Chart.ViewHeight);
        Assert.AreEqual(100d, initial.Chart.JudgmentPercent);
        Assert.AreEqual(256d, initial.Chart.TimePixelsPerSecond);
        Assert.AreEqual(64d, initial.Chart.BeatPixelsPerBeat);
        Assert.AreEqual(2d, initial.Chart.LaneLineThickness);
        Assert.AreEqual(4d, initial.Chart.JudgmentLineThickness);

        var requested = new PlaybackViewerPreferences
        {
            UseDensity = true,
            ShowBga = false,
            WidescreenBga = true,
            SwapBga = true,
            ShowSpeedLines = false,
            OuterBackgroundTransparency = 74,
            Chart = new PlaybackChartViewerSettings
            {
                Mode = PlaybackChartViewerMode.Beat,
                KeyWidth = 13.5,
                BlackKeyWidth = 14.5,
                ScratchWidth = 29.25,
                NoteWidthPercent = 85,
                NoteThickness = 3.25,
                LaneLineThickness = 0.5,
                BeatDoubleGap = 0,
                BombDiameter = 512,
                KeyBeamLength = 1,
                JudgmentOffsetY = -1080,
                JudgmentScalePercent = 400,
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
                ReferenceBpm = PlaybackChartViewerReferenceBpm.Maximum,
                Left = new()
                {
                    Arrangement = PlaybackChartViewerArrangement.Numeric,
                    Keys5 = "24135",
                    Keys7 = "1357246",
                    Keys9 = "135792468",
                    Keys24 = "24 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23",
                },
                Right = new() { Arrangement = PlaybackChartViewerArrangement.Random, Keys7 = "7612345" },
                ScratchOnRight = true,
                FlipDouble = true,
                HighlightHeldLong = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                ShowJudgmentText = true,
                ShowHitGlow = true,
            },
        };

        store.CommitBmsTimingMode(BmsPlaybackTimingMode.Lr2);
        store.CommitViewerPreferences(requested);
        Settings fresh = TestSettingsFactory.OpenSettings(path);
        var freshStore = new SettingsPlaybackSettingsStore(() => fresh);
        Assert.AreEqual(requested, freshStore.LoadViewerPreferences());
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, freshStore.BmsTimingMode);
        freshStore.CommitViewerPreferences(requested with { UseDensity = false });
        Assert.IsFalse(new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences().UseDensity);
        freshStore.CommitViewerPreferences(PlaybackViewerPreferences.Default);
        Assert.AreEqual(PlaybackViewerPreferences.Default,
            new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences());
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, TestSettingsFactory.OpenSettings(path).InternalBmsPlaybackTimingMode);
        Assert.AreEqual(29, fresh.uBMplayVolume);
        Assert.AreEqual(PlayerPanelState.TITLE_SMALL | PlayerPanelState.BMS_PLAYER, fresh.PlayerPanelState);
    }
}
