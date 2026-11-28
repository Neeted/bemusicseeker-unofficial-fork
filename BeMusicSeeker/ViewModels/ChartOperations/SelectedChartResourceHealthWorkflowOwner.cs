using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views.Dialogs;
using MessageBoxButton = BeMusicSeeker.Models.UiDialogButton;
using MessageBoxImage = BeMusicSeeker.Models.UiDialogIcon;
using MessageBoxResult = BeMusicSeeker.Models.UiDialogDefaultResult;

namespace BeMusicSeeker.ViewModels;

internal interface ISelectedChartResourceHealthStore
{
    void SetChartResourceWarningsIgnored(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        bool unset, LibraryFileMutationCapability capability);
}

/// <summary>
/// 選択した譜面の資源警告に関する操作の結果です。再スキャンは <see cref="MaintenanceRescanWorkflowOwner.RequestSelectedAsync"/> が同じ型で返します。
/// </summary>
internal sealed class SelectedChartResourceHealthWorkflowResult
{
    private SelectedChartResourceHealthWorkflowResult(bool succeeded, bool canceled, Exception failure, bool busy = false)
    {
        Succeeded = succeeded;
        Canceled = canceled;
        Failure = failure;
        Busy = busy;
    }

    internal bool Succeeded { get; }

    /// <summary>取消・終了要求・ライブラリの差替え・未接続などで、失敗ではなく実行が完了しなかったことを表します。</summary>
    internal bool Canceled { get; }

    internal bool Busy { get; }

    internal static SelectedChartResourceHealthWorkflowResult RejectedBusy { get; } = new(false, false, null, busy: true);

    internal Exception Failure { get; }

    internal static SelectedChartResourceHealthWorkflowResult Completed { get; } =
        new(true, false, null);

    internal static SelectedChartResourceHealthWorkflowResult CanceledByLibrary { get; } =
        new(false, true, null);

    internal static SelectedChartResourceHealthWorkflowResult Failed(Exception failure)
    {
        return new SelectedChartResourceHealthWorkflowResult(
            false,
            false,
            failure ?? throw new ArgumentNullException(nameof(failure)));
    }
}

/// <summary>
/// 選択した譜面の資源警告の無視指定を、Lの受付から保存・参照通知まで同じ権限で処理します。
/// 再スキャンは進捗・取消・終端を持つ <see cref="MaintenanceRescanWorkflowOwner"/> が担当します。
/// </summary>
internal sealed class SelectedChartResourceHealthWorkflowOwner
{
    private readonly Func<BMSLibrary> libraryProvider;
    private readonly IUiDialogService dialogs;
    private readonly ISelectedChartResourceHealthStore store;
    private readonly ChartFileOperationSynchronizer operationAdmission;

    /// <summary>入力捕捉前のL受付と、生存権限を実モデルへ転送する保存窓口を接続します。</summary>
    internal SelectedChartResourceHealthWorkflowOwner(
        Func<BMSLibrary> libraryProvider,
        IUiDialogService dialogs,
        ISelectedChartResourceHealthStore store = null, ChartFileOperationSynchronizer operationAdmission = null)
    {
        this.libraryProvider = libraryProvider ?? throw new ArgumentNullException(nameof(libraryProvider));
        this.dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        this.store = store ?? new BmsLibrarySelectedChartResourceHealthStore();
        this.operationAdmission = operationAdmission;
    }

    /// <summary>警告無視変更をLで非待機受理し、モデル保存と参照通知まで同じ権限を保持します。</summary>
    internal SelectedChartResourceHealthWorkflowResult SetWarningsIgnored(
        ChartResourceHealthRequest request,
        bool unset = false)
    {
        if (request?.HasTargets != true)
        {
            return SelectedChartResourceHealthWorkflowResult.Completed;
        }

        try
        {
            BMSLibrary library = RequireLibrary();
            ChartFileOperationSynchronizer gate = operationAdmission ?? library.OperationAdmission;
            if (!gate.TryEnter(out IDisposable admission))
            {
                ShowBlockedWarningAsync().ObserveFault("Resource warning Busy notification");
                return SelectedChartResourceHealthWorkflowResult.RejectedBusy;
            }
            using IDisposable accepted = admission;
            using LibraryFileMutationCapability capability = gate.CreateMutationCapability(admission);
            store.SetChartResourceWarningsIgnored(library, request.Charts, unset, capability);
            return SelectedChartResourceHealthWorkflowResult.Completed;
        }
        catch (Exception ex)
        {
            return SelectedChartResourceHealthWorkflowResult.Failed(ex);
        }
    }

    private async Task ShowBlockedWarningAsync()
    {
        UiDialogResult result = await dialogs.ShowMessageAsync(new UiMessageRequest(
            BeMusicSeeker.Properties.Resources.Warn_LibraryOperationBusy,
            BeMusicSeeker.Properties.Resources.Warning,
            MessageBoxButton.OK,
            MessageBoxImage.Exclamation,
            MessageBoxResult.OK));
        EnsureMessageWasShown(result, "Resource warning blocked notification");
    }

    private BMSLibrary RequireLibrary()
    {
        return libraryProvider()
            ?? throw new InvalidOperationException("Selected chart resource-health library is not available.");
    }

    private static void EnsureMessageWasShown(UiDialogResult result, string routeName)
    {
        if (result == null)
        {
            throw new InvalidOperationException(routeName + " returned no result.");
        }
        if (result.Status is UiDialogStatus.Accepted
            or UiDialogStatus.CancelledByUser
            or UiDialogStatus.ClosedByUser)
        {
            return;
        }
        throw new InvalidOperationException(
            routeName + " could not be displayed (" + result.Status + ").",
            result.Exception);
    }
}

internal sealed class BmsLibrarySelectedChartResourceHealthStore : ISelectedChartResourceHealthStore
{
    public void SetChartResourceWarningsIgnored(
        BMSLibrary library,
        IReadOnlyList<ChartFile> charts,
        bool unset, LibraryFileMutationCapability capability)
    {
        library.SetChartResourceWarningsIgnored(charts, unset, capability);
    }
}
