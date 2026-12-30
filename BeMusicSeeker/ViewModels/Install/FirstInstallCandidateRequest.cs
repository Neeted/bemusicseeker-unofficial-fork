using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>保持済みの先頭候補を導入先へ一括設定する対象です。保留と所持の出自を混ぜずに渡します。</summary>
internal sealed class FirstInstallCandidateRequest
{
    private FirstInstallCandidateRequest(IReadOnlyList<PackageChartEntry> entries, bool isOwnedChartEdit)
    {
        Entries = entries;
        IsOwnedChartEdit = isOwnedChartEdit;
    }

    /// <summary>選択順の対象項目です。</summary>
    internal IReadOnlyList<PackageChartEntry> Entries { get; }

    /// <summary>全件確認の所持譜面だけを対象にする場合はtrueです。</summary>
    internal bool IsOwnedChartEdit { get; }

    /// <summary>保留一覧の選択から要求を作ります。保留項目がなければfalseを返します。</summary>
    internal static bool TryCreatePending(IEnumerable<ChartOperationTarget> targets, out FirstInstallCandidateRequest request)
        => TryCreate((targets ?? [])
            .Where(target => target?.PackageEntry?.Chart != null && target.HasCapability(ChartOperationCapabilities.UpdateInstallDestination))
            .Select(target => target.PackageEntry), isOwnedChartEdit: false, out request);

    /// <summary>リソース不足チェックの選択から要求を作ります。所持譜面がなければfalseを返します。</summary>
    internal static bool TryCreateOwned(IEnumerable<ChartOperationTarget> targets, out FirstInstallCandidateRequest request)
        => TryCreate((targets ?? [])
            .Where(target => target?.Chart != null && target.IsOwned && target.PackageEntry == null
                && target.HasCapability(ChartOperationCapabilities.RepairInstalledLocation))
            .Select(target => target.ToPackageChartEntry()), isOwnedChartEdit: true, out request);

    private static bool TryCreate(IEnumerable<PackageChartEntry> entries, bool isOwnedChartEdit, out FirstInstallCandidateRequest request)
    {
        PackageChartEntry[] captured = [.. entries];
        request = captured.Length == 0 ? null : new FirstInstallCandidateRequest(captured, isOwnedChartEdit);
        return request != null;
    }
}
