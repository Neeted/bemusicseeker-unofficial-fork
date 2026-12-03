using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 変更結果の bounded terminal と、model が蓄積した OK-only 情報通知の表示を担当します。
/// terminal は操作の受付解放後に呼び、情報通知は操作の収集先から受付の解放後に非同期に渡します。
/// いずれも表示失敗を確定済み mutation の成否へ混ぜません。
/// </summary>
internal static class FileDbMutationReport
{
    private const int MaximumMessageLength = 4096;
    private const int ConflictOperationLimit = 160;
    private const int ConflictDetailPathLimit = 72;
    private const int ConflictRecoveryPathLimit = 96;
    private const int ConflictErrorLimit = 160;
    private const int ConflictGuidanceLimit = 512;

    /// <summary>取り込みの確定境界と未実行対象、複数の終端原因を一回の表示へ集約します。</summary>
    internal static UiMessageRequest CreatePackageInstall(string operation, PackageInstallCommandResult command,
        Exception failure = null, CultureInfo culture = null)
    {
        if (command == null) { return null; }
        LibraryMutationSessionReceipt[] sessions = command.SessionReceipts.ToArray();
        if (sessions.Length == 1 && command.UnprocessedPackages.Count == 0
            && command.WorkflowFailures.Count == 0 && command.InputCleanupFailures.Count == 0
            && command.CollectionPendingRecoveryPaths.Count == 0)
        { return Create(operation, command.SessionReceipt, failure ?? command.EstimationFailure, culture); }
        string Localized(string key) => Resources.ResourceManager.GetString(key, culture ?? Resources.Culture);
        string Format(string key, params object[] values) => string.Format(culture ?? CultureInfo.CurrentCulture, Localized(key), values);
        bool hasError = command.HasRequiredFailure || failure != null;
        if (!hasError && !command.CompletedWithCleanupFailure && command.DestinationTypeConflicts.Count == 0
            && command.UnprocessedPackages.Count == 0 && command.CollectionPendingRecoveryPaths.Count == 0) { return null; }
        List<string> lines =
        [
            Format(nameof(Resources.FileDbMutationReport_Operation), Limit(operation, 240)),
            Format(nameof(Resources.LibraryMutationSessionReport_Counts),
                sessions.Sum(session => session.ConfirmedChangeCount),
                sessions.Where(session => session.DurableCommit).Sum(session => session.ConfirmedChangeCount),
                sessions.Sum(session => (session.DurableCommit ? 0 : session.ConfirmedChangeCount)
                    + (session.FailedTarget == null ? 0 : 1) + session.ItemFailures.Count(item => !item.IsDestinationTypeConflictRefusal)),
                sessions.Sum(session => (session.ApplyFailure == null ? 0 : 1) + (session.FinalizationFailure == null ? 0 : 1)),
                sessions.Count(session => session.CleanupFailure != null) + command.InputCleanupFailures.Count,
                sessions.Sum(session => session.UnprocessedTargets.Count) + command.UnprocessedPackages.Count)
        ];
        if (command.UnprocessedPackages.Count > 0)
        { lines.Add(Format(nameof(Resources.PackageInstallReport_Unprocessed), command.UnprocessedPackages.Count)); }
        foreach (PackageInstallInputCleanupFailure cleanup in command.InputCleanupFailures.Take(3))
        { lines.Add(Format(nameof(Resources.PackageInstallReport_InputCleanupFailure), Limit(cleanup.Path, 240))); }
        foreach (LibraryMutationSessionReceipt session in sessions.Where(session => session.DestinationTypeConflicts.Count > 0))
        { lines.Add(Create(operation, session, culture: culture).MessageBoxText); }
        IEnumerable<Exception> errors = sessions.SelectMany(session => new[]
            { session.PhysicalFailure, session.ApplyFailure, session.FinalizationFailure, session.CleanupFailure }
                .Concat(session.ItemFailures.Select(item => item.Failure)))
            .Concat(command.WorkflowFailures).Concat(command.InputCleanupFailures.Select(cleanup => cleanup.Failure))
            .Append(command.EstimationFailure).Append(failure)
            .Where(error => error != null)
            .SelectMany(error => error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.AsEnumerable() : new[] { error })
            .Distinct();
        foreach (Exception error in errors.Take(5))
        { lines.Add(Format(nameof(Resources.FileDbMutationReport_Error), Limit(error.Message, 300))); }
        bool HasSessionFailure(LibraryMutationSessionReceipt session) => session.HasRequiredFailure || session.CleanupFailure != null;
        string[] paths = sessions.Where(HasSessionFailure).SelectMany(session => session.CandidatePaths)
            .Concat(command.CollectionPendingRecoveryPaths)
            .Concat(sessions.Where(session => !HasSessionFailure(session)).SelectMany(session => session.CandidatePaths))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).Select(path => Limit(path, 240)).ToArray();
        if (paths.Length > 0) { lines.Add(Localized(nameof(Resources.FileDbMutationReport_CandidatePaths))); lines.AddRange(paths); }
        string body = Limit(string.Join(Environment.NewLine, lines), MaximumMessageLength - 1026)
            + Environment.NewLine + Limit(Localized(nameof(Resources.FileDbMutationReport_Guidance)), 1024);
        return hasError ? UiMessageRequest.CreateError(body, Localized(nameof(Resources.FileDbMutationReport_Title)))
            : UiMessageRequest.CreateWarning(body, Localized(nameof(Resources.FileDbMutationReport_Title)));
    }

    /// <summary>全受付と入力回収の後、一操作の集約結果を一回だけ表示します。表示の失敗は変更事実へ混ぜません。</summary>
    internal static async Task ShowPackageInstallAsync(IUiDialogService dialogs, string operation, PackageInstallCommandResult command, Exception failure = null)
    {
        try
        {
            UiMessageRequest request = CreatePackageInstall(operation, command, failure);
            if (request == null) { return; }
            LogSessionDetails(operation, command.SessionReceipt, stage: "import");
            if (command.CollectionPendingReceipt != null)
            { LogSessionDetails(operation, command.CollectionPendingReceipt, stage: "collection_pending"); }
            if (command.EstimatedInstallReceipt != null)
            { LogSessionDetails(operation, command.EstimatedInstallReceipt, stage: "estimated_install"); }
            foreach (Exception workflowFailure in command.WorkflowFailures)
            {
                LogBestEffort(() => NLogWrapper.FileLogger?.Warn(workflowFailure,
                    "package_install_workflow_failure operation=" + operation));
            }
            if (command.EstimationFailure != null)
            {
                LogBestEffort(() => NLogWrapper.FileLogger?.Warn(command.EstimationFailure,
                    "package_install_estimation_failure operation=" + operation));
            }
            foreach (PackageInstallInputCleanupFailure cleanup in command.InputCleanupFailures)
            {
                LogBestEffort(() => NLogWrapper.FileLogger?.Warn(cleanup.Failure,
                    "package_install_input_cleanup_failure operation=" + operation + " path=" + cleanup.Path));
            }
            foreach (ChartPackage package in command.UnprocessedPackages)
            {
                LogBestEffort(() => NLogWrapper.FileLogger?.Warn(
                    "package_install_unprocessed operation=" + operation + " path=" + package.path));
            }
            LogBestEffort(() => NLogWrapper.FileLogger?.Warn(failure,
                "package_install_report operation=" + operation
                + " workflowFailures=" + command.WorkflowFailures.Count + " inputCleanupFailures=" + command.InputCleanupFailures.Count
                + " unprocessed=" + command.UnprocessedPackages.Count));
            UiDialogRoute.ThrowIfNotShown(await dialogs.ShowMessageAsync(request).ConfigureAwait(false), "Package install report");
        }
        catch (Exception exception) { LogNotificationFailure(exception); }
    }

    /// <summary>収集の受付解放後、終了中などで通知できない場合も、保持した復旧先の全件を記録します。</summary>
    internal static void LogCollectionRecoveryPaths(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            LogBestEffort(() => NLogWrapper.FileLogger?.Warn("playlist_collection_recovery_candidate path=" + path));
        }
    }

    /// <summary>
    /// 一つの session の confirmed / failed / unprocessed facts から bounded terminal を作成します。
    /// 操作別の表示を選択しても per-item durable receipt は生成しません。
    /// </summary>
    /// <param name="operation">Localized operation label.</param>
    /// <param name="session">The immutable session terminal facts.</param>
    /// <param name="failure">An outer workflow failure not already retained by the session.</param>
    /// <param name="culture">Optional report culture.</param>
    /// <param name="mergeOperation">型衝突の表示に既存のマージ専用リソースを使用するかどうか。</param>
    internal static UiMessageRequest Create(
        string operation,
        LibraryMutationSessionReceipt session,
        Exception failure = null,
        CultureInfo culture = null,
        bool mergeOperation = false)
    {
        if (session == null)
        {
            return null;
        }

        string Localized(string key) => Resources.ResourceManager.GetString(key, culture ?? Resources.Culture);
        string Format(string key, params object[] values) => string.Format(
            culture ?? CultureInfo.CurrentCulture,
            Localized(key),
            values);

        if (failure != null && (ReferenceEquals(failure, session.PhysicalFailure)
            || ReferenceEquals(failure, session.ApplyFailure)
            || ReferenceEquals(failure, session.FinalizationFailure)
            || ReferenceEquals(failure, session.CleanupFailure)
            || session.ItemFailures.Any(item => ReferenceEquals(failure, item.Failure))))
        {
            failure = null;
        }

        bool hasError = session.HasRequiredFailure || failure != null;
        bool hasCleanupFailure = session.CleanupFailure != null;
        IReadOnlyList<FileDbMutationDestinationTypeConflict> destinationTypeConflicts =
            session.DestinationTypeConflicts;
        if (destinationTypeConflicts.Count > 0)
        {
            bool hasNonConflictFailure = hasError;
            (LibraryMutationSessionItemFailure Item, FileDbMutationDestinationTypeConflict Conflict)[] conflictDetails = session.ItemFailures
                .SelectMany(item => item.DestinationTypeConflicts
                    .Select(conflict => (Item: item, Conflict: conflict)))
                .GroupBy(item => string.Join("\u001f",
                    item.Conflict.SourcePath,
                    item.Conflict.DestinationPath,
                    item.Conflict.ExpectedIsDirectory,
                    item.Conflict.ExistingIsDirectory), StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();
            var conflictLines = new List<string>
            {
                Format(nameof(Resources.FileDbMutationReport_Operation), Limit(operation, ConflictOperationLimit)),
                Format(mergeOperation
                    ? nameof(Resources.FileDbMutationReport_DestinationTypeConflict_MergeCounts)
                    : nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Counts),
                    destinationTypeConflicts.Count)
            };
            if (session.DurableCommit && session.ConfirmedChangeCount > 0)
            {
                conflictLines.Add(Format(
                    mergeOperation
                        ? nameof(Resources.FileDbMutationReport_DestinationTypeConflict_MergeSuccesses)
                        : nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Successes),
                    session.ConfirmedChangeCount));
            }
            conflictLines.Add(Localized(mergeOperation
                ? nameof(Resources.FileDbMutationReport_DestinationTypeConflict_MergeReason)
                : nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Reason)));
            foreach ((LibraryMutationSessionItemFailure Item, FileDbMutationDestinationTypeConflict Conflict) detail
                in conflictDetails.Take(5))
            {
                conflictLines.Add(Format(
                    nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Detail),
                    Limit(detail.Item.Target.SourcePath, ConflictDetailPathLimit),
                    Limit(detail.Item.Target.DestinationPath, ConflictDetailPathLimit),
                    Limit(detail.Conflict.SourcePath, ConflictDetailPathLimit),
                    Limit(detail.Conflict.DestinationPath, ConflictDetailPathLimit),
                    Localized(detail.Conflict.ExpectedIsDirectory
                        ? nameof(Resources.FileDbMutationReport_Directory)
                        : nameof(Resources.FileDbMutationReport_File)),
                    Localized(detail.Conflict.ExistingIsDirectory
                        ? nameof(Resources.FileDbMutationReport_Directory)
                        : nameof(Resources.FileDbMutationReport_File))));
            }
            if (destinationTypeConflicts.Count > 5)
            {
                conflictLines.Add(Format(
                    nameof(Resources.FileDbMutationReport_DestinationTypeConflict_More),
                    destinationTypeConflicts.Count - 5));
            }
            if (hasCleanupFailure)
            {
                conflictLines.Add(Format(
                    nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Cleanup),
                    1));
            }
            if (hasNonConflictFailure)
            {
                conflictLines.Add(Localized(nameof(Resources.FileDbMutationReport_TerminalFailure)));
            }
            if (hasCleanupFailure || hasNonConflictFailure)
            {
                string[] recoveryPaths = session.CandidatePaths
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)
                    .Select(path => Limit(path, ConflictRecoveryPathLimit))
                    .ToArray();
                if (recoveryPaths.Length > 0)
                {
                    conflictLines.Add(Localized(nameof(Resources.FileDbMutationReport_CandidatePaths)));
                    conflictLines.AddRange(recoveryPaths);
                }
                IEnumerable<Exception> conflictErrors = new[]
                {
                    failure,
                    session.PhysicalFailure,
                    session.ApplyFailure,
                    session.FinalizationFailure,
                    session.CleanupFailure
                }
                    .Concat(session.ItemFailures
                        .Where(item => !item.IsDestinationTypeConflictRefusal)
                        .Select(item => item.Failure))
                    .Where(error => error != null)
                    .Distinct()
                    .Take(3);
                foreach (Exception error in conflictErrors)
                {
                    conflictLines.Add(Format(
                        nameof(Resources.FileDbMutationReport_Error),
                        Limit(error.Message, ConflictErrorLimit)));
                }
            }
            string conflictGuidance = Limit(
                Localized(mergeOperation
                    ? nameof(Resources.FileDbMutationReport_DestinationTypeConflict_MergeGuidance)
                    : nameof(Resources.FileDbMutationReport_DestinationTypeConflict_Guidance)),
                ConflictGuidanceLimit);
            string conflictBody = string.Join(Environment.NewLine, conflictLines)
                + Environment.NewLine + conflictGuidance;
            if (conflictBody.Length > MaximumMessageLength)
            {
                conflictBody = Limit(
                    string.Join(Environment.NewLine, conflictLines),
                    MaximumMessageLength - Environment.NewLine.Length - conflictGuidance.Length)
                    + Environment.NewLine + conflictGuidance;
            }
            string conflictTitle = Localized(mergeOperation
                ? nameof(Resources.FileDbMutationReport_DestinationTypeConflict_MergeTitle)
                : nameof(Resources.FileDbMutationReport_Title));
            return hasNonConflictFailure
                ? UiMessageRequest.CreateError(conflictBody, conflictTitle)
                : UiMessageRequest.CreateWarning(conflictBody, conflictTitle);
        }
        if (!hasError && !hasCleanupFailure)
        {
            return null;
        }

        int durableChangeCount = session.DurableCommit ? session.ConfirmedChangeCount : 0;
        int requiredItemFailureCount = session.ItemFailures.Count(item => !item.IsDestinationTypeConflictRefusal);
        int notCommittedChangeCount = (session.DurableCommit ? 0 : session.ConfirmedChangeCount)
            + (session.FailedTarget == null ? 0 : 1)
            + requiredItemFailureCount;
        int requiredApplyFailureCount = (session.ApplyFailure == null ? 0 : 1)
            + (session.FinalizationFailure == null ? 0 : 1);
        int cleanupFailureCount = session.CleanupFailure == null ? 0 : 1;
        string body = Format(nameof(Resources.FileDbMutationReport_Operation), Limit(operation, 240))
            + Environment.NewLine
            + Format(
                nameof(Resources.LibraryMutationSessionReport_Counts),
                session.ConfirmedChangeCount,
                durableChangeCount,
                notCommittedChangeCount,
                requiredApplyFailureCount,
                cleanupFailureCount,
                session.UnprocessedTargets.Count);
        if (hasError)
        {
            body += Environment.NewLine + Localized(nameof(Resources.FileDbMutationReport_TerminalFailure));
        }

        string[] paths = session.CandidatePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Take(3)
            .Select(path => Limit(path, 240))
            .ToArray();
        if (paths.Length > 0)
        {
            body += Environment.NewLine + Localized(nameof(Resources.FileDbMutationReport_CandidatePaths))
                + Environment.NewLine + string.Join(Environment.NewLine, paths);
        }

        IEnumerable<Exception> errors = new[]
        {
            failure,
            session.PhysicalFailure,
            session.ApplyFailure,
            session.FinalizationFailure,
            session.CleanupFailure
        }
            .Concat(session.ItemFailures
                .Where(item => !item.IsDestinationTypeConflictRefusal)
                .Select(item => item.Failure))
            .Where(error => error != null)
            .Distinct()
            .Take(3);
        foreach (Exception error in errors)
        {
            body += Environment.NewLine
                + Format(nameof(Resources.FileDbMutationReport_Error), Limit(error.Message, 400));
        }

        string guidance = Limit(Localized(nameof(Resources.FileDbMutationReport_Guidance)), 1024);
        body = Limit(body, MaximumMessageLength - Environment.NewLine.Length - guidance.Length)
            + Environment.NewLine + guidance;
        string title = Localized(nameof(Resources.FileDbMutationReport_Title));
        return hasError ? UiMessageRequest.CreateError(body, title) : UiMessageRequest.CreateWarning(body, title);
    }

    /// <summary>
    /// 操作単位の session を記録し、資源解放後に一回だけ terminal dialog を表示します。
    /// </summary>
    /// <param name="dialogs">UI dialog boundary used after all mutation leases are released.</param>
    /// <param name="operation">Localized operation label.</param>
    /// <param name="session">The immutable session terminal facts.</param>
    /// <param name="failure">An outer workflow failure not already retained by the session.</param>
    /// <param name="mergeOperation">型衝突の表示に既存のマージ専用リソースを使用するかどうか。</param>
    internal static async Task ShowAsync(
        IUiDialogService dialogs,
        string operation,
        LibraryMutationSessionReceipt session,
        Exception failure = null,
        bool mergeOperation = false)
    {
        try
        {
            UiMessageRequest request = Create(operation, session, failure, mergeOperation: mergeOperation);
            if (request == null)
            {
                return;
            }

            LogSessionDetails(operation, session, failure);

            if (failure != null && !ReferenceEquals(failure, session.PrimaryFailure))
            {
                LogNotificationFailure(failure);
            }
            UiDialogResult result = await dialogs.ShowMessageAsync(request).ConfigureAwait(false);
            if (result == null || result.Status is not (UiDialogStatus.Accepted or UiDialogStatus.Rejected
                or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser))
            {
                LogNotificationFailure(result?.Exception ?? new InvalidOperationException(
                    "Mutation session report was not displayed: " + result?.Status));
            }
        }
        catch (Exception exception)
        {
            LogNotificationFailure(exception);
        }
    }

    /// <summary>表示の省略上限とは独立に、全セッション原因と対象を既存の終端診断へ残します。個別のログ失敗でも後続診断と表示を続けます。</summary>
    private static void LogSessionDetails(string operation, LibraryMutationSessionReceipt session, Exception failure = null, string stage = null)
    {
        LogBestEffort(() => NLogWrapper.FileLogger?.Warn(session.PrimaryFailure
            ?? session.ItemFailures.FirstOrDefault()?.Failure ?? failure,
            "library_mutation_session_report operation=" + operation + " stage=" + stage
            + " durable=" + session.DurableCommit
            + " confirmed=" + session.ConfirmedChangeCount
            + " catalogRemovals=" + session.CatalogChartRemovalCount
            + " catalogPathChanges=" + session.CatalogChartPathChangeCount
            + " catalogFolderChanges=" + session.CatalogFolderPathChangeCount
            + " packageDestinationChanges=" + session.PackageInstallDestinationChangeCount
            + " packagePathChanges=" + session.PackageInstalledPathChangeCount
            + " reverseLookupMoves=" + session.FolderReferenceMoveCount
            + " reverseLookupRemovals=" + session.ResourceDirectoryRemovalCount
            + " itemFailures=" + session.ItemFailures.Count
            + " failedSource=" + session.FailedTarget?.SourcePath
            + " failedDestination=" + session.FailedTarget?.DestinationPath
            + " unprocessed=" + session.UnprocessedTargets.Count
            + " candidates=" + string.Join("|", session.CandidatePaths)
            + " physicalFailure=" + session.PhysicalFailure
            + " applyFailure=" + session.ApplyFailure
            + " finalizationFailure=" + session.FinalizationFailure
            + " cleanupFailure=" + session.CleanupFailure));
        foreach (LibraryMutationSessionItemFailure itemFailure in session.ItemFailures)
        {
            LogBestEffort(() => NLogWrapper.FileLogger?.Warn(itemFailure.Failure,
                "library_mutation_session_item_failure operation=" + operation + " stage=" + stage
                + " source=" + itemFailure.Target.SourcePath + " destination=" + itemFailure.Target.DestinationPath));
        }
        foreach (LibraryMutationSessionTarget target in session.UnprocessedTargets)
        {
            LogBestEffort(() => NLogWrapper.FileLogger?.Warn(
                "library_mutation_session_unprocessed operation=" + operation + " stage=" + stage
                + " source=" + target.SourcePath + " destination=" + target.DestinationPath));
        }
    }

    /// <summary>任意診断の書込み・例外整形の失敗を、保持済み事実とUI表示から分離します。</summary>
    private static void LogBestEffort(Action diagnostic)
    {
        try { diagnostic(); }
        catch { /* 診断先が失敗しても、他の対象とUI表示を続けます。 */ }
    }

    /// <summary>
    /// model が蓄積した OK-only 情報通知を、見出しと重要度の組ごとに一件へまとめて表示します。
    /// 組は最初に現れた順、組の中の標本は入力の順で、一件だけの組は元の通知をそのまま表示します。
    /// 操作の受付を解放した後に呼び、worker はこの Task の完了を待ちません。
    /// 組の間は先行の表示の完了を待って順に表示し、表示失敗は診断に残して後続の組へ進み、変更結果へ混ぜません。
    /// </summary>
    internal static async Task ShowOperationMessagesAsync(
        IUiDialogService dialogs,
        IReadOnlyList<BMSLibrary.OperationDialogMessage> messages,
        Action<Exception> reportFailure = null,
        CultureInfo culture = null)
    {
        foreach (BMSLibrary.OperationDialogMessage message in OperationNoticeGrouping.Group(messages, culture))
        {
            try
            {
                UiDialogResult result = await dialogs.ShowMessageAsync(new UiMessageRequest(
                    message.MessageBoxText, message.Caption, message.Button, message.Icon, message.DefaultResult))
                    .ConfigureAwait(false);
                if (result == null || result.Status is not (UiDialogStatus.Accepted
                    or UiDialogStatus.CancelledByUser or UiDialogStatus.ClosedByUser))
                {
                    throw new InvalidOperationException("Operation notification was not displayed: " + result?.Status,
                        result?.Exception);
                }
            }
            catch (Exception exception)
            {
                try { (reportFailure ?? LogNotificationFailure)(exception); }
                catch (Exception diagnosticFailure) { LogNotificationFailure(diagnosticFailure); }
            }
        }
    }

    /// <summary>
    /// 一つの操作の収集先が集めた案内を、受付の解放後に見出し・重要度ごとに一件へまとめて表示するよう依頼し、表示の完了は待ちません。
    /// 表示するかどうかの判定と最初の組の依頼は、この呼出しの中で行います。呼出し元は UI スレッドの外から呼びます。
    /// <paramref name="isSuppressed"/> が真（終了中・失効した世代）なら表示せず診断へ残します。表示の失敗は操作の結果を変えず、診断だけに残します。
    /// 案内がなければ何もしません。
    /// </summary>
    /// <param name="dialogs">表示する窓口。所有者に注入された窓口です。</param>
    /// <param name="notices">操作の終了後に取得する収集先。</param>
    /// <param name="isSuppressed">表示の直前に評価する抑止の判定。</param>
    /// <param name="operation">診断に残す操作名。</param>
    /// <param name="skipReason">表示しなかった理由として、診断へ残す区分。</param>
    internal static void RequestOperationNotices(
        IUiDialogService dialogs,
        LibraryOperationNotices notices,
        Func<bool> isSuppressed,
        string operation,
        string skipReason = "suppressed")
    {
        try
        {
            IReadOnlyList<BMSLibrary.OperationDialogMessage> messages = notices.Snapshot();
            if (messages.Count == 0)
            {
                return;
            }
            if (isSuppressed?.Invoke() == true)
            {
                NLogWrapper.FileLogger?.Warn(operation + "_notice_skipped reason=" + skipReason + " count=" + messages.Count);
                return;
            }
            ShowOperationMessagesAsync(dialogs, messages).ObserveFault(operation);
        }
        catch (Exception exception)
        {
            LogNotificationFailure(exception);
        }
    }

    /// <summary>
    /// <see cref="RequestOperationNotices"/> を、UI スレッドの継続から呼ばれても依頼が同期のモーダルにならないよう、スレッドプールで行います。
    /// 戻る Task は、抑止の判定と最初の組の依頼が窓口へ渡るまでで完了し、表示の完了と続きの組は待ちません。案内がなければ何もしません。
    /// </summary>
    internal static Task BeginRequestOperationNotices(
        IUiDialogService dialogs,
        LibraryOperationNotices notices,
        Func<bool> isSuppressed,
        string operation,
        string skipReason = "suppressed")
    {
        try
        {
            return notices.Snapshot().Count == 0
                ? Task.CompletedTask
                : Task.Run(() => RequestOperationNotices(dialogs, notices, isSuppressed, operation, skipReason));
        }
        catch (Exception exception)
        {
            LogNotificationFailure(exception);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 保守が集めた読込み失敗を、一つの通知として表示します。失敗がなければ何も表示しません。
    /// 見出しと本文の型は表示の時点の言語で整形し、同じ見出し・重要度の失敗は件数と標本へまとめます。
    /// 受付と書込み保護を解放した後に呼び、表示失敗は診断だけに残します。
    /// </summary>
    internal static Task ShowMaintenanceReadFailuresAsync(
        IUiDialogService dialogs,
        MaintenanceReadFailureCollector failures,
        Action<Exception> reportFailure = null,
        CultureInfo culture = null)
    {
        BMSLibrary.OperationDialogMessage notice = MaintenanceReadFailureNotice.Create(failures, culture);
        return notice == null
            ? Task.CompletedTask
            : ShowOperationMessagesAsync(dialogs, [notice], reportFailure, culture);
    }

    /// <summary>Runs optional terminal notification/observer cleanup without altering mutation facts.</summary>
    internal static void NotifyBestEffort(Action notification)
    {
        try { notification(); }
        catch (Exception exception) { LogNotificationFailure(exception); }
    }

    /// <summary>Records an optional notification failure through the existing diagnostic boundary.</summary>
    internal static void LogNotificationFailure(Exception exception)
    {
        try { NLogWrapper.FileLogger?.Warn(exception, "file_db_mutation_notification_failed"); }
        catch { /* Diagnostic sinks are optional too. */ }
    }

    /// <summary>Bounds a displayed field without altering the retained diagnostic facts.</summary>
    internal static string Limit(string value, int maximum) =>
        string.IsNullOrEmpty(value) || value.Length <= maximum ? value : value[..(maximum - 1)] + "…";

}
