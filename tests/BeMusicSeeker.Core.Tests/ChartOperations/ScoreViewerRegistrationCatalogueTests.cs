using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;

namespace BeMusicSeeker.Tests;

public sealed partial class ScoreViewerRegistrationWorkflowOwnerTests
{
    private const string NotFound = """{"status":"Not found","private":null}""";
    private const string Private = """{"status":"OK","private":true}""";
    private const string Registered = """{"status":"OK","private":false}""";
    private const string Uploaded = """{"status":"OK","md5":"returned-md5"}""";

    /// <summary>実HTTP窓口が小文字のMD5で照会し、公開・非公開・未登録・未知を区別することを確認します。</summary>
    [TestMethod]
    [DataRow("""{"status":"OK"}""", "Registered")]
    [DataRow(Registered, "Registered")]
    [DataRow("""{"status":"OK","private":"true"}""", "Registered")]
    [DataRow("""{"status":"OK","private":null}""", "Registered")]
    [DataRow(Private, "Private")]
    [DataRow(NotFound, "NotFound")]
    [DataRow("""{"status":"Unexpected"}""", "Unknown")]
    [DataRow("""{"status":null}""", "Unknown")]
    public void QueryStatus_ClassifiesSuccessfulResponses(string json, string expected)
    {
        using var http = new RegistrationHttpHandler(request => Respond(json));
        AppScoreViewerRegistrationGateway gateway = http.Gateway;

        Assert.AreEqual(expected, gateway.QueryStatus(Md5A.ToUpperInvariant()).ToString());
        CollectionAssert.AreEqual(new[] { "?md5=" + Md5A }, http.StatusQueries.ToArray());
    }

    /// <summary>非成功HTTP・不正JSON・不正な型を未登録として扱う誤りを検出します。</summary>
    [TestMethod]
    [DataRow(404, NotFound, typeof(AppHttpRequestException))]
    [DataRow(400, Private, typeof(AppHttpRequestException))]
    [DataRow(200, """{"status":4}""", typeof(FormatException))]
    [DataRow(200, "{]", typeof(Newtonsoft.Json.JsonReaderException))]
    public void QueryStatus_RejectsHttpAndInvalidResponses(int code, string json, Type expected)
    {
        using var http = new RegistrationHttpHandler(request => Respond(json, (HttpStatusCode)code));
        AppScoreViewerRegistrationGateway gateway = http.Gateway;

        Exception? failure = null;
        try { gateway.QueryStatus(Md5A); }
        catch (Exception ex) { failure = ex; }
        Assert.IsNotNull(failure);
        Assert.AreEqual(expected, failure.GetType());
    }

