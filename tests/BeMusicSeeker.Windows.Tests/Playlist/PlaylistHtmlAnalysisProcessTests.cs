namespace BeMusicSeeker.Tests;

/// <summary>収集HTML解析の実WindowsプロセスとIPCの境界を、既存probeの所有Job内で検証します。</summary>
[TestClass]
public sealed class PlaylistHtmlAnalysisProcessTests
{
    /// <summary>親の実行取消をprobeの待機と回収へ伝えます。</summary>
    // MSTestのproperty injectionにより、各ケースの実行前に非nullとなります。
    public TestContext TestContext { get; set; } = null!;

    /// <summary>実製品の解析専用モードで候補順・役割・種類を往復させ、解析子の遅延起動、操作内再利用と操作間の分離、操作終端での回収を確認します。</summary>
    [TestMethod]
    public Task ProductWorkerReusesProcessWithinOneOperationOnly()
        => RunAsync(nameof(ProductWorkerReusesProcessWithinOneOperationOnly));

    /// <summary>同じ操作の二つの解析を制御し、固定10秒で期限切れの解析子だけを停止し、実行中の他方と後続の候補が成功することを確認します。</summary>
    [TestMethod]
    public Task DeadlineStopsOnlyOverdueWorkerAndLaterRequestsContinue()
        => RunAsync(nameof(DeadlineStopsOnlyOverdueWorkerAndLaterRequestsContinue));

    /// <summary>外部取消と操作終了の取消で、解析中の実プロセスとpipeが回収され、操作内に残る待機中の解析子も終端で回収されることを確認します。</summary>
    [TestMethod]
    public Task CancellationAndOperationEndReapWorkingAndIdleChildren()
        => RunAsync(nameof(CancellationAndOperationEndReapWorkingAndIdleChildren));

    /// <summary>本文の転送中に取り消し、通信の切断を故障に変えず、元の取消トークンと解析子・パイプの回収を確認します。</summary>
    [TestMethod]
    public Task CancellationDuringBodyTransferPreservesCallerToken()
        => RunAsync(nameof(CancellationDuringBodyTransferPreservesCallerToken));

    /// <summary>子の起動、本文の受信、結果の送信を個別に止め、各区間の時間が10秒の解析期限に入らないことを確認します。</summary>
    [TestMethod]
    public Task DeadlineExcludesStartupAndPipeTransfers()
        => RunAsync(nameof(DeadlineExcludesStartupAndPipeTransfers));

    /// <summary>実プロセスを起動できない場合と、応答途中でプロセスが終了した場合に、期限切れの候補なしで代替されないことを確認します。</summary>
    [TestMethod]
    public Task StartupAndIpcFailuresRemainFailures()
        => RunAsync(nameof(StartupAndIpcFailuresRemainFailures));

    private Task RunAsync(string caseName)
        => WindowsProcessProbeRunner.RunAsync("playlist-html", caseName, TestContext.CancellationToken);
}
