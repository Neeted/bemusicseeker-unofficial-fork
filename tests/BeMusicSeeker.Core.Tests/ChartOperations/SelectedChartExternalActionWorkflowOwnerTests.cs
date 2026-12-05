using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class SelectedChartExternalActionWorkflowOwnerTests
{
    /// <summary>既存パスでフォルダを開く要求をshellへ渡し、対象の取り違えや転送漏れを検出します。</summary>
    [TestMethod]
    public void Execute_OpenExplorerPassesExistingPathToGateway()
    {
        var explorerPaths = new List<string>();
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            explorerOpen: path =>
            {
                explorerPaths.Add(path);
                return new ExplorerOpenResult { Kind = ExplorerOpenResultKind.SelectedFile };
            });
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.OpenFolder);

        owner.Execute(target, SelectedChartExternalActionKind.OpenExplorer);

        CollectionAssert.AreEqual(new[] { @"C:\Songs\alpha.bms" }, explorerPaths);
    }

    /// <summary>関連付け起動が失敗しても一回の呼出しで終え、操作へ例外を漏らす誤りを検出します。</summary>
    [TestMethod]
    public void Execute_OpenFileSuppressesAssociatedLauncherFailure()
    {
        int launcherCalls = 0;
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            associatedFileLauncher: _ =>
            {
                launcherCalls++;
                throw new InvalidOperationException("association failed");
            });
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.OpenFile);

        owner.Execute(target, SelectedChartExternalActionKind.OpenFile);

        Assert.AreEqual(1, launcherCalls);
    }

    /// <summary>非対応の対象を含むファイル不在の入力ではfolder・file操作を実行せず、shellを呼ぶ誤りを検出します。</summary>
    [TestMethod]
    public void Execute_MissingPathOrCapabilityDoesNotOpenAnything()
    {
        int gatewayCalls = 0;
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: _ => false,
            explorerOpen: _ =>
            {
                gatewayCalls++;
                return new ExplorerOpenResult();
            },
            associatedFileLauncher: _ => gatewayCalls++);
        ChartOperationTarget noCapability = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.None);
        ChartOperationTarget missingPath = CreateTarget(
            @"C:\Songs\beta.bms",
            ChartOperationCapabilities.OpenFile);

        owner.Execute(noCapability, SelectedChartExternalActionKind.OpenExplorer);
        owner.Execute(missingPath, SelectedChartExternalActionKind.OpenFile);

        Assert.AreEqual(0, gatewayCalls);
    }

    /// <summary>playlistの詳細SHA256を解決入力とKaleid URLまで保持し、保存投影でhashを落とす誤りを検出します。</summary>
    [TestMethod]
    public void ResolveConfiguredActions_PlaylistStorageProjectionPreservesChartInfoSha256()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = RightClickActionSettingsDefaults.SerializedJson;
            });
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(settingsProvider: () => settings);
        string chartInfoSha256 = new string('c', 64);
        var chartInfo = new BeMusicSeeker.Models.ChartDetails { sha256 = chartInfoSha256 };
        ChartFile storageOwner = ChartTestValues.Empty();
        storageOwner = storageOwner with { Path = @"C:\Songs\alpha.bms", Md5 = new string('d', 32) };
        ChartFile chart = ChartFileProjection.FromBmsMetadata(
            storageOwner.Path,
            storageOwner.Md5,
            null,
            "Title",
            "Artist",
            "Genre",
            "Folder",
            string.Empty,
            null,
            null,
            chartInfo);
        var entry = new TestablePlaylistEntry(storageOwner.Md5);
        PlaylistDetailRow row = new PlaylistDetailSourceRow(
            entry,
            chart,
            entryChartInfo: chartInfo,
            resolvedChartRef: LibraryChartRef.FromChartFile((storageOwner)))
            .CreateViewRow();

        Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(
            row,
            ChartOperationSourceScope.PlaylistOwned,
            out ChartOperationTarget target));
        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        Assert.AreEqual(chartInfoSha256, input.Sha256);

        RightClickActionResolution resolution = owner.ResolveConfiguredActions(input);
        ResolvedRightClickWebAction kaleid = resolution.WebActions.Single(action =>
            action.Id == "kaleid-ir");
        Assert.AreEqual("https://kaleidir.com/charts/" + chartInfoSha256, kaleid.Url);
    }

    /// <summary>未所持プレイリストの実投影は形式不明と元hashを渡し、三設定形式のWeb操作を設定順で起動します。</summary>
    [TestMethod]
    public void MissingPlaylistProjectionAllowsEveryWebChartKind()
    {
        var entry = new BeMusicSeeker.TestSupport.Components.TestablePlaylistEntry(new string('d', 32), "Missing");
        entry.SetSha256(new string('a', 64));
        PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, null).CreateViewRow();
        Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(row, out ChartOperationTarget target));
        Assert.IsTrue(target.IsPlaylistMissing);
        var launched = new List<string>();
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(new RightClickActionSettings(
            new[] { ExternalChartKind.BmsOnly, ExternalChartKind.BmsonOnly, ExternalChartKind.All }.Select((kind, index) =>
                new RightClickWebActionDefinition("web" + index, "Web", "https://example.test/" + index + "/{md5}/{sha256}", true, kind)), []));
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(urlLauncher: launched.Add, settingsProvider: () => settings);
        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        Assert.IsNull(input.ChartKind);
        Assert.IsNull(input.LocalFilePath);
        Assert.AreEqual(new string('d', 32), input.Md5);
        Assert.AreEqual(new string('a', 64), input.Sha256);
        RightClickActionResolution actions = owner.ResolveConfiguredActions(input);
        CollectionAssert.AreEqual(new[] { "web0", "web1", "web2" }, actions.WebActions.Select(action => action.Id).ToArray());
        foreach (ResolvedRightClickWebAction action in actions.WebActions)
        {
            Assert.IsTrue(owner.ExecuteConfiguredAction(input, ConfiguredExternalActionKind.Web, action.Id).Succeeded);
        }
        CollectionAssert.AreEqual(Enumerable.Range(0, 3).Select(index => "https://example.test/" + index + "/" + new string('d', 32) + "/" + new string('a', 64)).ToArray(), launched);
    }

    /// <summary>URL起動の例外をWebLaunchFailedとして返し、成功扱いや元の例外欠落を検出します。</summary>
    [TestMethod]
    public void Execute_UrlLauncherFailureReturnsTypedResult()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = RightClickActionSettingsDefaults.SerializedJson;
            });
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            urlLauncher: _ => throw new InvalidOperationException("browser failed"),
            settingsProvider: () => settings);
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.None,
            sha256: new string('b', 64));

        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        ExternalConfiguredActionResult result = owner.ExecuteConfiguredAction(
            input,
            ConfiguredExternalActionKind.Web,
            "mocha");

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(ExternalConfiguredActionFailureKind.WebLaunchFailed, result.FailureKind);
        Assert.IsInstanceOfType(result.Exception, typeof(InvalidOperationException));
    }

    /// <summary>所有BMS・保留BMS/BMSONの空白を含むパスと引用符を含むラベルを起動要求まで保持し、設定から削除後の再起動やtoken欠落を検出します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Execute_ConfiguredProgramRechecksActionAndPassesResolvedTokens(bool bmson, bool pending)
    {
        ChartFileKind kind = bmson ? ChartFileKind.Bmson : ChartFileKind.Bms;
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("--label \"A\"\"B\" --chart \"{filePath}\"", out ExternalProgramArgumentTemplate? template, out string error), error);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(
            new RightClickActionSettings(
                [],
                [new RightClickProgramActionDefinition(
                    "player",
                    "Player",
                    @"C:\Tools\player.exe",
                    template,
                    enabled: true)]));
        TestExternalProgramLaunchGateway programGateway = new();
        string chartPath = @"C:\Songs\folder name\alpha." + (kind == ChartFileKind.Bmson ? "bmson" : "bms");
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: path => path == chartPath,
            settingsProvider: () => settings,
            externalProgramLaunchGateway: programGateway);
        ChartFile chart = CreateChart(chartPath, kind);
        LibraryChartRow row = pending
            ? LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(chart))
            : LibraryChartRow.FromChartFile(chart);
        Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(row, pending, out ChartOperationTarget target));
        Assert.AreEqual(!pending, target.IsOwned);
        Assert.AreEqual(pending, target.IsPending);
        Assert.AreSame(row.PackageEntry, target.PackageEntry);

        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        Assert.AreEqual(bmson ? ExternalChartKind.BmsonOnly : ExternalChartKind.BmsOnly, input.ChartKind);
        RightClickActionResolution resolution = owner.ResolveConfiguredActions(input);
        Assert.AreEqual(1, resolution.ProgramActions.Count);
        CollectionAssert.AreEqual(
            new[] { "--label", "A\"B", "--chart", chartPath },
            resolution.ProgramActions[0].Arguments.ToArray());

        ExternalConfiguredActionResult result = owner.ExecuteConfiguredAction(
            input,
            ConfiguredExternalActionKind.Program,
            "player");

        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(programGateway.Request);
        Assert.AreEqual(@"C:\Tools\player.exe", programGateway.Request.ExecutablePath);
        Assert.AreEqual(chartPath, programGateway.Request.ChartFilePath);
        CollectionAssert.AreEqual(
            new[] { "--label", "A\"B", "--chart", chartPath },
            programGateway.Request.Arguments.ToArray());

        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(
            new RightClickActionSettings([], []));
        ExternalConfiguredActionResult unavailable = owner.ExecuteConfiguredAction(
            input, ConfiguredExternalActionKind.Program, "player");

        Assert.AreEqual(ExternalConfiguredActionFailureKind.ActionUnavailable, unavailable.FailureKind);
        Assert.AreEqual(1, programGateway.RequestCount);
    }

    /// <summary>playlist未解決・hashのみ・保留ファイル不在・権限不在ではprogram候補と起動を拒否し、実行可能性の漏れを検出します。</summary>
    [TestMethod]
    [DataRow("playlist-missing")]
    [DataRow("hash-only")]
    [DataRow("missing-pending-file")]
    [DataRow("no-open-file-capability")]
    public void ResolveConfiguredProgram_RejectsUnavailableFileTargetsWithoutLaunching(string condition)
    {
        const string chartPath = @"C:\Songs\alpha.bms";
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(
                new RightClickActionSettings([], [new RightClickProgramActionDefinition(
                    "player", "Player", @"C:\Tools\player.exe", template, enabled: true)]));
            });
        TestExternalProgramLaunchGateway programGateway = new();
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: path => path == chartPath && condition != "missing-pending-file",
            settingsProvider: () => settings,
            externalProgramLaunchGateway: programGateway);
        ChartFile chart = CreateChart(condition == "hash-only" ? null : chartPath, ChartFileKind.Bms);
        ChartOperationTarget target;
        if (condition == "playlist-missing")
        {
            ChartFile missingChart = CreateChart(chartPath, ChartFileKind.Bms, md5: null);
            var entry = new TestablePlaylistEntry(new string('d', 32));
            PlaylistDetailRow row = new PlaylistDetailSourceRow(entry, missingChart).CreateViewRow();
            Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(row, out target));
            Assert.IsTrue(target.IsPlaylistMissing);
        }
        else if (condition == "no-open-file-capability")
        {
            target = CreateTarget(chartPath, ChartOperationCapabilities.None);
        }
        else
        {
            var row = LibraryChartRow.FromPackageChartEntry(PackageChartEntry.FromChart(chart));
            Assert.IsTrue(GridRowResolver.TryGetChartOperationTarget(row, isPendingSection: true, out target));
        }

        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        Assert.IsNull(input.LocalFilePath);
        Assert.AreEqual(0, owner.ResolveConfiguredActions(input).ProgramActions.Count);
        ExternalConfiguredActionResult result = owner.ExecuteConfiguredAction(
            input, ConfiguredExternalActionKind.Program, "player");
        Assert.AreEqual(ExternalConfiguredActionFailureKind.ActionUnavailable, result.FailureKind);
        Assert.AreEqual(0, programGateway.RequestCount);
    }

    /// <summary>gatewayの実行ファイル不在を専用失敗と診断へ写し、成功や別分類への取り違えを検出します。</summary>
    [TestMethod]
    public void Execute_ConfiguredProgramMapsGatewayMissingExecutableToTypedFailure()
    {
        Assert.IsTrue(ExternalProgramArgumentTemplate.TryParse("{filePath}", out ExternalProgramArgumentTemplate? template, out string error), error);
        Settings settings = TestSettingsFactory.CreateIsolatedSettings();
        settings.RightClickActionsJson = RightClickActionSettingsSerializer.Serialize(
            new RightClickActionSettings(
                [],
                [new RightClickProgramActionDefinition(
                    "player",
                    "Player",
                    @"C:\Tools\player.exe",
                    template,
                    enabled: true)]));
        TestExternalProgramLaunchGateway programGateway = new()
        {
            Result = ExternalProgramLaunchResult.Failure(
                ExternalProgramLaunchFailureKind.MissingExecutable,
                "raw executable detail")
        };
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            settingsProvider: () => settings,
            externalProgramLaunchGateway: programGateway);
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.OpenFile);

        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        ExternalConfiguredActionResult result = owner.ExecuteConfiguredAction(
            input,
            ConfiguredExternalActionKind.Program,
            "player");

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(ExternalConfiguredActionFailureKind.ProgramExecutableMissing, result.FailureKind);
        Assert.AreEqual("raw executable detail", result.Diagnostic);
    }

    /// <summary>不正な設定JSONを診断付きInvalidSettingsで返し、既定設定へ置換して実行する誤りを検出します。</summary>
    [TestMethod]
    public void Execute_InvalidSettingsReturnsTypedFailureWithInternalDiagnosticOnly()
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
            {
                values.RightClickActionsJson = "{invalid";
            });
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            settingsProvider: () => settings);
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.OpenFile);

        Assert.IsTrue(owner.TryCreateResolutionInput(target, out RightClickActionResolutionInput input));
        ExternalConfiguredActionResult result = owner.ExecuteConfiguredAction(
            input,
            ConfiguredExternalActionKind.Web,
            "bms-ir");

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(ExternalConfiguredActionFailureKind.InvalidSettings, result.FailureKind);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Diagnostic));
    }

    /// <summary>既存ファイルと操作権限の照会だけで実行可を返し、照会時に起動する副作用を検出します。</summary>
    [TestMethod]
    public void CanExecute_UsesExistingLocalEligibilityWithoutInvokingLaunchers()
    {
        int launchCalls = 0;
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: _ => true,
            explorerOpen: _ =>
            {
                launchCalls++;
                return new ExplorerOpenResult();
            },
            associatedFileLauncher: _ => launchCalls++);
        ChartOperationTarget target = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.OpenFolder | ChartOperationCapabilities.OpenFile);

        Assert.IsTrue(owner.CanExecute(target, SelectedChartExternalActionKind.OpenExplorer));
        Assert.IsTrue(owner.CanExecute(target, SelectedChartExternalActionKind.OpenFile));
        Assert.AreEqual(0, launchCalls);
    }

    /// <summary>非対応の対象を含むファイル不在の入力でfile・folderの両操作を拒否し、入口ごとの受付漏れを検出します。</summary>
    [TestMethod]
    public void CanExecute_RejectsMissingLocalPathCapability()
    {
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(fileExists: _ => false);
        ChartOperationTarget noCapability = CreateTarget(
            @"C:\Songs\alpha.bms",
            ChartOperationCapabilities.None);
        ChartOperationTarget missingFile = CreateTarget(
            @"C:\Songs\beta.bms",
            ChartOperationCapabilities.OpenFolder | ChartOperationCapabilities.OpenFile);

        Assert.IsFalse(owner.CanExecute(noCapability, SelectedChartExternalActionKind.OpenExplorer));
        Assert.IsFalse(owner.CanExecute(noCapability, SelectedChartExternalActionKind.OpenFile));
        Assert.IsFalse(owner.CanExecute(missingFile, SelectedChartExternalActionKind.OpenExplorer));
        Assert.IsFalse(owner.CanExecute(missingFile, SelectedChartExternalActionKind.OpenFile));
    }

    /// <summary>関連文書はtxt・HTML候補を順に集め、種別の欠落や返却順の逆転を検出します。</summary>
    [TestMethod]
    public async Task QueryRelatedDocuments_ReturnsTextBeforeHtmlCandidates()
    {
        var requests = new List<string>();
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            directoryNameResolver: _ => @"C:\Songs",
            relatedDocumentFileEnumerator: (_, pattern) =>
            {
                requests.Add(pattern);
                return pattern == "*.txt"
                    ? [@"C:\Songs\readme.txt"]
                    : [@"C:\Songs\manual.html"];
            });

        RelatedDocumentQueryReceipt receipt = await owner.QueryRelatedDocumentsAsync(
            CreateTarget(@"C:\Songs\alpha.bms", ChartOperationCapabilities.None),
            CancellationToken.None);

        Assert.AreEqual(RelatedDocumentQueryStatus.Available, receipt.Status);
        CollectionAssert.AreEqual(
            new[] { @"C:\Songs\readme.txt", @"C:\Songs\manual.html" },
            receipt.Paths.ToArray());
        CollectionAssert.AreEqual(new[] { "*.txt", "*.htm?" }, requests);
    }

    /// <summary>譜面が存在しない場合はUnavailableを返して列挙せず、不要な探索を始める誤りを検出します。</summary>
    [TestMethod]
    public async Task QueryRelatedDocuments_MissingChartPathDoesNotEnumerate()
    {
        int enumerationCalls = 0;
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: _ => false,
            relatedDocumentFileEnumerator: (_, _) =>
            {
                enumerationCalls++;
                return [];
            });

        RelatedDocumentQueryReceipt receipt = await owner.QueryRelatedDocumentsAsync(
            CreateTarget(@"C:\Songs\missing.bms", ChartOperationCapabilities.None),
            CancellationToken.None);

        Assert.AreEqual(RelatedDocumentQueryStatus.Unavailable, receipt.Status);
        Assert.AreEqual(0, enumerationCalls);
    }

    /// <summary>候補なしと列挙例外をEmpty・Failedへ分け、探索失敗を空結果として隠す誤りを検出します。</summary>
    [TestMethod]
    public async Task QueryRelatedDocuments_DistinguishesEmptyAndEnumerationFailure()
    {
        SelectedChartExternalActionWorkflowOwner emptyOwner = CreateOwner(
            relatedDocumentFileEnumerator: (_, _) => []);
        SelectedChartExternalActionWorkflowOwner failedOwner = CreateOwner(
            relatedDocumentFileEnumerator: (_, _) => throw new IOException("enumeration failed"));
        ChartOperationTarget target = CreateTarget(@"C:\Songs\alpha.bms", ChartOperationCapabilities.None);

        RelatedDocumentQueryReceipt empty = await emptyOwner.QueryRelatedDocumentsAsync(target, CancellationToken.None);
        RelatedDocumentQueryReceipt failed = await failedOwner.QueryRelatedDocumentsAsync(target, CancellationToken.None);

        Assert.AreEqual(RelatedDocumentQueryStatus.Empty, empty.Status);
        Assert.AreEqual(RelatedDocumentQueryStatus.Failed, failed.Status);
    }

    /// <summary>受渡し後の入力一覧変更を結果へ反映せず、可変一覧の共有による候補の変化を検出します。</summary>
    [TestMethod]
    public void RelatedDocumentQueryReceipt_CopiesAvailablePaths()
    {
        var mutablePaths = new List<string> { @"C:\Songs\readme.txt" };

        var receipt = RelatedDocumentQueryReceipt.Available(mutablePaths);
        mutablePaths[0] = @"C:\Songs\changed.txt";

        CollectionAssert.AreEqual(
            new[] { @"C:\Songs\readme.txt" },
            receipt.Paths.ToArray());
    }

    /// <summary>列挙中の取消は解放後にCanceledで終わり、取消を成功した空結果へ写す誤りを検出します。</summary>
    [TestMethod]
    public async Task QueryRelatedDocuments_CancellationDoesNotReturnSuccessfulReceipt()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            relatedDocumentFileEnumerator: (_, _) =>
            {
                entered.TrySetResult(true);
                release.Task.GetAwaiter().GetResult();
                return [];
            });
        ChartOperationTarget target = CreateTarget(@"C:\Songs\alpha.bms", ChartOperationCapabilities.None);

        using var cancellation = new CancellationTokenSource();
        Task<RelatedDocumentQueryReceipt> query = owner.QueryRelatedDocumentsAsync(target, cancellation.Token);
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(entered.Task, query, "related-documents.enumeration");
            cancellation.Cancel();
            release.TrySetResult(true);
            RelatedDocumentQueryReceipt receipt = await query;
            Assert.AreEqual(RelatedDocumentQueryStatus.Canceled, receipt.Status);
        }
        finally
        {
            release.TrySetResult(true);
            await query;
        }
    }

    /// <summary>文書を開く時点で存在を再確認し、未存在の起動や関連付けの失敗を隠す誤りを検出します。</summary>
    [TestMethod]
    public void OpenRelatedDocument_RechecksPathAndPropagatesLauncherFailure()
    {
        int launcherCalls = 0;
        SelectedChartExternalActionWorkflowOwner owner = CreateOwner(
            fileExists: path => path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase),
            associatedFileLauncher: path => launcherCalls++);

        owner.OpenRelatedDocument(@"C:\Songs\readme.txt");
        owner.OpenRelatedDocument(@"C:\Songs\missing.html");

        Assert.AreEqual(1, launcherCalls);

        var failedPaths = new List<string>();
        var failure = new InvalidOperationException("document launcher failed");
        SelectedChartExternalActionWorkflowOwner failingOwner = CreateOwner(
            associatedFileLauncher: path =>
            {
                failedPaths.Add(path);
                throw failure;
            });
        InvalidOperationException observed = Assert.ThrowsExactly<InvalidOperationException>(() =>
            failingOwner.OpenRelatedDocument(@"C:\Songs\readme.txt"));
        Assert.AreSame(failure, observed);
        CollectionAssert.AreEqual(new[] { @"C:\Songs\readme.txt" }, failedPaths);
    }

    private static SelectedChartExternalActionWorkflowOwner CreateOwner(
        Func<string, bool>? fileExists = null,
        Func<string, ExplorerOpenResult>? explorerOpen = null,
        Action<string>? associatedFileLauncher = null,
        Action<string>? urlLauncher = null,
        Func<string, string>? directoryNameResolver = null,
        Func<string, string, IEnumerable<string>>? relatedDocumentFileEnumerator = null,
        Func<BeMusicSeeker.Properties.Settings>? settingsProvider = null,
        IExternalProgramLaunchGateway? externalProgramLaunchGateway = null)
    {
        var gateway = new TestExternalShellGateway(
            explorerOpen ?? (_ => new ExplorerOpenResult()),
            associatedFileLauncher ?? (_ => { }),
            urlLauncher ?? (_ => { }));
        return new SelectedChartExternalActionWorkflowOwner(
            fileExists ?? (_ => true),
            gateway,
            directoryNameResolver,
            relatedDocumentFileEnumerator,
            settingsProvider,
            externalProgramLaunchGateway);
    }

    private sealed class TestExternalShellGateway : IExternalShellGateway
    {
        private readonly Func<string, ExplorerOpenResult> explorerOpen;
        private readonly Action<string> associatedFileLauncher;
        private readonly Action<string> urlLauncher;

        internal TestExternalShellGateway(
            Func<string, ExplorerOpenResult> explorerOpen,
            Action<string> associatedFileLauncher,
            Action<string> urlLauncher)
        {
            this.explorerOpen = explorerOpen;
            this.associatedFileLauncher = associatedFileLauncher;
            this.urlLauncher = urlLauncher;
        }

        public void Open(ExternalShellRequest request)
        {
            if (request.Kind == ExternalShellRequestKind.Url)
            {
                urlLauncher(request.Target);
            }
            else
            {
                associatedFileLauncher(request.Target);
            }
        }

        public ExplorerOpenResult OpenFileAndSelect(string filePath) => explorerOpen(filePath);

        public ExplorerOpenResult OpenDirectory(string directoryPath) => new();

        public bool TryOpenDirectoryWithExplorerProcess(string directoryPath, out string failureReason)
        {
            failureReason = string.Empty;
            return true;
        }
    }

    private sealed class TestExternalProgramLaunchGateway : IExternalProgramLaunchGateway
    {
        internal ExternalProgramLaunchRequest? Request { get; private set; }

        internal int RequestCount { get; private set; }

        internal ExternalProgramLaunchResult Result { get; set; } = ExternalProgramLaunchResult.Success;

        public ExternalProgramLaunchResult Launch(ExternalProgramLaunchRequest request)
        {
            Request = request;
            RequestCount++;
            return Result;
        }
    }

    private static ChartFile CreateChart(string? path, ChartFileKind kind, string? md5 = "dddddddddddddddddddddddddddddddd")
    {
        return new ChartFile(kind, path, md5, new string('a', 64), "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, null);
    }

    private static ChartOperationTarget CreateTarget(
        string path,
        ChartOperationCapabilities capabilities,
        string? md5 = null,
        string? sha256 = null,
        BeMusicSeeker.Models.ChartDetails? chartInfo = null)
    {
        var chart = new ChartFile(ChartFileKind.Bms, path, md5, sha256, "Title", "Title", "Artist", "Genre", "Folder", string.Empty, string.Empty, null, null, chartInfo);
        return new ChartOperationTarget(
            chart,
            null,
            ChartOperationSourceScope.Library,
            isOwned: true,
            isPending: false,
            isPlaylistMissing: false,
            capabilities);
    }


    private sealed class TestablePlaylistEntry : BMSTableEntry
    {
        internal TestablePlaylistEntry(string md5Value)
        {
            md5 = md5Value;
            title = "Title";
            artist = "Artist";
        }
    }

}
