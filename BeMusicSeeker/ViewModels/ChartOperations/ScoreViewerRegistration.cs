using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views.Dialogs;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Ribbit.Net;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

internal enum ScoreViewerRegistrationItemStatus
{
    HashOnly,
    AlreadyRegistered,
    NeedsUpload,
    Uploaded,
    CopyFailed,
    StatusCheckFailed,
    UploadFailed,
    UploadDeclined,
}

internal sealed class ScoreViewerRegistrationItem
{
    private ScoreViewerRegistrationItem(
        ScoreViewerTarget target,
        ScoreViewerRegistrationItemStatus status,
        string hash,
        string viewUrl,
        string failureMessage,
        Exception exception)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Status = status;
        Hash = hash ?? string.Empty;
        ViewUrl = viewUrl;
        FailureMessage = failureMessage;
        Exception = exception;
    }

    internal ScoreViewerTarget Target { get; }

    internal ScoreViewerRegistrationItemStatus Status { get; }

    internal string Hash { get; }

    internal string ViewUrl { get; }

    internal string FailureMessage { get; }

    internal Exception Exception { get; }

    internal bool IsUploadCandidate => Status == ScoreViewerRegistrationItemStatus.NeedsUpload;

    /// <summary>元譜面の確保、照会、送信のいずれかで処理を完了できなかった対象かを返します。</summary>
    internal bool IsFailure => Status is ScoreViewerRegistrationItemStatus.CopyFailed
        or ScoreViewerRegistrationItemStatus.StatusCheckFailed
        or ScoreViewerRegistrationItemStatus.UploadFailed;

    internal bool IsUploaded => Status == ScoreViewerRegistrationItemStatus.Uploaded;

    internal bool IsUploadDeclined => Status == ScoreViewerRegistrationItemStatus.UploadDeclined;

    internal static ScoreViewerRegistrationItem HashOnly(ScoreViewerTarget target, string hash, string viewUrl)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.HashOnly, hash, viewUrl, null, null);
    }

    internal static ScoreViewerRegistrationItem AlreadyRegistered(ScoreViewerTarget target, string hash, string viewUrl)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.AlreadyRegistered, hash, viewUrl, null, null);
    }

    internal static ScoreViewerRegistrationItem NeedsUpload(ScoreViewerTarget target, string hash)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.NeedsUpload, hash, null, null, null);
    }

    internal static ScoreViewerRegistrationItem Uploaded(ScoreViewerTarget target, string hash, string viewUrl)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.Uploaded, hash, viewUrl, null, null);
    }

    internal static ScoreViewerRegistrationItem StatusCheckFailed(ScoreViewerTarget target, string hash, Exception exception)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.StatusCheckFailed, hash, null, exception?.Message, exception);
    }

    /// <summary>元譜面の確保またはMD5照合に失敗した結果を作ります。</summary>
    internal static ScoreViewerRegistrationItem CopyFailed(ScoreViewerTarget target, Exception exception)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.CopyFailed, target.Hash, null, exception.Message, exception);
    }

    internal static ScoreViewerRegistrationItem UploadFailed(ScoreViewerTarget target, string hash, string failureMessage, Exception exception = null)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.UploadFailed, hash, null, failureMessage, exception);
    }

    internal static ScoreViewerRegistrationItem UploadDeclined(ScoreViewerTarget target, string hash)
    {
        return new ScoreViewerRegistrationItem(target, ScoreViewerRegistrationItemStatus.UploadDeclined, hash, null, null, null);
    }
}

/// <summary>照会を終えた対象と、それを開く操作・登録する操作のどちらとして処理するかを保持します。</summary>
internal sealed class ScoreViewerRegistrationPlan
{
    internal ScoreViewerRegistrationPlan(IReadOnlyList<ScoreViewerRegistrationItem> items, ScoreViewerMenuMode mode)
    {
        if (mode == ScoreViewerMenuMode.Hidden)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "A plan requires the open or register mode.");
        }
        Items = items ?? [];
        UploadCandidates = [.. Items.Where(item => item.IsUploadCandidate)];
        Mode = mode;
    }

    internal IReadOnlyList<ScoreViewerRegistrationItem> Items { get; }

    /// <summary>開く操作か登録する操作かです。確認の文言と省略の可否はこれで決まります。</summary>
    internal ScoreViewerMenuMode Mode { get; }

    /// <summary>コピーと照会に成功し、サーバーに未登録の対象です。</summary>
    internal IReadOnlyList<ScoreViewerRegistrationItem> UploadCandidates { get; }

    internal int UploadCandidateCount => UploadCandidates.Count;

    internal bool HasUploadCandidates => UploadCandidateCount > 0;
}

