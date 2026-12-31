using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

/// <remarks>原文保全・置換・退避の失敗境界は実ファイルの共有条件が必要です。独立した設定ファイルと provider を使って後片付けします。</remarks>
[TestClass]
public sealed class PortableSettingsPersistenceTests
{
    /// <summary>旧設定ファイルで本人IR取得とオフライン順位推定がONでも、起動用の順位キャッシュ更新は保存済みの順位設定に従います。</summary>
    /// <remarks>設定ファイルから起動用のオプションへの読取りを確認します。順位更新の実行条件は起動試験で確認します。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RetiredIrSettingsAllowStartupRankingPreferenceToLoad(bool updateRankingCache)
    {
        using var files = new SettingsFiles();
        const string retiredPersonalIrSetting = "EnableDownloadLr2IrScoreAndDetectUnsent";
        const string retiredOfflineRankingSetting = "EstimateOfflineScoreRanking";
        File.WriteAllText(files.Path, $"""
            <configuration>
              <userSettings>
                <BeMusicSeeker.Properties.Settings>
                  <setting name="{retiredPersonalIrSetting}" serializeAs="String"><value>True</value></setting>
                  <setting name="{retiredOfflineRankingSetting}" serializeAs="String"><value>True</value></setting>
                  <setting name="UpdateLr2IrRankingCacheOnStartup" serializeAs="String"><value>{updateRankingCache}</value></setting>
                </BeMusicSeeker.Properties.Settings>
              </userSettings>
            </configuration>
            """);
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsNull(settings.Properties[retiredPersonalIrSetting]);
        Assert.IsNull(settings.Properties[retiredOfflineRankingSetting]);
        Assert.AreEqual(updateRankingCache, BmsLibraryOptionsSnapshot.CreateCurrent(settings).UpdateLr2IrRankingCacheOnStartup);
    }

