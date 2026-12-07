using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>BMZの実ファイル配置から選択候補と固定の読取り先を解決します。SQLiteの有効性は取得側のテストが扱います。</summary>
[TestClass]
public sealed class BmzConfigServiceTests
{
    /// <summary>BMZが使用中のIDを候補にし、確定IDの取得先と区分はactive_profileの変更から独立させます。</summary>
    [TestMethod]
    public void ExplicitSelectionUsesItsProfileAfterActiveProfileChanges()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.GetPath("portable/data");
        string scoreDbPath = WriteProfile(dataDirectory, "Sub_1-A", """
            comment = "library#value"
            ["play"] # プロファイルの選曲設定
            'rule_mode' = 'Lr2Oraja' # 採点ルール
            "ln_mode_policy" = "force_hcn"
            unrelated_value = [1, 2]
            """);
        string otherScoreDbPath = WriteProfile(dataDirectory, "default", "[play]");
        string libraryDbPath = Path.Combine(dataDirectory, "library.db");
        File.WriteAllText(libraryDbPath, "library placeholder");
        string configPath = Path.Combine(dataDirectory, "config.toml");
        File.WriteAllText(configPath, """
            "active_profile" = "Sub_1-A" # 初期候補
            """);

        Assert.AreEqual("Sub_1-A", BmzConfigService.GetActiveProfileId(dataDirectory));
        CollectionAssert.AreEqual(new[] { "Sub_1-A", "default" }, BmzConfigService.GetProfileIds(dataDirectory).ToArray());
        File.WriteAllText(configPath, "active_profile = 'default'");
        Assert.AreEqual("default", BmzConfigService.GetActiveProfileId(dataDirectory));

        // ファイルの存在確認だけなら、SQLiteを開けない状態でも選択は成立します。
        using (File.Open(scoreDbPath, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(libraryDbPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            BmzScoreReadContext context = BmzConfigService.CreateReadContext(dataDirectory, "Sub_1-A");

            Assert.AreEqual(dataDirectory, context.DataDirectory);
            Assert.AreEqual("Sub_1-A", context.ProfileId);
            Assert.AreEqual(scoreDbPath, context.ScoreDbPath);
            Assert.AreEqual(libraryDbPath, context.LibraryDbPath);
            Assert.AreEqual(libraryDbPath, BmzConfigService.GetLibraryDbPath(dataDirectory));
            Assert.AreEqual("Lr2Oraja", context.RuleMode);
            Assert.AreEqual("ForceHcn", context.LnModePolicy);
            Assert.AreEqual(string.Empty, context.FailureMessage);
        }

        BmzScoreReadContext other = BmzConfigService.CreateReadContext(dataDirectory, "default");
        Assert.AreEqual(otherScoreDbPath, other.ScoreDbPath);
        Assert.AreEqual("Beatoraja", other.RuleMode);
        Assert.AreEqual("AutoLn", other.LnModePolicy);
        Assert.AreEqual(string.Empty, other.FailureMessage);
        Assert.AreEqual("active_profile = 'default'", File.ReadAllText(configPath));
        Assert.AreEqual("[play]", File.ReadAllText(Path.Combine(dataDirectory, "profiles", "default", "profile.toml")));
        Assert.AreEqual("score placeholder", File.ReadAllText(scoreDbPath));
        Assert.AreEqual("library placeholder", File.ReadAllText(libraryDbPath));
        Assert.HasCount(6, Directory.GetFiles(dataDirectory, "*", SearchOption.AllDirectories));
    }

    /// <summary>BMZの設定で定義した6種のLN区分をそれぞれDB表記に揃えます。</summary>
    [TestMethod]
    [DataRow("auto_ln", "AutoLn")]
    [DataRow("auto_cn", "AutoCn")]
    [DataRow("auto_hcn", "AutoHcn")]
    [DataRow("force_ln", "ForceLn")]
    [DataRow("force_cn", "ForceCn")]
    [DataRow("force_hcn", "ForceHcn")]
    public void ReadContextTranslatesProfileLnPolicy(string setting, string dbPolicy)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.RootDirectory;
        WriteProfile(dataDirectory, "Test", $"[play]\nrule_mode = 'Dx'\nln_mode_policy = '{setting}'");
        File.WriteAllText(Path.Combine(dataDirectory, "library.db"), "");

        BmzScoreReadContext context = BmzConfigService.CreateReadContext(dataDirectory, "Test");

        Assert.AreEqual("Dx", context.RuleMode);
        Assert.AreEqual(dbPolicy, context.LnModePolicy);
        Assert.AreEqual(string.Empty, context.FailureMessage);
    }

    /// <summary>active_profileの不在、無効なID、未作成ID、壊れたTOMLを別IDに置き換えず、手動候補は残します。</summary>
    [TestMethod]
    [DataRow("active_profile = 'gone'")]
    [DataRow("active_profile = 123")]
    [DataRow("active_profile = '../Outside'")]
    [DataRow("active_profile = 'Manual'\n[")]
    public void InvalidActiveProfileKeepsManualSelectionAvailable(string appConfig)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.RootDirectory;
        WriteProfile(dataDirectory, "Manual", "[play]");
        File.WriteAllText(Path.Combine(dataDirectory, "library.db"), "");
        Directory.CreateDirectory(Path.Combine(dataDirectory, "profiles", "日本語"));
        Directory.CreateDirectory(Path.Combine(dataDirectory, "profiles", new string('a', 65)));
        Assert.AreEqual(string.Empty, BmzConfigService.GetActiveProfileId(dataDirectory));
        File.WriteAllText(Path.Combine(dataDirectory, "config.toml"), appConfig);

