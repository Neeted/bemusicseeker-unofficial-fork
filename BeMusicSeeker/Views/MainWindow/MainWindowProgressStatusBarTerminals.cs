using System;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views;

/// <summary>
/// 表示行の操作を既存の管理主体へ直接接続します。
/// </summary>
internal sealed class MainWindowProgressStatusBarTerminals
{
    private readonly Action cancelInstallPipeline;

    private readonly Action cancelPlaylistUrlDownload;

    private readonly Action cancelMaintenanceRescan;

    private readonly Action cancelStartupUpdate;

    private readonly Action cancelScoreViewerRegistration;

    /// <summary>
    /// 行ごとの取消先を初期化します。
    /// </summary>
    /// <param name="cancelInstallPipeline">
    /// 導入行が所有するパッケージ導入を取り消します。
    /// </param>
    /// <param name="cancelMaintenanceRescan">保守再検査の取消先。</param>
    /// <param name="cancelPlaylistUrlDownload">URL取得の取消先。</param>
    /// <param name="cancelStartupUpdate">起動時の更新ZIPの取得の取消先。</param>
    /// <param name="cancelScoreViewerRegistration">譜面ビューア登録の中断先。</param>
    internal MainWindowProgressStatusBarTerminals(
        Action cancelInstallPipeline,
        Action cancelMaintenanceRescan,
        Action cancelPlaylistUrlDownload,
        Action cancelStartupUpdate,
        Action cancelScoreViewerRegistration)
    {
        this.cancelScoreViewerRegistration = cancelScoreViewerRegistration
            ?? throw new ArgumentNullException(nameof(cancelScoreViewerRegistration));
        this.cancelStartupUpdate = cancelStartupUpdate
            ?? throw new ArgumentNullException(nameof(cancelStartupUpdate));
        this.cancelPlaylistUrlDownload = cancelPlaylistUrlDownload
            ?? throw new ArgumentNullException(nameof(cancelPlaylistUrlDownload));
        this.cancelInstallPipeline = cancelInstallPipeline
            ?? throw new ArgumentNullException(nameof(cancelInstallPipeline));
        this.cancelMaintenanceRescan = cancelMaintenanceRescan
            ?? throw new ArgumentNullException(nameof(cancelMaintenanceRescan));
    }

    /// <summary>
    /// 導入処理の既存管理主体へ取消を渡します。
    /// </summary>
    internal void CancelInstallPipeline() => cancelInstallPipeline();

    /// <summary>選択した行の操作を、その処理の管理主体へ一度だけ届けます。</summary>
    internal void Invoke(OperationProgressAction action)
    {
        switch (action)
        {
            case OperationProgressAction.CancelInstall: cancelInstallPipeline(); break;
            case OperationProgressAction.CancelUrlDownload: cancelPlaylistUrlDownload(); break;
            case OperationProgressAction.CancelMaintenance: cancelMaintenanceRescan(); break;
            case OperationProgressAction.CancelStartupUpdate: cancelStartupUpdate(); break;
            case OperationProgressAction.CancelScoreViewerRegistration: cancelScoreViewerRegistration(); break;
        }
    }

    /// <summary>
    /// 保守再検査を既存の管理主体で取り消します。
    /// </summary>
    internal void CancelMaintenanceRescan() => cancelMaintenanceRescan();

    /// <summary>
    /// 実際の管理主体に各行の操作を接続します。
    /// </summary>
    /// <param name="viewModel">各処理の管理主体を接続しているViewModel。</param>
    /// <returns>各行を管理主体へ接続した操作先。</returns>
    internal static MainWindowProgressStatusBarTerminals Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return CreateCore(
            viewModel.PlaylistWorkspace.CancelPlaylistUrlDownload,
            viewModel.PackageInstallWorkflow.CancelAll,
            viewModel.MaintenanceRescanWorkflow.Cancel,
            () => viewModel.StartupUpdateWorkflow.RequestCancel(),
            viewModel.ScoreViewerRegistration.Cancel);
    }

    /// <summary>
    /// 行ごとの操作を、それぞれの取消先へ接続します。
    /// </summary>
    /// <param name="cancelPlaylistUrlDownload">URL取得の取消先。</param>
    /// <param name="cancelPackageInstall">パッケージ導入の取消先。</param>
    /// <param name="cancelMaintenanceRescan">保守再検査の取消先。</param>
    /// <param name="cancelStartupUpdate">起動時の更新ZIPの取得の取消先。</param>
    /// <param name="cancelScoreViewerRegistration">譜面ビューア登録の中断先。</param>
    /// <returns>各操作を一度だけ届ける行固有の操作先。</returns>
    internal static MainWindowProgressStatusBarTerminals CreateCore(
        Action cancelPlaylistUrlDownload,
        Action cancelPackageInstall,
        Action cancelMaintenanceRescan,
        Action cancelStartupUpdate,
        Action cancelScoreViewerRegistration)
    {
        ArgumentNullException.ThrowIfNull(cancelPlaylistUrlDownload);
        ArgumentNullException.ThrowIfNull(cancelPackageInstall);
        ArgumentNullException.ThrowIfNull(cancelMaintenanceRescan);
        ArgumentNullException.ThrowIfNull(cancelStartupUpdate);
        ArgumentNullException.ThrowIfNull(cancelScoreViewerRegistration);

        return new MainWindowProgressStatusBarTerminals(
            cancelPackageInstall,
            cancelMaintenanceRescan,
            cancelPlaylistUrlDownload,
            cancelStartupUpdate,
            cancelScoreViewerRegistration);
    }
}
