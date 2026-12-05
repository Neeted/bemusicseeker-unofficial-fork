using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.Core.Tests.Verification;

/// <summary>module集合と標準worker設定を、ケース発見から独立して検査します。</summary>
[TestClass]
public sealed class VerificationPlanTests
{
    private static readonly string[] WindowsExecutionIds =
    [
        "Windows.ShellWorkspace", "Windows.Shell", "Windows.Library", "Windows.Remaining", "Windows.SettingsCompletion", "Windows.Settings",
    ];

    private static readonly string[] WindowsNamedCategories = WindowsExecutionIds.Where(id => id != "Windows.Remaining").ToArray();

    /// <summary>標準filterを独自解釈せず渡し、OR条件全体にDaily制約を結合してmoduleや必須フローを除外しないことを確認します。</summary>
    /// <remarks>Windowsの6実行すべてで分類条件とAND結合し、新しい実行へfilterが渡らない誤りを検出します。</remarks>
    [TestMethod]
    public void StandardFilterKeepsModuleSelectionAndRequiredDailyScenarios()
    {
        const string filter = "FullyQualifiedName~A|TestCategory=Named";
        var plan = VerificationPlan.Parse(["verify", "--filter", filter], 2);
        CollectionAssert.AreEqual(new[] { "Core", "Windows", "Windows", "Windows", "Windows", "Windows", "Windows", "Scenarios" }, plan.Modules.Select(module => module.Name).ToArray());
        Assert.AreEqual(filter, plan.Modules.Single(module => module.Name == "Core").Filter);
        foreach (string category in WindowsNamedCategories)
        {
            Assert.AreEqual($"(TestCategory={category})&({filter})", plan.Modules.Single(module => module.ExecutionId == category).Filter);
        }
        string negations = string.Join('&', WindowsNamedCategories.Select(category => $"(TestCategory!={category})"));
        Assert.AreEqual($"({negations})&({filter})", plan.Modules.Single(module => module.ExecutionId == "Windows.Remaining").Filter);
        Assert.AreEqual($"(TestCategory=Daily)&({filter})", plan.Modules.Single(module => module.Name == "Scenarios").Filter);
        CollectionAssert.AreEqual(new[] { "SC-01", "SC-02", "SC-09" }, plan.RequiredScenarioIds["Scenarios"].ToArray());
        Assert.AreEqual($"(TestCategory=Suite.chart-info-edge)&({filter})",
            VerificationPlan.Parse(["compatibility", "--filter", filter, "--suite", "chart-info-edge"], 2).Modules.Single().Filter);
        Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["dev", "--filter"], 2));
        Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["dev", "--filter", filter, "--filter", filter], 2));
    }

    /// <summary>CPU予算Bを、UI枠の同時数W=clamp(B/2,1,7)とCoreのworker数max(1,B-W+1)へ分け、単一CPUと上限超過でも過剰なworkerを要求しないことを保証します。</summary>
    /// <remarks>旧式のB/4やB-W-1の残存、上下のclampの欠けを検出します。</remarks>
    [TestMethod]
    [DataRow(1, 1, 1, 1)]
    [DataRow(2, 2, 1, 2)]
    [DataRow(7, 7, 3, 5)]
    [DataRow(8, 8, 4, 5)]
    [DataRow(12, 12, 6, 7)]
    [DataRow(14, 14, 7, 8)]
    [DataRow(16, 16, 7, 10)]
    [DataRow(32, 16, 7, 10)]
    public void DailyModulesShareFiniteBudget(int processors, int expectedBudget, int uiConcurrency, int coreWorkers)
    {
        var plan = VerificationPlan.Create("dev", processors);
        Assert.AreEqual(expectedBudget, plan.Budget);
        Assert.AreEqual(uiConcurrency, plan.UiConcurrency);
        Assert.AreEqual("Release", plan.Configuration);
        Assert.AreEqual(1, plan.Modules.Where(module => module.Name == "Windows").Select(module => module.ProjectPath).Distinct().Count());
        VerificationModule core = plan.Modules.Single(module => module.Name == "Core");
        Assert.AreEqual(coreWorkers, core.Workers);
        Assert.AreEqual("TestCategory=Daily", plan.Modules.Single(module => module.Name == "Scenarios").Filter);
        Assert.IsTrue(plan.Modules.Where(module => module.Name != "Core").All(module => module.UsesUi && module.Workers == 1));
        Assert.AreEqual(coreWorkers.ToString(), core.CreateRunSettings().Descendants("Workers").Single().Value);
    }

    /// <summary>Windows moduleを6実行へ分け、名前付き5実行が自分のカテゴリだけを選び、Remainingが5カテゴリすべての否定であることを保証します。</summary>
    /// <remarks>Remainingの否定の欠け（二重実行）、実行のないカテゴリの否定（ケースが黙って落ちる）、実行の欠けや余分、workerが1を超える誤りを検出します。</remarks>
    [TestMethod]
    [DataRow("dev")]
    [DataRow("verify")]
    [DataRow("full")]
    public void WindowsExecutionsPartitionByNamedCategories(string profile)
    {
        var plan = VerificationPlan.Create(profile, 12, distributionCatalog: profile == "full" ? Path.GetFullPath("catalog.json") : null);
        VerificationModule[] windows = plan.Modules.Where(module => module.Name == "Windows").ToArray();
        CollectionAssert.AreEquivalent(WindowsExecutionIds, windows.Select(module => module.ExecutionId).ToArray());
        foreach (string category in WindowsNamedCategories)
        {
            Assert.AreEqual($"TestCategory={category}", windows.Single(module => module.ExecutionId == category).Filter);
        }
        string remaining = windows.Single(module => module.ExecutionId == VerificationPlan.WindowsRemainingId).Filter ?? "";
        string[] negated = remaining.Split('&').Select(term => term.Trim('(', ')')).ToArray();
        Assert.IsTrue(negated.All(term => term.StartsWith("TestCategory!=", StringComparison.Ordinal)), remaining);
        CollectionAssert.AreEquivalent(WindowsNamedCategories, negated.Select(term => term["TestCategory!=".Length..]).ToArray());
        Assert.AreEqual(1, windows.Select(module => module.ProjectPath).Distinct().Count());
        Assert.IsTrue(windows.All(module => module.Workers == 1 && module.UsesUi));
    }

    /// <summary>FullはReleaseの和集合で日常moduleを重複せず、明示環境・性能suiteを混入させず、日常とFullの運用上限を維持することを保証します。</summary>
    [TestMethod]
    public void FullAndExplicitSuitesKeepTheirOwnCoverage()
    {
        var full = VerificationPlan.Create("full", 8, distributionCatalog: Path.GetFullPath("catalog.json"));
        CollectionAssert.AreEqual(new[] { "Core", "Windows", "Windows", "Windows", "Windows", "Windows", "Windows", "Scenarios", "Desktop.E2E" }, full.Modules.Select(module => module.Name).ToArray());
        VerificationModule scenarios = full.Modules.Single(module => module.Name == "Scenarios");
        VerificationModule desktop = full.Modules.Single(module => module.Name == "Desktop.E2E");
        Assert.IsNull(scenarios.Filter);
        Assert.IsNull(desktop.Filter);
        Assert.AreEqual(1, desktop.Workers);
        Assert.IsTrue(desktop.UsesUi);
        Assert.AreEqual("Release", full.Configuration);
        Assert.IsTrue(full.Format);
        Assert.AreEqual(TimeSpan.FromSeconds(1380), full.TestTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(600), VerificationPlan.Create("dev", 8).TestTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(600), VerificationPlan.Create("verify", 8).TestTimeout);
        CollectionAssert.AreEqual(new[] { "SC-01", "SC-02", "SC-05", "SC-09", "SC-10A", "SC-10B", "SC-10C", "SC-11", "SC-12", "SC-13", "SC-14", "SC-ExistingData", "SC-CurrentUpdate" }, full.RequiredScenarioIds["Scenarios"].ToArray());
        CollectionAssert.AreEqual(new[] { "DT-01", "DT-02", "DT-03", "SC-16", "SC-15A", "SC-15C" }, full.RequiredScenarioIds["Desktop.E2E"].ToArray());
        Assert.AreEqual(2, full.RequiredScenarioIds.Count);
        Assert.AreEqual("Release", VerificationPlan.Create("verify", 8).Configuration);
        Assert.IsTrue(VerificationPlan.Create("verify", 8).Format);
        Assert.IsFalse(VerificationPlan.Create("dev", 8).Format);
        Assert.AreEqual("Performance", VerificationPlan.Create("performance", 8, "scan-commit").Modules.Single().Name);
        Assert.Throws<ArgumentException>(() => VerificationPlan.Create("compatibility", 8));
    }

    /// <summary>正式Fullのfilterはplan生成時点で拒否し、準備・publish・test起動へ渡さないことを保証します。</summary>
    [TestMethod]
    [DataRow("TestCategory=Daily")]
    [DataRow("")]
    public void FullRejectsFilterBeforeCreatingAnExecutionPlan(string filter)
        => Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["full", "--distribution-catalog", Path.GetFullPath("catalog.json"), "--filter", filter], 8));

    /// <summary>Fullは明示した絶対catalogだけを受け取り、欠指定・相対パス・他profileへの候補指定を準備前に拒否します。</summary>
    [TestMethod]
    public void DistributionCatalogIsRequiredOnlyForFull()
    {
        string path = Path.GetFullPath("catalog.json");
        Assert.AreEqual(path, VerificationPlan.Parse(["full", "--distribution-catalog", path], 8).DistributionCatalogPath);
        Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["full"], 8));
        Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["full", "--distribution-catalog", "catalog.json"], 8));
        Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(["verify", "--distribution-catalog", path], 8));
    }

    /// <summary>登録suiteだけをRelease・単一workerの標準MTPへ渡し、起動から回収までのsuite別上限を適用します。</summary>
    [TestMethod]
    [DataRow("chart-info-bms", 60)]
    [DataRow("chart-info-bmson", 60)]
    [DataRow("chart-info-production", 60)]
    [DataRow("chart-info-production-slow", 60)]
    [DataRow("chart-info-production-latest", 60)]
    [DataRow("chart-info-edge", 60)]
    [DataRow("chart-info-archive", 60)]
    [DataRow("chartstring-java", 60)]
    [DataRow("DriveRoot", 180)]
    [DataRow("DirectorySymbolicLink", 180)]
    [DataRow("CrossVolume", 60)]
    [DataRow("Junction", 60)]
    [DataRow("install-acl", 60)]
    [DataRow("everything-native-path-identity", 60)]
    [DataRow("audio-encoders", 60)]
    [DataRow("audio-encoder-child", 60)]
    [DataRow("table-gpu", 60)]
    public void RegisteredCompatibilitySuiteSelectsOneReleaseModule(string suite, int timeoutSeconds)
    {
        var plan = VerificationPlan.Parse(["compatibility", "--suite", suite], 8);
        VerificationModule module = plan.Modules.Single();
        Assert.AreEqual(suite, plan.Suite);
        Assert.AreEqual("Compatibility", module.Name);
        Assert.AreEqual($"TestCategory=Suite.{suite}", module.Filter);
        Assert.AreEqual("Release", plan.Configuration);
        Assert.IsFalse(plan.Format);
        Assert.IsTrue(module.UsesUi);
        Assert.AreEqual(1, module.Workers);
        Assert.AreEqual("MethodLevel", module.CreateRunSettings().Descendants("Scope").Single().Value);
        Assert.AreEqual(TimeSpan.FromSeconds(timeoutSeconds), plan.TestTimeout);
        Assert.AreEqual("tests/verification-compatibility.slnf", plan.SolutionFilter);
        Assert.AreEqual(0, plan.RequiredScenarioIds.Count);
        const string filter = "FullyQualifiedName~Reference|TestCategory=OtherSuite";
        Assert.AreEqual($"(TestCategory=Suite.{suite})&({filter})",
            VerificationPlan.Parse(["compatibility", "--suite", suite, "--filter", filter], 8).Modules.Single().Filter);
    }

    /// <summary>欠指定・空白・未知・一括名・大小文字違いは実行計画を作らず、準備前に拒否します。</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("Everything")]
    [DataRow("all")]
    [DataRow("environment")]
    [DataRow("Chart-info-bms")]
    public void UnregisteredCompatibilitySuiteCannotCreatePlan(string? suite)
        => Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(
            suite is null ? ["compatibility"] : ["compatibility", "--suite", suite], 8));
    /// <summary>正式性能suiteは全仕事量をRelease・UI排他・単一workerへ渡し、suite固有の監視上限を一回だけ設定します。</summary>
    [TestMethod]
    [DataRow("scan-commit", 180)]
    [DataRow("lr2-sync", 180)]
    [DataRow("folder-mutation", 180)]
    [DataRow("copy-tracking", 60)]
    [DataRow("bmson-continuation", 60)]
    [DataRow("row-cache", 180)]
    [DataRow("playlist-summary", 300)]
    [DataRow("install-estimation", 600)]
    [DataRow("audio", 300)]
    public void RegisteredPerformanceSuiteKeepsFixedWorkloadAndExecutionBoundary(string suite, int timeoutSeconds)
    {
        var plan = VerificationPlan.Parse(["performance", "--suite", suite], 16);
        VerificationModule module = plan.Modules.Single();
        Assert.AreEqual(suite, plan.Suite);
        Assert.AreEqual("Performance", module.Name);
        Assert.AreEqual($"TestCategory=Suite.{suite}", module.Filter);
        Assert.AreEqual("Release", plan.Configuration);
        Assert.IsFalse(plan.Format);
        Assert.IsTrue(module.UsesUi);
        Assert.AreEqual(1, module.Workers);
        Assert.AreEqual("1", module.CreateRunSettings().Descendants("Workers").Single().Value);
        Assert.AreEqual("MethodLevel", module.CreateRunSettings().Descendants("Scope").Single().Value);
        Assert.AreEqual(TimeSpan.FromSeconds(timeoutSeconds), plan.TestTimeout);
        Assert.AreEqual("tests/verification-performance.slnf", plan.SolutionFilter);
        Assert.AreEqual(0, plan.RequiredScenarioIds.Count);
    }

    /// <summary>未指定・未知suiteと部分filterを準備前に拒否し、全負荷を実行しない正式成功を作りません。</summary>
    [TestMethod]
    public void PerformanceRejectsMissingUnknownSuiteAndPartialFilter()
    {
        foreach (string? suite in new string?[] { null, "", " ", "all", "Scan", "Audio" })
        {
            Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(
                suite is null ? ["performance"] : ["performance", "--suite", suite], 8));
        }
        foreach (string filter in new[] { "", "FullyQualifiedName~Single", "TestCategory=Suite.audio" })
        {
            Assert.Throws<ArgumentException>(() => VerificationPlan.Parse(
                ["performance", "--suite", "audio", "--filter", filter], 8));
        }
    }

}
