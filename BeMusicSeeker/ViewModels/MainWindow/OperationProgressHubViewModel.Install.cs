#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.ViewModels;

public sealed partial class OperationProgressHubViewModel
{
    private static readonly TimeSpan InstallCompletionLifetime = TimeSpan.FromSeconds(5);

    private readonly TimeProvider installProgressClock;
    private DropInstallQueueStatusSnapshot dropInstallQueueStatus = new();
    private InstallEstimationProgressSnapshot installEstimationProgress = new();
    private (int Installed, int Pending)? dropInstallCompletion;
    private long dropInstallCompletionTimestamp;
    private long dropInstallStartedTimestamp;
    private long dropInstallElapsedSeconds;
    private long manualInstallStartedTimestamp;
    private long manualInstallElapsedSeconds;
    private DispatcherTimer? installPresentationTimer;

    /// <summary>導入の現工程と正常終端の確定件数を、同じステータス行へ反映します。</summary>
    internal void UpdateDropInstallStatus(DropInstallQueueStatusSnapshot snapshot)
    {
        if (snapshot.IsActive && snapshot.BatchId != dropInstallQueueStatus.BatchId)
        {
            dropInstallStartedTimestamp = installProgressClock.GetTimestamp();
        }
        dropInstallQueueStatus = snapshot;
        dropInstallCompletion = snapshot.Completion;
        if (dropInstallCompletion.HasValue)
        {
            dropInstallCompletionTimestamp = installProgressClock.GetTimestamp();
        }
        UpdateInstallPresentationTime();
        RaiseRowsChanged();
    }

    /// <summary>手動再推定と手動の推定先導入を、それぞれの実行中だけ独立して表示します。</summary>
    internal void UpdateInstallEstimationProgress(InstallEstimationProgressSnapshot? snapshot)
    {
        if (snapshot?.Source == InstallEstimationProgressSource.AutoInstall)
        {
            // DnD側の同じ推定は、導入バッチが所有する進捗に含まれます。
            return;
        }

        if (snapshot?.IsActive == true && (!installEstimationProgress.IsActive
            || snapshot.Stage.HasValue != installEstimationProgress.Stage.HasValue))
        {
            manualInstallStartedTimestamp = installProgressClock.GetTimestamp();
            if (snapshot.Stage.HasValue) { dropInstallCompletion = null; }
        }
        installEstimationProgress = snapshot?.Clone() ?? new();
        UpdateInstallPresentationTime();
        RaiseRowsChanged();
    }

    /// <summary>画面のDispatcherに操作経過と完了表示の期限を接続します。</summary>
    internal void AttachInstallTimePresentation(Dispatcher dispatcher)
    {
        DetachInstallTimePresentation();
        installPresentationTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        installPresentationTimer.Tick += InstallPresentationTick;
        RefreshInstallPresentationTime();
    }

    /// <summary>画面の接続解除時に、経過・期限更新の予約と購読を解除します。</summary>
    internal void DetachInstallTimePresentation()
    {
        if (installPresentationTimer == null) { return; }
        installPresentationTimer.Stop();
        installPresentationTimer.Tick -= InstallPresentationTick;
        installPresentationTimer = null;
    }

    private void InstallPresentationTick(object? sender, EventArgs args)
    {
        if (isShellClosing?.Invoke() == true)
        {
            DetachInstallTimePresentation();
            return;
        }
        RefreshInstallPresentationTime();
    }

    /// <summary>工程の情報を維持したまま、操作経過と完了表示の期限だけを更新します。</summary>
    internal void RefreshInstallPresentationTime()
    {
        if (UpdateInstallPresentationTime()) { RaiseRowsChanged(); }
    }

    private bool UpdateInstallPresentationTime()
    {
        long installSeconds = dropInstallQueueStatus.IsActive ? GetElapsedSeconds(dropInstallStartedTimestamp) : 0;
        long manualSeconds = installEstimationProgress.IsActive ? GetElapsedSeconds(manualInstallStartedTimestamp) : 0;
        bool expired = dropInstallCompletion.HasValue
            && installProgressClock.GetElapsedTime(dropInstallCompletionTimestamp) >= InstallCompletionLifetime;
        bool changed = installSeconds != dropInstallElapsedSeconds || manualSeconds != manualInstallElapsedSeconds || expired;
        dropInstallElapsedSeconds = installSeconds;
        manualInstallElapsedSeconds = manualSeconds;
        if (expired) { dropInstallCompletion = null; }
        if (installPresentationTimer != null)
        {
            installPresentationTimer.IsEnabled = dropInstallQueueStatus.IsActive || installEstimationProgress.IsActive || dropInstallCompletion.HasValue;
        }
        return changed;
    }

