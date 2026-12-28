using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using BeMusicSeeker.Diagnostics;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views.Dialogs;
using Ribbit.Logging;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 捕捉した起動入力からLibraryとPlaylistの組を構築します。
/// </summary>
internal interface IStartupLibraryFactory
{
    /// <summary>
    /// 変更不能な起動profileからLibraryを構築します。
    /// </summary>
    /// <param name="libraryProfile">今回の起動で捕捉したprofile。</param>
    /// <returns>構築したLibrary。</returns>
    BMSLibrary CreateBmsLibrary(LibraryProfile libraryProfile);

    /// <summary>
    /// 同じprofileから構築したLibraryへPlaylistを接続します。
    /// </summary>
    /// <param name="libraryProfile">今回の起動で捕捉したprofile。</param>
    /// <param name="library">同じ<paramref name="libraryProfile"/>から構築したLibrary。</param>
    /// <returns>構築したPlaylist。</returns>
    BMSPlaylist CreateBmsPlaylist(LibraryProfile libraryProfile, BMSLibrary library);
}

/// <summary>
/// 構築済みの組を画面側の利用主体へ接続します。
/// </summary>
internal interface IStartupLibraryApplicationPort
{
    /// <summary>
    /// 組の構築成功後にLibraryを接続し、受理済み初期化の権限を同じ操作へ渡します。
    /// </summary>
    /// <param name="library">起動入力から構築したライブラリ。</param>
    /// <param name="capability">必須手続きの受付から得た生存権限。本番の起動・再構築では常に渡します。nullは受付を持たない直接の接続で、非待機取得します。</param>
    void AttachStartupLibrary(BMSLibrary library, LibraryFileMutationCapability capability = null);

    /// <summary>
    /// 構築が完了したLibraryとPlaylistを画面の利用主体へ接続します。
    /// </summary>
    /// <param name="services">今回構築した組。</param>
    void AttachStartupServices(StartupLibraryServices services);
}

/// <summary>
/// 事前検査、配置・DB準備、バックアップとモデルの組の構築・退役順を所有します。
/// </summary>
internal sealed class StartupLibraryConstructionOwner
{
    private readonly IStartupLibraryFactory factory;

    /// <summary>
    /// モデルの組を構築する依存を接続します。
    /// </summary>
    /// <param name="factory">LibraryとPlaylistを構築するfactory。</param>
    internal StartupLibraryConstructionOwner(IStartupLibraryFactory factory)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    private static BmsLibraryOptionsSnapshot CreateStartupDirectoryPreflightOptions(
        StartupSettingsSnapshot startupSettings,
        CustomFolderOutputSettingsSnapshot customFolderSettings)
    {
        if (startupSettings == null)
        {
            throw new ArgumentNullException(nameof(startupSettings));
        }

        return new BmsLibraryOptionsSnapshot
        {
            OperationModeLR2DB = startupSettings.OperationModeLR2DB,
            LR2RootPath = startupSettings.LR2RootPath,
            LR2CustomFolderOutputBaseDir = startupSettings.LR2CustomFolderOutputBaseDir,
            LR2CustomFolderAdditionalOutputBaseDirs = CustomFolderOutputBaseRegistry
                .DeserializeBaseDirectories(startupSettings.LR2CustomFolderAdditionalOutputBaseDirs),
            LR2CustomFolderAdditionalOutputBaseDirsSerialized = startupSettings.LR2CustomFolderAdditionalOutputBaseDirs,
            LR2CustomFolderOutputBaseDirRootType = customFolderSettings?.LR2CustomFolderOutputBaseDirRootType
        };
    }

    private static LibraryDirectoryPreflightRequest CreateStartupDirectoryPreflightRequest(
        StartupSettingsSnapshot startupSettings,
        CustomFolderOutputSettingsSnapshot customFolderSettings,
        Lr2ConfigOwner startupLr2Config)
    {
        if (startupSettings == null)
        {
            throw new ArgumentNullException(nameof(startupSettings));
        }

        BmsLibraryOptionsSnapshot options = CreateStartupDirectoryPreflightOptions(
            startupSettings,
            customFolderSettings);
        IReadOnlyList<string> registeredRoots = startupSettings.OperationModeLR2DB
            ? (startupLr2Config ?? throw new ArgumentNullException(nameof(startupLr2Config)))
                .Capture().CapturePhysicalRoots()
            : startupSettings.StandaloneBmsRootPaths;
        return new LibraryDirectoryPreflightService().CreateRequest(
            registeredRoots,
            registeredRoots,
            options);
    }

