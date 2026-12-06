using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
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
    /// <summary>未登録を確認できず、右クリックの従来動作として登録候補に含めた状態です。</summary>
    NeedsUploadAfterUnknownStatus,
    Uploaded,
    CopyFailed,
    StatusCheckFailed,
    UploadFailed,
    /// <summary>登録先がファイルサイズの超過を示し、この譜面を登録できなかった結果です。</summary>
    FileTooLarge,
    /// <summary>登録先がファイルをBMSとして認識できず、この譜面を登録できなかった結果です。</summary>
    InvalidBms,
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

    /// <summary>登録確認と送信の可否をこれから判定する行かを返します。</summary>
    internal bool IsUploadCandidate => Status is ScoreViewerRegistrationItemStatus.NeedsUpload
        or ScoreViewerRegistrationItemStatus.NeedsUploadAfterUnknownStatus;

    /// <summary>元譜面の確保、照会、送信のいずれかで処理に失敗した対象かを返します。登録先が対応できない譜面は理由別に集計します。</summary>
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

    /// <summary>登録候補を作り、明示未登録か未知応答かを後の送信判定まで保持します。</summary>
    internal static ScoreViewerRegistrationItem NeedsUpload(ScoreViewerTarget target, string hash, bool unknownStatus = false)
    {
        ScoreViewerRegistrationItemStatus status = unknownStatus
            ? ScoreViewerRegistrationItemStatus.NeedsUploadAfterUnknownStatus
            : ScoreViewerRegistrationItemStatus.NeedsUpload;
        return new ScoreViewerRegistrationItem(target, status, hash, null, null, null);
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

    /// <summary>登録先が対応できない譜面の確定結果を、今回判明した理由とともに作ります。</summary>
    internal static ScoreViewerRegistrationItem Unsupported(ScoreViewerTarget target, ScoreViewerRegistrationItemStatus status)
    {
        return new ScoreViewerRegistrationItem(target, status, target.Hash, null, null, null);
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

    /// <summary>コピーと照会を終え、確認時点の登録条件を満たす対象です。</summary>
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

    /// <summary>今回の準備・照会・送信で処理に失敗した件数です。非対応の件数は含みません。</summary>
    internal int FailureCount => Items.Count(item => item.IsFailure);

    /// <summary>今回、登録先からファイルサイズの超過を確認した件数です。</summary>
    internal int FileTooLargeCount => Items.Count(item => item.Status == ScoreViewerRegistrationItemStatus.FileTooLarge);

    /// <summary>今回、登録先からBMSとして認識されなかった件数です。</summary>
    internal int InvalidBmsCount => Items.Count(item => item.Status == ScoreViewerRegistrationItemStatus.InvalidBms);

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

/// <summary>個別照会の応答です。従来の右クリックと明示未登録だけを送る一括登録の判断に使います。</summary>
internal enum ScoreViewerChartStatus
{
    Registered,
    Private,
    NotFound,
    Unknown,
}

/// <summary>送信応答から確定した結果です。拒否理由や再照会の判断を入口間で共有します。</summary>
internal enum ScoreViewerUploadOutcome
{
    Accepted,
    FileTooLarge,
    InvalidBms,
    AlreadyInDatabase,
    Rejected,
}

/// <summary>送信結果、ビューアを開くMD5、失敗の診断に使うサーバーの応答を保持します。</summary>
internal sealed class ScoreViewerUploadResponse
{
    private ScoreViewerUploadResponse(ScoreViewerUploadOutcome outcome, string hash, string status)
    {
        Outcome = outcome;
        Hash = hash;
        Status = status;
    }

    /// <summary>HTTPコードと必要な応答情報から確定した結果です。</summary>
    internal ScoreViewerUploadOutcome Outcome { get; }

    internal bool Accepted => Outcome == ScoreViewerUploadOutcome.Accepted;

    internal string Hash { get; }

    internal string Status { get; }

    internal static ScoreViewerUploadResponse Success(string hash)
    {
        return new ScoreViewerUploadResponse(ScoreViewerUploadOutcome.Accepted, hash, status: "OK");
    }

    /// <summary>送信を拒否した応答と、確認できた拒否理由を保持します。</summary>
    internal static ScoreViewerUploadResponse Rejected(string status, ScoreViewerUploadOutcome outcome = ScoreViewerUploadOutcome.Rejected)
    {
        return new ScoreViewerUploadResponse(outcome, hash: null, status);
    }
}

/// <summary>譜面ビューアの公開一覧・個別照会・ファイル送信の通信境界です。</summary>
internal interface IScoreViewerRegistrationGateway
{
    /// <summary>公開一覧のMD5を取得します。</summary>
    Task<FrozenSet<string>> GetPublicHashesAsync(CancellationToken cancellationToken);

    /// <summary>コピー時に照合したMD5を個別に照会します。</summary>
    ScoreViewerChartStatus QueryStatus(string hash);

    /// <summary>登録用のコピーを送信し、応答を分類します。</summary>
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

    /// <summary>コピーできた表示譜面の候補件数を、個別照会の前に一回確認します。</summary>
    /// <param name="candidateCount">コピーできた異なるMD5の候補件数。1件以上です。</param>
    /// <param name="cancellationToken">終了時に、未表示の確認を取り消すためのトークン。</param>
    /// <returns>登録を進めるなら true。</returns>
    Task<bool> ConfirmDisplayedUploadAsync(int candidateCount, CancellationToken cancellationToken = default);

    /// <summary>確定した登録成功と失敗を通知し、終了時は未表示の通知を取り消します。</summary>
    Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default);

    /// <summary>登録する操作で、新しく登録する譜面がなかったことを一回だけ通知します。</summary>
    Task PresentNoNewRegistrationAsync(CancellationToken cancellationToken = default);

    /// <summary>操作全体が続行できなかったことを通知します。</summary>
    Task PresentFailureAsync(Exception exception, CancellationToken cancellationToken = default);

    /// <summary>受付の競合を一回通知します。共通の受付の競合では <paramref name="libraryBusy"/> を true にします。</summary>
    Task PresentBusyAsync(bool libraryBusy, CancellationToken cancellationToken = default);

    /// <summary>この操作の永続除外の読込みまたは保存に失敗したことを一回通知します。</summary>
    Task PresentExclusionStorageWarningAsync(CancellationToken cancellationToken = default);

    void OpenViewer(string url);
}

/// <summary>共通のHTTP窓口を通じて、譜面ビューアの応答を分類します。</summary>
internal sealed class AppScoreViewerRegistrationGateway : IScoreViewerRegistrationGateway
{
    private const string ScoreUrl = "https://bms-score-viewer-backend.sayakaisbaka.workers.dev/bms/score/";
    private static readonly Uri PublicQueryUrl = new(ScoreUrl + "query");
    private static readonly Uri RegisterUrl = new(ScoreUrl + "register");
    private readonly AppHttpClient client;

    /// <summary>既定で共通HTTP窓口を使います。テストでは同じ要求生成をローカルで観測できます。</summary>
    internal AppScoreViewerRegistrationGateway(AppHttpClient client = null)
    {
        this.client = client ?? AppHttpClient.Shared;
    }

    /// <inheritdoc/>
    public async Task<FrozenSet<string>> GetPublicHashesAsync(CancellationToken cancellationToken)
    {
        string json = await client.GetStringAsync(PublicQueryUrl, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        using JsonTextReader reader = CreateReader(json);
        if (!reader.Read() || reader.TokenType != JsonToken.StartArray)
        {
            throw new FormatException("The Score Viewer public list must be an array.");
        }

        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read() && reader.TokenType == JsonToken.StartObject)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chart = JObject.Load(reader);
            JToken token = chart["md5"];
            if (token?.Type != JTokenType.String || !RightClickActionSettingsSerializer.IsValidMd5(token.Value<string>()))
            {
                throw new FormatException("The Score Viewer public list contains an invalid MD5.");
            }
            hashes.Add(token.Value<string>());
        }
        if (reader.TokenType != JsonToken.EndArray || reader.Read())
        {
            throw new FormatException("The Score Viewer public list contains invalid JSON.");
        }
        return hashes.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public ScoreViewerChartStatus QueryStatus(string hash)
    {
        string json = client.GetString(new Uri(ScoreUrl + "status?md5=" + hash.ToLowerInvariant()), Encoding.UTF8);
        return ParseRegistrationStatusResponse(json);
    }

    /// <inheritdoc/>
    public ScoreViewerUploadResponse Upload(string path)
    {
        try
        {
            string json = client.PostFile(
                RegisterUrl,
                path,
                responseEncoding: Encoding.UTF8,
                headers: new Dictionary<string, string> { { "Accept", "application/json" } },
                logErrorResponseBody: true);
            return ParseUploadResponse(json);
        }
        catch (AppHttpRequestException ex) when (ClassifyRejection(ex) is ScoreViewerUploadResponse response)
        {
            return response;
        }
    }

    /// <summary>HTTP成功応答のステータスを解釈します。登録済み応答のJSONの真偽値が真のときだけ非公開と確定します。</summary>
    internal static ScoreViewerChartStatus ParseRegistrationStatusResponse(string json)
    {
        JObject response = ParseJsonObject(json);
        if (!response.TryGetValue("status", out JToken token))
        {
            throw new FormatException("Required JSON property is missing: status");
        }
        if (token.Type is not (JTokenType.String or JTokenType.Null))
        {
            throw new FormatException("JSON property must be a string or null: status");
        }

        switch (token.Value<string>())
        {
            case "OK":
                return response["private"] is { Type: JTokenType.Boolean } visibility && visibility.Value<bool>()
                    ? ScoreViewerChartStatus.Private
                    : ScoreViewerChartStatus.Registered;
            case "Not found":
                return ScoreViewerChartStatus.NotFound;
            default:
                return ScoreViewerChartStatus.Unknown;
        }
    }

    internal static ScoreViewerUploadResponse ParseUploadResponse(string json)
    {
        JObject response = ParseJsonObject(json);
        string status = ReadResponseString(response, "status");
        return status == "OK"
            ? ScoreViewerUploadResponse.Success(ReadResponseString(response, "md5"))
            : ScoreViewerUploadResponse.Rejected(status);
    }

    private static ScoreViewerUploadResponse ClassifyRejection(AppHttpRequestException exception)
    {
        if (exception.StatusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            // 登録先の手前で拒否された場合も413が返るため、本文には依存しない。
            return exception.HasRetryAfter ? null : ScoreViewerUploadResponse.Rejected("File too large", ScoreViewerUploadOutcome.FileTooLarge);
        }
        if (exception.StatusCode != HttpStatusCode.BadRequest)
        {
            return null;
        }

        try
        {
            JToken token = ParseJsonObject(exception.ResponseBody)["status"];
            if (token?.Type != JTokenType.String)
            {
                return null;
            }
            string status = token.Value<string>();
            return status switch
            {
                "Uploaded file is not a BMS" => ScoreViewerUploadResponse.Rejected(status, ScoreViewerUploadOutcome.InvalidBms),
                "Chart already in database" => ScoreViewerUploadResponse.Rejected(status, ScoreViewerUploadOutcome.AlreadyInDatabase),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }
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
        using JsonTextReader reader = CreateReader(json);
        var token = JToken.ReadFrom(reader);
        if (reader.Read())
        {
            throw new JsonReaderException("JSON document contains trailing content.");
        }
        return token as JObject ?? throw new FormatException("JSON document must be an object.");
    }

    private static JsonTextReader CreateReader(string json) => new(new System.IO.StringReader(json ?? string.Empty))
    {
        DateParseHandling = DateParseHandling.None
    };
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

    /// <inheritdoc/>
    public Task<bool> ConfirmUploadAsync(
        ScoreViewerRegistrationPlan plan,
        bool showSingleTargetConfirmation,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }
        if (plan == null || !plan.HasUploadCandidates)
        {
            return Task.FromResult(true);
        }
        if (plan.Mode == ScoreViewerMenuMode.Open && !showSingleTargetConfirmation)
        {
            return Task.FromResult(true);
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
        return ConfirmAsync(message, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<bool> ConfirmDisplayedUploadAsync(int candidateCount, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(false);
        }
        return ConfirmAsync(string.Format(
            CultureInfo.CurrentCulture,
            Properties.Resources.Msg_RegisterDisplayedScoreViewerCandidates,
            candidateCount), cancellationToken);
    }

    private async Task<bool> ConfirmAsync(string message, CancellationToken cancellationToken)
    {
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

    /// <inheritdoc/>
    public async Task PresentResultAsync(ScoreViewerRegistrationResult result, CancellationToken cancellationToken = default)
    {
        if (result == null) { return; }

        if (result.HasUploadedRegistration)
        {
            await ShowMessageAsync(
                BeMusicSeeker.Properties.Resources.Msg_success_register_chart,
                BeMusicSeeker.Properties.Resources.Information,
                MessageBoxImage.Asterisk,
                "Score Viewer registration success notification",
                cancellationToken);
        }
        int fileTooLarge = result.FileTooLargeCount;
        int invalidBms = result.InvalidBmsCount;
        int failures = result.FailureCount;
        if (fileTooLarge + invalidBms + failures == 0) { return; }

        var paragraphs = new List<string>();
        if (fileTooLarge + invalidBms > 0)
        {
            var reasons = new List<string> { string.Format(Resources.Warn_ScoreViewerRegistrationUnsupportedFormat, fileTooLarge + invalidBms) };
            if (fileTooLarge > 0)
            {
                reasons.Add(string.Format(Resources.Warn_ScoreViewerRegistrationFileTooLargeFormat, fileTooLarge));
            }
            if (invalidBms > 0)
            {
                reasons.Add(string.Format(Resources.Warn_ScoreViewerRegistrationInvalidBmsFormat, invalidBms));
            }
            paragraphs.Add(string.Join(Environment.NewLine, reasons));
        }
        if (failures > 0)
        {
            paragraphs.Add(string.Format(Resources.Warn_ScoreViewerRegistrationProcessingFailureFormat, failures));
        }
        await ShowMessageAsync(
            string.Join(Environment.NewLine + Environment.NewLine, paragraphs),
            Resources.Warning,
            MessageBoxImage.Exclamation,
            "Score Viewer registration result warning",
            cancellationToken);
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

    /// <inheritdoc/>
    public Task PresentExclusionStorageWarningAsync(CancellationToken cancellationToken = default)
    {
        return ShowMessageAsync(
            Properties.Resources.Warn_ScoreViewerExclusionStorage,
            Properties.Resources.Warning,
            MessageBoxImage.Exclamation,
            "Score Viewer exclusion storage notification",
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