internal sealed class ScoreViewerRegistrationResult
{
    /// <summary>確定済みの対象別の結果と、操作を中断したかどうかを保持します。</summary>
    internal ScoreViewerRegistrationResult(IReadOnlyList<ScoreViewerRegistrationItem> items, bool wasCancelled = false)
    {
        Items = items ?? [];
        WasCancelled = wasCancelled;
    }

    internal IReadOnlyList<ScoreViewerRegistrationItem> Items { get; }

    /// <summary>中断された操作かを返します。中断した時点までの確定結果は <see cref="Items"/> に残ります。</summary>
    internal bool WasCancelled { get; }

    internal string LastViewUrl => Items.LastOrDefault(item => !string.IsNullOrWhiteSpace(item.ViewUrl))?.ViewUrl;

    internal int UploadedCount => Items.Count(item => item.IsUploaded);

    internal int FailureCount => Items.Count(item => item.IsFailure);

    internal int UploadDeclinedCount => Items.Count(item => item.IsUploadDeclined);

    internal bool HasUploadedRegistration => UploadedCount > 0;

    internal bool HasFailures => FailureCount > 0;

    internal bool HasUploadDeclined => UploadDeclinedCount > 0;

    /// <summary>
    /// 中断せず、全件が登録済みだった場合の通知が必要かを返します。
    /// </summary>
    internal bool HasNoNewRegistration => !WasCancelled && Items.Count > 0
        && Items.All(item => item.Status == ScoreViewerRegistrationItemStatus.AlreadyRegistered);
}

internal sealed class ScoreViewerUploadResponse
{
    private ScoreViewerUploadResponse(bool accepted, string hash, string status)
    {
        Accepted = accepted;
        Hash = hash;
        Status = status;
    }

    internal bool Accepted { get; }

    internal string Hash { get; }

    internal string Status { get; }

    internal static ScoreViewerUploadResponse Success(string hash)
    {
        return new ScoreViewerUploadResponse(accepted: true, hash, status: "OK");
    }

    internal static ScoreViewerUploadResponse Rejected(string status)
    {
        return new ScoreViewerUploadResponse(accepted: false, hash: null, status);
    }
}

internal interface IScoreViewerRegistrationGateway
{
    bool IsRegistered(string hash);

    ScoreViewerUploadResponse Upload(string path);
}

internal interface IScoreViewerRegistrationInteraction
{
    /// <summary>
    /// 新しく登録する対象があるときだけ確認します。確認の文言と省略の可否は <see cref="ScoreViewerRegistrationPlan.Mode"/> で決まります。
    /// </summary>
    /// <param name="plan">照会を終えた対象。</param>
    /// <param name="showSingleTargetConfirmation">設定の「1件用の確認を表示する」。開く操作だけに適用します。</param>
    /// <param name="cancellationToken">終了時に、未表示の確認を取り消すためのトークン。</param>
    /// <returns>登録を進めるなら true。</returns>
    Task<bool> ConfirmUploadAsync(ScoreViewerRegistrationPlan plan, bool showSingleTargetConfirmation, CancellationToken cancellationToken = default);

    /// <summary>確定した登録成功と失敗を通知し、終了時は未表示の通知を取り消します。</summary>
    Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default);

    /// <summary>登録する操作で、新しく登録する譜面がなかったことを一回だけ通知します。</summary>
    Task PresentNoNewRegistrationAsync(CancellationToken cancellationToken = default);

    /// <summary>操作全体が続行できなかったことを通知します。</summary>
    Task PresentFailureAsync(Exception exception, CancellationToken cancellationToken = default);

    /// <summary>受付の競合を一回通知します。共通の受付の競合では <paramref name="libraryBusy"/> を true にします。</summary>
    Task PresentBusyAsync(bool libraryBusy, CancellationToken cancellationToken = default);

    void OpenViewer(string url);
}

