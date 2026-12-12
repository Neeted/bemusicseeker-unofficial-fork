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

        // 新しい項目を含まない保存値は、その項目だけが既定値になる。
        settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), """
            {"Chart":{"KeyWidth":15,"ScratchWidth":30,"JudgmentPercent":75,"TimePixelsPerSecond":80}}
            """));
        PlaybackViewerPreferences partial = new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences();
        Assert.AreEqual(PlaybackViewerSeekDisplay.Density, partial.SeekDisplay);
        Assert.AreEqual(PlaybackViewerBgaAspect.Square, partial.BgaAspect);
        Assert.AreEqual(PlaybackViewerBgaPosition.Right, partial.BgaPosition);
        Assert.AreEqual(PlaybackChartViewerPlayside.P1, partial.Chart.Playside);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, partial.Chart.Left.Arrangement);
        Assert.AreEqual(15d, partial.Chart.KeyWidth);
        Assert.AreEqual(30d, partial.Chart.ScratchWidth);
        Assert.AreEqual(75d, partial.Chart.JudgmentPercent);
        Assert.AreEqual(80d, partial.Chart.TimePixelsPerSecond);
        AssertSkinDefaults(partial.Chart);

        PlaybackViewerPreferences requested = NonDefaultPreferences();
        store.CommitBmsTimingMode(BmsPlaybackTimingMode.Lr2);
        store.CommitViewerPreferences(requested);
        Settings fresh = TestSettingsFactory.OpenSettings(path);
        var freshStore = new SettingsPlaybackSettingsStore(() => fresh);
        Assert.AreEqual(requested, freshStore.LoadViewerPreferences());
        Assert.AreEqual(BmsPlaybackTimingMode.Lr2, freshStore.BmsTimingMode);

        foreach (PlaybackChartViewerArrangement arrangement in Enum.GetValues<PlaybackChartViewerArrangement>())
        {
            PlaybackViewerPreferences changed = requested with
            {
                Chart = requested.Chart with { Left = requested.Chart.Left with { Arrangement = arrangement }, Right = requested.Chart.Right with { Arrangement = arrangement } },
            };
            freshStore.CommitViewerPreferences(changed);
            Assert.AreEqual(changed, new SettingsPlaybackSettingsStore(() => TestSettingsFactory.OpenSettings(path)).LoadViewerPreferences(), arrangement.ToString());
        }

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

    /// <summary>保存した生のJSONで、すべての列挙値が数値ではなく契約の名前の文字列になることを確認します（A1）。</summary>
    [TestMethod]
    public void ViewerSettingsAreSavedWithEnumNames()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Settings settings = TestSettingsFactory.OpenSettings(workspace.GetPath("user.config"));
        new SettingsPlaybackSettingsStore(() => settings).CommitViewerPreferences(NonDefaultPreferences());

        using var document = JsonDocument.Parse(settings.PlaybackViewerPreferencesJson);
        JsonElement root = document.RootElement;
        JsonElement chart = root.GetProperty("Chart");
        Assert.AreEqual("Standard", root.GetProperty("SeekDisplay").GetString());
        Assert.AreEqual("Widescreen", root.GetProperty("BgaAspect").GetString());
        Assert.AreEqual("Left", root.GetProperty("BgaPosition").GetString());
        Assert.AreEqual("P2", chart.GetProperty("Playside").GetString());
        Assert.AreEqual("Beat", chart.GetProperty("Mode").GetString());
        Assert.AreEqual("Off", chart.GetProperty("ReferenceBpm").GetString());
        Assert.AreEqual("Pastel", chart.GetProperty("NoteSkin").GetString());
        Assert.AreEqual("BeatLight", chart.GetProperty("PmsNoteSkin").GetString());
        Assert.AreEqual("Standard", chart.GetProperty("HitExplosionSkin").GetString());
        Assert.AreEqual("None", chart.GetProperty("HeldLongExplosionSkin").GetString());
        Assert.AreEqual("TricolorStatic", chart.GetProperty("JudgmentSkin").GetString());
        Assert.AreEqual("Split1P", chart.GetProperty("Left").GetProperty("Arrangement").GetString());
        Assert.AreEqual("Random2356", chart.GetProperty("Right").GetProperty("Arrangement").GetString());
        Assert.IsFalse(root.TryGetProperty("UseDensity", out _) || root.TryGetProperty("WidescreenBga", out _) || root.TryGetProperty("SwapBga", out _));
        Assert.IsFalse(chart.TryGetProperty("ScratchOnRight", out _));

        foreach (PlaybackChartViewerArrangement arrangement in new[] { PlaybackChartViewerArrangement.Split2P, PlaybackChartViewerArrangement.RotationalRandom })
        {
            PlaybackViewerPreferences preferences = PlaybackViewerPreferences.Default with
            {
                Chart = PlaybackChartViewerSettings.Default with { Left = new() { Arrangement = arrangement } },
            };
            new SettingsPlaybackSettingsStore(() => settings).CommitViewerPreferences(preferences);
            using var saved = JsonDocument.Parse(settings.PlaybackViewerPreferencesJson);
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
             "Chart":{"Mode":"Time","ReferenceBpm":"Minimum","Playside":"P2","NoteSkin":"Light","PmsNoteSkin":"BeatSimple",
                      "HitExplosionSkin":"Standard","HeldLongExplosionSkin":"None","JudgmentSkin":"DefaultStatic",
                      "Left":{"Arrangement":"Split2P"},"Right":{"Arrangement":"Random2356"}}}
            """));
        PlaybackViewerPreferences loaded = store.LoadViewerPreferences();
        Assert.AreEqual(PlaybackViewerSeekDisplay.Standard, loaded.SeekDisplay);
        Assert.AreEqual(PlaybackViewerBgaAspect.Widescreen, loaded.BgaAspect);
        Assert.AreEqual(PlaybackViewerBgaPosition.Left, loaded.BgaPosition);
        Assert.AreEqual(PlaybackChartViewerMode.Time, loaded.Chart.Mode);
        Assert.AreEqual(PlaybackChartViewerReferenceBpm.Minimum, loaded.Chart.ReferenceBpm);
        Assert.AreEqual(PlaybackChartViewerPlayside.P2, loaded.Chart.Playside);
        Assert.AreEqual(PlaybackChartViewerNoteSkin.Light, loaded.Chart.NoteSkin);
        Assert.AreEqual(PlaybackChartViewerPmsNoteSkin.BeatSimple, loaded.Chart.PmsNoteSkin);
        Assert.AreEqual(PlaybackChartViewerHitExplosionSkin.Standard, loaded.Chart.HitExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerHeldLongExplosionSkin.None, loaded.Chart.HeldLongExplosionSkin);
        Assert.AreEqual(PlaybackChartViewerJudgmentSkin.DefaultStatic, loaded.Chart.JudgmentSkin);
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
        string[] unreadable =
        [
            """{"Chart":{"KeyWidth":15,"Mode":"Diagonal"}}""",
            """{"SeekDisplay":"Waveform","Chart":{"KeyWidth":15}}""",
            """{"Chart":{"KeyWidth":15,"Mode":2}}""",
            """{"BgaPosition":1,"Chart":{"KeyWidth":15}}""",
            """{"Chart":{"KeyWidth":15,"Left":{"Arrangement":"Split3P"}}}""",
            """{"Chart":{"KeyWidth":15,"Playside":"P3"}}""",
        ];
        foreach (string json in unreadable)
        {
            settings.Commit((nameof(Settings.PlaybackViewerPreferencesJson), json));
            Assert.AreEqual(PlaybackViewerPreferences.Default, store.LoadViewerPreferences(), json);
        }
    }

    /// <summary>未定義の列挙値と範囲外の数値は、Normalizeがその項目だけを既定値にします。透明度だけは範囲へ切り詰めます（A6・U1）。</summary>
    [TestMethod]
    public void NormalizeRestoresOnlyInvalidItems()
    {
        PlaybackViewerPreferences requested = NonDefaultPreferences();
        PlaybackViewerPreferences normalized = (requested with
        {
            SeekDisplay = (PlaybackViewerSeekDisplay)99,
            BgaAspect = (PlaybackViewerBgaAspect)99,
            BgaPosition = (PlaybackViewerBgaPosition)99,
            OuterBackgroundTransparency = 150,
            Chart = requested.Chart with
            {
                Playside = (PlaybackChartViewerPlayside)99,
                Left = requested.Chart.Left with { Arrangement = (PlaybackChartViewerArrangement)99 },
                Right = requested.Chart.Right with { Arrangement = (PlaybackChartViewerArrangement)99 },
                KeyWidth = 65,
            },
        }).Normalize();

        Assert.AreEqual(PlaybackViewerPreferences.Default.SeekDisplay, normalized.SeekDisplay);
        Assert.AreEqual(PlaybackViewerPreferences.Default.BgaAspect, normalized.BgaAspect);
        Assert.AreEqual(PlaybackViewerPreferences.Default.BgaPosition, normalized.BgaPosition);
        Assert.AreEqual(100d, normalized.OuterBackgroundTransparency);
        Assert.AreEqual(PlaybackChartViewerPlayside.P1, normalized.Chart.Playside);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, normalized.Chart.Left.Arrangement);
        Assert.AreEqual(PlaybackChartViewerArrangement.Normal, normalized.Chart.Right.Arrangement);
        Assert.AreEqual(PlaybackChartViewerSettings.Default.KeyWidth, normalized.Chart.KeyWidth);
        Assert.AreEqual(requested.Chart.Mode, normalized.Chart.Mode);
        Assert.AreEqual(requested.Chart.ScratchWidth, normalized.Chart.ScratchWidth);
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
                Arrangement = PlaybackChartViewerArrangement.Split1P,
                Keys5 = "24135",
                Keys7 = "1357246",
                Keys9 = "135792468",
                Keys24 = "24 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20 21 22 23",
            },
            Right = new() { Arrangement = PlaybackChartViewerArrangement.Random2356, Keys7 = "7612345" },
            Playside = PlaybackChartViewerPlayside.P2,
            FlipDouble = true,
            HighlightHeldLong = false,
            ShowHitExplosion = false,
            ShowKeyBeam = false,
            ShowJudgmentText = false,
            ShowHitGlow = false,
            NoteSkin = PlaybackChartViewerNoteSkin.Pastel,
            PmsNoteSkin = PlaybackChartViewerPmsNoteSkin.BeatLight,
            HitExplosionSkin = PlaybackChartViewerHitExplosionSkin.Standard,
            HeldLongExplosionSkin = PlaybackChartViewerHeldLongExplosionSkin.None,
            JudgmentSkin = PlaybackChartViewerJudgmentSkin.TricolorStatic,
        },
    };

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
