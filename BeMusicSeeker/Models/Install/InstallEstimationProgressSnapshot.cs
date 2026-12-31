using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Models;

internal sealed class InstallEstimationProgressSnapshot
{
    public bool IsActive { get; set; }

    public InstallEstimationProgressSource Source { get; set; }

    public int TotalWorkCount { get; set; }

    public int CompletedWorkCount { get; set; }

    public string CurrentDisplayName { get; set; } = string.Empty;

    /// <summary>手動で推定先へ導入中の工程です。再推定のみの処理ではnullです。</summary>
    internal PackageInstallProgressUpdate? Stage { get; set; }

    internal InstallEstimationProgressSnapshot Clone()
    {
        return new InstallEstimationProgressSnapshot
        {
            IsActive = IsActive,
            Source = Source,
            TotalWorkCount = TotalWorkCount,
            CompletedWorkCount = CompletedWorkCount,
            CurrentDisplayName = CurrentDisplayName ?? string.Empty,
            Stage = Stage
        };
    }
}