    /// <summary>
    /// 実HTTPのPOST応答でサイズ超過・BMS非認識を確定し、正しい理由だけを次回起動に引き継ぎます。
    /// 単一の「開く」で非対応と処理失敗の警告を判別し、ビューアを開く誤りや0件の理由を表示する誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(413, "<html>Cloudflare error</html>", null, "FileTooLarge")]
    [DataRow(413, "", null, "FileTooLarge")]
    [DataRow(413, """{"status":"File too large"}""", null, "FileTooLarge")]
    [DataRow(413, """{"status":"Chart already in database"}""", null, "FileTooLarge")]
    [DataRow(413, """{"status":"File too large"}""", "120", null)]
    [DataRow(413, "<html>Cloudflare error</html>", "invalid date", null)]
    [DataRow(400, "\uFEFF" + """{"status":"Uploaded file is not a BMS"}""", null, "InvalidBms")]
    [DataRow(400, """{"status":"Uploaded file is not a BMS "}""", null, null)]
    [DataRow(400, """{"status":"File too large"}""", null, null)]
    [DataRow(400, "{]", null, null)]
    [DataRow(500, """{"status":"Uploaded file is not a BMS"}""", null, null)]
    [DataRow(200, """{"status":"Uploaded file is not a BMS"}""", null, null)]
    public async Task Upload_RecordsOnlyConfirmedUnsupportedResponses(int code, string body, string? retryAfter, string? reason)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Candidate");
        using var http = new RegistrationHttpHandler(request =>
        {
            if (request.Method != HttpMethod.Post)
            {
                return Respond(request.RequestUri?.AbsolutePath.EndsWith("/query", StringComparison.Ordinal) == true ? "[]" : NotFound);
            }

            var response = new HttpResponseMessage((HttpStatusCode)code)
            {
                Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json"),
            };
            if (retryAfter != null)
            {
                Assert.IsTrue(response.Headers.TryAddWithoutValidation("Retry-After", retryAfter));
            }
            return response;
        });
        var dialogs = new RecordingUiDialogService();
        var shell = new RecordingExternalShellGateway();
        var interaction = new WpfScoreViewerRegistrationInteraction((_, _) => { }, shell, dialogs);
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction, showSingleTargetConfirmation: false);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "rejection");

        Assert.IsNotNull(result);
        Assert.AreEqual(reason ?? "UploadFailed", result.Items.Single().Status.ToString());
        Assert.AreEqual(reason == null ? 1 : 0, result.FailureCount);
        Assert.AreEqual(0, shell.Requests.Count);
        string expectedWarning = reason switch
        {
            "FileTooLarge" => string.Join(Environment.NewLine,
                string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationUnsupportedFormat, 1),
                string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationFileTooLargeFormat, 1)),
            "InvalidBms" => string.Join(Environment.NewLine,
                string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationUnsupportedFormat, 1),
                string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationInvalidBmsFormat, 1)),
            _ => ProcessingFailureMessage(1),
        };
        AssertResultWarning(dialogs.MessageRequests.Single(), expectedWarning);
        CollectionAssert.AreEqual(new[] { "?md5=" + candidate.Md5 }, http.StatusQueries.ToArray());
        Assert.AreEqual(1, http.PostCount);
        Assert.AreEqual(0, http.PublicCount);
        Assert.AreEqual(reason != null, owner.Catalogue.Snapshot.Contains(candidate.Md5));
        if (reason != null)
        {
            Assert.AreEqual(candidate.Md5 + "\t" + reason + "\n", File.ReadAllText(GetExclusionsPath(workspace)));
        }
        else
        {
            Assert.IsFalse(File.Exists(GetExclusionsPath(workspace)));
        }

        ScoreViewerRegistrationWorkflowOwner nextSession = CreateOwner(workspace, http.Gateway, new RecordingInteraction());
        ScoreViewerRegistrationCatalogueSnapshot reloaded = await nextSession.PrepareCatalogueAsync();
        Assert.AreEqual(reason != null, reloaded.Contains(candidate.Md5));
    }

    /// <summary>過去の非対応記録を右クリックの照会・送信の結果に流用せず、今回の失敗だけを警告します。</summary>
    [TestMethod]
    public async Task Open_PreviouslyExcludedChartIsRetriedAndCurrentFailureIsReported()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Previously excluded");
        string exclusionsPath = GetExclusionsPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(exclusionsPath)!);
        string existingRow = candidate.Md5 + "\tFileTooLarge\n";
        File.WriteAllText(exclusionsPath, existingRow);
        using var http = new RegistrationHttpHandler(request => request.Method == HttpMethod.Post
            ? Respond("""{"status":"Uploaded file is not a BMS"}""", HttpStatusCode.ServiceUnavailable)
            : Respond(NotFound));
        var dialogs = new RecordingUiDialogService();
        var shell = new RecordingExternalShellGateway();
        var interaction = new WpfScoreViewerRegistrationInteraction((_, _) => { }, shell, dialogs);
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction, showSingleTargetConfirmation: false);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "previous exclusion");

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.UploadFailed, result.Items.Single().Status);
        CollectionAssert.AreEqual(new[] { "?md5=" + candidate.Md5 }, http.StatusQueries.ToArray());
        Assert.AreEqual(1, http.PostCount);
        Assert.AreEqual(0, shell.Requests.Count);
        AssertResultWarning(dialogs.MessageRequests.Single(), ProcessingFailureMessage(1));
        Assert.AreEqual(existingRow, File.ReadAllText(exclusionsPath));
    }

    /// <summary>照会GETが413でも再試行可能な照会失敗とし、登録や永続除外を行わないことを確認します。</summary>
    [TestMethod]
    public async Task StatusQuery_413DoesNotUploadOrPersistAnExclusion()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Query 413");
        using var http = new RegistrationHttpHandler(_ => Respond("""{"status":"File too large"}""", HttpStatusCode.RequestEntityTooLarge));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "query 413");

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.StatusCheckFailed, result.Items.Single().Status);
        Assert.AreEqual(1, result.FailureCount);
        Assert.IsNull(interaction.OpenedUrl);
        CollectionAssert.AreEqual(new[] { "?md5=" + candidate.Md5 }, http.StatusQueries.ToArray());
        Assert.AreEqual(0, http.PostCount);
        Assert.IsFalse(owner.Catalogue.Snapshot.Contains(candidate.Md5));
        Assert.IsFalse(File.Exists(GetExclusionsPath(workspace)));
    }

    /// <summary>POSTの413ヘッダーが受信済みでも、本文の転送失敗は通信失敗として扱い永続除外にしないことを確認します。</summary>
    [TestMethod]
    public async Task Upload_Incomplete413ResponseBodyDoesNotPersistAnExclusion()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Incomplete response");
        using var http = new RegistrationHttpHandler(request => request.Method == HttpMethod.Post
            ? new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge) { Content = new IncompleteResponseContent() }
            : Respond(NotFound));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "incomplete response");

        Assert.IsNotNull(result);
        ScoreViewerRegistrationItem item = result.Items.Single();
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.UploadFailed, item.Status);
        Assert.IsInstanceOfType<IOException>(item.Exception.InnerException);
        Assert.AreEqual(1, http.PostCount);
        Assert.IsFalse(owner.Catalogue.Snapshot.Contains(candidate.Md5));
        Assert.IsFalse(File.Exists(GetExclusionsPath(workspace)));
    }

    /// <summary>重複を知らせる正確な拒否応答では一度だけ再照会し、確認済み状態だけを既登録として開くことを確認します。</summary>
    [TestMethod]
    [DataRow(400, "Chart already in database", 200, Private, true, true)]
    [DataRow(400, "Chart already in database", 200, Registered, true, false)]
    [DataRow(400, "Chart already in database", 200, NotFound, false, false)]
    [DataRow(400, "Chart already in database", 200, """{"status":null}""", false, false)]
    [DataRow(400, "Chart already in database", 503, Private, false, false)]
    [DataRow(400, "Chart already in database ", 200, Private, false, false)]
    public async Task Upload_DuplicateResponseOnlyRechecksExactRejection(
        int uploadCode, string uploadStatus, int recheckCode, string recheckResponse, bool registered, bool privateChart)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Duplicate");
        int queries = 0;
        using var http = new RegistrationHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return Respond($$"""{"status":"{{uploadStatus}}"}""", (HttpStatusCode)uploadCode);
            }
            return Interlocked.Increment(ref queries) == 1
                ? Respond(NotFound)
                : Respond(recheckResponse, (HttpStatusCode)recheckCode);
        });
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "duplicate");
        Assert.IsNotNull(result);
        Assert.AreEqual(registered ? ScoreViewerRegistrationItemStatus.AlreadyRegistered : ScoreViewerRegistrationItemStatus.UploadFailed,
            result.Items.Single().Status);
        Assert.AreEqual(uploadCode == 400 && uploadStatus == "Chart already in database" ? 2 : 1, queries);
        Assert.AreEqual(1, http.PostCount);
        Assert.AreEqual(0, result.UploadedCount);
        Assert.AreEqual(registered, owner.Catalogue.Snapshot.Contains(candidate.Md5));
        Assert.AreEqual(registered, interaction.OpenedUrl?.EndsWith("?md5=" + candidate.Md5, StringComparison.Ordinal) == true);
        Assert.AreEqual(privateChart, File.Exists(GetExclusionsPath(workspace)));
        if (privateChart)
        {
            Assert.AreEqual(candidate.Md5 + "\tPrivate\n", File.ReadAllText(GetExclusionsPath(workspace)));
        }
    }

    /// <summary>重複行の後の照会で非公開を確認した場合、先の候補も確認対象と送信から外し、そのMD5を永続化します。</summary>
    [TestMethod]
    public async Task RightClick_LaterDuplicatePrivatePreventsEarlierUpload()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second", contents: File.ReadAllBytes(first.Path));
        int queries = 0;
        using var http = new RegistrationHttpHandler(request => Respond(
            request.Method == HttpMethod.Post ? Uploaded : Interlocked.Increment(ref queries) == 1 ? NotFound : Private));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([first, second]), "private-duplicate");

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result.Items.Count);
        Assert.IsTrue(result.Items.All(item => item.Status == ScoreViewerRegistrationItemStatus.AlreadyRegistered));
        CollectionAssert.AreEqual(new[] { "?md5=" + first.Md5, "?md5=" + first.Md5 }, http.StatusQueries.ToArray());
        Assert.AreEqual(0, interaction.ConfirmationCount);
        Assert.AreEqual(0, http.PostCount);
        Assert.AreEqual(first.Md5 + "\tPrivate\n", File.ReadAllText(GetExclusionsPath(workspace)));
    }

    /// <summary>非公開の事実を確認ダイアログより前に購読先へ通知し、確認の辞退や表示例外でもTSVへ保存します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RightClick_DeclinedOrFailedConfirmationStillPersistsPrivate(bool confirmationFails)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate privateChart = CreateOwned(workspace, "Private");
        ScoreViewerCandidate newChart = CreateOwned(workspace, "New");
        using var http = new RegistrationHttpHandler(request => Respond(request.RequestUri?.Query == "?md5=" + privateChart.Md5 ? Private : NotFound));
        var interaction = new RecordingInteraction
        {
            ConfirmationResult = false,
            ConfirmationException = confirmationFails ? new InvalidOperationException("confirmation failure") : null,
        };
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        var changed = new List<string>();
        owner.Catalogue.Changed += changed.Add;
        interaction.OnConfirm = plan =>
        {
            Assert.AreEqual(newChart.Md5, plan.UploadCandidates.Single().Hash);
            CollectionAssert.AreEqual(new[] { privateChart.Md5 }, changed);
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(privateChart.Md5));
        };

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([privateChart, newChart]), "confirmation");

        Assert.AreEqual(0, http.PostCount);
        Assert.AreEqual(1, interaction.ConfirmationCount);
        Assert.AreEqual(confirmationFails, result is null);
        if (confirmationFails)
        {
            Assert.AreSame(interaction.ConfirmationException, interaction.PresentedFailure);
        }
        else
        {
            Assert.IsTrue(result?.HasUploadDeclined);
        }
        Assert.AreEqual(privateChart.Md5 + "\tPrivate\n", File.ReadAllText(GetExclusionsPath(workspace)));
    }

    /// <summary>文字列のprivateは非公開と断定せず、既登録としてPOSTなしで開いてTSVに記録しません。</summary>
    [TestMethod]
    public async Task RightClick_NonBooleanPrivateOpensRegisteredChartWithoutPersisting()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Registered");
        using var http = new RegistrationHttpHandler(request => Respond("""{"status":"OK","private":"true"}"""));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "non-boolean-visibility");

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.AlreadyRegistered, result.Items.Single().Status);
        Assert.AreEqual(0, interaction.ConfirmationCount);
        Assert.AreEqual(0, http.PostCount);
        StringAssert.EndsWith(interaction.OpenedUrl, "?md5=" + candidate.Md5);
        Assert.IsTrue(owner.Catalogue.Snapshot.Contains(candidate.Md5));
        Assert.IsFalse(File.Exists(GetExclusionsPath(workspace)));
    }

    /// <summary>再起動後に読み込んだ非公開記録は未知応答で覆さず、最新の明示未登録と既登録は従来の入口で扱えます。</summary>
    [TestMethod]
    [DataRow(NotFound, "Uploaded", 1, true)]
    [DataRow(Registered, "AlreadyRegistered", 0, true)]
    [DataRow("""{"status":"Unexpected"}""", "StatusCheckFailed", 0, false)]
    [DataRow("""{"status":null}""", "StatusCheckFailed", 0, false)]
    public async Task RightClick_PersistedPrivateRequiresExplicitStatus(string statusJson, string expectedStatus, int posts, bool opens)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "KnownPrivate");
        using (var firstHttp = new RegistrationHttpHandler(request => Respond(Private)))
        {
            ScoreViewerRegistrationWorkflowOwner firstSession = CreateOwner(workspace, firstHttp.Gateway, new RecordingInteraction());
            Assert.IsNotNull(await firstSession.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "store-private"));
            Assert.AreEqual(0, firstHttp.PostCount);
        }

        using var http = new RegistrationHttpHandler(request => Respond(request.Method == HttpMethod.Post ? Uploaded : statusJson));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        Assert.IsFalse(owner.Catalogue.Snapshot.Contains(candidate.Md5));
        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([candidate]), "known-private");

        Assert.IsNotNull(result);
        Assert.AreEqual(expectedStatus, result.Items.Single().Status.ToString());
        Assert.AreEqual(posts, http.PostCount);
        Assert.AreEqual(opens, interaction.OpenedUrl != null);
        Assert.AreEqual(candidate.Md5 + "\tPrivate\n", File.ReadAllText(GetExclusionsPath(workspace)));
    }

    /// <summary>登録中にTSV読込みが復旧した場合は、新たに判明した非公開記録を確認件数とPOSTに反映し、明示未登録は送信できます。</summary>
    [TestMethod]
    [DataRow(false, false, DisplayName = "照会中に復旧・未知")]
    [DataRow(false, true, DisplayName = "照会中に復旧・明示未登録")]
    [DataRow(true, false, DisplayName = "確認中に復旧・未知")]
    [DataRow(true, true, DisplayName = "確認中に復旧・明示未登録")]
    public async Task RightClick_RecoveredPrivateExclusionRequiresExplicitStatus(bool recoverDuringConfirmation, bool explicitlyNotFound)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate privateChart = CreateOwned(workspace, "PreviouslyPrivate");
        ScoreViewerCandidate registered = CreateOwned(workspace, "AlreadyRegistered");
        string path = GetExclusionsPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string privateRow = privateChart.Md5 + "\tPrivate\n";
        File.WriteAllText(path, privateRow);
        using FileStream heldFile = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RegistrationHttpHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post) { return Respond(Uploaded); }
            if (request.RequestUri?.AbsolutePath.EndsWith("/query", StringComparison.Ordinal) == true)
            {
                return Respond("[]");
            }
            if (request.RequestUri?.Query == "?md5=" + privateChart.Md5)
            {
                return Respond(explicitlyNotFound ? NotFound : """{"status":null}""");
            }
            if (!recoverDuringConfirmation)
            {
                reached.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return Respond(Registered);
        });
        var interaction = new RecordingInteraction();
        if (recoverDuringConfirmation)
        {
            interaction.OnConfirm = _ =>
            {
                reached.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            };
        }
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        var decision = ScoreViewerMenuDecision.Resolve([privateChart, registered]);
        Task<ScoreViewerRegistrationResult?> operation = Task.Run(() => owner.RunAsync(decision, "recover-private-in-flight"));
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(reached.Task, operation, "Bの照会または登録確認");
            Assert.IsFalse(owner.Catalogue.Snapshot.Contains(privateChart.Md5), "初回読込は共有違反で失敗する。");
            heldFile.Dispose();

            Task<ScoreViewerRegistrationCatalogueSnapshot> preparation = owner.PrepareCatalogueAsync();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(preparation, "登録中のTSV再読込み", operation);
            Assert.IsTrue((await preparation).Contains(privateChart.Md5), "送信の判定前に既存の非公開記録を復旧する。");
            release.TrySetResult();
            ScoreViewerRegistrationResult? result = await operation;

            Assert.IsNotNull(result);
            Assert.AreEqual(explicitlyNotFound ? ScoreViewerRegistrationItemStatus.Uploaded : ScoreViewerRegistrationItemStatus.StatusCheckFailed,
                result.Items[0].Status);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.AlreadyRegistered, result.Items[1].Status);
            int expectedConfirmationCount = recoverDuringConfirmation || explicitlyNotFound ? 1 : 0;
            Assert.AreEqual(expectedConfirmationCount, interaction.ConfirmationCount);
            Assert.AreEqual(expectedConfirmationCount, interaction.ConfirmedPlan?.UploadCandidateCount ?? 0);
            Assert.AreEqual(explicitlyNotFound ? 1 : 0, http.PostCount);
            Assert.AreEqual(1, interaction.StorageWarningCount);
            CollectionAssert.AreEqual(new[] { "?md5=" + privateChart.Md5, "?md5=" + registered.Md5 }, http.StatusQueries.ToArray());
            Assert.AreEqual(privateRow, File.ReadAllText(path));
        }
        finally
        {
            release.TrySetResult();
            owner.CloseAdmission();
            await owner.WaitForIdleAsync();
            await operation;
        }
    }

    /// <summary>公開取得中の明示要求が合流し、先に確認した登録と除外を失わず、成功したGETを再利用します。</summary>
    [TestMethod]
    public async Task PrepareCatalogue_JoinsInFlightAndKeepsLocalChanges()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate privateChart = CreateOwned(workspace, "Private");
        ScoreViewerCandidate uploadedChart = CreateOwned(workspace, "Uploaded");
        var publicStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublic = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RegistrationHttpHandler(async (request, token) =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/query", StringComparison.Ordinal) == true)
            {
                publicStarted.TrySetResult();
                await releasePublic.Task.WaitAsync(token);
                return Respond($$"""[{"md5":"{{Md5B.ToUpperInvariant()}}","title":"ignored","date":123}]""");
            }
            return Respond(request.Method == HttpMethod.Post ? Uploaded
                : request.RequestUri?.Query == "?md5=" + privateChart.Md5 ? Private : NotFound);
        });
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, new RecordingInteraction());
        ScoreViewerRegistrationCatalogueSnapshot initialSnapshot = owner.Catalogue.Snapshot;
        var changed = new ConcurrentQueue<string>();
        owner.Catalogue.Changed += changed.Enqueue;
        Task<ScoreViewerRegistrationCatalogueSnapshot> prepare = owner.PrepareCatalogueAsync();
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(publicStarted.Task, prepare, "公開一覧のGET受付");
            Task<ScoreViewerRegistrationCatalogueSnapshot> joined = owner.PrepareCatalogueAsync();
            Assert.AreSame(prepare, joined);

            Task<ScoreViewerRegistrationResult?> registration = owner.RunAsync(ScoreViewerMenuDecision.Resolve([privateChart, uploadedChart]), "before-public");
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(registration, "公開一覧取得中の個別登録", prepare);
            ScoreViewerRegistrationResult? result = await registration;
            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.UploadedCount);
            Assert.AreEqual("returned-md5", result.Items.Single(item => item.IsUploaded).Hash);
            CollectionAssert.AreEqual(new[] { privateChart.Md5, uploadedChart.Md5 }, changed.ToArray());
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(privateChart.Md5));
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(uploadedChart.Md5));
            Assert.IsFalse(initialSnapshot.Contains(privateChart.Md5));
            Assert.IsFalse(initialSnapshot.Contains(uploadedChart.Md5));

            releasePublic.TrySetResult();
            ScoreViewerRegistrationCatalogueSnapshot prepared = await prepare;
            Assert.IsTrue(prepared.Contains(privateChart.Md5));
            Assert.IsTrue(prepared.Contains(uploadedChart.Md5));
            Assert.IsTrue(prepared.Contains(Md5B));
            CollectionAssert.AreEqual(new[] { "?md5=" + privateChart.Md5, "?md5=" + uploadedChart.Md5 }, http.StatusQueries.ToArray());
            CollectionAssert.AreEqual(new[] { string.Empty }, http.PublicQueries.ToArray());
            Assert.AreSame(prepared, await owner.PrepareCatalogueAsync());
            Assert.AreEqual(1, http.PublicCount);
        }
        finally
        {
            releasePublic.TrySetResult();
            owner.CloseAdmission();
            await owner.WaitForIdleAsync();
        }

        using var restartHttp = new RegistrationHttpHandler(request => Respond("[]"));
        ScoreViewerRegistrationWorkflowOwner restarted = CreateOwner(workspace, restartHttp.Gateway, new RecordingInteraction());
        ScoreViewerRegistrationCatalogueSnapshot restartSnapshot = await restarted.PrepareCatalogueAsync();
        Assert.IsTrue(restartSnapshot.Contains(privateChart.Md5));
        Assert.IsFalse(restartSnapshot.Contains(uploadedChart.Md5));
        Assert.IsFalse(restartSnapshot.Contains(Md5B));
    }

    /// <summary>公開一覧のHTTP・JSON失敗と有効な空一覧を区別し、失敗後の明示要求のみが次のGETを開始します。</summary>
    [TestMethod]
    public async Task PrepareCatalogue_RetriesFailedExplicitRequestsAndCachesEmptySuccess()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int requestCount = 0;
        using var http = new RegistrationHttpHandler(request => Interlocked.Increment(ref requestCount) switch
        {
            1 => Respond("[]", HttpStatusCode.ServiceUnavailable),
            2 => Respond("""[{"title":"invalid","md5":"not-an-md5"}]"""),
            _ => Respond("[]"),
        });
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, new RecordingInteraction());

        await Assert.ThrowsExactlyAsync<AppHttpRequestException>(() => owner.PrepareCatalogueAsync());
        Assert.AreEqual(1, requestCount);
        await Assert.ThrowsExactlyAsync<FormatException>(() => owner.PrepareCatalogueAsync());
        Assert.AreEqual(2, requestCount);
        Assert.AreEqual(0, (await owner.PrepareCatalogueAsync()).PublicHashes.Count);
        Assert.AreEqual(0, (await owner.PrepareCatalogueAsync()).PublicHashes.Count);
        Assert.AreEqual(3, http.PublicCount);
    }



    /// <summary>既存TSVが読めないと準備に失敗します。右クリックは通信を続けて一回だけ警告し、復旧後に両方の事実を保存します。</summary>
    [TestMethod]
    [DataRow(false, DisplayName = "不正なUTF-8")]
    [DataRow(true, DisplayName = "既存TSVの共有違反")]
    public async Task Exclusions_ReadFailurePreservesBytesAndRecoversOnLaterExplicitRequest(bool lockFile)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate privateChart = CreateOwned(workspace, "Private");
        ScoreViewerCandidate rejectedChart = CreateOwned(workspace, "Rejected");
        string path = GetExclusionsPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] existingRow = Encoding.UTF8.GetBytes(Md5A + "\tInvalidBms\n");
        byte[] blockedBytes = lockFile ? existingRow : [.. existingRow, 0xff];
        File.WriteAllBytes(path, blockedBytes);
        using var http = new RegistrationHttpHandler(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return Respond("""{"status":"File too large"}""", HttpStatusCode.RequestEntityTooLarge);
            }
            return Respond(request.RequestUri?.AbsolutePath.EndsWith("/query", StringComparison.Ordinal) == true
                ? "[]"
                : request.RequestUri?.Query == "?md5=" + privateChart.Md5 ? Private : NotFound);
        });
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        var changes = new ConcurrentQueue<string>();
        owner.Catalogue.Changed += changes.Enqueue;
        using (FileStream? heldFile = lockFile ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            await Assert.ThrowsExactlyAsync<ScoreViewerExclusionStorageException>(() => owner.PrepareCatalogueAsync());
            Assert.AreEqual(0, http.PublicCount);
            Assert.AreEqual(0, interaction.StorageWarningCount, "準備の呼出元が読込み失敗を受け取る。");
            Assert.IsFalse(owner.Catalogue.Snapshot.Contains(Md5A), "TSVの途中までを採用しない。");

            ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([privateChart, rejectedChart]), "read-failure");
            Assert.IsNotNull(result);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.AlreadyRegistered, result.Items[0].Status);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.FileTooLarge, result.Items[1].Status);
            Assert.AreEqual(1, interaction.StorageWarningCount);
            Assert.AreEqual(1, http.PostCount);
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(privateChart.Md5));
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(rejectedChart.Md5));
        }
        CollectionAssert.AreEqual(blockedBytes, File.ReadAllBytes(path));

        if (!lockFile) { File.WriteAllBytes(path, existingRow); }
        ScoreViewerRegistrationCatalogueSnapshot prepared = await owner.PrepareCatalogueAsync();
        Assert.IsTrue(prepared.Contains(Md5A));
        Assert.IsTrue(prepared.Contains(privateChart.Md5));
        Assert.IsTrue(prepared.Contains(rejectedChart.Md5));
        CollectionAssert.AreEqual(new[] { privateChart.Md5, rejectedChart.Md5 }, changes.ToArray(), "TSV読込みは確定済み全行の増分通知を発行しない。");

        await owner.RunAsync(ScoreViewerMenuDecision.Resolve([privateChart]), "retry-exclusion-storage");
        Assert.AreEqual(1, interaction.StorageWarningCount);
        CollectionAssert.AreEquivalent(
            new[] { Md5A + "\tInvalidBms", privateChart.Md5 + "\tPrivate", rejectedChart.Md5 + "\tFileTooLarge" },
            File.ReadAllLines(path));
    }

    /// <summary>置換先を他者が保持して保存が失敗した場合、元のTSVを守って起動中の事実を保持し、次の操作で保存します。</summary>
    [TestMethod]
    public async Task Exclusions_SaveFailureWarnsOnceAndRetriesAtNextRegistration()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate chart = CreateOwned(workspace, "Rejected");
        string path = GetExclusionsPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] existingRow = Encoding.UTF8.GetBytes(Md5A + "\tPrivate\n");
        File.WriteAllBytes(path, existingRow);
        using var http = new RegistrationHttpHandler(request => request.Method == HttpMethod.Post
            ? Respond("""{"status":"Uploaded file is not a BMS"}""", HttpStatusCode.BadRequest)
            : Respond(NotFound));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([chart]), "save-failure");
            Assert.IsNotNull(result);
            Assert.AreEqual(ScoreViewerRegistrationItemStatus.InvalidBms, result.Items.Single().Status);
            Assert.AreEqual(0, result.FailureCount);
            Assert.AreEqual(1, interaction.StorageWarningCount);
            Assert.IsTrue(owner.Catalogue.Snapshot.Contains(chart.Md5));
            CollectionAssert.AreEqual(existingRow, File.ReadAllBytes(path));
        }

        interaction.ConfirmationResult = false;
        await owner.RunAsync(ScoreViewerMenuDecision.Resolve([chart]), "save-retry");
        Assert.AreEqual(1, interaction.StorageWarningCount);
        Assert.AreEqual(1, http.PostCount);
        CollectionAssert.AreEquivalent(
            new[] { Md5A + "\tPrivate", chart.Md5 + "\tInvalidBms" },
            File.ReadAllLines(path));
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    /// <summary>未所持の単一行では通信せず、既存TSVが読めない場合も警告せずにMD5を開きます。</summary>
    [TestMethod]
    public async Task RightClick_MissingFileDoesNotReadExclusionsOrUseHttp()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = GetExclusionsPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "invalid");
        using var http = new RegistrationHttpHandler(request => throw new AssertFailedException("HTTP request: " + request));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        var target = new ScoreViewerCandidate(ChartFileKind.Bms, Md5B, workspace.GetPath("missing.bms"), "Missing");

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([target]), "missing");

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.HashOnly, result.Items.Single().Status);
        Assert.AreEqual("https://bms-score-viewer.pages.dev/view?md5=" + Md5B, interaction.OpenedUrl);
        Assert.AreEqual(0, interaction.StorageWarningCount);
        Assert.AreEqual("invalid", File.ReadAllText(path));
        Assert.AreEqual(0, http.StatusQueries.Count + http.PostCount + http.PublicCount);
    }

    /// <summary>非公開の既知情報がない場合の未知応答は、既存の右クリック操作で確認を経て送信できます。</summary>
    [TestMethod]
    [DataRow("""{"status":"Unexpected"}""")]
    [DataRow("""{"status":null}""")]
    public async Task RightClick_UnknownStatusWithoutPrivateHistoryStillOffersUpload(string status)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate chart = CreateOwned(workspace, "Chart");
        using var http = new RegistrationHttpHandler(request => Respond(request.Method == HttpMethod.Post ? Uploaded : status));
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(ScoreViewerMenuDecision.Resolve([chart]), "unknown");

        Assert.AreEqual(1, interaction.ConfirmationCount);
        Assert.AreEqual(1, http.PostCount);
        Assert.AreEqual(1, result?.UploadedCount);
        StringAssert.EndsWith(interaction.OpenedUrl, "?md5=returned-md5");
    }

    /// <summary>中断・終了時は開始済み送信の成功または恒久拒否だけを確定し、重複応答でも新たな再照会を開始しません。</summary>
    [TestMethod]
    [DataRow(200, Uploaded, "Uploaded", false)]
    [DataRow(413, "<html>Cloudflare error</html>", "FileTooLarge", false)]
    [DataRow(413, "<html>Cloudflare error</html>", "FileTooLarge", true)]
    [DataRow(400, """{"status":"Chart already in database"}""", null, false)]
    public async Task Upload_StopSettlesInFlightResultsAndSkipsFurtherRequests(int code, string json, string? outcome, bool close)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RegistrationHttpHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) { return Respond(NotFound); }
            posted.TrySetResult();
            await releasePost.Task.WaitAsync(token);
            return Respond(json, (HttpStatusCode)code);
        });
        var interaction = new RecordingInteraction();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, interaction);
        Task<ScoreViewerRegistrationResult?> registration = owner.RunAsync(ScoreViewerMenuDecision.Resolve([first, second]), "stop");
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(posted.Task, registration, "最初の送信");
            if (close) { owner.CloseAdmission(); } else { owner.Cancel(); }
            Task idle = owner.WaitForIdleAsync();
            Assert.IsFalse(idle.IsCompleted);
            releasePost.TrySetResult();
            await idle;

            ScoreViewerRegistrationResult? result = await registration;
            Assert.IsNotNull(result);
            Assert.IsTrue(result.WasCancelled);
            Assert.AreEqual(outcome, result.Items.SingleOrDefault()?.Status.ToString());
            Assert.AreEqual(outcome != null, owner.Catalogue.Snapshot.Contains(first.Md5));
            Assert.IsFalse(owner.Catalogue.Snapshot.Contains(second.Md5));
            Assert.AreEqual(1, http.PostCount);
            CollectionAssert.AreEqual(new[] { "?md5=" + first.Md5, "?md5=" + second.Md5 }, http.StatusQueries.ToArray());
            if (close)
            {
                Assert.IsNull(interaction.PresentedResult);
                Assert.AreEqual(0, interaction.StorageWarningCount);
            }
            else
            {
                Assert.AreSame(result, interaction.PresentedResult);
            }
            if (outcome == "FileTooLarge")
            {
                Assert.AreEqual(first.Md5 + "\tFileTooLarge\n", File.ReadAllText(GetExclusionsPath(workspace)));
            }
            else
            {
                Assert.IsFalse(File.Exists(GetExclusionsPath(workspace)));
            }
        }
        finally
        {
            releasePost.TrySetResult();
            await registration;
            await owner.WaitForIdleAsync();
        }
    }

    /// <summary>終了受付で公開一覧の新規要求を閉じ、開始したHTTPが応答を放棄するまで待機します。</summary>
    [TestMethod]
    public async Task PrepareCatalogue_CloseWaitsForStartedRequestAndRejectsNewOnes()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new RegistrationHttpHandler(async (request, token) =>
        {
            started.TrySetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
            return Respond("[]");
        });
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, http.Gateway, new RecordingInteraction());
        Task<ScoreViewerRegistrationCatalogueSnapshot> preparation = owner.PrepareCatalogueAsync();
        try
        {
            await TestUiDispatcherHost.AwaitNotificationAsync(started.Task, preparation, "公開一覧のGET受付");
            owner.CloseAdmission();
            Task idle = owner.WaitForIdleAsync();
            Assert.IsFalse(idle.IsCompleted);
            await Assert.ThrowsAsync<OperationCanceledException>(() => owner.PrepareCatalogueAsync());
            Assert.AreEqual(1, http.PublicCount);
            release.TrySetResult();
            await idle;
            await Assert.ThrowsAsync<OperationCanceledException>(() => preparation);
        }
        finally
        {
            release.TrySetResult();
            await owner.WaitForIdleAsync();
        }
    }


    private static HttpResponseMessage Respond(string json, HttpStatusCode code = HttpStatusCode.OK)
        => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class IncompleteResponseContent : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("<html>"u8.ToArray());
            throw new IOException("Response body interrupted.");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class RegistrationHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;
        private readonly HttpClient client;
        private int posts;

        internal RegistrationHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this((request, _) => Task.FromResult(respond(request))) { }

        internal RegistrationHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            this.respond = respond;
            client = new HttpClient(this, disposeHandler: false);
            Gateway = new AppScoreViewerRegistrationGateway(new AppHttpClient(client, TimeProvider.System));
        }

        internal ConcurrentQueue<string> StatusQueries { get; } = new();

        internal ConcurrentQueue<string> PublicQueries { get; } = new();

        internal int PostCount => Volatile.Read(ref posts);

        internal int PublicCount => PublicQueries.Count;

        internal AppScoreViewerRegistrationGateway Gateway { get; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri?.AbsolutePath)
            {
                case "/bms/score/status":
                    Assert.AreEqual(HttpMethod.Get, request.Method);
                    StatusQueries.Enqueue(request.RequestUri.Query);
                    break;
                case "/bms/score/query":
                    Assert.AreEqual(HttpMethod.Get, request.Method);
                    PublicQueries.Enqueue(request.RequestUri.Query);
                    break;
                case "/bms/score/register":
                    Assert.AreEqual(HttpMethod.Post, request.Method);
                    Assert.AreEqual("application/json", request.Headers.Accept.Single().MediaType);
                    Assert.AreEqual("multipart/form-data", request.Content?.Headers.ContentType?.MediaType);
                    Interlocked.Increment(ref posts);
                    break;
                default:
                    Assert.Fail("Unexpected request " + request.RequestUri);
                    break;
            }
            return respond(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { client.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
