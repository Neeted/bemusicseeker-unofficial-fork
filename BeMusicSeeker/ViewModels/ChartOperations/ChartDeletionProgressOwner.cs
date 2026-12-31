#nullable enable
using System;
using System.Diagnostics;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>譜面削除の段階です。</summary>
internal enum ChartDeletionPhase
{
    /// <summary>ファイルとフォルダを順に削除しています。</summary>
    Deleting,

    /// <summary>成功した対象をDB・索引へ反映しています。取消できません。</summary>
    Applying
}

/// <summary>譜面削除の進捗です。処理済み件数には、失敗・欠落した対象も含めます。</summary>
/// <param name="Phase">現在の段階。</param>
/// <param name="Processed">処理済みの譜面数。</param>
/// <param name="Total">物理処理へ渡した譜面数。</param>
/// <param name="CurrentPath">処理中の譜面またはフォルダのパス。</param>
/// <param name="CanCancel">後続の対象の処理を取り消せるかどうか。</param>
/// <param name="ExecutionId">進捗を生んだ削除操作の識別。</param>
internal sealed record ChartDeletionProgress(
    ChartDeletionPhase Phase, int Processed, int Total, string CurrentPath, bool CanCancel, long ExecutionId);

/// <summary>
/// 右クリックの譜面削除の進捗と取消を所有します。同時に実行する削除は共通受付が一件に制限します。
/// 取消の受付と反映の開始を同じロックで直列化し、反映の開始後に届いた取消は何も変えません。
/// </summary>
internal sealed class ChartDeletionProgressOwner
{
    private readonly object syncRoot = new();
    private Run? active;
    private long executionId;
    private ChartDeletionProgress? progress;

    /// <summary>進捗を更新したスレッドから通知します。購読側は必要なスレッドへ配送して <see cref="Progress"/> を読み直します。</summary>
    internal event Action? ProgressChanged;

    /// <summary>現在の進捗です。物理処理を始めた削除がなければ null です。</summary>
    internal ChartDeletionProgress? Progress
    {
        get { lock (syncRoot) { return progress; } }
    }

    /// <summary>新しい削除の進捗を開始し、モデルへ渡す窓口を返します。行は最初の対象の通知で現れます。</summary>
    internal ChartDeletionProgressControl Begin()
    {
        Run run;
        lock (syncRoot)
        {
            run = active = new Run(++executionId);
            progress = null;
        }
        return new ChartDeletionProgressControl(
            () => run.IsCancelled,
            (processed, total, path) => Update(run, current => new ChartDeletionProgress(
                ChartDeletionPhase.Deleting, processed, total, path, !run.IsCancelled, run.ExecutionId)),
            () => Update(run, current =>
            {
                run.IsApplying = true;
                // 物理処理の対象がなかった操作では、反映だけの行を出しません。
                return current == null ? null : current with { Phase = ChartDeletionPhase.Applying, CurrentPath = string.Empty, CanCancel = false };
            }));
    }

    /// <summary>表示した削除がまだ物理処理中の場合に、処理中の一件を終えた後の停止を求めます。</summary>
    internal void Cancel(long expectedExecutionId)
    {
        lock (syncRoot)
        {
            if (active == null || active.ExecutionId != expectedExecutionId || active.IsCancelled || active.IsApplying)
            {
                return;
            }
            active.IsCancelled = true;
            if (progress != null) { progress = progress with { CanCancel = false }; }
        }
        PublishProgressChanged();
    }

    /// <summary>成功・失敗・取消・例外のどの終端でも進捗を閉じます。</summary>
    internal void End()
    {
        bool changed;
        lock (syncRoot)
        {
            active = null;
            changed = progress != null;
            progress = null;
        }
        if (changed) { PublishProgressChanged(); }
    }

    private void Update(Run run, Func<ChartDeletionProgress?, ChartDeletionProgress?> next)
    {
        lock (syncRoot)
        {
            if (!ReferenceEquals(active, run)) { return; }
            progress = next(progress);
            if (progress == null) { return; }
        }
        PublishProgressChanged();
    }

    private void PublishProgressChanged()
    {
        foreach (Action handler in ProgressChanged?.GetInvocationList() ?? [])
        {
            // 表示側の失敗で、進行中の削除と反映の結果を変えません。
            try { handler(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }

    private sealed class Run(long executionId)
    {
        internal long ExecutionId { get; } = executionId;
        internal volatile bool IsCancelled;
        internal bool IsApplying;
    }
}
