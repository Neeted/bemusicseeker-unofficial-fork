using BeMusicSeeker.Models;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Tests;

/// <summary>Windowsテストホストの構成と、スイッチ未設定プロセスでの製品既定を検査します。</summary>
[TestClass]
public sealed class SQLiteDurableSyncConfigurationTests
{
    // MSTestのproperty injectionでテストメソッド実行前に非nullが保証されます。
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Windowsテストホストで製品のfactoryから開いた接続のsynchronousが0（OFF）であることを保証します。
    /// Windows.Testsのcsprojからスイッチ設定が欠落し、確定ごとのディスク同期がテストプロセスに残る誤りを検出します。
    /// </summary>
    [TestMethod]
    public void WindowsTestHostDisablesDurableSyncOnFactoryConnections()
    {
        var scope = new ApplicationDatabaseScope();
        using SQLiteConnectionEx connection = scope.OpenProviderConnection(":memory:");
        Assert.AreEqual(0, connection.ExecuteScalar<int>("PRAGMA synchronous;"));
    }

    /// <summary>
    /// スイッチ未設定のfresh processで、8種のfactory接続のsynchronousがSQLiteの既定値（0以外）と一致することを保証します。
    /// 製品が既定で同期設定を変更する誤りと、スイッチが製品側に漏れる誤りを検出します。
    /// </summary>
    [TestMethod]
    public Task FactoryConnectionsKeepSqliteDefaultSyncWithoutSwitch()
        => WindowsProcessProbeRunner.RunAsync("sqlite-sync", "FactoryConnectionsKeepSqliteDefaultSyncWithoutSwitch", TestContext.CancellationToken);
}
