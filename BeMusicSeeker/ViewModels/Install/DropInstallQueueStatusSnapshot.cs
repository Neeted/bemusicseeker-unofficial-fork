using System;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>一つの導入バッチについて、同じ時点で捕捉した表示と終端の状態です。</summary>
internal sealed class DropInstallQueueStatusSnapshot
{
    public long Sequence { get; init; }

    /// <summary>表示している稼働中または待機中の導入バッチです。</summary>
    internal Guid BatchId { get; init; }

    public bool IsActive { get; init; }

    public bool CanCancel { get; init; }

    public bool IsCancellationRequested { get; init; }

    public int CompletedPathCount { get; init; }

    /// <summary>処理済み数・総数・対象・配置先を同じ工程の値で渡します。非稼働時はnullです。</summary>
    internal PackageInstallProgressUpdate? Stage { get; init; }

    /// <summary>正常に終了した一要求で確定した導入数・保留数です。</summary>
    internal (int Installed, int Pending)? Completion { get; init; }
}
