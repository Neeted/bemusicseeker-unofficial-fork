using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>
/// 文字コードの指定・再判定を、準備や操作として同期で実行する補助です。呼出しから戻った時点で保存と公開が終わっています。
/// 取消・読込み失敗・保存の失敗を空の成功に置き換えず、テストを失敗させます。
/// </summary>
internal static class LibraryEncodingTestSupport
{
    /// <summary>所持譜面と明示した保留項目へ、文字コードを指定します。<paramref name="encoding"/> が空ならマークです。</summary>
    internal static MaintenanceWorkflowResult AssignEncoding(
        this BMSLibrary library,
        IEnumerable<ChartFile> charts,
        string encoding = "",
        IReadOnlyList<PackageChartEntry>? pendingEntries = null,
        bool redetect = false)
    {
        var readFailures = new MaintenanceReadFailureCollector();
        MaintenanceWorkflowResult result = library.ApplyEncodingOperation(
            charts, redetect, encoding, pendingEntries: pendingEntries, readFailures: readFailures);
        if (result.Canceled || readFailures.Count > 0)
        {
            throw new InvalidOperationException(
                "Encoding operation did not complete (canceled=" + result.Canceled + ", readFailures=" + readFailures.Count + ").");
        }
        return result;
    }

    /// <summary>所持譜面と明示した保留項目へ、文字コード再判定を行います。</summary>
    internal static MaintenanceWorkflowResult RedetectEncoding(
        this BMSLibrary library,
        IEnumerable<ChartFile> charts,
        IReadOnlyList<PackageChartEntry>? pendingEntries = null)
        => library.AssignEncoding(charts, string.Empty, pendingEntries, redetect: true);
}
