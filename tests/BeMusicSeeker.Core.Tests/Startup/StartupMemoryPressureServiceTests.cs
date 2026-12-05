using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class StartupMemoryPressureServiceTests
{
    /// <summary>保証：起動時に実行中のプロセスからプライベートバイト数とワーキングセットの両方を取得できる。</summary>
    [TestMethod]
    public void CaptureSnapshot_ReadsCurrentProcessMemory()
    {
        StartupMemorySnapshot snapshot = StartupMemoryPressureService.CaptureSnapshot();

        Assert.IsGreaterThan(0L, snapshot.PrivateBytes);
        Assert.IsGreaterThan(0L, snapshot.WorkingSet);
    }

    /// <summary>
    /// 保証：起動のメモリ診断へ渡したフェーズ・地点・各メモリ量・GC回数を欠落や取り違えなくログへ出力する。
    /// </summary>
    [TestMethod]
    public void BuildCheckpointLog_IncludesMemoryCounters()
    {
        var snapshot = new StartupMemorySnapshot(10L, 20L, 30L, 1, 2, 3);

        string log = StartupMemoryPressureService.BuildCheckpointLog("file_diff", "after", snapshot);

        StringAssert.StartsWith(log, "startup_memory_checkpoint");
        StringAssert.Contains(log, "phase=file_diff");
        StringAssert.Contains(log, "point=after");
        StringAssert.Contains(log, "privateBytes=10");
        StringAssert.Contains(log, "workingSet=20");
        StringAssert.Contains(log, "managedBytes=30");
        StringAssert.Contains(log, "gen0=1");
        StringAssert.Contains(log, "gen1=2");
        StringAssert.Contains(log, "gen2=3");
    }

}
