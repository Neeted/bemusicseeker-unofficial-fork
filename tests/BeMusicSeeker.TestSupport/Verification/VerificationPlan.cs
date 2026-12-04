using System.Xml.Linq;

namespace BeMusicSeeker.TestSupport.Verification;

/// <summary>発見とケースの分配をMTPに任せる、固定module単位の実行要求です。</summary>
internal sealed record VerificationModule(string Name, string? Filter, int Workers, bool UsesUi)
{
    /// <summary>同じassemblyの分割実行を区別する、出力と結果照合の識別子です。</summary>
    internal string ExecutionId { get; init; } = Name;

    /// <summary>リポジトリ内のtest projectです。</summary>
    internal string ProjectPath => $"tests/BeMusicSeeker.{Name}.Tests/BeMusicSeeker.{Name}.Tests.csproj";

    /// <summary>実行専有の標準MSTest設定を生成します。</summary>
    internal XDocument CreateRunSettings() => new(new XElement("RunSettings", new XElement("MSTest",
        new XElement("Parallelize", new XElement("Workers", Workers), new XElement("Scope", "MethodLevel")))));
}

/// <summary>profileの集合、configuration、資源に基づく実行順だけを定めます。</summary>
internal sealed record VerificationPlan(string Profile, string Configuration, bool Format, IReadOnlyList<VerificationModule> Modules, int Budget)
{
    private static readonly IReadOnlyDictionary<string, TimeSpan> CompatibilitySuites = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
    {
        ["DriveRoot"] = TimeSpan.FromSeconds(180),
        ["DirectorySymbolicLink"] = TimeSpan.FromSeconds(180),
        ["CrossVolume"] = TimeSpan.FromSeconds(60),
        ["Junction"] = TimeSpan.FromSeconds(60),
        ["install-acl"] = TimeSpan.FromSeconds(60),
        ["everything-native-path-identity"] = TimeSpan.FromSeconds(60),
        ["audio-encoders"] = TimeSpan.FromSeconds(60),
        ["audio-encoder-child"] = TimeSpan.FromSeconds(60),
        ["table-gpu"] = TimeSpan.FromSeconds(60),
        ["chart-info-bms"] = TimeSpan.FromSeconds(60),
        ["chart-info-bmson"] = TimeSpan.FromSeconds(60),
        ["chart-info-production"] = TimeSpan.FromSeconds(60),
        ["chart-info-production-slow"] = TimeSpan.FromSeconds(60),
        ["chart-info-production-latest"] = TimeSpan.FromSeconds(60),
        ["chart-info-edge"] = TimeSpan.FromSeconds(60),
        ["chart-info-archive"] = TimeSpan.FromSeconds(60),
        ["chartstring-java"] = TimeSpan.FromSeconds(60),
    };

    private static readonly IReadOnlyDictionary<string, TimeSpan> PerformanceSuites = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
    {
        ["scan-commit"] = TimeSpan.FromSeconds(180),
        ["lr2-sync"] = TimeSpan.FromSeconds(180),
        ["folder-mutation"] = TimeSpan.FromSeconds(180),
        ["copy-tracking"] = TimeSpan.FromSeconds(60),
        ["bmson-continuation"] = TimeSpan.FromSeconds(60),
        ["row-cache"] = TimeSpan.FromSeconds(180),
        ["playlist-summary"] = TimeSpan.FromSeconds(300),
        ["install-estimation"] = TimeSpan.FromSeconds(600),
        ["audio"] = TimeSpan.FromSeconds(300),
    };

    /// <summary>Windows moduleをクラス単位のTestCategoryで分ける実行を、UI枠への要求順に並べたものです。</summary>
    /// <remarks>Remainingは名前付きの全カテゴリの否定で、どれにも属さないケースを一度だけ実行します。</remarks>
    private static readonly string[] WindowsCategories = ["Windows.ShellWorkspace", "Windows.Shell", "Windows.Library", "Windows.SettingsCompletion", "Windows.Settings"];

    /// <summary>名前付きの分類カテゴリのどれにも属さないWindowsのケースを実行する、残余の実行の識別子です。</summary>
    internal const string WindowsRemainingId = "Windows.Remaining";

    /// <summary>UI枠の同時数Wです。論理CPUの予算の半分を、1以上7以下で使います。</summary>
    internal static int UiConcurrencyFor(int budget) => Math.Clamp(budget / 2, 1, 7);

    /// <summary>この計画のUI枠の同時数Wです。Coreは枠の外で並行するため数えません。</summary>
    internal int UiConcurrency => UiConcurrencyFor(Budget);

    /// <summary>明示選択されたsuite名です。日常・Fullでは指定しません。</summary>
    internal string? Suite { get; private init; }

    /// <summary>Fullが検査して利用する既存catalogの絶対パスです。</summary>
    internal string? DistributionCatalogPath { get; private init; }

