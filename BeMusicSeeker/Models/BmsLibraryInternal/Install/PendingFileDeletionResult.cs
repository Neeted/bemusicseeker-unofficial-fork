using System.Collections.Generic;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class PendingFileDeletionResult
{
    public int Requested { get; set; }

    public int Processed { get; set; }

    public int Removed { get; set; }

    public int Failed { get; set; }

    public int Skipped { get; set; }

    /// <summary>取消により残りの対象に触れずに止めたかどうかです。</summary>
    public bool IsCanceled { get; set; }

    public List<string> ChartPathsToRemove { get; } = [];

    public List<PendingFileDeletionFailure> Failures { get; } = [];
}
