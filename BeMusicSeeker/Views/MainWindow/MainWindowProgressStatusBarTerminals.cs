using System;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>表示した行の取消を、その実行を所有する管理主体へ接続します。</summary>
/// <param name="cancelInstallPipeline">表示したバッチを照合する導入の一括取消先。</param>
/// <param name="cancelMaintenanceRescan">実行の世代を照合する保守の取消先。</param>
/// <param name="cancelPlaylistUrlDownload">取得単位を照合するプレイリストの取消先。</param>
/// <param name="cancelStartupUpdate">単発の起動更新の取消先。</param>
/// <param name="cancelScoreViewerRegistration">登録操作を照合する中断先。</param>
/// <param name="cancelChartDeletion">削除操作を照合する取消先。</param>
internal sealed class MainWindowProgressStatusBarTerminals(
    Action<Guid> cancelInstallPipeline,
    Action<long> cancelMaintenanceRescan,
    Action<long> cancelPlaylistUrlDownload,
    Action cancelStartupUpdate,
    Action<long> cancelScoreViewerRegistration,
    Action<long> cancelChartDeletion)
{
    /// <summary>表示した実行の識別とともに一つの管理主体へ取消を届けます。</summary>
    internal void Invoke(OperationProgressRow row)
    {
        switch (row.Action)
        {
            case OperationProgressAction.CancelInstall: cancelInstallPipeline(row.InstallBatchId); break;
            case OperationProgressAction.CancelUrlDownload: cancelPlaylistUrlDownload(row.ExecutionId); break;
            case OperationProgressAction.CancelMaintenance: cancelMaintenanceRescan(row.ExecutionId); break;
            case OperationProgressAction.CancelStartupUpdate: cancelStartupUpdate(); break;
            case OperationProgressAction.CancelScoreViewerRegistration: cancelScoreViewerRegistration(row.ExecutionId); break;
            case OperationProgressAction.CancelChartDeletion: cancelChartDeletion(row.ExecutionId); break;
        }
    }

    /// <summary>各行の取消を実際の管理主体へ接続します。</summary>
    internal static MainWindowProgressStatusBarTerminals Create(MainWindowViewModel viewModel) => new(
        viewModel.PackageInstallWorkflow.CancelDisplayedBatch,
        viewModel.MaintenanceRescanWorkflow.Cancel,
        viewModel.PlaylistWorkspace.CancelPlaylistUrlDownload,
        () => viewModel.StartupUpdateWorkflow.RequestCancel(),
        viewModel.ScoreViewerRegistration.Cancel,
        viewModel.SelectedChartMutations.DeletionProgress.Cancel);
}