    /// <summary>設定XMLと登録先を副作用のない作業スレッドで検査し、同じXML入力を構築へ渡します。</summary>
    internal static Task<(bool ConfigValid, Lr2ConfigOwner Config)> PrepareDirectoriesAsync(
        StartupSettingsSnapshot startupSettings,
        CustomFolderOutputSettingsSnapshot customFolderSettings, Lr2ConfigSession configSession)
    {
        return Task.Run(() =>
        {
            Lr2ConfigOwner config = null;
            if (startupSettings.OperationModeLR2DB
                && !configSession.TryResolve(startupSettings.LR2ConfigXmlPath, startupSettings.LR2RootPath, out config))
            {
                // 検査入力を構成できない場合は設定不備へ戻し、空ルートでの検査成功にしません。
                return (ConfigValid: false, Config: (Lr2ConfigOwner)null);
            }
            // 同じ設定XMLのまま実効ルートが変わった環境も、今回捕捉した実効ルートで登録を解釈します。
            config?.BindLr2Root(startupSettings.LR2RootPath);

            LibraryDirectoryPreflightRequest request = CreateStartupDirectoryPreflightRequest(
                startupSettings,
                customFolderSettings,
                config);
            IReadOnlyList<string> registeredRoots = startupSettings.OperationModeLR2DB
                ? config.Capture().CapturePhysicalRoots() : startupSettings.StandaloneBmsRootPaths;
            LibraryDirectoryPreflightService.ValidateSettingsAcceptance(registeredRoots, request,
                CreateStartupDirectoryPreflightOptions(startupSettings, customFolderSettings));
            new LibraryDirectoryPreflightService().EnsureAvailable(request);
            return (ConfigValid: true, Config: config);
        }).LoggingAndPropagate("StartupDirectoryPreflight");
    }

    /// <summary>
    /// 検証済みの起動設定から、ライブラリが利用するモード別のプロファイルを構成します。
    /// LR2設定は構成の寿命で採用した同じ全文所有者を使用します。
    /// </summary>
    /// <param name="databaseScope">standalone準備と再構築前後で共有するDB所有者。</param>
    internal static LibraryProfile CreateProfile(
        ApplicationDatabaseScope databaseScope,
        StartupSettingsSnapshot startupSettings,
        Lr2ConfigOwner startupLr2Config, ApplicationPathSnapshot paths)
    {
        if (startupSettings.OperationModeLR2DB)
        {
            Lr2ConfigOwner lr2config = startupLr2Config ?? throw new ArgumentNullException(nameof(startupLr2Config));
            lr2config.EnsureDatabaseAutoReloadManualOnly();
            string scoreDbPath = Lr2ScoreDbPathResolver.ResolvePlayerScoreDbPath(startupSettings.LR2RootPath, () => lr2config.Capture().PlayerId);
            return new LibraryProfile(
                operationModeLR2DB: true,
                songDbPath: startupSettings.LR2SongDBPath,
                searchRoots: [],
                lr2ConfigOwner: lr2config,
                lr2ScoreDbPath: scoreDbPath);
        }

        StandaloneLibraryDatabaseEnsureResult standaloneSongDb = StandaloneLibraryDatabase.EnsurePortableSongDb(
            databaseScope, paths);
        return new LibraryProfile(
            operationModeLR2DB: false,
            songDbPath: standaloneSongDb.SongDbPath,
            searchRoots: startupSettings.StandaloneBmsRootPaths,
            lr2ConfigOwner: null,
            lr2ScoreDbPath: null,
            startupRequiredFileScanReason: standaloneSongDb.RequiresInitialLibraryBuild ? standaloneSongDb.InitialLibraryBuildReason : null);
    }