    /// <summary>局所保存は成功した対象だけを既存readerへ公開し、別wrapperの直近保存・未知キーと、同値保存時の媒体を保持します。</summary>
    [TestMethod]
    public void CommitPublishesOnlySelectedValuesAndKeepsLatestUnrelatedValues()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US").Replace("</BeMusicSeeker", "<setting name=\"FutureKey\" serializeAs=\"String\"><value>retain</value></setting></BeMusicSeeker"));
        Settings first = TestSettingsFactory.OpenSettings(files.Path);
        Settings second = TestSettingsFactory.OpenSettings(files.Path);
        _ = first.PlayerMixerThreadCount;
        _ = second.Lang;
        first.Commit((nameof(Settings.Lang), "fr-FR"));
        second.Commit((nameof(Settings.PlayerMixerThreadCount), 3));
        Assert.AreEqual("fr-FR", first.Lang);
        Assert.AreEqual("en-US", second.Lang, "対象外のreader値を再読込みしません。");
        Assert.AreEqual("fr-FR", TestSettingsFactory.OpenSettings(files.Path).Lang);
        Assert.AreEqual(3, TestSettingsFactory.OpenSettings(files.Path).PlayerMixerThreadCount);
        Assert.AreEqual("retain", XDocument.Load(files.Path).Descendants("setting").Single(e => (string?)e.Attribute("name") == "FutureKey").Element("value")!.Value);
        byte[] before = File.ReadAllBytes(files.Path);
        using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            second.Commit((nameof(Settings.PlayerMixerThreadCount), 3));
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
    }

    /// <summary>一組の保存失敗は確定readerと媒体の両方を旧値に保ち、以後の無関係な画面外保存に失敗候補を混ぜません。</summary>
    [TestMethod]
    public void CommitFailureDoesNotPublishOrLeakIntoLaterRuntimeSave()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US"));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        using (File.Open(files.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsExactly<PortableSettingsException>(() => settings.Commit(
                (nameof(Settings.Lang), "fr-FR"), (nameof(Settings.PlayerMixerThreadCount), 3)));
        }
        Assert.AreEqual("en-US", settings.Lang);
        Assert.AreEqual(1, settings.PlayerMixerThreadCount);
        settings.ShowNewPackageInstallConfirmMsg = false;
        settings.Save();
        Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("en-US", loaded.Lang);
        Assert.AreEqual(1, loaded.PlayerMixerThreadCount);
        Assert.IsFalse(loaded.ShowNewPackageInstallConfirmMsg);
    }

    /// <summary>画面外の古いwrapperからの保存は、自身が変更した項目だけを更新し別項目の最新保存を維持します。</summary>
    [TestMethod]
    public void RuntimeSaveDoesNotOverwriteLatestConfirmedSettingFromAnotherWrapper()
    {
        using var files = new SettingsFiles();
        Settings first = TestSettingsFactory.OpenSettings(files.Path);
        Settings runtime = TestSettingsFactory.OpenSettings(files.Path);
        _ = runtime.Lang;
        first.Commit((nameof(Settings.Lang), "fr-FR"));
        runtime.PlayerMixerThreadCount = 3;
        runtime.Save();
        Assert.AreEqual("fr-FR", TestSettingsFactory.OpenSettings(files.Path).Lang);
        Assert.AreEqual(3, TestSettingsFactory.OpenSettings(files.Path).PlayerMixerThreadCount);
    }

    /// <summary>異文化でdouble/floatの精度と利用者の言語・品質・確認設定・全有効thread数を実保存し、新providerでの復元、未知キーと一時ファイル回収を確認します。</summary>
    [TestMethod]
    [DataRow("ja-JP", "de-DE")]
    [DataRow("de-DE", "fr-FR")]
    [DataRow("th-TH", "en-US")]
    public void SaveRoundTripsThroughFreshGeneratedSettingsAndPreservesUnknownKeys(string saveCulture, string readCulture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            using var files = new SettingsFiles();
            File.WriteAllText(files.Path, Config("Lang", "en-US").Replace("</BeMusicSeeker", "<setting name=\"FutureKey\" serializeAs=\"String\"><value>retain</value></setting></BeMusicSeeker"));
            Settings settings = TestSettingsFactory.OpenSettings(files.Path);
            settings.Lang = "fr-FR";
            settings.PlayerResamplingQuality = 4;
            settings.ShowNewPackageInstallConfirmMsg = false;
            settings.RequireCompleteUsedResourcesForAutoInstall = true;
            settings.AutoInstallAfterAutomaticEstimation = true;
            double width = double.BitIncrement(250.5d);
            float quality = float.BitIncrement(0.8f);
            settings.TreeViewWidth = width;
            settings.EncoderQuality = quality;
            // 空白と非ASCIIを含む絶対パスも、一時フォルダの指定として加工なしで往復する。
            const string tempDirectoryPath = @"C:\Temp Folder\一時 フォルダ";
            settings.TempDirectoryPath = tempDirectoryPath;
            settings.AutoCleanTempDirectory = false;
            // 有効な 1〜4 thread の利用者値をすべて保持し、同じ値への正規化で隠さないことを確認します。
            foreach (int threadCount in Enumerable.Range(1, 4))
            {
                settings.PlayerMixerThreadCount = threadCount;
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(saveCulture);
                settings.Save();
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(readCulture);
                Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
                Assert.AreEqual(BitConverter.DoubleToInt64Bits(width), BitConverter.DoubleToInt64Bits(loaded.TreeViewWidth));
                Assert.AreEqual(BitConverter.SingleToInt32Bits(quality), BitConverter.SingleToInt32Bits(loaded.EncoderQuality));
                Assert.AreEqual("fr-FR", loaded.Lang);
                Assert.IsFalse(loaded.ShowNewPackageInstallConfirmMsg);
                Assert.IsTrue(loaded.RequireCompleteUsedResourcesForAutoInstall);
                Assert.IsTrue(loaded.AutoInstallAfterAutomaticEstimation);
                Assert.AreEqual(4, loaded.PlayerResamplingQuality, "既存の有効な品質4は新しい既定値2へ移行せず保持します。");
                Assert.AreEqual(threadCount, loaded.PlayerMixerThreadCount);
                Assert.AreEqual(tempDirectoryPath, loaded.TempDirectoryPath);
                Assert.IsFalse(loaded.AutoCleanTempDirectory);
            }
            settings.ShowNewPackageInstallConfirmMsg = true;
            settings.AutoInstallAfterAutomaticEstimation = false;
            settings.Save();
            Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).ShowNewPackageInstallConfirmMsg);
            Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).AutoInstallAfterAutomaticEstimation);
            Assert.AreEqual("retain", XDocument.Load(files.Path).Descendants("setting").Single(e => (string?)e.Attribute("name") == "FutureKey").Element("value")!.Value);
            Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>旧ファイルのフォント名は通常UIだけに読み込み、新しい一覧用の値は既定になります。両方の保存では空白を除き、未知の名前と大文字小文字を保ちます。</summary>
    [TestMethod]
    public void FontFamilySettings_KeepLegacyUiValueAndNormalizeEachNameIndependently()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("AppearanceFontFamily", "  BeMusicSeeker No Such Font  "));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("BeMusicSeeker No Such Font", settings.AppearanceFontFamily);
        Assert.AreEqual(string.Empty, settings.CustomTableFontFamily);

        settings.AppearanceFontFamily = "  arial  ";
        settings.CustomTableFontFamily = "  BeMusicSeeker Other Font  ";
        settings.Save();
        Settings fresh = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("arial", (string)fresh["AppearanceFontFamily"]);
        Assert.AreEqual("BeMusicSeeker Other Font", (string)fresh["CustomTableFontFamily"]);

        settings.AppearanceFontFamily = "  BeMusicSeeker No Such Font  ";
        settings.CustomTableFontFamily = "  meiryo ui  ";
        settings.Save();
        fresh = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("BeMusicSeeker No Such Font", (string)fresh["AppearanceFontFamily"]);
        Assert.AreEqual("meiryo ui", (string)fresh["CustomTableFontFamily"]);
        fresh["CustomTableFontFamily"] = " Arial ";
        Assert.AreEqual("Arial", fresh.CustomTableFontFamily);

        settings.AppearanceFontFamily = null;
        settings.CustomTableFontFamily = null;
        settings.Save();
        fresh = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(string.Empty, fresh.AppearanceFontFamily);
        Assert.AreEqual(string.Empty, fresh.CustomTableFontFamily);
    }

    /// <summary>ファイルなしと旧ファイルの個別キー欠損で互換既定を利用し、確認・音声・通信・一時フォルダ設定が未初期化になる誤りを検出します。</summary>
    [TestMethod]
    public void MissingFileAndIndividualKeyUseDefaults()
    {
        using var files = new SettingsFiles();
        string defaultLanguage = TestSettingsFactory.OpenSettings(files.Path).Lang;
        Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).AutoInstallAfterAutomaticEstimation, "新規利用で自動導入を有効にしません。");
        Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).RequireCompleteUsedResourcesForAutoInstall);
        Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).ShowNewPackageInstallConfirmMsg);
        File.WriteAllText(files.Path, Config());
        Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).AutoInstallAfterAutomaticEstimation, "旧設定のキー欠損で自動導入を有効にしません。");
        Assert.AreEqual(defaultLanguage, TestSettingsFactory.OpenSettings(files.Path).Lang);
        Assert.IsFalse(TestSettingsFactory.OpenSettings(files.Path).RequireCompleteUsedResourcesForAutoInstall);
        Assert.IsNull(TestSettingsFactory.OpenSettings(files.Path).AssemblyVersion);
        Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).ShowNewPackageInstallConfirmMsg);
        Assert.AreEqual(2, TestSettingsFactory.OpenSettings(files.Path).PlayerResamplingQuality);
        Assert.AreEqual(1, TestSettingsFactory.OpenSettings(files.Path).PlayerMixerThreadCount);
        Assert.AreEqual(99, TestSettingsFactory.OpenSettings(files.Path).InstallDestinationAutoApplyMinAudioHealth);
        Assert.AreEqual(99, TestSettingsFactory.OpenSettings(files.Path).AutoNewInstallMinAudioHealth);
        Assert.AreEqual(string.Empty, TestSettingsFactory.OpenSettings(files.Path).TempDirectoryPath, "旧設定のキー欠損では一時フォルダは既定（空文字、nullではない）です。");
        Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).AutoCleanTempDirectory, "旧設定のキー欠損では従来どおり自動で整理します。");
        AssertNetworkDefaults(TestSettingsFactory.OpenSettings(files.Path), "旧設定のキー欠損");
        Assert.AreEqual("Written,Ogg,Wav,Flac,Mp3", TestSettingsFactory.OpenSettings(files.Path).AudioCandidateOrder, "旧設定のキー欠損では既定の照合順です。");
        File.Delete(files.Path);
        Assert.AreEqual(string.Empty, TestSettingsFactory.OpenSettings(files.Path).TempDirectoryPath, "ファイルなしでは一時フォルダは既定（空文字、nullではない）です。");
        Assert.IsTrue(TestSettingsFactory.OpenSettings(files.Path).AutoCleanTempDirectory);
        AssertNetworkDefaults(TestSettingsFactory.OpenSettings(files.Path), "ファイルなし");
        Assert.AreEqual("Written,Ogg,Wav,Flac,Mp3", TestSettingsFactory.OpenSettings(files.Path).AudioCandidateOrder, "ファイルなしでは既定の照合順です。");
    }

    /// <summary>通信設定の既定値を、実装の定数ではなく仕様の数値と収集元で確認します。</summary>
    private static void AssertNetworkDefaults(Settings settings, string condition)
    {
        Assert.AreEqual(32, settings.ExternalTableSyncMaxConcurrency, condition);
        Assert.AreEqual(512, settings.UrlDownloadMaxFileSizeMiB, condition);
        Assert.AreEqual(10, settings.UrlDownloadPageLimitMiB, condition);
        Assert.AreEqual(30, settings.UrlDownloadIdleTimeoutSeconds, condition);
        Assert.AreEqual(5, settings.PlaylistUrlImportConcurrency, condition);
        Assert.AreEqual(300, settings.ExternalTableRequestTimeoutSeconds, condition);
        Assert.AreEqual(10, settings.ExternalTableHtmlLimitMiB, condition);
        Assert.AreEqual(100, settings.ExternalTableJsonLimitMiB, condition);
        Assert.AreEqual(5, settings.BmsCollectionConcurrency, condition);
        Assert.AreEqual(5, settings.UrlDownloadHostConcurrency, condition);
        Assert.AreEqual(600, settings.BmsSearchRequestIntervalMilliseconds, condition);
        AssertCollectionSources(settings, ("GingerRush", true), ("Konmai", false), ("Urls", true), ("BmsSearch", true), ("Lr2Ir", true));
        foreach (PlaylistUrlAcquisitionOptionsSnapshot snapshot in new[] { new PlaylistUrlAcquisitionOptionsSnapshot(), PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings) })
        {
            Assert.AreEqual(10 * 1048576, snapshot.MaxPageSizeBytes, condition);
            Assert.AreEqual(5, snapshot.CollectionConcurrency, condition);
            Assert.AreEqual(5, snapshot.ManualImportConcurrency, condition);
            Assert.AreEqual(5, snapshot.HostConcurrency, condition);
            Assert.AreEqual(TimeSpan.FromMilliseconds(600), snapshot.BmsSearchRequestInterval, condition);
            CollectionAssert.AreEqual(new[] { "GingerRush", "Urls", "BmsSearch", "Lr2Ir" }, snapshot.EnabledCollectionSources.ToArray(), condition);
        }
    }

    /// <summary>通信設定の範囲外・整数以外の保存値は読込み時に既定値になり、下限・上限ちょうどはそのまま保持します。他の設定キーと未知キーは保持し、起動失敗やファイル全体の初期化にしません。</summary>
    /// <remarks>
    /// 下限-1・上限+1・0・負数・整数以外（abc・1.5・空）・int32とint64を超える桁を、各通信設定の実ファイルと実providerで確認します。
    /// 範囲外を上限・下限へ丸める誤りと、不正値で設定全体を読めなくする誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow("ExternalTableSyncMaxConcurrency", 32, 1, 64)]
    [DataRow("UrlDownloadMaxFileSizeMiB", 512, 1, 16384)]
    [DataRow("UrlDownloadPageLimitMiB", 10, 1, 512)]
    [DataRow("UrlDownloadIdleTimeoutSeconds", 30, 5, 600)]
    [DataRow("PlaylistUrlImportConcurrency", 5, 1, 16)]
    [DataRow("ExternalTableRequestTimeoutSeconds", 300, 10, 3600)]
    [DataRow("ExternalTableHtmlLimitMiB", 10, 1, 512)]
    [DataRow("ExternalTableJsonLimitMiB", 100, 1, 512)]
    [DataRow("BmsCollectionConcurrency", 5, 1, 16)]
    [DataRow("UrlDownloadHostConcurrency", 5, 1, 16)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", 600, 0, 10000)]
    public void NetworkSettingsInvalidFileValuesUseDefaultsAndBoundariesAreKept(string key, int defaultValue, int minimum, int maximum)
    {
        using var files = new SettingsFiles();
        int Read(string raw)
        {
            File.WriteAllText(files.Path, Config(key, raw).Replace("</BeMusicSeeker", "<setting name=\"Lang\" serializeAs=\"String\"><value>fr-FR</value></setting><setting name=\"FutureKey\" serializeAs=\"String\"><value>retain</value></setting></BeMusicSeeker"));
            Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
            Assert.AreEqual("fr-FR", loaded.Lang, "他の設定キーは保持します。");
            return (int)typeof(Settings).GetProperty(key)!.GetValue(loaded)!;
        }
        string[] invalid =
        [
            (minimum - 1).ToString(CultureInfo.InvariantCulture), (maximum + 1).ToString(CultureInfo.InvariantCulture),
            "0", "-1", "abc", "1.5", "", "2147483648", "99999999999999999999"
        ];
        // 照会間隔の0は有効値なので、範囲内の整数は無効値の一覧から外します。
        invalid = invalid.Where(raw => !(int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= minimum && number <= maximum))
            .Distinct().ToArray();
        foreach (string raw in invalid)
        {
            Assert.AreEqual(defaultValue, Read(raw), "不正値 '" + raw + "' は既定値になります。");
        }
        Assert.AreEqual(minimum, Read(minimum.ToString(CultureInfo.InvariantCulture)));
        Assert.AreEqual(maximum, Read(maximum.ToString(CultureInfo.InvariantCulture)));
        Assert.AreEqual("retain", XDocument.Load(files.Path).Descendants("setting").Single(e => (string?)e.Attribute("name") == "FutureKey").Element("value")!.Value);
    }

    /// <summary>配布ページ上限の型付き読み書きでは、範囲外の値を既定値にします。読込みの正規化だけでは見つからないアクセサーでの検査漏れを検出します。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(513)]
    public void UrlDownloadPageLimitTypedAccessUsesDefaultForOutOfRangeValues(int invalid)
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings[nameof(Settings.UrlDownloadPageLimitMiB)] = invalid;
        Assert.AreEqual(10, settings.UrlDownloadPageLimitMiB);

        settings.UrlDownloadPageLimitMiB = invalid;
        Assert.AreEqual(10, (int)settings[nameof(Settings.UrlDownloadPageLimitMiB)]);
    }

    /// <summary>型付き設定の代入を通らずに入った整数設定を取得します。範囲外の値を既定値にし、両端を保持します。照会間隔の0は有効値です。</summary>
    [TestMethod]
    [DataRow("PlaylistUrlImportConcurrency", 0, 5)]
    [DataRow("PlaylistUrlImportConcurrency", 17, 5)]
    [DataRow("PlaylistUrlImportConcurrency", 1, 1)]
    [DataRow("PlaylistUrlImportConcurrency", 16, 16)]
    [DataRow("UrlDownloadHostConcurrency", 0, 5)]
    [DataRow("UrlDownloadHostConcurrency", 17, 5)]
    [DataRow("UrlDownloadHostConcurrency", 1, 1)]
    [DataRow("UrlDownloadHostConcurrency", 16, 16)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", -1, 600)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", 10001, 600)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", 0, 0)]
    [DataRow("BmsSearchRequestIntervalMilliseconds", 10000, 10000)]
    public void IntegerSettingTypedReadNormalizesOnlyOutOfRangeValues(string key, int raw, int expected)
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings[key] = raw;

        Assert.AreEqual(expected, (int)typeof(Settings).GetProperty(key)!.GetValue(settings)!);
    }

    /// <summary>旧ファイルへ既定値と異なる通信設定を保存し、新しい読取り口と操作時の単位への変換を確認します。他の設定キーと未知キーも保存後に保持します。</summary>
    /// <remarks>1ファイル上限の桁あふれ、配布ページ上限の範囲端の欠落、別の本文上限や単位の取り違えを検出します。</remarks>
    [TestMethod]
    public void NetworkSettingsRoundTripAndMapToOperationValues()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "fr-FR").Replace("</BeMusicSeeker",
            "<setting name=\"FutureKey\" serializeAs=\"String\"><value>retain</value></setting></BeMusicSeeker"));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.ExternalTableSyncMaxConcurrency = 5;
        settings.UrlDownloadMaxFileSizeMiB = 2048;
        settings.UrlDownloadPageLimitMiB = 23;
        settings.UrlDownloadIdleTimeoutSeconds = 45;
        settings.ExternalTableRequestTimeoutSeconds = 900;
        settings.ExternalTableHtmlLimitMiB = 3;
        settings.ExternalTableJsonLimitMiB = 200;
        settings.UrlDownloadHostConcurrency = 7;
        settings.BmsSearchRequestIntervalMilliseconds = 1500;
        settings.Save();
        var before = PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings);
        settings.UrlDownloadHostConcurrency = 9;
        settings.BmsSearchRequestIntervalMilliseconds = 100;
        Assert.AreEqual(7, before.HostConcurrency, "作成済みのスナップショットは設定の変更に追従しません。");
        Assert.AreEqual(TimeSpan.FromMilliseconds(1500), before.BmsSearchRequestInterval);
        var after = PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings);
        Assert.AreEqual(9, after.HostConcurrency);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), after.BmsSearchRequestInterval);
        settings.UrlDownloadHostConcurrency = 7;
        settings.BmsSearchRequestIntervalMilliseconds = 1500;

        Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual("fr-FR", loaded.Lang);
        Assert.AreEqual("retain", XDocument.Load(files.Path).Descendants("setting")
            .Single(element => (string?)element.Attribute("name") == "FutureKey").Element("value")?.Value);
        Assert.AreEqual(5, loaded.ExternalTableSyncMaxConcurrency);
        Assert.AreEqual(2048, loaded.UrlDownloadMaxFileSizeMiB);
        Assert.AreEqual(23, loaded.UrlDownloadPageLimitMiB);
        Assert.AreEqual(45, loaded.UrlDownloadIdleTimeoutSeconds);
        Assert.AreEqual(7, loaded.UrlDownloadHostConcurrency);
        Assert.AreEqual(1500, loaded.BmsSearchRequestIntervalMilliseconds);
        Assert.AreEqual(7, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(loaded).HostConcurrency);
        Assert.AreEqual(TimeSpan.FromMilliseconds(1500), PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(loaded).BmsSearchRequestInterval);
        Assert.AreEqual(900, loaded.ExternalTableRequestTimeoutSeconds);
        Assert.AreEqual(3, loaded.ExternalTableHtmlLimitMiB);
        Assert.AreEqual(200, loaded.ExternalTableJsonLimitMiB);
        var acquisition = PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(loaded);
        Assert.AreEqual(2147483648L, acquisition.MaxFileSizeBytes);
        Assert.AreEqual(23 * 1048576, acquisition.MaxPageSizeBytes);
        Assert.AreEqual(TimeSpan.FromSeconds(45), acquisition.IdleTimeout);
        var external = PlaylistExternalNetworkOptionsSnapshot.CreateCurrent(loaded);
        Assert.AreEqual(5, external.MaxConcurrency);
        Assert.AreEqual(TimeSpan.FromSeconds(900), external.RequestTimeout);
        Assert.AreEqual(3 * 1048576, external.HtmlLimitBytes);
        Assert.AreEqual(200 * 1048576, external.JsonLimitBytes);

        // 上限ちょうどもそのまま保存し、1ファイル上限の最大値は long のバイト数で表します。
        loaded.UrlDownloadMaxFileSizeMiB = 16384;
        loaded.UrlDownloadPageLimitMiB = 512;
        loaded.ExternalTableJsonLimitMiB = 512;
        loaded.ExternalTableHtmlLimitMiB = 512;
        loaded.Save();
        Settings maximum = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(17179869184L, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(maximum).MaxFileSizeBytes);
        Assert.AreEqual(536870912, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(maximum).MaxPageSizeBytes);
        Assert.AreEqual(536870912, PlaylistExternalNetworkOptionsSnapshot.CreateCurrent(maximum).JsonLimitBytes);
        Assert.AreEqual(536870912, PlaylistExternalNetworkOptionsSnapshot.CreateCurrent(maximum).HtmlLimitBytes);

        maximum.UrlDownloadPageLimitMiB = 1;
        maximum.Save();
        Settings minimum = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(1048576, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(minimum).MaxPageSizeBytes);
    }

    /// <summary>
    /// 無効行を含む優先順の移動と有効性の変更を一項目として実保存し、再読込み後の表示用順序と操作用の有効分を確認します。
    /// 全無効を既定に戻す誤りと、後の設定保存で進行中の操作の並列数や収集順が変わる誤りを検出します。
    /// </summary>
    [TestMethod]
    public void CollectionSettingsRoundTripPreservesDisabledOrderAndOperationSnapshot()
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        var original = PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings);
        BmsCollectionSource[] rows = BmsCollectionSource.Decode(settings.BmsCollectionSources);
        (rows[1], rows[2]) = (rows[2], rows[1]);
        rows[0] = rows[0] with { IsEnabled = false };
        rows[2] = rows[2] with { IsEnabled = true };
        settings.Commit((nameof(Settings.BmsCollectionSources), BmsCollectionSource.Encode(rows)));
        Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
        AssertCollectionSources(loaded, ("GingerRush", false), ("Urls", true), ("Konmai", true), ("BmsSearch", true), ("Lr2Ir", true));
        Assert.AreEqual(5, loaded.BmsCollectionConcurrency, "収集元の保存で並列数を変更しません。");

        loaded.Commit((nameof(Settings.BmsCollectionConcurrency), 16));
        Settings reloaded = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(5, reloaded.PlaylistUrlImportConcurrency, "自動収集の並列数を変えても手動取り込みの数は変わりません。");
        reloaded.Commit((nameof(Settings.PlaylistUrlImportConcurrency), 2));
        reloaded = TestSettingsFactory.OpenSettings(files.Path);
        var changed = PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(reloaded);
        Assert.AreEqual(16, changed.CollectionConcurrency);
        Assert.AreEqual(2, changed.ManualImportConcurrency);
        CollectionAssert.AreEqual(new[] { "Urls", "Konmai", "BmsSearch", "Lr2Ir" }, changed.EnabledCollectionSources.ToArray());

        reloaded.Commit((nameof(Settings.BmsCollectionSources), BmsCollectionSource.Encode(rows.Select(source => source with { IsEnabled = false }))));
        Settings disabled = TestSettingsFactory.OpenSettings(files.Path);
        AssertCollectionSources(disabled, ("GingerRush", false), ("Urls", false), ("Konmai", false), ("BmsSearch", false), ("Lr2Ir", false));
        Assert.AreEqual(0, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(disabled).EnabledCollectionSources.Count);
        Assert.AreEqual(16, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(disabled).CollectionConcurrency);
        CollectionAssert.AreEqual(new[] { "GingerRush", "Urls", "BmsSearch", "Lr2Ir" }, original.EnabledCollectionSources.ToArray());
        Assert.AreEqual(5, original.CollectionConcurrency);
        Assert.AreEqual(5, original.ManualImportConcurrency);
        CollectionAssert.AreEqual(new[] { "Urls", "Konmai", "BmsSearch", "Lr2Ir" }, changed.EnabledCollectionSources.ToArray());
    }

    /// <summary>キーが存在する設定から未知・欠落の収集元を有効にしないことを、空値・不明な値・一部だけ有効な実ファイルで確認します。</summary>
    [TestMethod]
    [DataRow("")]
    [DataRow("unknown,--Lr2Ir")]
    [DataRow("BmsSearch,-Urls,unknown,Konmai")]
    public void InvalidOrPartialCollectionSettingDoesNotEnableUnspecifiedSources(string raw)
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config(nameof(Settings.BmsCollectionSources), raw));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        if (raw.StartsWith("BmsSearch", StringComparison.Ordinal))
        {
            AssertCollectionSources(settings, ("BmsSearch", true), ("Urls", false), ("Konmai", true), ("GingerRush", false), ("Lr2Ir", false));
            CollectionAssert.AreEqual(new[] { "BmsSearch", "Konmai" }, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings).EnabledCollectionSources.ToArray());
        }
        else
        {
            AssertCollectionSources(settings, ("GingerRush", false), ("Konmai", false), ("Urls", false), ("BmsSearch", false), ("Lr2Ir", false));
            Assert.AreEqual(0, PlaylistUrlAcquisitionOptionsSnapshot.CreateCurrent(settings).EnabledCollectionSources.Count);
        }
    }

    private static void AssertCollectionSources(Settings settings, params (string Id, bool IsEnabled)[] expected)
        => CollectionAssert.AreEqual(expected, BmsCollectionSource.Decode(settings.BmsCollectionSources).Select(source => (source.Id, source.IsEnabled)).ToArray());

    /// <summary>新規と旧設定のキー欠損では不要ファイルの除外がONになり、明示保存したOFFが新しいreaderと次の操作へ渡ります。誤った既定値、OFFの消失、捕捉済みの値の更新を検出します。</summary>
    [TestMethod]
    public void InstallFileExclusionDefaultsToEnabledAndPersistsExplicitDisable()
    {
        using var files = new SettingsFiles();
        Assert.IsFalse(File.Exists(files.Path));
        Settings newSettings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsTrue(newSettings.ExcludeUnnecessaryInstallFiles);
        Assert.IsTrue(BmsLibraryOptionsSnapshot.CreateCurrent(newSettings).ExcludeUnnecessaryInstallFiles);

        File.WriteAllText(files.Path, Config(nameof(Settings.Lang), "en-US"));
        Settings legacy = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsTrue(legacy.ExcludeUnnecessaryInstallFiles);
        var before = BmsLibraryOptionsSnapshot.CreateCurrent(legacy);
        Assert.IsTrue(before.ExcludeUnnecessaryInstallFiles);

        legacy.Commit((nameof(Settings.ExcludeUnnecessaryInstallFiles), false));
        Settings saved = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsFalse(saved.ExcludeUnnecessaryInstallFiles);
        Assert.IsFalse(BmsLibraryOptionsSnapshot.CreateCurrent(saved).ExcludeUnnecessaryInstallFiles);
        Assert.IsTrue(before.ExcludeUnnecessaryInstallFiles);
    }

    /// <summary>旧設定の欠損キーは無効化OFF・移動ONで読み、反転した値を新しいreaderと操作スナップショットへ渡します。誤った既定値、二項目の取り違え、捕捉済みの値の更新を検出します。</summary>
    [TestMethod]
    public void NestedChartIntakeRoundTripsBothSettings()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config());
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsFalse(settings.DisableZeroNoteNestedCharts);
        Assert.IsTrue(settings.MoveNestedChartsWithMissingAudio);
        var before = BmsLibraryOptionsSnapshot.CreateCurrent(settings);

        settings.DisableZeroNoteNestedCharts = true;
        settings.MoveNestedChartsWithMissingAudio = false;
        settings.Save();

        Settings fresh = TestSettingsFactory.OpenSettings(files.Path);
        Assert.IsTrue(fresh.DisableZeroNoteNestedCharts);
        Assert.IsFalse(fresh.MoveNestedChartsWithMissingAudio);
        var after = BmsLibraryOptionsSnapshot.CreateCurrent(fresh);
        Assert.IsTrue(after.DisableZeroNoteNestedCharts);
        Assert.IsFalse(after.MoveNestedChartsWithMissingAudio);
        Assert.IsFalse(before.DisableZeroNoteNestedCharts);
        Assert.IsTrue(before.MoveNestedChartsWithMissingAudio);
    }

    /// <summary>条件：サウンドセットディレクトリのキーがない旧設定を開き、消失したフォルダを含む二件を保存する。旧設定は空で読み、二件は新しいreaderと操作スナップショットへそのまま渡り、捕捉済みの値は変わりません。</summary>
    [TestMethod]
    public void SoundSetDirectoriesRoundTripIncludingMissingFolders()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config());
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        Assert.AreEqual(string.Empty, settings.SoundSetDirectories);
        var before = BmsLibraryOptionsSnapshot.CreateCurrent(settings);
        string[] directories = [Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N")), @"C:\Songs\Music Box"];
        settings.SoundSetDirectories = StandaloneBmsRootPathSettings.Serialize(directories);
        settings.Save();

        Settings fresh = TestSettingsFactory.OpenSettings(files.Path);
        CollectionAssert.AreEqual(directories, new BmsRootRegistrationStore(fresh, () => null).CaptureSoundSetDirectories().ToArray());
        var after = BmsLibraryOptionsSnapshot.CreateCurrent(fresh);
        Assert.IsTrue(directories.All(after.IsSoundSetDirectory));
        Assert.IsFalse(directories.Any(before.IsSoundSetDirectory));
    }

    /// <summary>新規と旧設定の欠如は既定の99%で読み、有効な90/97/100と範囲外の保存値を実保存・新reader・操作snapshotへそのまま渡し、黙った丸めと、導入先の自動設定と自動新規インストールの二つの閾値の相互影響を検出します。</summary>
    // 引数は検査する設定キー。もう一方のキーは既定99のまま変わらないことも確認する。
    [TestMethod]
    [DataRow("InstallDestinationAutoApplyMinAudioHealth")]
    [DataRow("AutoNewInstallMinAudioHealth")]
    public void AudioThresholdRoundTripsWithoutNormalizingInvalidValues(string key)
    {
        static int Read(Settings settings, string name) => name == "AutoNewInstallMinAudioHealth"
            ? settings.AutoNewInstallMinAudioHealth : settings.InstallDestinationAutoApplyMinAudioHealth;
        static int ReadSnapshot(Settings settings, string name)
        {
            var snapshot = Models.BmsLibraryInternal.BmsLibraryOptionsSnapshot.CreateCurrent(settings);
            return name == "AutoNewInstallMinAudioHealth" ? snapshot.AutoNewInstallMinAudioHealth : snapshot.InstallDestinationAutoApplyMinAudioHealth;
        }
        string other = key == "AutoNewInstallMinAudioHealth" ? "InstallDestinationAutoApplyMinAudioHealth" : "AutoNewInstallMinAudioHealth";
        using var files = new SettingsFiles();
        Assert.AreEqual(99, Read(TestSettingsFactory.OpenSettings(files.Path), key));
        File.WriteAllText(files.Path, Config());
        Assert.AreEqual(99, Read(TestSettingsFactory.OpenSettings(files.Path), key));
        foreach (int threshold in new[] { 90, 97, 100, 89, 101 })
        {
            Settings settings = TestSettingsFactory.OpenSettings(files.Path);
            if (key == "AutoNewInstallMinAudioHealth") { settings.AutoNewInstallMinAudioHealth = threshold; }
            else { settings.InstallDestinationAutoApplyMinAudioHealth = threshold; }
            settings.Save();
            Settings loaded = TestSettingsFactory.OpenSettings(files.Path);
            Assert.AreEqual(threshold, Read(loaded, key));
            Assert.AreEqual(threshold, ReadSnapshot(loaded, key));
            Assert.AreEqual(99, Read(loaded, other), "他方の閾値は変わりません。");
            Assert.AreEqual(99, ReadSnapshot(loaded, other), "他方の閾値は操作snapshotでも変わりません。");
        }
    }

    /// <summary>欠落時は基本のみの1を使い、0～3と範囲外の-1/4を実providerから新readerへ補正せず保存・再読込みします。</summary>
    [TestMethod]
    public void StartupSortCachePriorityRoundTripsWithoutNormalizingInvalidValues()
    {
        using var files = new SettingsFiles();
        Assert.AreEqual(1, TestSettingsFactory.OpenSettings(files.Path).StartupSortCachePrewarmPriority);
        File.WriteAllText(files.Path, Config());
        Assert.AreEqual(1, TestSettingsFactory.OpenSettings(files.Path).StartupSortCachePrewarmPriority);
        foreach (int priority in new[] { 0, 1, 2, 3, -1, 4 })
        {
            Settings values = TestSettingsFactory.OpenSettings(files.Path);
            values.StartupSortCachePrewarmPriority = priority;
            values.Save();
            Assert.AreEqual(priority, TestSettingsFactory.OpenSettings(files.Path).StartupSortCachePrewarmPriority);
        }
    }

    /// <summary>不正 XML と必須構造の欠損を外部編集として置き、読込みと保存を Read 失敗にし元 bytes を既定値で上書きしないことを確認します。</summary>
    [TestMethod]
    [DataRow("<configuration>")]
    [DataRow("<other><userSettings><BeMusicSeeker.Properties.Settings /></userSettings></other>")]
    [DataRow("<configuration />")]
    [DataRow("<configuration><userSettings /></configuration>")]
    public void ExistingInvalidInputFailsReadAndSaveWithoutReplacingBytes(string input)
    {
        using var files = new SettingsFiles();
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Lang = "fr-FR"; // Materialize while missing, then model an external edit before Save.
        File.WriteAllText(files.Path, input);
        byte[] before = File.ReadAllBytes(files.Path);
        PortableSettingsException read = Assert.ThrowsExactly<PortableSettingsException>(() => _ = TestSettingsFactory.OpenSettings(files.Path).Lang);
        AssertFailure(read, files.Path, "Read");
        PortableSettingsException save = Assert.ThrowsExactly<PortableSettingsException>(() => settings.Save());
        AssertFailure(save, files.Path, "Read");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        Assert.AreEqual(1, Directory.GetFiles(files.Directory).Length);
    }

    /// <summary>保存値に XML 不可文字を含め、直列化失敗を Save として返して既存内容と一時ファイル回収を保つことを確認します。</summary>
    [TestMethod]
    public void SupportedStringSerializationFailurePreservesOriginalBytes()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US"));
        byte[] before = File.ReadAllBytes(files.Path);
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Lang = "invalid XML character: \u0001";
        AssertFailure(Assert.ThrowsExactly<PortableSettingsException>(() => settings.Save()), files.Path, "Save");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
    }

    /// <summary>読取り専用の実ファイルへ保存し、対象と原因を伴う Save 失敗を返して元 bytes を保持することを確認します。</summary>
    [TestMethod]
    public void ReadOnlySaveFailsWithPathAndCauseAndPreservesBytes()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US"));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Lang = "fr-FR";
        byte[] before = File.ReadAllBytes(files.Path);
        File.SetAttributes(files.Path, FileAttributes.ReadOnly);
        PortableSettingsException failure = Assert.ThrowsExactly<PortableSettingsException>(() => settings.Save());
        AssertFailure(failure, files.Path, "Save");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
    }

    /// <summary>排他ロック下で読込みと保存を要求し、読取り失敗を空設定へ置き換えず元ファイルを保持することを確認します。</summary>
    [TestMethod]
    public void ReadSharingFailureDoesNotBecomeEmptySettingsOrOverwriteInput()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US"));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Lang = "fr-FR";
        byte[] before = File.ReadAllBytes(files.Path);
        using (var blocker = new FileStream(files.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AssertFailure(Assert.ThrowsExactly<PortableSettingsException>(() => _ = TestSettingsFactory.OpenSettings(files.Path).Lang), files.Path, "Read");
            AssertFailure(Assert.ThrowsExactly<PortableSettingsException>(() => settings.Save()), files.Path, "Read");
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
    }

    /// <summary>書込みは許して置換を拒否する共有条件で保存し、直接上書きによる入力破壊を検出し、一時ファイルの回収を確認します。</summary>
    [TestMethod]
    public void ReplacementFailurePreservesBytesAndCleansTemporaryFile()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, Config("Lang", "en-US"));
        Settings settings = TestSettingsFactory.OpenSettings(files.Path);
        settings.Lang = "fr-FR";
        byte[] before = File.ReadAllBytes(files.Path);
        // 直接書込みはできるが置換できない条件にし、元ファイルを壊す実装を区別します。
        using (var blocker = new FileStream(files.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            AssertFailure(Assert.ThrowsExactly<PortableSettingsException>(() => settings.Save()), files.Path, "Save");
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
            Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
        }
    }

    /// <summary>異なる暦の文化でもGregorianのUTC名で破損XMLを二回保全し、新規作成前の警告・原文保持・旧設定非移入を確認します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("th-TH")]
    [DataRow("ar-SA")]
    public void StartupCorruptionWarnsWithPreservedBackupBeforeCreatingDefaultsAndNeverImportsLegacy(string cultureName)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            using var files = new SettingsFiles();
            byte[] corrupt = System.Text.Encoding.UTF8.GetBytes("<configuration><setting>lost?");
            string? earlierBackup = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                File.WriteAllBytes(files.Path, corrupt);
                string? backup = null;
                new PortableSettingsStartupFile(files.Path).Prepare(
                    () => Assert.Fail("Corrupt portable input must not import legacy settings."),
                    preserved =>
                    {
                        backup = preserved;
                        string backupName = System.IO.Path.GetFileName(preserved);
                        StringAssert.Matches(backupName, new System.Text.RegularExpressions.Regex(@"^user\.config\.broken-[0-9]{8}T[0-9]{13}Z-[a-f0-9]{32}$"));
                        var backupTime = DateTime.ParseExact(backupName.Substring("user.config.broken-".Length, 23), "yyyyMMddTHHmmssfffffffZ", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                        Assert.IsTrue(backupTime <= DateTime.UtcNow, "保全名はGregorianのUTC日時を使います。");
                        Assert.IsFalse(File.Exists(files.Path), "Warning must precede fresh creation and first getter.");
                        CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(preserved));
                        if (earlierBackup != null)
                        {
                            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(earlierBackup));
                        }
                    });
                Assert.IsNotNull(backup);
                Assert.AreNotEqual(earlierBackup, backup);
                Assert.IsNull(TestSettingsFactory.OpenSettings(files.Path).AssemblyVersion);
                Assert.AreEqual(0, XDocument.Load(files.Path).Descendants("setting").Count());
                earlierBackup = backup;
            }
            Assert.AreEqual(2, Directory.GetFiles(files.Directory, "user.config.broken-*").Length);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    /// <summary>XML として正常だが必須構造がない入力は Read 失敗とし、破損回復や旧設定輸入で元入力を置き換えないことを確認します。</summary>
    [TestMethod]
    [DataRow("<configuration />")]
    [DataRow("<configuration><userSettings /></configuration>")]
    public void StartupStructureFailureDoesNotQuarantineOrImport(string input)
    {
        int unexpectedNotificationCount = 0;
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, input);
        byte[] before = File.ReadAllBytes(files.Path);
        PortableSettingsException failure = Assert.ThrowsExactly<PortableSettingsException>(() =>
            new PortableSettingsStartupFile(files.Path).Prepare(
                () => Assert.Fail("Must not import."), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount)));
        AssertFailure(failure, files.Path, "Read");
        Assert.IsFalse(failure.InnerException is XmlException);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
        Assert.AreEqual(1, Directory.GetFiles(files.Directory).Length);
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>共有条件による Read 失敗と退避 rename 失敗の双方で、輸入・警告・新規作成を開始せず元入力を保つことを確認します。</summary>
    [TestMethod]
    public void StartupReadAndQuarantineFailuresDoNotWarnOrCreate()
    {
        int unexpectedNotificationCount = 0;
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, "<configuration>");
        byte[] before = File.ReadAllBytes(files.Path);
        foreach (FileShare share in new[] { FileShare.None, FileShare.Read })
        {
            using (var blocker = new FileStream(files.Path, FileMode.Open, FileAccess.Read, share))
            {
                PortableSettingsException failure = Assert.ThrowsExactly<PortableSettingsException>(() =>
                    new PortableSettingsStartupFile(files.Path).Prepare(
                        () => Assert.Fail("Must not import."), _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount)));
                AssertFailure(failure, files.Path, share == FileShare.None ? "Read" : "Quarantine");
            }
            CollectionAssert.AreEqual(before, File.ReadAllBytes(files.Path));
            Assert.AreEqual(1, Directory.GetFiles(files.Directory).Length);
        }
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    /// <summary>退避警告中に作成先を占有し、退避内容を保って Create 失敗を返し、成功や一時ファイル残存へ進まないことを確認します。</summary>
    [TestMethod]
    public void StartupFreshCreateFailureIsFatalAfterBackupAndWarning()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, "<configuration>");
        byte[] before = File.ReadAllBytes(files.Path);
        string? backup = null;
        PortableSettingsException failure = Assert.ThrowsExactly<PortableSettingsException>(() =>
            new PortableSettingsStartupFile(files.Path).Prepare(() => Assert.Fail("Must not import."), preserved =>
            {
                backup = preserved;
                Directory.CreateDirectory(files.Path); // External path occupation between notice and create.
            }));
        AssertFailure(failure, files.Path, "Create");
        Assert.IsNotNull(backup);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(backup));
        Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
    }

    /// <summary>回復警告中に別のファイルを公開し、後続の新規作成が競合内容を上書きせず Create 失敗になることを確認します。</summary>
    [TestMethod]
    public void FreshCreationDoesNotOverwriteAFilePublishedDuringRecoveryWarning()
    {
        using var files = new SettingsFiles();
        File.WriteAllText(files.Path, "<configuration>");
        byte[] concurrent = System.Text.Encoding.UTF8.GetBytes(Config("Lang", "fr-FR"));
        PortableSettingsException failure = Assert.ThrowsExactly<PortableSettingsException>(() =>
            new PortableSettingsStartupFile(files.Path).Prepare(() => Assert.Fail(), _ => File.WriteAllBytes(files.Path, concurrent)));
        AssertFailure(failure, files.Path, "Create");
        CollectionAssert.AreEqual(concurrent, File.ReadAllBytes(files.Path));
        Assert.AreEqual(0, Directory.GetFiles(files.Directory, "*.tmp").Length);
    }

    /// <summary>設定ファイルなしでは輸入判断を一回行って有効な初回設定構造を作り、欠損を破損扱いする誤りを検出します。</summary>
    [TestMethod]
    public void StartupMissingFileCreatesValidFirstRunConfiguration()
    {
        int unexpectedNotificationCount = 0;
        using var files = new SettingsFiles();
        int imports = 0;
        new PortableSettingsStartupFile(files.Path).Prepare(() => imports++, _ => System.Threading.Interlocked.Increment(ref unexpectedNotificationCount));
        Assert.AreEqual(1, imports);
        Assert.IsNull(TestSettingsFactory.OpenSettings(files.Path).AssemblyVersion);
        Assert.IsNotNull(XDocument.Load(files.Path).Root!.Element("userSettings")!.Element(PortableSettingsProvider.SettingsSectionName));
        Assert.AreEqual(0, unexpectedNotificationCount, "想定外の通知を呼び出しません。");
    }

    private static void AssertFailure(PortableSettingsException failure, string path, string operation)
    {
        Assert.AreEqual(path, failure.FilePath);
        Assert.AreEqual(operation, failure.Operation);
        Assert.IsNotNull(failure.InnerException);
        StringAssert.Contains(failure.Message, path);
    }

    private static string Config(string? key = null, string? value = null) =>
        "<configuration><userSettings><BeMusicSeeker.Properties.Settings>" +
        (key == null ? "" : $"<setting name=\"{key}\" serializeAs=\"String\"><value>{value}</value></setting>") +
        "</BeMusicSeeker.Properties.Settings></userSettings></configuration>";
}
