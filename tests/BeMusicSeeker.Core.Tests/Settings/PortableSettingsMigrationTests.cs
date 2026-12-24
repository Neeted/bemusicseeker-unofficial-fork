using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <remarks>旧保存値の互換変換を小さい XML で確認します。ルート補完のみ実標準配置を使い、実ファイルの保存・回復は persistence/lifecycle 側が分担します。</remarks>
[TestClass]
public sealed class PortableSettingsMigrationTests
{
    private TestWorkspace? ownedWorkspace;

    /// <summary>初期化済みのケース専有媒体だけを返し、constructorでは領域を作りません。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>ケースのconstructorと既存field準備が成功した後に可変媒体を所有します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>ケース固有の処理と既存finallyが終わった後に、開始済みの所有媒体だけを回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>旧キーを実 XML から削除し、現行列設定と未知キーまで削除する誤りを検出します。</summary>
    [TestMethod]
    public void RemoveObsoleteSettings_RemovesOnlyKnownDeprecatedUserSettings()
    {
        XElement section = CreateSettingsSection(
            ("StandardColumnsSettings", "old"),
            ("BmsonColumnSettingsMigrationVersion", "1"),
            ("PublishVersion", "1.0.0"),
            ("StartupExpandPlaylistTree", "True"),
            ("UseFastSortInDataGridExperimental", "True"),
            ("SkipEstimateOfflineScoreRanking", "True"),
            ("UseEverythingForPendingPackageSourceScan", "True"),
            ("SkipInitFileCheck", "True"),
            ("UseExternalWebBrowser", "True"),
            ("uBMplayPath", @"C:\players\uBMplay.exe"),
            ("UsePlayeruBMplay", "True"),
            ("BMIIDXViewPath", @"C:\players\BMIIDXView.exe"),
            ("UsePlayerBMIIDXView", "True"),
            ("UsePlayerLR2body", "True"),
            ("LR2bodyResolution", "1111.5,777.25"),
            ("IsSaveLR2bodyWindowPosition", "True"),
            ("uBMplayVolume", "37"),
            ("ExternalPlaybackPlayer", "Custom"),
            ("MbmplayExecutablePath", @"C:\players\mBMplay.exe"),
            ("MbmplayArguments", "-x {filePath}"),
            ("MbmplayPlaysBmson", "True"),
            ("CustomPlaybackExecutablePath", @"C:\players\custom.exe"),
            ("CustomPlaybackArguments", "{filePath}"),
            ("LR2RootPath", @"C:\LR2"),
            ("StandardCustomTableColumnSettings", "current"),
            ("UnknownFutureSetting", "keep"));
        section.Add(new XElement("setting",
            new XAttribute("name", "LR2bodyWindowPlacement"),
            new XAttribute("serializeAs", "Xml"),
            new XElement("value", new XElement("WINDOWPLACEMENT", new XElement("length", "44"), new XElement("showCmd", "1")))));
        string[] retained =
        [
            "uBMplayVolume", "ExternalPlaybackPlayer", "MbmplayExecutablePath", "MbmplayArguments", "MbmplayPlaysBmson",
            "CustomPlaybackExecutablePath", "CustomPlaybackArguments", "LR2RootPath", "StandardCustomTableColumnSettings", "UnknownFutureSetting"
        ];
        string[] retainedBefore = [.. retained.Select(name => FindSetting(section, name)!.ToString())];

        int removed = PortableSettingsProvider.RemoveObsoleteSettings(section);

        Assert.AreEqual(17, removed);
        Assert.IsNull(FindSetting(section, "StandardColumnsSettings"));
        Assert.IsNull(FindSetting(section, "BmsonColumnSettingsMigrationVersion"));
        Assert.IsNull(FindSetting(section, "PublishVersion"));
        Assert.IsNull(FindSetting(section, "StartupExpandPlaylistTree"));
        Assert.IsNull(FindSetting(section, "UseFastSortInDataGridExperimental"));
        Assert.IsNull(FindSetting(section, "SkipEstimateOfflineScoreRanking"));
        Assert.IsNull(FindSetting(section, "UseEverythingForPendingPackageSourceScan"));
        Assert.IsNull(FindSetting(section, "SkipInitFileCheck"));
        Assert.IsNull(FindSetting(section, "UseExternalWebBrowser"));
        foreach (string name in new[] { "uBMplayPath", "UsePlayeruBMplay", "BMIIDXViewPath", "UsePlayerBMIIDXView",
            "UsePlayerLR2body", "LR2bodyResolution", "LR2bodyWindowPlacement", "IsSaveLR2bodyWindowPosition" })
        {
            Assert.IsNull(FindSetting(section, name), name);
        }
        CollectionAssert.AreEqual(retainedBefore, retained.Select(name => FindSetting(section, name)!.ToString()).ToArray(),
            "保持する項目は値も変えません。");
        Assert.AreEqual(0, PortableSettingsProvider.RemoveObsoleteSettings(section));
    }

