using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using SQLite;

namespace BeMusicSeeker.WindowsProcessProbe;

/// <summary>スイッチ未設定のfresh processで、製品のSQLite接続が既定の同期設定を保つことを観測します。</summary>
internal static class SQLiteDurableSyncProbe
{
    internal const string DefaultSyncCase = "FactoryConnectionsKeepSqliteDefaultSyncWithoutSwitch";

    /// <summary>固定caseだけを実行し、全表明と作業領域の回収後に成功結果を公開します。</summary>
    internal static int Run(string caseName)
    {
        try
        {
            if (caseName != DefaultSyncCase) { throw new ArgumentException("未知のsqlite-sync caseです: " + caseName); }
            RunDefaultSyncCase();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 2;
        }
        Program.WriteResult(new { Case = caseName, Passed = true });
        return 0;
    }

    private static void RunDefaultSyncCase()
    {
        if (AppContext.TryGetSwitch("BeMusicSeeker.Testing.DisableSQLiteDurableSync", out _))
        {
            throw new InvalidOperationException("probeのruntime構成にスイッチが定義されています。");
        }
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string songPath = Path.Combine(workspace.RootDirectory, "song.db");
        string scorePath = Path.Combine(workspace.RootDirectory, "score.db");
        var scope = new ApplicationDatabaseScope();
        using (scope.OpenProviderConnection(songPath)) { }
        using (scope.OpenProviderConnection(scorePath)) { }

        // 製品を経由しない生の接続で、このSQLiteの既定値を測る。0なら比較が意味を持たない。
        int fileDefault = ReadRawDefault(songPath);
        int memoryDefault = ReadRawDefault(":memory:");
        if (fileDefault == 0 || memoryDefault == 0)
        {
            throw new InvalidOperationException($"SQLiteの既定のsynchronousが0です。file={fileDefault}, memory={memoryDefault}");
        }

        var observed = new List<(string Name, int Actual, int Expected)>();
        void Observe(string name, SQLiteConnection connection, int expected) =>
            observed.Add((name, connection.ExecuteScalar<int>("PRAGMA synchronous;"), expected));
        using (scope.OpenSongWrite(songPath, c => Observe("song-write", c, fileDefault))) { }
        using (scope.OpenSongReadOnly(songPath, c => Observe("song-readonly", c, fileDefault))) { }
        using (scope.OpenScoreWrite(scorePath, c => Observe("score-write", c, fileDefault))) { }
        using (scope.OpenScoreReadOnly(scorePath, c => Observe("score-readonly", c, fileDefault))) { }
        using (scope.OpenReadOnly(songPath, c => Observe("general-readonly", c, fileDefault))) { }
        using (scope.OpenProviderConnection(songPath, initialize: c => Observe("provider-file", c, fileDefault))) { }
        using (scope.OpenProviderConnection(songPath, SQLiteOpenFlags.ReadOnly | SQLiteOpenFlags.FullMutex,
            c => Observe("provider-file-readonly", c, fileDefault))) { }
        using (scope.OpenProviderConnection(":memory:", initialize: c => Observe("provider-memory", c, memoryDefault))) { }

        if (observed.Count != 8) { throw new InvalidOperationException("観測した接続が8種に揃いません: " + observed.Count); }
        string[] mismatches = [.. observed.Where(item => item.Actual != item.Expected)
            .Select(item => $"{item.Name}: actual={item.Actual}, expected={item.Expected}")];
        if (mismatches.Length > 0) { throw new InvalidOperationException(string.Join(Environment.NewLine, mismatches)); }
    }

    private static int ReadRawDefault(string path)
    {
        using var raw = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create);
        return raw.ExecuteScalar<int>("PRAGMA synchronous;");
    }
}
