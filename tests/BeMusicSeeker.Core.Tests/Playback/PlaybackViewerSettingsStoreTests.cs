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
    /// 旧JSONの明示値、未保存の演出設定の既定値、既定復元後に残す他の再生設定も確認します。
    /// 演奏の基準BPMは追加したOFFも往復し、従来の保存番号0～3はMAIN・START・MAX・MINのまま読みます。
    /// </summary>
    [TestMethod]
    public void ViewerSettingsRoundTripPreservesAllModesAndOtherPlaybackSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        Settings settings = TestSettingsFactory.OpenSettings(path);
        settings.uBMplayVolume = 29;
        settings.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
        settings.PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY;
        settings.Save();

        var store = new SettingsPlaybackSettingsStore(() => settings);
        AssertSkinDefaults(store.LoadViewerPreferences().Chart);
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"UseDensity":false,"Chart":{"KeyWidth":15,"ScratchWidth":30,"JudgmentPercent":75,"TimePixelsPerSecond":80}}
            """));
        Settings legacy = TestSettingsFactory.OpenSettings(path);
        PlaybackViewerPreferences legacyPreferences = new SettingsPlaybackSettingsStore(() => legacy).LoadViewerPreferences();
        Assert.IsFalse(legacyPreferences.UseDensity);
        Assert.AreEqual(15d, legacyPreferences.Chart.KeyWidth);
        Assert.AreEqual(30d, legacyPreferences.Chart.ScratchWidth);
        Assert.AreEqual(75d, legacyPreferences.Chart.JudgmentPercent);
        Assert.AreEqual(80d, legacyPreferences.Chart.TimePixelsPerSecond);
        AssertSkinDefaults(legacyPreferences.Chart);

        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"Chart":{"NoteThickness":4,"ShowJudgmentText":false,"ShowHitGlow":false,
                      "HitExplosionSkin":0,"HeldLongExplosionSkin":0,"JudgmentSkin":0,
                      "BombDiameter":100,"JudgmentOffsetY":15,"JudgmentScalePercent":130}}
            """));
        Settings withLegacySkin = TestSettingsFactory.OpenSettings(path);
        PlaybackChartViewerSettings legacySkin = new SettingsPlaybackSettingsStore(() => withLegacySkin).LoadViewerPreferences().Chart;
        Assert.AreEqual(4d, legacySkin.NoteThickness);
        Assert.IsFalse(legacySkin.ShowJudgmentText);
        Assert.IsFalse(legacySkin.ShowHitGlow);
        Assert.AreEqual(PlaybackChartViewerHitExplosionSkin.Standard, legacySkin.HitExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerHeldLongExplosionSkin.None, legacySkin.HeldLongExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.Standard, legacySkin.JudgmentSkin);
        Assert.AreEqual(100d, legacySkin.BombDiameter);
        Assert.AreEqual(15d, legacySkin.JudgmentOffsetY);
        Assert.AreEqual(130d, legacySkin.JudgmentScalePercent);

        // 旧版のノーツ番号を引き継ぎ、廃止された二重線指定は表示設定へ反映しません。
        PlaybackChartViewerNoteSkin[] legacyNoteSkins = [PlaybackChartViewerNoteSkin.Simple, PlaybackChartViewerNoteSkin.Default,
            PlaybackChartViewerNoteSkin.Pastel, PlaybackChartViewerNoteSkin.Light];
        for (int number = 0; number < legacyNoteSkins.Length; number++)
        {
            settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), $$$"""
                {"Chart":{"NoteSkin":{{{number}}},"ShowDoubleLongEnds":true}}
                """));
            Assert.AreEqual(PlaybackChartViewerSettings.Default with { NoteSkin = legacyNoteSkins[number] }, store.LoadViewerPreferences().Chart);
        }

        // 基準BPMの選択肢を追加しても、従来の保存番号の意味は変えません。
        PlaybackChartViewerReferenceBpm[] legacyReferenceBpms = [PlaybackChartViewerReferenceBpm.Main, PlaybackChartViewerReferenceBpm.Start,
            PlaybackChartViewerReferenceBpm.Maximum, PlaybackChartViewerReferenceBpm.Minimum];
        for (int number = 0; number < legacyReferenceBpms.Length; number++)
        {
            settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), $$$"""
                {"Chart":{"ReferenceBpm":{{{number}}}}}
                """));
            Assert.AreEqual(PlaybackChartViewerSettings.Default with { ReferenceBpm = legacyReferenceBpms[number] }, store.LoadViewerPreferences().Chart);
        }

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
                LaneBackgroundIntensity = 24.5,
                LaneLineIntensity = 67,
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
                ReferenceBpm = PlaybackChartViewerReferenceBpm.Off,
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
                ShowJudgmentText = false,
                ShowHitGlow = false,
                NoteSkin = PlaybackChartViewerNoteSkin.Pastel,
                PmsNoteSkin = PlaybackChartViewerPmsNoteSkin.BeatLight,
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Ninth,
                HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.SmogStar,
                JudgmentSkin = PlaybackChartViewerJudgmentSkin.TricolorStatic,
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
        Settings restored = TestSettingsFactory.OpenSettings(path);
        var restoredStore = new SettingsPlaybackSettingsStore(() => restored);
        Assert.AreEqual(PlaybackViewerPreferences.Default, restoredStore.LoadViewerPreferences());
        AssertSkinDefaults(restoredStore.LoadViewerPreferences().Chart);
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, restoredStore.BmsTimingMode);
        Assert.AreEqual(29, restored.uBMplayVolume);
        Assert.AreEqual(PlayerPanelState.TITLE_SMALL, restored.PlayerPanelState);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, restored.PlayerPanelExpandedView);
    }

    private static void AssertSkinDefaults(PlaybackChartViewerSettings chart)
    {
        Assert.AreEqual(PlaybackChartViewerSettings.Default.NoteThickness, chart.NoteThickness);
        Assert.IsTrue(chart.ShowJudgmentText);
        Assert.IsTrue(chart.ShowHitGlow);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.Default, chart.NoteSkin);
        Assert.AreEqual(PlaybackChartViewerPmsNoteSkin.Default, chart.PmsNoteSkin);
        Assert.AreEqual(PlaybackChartViewerHitExplosionSkin.Ninth, chart.HitExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerHeldLongExplosionSkin.SmogStar, chart.HeldLongExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.Tricolor, chart.JudgmentSkin);
    }
}