    /// <summary>既存媒体で旧ON/OFFを両方移行し、旧値と反対の新値が両方向とも優先されることを確認します。</summary>
    [TestMethod]
    [DataRow("True", null, "Beatoraja")]
    [DataRow("False", null, "Lr2")]
    [DataRow("True", "Lr2", "Lr2")]
    [DataRow("False", "Beatoraja", "Beatoraja")]
    public void ScoreSourceMigration_LoadsLegacyAndPrefersCurrentSelection(string legacy, string? current, string expected)
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        var values = new List<(string Name, string Value)> { ("UseBeatorajaScoreDb", legacy), ("UnknownFutureSetting", "keep") };
        if (current != null) { values.Add(("ScoreSource", current)); }
        CreateConfigDocument([.. values]).Save(path);
        byte[] original = File.ReadAllBytes(path);

        Assert.AreEqual(expected, TestSettingsFactory.OpenSettings(path).ScoreSource.ToString());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path), "別providerからの読取りは、保存できない媒体でも移行済みの値を使えます。");
        Assert.AreEqual(1, PortableSettingsProvider.NormalizePortableConfig(path));

        XElement persisted = GetSettingsSection(XDocument.Load(path));
        Assert.IsNull(FindSetting(persisted, "UseBeatorajaScoreDb"));
        Assert.AreEqual(expected, GetSettingValue(persisted, "ScoreSource"));
        Assert.AreEqual("keep", GetSettingValue(persisted, "UnknownFutureSetting"));
        Assert.AreEqual(expected, TestSettingsFactory.OpenSettings(path).ScoreSource.ToString());
        Assert.AreEqual(0, PortableSettingsProvider.NormalizePortableConfig(path));
    }

    /// <summary>設定ファイルのない新規環境でLR2を選び、読取りだけではファイルを作らないことを確認します。</summary>
    [TestMethod]
    public void ScoreSourceMigration_NewSettingsDefaultToLr2()
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "user.config");

        Assert.AreEqual(0, PortableSettingsProvider.NormalizePortableConfig(path));
        Assert.AreEqual(ActiveScoreSource.Lr2, TestSettingsFactory.OpenSettings(path).ScoreSource);
        Assert.IsFalse(File.Exists(path));
    }

    /// <summary>
    /// 旧版が開閉の値へ持っていたプレイヤー面の指定（数値 2・4 と列挙子名 BMS_PLAYER・MOVIE_PLAYER）を実ファイルの正規化で取り除き、
    /// 小型表示と未知のビットを保ち、再適用で変更せず、他のキーを保持することを実体化した値で確認します。
    /// </summary>
    [TestMethod]
    [DataRow("2", 0, true)]
    [DataRow("3", 1, true)]
    [DataRow("4", 0, true)]
    [DataRow("6", 0, true)]
    [DataRow("12", 8, true)]
    [DataRow("13", 9, true)]
    [DataRow("BMS_PLAYER", 0, true)]
    [DataRow("MOVIE_PLAYER", 0, true)]
    [DataRow("TITLE_SMALL, BMS_PLAYER", 1, true)]
    [DataRow("TITLE_SMALL, MOVIE_PLAYER", 1, true)]
    [DataRow("0", 0, false)]
    [DataRow("1", 1, false)]
    [DataRow("8", 8, false)]
    [DataRow("TITLE_SMALL", 1, false)]
    public void PlayerPanelStateMigration_RemovesLegacyPlayerSurfaceBitsAndKeepsTheRest(string saved, int expected, bool rewritten)
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        CreateConfigDocument(("PlayerPanelState", saved), ("UnknownFutureSetting", "keep")).Save(path);

        Assert.AreEqual(rewritten ? 1 : 0, PortableSettingsProvider.NormalizePortableConfig(path));
        Settings settings = TestSettingsFactory.OpenSettings(path);
        Assert.AreEqual(expected, (int)settings.PlayerPanelState);
        Assert.IsFalse(GetSettingValue(GetSettingsSection(XDocument.Load(path)), "PlayerPanelState").Contains("BeMusicSeeker", StringComparison.Ordinal));
        Assert.AreEqual("keep", GetSettingValue(GetSettingsSection(XDocument.Load(path)), "UnknownFutureSetting"));
        Assert.AreEqual(0, PortableSettingsProvider.NormalizePortableConfig(path), "二回目は変更しません。");
        Assert.AreEqual(expected, (int)TestSettingsFactory.OpenSettings(path).PlayerPanelState);
    }

    /// <summary>拡大時の表示を旧版の開閉の値から引き継がず、項目がなければ旧値が画像の指定でも既定の BMS_PLAYER と自動開閉オンになることを確認します。</summary>
    [TestMethod]
    [DataRow("0")]
    [DataRow("1")]
    [DataRow("TITLE_LARGE")]
    [DataRow("2")]
    [DataRow("4")]
    public void PlayerPanelExpandedView_DefaultsToBmsPlayerWithoutAKeyRegardlessOfTheLegacyValue(string legacy)
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        CreateConfigDocument(("PlayerPanelState", legacy)).Save(path);
        PortableSettingsProvider.NormalizePortableConfig(path);

        Settings settings = TestSettingsFactory.OpenSettings(path);
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, settings.PlayerPanelExpandedView);
        Assert.IsTrue(settings.AutoTogglePlayerPanel);
    }

    /// <summary>拡大時の表示と自動開閉の設定を保存して読み直すと復元され、保存文字列に型の完全名を含まないことを確認します。</summary>
    [TestMethod]
    public void PlayerPanelExpandedViewAndAutoToggle_RoundTripThroughTheSettingsFile()
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "user.config");
        TestSettingsFactory.OpenSettings(path).Commit(
            (nameof(Settings.PlayerPanelExpandedView), PlayerPanelExpandedView.SOUND_ONLY),
            (nameof(Settings.AutoTogglePlayerPanel), false));

        Settings restored = TestSettingsFactory.OpenSettings(path);
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, restored.PlayerPanelExpandedView);
        Assert.IsFalse(restored.AutoTogglePlayerPanel);
        XElement section = GetSettingsSection(XDocument.Load(path));
        Assert.AreEqual("SOUND_ONLY", GetSettingValue(section, "PlayerPanelExpandedView"));
        Assert.IsFalse(File.ReadAllText(path).Contains("BeMusicSeeker.Models.PlayerPanelExpandedView", StringComparison.Ordinal));
    }

    /// <summary>既知の旧 URL と旧設定キーを移行し、現行列設定を残すことを変換済み XML で確認します。</summary>
    [TestMethod]
    public void NormalizeMigratedConfig_RewritesLegacyUrlAndRemovesDeprecatedColumnSettings()
    {
        XDocument doc = CreateConfigDocument(
            ("TableListURL", "http://www.ribbit.xyz/bms/tables/table_info.json"),
            ("StandardColumnsSettings", "old"),
            ("InstallColumnsSettings", "old"),
            ("SkipEstimateOfflineScoreRanking", "True"),
            ("UseEverythingForPendingPackageSourceScan", "True"),
            ("SkipInitFileCheck", "True"),
            ("StandardCustomTableColumnSettings", "current"));

        int normalized = LegacyUserConfigMigrator.NormalizeMigratedConfig(doc);
        XElement section = GetSettingsSection(doc);

        Assert.AreEqual(6, normalized);
        Assert.AreEqual(Settings.DefaultTableListUrl, GetSettingValue(section, "TableListURL"));
        Assert.IsNull(FindSetting(section, "StandardColumnsSettings"));
        Assert.IsNull(FindSetting(section, "InstallColumnsSettings"));
        Assert.IsNull(FindSetting(section, "SkipEstimateOfflineScoreRanking"));
        Assert.IsNull(FindSetting(section, "UseEverythingForPendingPackageSourceScan"));
        Assert.IsNull(FindSetting(section, "SkipInitFileCheck"));
        Assert.IsNotNull(FindSetting(section, "StandardCustomTableColumnSettings"));
    }

    /// <summary>旧版の保存言語をコピー時に現在の対応文化へ移行し、旧互換の言語選択を取り逃す誤りを検出します。</summary>
    [TestMethod]
    public void NormalizeMigratedConfig_MovesLegacyCultureMigrationToCopyTime()
    {
        XDocument doc = CreateConfigDocument(
            ("AssemblyVersion", "0.1.6654.30787"),
            ("Lang", "ja-JP"));

        int normalized = LegacyUserConfigMigrator.NormalizeMigratedConfig(
            doc,
            new HashSet<string>(StringComparer.Ordinal) { "ja-JP", "ko-KR" },
            "ko-KR");

        Assert.AreEqual(1, normalized);
        Assert.AreEqual("ko-KR", GetSettingValue(GetSettingsSection(doc), "Lang"));
    }

    /// <summary>旧版で現在文化が未対応の場合、互換上の英語選択へ移すことを XML 値で確認します。</summary>
    [TestMethod]
    public void NormalizeMigratedConfig_LegacyCultureFallsBackToEnglishWhenCurrentCultureIsUnavailable()
    {
        XDocument doc = CreateConfigDocument(
            ("AssemblyVersion", "0.1.6654.30787"),
            ("Lang", "ja-JP"));

        int normalized = LegacyUserConfigMigrator.NormalizeMigratedConfig(
            doc,
            new HashSet<string>(StringComparer.Ordinal) { "ja-JP" },
            "fr-FR");

        Assert.AreEqual(1, normalized);
        Assert.AreEqual("en-US", GetSettingValue(GetSettingsSection(doc), "Lang"));
    }

    /// <summary>移行対象より新しい旧版では、利用者の保存言語を書き換えないことを確認します。</summary>
    [TestMethod]
    public void NormalizeMigratedConfig_DoesNotRewriteCultureForNewerLegacyVersions()
    {
        XDocument doc = CreateConfigDocument(
            ("AssemblyVersion", "0.1.6654.30788"),
            ("Lang", "ja-JP"));

        int normalized = LegacyUserConfigMigrator.NormalizeMigratedConfig(
            doc,
            new HashSet<string>(StringComparer.Ordinal) { "ja-JP", "ko-KR" },
            "ko-KR");

        Assert.AreEqual(0, normalized);
        Assert.AreEqual("ja-JP", GetSettingValue(GetSettingsSection(doc), "Lang"));
    }

    /// <summary>実標準配置の旧 song/config パスと実行ファイルから欠損 LR2 ルートだけを補い、互換移行で元の LR2 構成を失う誤りを検出します。</summary>
    [TestMethod]
    public void NormalizeMigratedConfig_InferLR2RootPathFromLegacySongDbAndConfigPaths()
    {
        string tempRoot = Path.Combine(CaseWorkspace.RootDirectory, "BeMusicSeekerTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            string lr2Root = Path.Combine(tempRoot, "LR2beta3");
            string configDirectory = Path.Combine(lr2Root, "LR2files", "Config");
            string databaseDirectory = Path.Combine(lr2Root, "LR2files", "Database");
            Directory.CreateDirectory(configDirectory);
            Directory.CreateDirectory(databaseDirectory);
            string configXmlPath = Path.Combine(configDirectory, "config.xml");
            string songDbPath = Path.Combine(databaseDirectory, "song.db");
            File.WriteAllText(configXmlPath, "<config />");
            File.WriteAllText(songDbPath, string.Empty);
            File.WriteAllText(Path.Combine(lr2Root, "LR2body.exe"), string.Empty);

            XDocument doc = CreateConfigDocument(
                ("OperationModeLR2DB", "True"),
                ("LR2RootPath", string.Empty),
                ("LR2ConfigXmlPath", configXmlPath),
                ("LR2SongDBPath", songDbPath));

            int normalized = LegacyUserConfigMigrator.NormalizeMigratedConfig(doc);

            Assert.AreEqual(1, normalized);
            Assert.AreEqual(lr2Root, GetSettingValue(GetSettingsSection(doc), "LR2RootPath"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static XDocument CreateConfigDocument(params (string Name, string Value)[] settings)
    {
        return new XDocument(new XElement("configuration", new XElement("userSettings", CreateSettingsSection(settings))));
    }

    private static XElement CreateSettingsSection(params (string Name, string Value)[] settings)
    {
        return new XElement(
            PortableSettingsProvider.SettingsSectionName,
            settings.Select((setting) =>
                new XElement(
                    "setting",
                    new XAttribute("name", setting.Name),
                    new XAttribute("serializeAs", "String"),
                    new XElement("value", setting.Value))));
    }

    private static XElement GetSettingsSection(XDocument doc)
    {
        return doc.Root!.Element("userSettings")!.Element(PortableSettingsProvider.SettingsSectionName)!;
    }

    private static XElement? FindSetting(XElement section, string name)
    {
        return section.Elements("setting")
            .FirstOrDefault((setting) => string.Equals((string?)setting.Attribute("name"), name, StringComparison.Ordinal));
    }

    private static string GetSettingValue(XElement section, string name)
    {
        return FindSetting(section, name)?.Element("value")?.Value ?? string.Empty;
    }
}
