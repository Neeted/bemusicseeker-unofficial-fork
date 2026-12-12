using System.Configuration;
using System.IO;
using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.WindowsProcessProbe;

internal sealed class PlayerPanelStateSettingsCompatibilityProbe
{
    /// <summary>
    /// 保証：既存の表示状態名と組合せを実設定ストアで読み保存再読込して同じ状態へ戻し、永続キーと既存enum値の互換性を守る。
    /// </summary>
    /// <remarks>専用設定ファイルと本番providerを使い、生成SettingsとXML保存値の両方で旧形式の受理を確認する。</remarks>
    public void PlayerPanelState_PreservesPersistedKeyNamesAndValues()
    {
        Assert.AreEqual(0, (int)PlayerPanelState.TITLE_LARGE);
        Assert.AreEqual(1, (int)PlayerPanelState.TITLE_SMALL);

        SettingsProperty metadata = TestSettingsFactory.CreateIsolatedSettings().Properties[nameof(Settings.PlayerPanelState)];
        Assert.IsNotNull(metadata);
        Assert.AreEqual("PlayerPanelState", metadata.Name);

        using var files = new SettingsFiles();
        string configPath = files.Path;
        AssertRoundTrips(configPath, "TITLE_LARGE", PlayerPanelState.TITLE_LARGE);
        AssertRoundTrips(configPath, "TITLE_SMALL", PlayerPanelState.TITLE_SMALL);
        AssertExpandedViewAndAutoToggleRoundTrip(configPath);
    }
    /// <summary>
    /// 保証：旧数値の正規化保存が置換ロックで失敗すると元ファイルを保持し、Settingsの読取りにはメモリ内の正規化値を渡す。
    /// </summary>
    /// <remarks>実ファイルの共有モードで置換を失敗させ、原本バイトと本番設定providerの読取りを観測する。</remarks>
    public void PlayerPanelState_AtomicNormalizationFailurePreservesOriginalAndMaterializesCanonicalValue()
    {
        using var files = new SettingsFiles();
        string configPath = files.Path;
        CreateConfig("12").Save(configPath);
        byte[] legacyConfig = File.ReadAllBytes(configPath);

        Exception? saveFailure = null;
        using (var replaceBlocker = new FileStream(
            configPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read))
        {
            try
            {
                PortableSettingsProvider.NormalizePortableConfig(configPath);
            }
            catch (Exception ex) when (ex is PortableSettingsException)
            {
                saveFailure = ex;
            }
        }

        Assert.IsNotNull(saveFailure, "The replace blocker must exercise the existing save failure contract.");
        CollectionAssert.AreEqual(legacyConfig, File.ReadAllBytes(configPath));
        Assert.AreEqual("12", GetPlayerPanelStateValue(XDocument.Load(configPath)));

        Settings loaded = TestSettingsFactory.OpenSettings(configPath);
        loaded.Reload();
        Assert.AreEqual(
            (PlayerPanelState)8,
            loaded.PlayerPanelState,
            "The generated Settings wrapper must consume the in-memory normalized value even when persistence fails.");
    }
    private static void AssertExpandedViewAndAutoToggleRoundTrip(string configPath)
    {
        File.Delete(configPath);
        TestSettingsFactory.OpenSettings(configPath).Commit(
            (nameof(Settings.PlayerPanelExpandedView), PlayerPanelExpandedView.SOUND_ONLY),
            (nameof(Settings.AutoTogglePlayerPanel), false));

        Settings reloaded = TestSettingsFactory.OpenSettings(configPath);
        reloaded.Reload();
        Assert.AreEqual(PlayerPanelExpandedView.SOUND_ONLY, reloaded.PlayerPanelExpandedView);
        Assert.IsFalse(reloaded.AutoTogglePlayerPanel);
        Assert.IsFalse(File.ReadAllText(configPath).Contains("BeMusicSeeker.Models.PlayerPanelExpandedView", StringComparison.Ordinal));

        File.Delete(configPath);
        Settings defaults = TestSettingsFactory.OpenSettings(configPath);
        Assert.AreEqual(PlayerPanelExpandedView.BMS_PLAYER, defaults.PlayerPanelExpandedView);
        Assert.IsTrue(defaults.AutoTogglePlayerPanel);
    }

    private static string GetPlayerPanelStateValue(XDocument document)
    {
        return document.Root?
            .Element("userSettings")?
            .Element(PortableSettingsProvider.SettingsSectionName)?
            .Elements("setting")
            .Single(setting => string.Equals(
                (string?)setting.Attribute("name"),
                nameof(Settings.PlayerPanelState),
                StringComparison.Ordinal))
            .Element("value")?
            .Value ?? string.Empty;
    }

    private static void AssertRoundTrips(
        string configPath,
        string persistedValue,
        PlayerPanelState expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        CreateConfig(persistedValue).Save(configPath);

        Settings loaded = TestSettingsFactory.OpenSettings(configPath);
        loaded.Reload();
        Assert.AreEqual(expected, loaded.PlayerPanelState);

        loaded.PlayerPanelState = expected == PlayerPanelState.TITLE_SMALL
            ? PlayerPanelState.TITLE_LARGE
            : PlayerPanelState.TITLE_SMALL;
        loaded.PlayerPanelState = expected;
        loaded.Save();
        Assert.AreEqual(
            persistedValue,
            XDocument.Load(configPath)
                .Root?
                .Element("userSettings")?
                .Element(PortableSettingsProvider.SettingsSectionName)?
                .Elements("setting")
                .Single(setting => string.Equals(
                    (string?)setting.Attribute("name"),
                    "PlayerPanelState",
                    StringComparison.Ordinal))
                .Element("value")?
                .Value);

        Settings reloaded = TestSettingsFactory.OpenSettings(configPath);
        reloaded.Reload();
        Assert.AreEqual(expected, reloaded.PlayerPanelState);
    }

    private static XDocument CreateConfig(string persistedValue)
    {
        return new XDocument(
            new XElement(
                "configuration",
                new XElement(
                    "userSettings",
                    new XElement(
                        PortableSettingsProvider.SettingsSectionName,
                        new XElement(
                            "setting",
                            new XAttribute("name", "PlayerPanelState"),
                            new XAttribute("serializeAs", "String"),
                            new XElement("value", persistedValue))))));
    }
}
