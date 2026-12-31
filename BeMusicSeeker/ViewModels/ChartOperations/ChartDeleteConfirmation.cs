using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

/// <summary>譜面の削除を始める前の、一回の確認に表示する変更不能な内容です。</summary>
internal sealed class ChartDeleteConfirmationRequest
{
    /// <summary>確認の内容を固定します。</summary>
    /// <param name="isPending">保留譜面の削除か。フォルダの可否は削除の直前に調べるため、保留では一覧を持ちません。</param>
    /// <param name="sendToRecycleBin">ごみ箱へ移動するか。false は元に戻せない完全な削除です。</param>
    /// <param name="chartCount">削除する譜面数。</param>
    /// <param name="deletableFolderPaths">譜面がなくなり、フォルダごと削除できるフォルダ。</param>
    /// <param name="protectedFolderPaths">最後の登録ルートまたは現在の導入先を含み、フォルダごと削除できないフォルダ。</param>
    internal ChartDeleteConfirmationRequest(bool isPending, bool sendToRecycleBin, int chartCount,
        IEnumerable<string> deletableFolderPaths = null, IEnumerable<string> protectedFolderPaths = null)
    {
        IsPending = isPending;
        SendToRecycleBin = sendToRecycleBin;
        ChartCount = chartCount;
        DeletableFolderPaths = Array.AsReadOnly((deletableFolderPaths ?? []).ToArray());
        ProtectedFolderPaths = Array.AsReadOnly((protectedFolderPaths ?? []).ToArray());
    }

    internal bool IsPending { get; }

    internal bool SendToRecycleBin { get; }

    internal int ChartCount { get; }

    internal IReadOnlyList<string> DeletableFolderPaths { get; }

    internal IReadOnlyList<string> ProtectedFolderPaths { get; }

    /// <summary>フォルダごとの削除を選ぶチェックを表示するかどうかです。</summary>
    internal bool OffersWholeFolderDeletion => IsPending || DeletableFolderPaths.Count > 0 || ProtectedFolderPaths.Count > 0;

    /// <summary>チェックの初期値です。元に戻せない削除では、範囲を広げる選択を利用者に委ねます。</summary>
    internal bool DeletesWholeFoldersByDefault => SendToRecycleBin;

    /// <summary>既定のボタンを実行にするかどうかです。それ以外はキャンセルを既定にします。</summary>
    internal bool IsAcceptDefault => IsPending && SendToRecycleBin;
}

/// <summary>譜面の削除の確認を表示する窓口です。</summary>
internal interface IChartDeleteConfirmationDialogPort
{
    /// <summary>確認を一回表示します。受理した場合の値は、譜面がなくなるフォルダをフォルダごと削除するかどうかです。</summary>
    Task<UiInteractionResult<bool>> ShowAsync(ChartDeleteConfirmationRequest request);
}
