namespace BeMusicSeeker.Models.Utils;

public enum ChartScanSource
{
    Everything,
    Fallback
}

public class ChartScanExecutionResult
{
    /// <summary>結果を得た経路。業務上の判断はこの値と <see cref="Success"/>・<see cref="IsComplete"/> だけを使います。</summary>
    public ChartScanSource? ScanSource { get; set; }

    public bool Success { get; set; }

    public bool IsComplete { get; set; } = true;

    public string ErrorReason { get; set; }

    public string IncompleteReason { get; set; }

    public ChartScanResult Result { get; set; }

    public bool FallbackUsed { get; set; }

    public string FallbackReason { get; set; }

    internal LibraryResourceIndex ResourceIndex { get; set; }

    /// <summary>診断に出す経路名。</summary>
    public string BackendName { get; set; }

    /// <summary>検索から索引の構築までの走査全体の時間。測っていない経路では <see langword="null"/> です。</summary>
    public long? ScanMs { get; set; }

    public long BuildResultMs { get; set; }

    public long HashBuildMs { get; set; }

    /// <summary>資源を譜面ディレクトリへ割り当て、照合値を計算した時間。区別して測らない経路では <see langword="null"/> です。</summary>
    public long? AssignMs { get; set; }

    /// <summary>逆引きを構築した時間。区別して測らない経路では <see langword="null"/> です。</summary>
    public long? ReverseIndexMs { get; set; }

    public ulong HashDirCount { get; set; }

    public ulong CategoryResourceKeyHashEntryCount { get; set; }

    public ulong ChartQueryHitCount { get; set; }

    public ulong AudioQueryHitCount { get; set; }

    public ulong ImageQueryHitCount { get; set; }

    public ulong MovieQueryHitCount { get; set; }

    public ulong TextQueryHitCount { get; set; }

    public ulong DirectoryQueryHitCount { get; set; }

    /// <summary>検索ごとの、接続から応答の終わりまでの時間。検索を分けて測らない経路と、要求しなかった検索では <see langword="null"/> です。</summary>
    public long? ChartQueryMs { get; set; }

    /// <inheritdoc cref="ChartQueryMs"/>
    public long? AudioQueryMs { get; set; }

    /// <inheritdoc cref="ChartQueryMs"/>
    public long? ImageQueryMs { get; set; }

    /// <inheritdoc cref="ChartQueryMs"/>
    public long? MovieQueryMs { get; set; }

    /// <inheritdoc cref="ChartQueryMs"/>
    public long? TextQueryMs { get; set; }

    /// <inheritdoc cref="ChartQueryMs"/>
    public long? DirectoryQueryMs { get; set; }

    /// <summary>検索ごとの、接続から応答の先頭までの時間。測っていない場合は <see langword="null"/> です。</summary>
    public long? ChartFirstResponseMs { get; set; }

    /// <inheritdoc cref="ChartFirstResponseMs"/>
    public long? AudioFirstResponseMs { get; set; }

    /// <inheritdoc cref="ChartFirstResponseMs"/>
    public long? ImageFirstResponseMs { get; set; }

    /// <inheritdoc cref="ChartFirstResponseMs"/>
    public long? MovieFirstResponseMs { get; set; }

    /// <inheritdoc cref="ChartFirstResponseMs"/>
    public long? TextFirstResponseMs { get; set; }

    public ulong ChartDirectoryCount { get; set; }

    public ulong AudioAssignedCount { get; set; }

    public ulong ImageAssignedCount { get; set; }

    public ulong MovieAssignedCount { get; set; }

    public ulong AudioResourceKeyHashCount { get; set; }

    public ulong ImageResourceKeyHashCount { get; set; }

    public ulong MovieResourceKeyHashCount { get; set; }

    public ulong AudioResourceDirCount { get; set; }

    public ulong ImageResourceDirCount { get; set; }

    public ulong MovieResourceDirCount { get; set; }
}
