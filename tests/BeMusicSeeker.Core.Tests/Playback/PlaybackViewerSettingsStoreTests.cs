using System.Text.Json;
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
    /// 譜面の寸法・注記、3方式の速度、BGAの明示的なオフ、選択を表す列挙値と新しい鍵配置の方式を保存し、新しい設定インスタンスから復元します。
    /// 既定へ戻した後も、BMS再生タイミングと他の再生設定を保持します（A3・A4）。
    /// </summary>
    [TestMethod]
    public async Task ViewerSettingsRoundTripPreservesAllModesAndOtherPlaybackSettings()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        Settings settings = TestSettingsFactory.OpenSettings(path);
        settings.uBMplayVolume = 29;
        settings.PlayerPanelState = PlayerPanelState.TITLE_SMALL;
        settings.PlayerPanelExpandedView = PlayerPanelExpandedView.SOUND_ONLY;
        settings.Save();

        var store = new SettingsPlaybackSettingsStore(() => settings);
        AssertSkinDefaults(store.LoadViewerPreferences().Skins);

        // 旧形式は同名の共通項目を含めて移行しない。新形式では有効な他枠を失わない。
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"SeekDisplay":"Standard","Chart":{"KeyWidth":15,"ScratchWidth":30,"JudgmentPercent":75,"TimePixelsPerSecond":80}}
            """));
        Assert.AreEqual(PlaybackViewerPreferences.Default, store.LoadViewerPreferences());
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"Chart":{"TimePixelsPerSecond":80},"Skins":{"Keys7":{"KeyWidth":15,"ScratchWidth":30,"NoteSkin":"Pop"},
              "Keys9":{"KeyWidth":0,"NoteThickness":33,"LiftDip":1081,"MeasureLineOpacity":101,"ViewHeight":104},
              "Keys24":null,"Keys48":{"BlackKeyWidth":45}},"OuterBackgroundTransparency":-1}
            """));
        PlaybackViewerPreferences partial = new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences();
        Assert.AreEqual(PlaybackViewerSkin.Default with { KeyWidth = 15, ScratchWidth = 30 }, partial.Skins.Keys7);
        Assert.AreEqual(PlaybackViewerSkin.PopnDefault with { ViewHeight = 104 }, partial.Skins.Keys9);
        Assert.AreEqual(PlaybackViewerSkin.Default, partial.Skins.Keys24);
        Assert.AreEqual(PlaybackViewerSkin.Default, partial.Skins.Keys14);
        Assert.AreEqual(45d, partial.Skins.Keys48.BlackKeyWidth);
        Assert.AreEqual(80d, partial.Chart.TimePixelsPerSecond);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Standard, partial.Chart.DrawStyle);
        Assert.AreEqual(0, partial.Skins.Keys7.CoverPermille);
        Assert.AreEqual(0d, partial.OuterBackgroundTransparency);
        Assert.AreEqual(321d, PlaybackViewerPreferences.Default.Skins.Keys9.ViewHeight);

        PlaybackViewerPreferences requested = NonDefaultPreferences();
        store.CommitBmsTimingMode(BmsPlaybackTimingMode.Lr2);
        store.CommitViewerPreferences(requested);
        Assert.IsTrue(await settings.Deferred.FlushAsync());
        Settings fresh = TestSettingsFactory.OpenSettings(path);
        var freshStore = new SettingsPlaybackSettingsStore(() => fresh);
        Assert.AreEqual(requested, freshStore.LoadViewerPreferences());
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, freshStore.BmsTimingMode);
        PlaybackViewerPreferences resetSlot = requested.WithSkin(PlaybackSkinMode.Keys7, PlaybackViewerSkin.Default);
        freshStore.CommitViewerPreferences(resetSlot);
        Assert.IsTrue(await fresh.Deferred.FlushAsync());
        PlaybackViewerPreferences reloaded = new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences();
        Assert.AreEqual(0, reloaded.Skins.Keys7.CoverPermille);
        Assert.AreEqual(1000, reloaded.Skins.Keys9.CoverPermille);
        Assert.AreEqual(requested.Chart, reloaded.Chart);

        foreach (PlaybackChartViewerArrangement arrangement in Enum.GetValues<PlaybackChartViewerArrangement>())
        {
            PlaybackViewerPreferences changed = requested with
            {
                Chart = requested.Chart with { Left = requested.Chart.Left with { Arrangement = arrangement }, Right = requested.Chart.Right with { Arrangement = arrangement } },
            };
            freshStore.CommitViewerPreferences(changed);
            Assert.IsTrue(await fresh.Deferred.FlushAsync());
            Assert.AreEqual(changed, new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences(), arrangement.ToString());
        }

        freshStore.CommitViewerPreferences(PlaybackViewerPreferences.Default);
        Assert.IsTrue(await fresh.Deferred.FlushAsync());
        Settings restored = TestSettingsFactory.OpenSettings(path);
        var restoredStore = new SettingsPlaybackSettingsStore(() => restored);
        Assert.AreEqual(PlaybackViewerPreferences.Default, restoredStore.LoadViewerPreferences());
        AssertSkinDefaults(restoredStore.LoadViewerPreferences().Skins);
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, restoredStore.BmsTimingMode);
        Assert.AreEqual(29, restored.uBMplayVolume);
        Assert.AreEqual(PlayerPanelState.TITLE_SMALL, restored.PlayerPanelState);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, restored.PlayerPanelExpandedView);
    }

    /// <summary>保存した生のJSONで、すべての列挙値が数値ではなく契約の名前の文字列になることを確認します（A1）。</summary>
    [TestMethod]
    public async Task ViewerSettingsAreSavedWithEnumNames()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("user.config");
        Settings settings = TestSettingsFactory.OpenSettings(path);
        new SettingsPlaybackSettingsStore(() => settings).CommitViewerPreferences(NonDefaultPreferences());

        Assert.IsTrue(await settings.Deferred.FlushAsync());
        using var document = JsonDocument.Parse(TestSettingsFactory.OpenSettings(path).PlaybackViewerPreferencesJson);
        JsonElement root = document.RootElement;
        JsonElement chart = root.GetProperty("Chart");
        JsonElement skin = root.GetProperty("Skins").GetProperty("Keys7");
        Assert.IsFalse(chart.TryGetProperty("GreenNumber", out _) || root.TryGetProperty("SkinMode", out _));
        Assert.IsFalse(skin.TryGetProperty("JudgmentPercent", out _) || skin.TryGetProperty("EffectiveLift", out _));
        Assert.AreEqual("Standard", root.GetProperty("SeekDisplay").GetString());
        Assert.AreEqual("Widescreen", root.GetProperty("BgaAspect").GetString());
        Assert.AreEqual("Left", root.GetProperty("BgaPosition").GetString());
        Assert.AreEqual("P2", chart.GetProperty("Playside").GetString());
        Assert.AreEqual("Beat", chart.GetProperty("Mode").GetString());
        Assert.AreEqual("Off", chart.GetProperty("ReferenceBpm").GetString());
        Assert.AreEqual("OpenLr2", chart.GetProperty("DrawStyle").GetString());
        Assert.AreEqual(237, skin.GetProperty("CoverPermille").GetInt32());
        Assert.AreEqual("Pastel", skin.GetProperty("NoteSkin").GetString());
        Assert.AreEqual("PmsBeatPulse", root.GetProperty("Skins").GetProperty("Keys9").GetProperty("NoteSkin").GetString());
        Assert.AreEqual("Standard", skin.GetProperty("HitExplosionSkin").GetString());
        Assert.AreEqual("None", skin.GetProperty("HeldLongExplosionSkin").GetString());
        Assert.AreEqual("TricolorStatic", skin.GetProperty("JudgmentSkin").GetString());
        Assert.AreEqual("Split1P", chart.GetProperty("Left").GetProperty("Arrangement").GetString());
        Assert.AreEqual("Random2356", chart.GetProperty("Right").GetProperty("Arrangement").GetString());
        Assert.IsFalse(root.TryGetProperty("UseDensity", out _) || root.TryGetProperty("WidescreenBga", out _) || root.TryGetProperty("SwapBga", out _));
        Assert.IsFalse(chart.TryGetProperty("ScratchOnRight", out _));

        foreach (PlaybackChartViewerArrangement arrangement in new[] { PlaybackChartViewerArrangement.Split2P, PlaybackChartViewerArrangement.RotationalRandom })
        {
            PlaybackViewerPreferences preferences = PlaybackViewerPreferences.Default with
            {
                Chart = new() { Left = new() { Arrangement = arrangement } },
            };
            new SettingsPlaybackSettingsStore(() => settings).CommitViewerPreferences(preferences);
            Assert.IsTrue(await settings.Deferred.FlushAsync());
            using var saved = JsonDocument.Parse(TestSettingsFactory.OpenSettings(path).PlaybackViewerPreferencesJson);
            Assert.AreEqual(arrangement.ToString(), saved.RootElement.GetProperty("Chart").GetProperty("Left").GetProperty("Arrangement").GetString());
        }
    }

    /// <summary>契約の名前で書かれた保存値を、列挙の数値に依らず読み取ります（A2）。</summary>
    [TestMethod]
    public void ViewerSettingsReadEnumNames()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Settings settings = TestSettingsFactory.OpenSettings(workspace.GetPath("user.config"));
        var store = new SettingsPlaybackSettingsStore(() => settings);
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"SeekDisplay":"Standard","BgaAspect":"Widescreen","BgaPosition":"Left",
             "Skins":{"Keys7":{"NoteSkin":"Light","HitExplosionSkin":"Standard","HeldLongExplosionSkin":"None",
                               "JudgmentSkin":"DefaultStatic"},"Keys9":{"NoteSkin":"PmsSimple","JudgmentSkin":"TricolorStatic"}},
             "Chart":{"Mode":"Time","DrawStyle":"Bmz","ReferenceBpm":"Minimum","Playside":"P2",
                      "Left":{"Arrangement":"Split2P"},"Right":{"Arrangement":"Random2356"}}}
            """));
        PlaybackViewerPreferences loaded = store.LoadViewerPreferences();
        Assert.AreEqual(PlaybackViewerSeekDisplay.Standard, loaded.SeekDisplay);
        Assert.AreEqual(PlaybackViewerBgaAspect.Widescreen, loaded.BgaAspect);
        Assert.AreEqual(PlaybackViewerBgaPosition.Left, loaded.BgaPosition);
        Assert.AreEqual(PlaybackChartViewerMode.Time, loaded.Chart.Mode);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, loaded.Chart.DrawStyle);
        Assert.AreEqual(PlaybackChartViewerReferenceBpm.Minimum, loaded.Chart.ReferenceBpm);
        Assert.AreEqual(PlaybackChartViewerPlayside.P2, loaded.Chart.Playside);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.Light, loaded.Skins.Keys7.NoteSkin);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.PmsSimple, loaded.Skins.Keys9.NoteSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.Default, loaded.Skins.Keys9.JudgmentSkin);
        Assert.IsFalse(loaded.Skins.Keys9.ShowLongKeyBeam);
        Assert.AreEqual(PlaybackChartViewerHitExplosionSkin.Standard, loaded.Skins.Keys7.HitExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerHeldLongExplosionSkin.None, loaded.Skins.Keys7.HeldLongExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.DefaultStatic, loaded.Skins.Keys7.JudgmentSkin);
        Assert.AreEqual(PlaybackChartViewerArrangement.Split2P, loaded.Chart.Left.Arrangement);
        Assert.AreEqual(PlaybackChartViewerArrangement.Random2356, loaded.Chart.Right.Arrangement);
    }

    /// <summary>未知の名前や数値の列挙値は読めない保存値として、表示設定全体を既定値にします（A5・U2）。</summary>
    [TestMethod]
    public void UnreadableEnumValuesRestoreAllViewerSettingsToDefaults()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Settings settings = TestSettingsFactory.OpenSettings(workspace.GetPath("user.config"));
        var store = new SettingsPlaybackSettingsStore(() => settings);
        store.CommitBmsTimingMode(BmsPlaybackTimingMode.Lr2);
        const string valid = """{"ShowBga":false,"SeekDisplay":"Standard","BgaPosition":"Left","Chart":{"Mode":"Beat","DrawStyle":"Bmz","Playside":"P2","Left":{"Arrangement":"Mirror"}},"Skins":{"Keys5":{"KeyWidth":15},"Keys9":{"NoteSkin":"PopStatic"}}}""";
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), valid));
        PlaybackViewerPreferences loaded = store.LoadViewerPreferences();
        Assert.AreEqual(15d, loaded.Skins.Keys5.KeyWidth);
        Assert.IsFalse(loaded.ShowBga);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Bmz, loaded.Chart.DrawStyle);
        string[] unreadable =
        [
            valid[..^1],
            valid.Replace("\"Beat\"", "\"Diagonal\""),
            valid.Replace("\"Standard\"", "\"Waveform\""),
            valid.Replace("\"Beat\"", "2"),
            valid.Replace("\"Bmz\"", "\"UnknownDrawStyle\""),
            valid.Replace("\"Bmz\"", "99"),
            valid.Replace("\"BgaPosition\":\"Left\"", "\"BgaPosition\":1"),
            valid.Replace("Mirror", "Split3P"),
            valid.Replace("P2", "P3"),
            valid.Replace("PopStatic", "Unknown"),
            valid.Replace("\"PopStatic\"", "0"),
            """{"ShowBga":false,"Skins":null}""",
        ];
        foreach (string json in unreadable)
        {
            settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), json));
            Assert.AreEqual(PlaybackViewerPreferences.Default, store.LoadViewerPreferences(), json);
            Assert.AreEqual(BmsPlaybackTimingMode.Lr2, store.BmsTimingMode);
        }
    }

    /// <summary>未定義の列挙値と範囲外の数値は、Normalizeがその項目だけを既定値にします。透明度だけは範囲へ切り詰めます（A6・U1）。</summary>
    [TestMethod]
    public void NormalizeRestoresOnlyInvalidItems()
    {
        PlaybackViewerPreferences requested = NonDefaultPreferences();
        requested = requested.WithSkin(PlaybackSkinMode.Keys5, requested.Skins.Keys5 with { CoverPermille = 1 });
        PlaybackViewerPreferences normalized = (requested with
        {
            SeekDisplay = (PlaybackViewerSeekDisplay)99,
            BgaAspect = (PlaybackViewerBgaAspect)99,
            BgaPosition = (PlaybackViewerBgaPosition)99,
            OuterBackgroundTransparency = 150,
            Chart = requested.Chart with
            {
                Playside = (PlaybackChartViewerPlayside)99,
                DrawStyle = (PlaybackChartViewerDrawStyle)99,
                Left = requested.Chart.Left with { Arrangement = (PlaybackChartViewerArrangement)99 },
                Right = requested.Chart.Right with { Arrangement = (PlaybackChartViewerArrangement)99 },
            },
            Skins = requested.Skins with
            {
                Keys7 = requested.Skins.Keys7 with { KeyWidth = 65, CoverPermille = -1 },
                Keys9 = requested.Skins.Keys9 with { CoverPermille = 1001 },
            },
        }).Normalize();

        Assert.AreEqual(PlaybackViewerPreferences.Default.SeekDisplay, normalized.SeekDisplay);
        Assert.AreEqual(PlaybackViewerPreferences.Default.BgaAspect, normalized.BgaAspect);
        Assert.AreEqual(PlaybackViewerPreferences.Default.BgaPosition, normalized.BgaPosition);
        Assert.AreEqual(100d, normalized.OuterBackgroundTransparency);
        Assert.AreEqual(PlaybackChartViewerPlayside.P1, normalized.Chart.Playside);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, normalized.Chart.Left.Arrangement);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, normalized.Chart.Right.Arrangement);
        Assert.AreEqual(PlaybackChartViewerDrawStyle.Standard, normalized.Chart.DrawStyle);
        Assert.AreEqual(requested.Skins with
        {
            Keys7 = requested.Skins.Keys7 with { KeyWidth = PlaybackViewerSkin.Default.KeyWidth, CoverPermille = 0 },
            Keys9 = requested.Skins.Keys9 with { CoverPermille = 0 },
        }, normalized.Skins);
        Assert.AreEqual(requested.Chart.Mode, normalized.Chart.Mode);
        Assert.AreEqual(requested.Chart.GameTravelMilliseconds, normalized.Chart.GameTravelMilliseconds);
        Assert.AreEqual(requested.Chart.Left.Keys7, normalized.Chart.Left.Keys7);
    }

    /// <summary>すべての項目を既定値以外にした表示設定です。</summary>
    internal static PlaybackViewerPreferences NonDefaultPreferences() => new()
    {
        SeekDisplay = PlaybackViewerSeekDisplay.Standard,
        ShowBga = false,
        BgaAspect = PlaybackViewerBgaAspect.Widescreen,
        BgaPosition = PlaybackViewerBgaPosition.Left,
        ShowSpeedLines = false,
        OuterBackgroundTransparency = 74,
        Chart = new()
        {
            Mode = PlaybackChartViewerMode.Beat,
            DrawStyle = PlaybackChartViewerDrawStyle.OpenLr2,
            GameTravelMilliseconds = 123.25,
            TimePixelsPerSecond = 176.5,
            BeatPixelsPerBeat = 65.75,
            ReferenceBpm = PlaybackChartViewerReferenceBpm.Off,
            Left = new()
            {
                Arrangement = PlaybackChartViewerArrangement.Split1P,
                Keys5 = "24135",
                Keys7 = "1357246",
                Keys9 = "135792468",
                Keys24 = "24 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23",
            },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Random2356, Keys7 = "7612345" },
            Playside = PlaybackChartViewerPlayside.P2,
            FlipDouble = true,
        },
        Skins = new()
        {
            Keys5 = new() { KeyWidth = 11, LiftDip = 1080, MeasureLineOpacity = 0 },
            Keys9 = PlaybackViewerSkin.PopnDefault with
            {
                KeyWidth = 12,
                LiftDip = 38,
                CoverPermille = 1000,
                MeasureLineOpacity = 100,
                FlashJudgmentLine = false,
                ShowLongKeyBeam = true,
                NoteSkin = PlaybackChartViewerNoteSkin.PmsBeatPulse,
            },
            Keys10 = new() { KeyWidth = 14, LiftDip = 41 },
            Keys14 = new() { KeyWidth = 15, LiftDip = 43 },
            Keys24 = new() { KeyWidth = 16, LiftDip = 45 },
            Keys48 = new() { KeyWidth = 17, LiftDip = 47 },
            Keys7 = new()
            {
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
                LiftDip = 87.25,
                CoverPermille = 237,
                MeasureLineOpacity = 27,
                ShowMeasureNumbers = false,
                ShowBpm = false,
                ShowScroll = false,
                ShowStop = false,
                ShowInvisible = true,
                HighlightHeldLong = false,
                ShowHitExplosion = false,
                ShowKeyBeam = false,
                ShowJudgmentText = false,
                ShowHitGlow = false,
                NoteSkin = PlaybackChartViewerNoteSkin.Pastel,
                HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
                HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None,
                JudgmentSkin = PlaybackChartViewerJudgmentSkin.TricolorStatic,
            },
        },
    };

    private static void AssertSkinDefaults(PlaybackViewerSkins skins)
    {
        PlaybackViewerSkin chart = skins.Keys7;
        Assert.AreEqual(50d, chart.MeasureLineOpacity);
        Assert.AreEqual(0d, chart.LiftDip);
        Assert.AreEqual(PlaybackViewerSkin.Default.NoteThickness, chart.NoteThickness);
        Assert.IsTrue(chart.ShowJudgmentText);
        Assert.IsTrue(chart.ShowHitGlow);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.Default, chart.NoteSkin);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.Pop, skins.Keys9.NoteSkin);
        Assert.IsFalse(skins.Keys9.ShowHitGlow);
        Assert.IsTrue(skins.Keys9.FlashJudgmentLine);
        Assert.AreEqual(10d, skins.Keys9.NoteThickness);
        Assert.AreEqual(8d, skins.Keys9.JudgmentLineThickness);
        Assert.AreEqual(PlaybackChartViewerHitExplosionSkin.Ninth, chart.HitExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerHeldLongExplosionSkin.SmogStar, chart.HeldLongExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.Tricolor, chart.JudgmentSkin);
    }
}
