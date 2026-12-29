using System.Globalization;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views.Dialogs;
using static BeMusicSeeker.TestSupport.Components.StartupLibraryConstructionTestSupport;
namespace BeMusicSeeker.Tests;


[TestClass]
public sealed class StartupLibraryFailureContractTests
{
    private readonly ApplicationDatabaseScope databaseScope = new();

    /// <summary>
    /// 保証：入れ子の不正score.dbの最適化失敗は保存維持の警告を一回返し、保存失敗通知へ変換しません。世代削除警告も共存し、公開bytesと元Scoreを保持します。
    /// </summary>
    /// <remarks>起動ownerから実保存・再帰列挙・SQLite最適化を通し、通常テストの専用FSと小さい実DBで通知の生産と公開内容を確認します。段階は失敗で一度だけ閉じて後続を通知せず、性能ログへパスとDB名を出しません。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PrepareBackupAsync_OptimizationFailurePreservesPublishedScoreBytesWithoutSaveFailureNotification(bool pruneFailure)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string temporaryRoot = Path.Combine(caseWorkspace.RootDirectory, "BeMusicSeeker_StartupLibraryOwner_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        string songDbPath = Path.Combine(temporaryRoot, "song.db");
        string scoreDirectoryPath = Path.Combine(temporaryRoot, "LR2files", "Database", "Score");
        string nestedScoreDirectoryPath = Path.Combine(scoreDirectoryPath, "player", "nested");
        string scoreDbPath = Path.Combine(nestedScoreDirectoryPath, "score.db");
        string backupRoot = Path.Combine(temporaryRoot, "backups");
        string oldGeneration = Path.Combine(backupRoot, DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string oldFile = Path.Combine(oldGeneration, "sentinel.db");
        byte[] scoreBytes = [110, 111, 116, 45, 97, 45, 115, 113, 108, 105, 116, 101, 45, 100, 98];
        try
        {
            CreateSongDatabase(databaseScope, songDbPath);
            Directory.CreateDirectory(nestedScoreDirectoryPath);
            Directory.CreateDirectory(backupRoot);
            File.WriteAllBytes(scoreDbPath, scoreBytes);
            if (pruneFailure)
            {
                Directory.CreateDirectory(oldGeneration);
                File.WriteAllText(oldFile, "old-content");
                File.SetAttributes(oldFile, FileAttributes.ReadOnly);
            }
            var settings = new StartupSettingsSnapshot
            {
                OperationModeLR2DB = true,
                IsLR2BackupEnabled = true,
                LR2BackupTarget = Backup.Target.SongDB | Backup.Target.ScoreDB,
                LR2RootPath = temporaryRoot,
                LR2SongDBPath = songDbPath,
                LR2BackupPath = backupRoot,
                LR2BackupSpan = 1,
                LR2BackupNum = 1
            };

            var observation = new BackupObservation();
            IReadOnlyList<UiMessageRequest> notifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(databaseScope, settings,
                observation.Observe, observation.Trace);

            string publishedDirectory = Path.Combine(backupRoot, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Assert.IsTrue(File.Exists(Path.Combine(publishedDirectory, "song.db")));
            CollectionAssert.AreEqual(scoreBytes, File.ReadAllBytes(Path.Combine(publishedDirectory, "Score", "player", "nested", "score.db")));
            CollectionAssert.AreEqual(scoreBytes, File.ReadAllBytes(scoreDbPath));
            Assert.AreEqual(pruneFailure ? 2 : 1, notifications.Count);
            Assert.AreEqual(1, notifications.Count(notification => notification.MessageBoxText == Properties.Resources.Warn_LR2BackupOptimizationIncomplete));
            Assert.IsTrue(notifications.All(notification => notification.Caption == Properties.Resources.Warning));
            if (pruneFailure)
            {
                Assert.AreEqual(1, notifications.Count(notification => notification.MessageBoxText == string.Format(Properties.Resources.Warn_FileOrDirDeleteFailed, oldGeneration)));
                Assert.AreEqual("old-content", File.ReadAllText(oldFile));
                Assert.AreEqual(BackupStageState.Completed, observation.Stages.Single(stage => stage.Stage == BackupStage.Prune && stage.State != BackupStageState.Started).State,
                    "一部の旧世代の削除失敗は警告で扱い、整理自体は終端まで進みます。");
            }
            observation.AssertStagesArePaired();
            Assert.AreEqual(BackupStageState.Failed, observation.Stages[^1].State);
            Assert.AreEqual(BackupDatabaseKind.Score, observation.Stages[^1].DatabaseKind);
            Assert.AreEqual(1, observation.Stages.Count(stage => stage.State == BackupStageState.Failed));
            Assert.IsFalse(observation.Stages.Any(stage => stage.DatabaseKind == BackupDatabaseKind.Score && stage.Stage == BackupStage.Reindex));
            observation.AssertLogMatchesStages(temporaryRoot, "score.db", "song.db");
            StringAssert.Contains(observation.BackupEnd, "outcome=saved_optimization_failed");
            StringAssert.Contains(observation.BackupEnd, "warnings=" + (pruneFailure ? 1 : 0));
        }
        finally
        {
            if (File.Exists(oldFile))
            {
                File.SetAttributes(oldFile, FileAttributes.Normal);
            }
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    /// <summary>
    /// 保証：実効LR2ルートが空の起動時バックアップは、スコアDBのディレクトリを対象から外して song.db の保存を続け、失敗も警告も通知しない。
    /// 対象がスコアDBだけなら何も保存しない。空のルートから相対パスを作り、スコアDBの欠損として保存全体を失敗させる誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(Backup.Target.SongDB | Backup.Target.ScoreDB, true, DisplayName = "song.db とスコアDB")]
    [DataRow(Backup.Target.ScoreDB, false, DisplayName = "スコアDBだけ")]
    public async Task PrepareBackupAsync_EmptyEffectiveRootExcludesOnlyScoreDirectory(Backup.Target target, bool songSaved)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace.RootDirectory, "BeMusicSeeker_StartupLibraryOwner_" + Guid.NewGuid().ToString("N"));
        string song = Path.Combine(root, "data", "song.db");
        string backups = Path.Combine(root, "backups");
        Directory.CreateDirectory(Path.GetDirectoryName(song)!);
        Directory.CreateDirectory(backups);
        CreateSongDatabase(databaseScope, song);
        var settings = new StartupSettingsSnapshot
        {
            OperationModeLR2DB = true,
            IsLR2BackupEnabled = true,
            LR2BackupTarget = target,
            LR2RootPath = string.Empty,
            LR2SongDBPath = song,
            LR2BackupPath = backups,
            LR2BackupSpan = 1,
            LR2BackupNum = 1
        };

        var observation = new BackupObservation();
        IReadOnlyList<UiMessageRequest> notifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(databaseScope, settings,
            observation.Observe, observation.Trace);

        Assert.AreEqual(0, notifications.Count);
        string today = Path.Combine(backups, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (songSaved)
        {
            CollectionAssert.AreEqual(new[] { Path.Combine(today, "song.db") }, Directory.GetFileSystemEntries(today));
        }
        else
        {
            Assert.AreEqual(0, Directory.GetFileSystemEntries(backups).Length);
            Assert.AreEqual(0, observation.Stages.Count);
            StringAssert.Contains(observation.BackupEnd, "outcome=skipped reason=no_target");
        }
        Assert.AreEqual(1, observation.ProgressEnds);
    }

    /// <summary>正常な実song・score DBは保存後に最適化して警告を出さず、同日保存済みなら不正SQLiteでも最適化せず公開済み・元の内容を保持します。</summary>
    /// <remarks>
    /// 段階の通知は、公開・旧世代の整理・VACUUMの前後で実際の状態を読んで照合します。後からまとめた通知、公開前の最適化、DBの取違え、省略時の段階の通知を検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PrepareBackupAsync_SuccessAndSameDaySkipDoNotWarn(bool alreadySavedToday)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Path.Combine(caseWorkspace.RootDirectory, "BeMusicSeeker_StartupLibraryOwner_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string song = Path.Combine(root, "song.db");
        string scoreDirectory = Path.Combine(root, "LR2files", "Database", "Score");
        string score = Path.Combine(scoreDirectory, "score.db");
        string backups = Path.Combine(root, "backups");
        string today = Path.Combine(backups, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string expired = Path.Combine(backups, DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        string privateScore = Path.Combine(scoreDirectory, "private-player.db");
        try
        {
            Directory.CreateDirectory(scoreDirectory);
            Directory.CreateDirectory(backups);
            if (alreadySavedToday)
            {
                File.WriteAllText(song, "invalid-song");
                File.WriteAllText(score, "invalid-score");
                Directory.CreateDirectory(today);
                File.WriteAllText(Path.Combine(today, "sentinel.db"), "published-content");
            }
            else
            {
                CreateSongDatabase(databaseScope, song);
                using LR2ScoreDBExtended scoreDb = databaseScope.OpenScoreWrite(score);
                scoreDb.Execute("CREATE TABLE user_data(value TEXT);");
                scoreDb.Execute("INSERT INTO user_data VALUES ('score-content');");
                CreateScoreDatabaseWithFreePages(privateScore);
                Directory.CreateDirectory(expired);
            }
            byte[] songBytes = File.ReadAllBytes(song);
            byte[] scoreBytes = File.ReadAllBytes(score);
            var settings = new StartupSettingsSnapshot
            {
                OperationModeLR2DB = true,
                IsLR2BackupEnabled = true,
                LR2BackupTarget = Backup.Target.SongDB | Backup.Target.ScoreDB,
                LR2RootPath = root,
                LR2SongDBPath = song,
                LR2BackupPath = backups,
                LR2BackupSpan = 1,
                LR2BackupNum = 1
            };

            var observation = new BackupObservation
            {
                // 通知先の例外は製品が隔離するため、ここでは表明せず、終端後に照合する状態だけを記録します。
                ReadState = stage => stage.Stage switch
                {
                    BackupStage.Publish => Directory.Exists(today),
                    BackupStage.Prune => Directory.Exists(expired),
                    BackupStage.Vacuum when stage.DatabaseName == "private-player.db" => ReadFreePages(privateScore) > 0,
                    _ => null
                }
            };
            IReadOnlyList<UiMessageRequest> notifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(databaseScope, settings,
                observation.Observe, observation.Trace);

            Assert.AreEqual(1, observation.ProgressEnds);
            Assert.AreEqual(0, notifications.Count);
            Assert.AreEqual(1, Directory.GetDirectories(backups).Length);
            if (alreadySavedToday)
            {
                CollectionAssert.AreEqual(songBytes, File.ReadAllBytes(song));
                CollectionAssert.AreEqual(scoreBytes, File.ReadAllBytes(score));
                Assert.AreEqual("published-content", File.ReadAllText(Path.Combine(today, "sentinel.db")));
                Assert.AreEqual(1, Directory.GetFileSystemEntries(today).Length);
                Assert.AreEqual(0, observation.Stages.Count);
                Assert.IsFalse(observation.Log.Any(line => line.Contains("phase=backup_", StringComparison.Ordinal)));
                StringAssert.Contains(observation.BackupEnd, "outcome=skipped reason=not_due");
            }
            else
            {
                CollectionAssert.AreEqual(songBytes, File.ReadAllBytes(Path.Combine(today, "song.db")));
                CollectionAssert.AreEqual(scoreBytes, File.ReadAllBytes(Path.Combine(today, "Score", "score.db")));
                using LR2ScoreDBExtended scoreDb = databaseScope.OpenScoreWrite(score);
                Assert.AreEqual("score-content", scoreDb.ExecuteScalar<string>("SELECT value FROM user_data;"));
                observation.AssertStagesArePaired();
                Assert.IsTrue(observation.Stages.All(stage => stage.State != BackupStageState.Failed));
                CollectionAssert.AreEqual(
                    new[]
                    {
                        (BackupStage.Copy, BackupDatabaseKind.None), (BackupStage.Publish, BackupDatabaseKind.None), (BackupStage.Prune, BackupDatabaseKind.None),
                        (BackupStage.OpenDatabase, BackupDatabaseKind.Song), (BackupStage.Vacuum, BackupDatabaseKind.Song), (BackupStage.Reindex, BackupDatabaseKind.Song),
                        (BackupStage.OpenDatabase, BackupDatabaseKind.Score), (BackupStage.Vacuum, BackupDatabaseKind.Score), (BackupStage.Reindex, BackupDatabaseKind.Score),
                        (BackupStage.OpenDatabase, BackupDatabaseKind.Score), (BackupStage.Vacuum, BackupDatabaseKind.Score), (BackupStage.Reindex, BackupDatabaseKind.Score)
                    },
                    observation.Stages.Where(stage => stage.State == BackupStageState.Started).Select(stage => (stage.Stage, stage.DatabaseKind)).ToArray());
                IGrouping<int, BackupStageNotification>[] scores = observation.Stages.Where(stage => stage.DatabaseKind == BackupDatabaseKind.Score).GroupBy(stage => stage.DatabaseOrdinal).ToArray();
                Assert.AreEqual(2, scores.Length);
                Assert.IsTrue(scores.All(group => group.Count() == 6 && group.Select(stage => stage.DatabaseName).Distinct().Count() == 1));
                CollectionAssert.AreEquivalent(new[] { "score.db", "private-player.db" }, scores.Select(group => group.First().DatabaseName).ToArray());
                CollectionAssert.AreEqual(
                    new[]
                    {
                        (BackupStage.Publish, BackupStageState.Started, false), (BackupStage.Publish, BackupStageState.Completed, true),
                        (BackupStage.Prune, BackupStageState.Started, true), (BackupStage.Prune, BackupStageState.Completed, false),
                        (BackupStage.Vacuum, BackupStageState.Started, true), (BackupStage.Vacuum, BackupStageState.Completed, false)
                    },
                    observation.States);
                observation.AssertLogMatchesStages(root, "private-player", "score.db", "song.db");
                StringAssert.Contains(observation.BackupEnd, "outcome=saved ");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>保証：無効または単独動作の起動では、保存が成立する入力でもバックアップを呼ばず、無効の理由だけを記録します。</summary>
    [TestMethod]
    [DataRow(true, false, "disabled", DisplayName = "LR2連携・無効")]
    [DataRow(false, true, "standalone", DisplayName = "単独動作")]
    public async Task PrepareBackupAsync_InactiveBackupRecordsOnlySkipReason(bool lr2Mode, bool enabled, string reason)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string song = Path.Combine(caseWorkspace.RootDirectory, "song.db");
        string backups = Path.Combine(caseWorkspace.RootDirectory, "backups");
        Directory.CreateDirectory(backups);
        CreateSongDatabase(databaseScope, song);
        var observation = new BackupObservation();

        IReadOnlyList<UiMessageRequest> notifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(databaseScope, new StartupSettingsSnapshot
        {
            OperationModeLR2DB = lr2Mode,
            IsLR2BackupEnabled = enabled,
            LR2BackupTarget = Backup.Target.SongDB,
            LR2SongDBPath = song,
            LR2BackupPath = backups,
            LR2BackupSpan = 1,
            LR2BackupNum = 1
        }, observation.Observe, observation.Trace);

        Assert.AreEqual(0, notifications.Count);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(backups).Length);
        Assert.AreEqual(0, observation.Stages.Count);
        string line = observation.Log.Single();
        StringAssert.Contains(line, "phase=backup state=skipped");
        StringAssert.Contains(line, "reason=" + reason);
        Assert.IsFalse(line.Contains("elapsedMs=", StringComparison.Ordinal), "実行していない処理に所要時間を付けません。");
    }

    /// <summary>
    /// 保証：進捗の通知先と性能ログの出力先が毎回例外を投げても、保存・最適化・利用者通知は変わりません。
    /// 公開後の通知例外を保存失敗へ、最適化中の通知例外を最適化失敗へ、失敗通知の例外を元の失敗原因へ置き換える誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "成功")]
    [DataRow(true, DisplayName = "コピー失敗")]
    public async Task PrepareBackupAsync_ThrowingObserversDoNotChangeResult(bool copyFails)
    {
        using var caseWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = caseWorkspace.RootDirectory;
        string song = Path.Combine(root, "song.db");
        string scoreDirectory = Path.Combine(root, "LR2files", "Database", "Score");
        string score = Path.Combine(scoreDirectory, "player.db");
        string backups = Path.Combine(root, "backups");
        Directory.CreateDirectory(scoreDirectory);
        Directory.CreateDirectory(backups);
        CreateSongDatabase(databaseScope, song);
        CreateScoreDatabaseWithFreePages(score);
        byte[] scoreBytes = File.ReadAllBytes(score);
        Assert.IsTrue(ReadFreePages(score) > 0);
        var observation = new BackupObservation { ObserverFailure = "observer-failure" };
        using FileStream? locked = copyFails ? new FileStream(song, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;

        IReadOnlyList<UiMessageRequest> notifications = await StartupLibraryConstructionOwner.PrepareBackupAsync(databaseScope, new StartupSettingsSnapshot
        {
            OperationModeLR2DB = true,
            IsLR2BackupEnabled = true,
            LR2BackupTarget = Backup.Target.SongDB | Backup.Target.ScoreDB,
            LR2RootPath = root,
            LR2SongDBPath = song,
            LR2BackupPath = backups,
            LR2BackupSpan = 1,
            LR2BackupNum = 1
        }, observation.Observe, observation.Trace);

        observation.AssertStagesArePaired();
        observation.AssertLogMatchesStages(root, "player.db", "song.db");
        Assert.AreEqual(1, observation.ProgressEnds);
        if (copyFails)
        {
            CollectionAssert.AreEqual(new[] { BackupStageState.Started, BackupStageState.Failed }, observation.Stages.Select(stage => stage.State).ToArray());
            Assert.IsTrue(observation.Stages.All(stage => stage.Stage == BackupStage.Copy));
            string message = notifications.Single().MessageBoxText;
            StringAssert.StartsWith(message, Properties.Resources.Msg_failed_backups);
            Assert.IsFalse(message.Contains("observer-failure", StringComparison.Ordinal), "通知先の例外で元の失敗原因を置き換えません。");
            Assert.AreEqual(0, Directory.GetFileSystemEntries(backups).Length);
            StringAssert.Contains(observation.BackupEnd, "outcome=save_failed");
        }
        else
        {
            Assert.AreEqual(0, notifications.Count);
            string today = Path.Combine(backups, DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            CollectionAssert.AreEqual(scoreBytes, File.ReadAllBytes(Path.Combine(today, "Score", "player.db")));
            Assert.AreEqual(0, ReadFreePages(score));
            Assert.AreEqual((BackupStage.Reindex, BackupDatabaseKind.Score, BackupStageState.Completed),
                (observation.Stages[^1].Stage, observation.Stages[^1].DatabaseKind, observation.Stages[^1].State));
            StringAssert.Contains(observation.BackupEnd, "outcome=saved ");
        }
    }

    private void CreateScoreDatabaseWithFreePages(string path)
    {
        using LR2ScoreDBExtended db = databaseScope.OpenScoreWrite(path);
        db.Execute("CREATE TABLE filler(value BLOB);");
        db.Execute("INSERT INTO filler VALUES (zeroblob(65536));");
        db.Execute("DELETE FROM filler;");
    }

    private long ReadFreePages(string path)
    {
        using LR2ScoreDBExtended db = databaseScope.OpenScoreReadOnly(path);
        return db.ExecuteScalar<long>("PRAGMA freelist_count;");
    }

    /// <summary>段階の通知と性能ログを届いた順に記録します。通知は作業スレッドで同期に届くため、対象のTaskの終端後に読みます。</summary>
    private sealed class BackupObservation
    {
        internal BackupObservation() => Trace = new StartupPreparationTrace(line => { Log.Add(line); ThrowIfRequested(); }, "attempt=1");

        internal StartupPreparationTrace Trace { get; }
        internal List<BackupStageNotification> Stages { get; } = [];
        internal List<(BackupStage Stage, BackupStageState State, bool Value)> States { get; } = [];
        internal List<string> Log { get; } = [];
        internal int ProgressEnds { get; private set; }
        internal Func<BackupStageNotification, bool?>? ReadState { get; init; }
        internal string? ObserverFailure { get; init; }
        internal string BackupEnd => Log.Single(line => line.Contains("phase=backup state=end", StringComparison.Ordinal));

        internal void Observe(BackupStageNotification? notification)
        {
            if (notification == null) { ProgressEnds++; }
            else
            {
                Stages.Add(notification);
                if (ReadState?.Invoke(notification) is { } value) { States.Add((notification.Stage, notification.State, value)); }
            }
            ThrowIfRequested();
        }

        internal void AssertStagesArePaired()
        {
            Assert.IsTrue(Stages.Count > 0 && Stages.Count % 2 == 0);
            for (int index = 0; index < Stages.Count; index += 2)
            {
                BackupStageNotification started = Stages[index];
                BackupStageNotification ended = Stages[index + 1];
                Assert.AreEqual(BackupStageState.Started, started.State);
                Assert.AreNotEqual(BackupStageState.Started, ended.State);
                Assert.IsTrue(ended.ElapsedMilliseconds >= 0L);
                Assert.AreEqual(started, ended with { State = started.State, ElapsedMilliseconds = started.ElapsedMilliseconds });
            }
        }

        /// <summary>通知した段階だけが同じ順序と結果で記録され、秘匿する文字列がどの行にもないことを確認します。</summary>
        internal void AssertLogMatchesStages(params string[] secrets)
        {
            string[] lines = [.. Log.Where(line => line.Contains("phase=backup_", StringComparison.Ordinal)
                && !line.Contains("phase=backup_score_enumeration", StringComparison.Ordinal))];
            Assert.AreEqual(Stages.Count, lines.Length);
            for (int index = 0; index < lines.Length; index++)
            {
                BackupStageNotification stage = Stages[index];
                bool started = stage.State == BackupStageState.Started;
                StringAssert.Contains(lines[index], started ? " state=start " : " state=end ");
                Assert.AreEqual(!started, lines[index].Contains(" elapsedMs=", StringComparison.Ordinal));
                if (!started) { StringAssert.Contains(lines[index], stage.State == BackupStageState.Failed ? "outcome=failed" : "outcome=completed"); }
                Assert.AreEqual(stage.DatabaseKind != BackupDatabaseKind.None, lines[index].Contains(" dbOrdinal=" + stage.DatabaseOrdinal, StringComparison.Ordinal));
            }
            foreach (string secret in secrets)
            {
                Assert.IsFalse(Log.Any(line => line.Contains(secret, StringComparison.OrdinalIgnoreCase)), secret);
            }
        }

        private void ThrowIfRequested()
        {
            if (ObserverFailure != null) { throw new InvalidOperationException(ObserverFailure); }
        }
    }
}