    /// <summary>検証済み設定の通常出力先を、親受付内で同じLR2設定へ一度登録します。</summary>
    internal static void RepairCustomFolderSearchRoots(
        StartupSettingsSnapshot startupSettings,
        Lr2ConfigOwner startupLr2Config)
    {
        if (!startupSettings.OperationModeLR2DB)
        {
            return;
        }

        ArgumentNullException.ThrowIfNull(startupLr2Config);
        // ディレクトリ準備はXML排他外で済ませ、純粋な登録差分だけを渡します。
        IReadOnlyList<string> before = startupLr2Config.CaptureSaved().RegisteredRoots;
        var draft = LR2Config.CreateRootPlanningDocument(startupLr2Config.ConfigFilePath, startupLr2Config.Lr2RootPath, before);
        CustomFolderOutputBaseSearchRootSyncService.RepairNormalOutputBaseRoots(draft,
            startupSettings.LR2CustomFolderOutputBaseDir, startupSettings.LR2CustomFolderAdditionalOutputBaseDirs);
        startupLr2Config.SaveRoots(new Lr2RootChange(before, draft.GetBMSSearchDirectoriesForChangeTracking()));
    }

    /// <summary>
    /// 既存の非致命的バックアップを実行し、受付外へ渡す変更不能な通知を返します。
    /// 保存失敗の元原因は対象を添えて診断し、通知へ渡します。
    /// 最適化用の列挙・公開後の最適化と任意診断の失敗では、実公開済みの保存結果を変更しません。
    /// </summary>
    /// <param name="startupSettings">今回の起動で捕捉した設定。</param>
    /// <returns>公開前の保存失敗、世代削除警告、または保存後の最適化未完了を伝える通知。</returns>
    /// <param name="databaseScope">全playerのscore最適化を同じ構成の排他と寿命で所有します。</param>
    /// <param name="progress">保存を始めた後の段階の任意の通知先。作業スレッドで呼び、処理の終端では必ずnullを渡します。例外は結果に影響しません。</param>
    /// <param name="trace">起動前半の性能記録。省略時は記録しません。</param>
    internal static async Task<IReadOnlyList<UiMessageRequest>> PrepareBackupAsync(ApplicationDatabaseScope databaseScope, StartupSettingsSnapshot startupSettings,
        Action<BackupStageNotification> progress = null, StartupPreparationTrace trace = null)
    {
        trace ??= StartupPreparationTrace.Disabled;
        List<UiMessageRequest> notifications = [];
        if (!startupSettings.OperationModeLR2DB || !startupSettings.IsLR2BackupEnabled)
        {
            trace.WriteSkipped("backup", startupSettings.OperationModeLR2DB ? "disabled" : "standalone");
        }
        if (startupSettings.OperationModeLR2DB && startupSettings.IsLR2BackupEnabled)
        {
            // 実効ルートが決まらない環境ではスコアDBの場所が分からないため、スコアDBだけを対象から外します。
            // 空のルートから相対パスを作ると、現在ディレクトリ配下を誤って対象にするためです。
            bool scoreDirectoryKnown = !string.IsNullOrWhiteSpace(startupSettings.LR2RootPath);
            Backup.Target lR2BackupTarget = scoreDirectoryKnown
                ? startupSettings.LR2BackupTarget : startupSettings.LR2BackupTarget & ~Backup.Target.ScoreDB;
            string scoreDirectoryPath = scoreDirectoryKnown
                ? Path.Combine(startupSettings.LR2RootPath, "LR2files", "Database", "Score") : null;
            void ObserveStage(BackupStageNotification notification)
            {
                WriteBackupStage(trace, notification);
                progress?.Invoke(notification);
            }

            using StartupPreparationTrace.Span span = trace.Begin("backup");
            long queued = Stopwatch.GetTimestamp();
            long workStarted = 0L;
            long workEnded = 0L;
            (Backup.BackupSaveResult backupSaveResult, bool optimizationFailed) = await Task.Run(() =>
            {
                workStarted = Stopwatch.GetTimestamp();
                try
                {
                    Backup.BackupSaveResult result = Backup.SaveSelectedBackupsWithResult(
                        startupSettings.LR2BackupPath,
                        new TimeSpan(startupSettings.LR2BackupSpan, 0, 0, 0),
                        startupSettings.LR2BackupNum,
                        lR2BackupTarget,
                        startupSettings.LR2ConfigXmlPath,
                        startupSettings.LR2SongDBPath,
                        scoreDirectoryPath,
                        ObserveStage);
                    if (!result.Saved)
                    {
                        return (result, false);
                    }

                    try
                    {
                        string songDBPath = lR2BackupTarget.HasFlag(Backup.Target.SongDB)
                            && LongPathFileSystem.FileExists(startupSettings.LR2SongDBPath)
                            ? startupSettings.LR2SongDBPath : null;
                        // 列挙途中の失敗で一部のDBだけを最適化しないよう、全件を先に実体化します。
                        List<string> scoreDBPaths = [];
                        if (lR2BackupTarget.HasFlag(Backup.Target.ScoreDB) && LongPathFileSystem.DirectoryExists(scoreDirectoryPath))
                        {
                            using StartupPreparationTrace.Span enumeration = trace.Begin("backup_score_enumeration");
                            scoreDBPaths = [.. LongPathFileSystem.EnumerateFiles(scoreDirectoryPath, "*.db", SearchOption.AllDirectories)];
                            enumeration?.Complete(result: "count=" + scoreDBPaths.Count);
                        }
                        return (result, !Backup.RebuildDatabase(databaseScope, songDBPath, scoreDBPaths, ObserveStage));
                    }
                    catch (Exception exception)
                    {
                        ReportOptionalBackupFailureBestEffort(exception, $"Startup backup optimization failed: songPath={startupSettings.LR2SongDBPath}, scoreDirectoryPath={scoreDirectoryPath}");
                        return (result, true);
                    }
                }
                catch (Exception ex)
                {
                    return (Backup.BackupSaveResult.Failure(ex), false);
                }
                finally
                {
                    workEnded = Stopwatch.GetTimestamp();
                    EndBackupProgressBestEffort(progress);
                }
            }).LoggingAndPropagate("Initialize");
            span?.Complete(
                DescribeBackupOutcome(backupSaveResult, optimizationFailed),
                "queueMs=" + (long)Stopwatch.GetElapsedTime(queued, workStarted).TotalMilliseconds
                    + " workMs=" + (long)Stopwatch.GetElapsedTime(workStarted, workEnded).TotalMilliseconds
                    + " resumeMs=" + (long)Stopwatch.GetElapsedTime(workEnded).TotalMilliseconds
                    + " warnings=" + backupSaveResult.Warnings.Count);
            if (optimizationFailed)
            {
                notifications.Add(new(BeMusicSeeker.Properties.Resources.Warn_LR2BackupOptimizationIncomplete, BeMusicSeeker.Properties.Resources.Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK));
            }
            if (backupSaveResult != null)
            {
                foreach (string warning in backupSaveResult.Warnings)
                {
                    notifications.Add(new(warning, BeMusicSeeker.Properties.Resources.Warning, UiDialogButton.OK, UiDialogIcon.Exclamation, UiDialogDefaultResult.OK));
                }
                if (backupSaveResult.FailureException != null)
                {
                    ReportOptionalBackupFailureBestEffort(backupSaveResult.FailureException,
                        $"Startup backup save failed: destination={startupSettings.LR2BackupPath}, targets={lR2BackupTarget}");
                    notifications.Add(new(BeMusicSeeker.Properties.Resources.Msg_failed_backups + Environment.NewLine + backupSaveResult.FailureException.Message, BeMusicSeeker.Properties.Resources.Error, UiDialogButton.OK, UiDialogIcon.Hand, UiDialogDefaultResult.OK));
                }
            }
        }
        return Array.AsReadOnly(notifications.ToArray());
    }

