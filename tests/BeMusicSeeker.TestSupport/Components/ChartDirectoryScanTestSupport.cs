using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実ファイルの走査結果を、複数のテストへ同じ条件で渡します。</summary>
internal static class ChartDirectoryScanTestSupport
{
    /// <summary>指定rootを製品と同じ列挙境界で走査します。不完全な走査は空の結果へ置き換えず、準備の失敗にします。</summary>
    internal static ChartScanResult BuildFromRoots(IEnumerable<string> roots)
    {
        Assert.IsTrue(ChartDirectoryScanBuilder.TryBuildFromRoots(roots, out ChartScanResult result, out string failureReason), failureReason);
        return result;
    }
}
