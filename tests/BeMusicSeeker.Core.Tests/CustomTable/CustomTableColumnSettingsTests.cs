using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Xml;
using System.Xml.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;


[TestClass]
public sealed class CustomTableColumnSettingsTests
{
    /// <summary>履歴のMD5/SHA256/RAWと既存Titleの利用者指定を実providerへ保存し、新wrapperと補完後も幅・順序・可視性を保持して実列へ反映します。</summary>
    [TestMethod]
    public void PlayHistoryHashLayouts_SaveAndReloadWithoutChangingExistingChoices()
    {
        string directory = TestSettingsFactory.CreateIsolatedSettingsDirectory();
        string path = Path.Combine(directory, "user.config");
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(path);
            var layouts = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
            layouts.Hash.Width = 173; layouts.Hash.DisplayIndex = 100; layouts.Hash.Visibility = Visibility.Visible;
            layouts.Sha256.Width = 279; layouts.Sha256.DisplayIndex = 101; layouts.Sha256.Visibility = Visibility.Hidden;
            layouts.PlayHistoryRawHash.Width = 191; layouts.PlayHistoryRawHash.DisplayIndex = 102; layouts.PlayHistoryRawHash.Visibility = Visibility.Visible;
            layouts.Title.Width = 181; layouts.Title.DisplayIndex = 103; layouts.Title.Visibility = Visibility.Visible;
            settings.PlayHistoryCustomTableColumnSettings = layouts; settings.Save();
            Settings reopened = TestSettingsFactory.OpenSettings(path);
            Settings.EnsureColumnSettingDefaults(reopened);
            CustomTableColumnSettings restored = reopened.PlayHistoryCustomTableColumnSettings;
            var columns = CustomTableColumnFactory.CreateMainColumns(restored).ToDictionary(column => column.Id);
            foreach ((string id, CustomTableColumnSettings.ColumnLayout actual, int width, int order, Visibility visible) in new[]
            {
                ("Hash", restored.Hash, 173, 100, Visibility.Visible), ("Sha256", restored.Sha256, 279, 101, Visibility.Hidden),
                ("RawHash", restored.PlayHistoryRawHash, 191, 102, Visibility.Visible), ("Title", restored.Title, 181, 103, Visibility.Visible)
            })
            {
                Assert.AreEqual(width, actual.Width); Assert.AreEqual(order, actual.DisplayIndex); Assert.AreEqual(visible, actual.Visibility);
                Assert.AreEqual(visible == Visibility.Visible, columns.ContainsKey(id));
                if (columns.TryGetValue(id, out CustomTableColumn? column)) { Assert.AreSame(actual, column.Layout); Assert.AreEqual(width, column.Width); Assert.AreEqual(order, column.DisplayIndex); }
            }
            restored.Sha256.Visibility = Visibility.Visible;
            CustomTableColumn sha = CustomTableColumnFactory.CreateMainColumns(restored).Single(column => column.Id == "Sha256");
            Assert.AreSame(restored.Sha256, sha.Layout); Assert.AreEqual(279, sha.Width); Assert.AreEqual(101, sha.DisplayIndex);
        }
        finally { if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); } }
    }

    /// <summary>実ランプ・BP・コンボ列を持たない旧版の設定を読み、既存の列設定を保ったまま3列を非表示で末尾に補います。変更した新しい設定は本番の保存経路で再読込みでき、リセットで実3列が既定表示に戻ります。</summary>
    [TestMethod]
    public void PlayHistoryActualResultLayouts_AppendHiddenToSavedLayoutAndRestoreUserChoices()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "user.config");
        File.Copy(SavedColumnSettingsFixturePath, path);
        Settings settings = TestSettingsFactory.OpenSettings(path);
        CustomTableColumnSettings before = settings.PlayHistoryCustomTableColumnSettings;
        var savedLayouts = GetActiveLayouts(before)
            .Where(item => item.Name is not (nameof(CustomTableColumnSettings.PlayHistoryPlayClear)
                or nameof(CustomTableColumnSettings.PlayHistoryPlayBp) or nameof(CustomTableColumnSettings.PlayHistoryPlayCombo)))
            .ToDictionary(item => item.Name, item => (item.Layout.Width, item.Layout.DisplayIndex, item.Layout.Visibility));
        int lastSavedIndex = savedLayouts.Values.Max(layout => layout.DisplayIndex);

        Settings.EnsureColumnSettingDefaults(settings);
        var store = new SettingsMainChartColumnSettingsStore(() => settings);
        CustomTableColumnSettings migrated = store.GetMain(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, reset: false);
        foreach ((string name, CustomTableColumnSettings.ColumnLayout layout) in GetActiveLayouts(migrated))
        {
            if (savedLayouts.TryGetValue(name, out (int Width, int DisplayIndex, Visibility Visibility) original))
            {
                Assert.AreEqual(original.Width, layout.Width, name);
                Assert.AreEqual(original.Visibility, layout.Visibility, name);
                if (original.DisplayIndex >= 0)
                {
                    Assert.AreEqual(original.DisplayIndex, layout.DisplayIndex, name);
                }
                else
                {
                    Assert.IsTrue(layout.DisplayIndex > lastSavedIndex, name);
                }
            }
        }

        string[] actualResultColumns = ["PlayClear", "PlayBp", "PlayCombo"];
        CustomTableColumnSettings.ColumnLayout[] migratedLayouts = [migrated.PlayHistoryPlayClear, migrated.PlayHistoryPlayBp, migrated.PlayHistoryPlayCombo];
        int lastExistingIndex = GetActiveLayouts(migrated)
            .Where(item => savedLayouts.ContainsKey(item.Name))
            .Max(item => item.Layout.DisplayIndex);
        for (int index = 0; index < migratedLayouts.Length; index++)
        {
            Assert.AreEqual(Visibility.Hidden, migratedLayouts[index].Visibility);
            Assert.AreEqual(lastExistingIndex + index + 1, migratedLayouts[index].DisplayIndex);
        }
        Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(migrated).Any(column => actualResultColumns.Contains(column.Id)));

        migrated.PlayHistoryPlayClear.Width = 136;
        migrated.PlayHistoryPlayClear.DisplayIndex = lastExistingIndex + 4;
        migrated.PlayHistoryPlayClear.Visibility = Visibility.Visible;
        migrated.PlayHistoryPlayBp.Width = 84;
        migrated.PlayHistoryPlayBp.Visibility = Visibility.Visible;
        migrated.PlayHistoryPlayCombo.Width = 117;
        settings.Save();

        Settings reopened = TestSettingsFactory.OpenSettings(path);
        Settings.EnsureColumnSettingDefaults(reopened);
        var reopenedStore = new SettingsMainChartColumnSettingsStore(() => reopened);
        CustomTableColumnSettings restored = reopenedStore.GetMain(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, reset: false);
        Assert.AreEqual(117, restored.PlayHistoryPlayCombo.Width);
        Assert.AreEqual(Visibility.Hidden, restored.PlayHistoryPlayCombo.Visibility);
        (string Id, int Width, int DisplayIndex)[] actualColumns = CustomTableColumnFactory.CreateMainColumns(restored)
            .Where(column => actualResultColumns.Contains(column.Id))
            .Select(column => (column.Id, column.Width, column.DisplayIndex))
            .ToArray();
        CollectionAssert.AreEqual(
            new[] { ("PlayBp", 84, lastExistingIndex + 2), ("PlayClear", 136, lastExistingIndex + 4) },
            actualColumns);

        CustomTableColumnSettings reset = reopenedStore.GetMain(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, reset: true);
        CollectionAssert.AreEqual(actualResultColumns,
            CustomTableColumnFactory.CreateMainColumns(reset).Select(column => column.Id).Where(actualResultColumns.Contains).ToArray());
    }

    /// <summary>両URL列の異なる利用者幅を実providerへ保存し、新wrapperで読戻し・既定補完した後も幅だけからボタン/通常セルを復元します。別modeの保存に依存しません。</summary>
    [TestMethod]
    public void UrlWidths_SaveAndReloadThroughProviderRestoreColumnRoles()
    {
        string directory = TestSettingsFactory.CreateIsolatedSettingsDirectory();
        string path = Path.Combine(directory, "user.config");
        try
        {
            Settings settings = TestSettingsFactory.OpenSettings(path);
            var columns = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST);
            columns.Url1.Visibility = columns.Url2.Visibility = Visibility.Visible;
            columns.Url1.Width = 41; columns.Url2.Width = 240;
            settings.PlaylistCustomTableColumnSettings = columns;
            settings.Save();

            Settings reloaded = TestSettingsFactory.OpenSettings(path);
            Settings.EnsureColumnSettingDefaults(reloaded);
            CustomTableColumnSettings restored = reloaded.PlaylistCustomTableColumnSettings;
            Assert.AreEqual(41, restored.Url1.Width); Assert.AreEqual(240, restored.Url2.Width);
            var actual = CustomTableColumnFactory.CreateMainColumns(restored).ToDictionary(column => column.Id);
            foreach (string id in new[] { "Url1", "Url2" })
            {
                Assert.AreEqual(CustomTableCellKind.Text, actual[id].CellKind);
                Assert.IsTrue(actual[id].CanResize); Assert.IsTrue(actual[id].EditOnRepeatClick);
                actual[id].Layout.Width = 40;
                Assert.AreEqual(CustomTableCellKind.DownloadIcon, actual[id].CellKind);
            }
        }
        finally { if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); } }
    }

    /// <summary>全表示種別で非表示列も一意の表示位置を持ち、表示切替時の列位置衝突を防ぎます。</summary>
    [TestMethod]
    public void Constructor_AssignsUniqueDisplayIndexToHiddenColumns()
    {
        foreach (CustomTableColumnSettings.ViewKind ViewKind in Enum.GetValues(typeof(CustomTableColumnSettings.ViewKind)))
        {
            var settings = new CustomTableColumnSettings(ViewKind);
            int[] displayIndexes = [.. GetActiveLayouts(settings).Select((item) => item.Layout.DisplayIndex)];

            Assert.AreEqual(displayIndexes.Length, displayIndexes.Distinct().Count(), ViewKind.ToString());
        }
    }

    /// <summary>全譜面一覧の生成と初期化で BP% の位置・幅・非表示を確かめ、履歴には表示列が追加されないことを確認します。</summary>
    [TestMethod]
    public void BpPercent_UsesHiddenAdjacentLayoutOnCreationAndReset()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        var store = new SettingsMainChartColumnSettingsStore(() => settings);
        foreach (CustomTableColumnSettings.ViewKind kind in Enum.GetValues<CustomTableColumnSettings.ViewKind>())
        {
            CustomTableColumnSettings original = store.GetMain(kind, reset: false);
            if (kind == CustomTableColumnSettings.ViewKind.PLAY_HISTORY)
            {
                original.BpPercent.Visibility = Visibility.Visible;
                Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(original).Any(column => column.Id == "BpPercent"));
                continue;
            }

            Assert.AreEqual((60, original.Bp.DisplayIndex + 1, Visibility.Hidden), BpPercentLayout(original), kind.ToString());
            original.BpPercent.Width = 123;
            original.BpPercent.DisplayIndex = 4;
            original.BpPercent.Visibility = Visibility.Visible;
            CustomTableColumnSettings reset = store.GetMain(kind, reset: true);
            Assert.AreEqual((60, reset.Bp.DisplayIndex + 1, Visibility.Hidden), BpPercentLayout(reset), kind.ToString());
        }
    }

    /// <summary>旧版の同順位列も元の相対順を保って BP% を BP の直後に挿入し、保存した独自位置・幅・表示状態を再読込みで維持します。</summary>
    [TestMethod]
    public void BpPercent_PreservesTiedOldColumnsAndSavedUserChoice()
    {
        string path = CopySavedColumnSettingsFixture();
        const string setting = "StandardCustomTableColumnSettings";
        var xml = XDocument.Load(path);
        XElement layout = SavedSettingElement(xml, setting).Element("value")!.Elements().Single();
        Assert.IsNull(layout.Element("BpPercent"));
        foreach (string column in new[] { "Title", "Bp", "Ranking" })
        {
            layout.Element(column)!.Element("DisplayIndex")!.Value = "10";
            layout.Element(column)!.Element("Visibility")!.Value = "Visible";
        }
        xml.Save(path);

        Settings settings = TestSettingsFactory.OpenSettings(path);
        Settings.EnsureColumnSettingDefaults(settings);
        CustomTableColumnSettings migrated = settings.StandardCustomTableColumnSettings;
        Assert.AreEqual((60, 10, Visibility.Hidden), BpPercentLayout(migrated));
        Assert.AreEqual(45, migrated.Artist.DisplayIndex);
        migrated.BpPercent.Visibility = Visibility.Visible;
        CollectionAssert.AreEqual(new[] { "Title", "Bp", "BpPercent", "Ranking" },
            CustomTableColumnFactory.CreateMainColumns(migrated).Where(column => column.DisplayIndex == 10).Select(column => column.Id).ToArray());

        migrated.BpPercent.Width = 123;
        migrated.BpPercent.DisplayIndex = 44;
        settings.Save();
        Settings reopened = TestSettingsFactory.OpenSettings(path);
        Settings.EnsureColumnSettingDefaults(reopened);
        CustomTableColumnSettings restored = reopened.StandardCustomTableColumnSettings;
        Assert.AreEqual((123, 44, Visibility.Visible), BpPercentLayout(restored));
        Assert.AreEqual(10, restored.Bp.DisplayIndex);
        Assert.AreEqual(45, restored.Artist.DisplayIndex);
    }

    private static (int Width, int Position, Visibility Visibility) BpPercentLayout(CustomTableColumnSettings settings)
        => (settings.BpPercent.Width, settings.BpPercent.DisplayIndex, settings.BpPercent.Visibility);

    /// <summary>譜面情報列の欠損を補完し、利用者が指定したEntryLevelの幅・位置・表示とLevelの位置・表示を上書きしないことを確認します。</summary>
    [TestMethod]
    public void EnsureChartInfoColumnDefaults_CompletesMissingLayoutsWithoutOverwritingExistingChoices()
    {
        var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST);
        settings.EntryLevel.Width = 77;
        settings.EntryLevel.Visibility = Visibility.Visible;
        settings.EntryLevel.DisplayIndex = 77;
        settings.Level.Visibility = Visibility.Visible;
        settings.Level.DisplayIndex = 78;
        settings.ChartDifficulty = null;

        settings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.PLAYLIST);

        Assert.IsNotNull(settings.ChartDifficulty);
        Assert.AreEqual(77, settings.EntryLevel.Width);
        Assert.AreEqual(Visibility.Visible, settings.EntryLevel.Visibility);
        Assert.AreEqual(77, settings.EntryLevel.DisplayIndex);
        Assert.AreEqual(Visibility.Visible, settings.Level.Visibility);
        Assert.AreEqual(78, settings.Level.DisplayIndex);
    }

    /// <summary>旧設定で状態列が欠けても表示可能な列を補い、設定読込み後の欠損を残しません。</summary>
    [TestMethod]
    public void EnsureChartInfoColumnDefaults_RecreatesMissingStatusLayout()
    {
        var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.STANDARD)
        {
            Status = null
        };

        settings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.STANDARD);

        Assert.IsNotNull(settings.Status);
        Assert.AreEqual(Visibility.Visible, settings.Status.Visibility);
    }

    /// <summary>プレイ履歴の欠損列だけを補完し、利用者の表示選択・位置を保持して未設定位置を残しません。</summary>
    [TestMethod]
    public void EnsurePlayHistoryColumnDefaults_CompletesMissingLayoutsWithoutOverwritingExistingChoices()
    {
        var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
        settings.PlayHistoryBestExscore.Visibility = Visibility.Visible;
        settings.PlayHistoryBestExscore.DisplayIndex = 77;
        settings.PlayHistoryJudges = null;
        // 従来の履歴設定にもHashは保存されるが、履歴の有効列でなかったため位置未設定になり得ます。
        settings.Hash.Width = 119; settings.Hash.Visibility = Visibility.Visible; settings.Hash.DisplayIndex = -1;

        settings.EnsurePlayHistoryColumnDefaults();

        Assert.AreEqual(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, settings.Kind);
        Assert.IsNotNull(settings.PlayHistoryJudges);
        Assert.AreEqual(Visibility.Visible, settings.PlayHistoryBestExscore.Visibility);
        Assert.AreEqual(77, settings.PlayHistoryBestExscore.DisplayIndex);
        Assert.IsTrue(GetActiveLayouts(settings).All(item => item.Layout.DisplayIndex >= 0), "missing display index remains");
        Assert.AreEqual(119, settings.Hash.Width); Assert.AreEqual(Visibility.Visible, settings.Hash.Visibility);
        Assert.IsTrue(settings.Hash.DisplayIndex >= 0);
        Assert.AreEqual(GetActiveLayouts(settings).Count, GetActiveLayouts(settings).Select(item => item.Layout.DisplayIndex).Distinct().Count());
    }

    /// <summary>既存の履歴列設定は利用者の選択を保持して補完し、設定全体が欠ける場合にも再生成します。</summary>
    [TestMethod]
    public void EnsureColumnSettingDefaults_RecreatesAndCompletesPlayHistorySettings()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        var existing = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
        existing.PlayHistoryBestExscore.Visibility = Visibility.Visible;
        existing.PlayHistoryBestExscore.DisplayIndex = 77;
        existing.PlayHistoryJudges = null;
        settings.PlayHistoryCustomTableColumnSettings = existing;

        Settings.EnsureColumnSettingDefaults(settings);

        Assert.AreSame(existing, settings.PlayHistoryCustomTableColumnSettings);
        Assert.AreEqual(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, settings.PlayHistoryCustomTableColumnSettings.Kind);
        Assert.IsNotNull(settings.PlayHistoryCustomTableColumnSettings.PlayHistoryJudges);
        Assert.AreEqual(Visibility.Visible, settings.PlayHistoryCustomTableColumnSettings.PlayHistoryBestExscore.Visibility);
        Assert.AreEqual(77, settings.PlayHistoryCustomTableColumnSettings.PlayHistoryBestExscore.DisplayIndex);

        settings.PlayHistoryCustomTableColumnSettings = null;
        Settings.EnsureColumnSettingDefaults(settings);

        Assert.IsNotNull(settings.PlayHistoryCustomTableColumnSettings);
        Assert.AreEqual(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, settings.PlayHistoryCustomTableColumnSettings.Kind);
    }

    private static readonly (CustomTableColumnSettings.ViewKind Kind, string SettingName)[] SavedMainSettings =
    [
        (CustomTableColumnSettings.ViewKind.STANDARD, "StandardCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.PLAYLIST, "PlaylistCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.FULLSCAN, "FullScanCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.DUPLICATE, "DuplicateCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.ENCODING, "EncodingCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.INSTALL, "InstallCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.ZERO_NOTE, "ZeroNoteCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.CHART_INFO_PARSE_ERROR, "ChartInfoParseErrorCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.UNREGISTERED, "UnregisteredCustomTableColumnSettings"),
        (CustomTableColumnSettings.ViewKind.PLAY_HISTORY, "PlayHistoryCustomTableColumnSettings")
    ];

    private const string SavedPlaylistSummarySettingName = "PlaylistSummaryColumnsSettings";

    /// <summary>
    /// 列設定の型を <c>BeMusicSeeker.ViewModels</c> に置いていた版（本番のprovider）が保存したuser.configから、列設定の11項目を変更せずに切り出した固定入力です。
    /// 保存形式を意図して変え移行仕様を定めた場合も、旧形式の入力として残し、作り直しません。
    /// </summary>
    private static string SavedColumnSettingsFixturePath => Path.Combine(AppContext.BaseDirectory, "CustomTable", "TestData", "saved-column-settings.user.config");

    /// <summary>
    /// 列設定の型を <c>BeMusicSeeker.ViewModels</c> に置いていた版が保存した列設定XMLを現在の本番の読込みと補完で読み、全表示先とプレイリスト一覧の利用者の幅・表示位置・表示状態を既定値へ戻さず保つことを確認します。
    /// 全10種別のTitle幅、Visible/Hidden/Collapsedの3種類、綴り誤りの列名CharcterEncoding、履歴の固有列、19列がそろった一覧の保持を値で見ます。
    /// クラス名・列挙名・プロパティ名の変更やXmlRoot/TypeConverterの付与で、読込みに失敗して既定へ戻る誤りを検出します。
    /// </summary>
    [TestMethod]
    public void SavedColumnSettingsFromPreviousVersion_AreReadWithoutRevertingUserChoices()
    {
        Settings settings = TestSettingsFactory.OpenSettings(CopySavedColumnSettingsFixture());

        AssertSavedUserChoices(settings);
    }

    /// <summary>
    /// 旧版が保存した列設定を再保存し、廃止したT-SCOREとΔMAXの要素が消え、残る列の幅・位置・表示状態を引き継ぐことを確認します。
    /// ルートと残る要素の名前・列挙名・serializeAsも保ち、型名や名前空間を出さないことを確認します。
    /// 目印の値が保存XMLに現れることで、固定入力ではなく新しい直列化の出力を比較していることを確かめます。
    /// 新しい基底の公開プロパティの混入、XmlElementによる改名、列挙子の改名、TypeConverterの付与を検出します。
    /// 意図して列を追加するときは、固定入力を作り直さず、期待する要素の集合へ追加した列を明示的に足します。
    /// </summary>
    [TestMethod]
    public void SavedColumnSettingsFromPreviousVersion_ResaveRemainingElementsAndPreserveUserChoices()
    {
        string path = CopySavedColumnSettingsFixture();
        Settings settings = TestSettingsFactory.OpenSettings(path);
        AssertSavedUserChoices(settings);
        var store = new SettingsMainChartColumnSettingsStore(() => settings);
        foreach ((CustomTableColumnSettings.ViewKind kind, _) in SavedMainSettings)
        {
            store.GetMain(kind, reset: false).Url1.Width = 1000 + (int)kind;
        }
        store.GetPlaylistSummary(ensureCompatibility: true).OwnedRatio.Width = 1100;
        settings.Save();

        var expected = XDocument.Load(SavedColumnSettingsFixturePath);
        var actual = XDocument.Load(path);
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        string[] settingNames = [.. SavedMainSettings.Select(item => item.SettingName), SavedPlaylistSummarySettingName];
        foreach (string settingName in settingNames)
        {
            XElement expectedSetting = SavedSettingElement(expected, settingName);
            XElement actualSetting = SavedSettingElement(actual, settingName);
            Assert.AreEqual("Xml", (string?)expectedSetting.Attribute("serializeAs"), settingName);
            Assert.AreEqual("Xml", (string?)actualSetting.Attribute("serializeAs"), settingName);
            XElement expectedRoot = expectedSetting.Element("value")!.Elements().Single();
            XElement actualRoot = actualSetting.Element("value")!.Elements().Single();
            Assert.AreEqual(expectedRoot.Name, actualRoot.Name, settingName);
            Assert.AreEqual(string.Empty, actualRoot.Name.NamespaceName, settingName);
            Assert.IsFalse(actualRoot.DescendantsAndSelf().Any(element => element.Attribute(xsi + "type") != null), settingName + " has xsi:type");
            // 固定入力から、意図した廃止と追加だけを再保存の期待値へ反映します。
            if (settingName != SavedPlaylistSummarySettingName)
            {
                foreach (string removedColumn in new[] { "TScore", "ScoreDifficulty" })
                {
                    Assert.IsNotNull(expectedRoot.Element(removedColumn), settingName + "/" + removedColumn);
                    expectedRoot.Elements(removedColumn).Remove();
                }
            }
            List<string> expectedPaths = ElementPaths(expectedRoot);
            if (settingName != SavedPlaylistSummarySettingName)
            {
                string rootPath = expectedPaths[0];
                foreach (string column in new[]
                {
                    nameof(CustomTableColumnSettings.BaseCandidate),
                    nameof(CustomTableColumnSettings.AddDate),
                    nameof(CustomTableColumnSettings.BpPercent),
                    nameof(CustomTableColumnSettings.PlayHistoryPlayClear),
                    nameof(CustomTableColumnSettings.PlayHistoryPlayBp),
                    nameof(CustomTableColumnSettings.PlayHistoryPlayCombo)
                })
                {
                    string columnPath = rootPath + "/" + column;
                    expectedPaths.AddRange([columnPath, columnPath + "/Width", columnPath + "/DisplayIndex", columnPath + "/Visibility"]);
                }
            }
            CollectionAssert.AreEquivalent(expectedPaths, ElementPaths(actualRoot), settingName);
            if (settingName == "StandardCustomTableColumnSettings")
            {
                Assert.AreEqual(60, (int?)actualRoot.Element("BpPercent")?.Element("Width"));
                Assert.AreEqual(11, (int?)actualRoot.Element("BpPercent")?.Element("DisplayIndex"));
                Assert.AreEqual("Hidden", (string?)actualRoot.Element("BpPercent")?.Element("Visibility"));
                foreach (XElement column in expectedRoot.Elements().Where(element => element.Element("Width") != null))
                {
                    XElement? saved = actualRoot.Element(column.Name);
                    Assert.IsNotNull(saved, column.Name.ToString());
                    foreach (XElement property in column.Elements())
                    {
                        if (column.Name == "Url1" && property.Name == "Width") { continue; }
                        if (property.Name == "DisplayIndex" && (int)property > 10)
                        {
                            Assert.AreEqual((int)property + 1, (int?)saved.Element(property.Name), $"{column.Name}/{property.Name}");
                            continue;
                        }
                        Assert.AreEqual(property.Value, (string?)saved.Element(property.Name), $"{column.Name}/{property.Name}");
                    }
                }
            }
            foreach (string columnName in new[] { "Genre", "Memo", "PlayHistoryOption", "Hash", "FolderName", "Link" })
            {
                Assert.AreEqual((string?)expectedRoot.Element(columnName)?.Element("Visibility"), (string?)actualRoot.Element(columnName)?.Element("Visibility"), settingName + "/" + columnName);
            }
            Assert.AreEqual((string?)expectedRoot.Element("Kind"), (string?)actualRoot.Element("Kind"), settingName);
        }
        foreach ((CustomTableColumnSettings.ViewKind kind, string settingName) in SavedMainSettings)
        {
            XElement root = SavedSettingElement(actual, settingName).Element("value")!.Elements().Single();
            Assert.AreEqual(kind.ToString(), (string?)root.Element("Kind"), settingName);
            Assert.AreEqual((1000 + (int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)root.Element("Url1")?.Element("Width"), settingName + " marker");
        }
        XElement summaryRoot = SavedSettingElement(actual, SavedPlaylistSummarySettingName).Element("value")!.Elements().Single();
        Assert.AreEqual("1100", (string?)summaryRoot.Element("OwnedRatio")?.Element("Width"), "summary marker");
        XElement standardRoot = SavedSettingElement(actual, "StandardCustomTableColumnSettings").Element("value")!.Elements().Single();
        Assert.AreEqual(Visibility.Collapsed.ToString(), (string?)standardRoot.Element("Genre")?.Element("Visibility"));

        Settings reopened = TestSettingsFactory.OpenSettings(path);
        AssertSavedUserChoices(reopened);
        var reopenedStore = new SettingsMainChartColumnSettingsStore(() => reopened);
        foreach ((CustomTableColumnSettings.ViewKind kind, _) in SavedMainSettings)
        {
            Assert.AreEqual(1000 + (int)kind, reopenedStore.GetMain(kind, reset: false).Url1.Width, kind.ToString());
        }
        Assert.AreEqual(1100, reopenedStore.GetPlaylistSummary(ensureCompatibility: true).OwnedRatio.Width);
    }

    /// <summary>
    /// 本体候補列（BaseCandidate）の設定を持たない保存済みの列設定を、本番の読込みと既定値の補完で読むと、
    /// プレイリスト詳細では表示する状態でURL2の直後へ置かれ、URL2より後ろの全列（非表示を含む）だけが一つずつ後ろへずれて、他の幅・表示状態と表示位置の一意性は変わらないことを確認する。
    /// 実の旧版の保存XML、手組みの列配置、URL2が非表示の配置、プレイリスト以外の表示種別（BASE列を表示せず他の列を変えない）を同じ条件で確認し、
    /// 位置のずれの誤り・非表示列の取りこぼし・幅や表示状態の上書き・他の表示種別への出現を検出する。
    /// </summary>
    [TestMethod]
    public void SavedPlaylistColumnsWithoutBaseCandidate_InsertVisibleAfterUrl2KeepingOtherChoices()
    {
        // 実の旧版の保存XML（本体候補列の設定なし）。
        string savedPath = CopySavedColumnSettingsFixture();
        XElement savedRoot = SavedSettingElement(XDocument.Load(savedPath), "PlaylistCustomTableColumnSettings").Element("value")!.Elements().Single();
        CustomTableColumnSettings before;
        using (XmlReader reader = savedRoot.CreateReader())
        {
            before = (CustomTableColumnSettings)new System.Xml.Serialization.XmlSerializer(typeof(CustomTableColumnSettings)).Deserialize(reader)!;
        }
        Assert.IsTrue(before.BaseCandidate.DisplayIndex < 0, "旧版の保存値には本体候補列の位置がない。");
        var expectedOthers = MainLayoutsExceptBaseCandidate(before).Where(item => item.Name != nameof(CustomTableColumnSettings.BpPercent))
            .ToDictionary(item => item.Name, item => (item.Layout.Width, item.Layout.DisplayIndex, item.Layout.Visibility));
        int url2 = before.Url2.DisplayIndex;
        Assert.IsTrue(url2 >= 0);
        // 本番の読込みと既定値の補完。
        Settings saved = TestSettingsFactory.OpenSettings(savedPath);
        Settings.EnsureColumnSettingDefaults(saved);
        CustomTableColumnSettings after = saved.PlaylistCustomTableColumnSettings;
        Assert.AreEqual(Visibility.Visible, after.BaseCandidate.Visibility);
        Assert.AreEqual(url2 + 1, after.BaseCandidate.DisplayIndex);
        Assert.AreEqual(40, after.BaseCandidate.Width);
        Assert.AreEqual((60, 12, Visibility.Hidden), BpPercentLayout(after));
        foreach ((string name, CustomTableColumnSettings.ColumnLayout layout) in MainLayoutsExceptBaseCandidate(after).Where(item => item.Name != nameof(CustomTableColumnSettings.BpPercent)))
        {
            (int width, int display, Visibility visibility) = expectedOthers[name];
            Assert.AreEqual(width, layout.Width, name);
            Assert.AreEqual(visibility, layout.Visibility, name);
            Assert.AreEqual(display + (display > url2 ? 1 : 0) + (display > before.Bp.DisplayIndex ? 1 : 0), layout.DisplayIndex, name);
        }
        int[] positions = [.. CustomTableColumnFactory.EnumerateMainColumnLayouts(after).Select(layout => layout.DisplayIndex).Where(index => index >= 0)];
        Assert.AreEqual(positions.Length, positions.Distinct().Count(), "表示位置は一意。");
        Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(saved.StandardCustomTableColumnSettings).Any(column => column.Id == "BaseCandidate"));

        // 手組みの配置: Status0, Folder1, Title2, Url2=3, Artist=4（非表示）, Url1=5, Comment=6（幅123）。
        foreach (bool url2Visible in new[] { true, false })
        {
            CustomTableColumnSettings settings = CreateLegacyPlaylistSettings(url2Visible);
            settings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.PLAYLIST);
            Assert.AreEqual((4, Visibility.Visible), (settings.BaseCandidate.DisplayIndex, settings.BaseCandidate.Visibility), "BASEはURL2の直後で表示。URL2表示=" + url2Visible);
            Assert.AreEqual(url2Visible ? Visibility.Visible : Visibility.Hidden, settings.Url2.Visibility);
            Assert.AreEqual((0, 1, 2, 3), (settings.Status.DisplayIndex, settings.Folder.DisplayIndex, settings.Title.DisplayIndex, settings.Url2.DisplayIndex));
            Assert.AreEqual((5, Visibility.Hidden), (settings.Artist.DisplayIndex, settings.Artist.Visibility), "非表示の列も後ろへずれる。");
            Assert.AreEqual(6, settings.Url1.DisplayIndex);
            Assert.AreEqual((7, 123), (settings.Comment.DisplayIndex, settings.Comment.Width));
            Assert.AreEqual(101, settings.Memo.DisplayIndex, "URL2より後ろの他の列も一つずつずれる。");
        }

        // プレイリスト以外の表示種別: BASE列を表示せず、他の列の幅・表示状態・位置を変えない。
        foreach (CustomTableColumnSettings.ViewKind kind in Enum.GetValues<CustomTableColumnSettings.ViewKind>()
            .Where(kind => kind is not CustomTableColumnSettings.ViewKind.PLAYLIST and not CustomTableColumnSettings.ViewKind.PLAY_HISTORY))
        {
            var settings = new CustomTableColumnSettings(kind);
            settings.BaseCandidate = new CustomTableColumnSettings.ColumnLayout { Width = 40, Visibility = Visibility.Hidden };
            var snapshot = MainLayoutsExceptBaseCandidate(settings)
                .ToDictionary(item => item.Name, item => (item.Layout.Width, item.Layout.DisplayIndex, item.Layout.Visibility));
            settings.EnsureChartInfoColumnDefaults(kind);
            Assert.AreEqual(Visibility.Hidden, settings.BaseCandidate.Visibility, kind.ToString());
            Assert.IsTrue(settings.BaseCandidate.DisplayIndex > snapshot.Values.Max(value => value.DisplayIndex), kind + " は末尾へ置く。");
            foreach ((string name, CustomTableColumnSettings.ColumnLayout layout) in MainLayoutsExceptBaseCandidate(settings))
            {
                Assert.AreEqual(snapshot[name], (layout.Width, layout.DisplayIndex, layout.Visibility), kind + "/" + name);
            }
            Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(settings).Any(column => column.Id == "BaseCandidate"), kind.ToString());
        }
    }

    /// <summary>
    /// 本体候補列の利用者の選択（位置・非表示）を実のproviderへ保存して読み戻し、補完を重ねても位置の再シフトがなく、利用者の位置と非表示を保つことを確認する。
    /// 補完を一度きりにせず毎回URL2の直後へ戻す誤りと、保存・読戻しでの値の欠落を検出する。
    /// </summary>
    [TestMethod]
    public void SavedBaseCandidateChoice_SurvivesSaveReloadAndRepeatedCompletion()
    {
        CustomTableColumnSettings settings = CreateLegacyPlaylistSettings(url2Visible: true);
        settings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.PLAYLIST);
        var afterFirst = MainLayoutsExceptBaseCandidate(settings).ToDictionary(item => item.Name, item => item.Layout.DisplayIndex);
        settings.EnsureChartInfoColumnDefaults(CustomTableColumnSettings.ViewKind.PLAYLIST);
        Assert.AreEqual(4, settings.BaseCandidate.DisplayIndex, "二回目の補完は位置を動かさない。");
        foreach ((string name, CustomTableColumnSettings.ColumnLayout layout) in MainLayoutsExceptBaseCandidate(settings))
        {
            Assert.AreEqual(afterFirst[name], layout.DisplayIndex, name + " は再シフトしない。");
        }

        string directory = TestSettingsFactory.CreateIsolatedSettingsDirectory();
        string path = Path.Combine(directory, "user.config");
        try
        {
            settings.BaseCandidate.Visibility = Visibility.Hidden;
            settings.BaseCandidate.DisplayIndex = 90;
            Settings provider = TestSettingsFactory.OpenSettings(path);
            provider.PlaylistCustomTableColumnSettings = settings;
            provider.Save();

            Settings reopened = TestSettingsFactory.OpenSettings(path);
            Settings.EnsureColumnSettingDefaults(reopened);
            Settings.EnsureColumnSettingDefaults(reopened);
            CustomTableColumnSettings restored = reopened.PlaylistCustomTableColumnSettings;
            Assert.AreEqual((Visibility.Hidden, 90, 40), (restored.BaseCandidate.Visibility, restored.BaseCandidate.DisplayIndex, restored.BaseCandidate.Width));
            Assert.AreEqual(afterFirst["Artist"], restored.Artist.DisplayIndex, "読戻し後の補完でも他の列はずれない。");
            Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(restored).Any(column => column.Id == "BaseCandidate"), "非表示の選択は列にも反映される。");
        }
        finally { if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); } }
    }

    /// <summary>
    /// 追加日時列（AddDate）の設定を持たない旧版の保存値では、補完なしでプレイリスト詳細の可視列の右端に現れ、そのまま保存・再読込みしても右端に留まり、
    /// 利用者が変えた幅・位置・非表示は補完を重ねても保たれることを確認する。位置の確定による並びの変化、利用者の選択の上書き、他の一覧への出現を検出する。
    /// 他の列が変わらないことは本体候補列の補完のテストが全列で確認する。
    /// </summary>
    [TestMethod]
    public void SavedPlaylistColumnsWithoutAddDate_AppearRightmostAndKeepUserChoices()
    {
        string path = CopySavedColumnSettingsFixture();
        Assert.IsFalse(SavedSettingElement(XDocument.Load(path), "PlaylistCustomTableColumnSettings").Descendants("AddDate").Any(), "前提: 旧版の保存値に列がない。");
        Settings Reopen()
        {
            Settings reopened = TestSettingsFactory.OpenSettings(path);
            Settings.EnsureColumnSettingDefaults(reopened);
            Settings.EnsureColumnSettingDefaults(reopened);
            return reopened;
        }

        Settings settings = Reopen();
        Assert.AreEqual("AddDate", CustomTableColumnFactory.CreateMainColumns(settings.PlaylistCustomTableColumnSettings)[^1].Id);
        foreach (CustomTableColumnSettings other in new[] { settings.StandardCustomTableColumnSettings, settings.FullScanCustomTableColumnSettings, settings.InstallCustomTableColumnSettings, settings.PlayHistoryCustomTableColumnSettings })
        {
            Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(other).Any(column => column.Id == "AddDate"), other.Kind.ToString());
        }
        settings.PlaylistCustomTableColumnSettings.Title.Width++;
        settings.Save();

        settings = Reopen();
        CustomTableColumnSettings columns = settings.PlaylistCustomTableColumnSettings;
        Assert.IsTrue(SavedSettingElement(XDocument.Load(path), "PlaylistCustomTableColumnSettings").Descendants("AddDate").Any(), "保存後は列の設定を持つ。");
        Assert.AreEqual("AddDate", CustomTableColumnFactory.CreateMainColumns(columns)[^1].Id);
        columns.AddDate.Width = 177;
        columns.AddDate.DisplayIndex = 3;
        settings.Save();

        settings = Reopen();
        columns = settings.PlaylistCustomTableColumnSettings;
        Assert.AreEqual((177, 3, Visibility.Visible), (columns.AddDate.Width, columns.AddDate.DisplayIndex, columns.AddDate.Visibility));
        columns.AddDate.Visibility = Visibility.Hidden;
        settings.Save();

        columns = Reopen().PlaylistCustomTableColumnSettings;
        Assert.AreEqual((177, 3, Visibility.Hidden), (columns.AddDate.Width, columns.AddDate.DisplayIndex, columns.AddDate.Visibility));
        Assert.IsFalse(CustomTableColumnFactory.CreateMainColumns(columns).Any(column => column.Id == "AddDate"));
    }

    /// <summary>手組みの旧配置: Status0, Folder1, Title2, Url2=3, Artist=4（非表示）, Url1=5, Comment=6（幅123）。他の列は100以降の一意な位置で、本体候補列は位置が未設定です。</summary>
    private static CustomTableColumnSettings CreateLegacyPlaylistSettings(bool url2Visible)
    {
        var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAYLIST);
        int other = 100;
        foreach ((string name, CustomTableColumnSettings.ColumnLayout layout) in MainLayoutsExceptBaseCandidate(settings))
        {
            layout.DisplayIndex = other++;
        }
        settings.Status.DisplayIndex = 0;
        settings.Folder.DisplayIndex = 1;
        settings.Title.DisplayIndex = 2;
        settings.Url2.DisplayIndex = 3;
        settings.Url2.Visibility = url2Visible ? Visibility.Visible : Visibility.Hidden;
        settings.Artist.DisplayIndex = 4;
        settings.Artist.Visibility = Visibility.Hidden;
        settings.Url1.DisplayIndex = 5;
        settings.Comment.DisplayIndex = 6;
        settings.Comment.Width = 123;
        settings.Memo.DisplayIndex = 100;
        settings.BaseCandidate = new CustomTableColumnSettings.ColumnLayout { Width = 40, Visibility = Visibility.Hidden };
        return settings;
    }

    /// <summary>表示種別の設定の主な列（履歴専用の列を除く）の列名と設定を、本体候補列を除いて返します。</summary>
    private static IReadOnlyList<(string Name, CustomTableColumnSettings.ColumnLayout Layout)> MainLayoutsExceptBaseCandidate(CustomTableColumnSettings settings)
    {
        return [.. GetLayouts(settings).Where(item => item.Layout != null && item.Name != nameof(CustomTableColumnSettings.BaseCandidate) && !item.Name.StartsWith("PlayHistory", StringComparison.Ordinal))];
    }

    /// <summary>
    /// 一覧が購読する両方のColumnLayoutが、幅・表示位置・表示状態の変更をsetterが戻る前に、同じプロパティ名で1回ずつ通知することを確認します。
    /// 基底の差し替えで通知を失う、名前が変わる、INotifyPropertyChangedを実装しなくなる誤りを検出します。
    /// </summary>
    [TestMethod]
    public void ColumnLayouts_NotifyWidthDisplayIndexAndVisibilityChangesSynchronously()
    {
        (string Label, Func<ICustomTableColumnLayout> Create)[] factories =
        [
            ("CustomTableColumnSettings.ColumnLayout", () => new CustomTableColumnSettings.ColumnLayout()),
            ("PlaylistSummaryColumnSettings.ColumnLayout", () => new PlaylistSummaryColumnSettings.ColumnLayout())
        ];
        (string Name, Action<ICustomTableColumnLayout> Change, Func<ICustomTableColumnLayout, object> Read, object Expected)[] changes =
        [
            (nameof(ICustomTableColumnLayout.Width), layout => layout.Width = 77, layout => layout.Width, 77),
            (nameof(ICustomTableColumnLayout.DisplayIndex), layout => layout.DisplayIndex = 5, layout => layout.DisplayIndex, 5),
            (nameof(ICustomTableColumnLayout.Visibility), layout => layout.Visibility = Visibility.Collapsed, layout => layout.Visibility, Visibility.Collapsed)
        ];
        foreach ((string label, Func<ICustomTableColumnLayout> create) in factories)
        {
            foreach ((string name, Action<ICustomTableColumnLayout> change, Func<ICustomTableColumnLayout, object> read, object expectedValue) in changes)
            {
                ICustomTableColumnLayout layout = create();
                Assert.IsInstanceOfType(layout, typeof(INotifyPropertyChanged), label);
                var notifications = new List<(object? Sender, string? Name)>();
                ((INotifyPropertyChanged)layout).PropertyChanged += (sender, e) => notifications.Add((sender, e.PropertyName));

                change(layout);

                Assert.AreEqual(1, notifications.Count, label + "." + name);
                Assert.AreSame(layout, notifications[0].Sender, label + "." + name);
                Assert.AreEqual(name, notifications[0].Name, label);
                Assert.AreEqual(expectedValue, read(layout), label + "." + name);
            }
        }
    }

    private static string CopySavedColumnSettingsFixture()
    {
        string path = Path.Combine(TestSettingsFactory.CreateIsolatedSettingsDirectory(), "user.config");
        File.Copy(SavedColumnSettingsFixturePath, path);
        return path;
    }

    private static XElement SavedSettingElement(XDocument document, string settingName)
    {
        return document.Descendants("setting").Single(element => (string?)element.Attribute("name") == settingName);
    }

    private static List<string> ElementPaths(XElement root)
    {
        return [.. root.DescendantsAndSelf().Select(element => string.Join("/", element.AncestorsAndSelf().Reverse().Select(ancestor => ancestor.Name.ToString()))).Distinct()];
    }

    private static void AssertSavedUserChoices(Settings settings)
    {
        Settings.EnsureColumnSettingDefaults(settings);
        var store = new SettingsMainChartColumnSettingsStore(() => settings);
        foreach ((CustomTableColumnSettings.ViewKind kind, _) in SavedMainSettings)
        {
            Assert.AreEqual(300 + (int)kind, store.GetMain(kind, reset: false).Title.Width, kind.ToString());
        }

        CustomTableColumnSettings standard = store.GetMain(CustomTableColumnSettings.ViewKind.STANDARD, reset: false);
        Assert.AreEqual(Visibility.Visible, standard.Memo.Visibility);
        Assert.AreEqual(Visibility.Collapsed, standard.Genre.Visibility);
        Assert.AreEqual(46, standard.Artist.DisplayIndex);

        Assert.AreEqual(120, store.GetMain(CustomTableColumnSettings.ViewKind.ENCODING, reset: false).CharcterEncoding.Width);

        CustomTableColumnSettings history = store.GetMain(CustomTableColumnSettings.ViewKind.PLAY_HISTORY, reset: false);
        Assert.AreEqual(211, history.PlayHistoryJudges.Width);
        Assert.AreEqual(Visibility.Hidden, history.PlayHistoryOption.Visibility);
        Assert.AreEqual(Visibility.Visible, history.Hash.Visibility);
        Assert.AreEqual(30, history.Hash.DisplayIndex);

        PlaylistSummaryColumnSettings summary = store.GetPlaylistSummary(ensureCompatibility: true);
        Assert.AreEqual(999, summary.Name.Width);
        Assert.AreEqual(Visibility.Visible, summary.FolderName.Visibility);
        Assert.AreEqual(Visibility.Collapsed, summary.Link.Visibility);
        Assert.AreEqual(18, summary.Symbol.DisplayIndex);
        Assert.AreEqual(5, summary.IsBmtOutput.DisplayIndex);
    }

    private static IReadOnlyList<(string Name, CustomTableColumnSettings.ColumnLayout Layout)> GetLayouts(CustomTableColumnSettings settings)
    {
        return [.. typeof(CustomTableColumnSettings)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where((property) => property.PropertyType == typeof(CustomTableColumnSettings.ColumnLayout))
            .Select((property) => (property.Name, Layout: (CustomTableColumnSettings.ColumnLayout)property.GetValue(settings)!))];
    }

    private static IReadOnlyList<(string Name, CustomTableColumnSettings.ColumnLayout Layout)> GetActiveLayouts(CustomTableColumnSettings settings)
    {
        HashSet<CustomTableColumnSettings.ColumnLayout> activeLayouts = [.. CustomTableColumnFactory.EnumerateMainColumnLayouts(settings)];
        return [.. GetLayouts(settings).Where((item) => item.Layout != null && activeLayouts.Contains(item.Layout))];
    }

}