    private static string DescribeBackupOutcome(Backup.BackupSaveResult result, bool optimizationFailed)
    {
        if (result.FailureException != null) { return "save_failed"; }
        if (result.Saved) { return optimizationFailed ? "saved_optimization_failed" : "saved"; }
        return result.SkipReason == BackupSkipReason.NotDue ? "skipped reason=not_due" : "skipped reason=no_target";
    }

    /// <summary>段階を性能ログへ記録します。DBは種別と通番だけで識別し、ファイル名を出力しません。</summary>
    private static void WriteBackupStage(StartupPreparationTrace trace, BackupStageNotification notification)
    {
        if (!trace.IsEnabled) { return; }
        string phase = notification.Stage switch
        {
            BackupStage.Copy => "backup_copy",
            BackupStage.Publish => "backup_publish",
            BackupStage.Prune => "backup_prune",
            BackupStage.OpenDatabase => "backup_db_open",
            BackupStage.Vacuum => "backup_db_vacuum",
            _ => "backup_db_reindex"
        };
        string details = notification.DatabaseKind == BackupDatabaseKind.None ? null
            : "dbKind=" + (notification.DatabaseKind == BackupDatabaseKind.Song ? "song" : "score") + " dbOrdinal=" + notification.DatabaseOrdinal;
        if (notification.State == BackupStageState.Started)
        {
            trace.WriteStart(phase, details);
            return;
        }
        trace.WriteEnd(phase, notification.State == BackupStageState.Completed ? "completed" : "failed", notification.ElapsedMilliseconds, details);
    }

