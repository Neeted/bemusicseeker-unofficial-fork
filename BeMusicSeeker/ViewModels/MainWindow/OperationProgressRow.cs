using System;

namespace BeMusicSeeker.ViewModels;

/// <summary>処理ごとの表示値と、その行にだけ適用する末尾操作を保持します。</summary>
/// <param name="Key">表示する仕事の固定識別。</param>
/// <param name="Label">処理名、状態と件数。</param>
/// <param name="Detail">実行中の対象。</param>
/// <param name="Value">処理済み数。</param>
/// <param name="Maximum">確定した総数。ゲージ用に1以上へ正規化します。</param>
/// <param name="IsIndeterminate">実行中に総数が未確定か。</param>
/// <param name="Action">その行にだけ適用する操作。</param>
/// <param name="ToolTip">表示全文に加えて提示する診断理由。</param>
/// <param name="ParentKey">所属する親行。独立処理では空文字。</param>
/// <param name="HasGauge">実行中または件数付き進捗としてゲージを表示するか。</param>
public sealed record OperationProgressRow(
    string Key,
    string Label,
    string Detail,
    double Value = 0,
    double Maximum = 1,
    bool IsIndeterminate = false,
    OperationProgressAction Action = OperationProgressAction.None,
    string ToolTip = "",
    string ParentKey = "",
    bool HasGauge = true)
{
    /// <summary>親に所属する子処理かを取得します。</summary>
    public bool IsChild => !string.IsNullOrEmpty(ParentKey);

    /// <summary>省略された対象と診断理由を参照できるツールチップを取得します。</summary>
    public string FullText => Label + ElapsedSuffix + " " + Detail + (string.IsNullOrWhiteSpace(ToolTip) ? string.Empty : "\n" + ToolTip);

    /// <summary>処理名の後ろに表示する経過時間です。経過表示を持つ行だけ、区切りの空白と操作全体の時間を返します。</summary>
    public string ElapsedSuffix { get; init; } = string.Empty;

    /// <summary>末尾の取消操作を表示するかを取得します。</summary>
    public bool CanCancel => Action is OperationProgressAction.CancelInstall
        or OperationProgressAction.CancelUrlDownload or OperationProgressAction.CancelMaintenance
        or OperationProgressAction.CancelStartupUpdate or OperationProgressAction.CancelScoreViewerRegistration
        or OperationProgressAction.CancelChartDeletion;

    /// <summary>導入行に表示したバッチの識別です。</summary>
    internal Guid InstallBatchId { get; init; }

    /// <summary>URL取得、保守、登録または削除の表示を生んだ実行の識別です。</summary>
    internal long ExecutionId { get; init; }

    /// <summary>同じ表示行で同じ操作を継続できるかを判定します。</summary>
    internal bool HasSameInteraction(OperationProgressRow other) => Key == other.Key && Action == other.Action
        && InstallBatchId == other.InstallBatchId && ExecutionId == other.ExecutionId;
}

/// <summary>表示行から既存の管理主体へ渡す操作を識別します。</summary>
public enum OperationProgressAction
{
    None,
    CancelInstall,
    CancelUrlDownload,
    CancelMaintenance,
    CancelStartupUpdate,
    /// <summary>譜面ビューア登録の後続処理を中断します。</summary>
    CancelScoreViewerRegistration,
    /// <summary>譜面削除の未処理の対象を取り消します。</summary>
    CancelChartDeletion
}