internal sealed class AppScoreViewerRegistrationGateway : IScoreViewerRegistrationGateway
{
    private static readonly Uri RegisterUrl = new("https://bms-score-viewer-backend.sayakaisbaka.workers.dev/bms/score/register");
    private const string StatusUrl = "https://bms-score-viewer-backend.sayakaisbaka.workers.dev/bms/score/status?md5=";

    public bool IsRegistered(string hash)
    {
        string json = AppHttpClient.Shared.GetString(new Uri(StatusUrl + hash), Encoding.UTF8);
        return ParseRegistrationStatusResponse(json);
    }

    public ScoreViewerUploadResponse Upload(string path)
    {
        string json = AppHttpClient.Shared.PostFile(
            RegisterUrl,
            path,
            responseEncoding: Encoding.UTF8,
            headers: new Dictionary<string, string> { { "Accept", "application/json" } },
            logErrorResponseBody: true);
        return ParseUploadResponse(json);
    }

    internal static bool ParseRegistrationStatusResponse(string json)
    {
        JObject response = ParseJsonObject(json);
        if (!response.TryGetValue("status", out JToken token))
        {
            throw new FormatException("Required JSON property is missing: status");
        }
        return token.Type switch
        {
            JTokenType.Null => false,
            JTokenType.String => token.Value<string>() == "OK",
            _ => throw new FormatException("JSON property must be a string or null: status")
        };
    }

    internal static ScoreViewerUploadResponse ParseUploadResponse(string json)
    {
        JObject response = ParseJsonObject(json);
        string status = ReadResponseString(response, "status");
        return status == "OK"
            ? ScoreViewerUploadResponse.Success(ReadResponseString(response, "md5"))
            : ScoreViewerUploadResponse.Rejected(status);
    }

    private static string ReadResponseString(JObject response, string propertyName)
    {
        if (!response.TryGetValue(propertyName, out JToken token))
        {
            throw new FormatException("Required JSON property is missing: " + propertyName);
        }
        return Convert.ToString(
                   token.Type == JTokenType.Null ? null : token.ToObject<object>(),
                   CultureInfo.InvariantCulture)
               ?? string.Empty;
    }

    private static JObject ParseJsonObject(string json)
    {
        using var reader = new JsonTextReader(new System.IO.StringReader(json ?? string.Empty))
        {
            DateParseHandling = DateParseHandling.None
        };
        var token = JToken.ReadFrom(reader);
        if (reader.Read())
        {
            throw new JsonReaderException("JSON document contains trailing content.");
        }
        return token as JObject ?? throw new FormatException("JSON document must be an object.");
    }
}

internal sealed class WpfScoreViewerRegistrationInteraction : IScoreViewerRegistrationInteraction
{
    private readonly Action<Exception, string> warningLog;

    private readonly IExternalShellGateway externalShellGateway;

    private readonly IUiDialogService dialogs;

    /// <summary>
    /// WPF の Score Viewer 登録 interaction を初期化します。
    /// </summary>
    /// <param name="warningLog">表示や外部 shell の失敗を記録する logger。</param>
    /// <param name="externalShellGateway">登録後の viewer URL を開く shell 境界。</param>
    /// <param name="dialogs">confirmation と結果通知を表示する dialog 境界。</param>
    internal WpfScoreViewerRegistrationInteraction(
        Action<Exception, string> warningLog,
        IExternalShellGateway externalShellGateway,
        IUiDialogService dialogs)
    {
        this.warningLog = warningLog ?? throw new ArgumentNullException(nameof(warningLog));
        this.externalShellGateway = externalShellGateway
            ?? throw new ArgumentNullException(nameof(externalShellGateway));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
    }