    private long GetElapsedSeconds(long startedTimestamp) => installProgressClock.GetElapsedTime(startedTimestamp).Ticks / TimeSpan.TicksPerSecond;

    private void AddInstallRows(List<OperationProgressRow> rows)
    {
        if (dropInstallQueueStatus is { IsActive: true, Stage: { } stage } status)
        {
            rows.Add(CreateInstallStageRow("install", stage, dropInstallElapsedSeconds) with
            {
                InstallBatchId = status.BatchId,
                Action = status.CanCancel ? OperationProgressAction.CancelInstall : OperationProgressAction.None
            });
        }
        else if (dropInstallCompletion is { } completed)
        {
            rows.Add(new("install", string.Format(Resources.Install_completed_format, completed.Installed, completed.Pending),
                string.Empty, HasGauge: false));
        }

        if (!installEstimationProgress.IsActive) { return; }
        if (installEstimationProgress.Stage is { } manualStage)
        {
            rows.Add(CreateInstallStageRow("install_estimated", manualStage, manualInstallElapsedSeconds));
            return;
        }

        int total = Math.Max(0, installEstimationProgress.TotalWorkCount);
        int processed = Math.Clamp(installEstimationProgress.CompletedWorkCount, 0, total);
        string target = installEstimationProgress.CurrentDisplayName;
        string name = GetInstallTargetName(target);
        rows.Add(new("estimate", string.Format(Resources.Install_estimation_label_format, processed, total),
            name, processed, Math.Max(1, total), total == 0, ToolTip: target == name ? string.Empty : target)
        { ElapsedSuffix = FormatInstallElapsed(manualInstallElapsedSeconds) });
    }

    private static OperationProgressRow CreateInstallStageRow(string key, PackageInstallProgressUpdate stage, long elapsedSeconds)
    {
        int total = Math.Max(0, stage.Total);
        int index = Math.Max(0, stage.Index);
        int processed = Math.Clamp(stage.Kind == PackageInstallProgressKind.ArchiveExtractStarted ? index - 1 : index, 0, total);
        string label = stage.Kind switch
        {
            PackageInstallProgressKind.SourceProcessed => string.Format(Resources.Drop_install_queue_label_format, processed, total),
            PackageInstallProgressKind.ArchiveExtractStarted => total > 0
                ? $"{Resources.Install_stage_ArchiveExtractStarted} {processed}/{total}" : Resources.Install_stage_ArchiveExtractStarted,
            PackageInstallProgressKind.Prepare => Resources.Install_stage_Prepare,
            PackageInstallProgressKind.Discover => Resources.Install_stage_Discover + " " + string.Format(Resources.Install_discovered_format, index),
            PackageInstallProgressKind.Classify => WithCounts(Resources.Install_stage_Classify, Resources.Install_packages_format),
            PackageInstallProgressKind.InstallNew => WithCounts(Resources.Install_stage_InstallNew, Resources.Install_packages_format),
            PackageInstallProgressKind.Estimate => WithCounts(Resources.Install_stage_Estimate, Resources.Install_packages_format),
            PackageInstallProgressKind.InstallEstimated => WithCounts(Resources.Install_stage_InstallEstimated, Resources.Install_packages_format),
            PackageInstallProgressKind.Apply => Resources.Install_stage_Apply,
            PackageInstallProgressKind.Rescan => WithCounts(Resources.Install_stage_Rescan, Resources.Install_charts_format),
            PackageInstallProgressKind.Analyze => WithCounts(Resources.Install_stage_Analyze, Resources.Install_charts_format),
            PackageInstallProgressKind.FinalizeInstall => Resources.Install_stage_FinalizeInstall,
            _ => string.Empty
        };
        string path = stage.Path ?? string.Empty;
        string destination = stage.Destination ?? string.Empty;
        string sourceName = GetInstallTargetName(path);
        string destinationName = GetInstallTargetName(destination);
        string detail = sourceName;
        string toolTip = sourceName == path ? string.Empty : path;
        if (destination.Length > 0)
        {
            detail = sourceName.Length == 0 ? destinationName : sourceName + " → " + destinationName;
            if (sourceName != path || destinationName != destination)
            {
                toolTip = path.Length == 0 ? destination : path + "\n" + destination;
            }
        }
        return new(key, label, detail, processed, Math.Max(1, total), total == 0, ToolTip: toolTip)
        { ElapsedSuffix = FormatInstallElapsed(elapsedSeconds) };

        string WithCounts(string phase, string format) => total > 0 ? phase + " " + string.Format(format, processed, total) : phase;
    }

    private static string GetInstallTargetName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) { return string.Empty; }
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static string FormatInstallElapsed(long elapsedSeconds) =>
        $" {elapsedSeconds / 3600:00}:{elapsedSeconds / 60 % 60:00}:{elapsedSeconds % 60:00}";
}