    private static void EndBackupProgressBestEffort(Action<BackupStageNotification> progress)
    {
        try
        {
            progress?.Invoke(null);
        }
        catch
        {
            // 任意の進捗表示の故障でバックアップ結果を変更しません。
        }
    }

    private static void ReportOptionalBackupFailureBestEffort(Exception exception, string message)
    {
        try
        {
            NLogWrapper.FileLogger?.Warn(exception, message);
        }
        catch
        {
            // 診断の成否で元のバックアップ結果を変更しません。
        }
    }

    /// <summary>
    /// 捕捉した起動入力でライブラリとプレイリストを順に構築・接続し、共通権限を初期化へ渡します。
    /// </summary>
    /// <param name="libraryProfile">今回捕捉した変更不能なprofile。</param>
    /// <param name="applicationPort">画面への接続境界。</param>
    /// <param name="capability">必須手続きの受付から得た生存権限。本番の起動・再構築では常に渡します。</param>
    /// <param name="previousLibrary">構築成功後に停止する旧Library。構築失敗では生存させます。</param>
    /// <param name="previousPlaylist">構築成功後に停止する旧Playlist。</param>
    /// <returns>画面へ接続した新しい組。</returns>
    internal StartupLibraryServices CreateAndApply(
        LibraryProfile libraryProfile,
        IStartupLibraryApplicationPort applicationPort, LibraryFileMutationCapability capability = null,
        BMSLibrary previousLibrary = null, BMSPlaylist previousPlaylist = null)
    {
        if (libraryProfile == null)
        {
            throw new ArgumentNullException(nameof(libraryProfile));
        }
        if (applicationPort == null)
        {
            throw new ArgumentNullException(nameof(applicationPort));
        }

        BMSLibrary library = factory.CreateBmsLibrary(libraryProfile)
            ?? throw new InvalidOperationException("Startup library factory returned null.");
        BMSPlaylist playlist;
        try { playlist = factory.CreateBmsPlaylist(libraryProfile, library) ?? throw new InvalidOperationException("Startup playlist factory returned null."); }
        catch { if (!ReferenceEquals(previousLibrary, library)) { library.RequestStop("construction_failed"); } throw; }
        StartupLibraryServices services = new(libraryProfile, library, playlist);
        if (!ReferenceEquals(previousLibrary, library)) { previousLibrary?.RequestStop("service_replaced"); }
        if (!ReferenceEquals(previousPlaylist, playlist)) { previousPlaylist?.RequestStop("service_replaced"); }
        applicationPort.AttachStartupLibrary(library, capability);
        applicationPort.AttachStartupServices(services);
        return services;
    }
}

/// <summary>
/// LibraryとPlaylistの構築成功後に渡す変更不能な組です。
/// </summary>
internal sealed class StartupLibraryServices
{
    /// <summary>
    /// 同じprofileで構築したモデルの組を保持します。
    /// </summary>
    /// <param name="profile">両モデルで使用したprofile。</param>
    /// <param name="library">構築したLibrary。</param>
    /// <param name="playlist">構築したPlaylist。</param>
    internal StartupLibraryServices(LibraryProfile profile, BMSLibrary library, BMSPlaylist playlist)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Library = library ?? throw new ArgumentNullException(nameof(library));
        Playlist = playlist ?? throw new ArgumentNullException(nameof(playlist));
    }

    /// <summary>
    /// 両モデルで使用したprofileを取得します。
    /// </summary>
    internal LibraryProfile Profile { get; }

    /// <summary>
    /// Playlistに接続したLibraryを取得します。
    /// </summary>
    internal BMSLibrary Library { get; }

    /// <summary>
    /// 同じ<see cref="Library"/>へ接続したPlaylistを取得します。
    /// </summary>
    internal BMSPlaylist Playlist { get; }
}