    /// <summary>固定profileを解決します。空moduleや環境不足を除外するfallbackは設けません。</summary>
    internal static VerificationPlan Create(string profile, int processors, string? suite = null, string? filter = null, string? distributionCatalog = null)
    {
        int budget = Math.Clamp(processors, 1, 16);
        bool full = profile == "full";
        if (full ? distributionCatalog is null || !Path.IsPathFullyQualified(distributionCatalog) : distributionCatalog is not null)
        {
            throw new ArgumentException("fullには --distribution-catalog の絶対パスが必要です。他profileでは指定できません。");
        }
        if (profile == "compatibility" && (suite is null || !CompatibilitySuites.ContainsKey(suite)))
        {
            throw new ArgumentException($"--suite に登録済みのCompatibility suite名を指定してください: {suite}");
        }
        if (profile == "performance" && (suite is null || !PerformanceSuites.ContainsKey(suite)))
        {
            throw new ArgumentException($"--suite に登録済みのPerformance suite名を指定してください: {suite}");
        }
        if (profile == "performance" && filter is not null)
        {
            throw new ArgumentException("正式performanceでは --filter を指定できません。局所検証は対象projectを直接実行してください。");
        }
        if (full && filter is not null)
        {
            throw new ArgumentException("正式fullでは --filter を指定できません。局所検証は対象projectを直接実行してください。");
        }
        VerificationModule[] modules = profile switch
        {
            // UI枠が足りないときは、所要が長い実行を先に開始し、短い実行を後に回します。
            "dev" or "verify" or "full" => [
                new("Core", null, Math.Max(1, budget - UiConcurrencyFor(budget) + 1), false),
                .. WindowsCategories[..3].Select(NamedWindowsExecution),
                new("Windows", string.Join('&', WindowsCategories.Select(category => $"(TestCategory!={category})")), 1, true) { ExecutionId = WindowsRemainingId },
                .. WindowsCategories[3..].Select(NamedWindowsExecution),
                new("Scenarios", full ? null : "TestCategory=Daily", 1, true),
                .. full ? new VerificationModule[] { new("Desktop.E2E", null, 1, true) } : []],
            "compatibility" => [new("Compatibility", SuiteFilter(suite), 1, true)],
            "performance" => [new("Performance", SuiteFilter(suite), 1, true)],
            _ => throw new ArgumentException($"未知のprofileです: {profile}"),
        };
        if (suite is not null && profile is not ("compatibility" or "performance"))
        {
            throw new ArgumentException("--suite は compatibility/performance で指定します。");
        }
        if (filter is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filter);
            modules = modules.Select(module => module with
            {
                Filter = module.Filter is null ? filter : $"({module.Filter})&({filter})",
            }).ToArray();
        }
        return new VerificationPlan(profile, "Release",
            profile is "verify" or "full", modules, budget)
        { Suite = suite, DistributionCatalogPath = distributionCatalog };
    }

    /// <summary>module集合を変えず、suite・標準MTP filter・Full専用の絶対catalogを受け取ります。filter自体の文法はMTPへ委譲します。</summary>
    internal static VerificationPlan Parse(string[] args, int processors)
    {
        if (args.Length == 0 || args.Length % 2 == 0)
        {
            throw new ArgumentException("利用方法: <profile> [--suite 対象名] [--filter 標準MTP条件] [--distribution-catalog 絶対パス]");
        }
        string? suite = null;
        string? filter = null;
        string? distributionCatalog = null;
        for (int index = 1; index < args.Length; index += 2)
        {
            switch (args[index])
            {
                case "--suite" when suite is null:
                    suite = args[index + 1];
                    break;
                case "--distribution-catalog" when distributionCatalog is null:
                    distributionCatalog = args[index + 1];
                    break;
                case "--filter" when filter is null:
                    filter = args[index + 1];
                    break;
                default:
                    throw new ArgumentException($"未知または重複したoptionです: {args[index]}");
            }
        }
        return Create(args[0], processors, suite, filter, distributionCatalog);
    }

    /// <summary>選択した利用フローの短IDです。SC-07はCompatibilityに所属し、DataRowや全FQNへ展開しません。</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> RequiredScenarioIds => Profile switch
    {
        "dev" or "verify" => new Dictionary<string, IReadOnlyList<string>> { ["Scenarios"] = ["SC-01", "SC-02", "SC-09"] },
        "full" => new Dictionary<string, IReadOnlyList<string>>
        {
            ["Scenarios"] = ["SC-01", "SC-02", "SC-05", "SC-09", "SC-10A", "SC-10B", "SC-10C", "SC-11", "SC-12", "SC-13", "SC-14", "SC-ExistingData", "SC-CurrentUpdate"],
            ["Desktop.E2E"] = ["DT-01", "DT-02", "DT-03", "SC-16", "SC-15A", "SC-15C"],
        },
        _ => new Dictionary<string, IReadOnlyList<string>>(),
    };

    /// <summary>全test moduleに一度だけ与える上限です。明示suiteは起動・前提検査・通常回収まで共有し、速度の合否閾値とは区別します。</summary>
    internal TimeSpan TestTimeout => Profile switch
    {
        "compatibility" => CompatibilitySuites[Suite ?? throw new InvalidOperationException("Compatibility suiteが未指定です。")],
        "performance" => PerformanceSuites[Suite ?? throw new InvalidOperationException("Performance suiteが未指定です。")],
        _ => TimeSpan.FromSeconds(Profile == "full" ? 1380 : 600),
    };

    /// <summary>標準solution filterの選択先です。実行中のVerify自身は含めません。</summary>
    internal string SolutionFilter => $"tests/verification-{(Profile is "dev" or "verify" ? "dev" : Profile)}.slnf";

    private static VerificationModule NamedWindowsExecution(string category) =>
        new("Windows", $"TestCategory={category}", 1, true) { ExecutionId = category };

    private static string SuiteFilter(string? suite)
    {
        if (string.IsNullOrWhiteSpace(suite) || suite.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new ArgumentException("--suite に対象suite名を指定してください。");
        }
        return $"TestCategory=Suite.{suite}";
    }
}
