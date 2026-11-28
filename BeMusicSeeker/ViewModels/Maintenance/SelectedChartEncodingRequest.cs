using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 選択した譜面への文字コード操作の要求です。文字コードの指定、修正済みとしてマーク、文字コード再判定を、
/// 同じ対象の選別（文字コード修正の権限があるBMSだけ）で表します。BMSONと権限のない行は対象にしません。
/// </summary>
internal sealed class SelectedChartEncodingRequest
{
    /// <param name="targets">選択した行の対象。</param>
    /// <param name="encoding">指定する文字コード名。空ならマーク（<paramref name="redetect"/> が偽のとき）です。</param>
    /// <param name="redetect">真なら保存済みの指定を捨てて自動判定で決め直す文字コード再判定です。</param>
    internal SelectedChartEncodingRequest(
        IEnumerable<ChartOperationTarget> targets,
        string encoding,
        bool redetect = false)
    {
        ChartOperationTarget[] eligible = [.. (targets ?? [])
            .Where(target => target?.HasCapability(ChartOperationCapabilities.RunBmsEncodingFix) == true
                && ChartFileKindResolver.IsBmsChartFile(target.Chart))];
        Charts = [.. eligible.Select(target => target.Chart)];
        PendingEntries = [.. eligible.Where(target => target.IsPending && target.PackageEntry != null)
            .Select(target => target.PackageEntry).Distinct()];
        Encoding = encoding ?? string.Empty;
        Redetect = redetect;
    }

    internal IReadOnlyList<ChartFile> Charts { get; }

    /// <summary>選択時の保留項目参照です。所持tokenへの逆照合や全保留検索には使いません。</summary>
    internal IReadOnlyList<PackageChartEntry> PendingEntries { get; }

    /// <summary>指定する文字コード名です。空はマークを表します。</summary>
    internal string Encoding { get; }

    /// <summary>文字コード再判定なら真です。</summary>
    internal bool Redetect { get; }

    internal bool HasTargets => Charts.Count > 0;
}
