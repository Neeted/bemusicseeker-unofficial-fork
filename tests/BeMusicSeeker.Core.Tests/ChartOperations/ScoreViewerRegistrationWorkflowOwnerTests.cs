using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;
using Newtonsoft.Json;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed partial class ScoreViewerRegistrationWorkflowOwnerTests
{
    private static readonly string Md5A = new('a', 32);
    private static readonly string Md5B = new('b', 32);
    private static readonly string Md5C = new('c', 32);

    /// <summary>登録状態のOK・拒否・nullと型不正、uploadの応答hashを区別し、非OKを成功として受理する誤りを検出します。</summary>
    [TestMethod]
    public void AppGatewayJsonParsers_PreserveStatusAndUploadContracts()
    {
        Assert.AreEqual(ScoreViewerChartStatus.Registered, AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse(
            "{\"status\":\"OK\"}"));
        Assert.AreEqual(ScoreViewerChartStatus.Unknown, AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse(
            "{\"status\":\"REJECTED\"}"));
        Assert.AreEqual(ScoreViewerChartStatus.Unknown, AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse(
            "{\"status\":null}"));
        Assert.ThrowsExactly<FormatException>(() =>
            AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse("{\"status\":1}"));

        ScoreViewerUploadResponse accepted = AppScoreViewerRegistrationGateway.ParseUploadResponse(
            "{\"status\":\"OK\",\"md5\":\"server-hash\"}");
        Assert.IsTrue(accepted.Accepted);
        Assert.AreEqual("server-hash", accepted.Hash);
        Assert.AreEqual("OK", accepted.Status);

        ScoreViewerUploadResponse rejected = AppScoreViewerRegistrationGateway.ParseUploadResponse(
            "{\"status\":\"REJECTED\"}");
        Assert.IsFalse(rejected.Accepted);
        Assert.AreEqual("REJECTED", rejected.Status);
        Assert.IsNull(rejected.Hash);

        ScoreViewerUploadResponse nullStatus = AppScoreViewerRegistrationGateway.ParseUploadResponse(
            "{\"status\":null}");
        Assert.IsFalse(nullStatus.Accepted);
        Assert.AreEqual(string.Empty, nullStatus.Status);
    }

    /// <summary>必須status・成功時md5の欠落と連結JSONを拒否し、不完全な応答を正常扱いする誤りを検出します。</summary>
    [TestMethod]
    public void AppGatewayJsonParsers_RejectMissingPropertiesAndTrailingDocuments()
    {
        Assert.ThrowsExactly<FormatException>(() =>
            AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse("{}"));
        Assert.ThrowsExactly<FormatException>(() =>
            AppScoreViewerRegistrationGateway.ParseUploadResponse("{\"status\":\"OK\"}"));
        Assert.ThrowsExactly<JsonReaderException>(() =>
            AppScoreViewerRegistrationGateway.ParseRegistrationStatusResponse(
                "{\"status\":\"OK\"} {\"status\":\"OK\"}"));
    }

    /// <summary>
    /// 登録済みの1行を開くとき、確認・アップロード・通知なしでそのままビューアを`?md5=`付きのURLで開き、情報メッセージも出さないことを確認します。
    /// 登録済みの一件へ複数対象用の案内を出す誤りと、登録済みなのに確認・アップロードする誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task Open_AlreadyRegistered_OpensWithoutConfirmationUploadOrNotice()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace) { Gateway = { RegistrationStatus = _ => true } };
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Registered");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(candidate);

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.AlreadyRegistered, result.Items.Single().Status);
        CollectionAssert.AreEqual(new[] { candidate.Md5 }, harness.Gateway.StatusHashes);
        Assert.AreEqual(0, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
        Assert.AreEqual(0, harness.Dialogs.MessageRequests.Count, "情報メッセージを出さない。");
        AssertOpenedMd5(harness, candidate.Md5);
    }

    /// <summary>
    /// 未登録の1行を開くとき、設定が有効なら1件用の確認（`Msg_show_chart`・タイトル・MD5を含む）をしてからアップロードして成功通知の後に開き、
    /// 設定が無効なら確認なしで同じ処理を行うことを確認します。
    /// 設定を無視して常に確認する誤り・確認しない誤り、確認が登録用の文言になる誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(true, DisplayName = "設定有効は1件用の確認をする")]
    [DataRow(false, DisplayName = "設定無効は確認しない")]
    public async Task Open_Unregistered_ConfirmsPerSettingThenUploadsAndOpens(bool showSingleConfirmation)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace, showSingleConfirmation);
        ScoreViewerCandidate candidate = CreateOwned(workspace, "Chart A");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(candidate);

        Assert.IsNotNull(result);
        if (showSingleConfirmation)
        {
            UiConfirmationRequest request = harness.Dialogs.ConfirmationRequests.Single();
            StringAssert.Contains(request.MessageBoxText, Resources.Msg_show_chart);
            StringAssert.Contains(request.MessageBoxText, "Chart A");
            StringAssert.Contains(request.MessageBoxText, candidate.Md5);
            Assert.IsFalse(request.MessageBoxText.Contains(Resources.Msg_register_chart, StringComparison.Ordinal));
        }
        else
        {
            Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
        }
        Assert.AreEqual(Path.GetFileName(candidate.Path), Path.GetFileName(harness.Gateway.UploadPaths.Single()));
        CollectionAssert.AreEqual(
            new[] { Resources.Msg_success_register_chart },
            harness.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
        AssertOpenedMd5(harness, candidate.Md5);
    }

    /// <summary>
    /// 未登録の1行を開く確認で「いいえ」を選ぶと、アップロードも追加の通知もビューアを開くこともしないことを確認します。
    /// 拒否後にそのまま開く誤り・アップロードする誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task Open_ConfirmationDeclined_DoesNotUploadNotifyOrOpen()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace);
        harness.Dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(CreateOwned(workspace, "Chart A"));

        Assert.IsNotNull(result);
        Assert.IsTrue(result.HasUploadDeclined);
        Assert.AreEqual(1, harness.Dialogs.ConfirmationRequests.Count);
        Assert.AreEqual(0, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Dialogs.MessageRequests.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
    }

    /// <summary>
    /// ファイルのない1行（実ファイルなし・パスなし）を開くとき、照会・アップロード・確認をせず、MD5だけでビューアを開くことを確認します。
    /// 未所持の行で不要な通信や確認をする誤りと、開けない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "パスはあるがファイルが実在しない")]
    [DataRow(true, DisplayName = "パスがない")]
    public async Task Open_WithoutFile_OpensByMd5WithoutInquiryUploadOrConfirmation(bool noPath)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace);
        var candidate = new ScoreViewerCandidate(
            ChartFileKind.Bms,
            Md5A,
            noPath ? null! : workspace.GetPath("missing.bms"),
            "Missing");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(candidate);

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.HashOnly, result.Items.Single().Status);
        Assert.AreEqual(0, harness.Gateway.StatusHashes.Count);
        Assert.AreEqual(0, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
        Assert.AreEqual(0, harness.Dialogs.MessageRequests.Count);
        AssertOpenedMd5(harness, candidate.Md5);
    }

    /// <summary>
    /// 1行を開く操作で、照会の失敗とアップロードの失敗のどちらでもビューアを開かず、失敗の通知だけを出すことを確認します。
    /// 失敗したのに開く誤りと、失敗を通知しない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(true, DisplayName = "照会が失敗")]
    [DataRow(false, DisplayName = "アップロードが失敗")]
    public async Task Open_StatusOrUploadFailure_DoesNotOpenAndNotifiesFailure(bool statusFails)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace, showSingleConfirmation: false);
        harness.Gateway.RegistrationStatus = _ => statusFails ? throw new IOException("status failed") : false;
        harness.Gateway.UploadResult = _ => ScoreViewerUploadResponse.Rejected("REJECTED");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(CreateOwned(workspace, "Chart A"));

        Assert.IsNotNull(result);
        Assert.IsTrue(result.HasFailures);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
        CollectionAssert.AreEqual(
            new[] { ProcessingFailureMessage(1) },
            harness.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
    }

    /// <summary>
    /// 2行以上の登録で、新しく登録する件数Nが1以上なら、設定によらず（設定無効・N=1でも）Nを示す複数登録の確認（`Msg_register_chart`と件数）を出し、
    /// 1件用の確認の文言を出さず、所持BMSだけを照会・アップロードし、ビューアを開かないことを確認します。
    /// 確認の件数が登録対象の総数（登録済みを含む）になる誤り、登録で設定により確認が消える誤り、ファイルのない対象・BMSONを照会する誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false, 1, DisplayName = "設定無効でも新規1件で確認する")]
    [DataRow(true, 1, DisplayName = "設定有効で新規1件で確認する")]
    [DataRow(false, 2, DisplayName = "設定無効でも新規2件で確認する")]
    [DataRow(true, 2, DisplayName = "設定有効で新規2件で確認する")]
    public async Task Register_ConfirmsNewRegistrationCountRegardlessOfSettingAndInquiresOwnedBmsOnly(
        bool showSingleConfirmation,
        int newCount)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace, showSingleConfirmation);
        ScoreViewerCandidate registered = CreateOwned(workspace, "Registered");
        harness.Gateway.RegistrationStatus = hash => hash == registered.Md5;
        ScoreViewerCandidate[] newCharts =
        [
            CreateOwned(workspace, "New A"),
            CreateOwned(workspace, "New B"),
        ];
        var fileless = new ScoreViewerCandidate(ChartFileKind.Bms, Md5C, null, "Fileless");
        var bmson = new ScoreViewerCandidate(ChartFileKind.Bmson, new string('e', 32), CreateFile(workspace, "chart.bmson"), "Bmson");
        ScoreViewerCandidate[] selection = [registered, .. newCharts.Take(newCount), fileless, bmson, ScoreViewerCandidate.NotTarget];

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(selection);

        Assert.IsNotNull(result);
        UiConfirmationRequest request = harness.Dialogs.ConfirmationRequests.Single();
        StringAssert.Contains(request.MessageBoxText, Resources.Msg_register_chart);
        StringAssert.Contains(request.MessageBoxText, newCount + " " + Resources.Num_chart);
        Assert.IsFalse(request.MessageBoxText.Contains(Resources.Msg_show_chart, StringComparison.Ordinal));
        CollectionAssert.AreEquivalent(
            new[] { registered.Md5 }.Concat(newCharts.Take(newCount).Select(chart => chart.Md5)).ToArray(),
            harness.Gateway.StatusHashes.ToArray(),
            "照会は所持BMSだけ。");
        CollectionAssert.AreEquivalent(
            newCharts.Take(newCount).Select(chart => Path.GetFileName(chart.Path)).ToArray(),
            harness.Gateway.UploadPaths.Select(Path.GetFileName).ToArray());
        CollectionAssert.AreEqual(
            new[] { Resources.Msg_success_register_chart },
            harness.Dialogs.MessageRequests.Select(message => message.MessageBoxText).ToArray());
        Assert.AreEqual(0, harness.Shell.Requests.Count, "登録ではビューアを開かない。");
    }

    /// <summary>
    /// 2行以上の登録で新しく登録する件数が0（全件登録済み、または登録済みとファイルなしの混在）なら、確認せず、
    /// ファイルのない対象を照会せず、新しく登録する譜面がない旨の情報を一回だけ通知し、ビューアを開かないことを確認します。
    /// 確認を出す誤り、ファイルのない対象を照会する誤り、何も通知しない誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "全件登録済み")]
    [DataRow(true, DisplayName = "登録済みとファイルなしの混在")]
    public async Task Register_WithoutNewRegistration_ShowsSingleInformationWithoutConfirmation(bool withFileless)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace) { Gateway = { RegistrationStatus = _ => true } };
        ScoreViewerCandidate first = CreateOwned(workspace, "A");
        ScoreViewerCandidate second = withFileless
            ? new ScoreViewerCandidate(ChartFileKind.Bms, Md5B, null, "Fileless")
            : CreateOwned(workspace, "B");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(first, second);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
        CollectionAssert.AreEqual(
            new[] { Resources.Msg_score_viewer_no_new_registration },
            harness.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
        CollectionAssert.AreEqual(
            withFileless ? new[] { first.Md5 } : new[] { first.Md5, second.Md5 },
            harness.Gateway.StatusHashes);
        Assert.AreEqual(0, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
    }

    /// <summary>
    /// 2行以上の登録で、全件アップロード成功なら成功の通知だけ、全件失敗なら失敗の通知だけ、混在なら成功と失敗の両方、
    /// 確認で「いいえ」ならアップロードも追加の通知もなく、いずれもビューアを開かないことを確認します。
    /// 成功と失敗の通知の取り違え・混在での片方の欠落、辞退後の通知、登録でビューアを開く誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(RegisterOutcome.AllUploaded, DisplayName = "全件成功は成功だけ")]
    [DataRow(RegisterOutcome.AllFailed, DisplayName = "全件失敗は失敗だけ")]
    [DataRow(RegisterOutcome.Mixed, DisplayName = "成功と失敗の混在は両方")]
    [DataRow(RegisterOutcome.Declined, DisplayName = "いいえはアップロードも通知もなし")]
    public async Task Register_NotifiesOnlyWhatHappened(RegisterOutcome outcome)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace);
        ScoreViewerCandidate first = CreateOwned(workspace, "A");
        ScoreViewerCandidate second = CreateOwned(workspace, "B");
        harness.Gateway.UploadResult = path => outcome switch
        {
            RegisterOutcome.AllUploaded => ScoreViewerUploadResponse.Success(string.Empty),
            RegisterOutcome.AllFailed => ScoreViewerUploadResponse.Rejected("REJECTED"),
            _ => Path.GetFileName(path) == Path.GetFileName(first.Path)
                ? ScoreViewerUploadResponse.Success(first.Md5)
                : ScoreViewerUploadResponse.Rejected("REJECTED"),
        };
        if (outcome == RegisterOutcome.Declined)
        {
            harness.Dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);
        }

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(first, second);

        Assert.IsNotNull(result);
        string[] expected = outcome switch
        {
            RegisterOutcome.AllUploaded => [Resources.Msg_success_register_chart],
            RegisterOutcome.AllFailed => [ProcessingFailureMessage(2)],
            RegisterOutcome.Mixed =>
                [Resources.Msg_success_register_chart, ProcessingFailureMessage(1)],
            _ => [],
        };
        CollectionAssert.AreEqual(
            expected,
            harness.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
        Assert.AreEqual(outcome == RegisterOutcome.Declined ? 0 : 2, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count, "登録ではビューアを開かない。");
    }

    /// <summary>
    /// 表示後に実体が消えた場合、単一行はMD5で開き、複数行は消えた各行をコピー失敗にします。
    /// 複数登録で消えた行を無視する誤りと、単一行の従来の開き方を失う誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task Click_AfterFileDeleted_OpensSingleByMd5OrReportsMissingBatchItems()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate single = CreateOwned(workspace, "Single");
        var open = new Harness(workspace);
        Assert.AreEqual(ScoreViewerMenuMode.Open, open.Terminal.ResolveMenuMode([single]));
        File.Delete(single.Path);

        ScoreViewerRegistrationResult? openResult = await open.ClickAsync(single);

        Assert.IsNotNull(openResult);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.HashOnly, openResult.Items.Single().Status);
        Assert.AreEqual(0, open.Gateway.StatusHashes.Count);
        Assert.AreEqual(0, open.Dialogs.ConfirmationRequests.Count);
        AssertOpenedMd5(open, single.Md5);

        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        var register = new Harness(workspace);
        Assert.AreEqual(ScoreViewerMenuMode.Register, register.Terminal.ResolveMenuMode([first, second]));
        File.Delete(first.Path);

        ScoreViewerRegistrationResult? oneMissing = await register.ClickAsync(first, second);

        Assert.IsNotNull(oneMissing);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.CopyFailed, oneMissing.Items.Single(item => item.Target.Path == first.Path).Status);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.Uploaded, oneMissing.Items.Single(item => item.Target.Path == second.Path).Status);
        CollectionAssert.AreEqual(new[] { second.Md5 }, register.Gateway.StatusHashes);
        Assert.AreEqual(0, register.Shell.Requests.Count);

        var allMissing = new Harness(workspace);
        File.Delete(second.Path);

        ScoreViewerRegistrationResult? result = await allMissing.ClickAsync(first, second);

        Assert.IsNotNull(result);
        CollectionAssert.AreEqual(new[] { first.Path, second.Path }, result.Items.Select(item => item.Target.Path).ToArray());
        Assert.IsTrue(result.Items.All(item => item.Status == ScoreViewerRegistrationItemStatus.CopyFailed));
        Assert.AreEqual(0, allMissing.Gateway.StatusHashes.Count);
        Assert.AreEqual(0, allMissing.Dialogs.ConfirmationRequests.Count);
        CollectionAssert.AreEqual(
            new[] { ProcessingFailureMessage(2) },
            allMissing.Dialogs.MessageRequests.Select(request => request.MessageBoxText).ToArray());
        Assert.AreEqual(0, allMissing.Shell.Requests.Count);
    }

    /// <summary>
    /// 判定が非表示になる選択（1行でBMSON）でクリックされても、照会・確認・通知・ビューア起動のいずれもしないことを確認します。
    /// 非表示のはずの操作が処理を始める誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task Click_HiddenDecision_DoesNothing()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        Harness harness = new(workspace);
        var bmson = new ScoreViewerCandidate(ChartFileKind.Bmson, Md5A, CreateFile(workspace, "chart.bmson"), "Bmson");

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(bmson);

        Assert.IsNull(result);
        Assert.AreEqual(0, harness.Gateway.StatusHashes.Count);
        Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
        Assert.AreEqual(0, harness.Dialogs.MessageRequests.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
    }

    /// <summary>登録済み・状態取得失敗・upload拒否を対象別に保持し、拒否したuploadの実行や失敗の消失を検出します。</summary>
    [TestMethod]
    public async Task RunAsync_PreservesRegisteredStatusFailureAndDeclinedUpload()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate registered = CreateOwned(workspace, "Registered");
        ScoreViewerCandidate needsUpload = CreateOwned(workspace, "Needs upload");
        ScoreViewerCandidate failed = CreateOwned(workspace, "Status failure");
        var gateway = new RecordingGateway
        {
            RegistrationStatus = hash => hash == registered.Md5
                ? true
                : hash == failed.Md5 ? throw new IOException("status failed") : false,
        };
        var interaction = new RecordingInteraction { ConfirmationResult = false };
        var warnings = new List<(Exception? Exception, string Message)>();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, warnings.Add);
        var decision = ScoreViewerMenuDecision.Resolve([registered, needsUpload, failed]);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(decision, "mixed_preflight");

        Assert.IsNotNull(result);
        CollectionAssert.AreEqual(
            new[]
            {
                ScoreViewerRegistrationItemStatus.AlreadyRegistered,
                ScoreViewerRegistrationItemStatus.UploadDeclined,
                ScoreViewerRegistrationItemStatus.StatusCheckFailed
            },
            result.Items.Select(item => item.Status).ToArray());
        Assert.AreEqual(0, gateway.UploadPaths.Count);
        Assert.AreEqual(1, interaction.ConfirmationCount);
        Assert.IsTrue(result.HasFailures);
        Assert.IsTrue(result.HasUploadDeclined);
        Assert.AreEqual(1, warnings.Count(item => item.Message.Contains("score_viewer_status_failed")));
    }

    /// <summary>upload成功のserver hashと拒否・例外を個別に報告し、一件の失敗による後続欠落や成功扱いを検出します。</summary>
    [TestMethod]
    public async Task RunAsync_ReportsUploadSuccessRejectionAndExceptionPerTarget()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate success = CreateOwned(workspace, "Success");
        ScoreViewerCandidate rejected = CreateOwned(workspace, "Rejected");
        ScoreViewerCandidate failed = CreateOwned(workspace, "Failed");
        var gateway = new RecordingGateway
        {
            UploadResult = path => Path.GetFileName(path) == Path.GetFileName(success.Path)
                ? ScoreViewerUploadResponse.Success("server-hash")
                : Path.GetFileName(path) == Path.GetFileName(rejected.Path)
                    ? ScoreViewerUploadResponse.Rejected("REJECTED")
                    : throw new IOException("upload failed")
        };
        var interaction = new RecordingInteraction();
        var warnings = new List<(Exception? Exception, string Message)>();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(workspace, gateway, interaction, warnings.Add);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(
            ScoreViewerMenuDecision.Resolve([success, rejected, failed]),
            "upload_results");

        Assert.IsNotNull(result);
        CollectionAssert.AreEqual(
            new[]
            {
                ScoreViewerRegistrationItemStatus.Uploaded,
                ScoreViewerRegistrationItemStatus.UploadFailed,
                ScoreViewerRegistrationItemStatus.UploadFailed
            },
            result.Items.Select(item => item.Status).ToArray());
        Assert.AreEqual("server-hash", result.Items[0].Hash);
        Assert.AreEqual("Score Viewer upload status: REJECTED", result.Items[1].FailureMessage);
        Assert.AreEqual("upload failed", result.Items[2].FailureMessage);
        Assert.AreEqual(3, gateway.UploadPaths.Count);
        Assert.IsTrue(result.HasUploadedRegistration);
        Assert.IsTrue(result.HasFailures);
        Assert.IsTrue(warnings.Any(item => item.Message.Contains("score_viewer_upload_rejected")));
        Assert.IsTrue(warnings.Any(item => item.Message.Contains("score_viewer_upload_failed")));
    }

    /// <summary>確認処理の例外を失敗表示へ渡して送信を抑止し、確保済みの一時コピーと受付を回収します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public async Task RunAsync_ConfirmationFailureUsesFailurePresentationAndDoesNotUpload()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate source = CreateOwned(workspace, "Target");
        var gateway = new RecordingGateway();
        var synchronizer = new ChartFileOperationSynchronizer();
        (string session, string[] initialDirectories) = ObserveManagedDirectory();
        string[] copiesSeenInConfirmation = [];
        var interaction = new RecordingInteraction
        {
            OnConfirm = _ => copiesSeenInConfirmation = NewManagedFiles(session, initialDirectories),
            ConfirmationException = new InvalidOperationException("confirmation failed")
        };
        var warnings = new List<(Exception? Exception, string Message)>();
        ScoreViewerRegistrationWorkflowOwner owner = CreateOwner(
            workspace,
            gateway,
            interaction,
            warnings.Add,
            showSingleTargetConfirmation: false,
            synchronizer: synchronizer);

        ScoreViewerRegistrationResult? result = await owner.RunAsync(
            ScoreViewerMenuDecision.Resolve([source]), "confirmation_failure");

        Assert.IsNull(result);
        Assert.IsFalse(interaction.LastShowSingleTargetConfirmation);
        Assert.AreEqual("confirmation failed", interaction.PresentedFailure?.Message);
        Assert.AreEqual(0, gateway.UploadPaths.Count);
        Assert.IsTrue(warnings.Any(item => item.Message.Contains("score_viewer_registration_failed")));
        CollectionAssert.AreEqual(new[] { Path.GetFileName(source.Path) }, copiesSeenInConfirmation);
        CollectionAssert.AreEquivalent(initialDirectories, Directory.GetDirectories(session));
        await AssertIdleAsync(owner, synchronizer);
    }

    /// <summary>Yes・Noの返答と閉じる操作を確認要求の契約に従って解釈し、拒否を承認扱いする誤りを検出します。</summary>
    [TestMethod]
    public async Task WpfInteraction_MapsConfirmationChoicesAndRecordsTypedRequest()
    {
        var dialogs = new RecordingUiDialogService
        {
            ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes)
        };
        var interaction = new WpfScoreViewerRegistrationInteraction(
            (_, _) => { },
            new RecordingExternalShellGateway(),
            dialogs);
        ScoreViewerRegistrationPlan plan = CreateUploadPlan(ScoreViewerMenuMode.Open);

        Assert.IsTrue(await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmation: true));
        Assert.AreEqual(1, dialogs.ConfirmationRequests.Count);
        Assert.AreEqual(MessageBoxButton.YesNo, dialogs.ConfirmationRequests[0].Button);
        Assert.AreEqual(MessageBoxImage.Asterisk, dialogs.ConfirmationRequests[0].Icon);
        Assert.AreEqual(Resources.Confirm, dialogs.ConfirmationRequests[0].Caption);

        dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);
        Assert.IsFalse(await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmation: true));

        dialogs.ConfirmationResult = UiDialogResult.ClosedByUser(MessageBoxResult.Yes);
        Assert.IsTrue(await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmation: true));
        dialogs.ConfirmationResult = UiDialogResult.ClosedByUser(MessageBoxResult.No);
        Assert.IsFalse(await interaction.ConfirmUploadAsync(plan, showSingleTargetConfirmation: true));
    }

    /// <summary>
    /// 1件用の確認を無効にした設定は、開く操作では確認を表示せず承認し、登録する操作では新規が1件でも確認を表示することを対にして確認します。
    /// 設定を開くで無視する誤りと、登録で設定により確認が消える誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task WpfInteraction_SingleConfirmationSettingAppliesToOpenOnly()
    {
        var dialogs = new RecordingUiDialogService();
        var interaction = new WpfScoreViewerRegistrationInteraction(
            (_, _) => { },
            new RecordingExternalShellGateway(),
            dialogs);

        Assert.IsTrue(await interaction.ConfirmUploadAsync(
            CreateUploadPlan(ScoreViewerMenuMode.Open),
            showSingleTargetConfirmation: false));
        Assert.AreEqual(0, dialogs.ConfirmationRequests.Count, "開くは設定無効で確認しない。");

        Assert.IsTrue(await interaction.ConfirmUploadAsync(
            CreateUploadPlan(ScoreViewerMenuMode.Register),
            showSingleTargetConfirmation: false));
        UiConfirmationRequest request = dialogs.ConfirmationRequests.Single();
        StringAssert.Contains(request.MessageBoxText, Resources.Msg_register_chart);
        StringAssert.Contains(request.MessageBoxText, "1 " + Resources.Num_chart);
    }

    /// <summary>表示失敗・owner不在を例外として伝え、利用者の拒否へ読み替える誤りを検出します。</summary>
    [TestMethod]
    public async Task WpfInteraction_PreservesConfirmationDisplayFailures()
    {
        var dialogs = new RecordingUiDialogService
        {
            ConfirmationResult = UiDialogResult.Failed(new InvalidOperationException("display failed"))
        };
        var interaction = new WpfScoreViewerRegistrationInteraction(
            (_, _) => { },
            new RecordingExternalShellGateway(),
            dialogs);

        InvalidOperationException failed = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => interaction.ConfirmUploadAsync(CreateUploadPlan(ScoreViewerMenuMode.Open), showSingleTargetConfirmation: true));
        StringAssert.Contains(failed.Message, "dialog failed");

        dialogs.ConfirmationResult = UiDialogResult.NotShown(UiDialogStatus.OwnerUnavailable);
        InvalidOperationException unavailable = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => interaction.ConfirmUploadAsync(CreateUploadPlan(ScoreViewerMenuMode.Open), showSingleTargetConfirmation: true));
        StringAssert.Contains(unavailable.Message, UiDialogStatus.OwnerUnavailable.ToString());
    }

    /// <summary>
    /// 新しく登録する譜面がない旨の通知の表示が失敗した場合に、既存の結果通知と同じく失敗通知へ渡り、通常終了として隠されないことを確認します。
    /// 前提は所持済みで登録済みの2件です。
    /// </summary>
    [TestMethod]
    public async Task RunAsync_NoNewRegistrationDisplayFailure_UsesFailurePresentation()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var interaction = new RecordingInteraction();
        var owner = new ScoreViewerRegistrationWorkflowOwner(
            new RecordingGateway { RegistrationStatus = _ => true },
            new ThrowingNoNewInteraction(interaction),
            () => true,
            (_, _) => { },
            new ChartFileOperationSynchronizer(),
            new ScoreViewerRegistrationCatalogue(GetExclusionsPath(workspace)));

        ScoreViewerRegistrationResult? result = await owner.RunAsync(
            ScoreViewerMenuDecision.Resolve([CreateOwned(workspace, "A"), CreateOwned(workspace, "B")]),
            "display_failure");

        Assert.IsNull(result);
        Assert.AreEqual("no new display failed", interaction.PresentedFailure?.Message);
    }

    /// <summary>結果通知の表示失敗を呼出元へ伝え、通常終了として隠す誤りを検出します。</summary>
    [TestMethod]
    public async Task WpfInteraction_DoesNotTreatResultDisplayFailureAsUserRejection()
    {
        var dialogs = new RecordingUiDialogService
        {
            MessageResult = UiDialogResult.Failed(new InvalidOperationException("message failed"))
        };
        var interaction = new WpfScoreViewerRegistrationInteraction((_, _) => { }, new RecordingExternalShellGateway(), dialogs);
        var result = new ScoreViewerRegistrationResult([
            ScoreViewerRegistrationItem.Uploaded(
                new ScoreViewerTarget("hash", "chart.bms", "Chart"),
                "hash",
                "https://viewer/hash")]);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => interaction.PresentResultAsync(result));
    }

    /// <summary>
    /// コピーの処理済みに失敗を含め、確認件数はコピーできた異なるMD5だけを数えます。
    /// 確認時にはLが空いており、拒否と全件コピー失敗では照会も送信も開始しません。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "コピー成功候補を確認して辞退")]
    [DataRow(true, DisplayName = "全件コピー失敗で確認なし")]
    public async Task DisplayedRegistration_ConfirmsOnlyCopiedCandidatesAndDoesNotContactGatewayOnDecline(bool allCopiesFail)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        ScoreViewerCandidate missing = CreateOwned(workspace, "Missing");
        File.Delete(missing.Path);
        if (allCopiesFail)
        {
            File.Delete(first.Path);
            File.Delete(second.Path);
        }

        var synchronizer = new ChartFileOperationSynchronizer();
        var harness = new Harness(workspace, synchronizer: synchronizer);
        ScoreViewerRegistrationProgress? copyProgress = null;
        harness.Owner.ProgressChanged += () =>
        {
            if (harness.Owner.Progress is { Phase: ScoreViewerRegistrationPhase.Copy } progress)
            {
                copyProgress = progress;
            }
        };
        bool? libraryAccepted = null;
        harness.Dialogs.ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.No);
        harness.Dialogs.OnConfirm = () =>
        {
            libraryAccepted = synchronizer.TryEnter(out IDisposable lease);
            lease?.Dispose();
        };

        ScoreViewerRegistrationResult? result = await harness.Owner.RunDisplayedAsync([first.ToTarget(), missing.ToTarget(), second.ToTarget()]);

        Assert.IsNotNull(result);
        Assert.IsNotNull(copyProgress);
        Assert.AreEqual(3, copyProgress.Processed);
        Assert.AreEqual(3, copyProgress.Total);
        Assert.AreEqual(0, harness.Gateway.StatusHashes.Count);
        Assert.AreEqual(0, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
        if (allCopiesFail)
        {
            Assert.AreEqual(0, harness.Dialogs.ConfirmationRequests.Count);
            Assert.IsNull(libraryAccepted);
            Assert.AreEqual(3, result.FailureCount);
        }
        else
        {
            Assert.AreEqual(true, libraryAccepted);
            UiConfirmationRequest request = harness.Dialogs.ConfirmationRequests.Single();
            Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Resources.Msg_RegisterDisplayedScoreViewerCandidates, 2), request.MessageBoxText);
            CollectionAssert.AreEqual(
                new[] { ScoreViewerRegistrationItemStatus.UploadDeclined, ScoreViewerRegistrationItemStatus.CopyFailed, ScoreViewerRegistrationItemStatus.UploadDeclined },
                result.Items.Select(item => item.Status).ToArray());
        }

        await AssertIdleAsync(harness.Owner, synchronizer);
    }

    /// <summary>表示譜面が1件でも設定無効時に件数を確認し、登録後にビューアを開かないことを確認します。</summary>
    [TestMethod]
    public async Task DisplayedRegistration_WithOneCandidate_ConfirmsAndUploadsWithoutOpening()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate source = CreateOwned(workspace, "Single");
        var harness = new Harness(workspace, showSingleConfirmation: false);

        ScoreViewerRegistrationResult? result = await harness.Owner.RunDisplayedAsync([source.ToTarget()]);

        Assert.IsNotNull(result);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.Uploaded, result.Items.Single().Status);
        UiConfirmationRequest request = harness.Dialogs.ConfirmationRequests.Single();
        Assert.AreEqual(string.Format(CultureInfo.CurrentCulture, Resources.Msg_RegisterDisplayedScoreViewerCandidates, 1), request.MessageBoxText);
        CollectionAssert.AreEqual(new[] { source.Md5 }, harness.Gateway.StatusHashes);
        Assert.AreEqual(Path.GetFileName(source.Path), Path.GetFileName(harness.Gateway.UploadPaths.Single()));
        Assert.AreEqual(0, harness.Shell.Requests.Count);
        AssertUploadCopiesReclaimed(harness.Gateway.UploadPaths);
    }

    /// <summary>
    /// 承諾後に表示順で個別照会し、未登録の照会直後だけ元のファイル名と内容を保ったコピーを送信します。
    /// 既登録と非公開を送る誤り、未知と照会失敗を未登録扱いする誤り、失敗で後続が止まる誤りを検出します。
    /// </summary>
    [TestMethod]
    public async Task DisplayedRegistration_QueriesEachCandidateAndUploadsOnlyExplicitlyUnregistered()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First", Path.Combine("first", "譜面.bms"));
        ScoreViewerCandidate registered = CreateOwned(workspace, "Registered");
        ScoreViewerCandidate privateChart = CreateOwned(workspace, "Private");
        ScoreViewerCandidate unknown = CreateOwned(workspace, "Unknown");
        ScoreViewerCandidate queryFailure = CreateOwned(workspace, "Query failure");
        ScoreViewerCandidate last = CreateOwned(workspace, "Last", Path.Combine("last", "譜面.bms"));
        ScoreViewerCandidate[] candidates = [first, registered, privateChart, unknown, queryFailure, last];
        var statuses = new Dictionary<string, ScoreViewerChartStatus>
        {
            [first.Md5] = ScoreViewerChartStatus.NotFound,
            [registered.Md5] = ScoreViewerChartStatus.Registered,
            [privateChart.Md5] = ScoreViewerChartStatus.Private,
            [unknown.Md5] = ScoreViewerChartStatus.Unknown,
            [last.Md5] = ScoreViewerChartStatus.NotFound,
        };
        var calls = new List<string>();
        var phases = new List<ScoreViewerRegistrationProgress?>();
        var sentNames = new List<string>();
        var harness = new Harness(workspace);
        harness.Dialogs.OnConfirm = () => calls.Add("confirm");
        harness.Gateway.QueryResult = hash =>
        {
            calls.Add("query " + hash);
            phases.Add(harness.Owner.Progress);
            return statuses.TryGetValue(hash, out ScoreViewerChartStatus status)
                ? status
                : throw new IOException("query failure");
        };
        harness.Gateway.UploadResult = path =>
        {
            string md5 = Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(path)));
            calls.Add("upload " + md5);
            phases.Add(harness.Owner.Progress);
            sentNames.Add(Path.GetFileName(path));
            return ScoreViewerUploadResponse.Success(md5);
        };

        ScoreViewerRegistrationResult? result = await harness.Owner.RunDisplayedAsync(candidates.Select(candidate => candidate.ToTarget()).ToArray());

        Assert.IsNotNull(result);
        CollectionAssert.AreEqual(new[]
        {
            "confirm",
            "query " + first.Md5, "upload " + first.Md5,
            "query " + registered.Md5, "query " + privateChart.Md5,
            "query " + unknown.Md5, "query " + queryFailure.Md5,
            "query " + last.Md5, "upload " + last.Md5,
        }, calls);
        CollectionAssert.AreEqual(new[]
        {
            ScoreViewerRegistrationItemStatus.Uploaded,
            ScoreViewerRegistrationItemStatus.AlreadyRegistered,
            ScoreViewerRegistrationItemStatus.AlreadyRegistered,
            ScoreViewerRegistrationItemStatus.StatusCheckFailed,
            ScoreViewerRegistrationItemStatus.StatusCheckFailed,
            ScoreViewerRegistrationItemStatus.Uploaded,
        }, result.Items.Select(item => item.Status).ToArray());
        CollectionAssert.AreEqual(candidates.Select(candidate => candidate.Path).ToArray(), result.Items.Select(item => item.Target.Path).ToArray());
        CollectionAssert.AreEqual(new[] { "譜面.bms", "譜面.bms" }, sentNames);
        ScoreViewerRegistrationProgress? firstPhase = phases[0];
        Assert.IsNotNull(firstPhase);
        long executionId = firstPhase.ExecutionId;
        Assert.AreNotEqual(0L, executionId);
        Assert.AreEqual(new ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase.Query, 0, 6, true, executionId), phases[0]);
        Assert.AreEqual(new ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase.Upload, 0, 6, true, executionId), phases[1]);
        Assert.AreEqual(new ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase.Query, 1, 6, true, executionId), phases[2]);
        Assert.AreEqual(new ScoreViewerRegistrationProgress(ScoreViewerRegistrationPhase.Upload, 5, 6, true, executionId), phases[^1]);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
        AssertUploadCopiesReclaimed(harness.Gateway.UploadPaths);
    }

    /// <summary>
    /// 一覧でMD5ごとに固定した表示一括の対象に対し、結果警告には該当する非対応の理由別件数と処理失敗件数を一回にまとめます。
    /// 非対応だけのログ案内、0件の表示、混在時の警告の分割や成功通知の欠落を検出します。
    /// </summary>
    [TestMethod]
    [DataRow(2, 1, false, false, DisplayName = "非対応の理由別件数")]
    [DataRow(0, 0, true, false, DisplayName = "コピー・照会・送信の処理失敗だけ")]
    [DataRow(1, 0, true, true, DisplayName = "非対応・処理失敗・成功の混在")]
    public async Task DisplayedRegistration_SummarizesUnsupportedAndProcessingFailuresInOneWarning(
        int fileTooLargeCount, int invalidBmsCount, bool includeProcessingFailures, bool includeSuccess)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var harness = new Harness(workspace);
        var candidates = new List<ScoreViewerCandidate>();
        var responses = new Dictionary<string, ScoreViewerUploadResponse>();
        for (int index = 0; index < fileTooLargeCount; index++)
        {
            AddUpload("Too large " + index, ScoreViewerUploadResponse.Rejected("File too large", ScoreViewerUploadOutcome.FileTooLarge));
        }
        for (int index = 0; index < invalidBmsCount; index++)
        {
            AddUpload("Unrecognized " + index, ScoreViewerUploadResponse.Rejected("Uploaded file is not a BMS", ScoreViewerUploadOutcome.InvalidBms));
        }
        if (includeProcessingFailures)
        {
            ScoreViewerCandidate missing = CreateOwned(workspace, "Missing");
            File.Delete(missing.Path);
            candidates.Add(missing);
            ScoreViewerCandidate queryFailed = CreateOwned(workspace, "Query failed");
            candidates.Add(queryFailed);
            harness.Gateway.QueryResult = hash => hash == queryFailed.Md5
                ? throw new IOException("query failed")
                : ScoreViewerChartStatus.NotFound;
            AddUpload("Upload failed", ScoreViewerUploadResponse.Rejected("Unexpected rejection"));
        }
        if (includeSuccess)
        {
            AddUpload("Success", ScoreViewerUploadResponse.Success(string.Empty));
        }
        harness.Gateway.UploadResult = path => responses[Path.GetFileName(path)];

        ScoreViewerRegistrationResult? result = await harness.Owner.RunDisplayedAsync(candidates.Select(candidate => candidate.ToTarget()).ToArray());

        Assert.IsNotNull(result);
        Assert.AreEqual(fileTooLargeCount, result.FileTooLargeCount);
        Assert.AreEqual(invalidBmsCount, result.InvalidBmsCount);
        Assert.AreEqual(includeProcessingFailures ? 3 : 0, result.FailureCount);
        Assert.AreEqual(responses.Count, harness.Gateway.UploadPaths.Count);
        Assert.AreEqual(0, harness.Shell.Requests.Count);
        var lines = new List<string>();
        if (fileTooLargeCount > 0)
        {
            lines.Add(string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationUnsupportedFormat, fileTooLargeCount + invalidBmsCount));
            lines.Add(string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationFileTooLargeFormat, fileTooLargeCount));
            if (invalidBmsCount > 0)
            {
                lines.Add(string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationInvalidBmsFormat, invalidBmsCount));
            }
        }
        if (includeProcessingFailures)
        {
            if (fileTooLargeCount > 0) { lines.Add(string.Empty); }
            lines.Add(ProcessingFailureMessage(3));
        }

        Assert.AreEqual(includeSuccess ? 2 : 1, harness.Dialogs.MessageRequests.Count);
        if (includeSuccess)
        {
            Assert.AreEqual(MessageBoxImage.Asterisk, harness.Dialogs.MessageRequests[0].Icon);
            Assert.AreEqual(Resources.Msg_success_register_chart, harness.Dialogs.MessageRequests[0].MessageBoxText);
        }
        AssertResultWarning(harness.Dialogs.MessageRequests[^1], string.Join(Environment.NewLine, lines));

        void AddUpload(string name, ScoreViewerUploadResponse response)
        {
            ScoreViewerCandidate candidate = CreateOwned(workspace, name);
            candidates.Add(candidate);
            responses.Add(Path.GetFileName(candidate.Path), response);
        }
    }

    /// <summary>右クリック登録では、同じMD5のファイルでも非対応になった別々の行を結果警告の件数に含めます。</summary>
    [TestMethod]
    public async Task Register_CountsUnsupportedDuplicateRowsSeparately()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var harness = new Harness(workspace);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate duplicate = CreateOwned(workspace, "Duplicate", contents: File.ReadAllBytes(first.Path));
        harness.Gateway.UploadResult = _ => ScoreViewerUploadResponse.Rejected("Uploaded file is not a BMS", ScoreViewerUploadOutcome.InvalidBms);

        ScoreViewerRegistrationResult? result = await harness.ClickAsync(first, duplicate);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result.InvalidBmsCount);
        Assert.AreEqual(2, harness.Gateway.UploadPaths.Count);
        AssertResultWarning(harness.Dialogs.MessageRequests.Single(), string.Join(Environment.NewLine,
            string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationUnsupportedFormat, 2),
            string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationInvalidBmsFormat, 2)));
        Assert.AreEqual(0, harness.Shell.Requests.Count);
    }

    /// <summary>前回の登録からの中断を拒否し、実行中の送信で現在の中断を受けた場合はその応答を結果に残し、後続の候補を照会しないことを確認します。</summary>
    [TestMethod]
    public async Task DisplayedRegistration_CancelDuringUploadPreservesTheStartedResultAndStopsBeforeTheNextQuery()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        ScoreViewerCandidate first = CreateOwned(workspace, "First");
        ScoreViewerCandidate second = CreateOwned(workspace, "Second");
        ScoreViewerCandidate previous = CreateOwned(workspace, "Previous");
        var harness = new Harness(workspace);
        long retired = 0;
        harness.Gateway.UploadResult = _ =>
        {
            ScoreViewerRegistrationProgress? running = harness.Owner.Progress;
            Assert.IsNotNull(running);
            retired = running.ExecutionId;
            return ScoreViewerUploadResponse.Success(previous.Md5);
        };
        Assert.IsNotNull(await harness.Owner.RunDisplayedAsync([previous.ToTarget()]));
        Assert.AreNotEqual(0L, retired);
        Assert.IsNull(harness.Owner.Progress);
        harness.Gateway.UploadResult = _ =>
        {
            ScoreViewerRegistrationProgress? running = harness.Owner.Progress;
            Assert.IsNotNull(running);
            Assert.IsTrue(running.CanCancel);
            Assert.AreNotEqual(retired, running.ExecutionId);
            harness.Owner.Cancel(retired);
            Assert.IsTrue(harness.Owner.Progress?.CanCancel);
            harness.Owner.Cancel(running.ExecutionId);
            Assert.IsFalse(harness.Owner.Progress?.CanCancel);
            return ScoreViewerUploadResponse.Success(first.Md5);
        };

        ScoreViewerRegistrationResult? result = await harness.Owner.RunDisplayedAsync([first.ToTarget(), second.ToTarget()]);

        Assert.IsNotNull(result);
        Assert.IsTrue(result.WasCancelled);
        ScoreViewerRegistrationItem item = result.Items.Single();
        Assert.AreEqual(first.Path, item.Target.Path);
        Assert.AreEqual(ScoreViewerRegistrationItemStatus.Uploaded, item.Status);
        CollectionAssert.AreEqual(new[] { previous.Md5, first.Md5 }, harness.Gateway.StatusHashes);
        Assert.AreEqual(2, harness.Gateway.UploadPaths.Count);
        AssertUploadCopiesReclaimed(harness.Gateway.UploadPaths);
    }

    public enum RegisterOutcome
    {
        AllUploaded,
        AllFailed,
        Mixed,
        Declined,
    }

    private static string ProcessingFailureMessage(int count)
        => string.Format(CultureInfo.CurrentCulture, Resources.Warn_ScoreViewerRegistrationProcessingFailureFormat, count);

    private static void AssertResultWarning(UiMessageRequest request, string message)
    {
        Assert.AreEqual(MessageBoxImage.Exclamation, request.Icon);
        Assert.AreEqual(Resources.Warning, request.Caption);
        Assert.AreEqual(message, request.MessageBoxText);
    }

    private static string CreateFile(TestWorkspace workspace, string name)
    {
        string path = workspace.GetPath(name);
        File.WriteAllText(path, "#TITLE test");
        return path;
    }

    private static ScoreViewerCandidate CreateOwned(
        TestWorkspace workspace,
        string title,
        string? relativePath = null,
        byte[]? contents = null)
    {
        string path = workspace.GetPath(relativePath ?? $"{workspace.CaseId}-{title}.bms");
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException(path));
        byte[] bytes = contents ?? Encoding.UTF8.GetBytes($"#PLAYER 1\n#TITLE {title}\n");
        File.WriteAllBytes(path, bytes);
        return new ScoreViewerCandidate(ChartFileKind.Bms, Convert.ToHexStringLower(MD5.HashData(bytes)), path, title);
    }

    private static void AssertOpenedMd5(Harness harness, string md5)
    {
        ExternalShellRequest request = harness.Shell.Requests.Single();
        Assert.AreEqual(ExternalShellRequestKind.Url, request.Kind);
        Assert.AreEqual("?md5=" + md5, new Uri(request.Target).Query);
    }

    private static string GetExclusionsPath(TestWorkspace workspace) => workspace.GetPath(Path.Combine("data", "score-viewer-exclusions.tsv"));

    private static ScoreViewerRegistrationWorkflowOwner CreateOwner(
        TestWorkspace workspace,
        IScoreViewerRegistrationGateway gateway,
        IScoreViewerRegistrationInteraction interaction,
        Action<(Exception? Exception, string Message)>? warning = null,
        bool showSingleTargetConfirmation = true,
        ChartFileOperationSynchronizer? synchronizer = null)
    {
        return new ScoreViewerRegistrationWorkflowOwner(
            gateway,
            interaction,
            () => showSingleTargetConfirmation,
            (exception, message) => warning?.Invoke((exception, message)),
            synchronizer ?? new ChartFileOperationSynchronizer(),
            new ScoreViewerRegistrationCatalogue(GetExclusionsPath(workspace)));
    }

    private static ScoreViewerRegistrationPlan CreateUploadPlan(ScoreViewerMenuMode mode)
    {
        return new ScoreViewerRegistrationPlan(
            [
                ScoreViewerRegistrationItem.NeedsUpload(
                    new ScoreViewerTarget("hash", "chart.bms", "Chart"),
                    "hash")
            ],
            mode);
    }

    /// <summary>実物の表示窓口・担当・判定を記録用の窓口とゲートウェイで束ね、クリック時の処理口から通します。</summary>
    private sealed class Harness
    {
        internal Harness(
            TestWorkspace workspace, bool showSingleConfirmation = true, ChartFileOperationSynchronizer? synchronizer = null)
        {
            Owner = new ScoreViewerRegistrationWorkflowOwner(
                Gateway,
                new WpfScoreViewerRegistrationInteraction((_, _) => { }, Shell, Dialogs),
                () => showSingleConfirmation,
                (_, _) => { },
                synchronizer ?? new ChartFileOperationSynchronizer(),
                new ScoreViewerRegistrationCatalogue(GetExclusionsPath(workspace)));
            Terminal = new MainWindowScoreViewerTerminal(Owner.RunAsync);
        }

        internal RecordingGateway Gateway { get; } = new();

        internal RecordingUiDialogService Dialogs { get; } = new();

        internal RecordingExternalShellGateway Shell { get; } = new();

        internal ScoreViewerRegistrationWorkflowOwner Owner { get; }

        internal MainWindowScoreViewerTerminal Terminal { get; }

        internal Task<ScoreViewerRegistrationResult?> ClickAsync(params ScoreViewerCandidate[] candidates)
            => Terminal.RunAsync(candidates, "test");
    }

    private sealed class ThrowingNoNewInteraction(RecordingInteraction inner) : IScoreViewerRegistrationInteraction
    {
        public Task<bool> ConfirmUploadAsync(ScoreViewerRegistrationPlan plan, bool showSingleTargetConfirmation, CancellationToken cancellationToken = default)
            => inner.ConfirmUploadAsync(plan, showSingleTargetConfirmation, cancellationToken);

        public Task<bool> ConfirmDisplayedUploadAsync(int candidateCount, CancellationToken cancellationToken = default)
            => inner.ConfirmDisplayedUploadAsync(candidateCount, cancellationToken);

        public Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default)
            => inner.PresentResultAsync(result, cancellationToken);

        public Task PresentNoNewRegistrationAsync(CancellationToken cancellationToken = default) => Task.FromException(new InvalidOperationException("no new display failed"));

        public Task PresentFailureAsync(Exception exception, CancellationToken cancellationToken = default)
            => inner.PresentFailureAsync(exception, cancellationToken);

        public Task PresentBusyAsync(bool libraryBusy, CancellationToken cancellationToken = default)
            => inner.PresentBusyAsync(libraryBusy, cancellationToken);

        public Task PresentExclusionStorageWarningAsync(CancellationToken cancellationToken = default)
            => inner.PresentExclusionStorageWarningAsync(cancellationToken);

        public void OpenViewer(string url) => inner.OpenViewer(url);
    }

    private sealed class RecordingGateway : IScoreViewerRegistrationGateway
    {
        internal Func<string, bool> RegistrationStatus { get; set; } = _ => false;

        internal Func<string, ScoreViewerChartStatus>? QueryResult { get; set; }

        internal Func<string, ScoreViewerUploadResponse> UploadResult { get; set; } = _ => ScoreViewerUploadResponse.Success(string.Empty);

        internal List<string> StatusHashes { get; } = [];

        internal List<string> UploadPaths { get; } = [];

        public Task<FrozenSet<string>> GetPublicHashesAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException("This test does not request the public list.");

        public ScoreViewerChartStatus QueryStatus(string hash)
        {
            StatusHashes.Add(hash);
            return QueryResult?.Invoke(hash)
                ?? (RegistrationStatus(hash) ? ScoreViewerChartStatus.Registered : ScoreViewerChartStatus.NotFound);
        }

        public ScoreViewerUploadResponse Upload(string path)
        {
            UploadPaths.Add(path);
            return UploadResult(path);
        }
    }

    private sealed class RecordingInteraction : IScoreViewerRegistrationInteraction
    {
        internal bool ConfirmationResult { get; set; } = true;

        internal Exception? ConfirmationException { get; set; }

        internal int ConfirmationCount { get; private set; }

        internal Action<ScoreViewerRegistrationPlan>? OnConfirm { get; set; }

        internal ScoreViewerRegistrationPlan? ConfirmedPlan { get; private set; }

        internal List<bool> BusyWarnings { get; } = [];

        internal bool LastShowSingleTargetConfirmation { get; private set; }

        internal ScoreViewerRegistrationResult? PresentedResult { get; private set; }

        internal int NoNewRegistrationCount { get; private set; }

        internal int StorageWarningCount { get; private set; }

        internal Exception? PresentedFailure { get; private set; }

        internal string? OpenedUrl { get; private set; }

        public Task<bool> ConfirmUploadAsync(
            ScoreViewerRegistrationPlan plan,
            bool showSingleTargetConfirmation,
            CancellationToken cancellationToken = default)
        {
            ConfirmationCount++;
            LastShowSingleTargetConfirmation = showSingleTargetConfirmation;
            ConfirmedPlan = plan;
            OnConfirm?.Invoke(plan);
            return ConfirmationException == null
                ? Task.FromResult(ConfirmationResult)
                : Task.FromException<bool>(ConfirmationException);
        }

        public Task<bool> ConfirmDisplayedUploadAsync(int candidateCount, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This interaction is used by the right-click registration tests.");

        public Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default)
        {
            PresentedResult = result;
            return Task.CompletedTask;
        }

        public Task PresentNoNewRegistrationAsync(CancellationToken cancellationToken = default)
        {
            NoNewRegistrationCount++;
            return Task.CompletedTask;
        }

        public Task PresentFailureAsync(Exception exception, CancellationToken cancellationToken = default)
        {
            PresentedFailure = exception;
            return Task.CompletedTask;
        }

        public Task PresentBusyAsync(bool libraryBusy, CancellationToken cancellationToken = default)
        {
            BusyWarnings.Add(libraryBusy);
            return Task.CompletedTask;
        }

        public Task PresentExclusionStorageWarningAsync(CancellationToken cancellationToken = default)
        {
            StorageWarningCount++;
            return Task.CompletedTask;
        }

        public void OpenViewer(string url)
        {
            OpenedUrl = url;
        }
    }

    private sealed class RecordingUiDialogService : IUiDialogService
    {
        internal UiDialogResult ConfirmationResult { get; set; } = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes);

        internal UiDialogResult MessageResult { get; set; } = UiDialogResult.FromMessageBoxResult(MessageBoxResult.OK);

        internal List<UiConfirmationRequest> ConfirmationRequests { get; } = [];

        internal Action? OnConfirm { get; set; }

        internal List<UiMessageRequest> MessageRequests { get; } = [];

        public Task<UiDialogResult> ShowMessageAsync(UiMessageRequest request, System.Threading.CancellationToken cancellationToken = default)
        {
            MessageRequests.Add(request);
            return Task.FromResult(MessageResult);
        }

        public Task<UiDialogResult> ConfirmAsync(UiConfirmationRequest request, System.Threading.CancellationToken cancellationToken = default)
        {
            ConfirmationRequests.Add(request);
            OnConfirm?.Invoke();
            return Task.FromResult(ConfirmationResult);
        }

        public Task<UiWindowDialogResult<TResult>> ShowWindowAsync<TWindow, TResult>(UiWindowDialogRequest<TWindow, TResult> request, System.Threading.CancellationToken cancellationToken = default)
            where TWindow : Window
            => throw new NotSupportedException();

        public Task<UiFilePickerResult> PickFileAsync(UiFilePickerRequest request, System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<UiFolderPickerResult> PickFolderAsync(UiFolderPickerRequest request, System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<UiSaveFilePickerResult> PickSaveFileAsync(UiSaveFilePickerRequest request, System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<UiProgressResult> RunWithProgressAsync(UiProgressRequest request, Func<UiProgressContext, Task> operation, System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class RecordingExternalShellGateway : IExternalShellGateway
    {
        internal List<ExternalShellRequest> Requests { get; } = [];

        public void Open(ExternalShellRequest request) => Requests.Add(request);

        public ExplorerOpenResult OpenFileAndSelect(string filePath) => new();

        public ExplorerOpenResult OpenDirectory(string directoryPath) => new();

        public bool TryOpenDirectoryWithExplorerProcess(string directoryPath, out string failureReason)
        {
            failureReason = string.Empty;
            return true;
        }
    }
}