        Assert.AreEqual(string.Empty, BmzConfigService.GetActiveProfileId(dataDirectory));
        CollectionAssert.AreEqual(new[] { "Manual" }, BmzConfigService.GetProfileIds(dataDirectory).ToArray());
        Assert.AreEqual(string.Empty, BmzConfigService.CreateReadContext(dataDirectory, "Manual").FailureMessage);
    }

    /// <summary>不正IDでprofiles外の読取り先が得られる誤りを検出し、未設定と選択不成立も区別します。</summary>
    [TestMethod]
    public void InvalidOrUnsetSelectionDoesNotResolveAnUnintendedPath()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.GetPath("data");
        Directory.CreateDirectory(Path.Combine(dataDirectory, "profiles"));
        File.WriteAllText(Path.Combine(dataDirectory, "library.db"), "");
        string outsideDirectory = workspace.GetPath("outside");
        Directory.CreateDirectory(outsideDirectory);
        File.WriteAllText(Path.Combine(outsideDirectory, "profile.toml"), "[play]");
        File.WriteAllText(Path.Combine(outsideDirectory, "score.db"), "");

        foreach (string profileId in new[] { "../../outside", outsideDirectory, "Test.1", new string('a', 65) })
        {
            Assert.AreEqual(string.Empty, BmzConfigService.GetScoreDbPath(dataDirectory, profileId));
            BmzScoreReadContext rejected = BmzConfigService.CreateReadContext(dataDirectory, profileId);
            Assert.AreEqual(string.Empty, rejected.ScoreDbPath);
            Assert.IsNull(rejected.RuleMode);
            Assert.IsFalse(string.IsNullOrEmpty(rejected.FailureMessage));
        }

        BmzScoreReadContext unset = BmzConfigService.CreateReadContext(dataDirectory, "");
        Assert.AreEqual(string.Empty, unset.ScoreDbPath);
        Assert.AreEqual(string.Empty, unset.LibraryDbPath);
        Assert.AreEqual(string.Empty, unset.FailureMessage);
        Assert.IsNull(unset.RuleMode);
        Assert.IsNull(unset.LnModePolicy);
    }

    /// <summary>構文・playテーブル・必要な値が不正な場合に区分を推定せず、確定済みのDBパスは診断に保持します。</summary>
    [TestMethod]
    [DataRow("[select]")]
    [DataRow("play = 1")]
    [DataRow("[play]\nrule_mode = [")]
    [DataRow("[play]\nrule_mode = 'Other'")]
    [DataRow("[play]\nln_mode_policy = 'AutoLn'")]
    [DataRow("[play]\nln_mode_policy = false")]
    public void UnreadableProfileLeavesDbPathsWithNoRuleOrPolicy(string profileContents)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.RootDirectory;
        string scoreDbPath = WriteProfile(dataDirectory, "Manual", profileContents);
        string libraryDbPath = Path.Combine(dataDirectory, "library.db");
        File.WriteAllText(libraryDbPath, "");

        BmzScoreReadContext context = BmzConfigService.CreateReadContext(dataDirectory, "Manual");

        Assert.AreEqual(scoreDbPath, context.ScoreDbPath);
        Assert.AreEqual(libraryDbPath, context.LibraryDbPath);
        Assert.IsNull(context.RuleMode);
        Assert.IsNull(context.LnModePolicy);
        Assert.IsFalse(string.IsNullOrEmpty(context.FailureMessage));
    }

    /// <summary>DBが欠けている場合は選択不成立になり、得られた区分とDBパスを保持し、欠けたDBを生成しません。</summary>
    [TestMethod]
    [DataRow("library.db")]
    [DataRow("score.db")]
    public void MissingDbFailsSelectionButKeepsProfileSettings(string missingFile)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string dataDirectory = workspace.RootDirectory;
        string scoreDbPath = WriteProfile(dataDirectory, "Manual", "[play]\nrule_mode = 'Dx'\nln_mode_policy = 'auto_cn'");
        string libraryDbPath = Path.Combine(dataDirectory, "library.db");
        if (missingFile == "score.db")
        {
            File.Delete(scoreDbPath);
            File.WriteAllText(libraryDbPath, "");
        }

        BmzScoreReadContext context = BmzConfigService.CreateReadContext(dataDirectory, "Manual");

        Assert.AreEqual(scoreDbPath, context.ScoreDbPath);
        Assert.AreEqual(libraryDbPath, context.LibraryDbPath);
        Assert.AreEqual("Dx", context.RuleMode);
        Assert.AreEqual("AutoCn", context.LnModePolicy);
        Assert.IsFalse(string.IsNullOrEmpty(context.FailureMessage));
        Assert.IsFalse(File.Exists(missingFile == "score.db" ? scoreDbPath : libraryDbPath));
    }

    private static string WriteProfile(string dataDirectory, string profileId, string profileContents)
    {
        string profileDirectory = Path.Combine(dataDirectory, "profiles", profileId);
        Directory.CreateDirectory(profileDirectory);
        File.WriteAllText(Path.Combine(profileDirectory, "profile.toml"), profileContents);
        string scoreDbPath = Path.Combine(profileDirectory, "score.db");
        File.WriteAllText(scoreDbPath, "score placeholder");
        return scoreDbPath;
    }
}