    public async Task<bool> ConfirmUploadAsync(
        ScoreViewerRegistrationPlan plan,
        bool showSingleTargetConfirmation,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        if (plan == null || !plan.HasUploadCandidates)
        {
            return true;
        }
        if (plan.Mode == ScoreViewerMenuMode.Open && !showSingleTargetConfirmation)
        {
            return true;
        }
        string message;
        if (plan.Mode == ScoreViewerMenuMode.Register)
        {
            message = BeMusicSeeker.Properties.Resources.Msg_register_chart
                + Environment.NewLine
                + Environment.NewLine
                + plan.UploadCandidateCount
                + " "
                + BeMusicSeeker.Properties.Resources.Num_chart;
        }
        else
        {
            ScoreViewerRegistrationItem item = plan.UploadCandidates[0];
            message = BeMusicSeeker.Properties.Resources.Msg_show_chart
                + Environment.NewLine
                + Environment.NewLine
                + (item.Target.Title ?? string.Empty)
                + Environment.NewLine
                + "MD5: "
                + item.Hash
                + Environment.NewLine
                + Environment.NewLine
                + "("
                + BeMusicSeeker.Properties.Resources.Msg_hide_message
                + ")";
        }
        UiDialogResult result = await dialogs.ConfirmAsync(new UiConfirmationRequest(
            message,
            BeMusicSeeker.Properties.Resources.Confirm,
            MessageBoxButton.YesNo,
            MessageBoxImage.Asterisk), cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        return result.Status switch
        {
            UiDialogStatus.Accepted => true,
            UiDialogStatus.Rejected or UiDialogStatus.CancelledByUser => false,
            UiDialogStatus.ClosedByUser => result.IsPositive,
            UiDialogStatus.Failed => throw new InvalidOperationException(
                "Score Viewer registration confirmation dialog failed: "
                + (result.Exception?.Message ?? result.Status.ToString()),
                result.Exception),
            _ => throw new InvalidOperationException("Score Viewer registration confirmation dialog was not shown: " + result.Status),
        };
    }

    public async Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default)
    {
        if (result?.HasUploadedRegistration == true)
        {
            await ShowMessageAsync(
                BeMusicSeeker.Properties.Resources.Msg_success_register_chart,
                BeMusicSeeker.Properties.Resources.Information,
                MessageBoxImage.Asterisk,
                "Score Viewer registration success notification",
                cancellationToken);
        }
        if (result?.HasFailures == true)
        {
            await ShowMessageAsync(
                BeMusicSeeker.Properties.Resources.Error_ScoreViewerRegistrationPartialFailure,
                BeMusicSeeker.Properties.Resources.Error,
                MessageBoxImage.Exclamation,
                "Score Viewer registration partial failure notification",
                cancellationToken);
        }
    }

    public Task PresentNoNewRegistrationAsync(CancellationToken cancellationToken = default)
    {
        return ShowMessageAsync(
            BeMusicSeeker.Properties.Resources.Msg_score_viewer_no_new_registration,
            BeMusicSeeker.Properties.Resources.Information,
            MessageBoxImage.Asterisk,
            "Score Viewer registration no new registration notification",
            cancellationToken);
    }

    public Task PresentFailureAsync(Exception exception, CancellationToken cancellationToken = default)
    {
        return ShowMessageAsync(
            string.Format(BeMusicSeeker.Properties.Resources.Error_ScoreViewerRegistrationFailedFormat, exception?.Message),
            BeMusicSeeker.Properties.Resources.Error,
            MessageBoxImage.Hand,
            "Score Viewer registration failure notification",
            cancellationToken);
    }

    public Task PresentBusyAsync(bool libraryBusy, CancellationToken cancellationToken = default)
    {
        return ShowMessageAsync(
            libraryBusy ? Properties.Resources.Warn_LibraryOperationBusy : Properties.Resources.Warn_ScoreViewerRegistrationBusy,
            Properties.Resources.Warning,
            MessageBoxImage.Exclamation,
            "Score Viewer registration busy notification",
            cancellationToken);
    }

    public void OpenViewer(string url)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(url))
            {
                externalShellGateway.Open(ExternalShellRequest.OpenUrl(url));
            }
        }
        catch (Exception ex)
        {
            warningLog(ex, "score_viewer_open_failed url=" + (url ?? string.Empty));
        }
    }

    private async Task ShowMessageAsync(
        string message,
        string caption,
        MessageBoxImage icon,
        string routeName,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        UiDialogResult result = await dialogs.ShowMessageAsync(new UiMessageRequest(
            message,
            caption,
            MessageBoxButton.OK,
            icon,
            MessageBoxResult.OK), cancellationToken);
        if (result.Status is not (UiDialogStatus.Accepted or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser)
            && !cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                routeName + " failed: " + (result.Exception?.Message ?? result.Status.ToString()),
                result.Exception);
        }
    }
}
