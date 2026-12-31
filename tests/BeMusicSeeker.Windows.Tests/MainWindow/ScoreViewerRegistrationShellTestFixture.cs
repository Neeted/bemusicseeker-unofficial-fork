using System.Collections.Frozen;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using BeMusicSeeker.Views.Dialogs;

namespace BeMusicSeeker.Tests;

/// <summary>通信と通知を記録用境界へ置き換え、登録・進捗・終了を標準構成の実所有者で接続します。</summary>
internal sealed class ScoreViewerRegistrationShellTestFixture : IScoreViewerRegistrationGateway, IExternalShellGateway
{
    private readonly List<string> queriedHashes = [];
    private readonly List<UploadRequest> uploads = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<ExternalShellRequest> shellRequests = new();
    private readonly TaskCompletionSource queryRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource uploadRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int publicHashRequestCount;

    /// <summary>公開一覧の応答を返す通信窓口です。未指定の場合は公開一覧の照会を許しません。</summary>
    internal Func<CancellationToken, Task<FrozenSet<string>>>? PublicHashesRequest { get; init; }

    /// <summary>公開一覧の通信窓口が呼ばれた回数です。応答が保留中でも参照できます。</summary>
    internal int PublicHashRequestCount => Volatile.Read(ref publicHashRequestCount);

    /// <summary>照会中に進捗を観測する場合に、保留する照会の通し番号を指定します。</summary>
    internal int? HeldQueryNumber { get; init; }

    /// <summary>保留した照会へ実登録処理が達したことを通知します。</summary>
    internal TaskCompletionSource QueryEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>最初の送信が受け取った実ファイルのパスを、応答を返す前に通知します。</summary>
    internal TaskCompletionSource<string> UploadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>登録の実終端後に照合する照会要求です。</summary>
    internal IReadOnlyList<string> QueriedHashes => queriedHashes;

    /// <summary>登録の実終端後に照合する送信要求です。</summary>
    internal IReadOnlyList<string> UploadedPaths => uploads.Select(upload => upload.Path).ToArray();

    /// <summary>実送信の終端後に、送信開始時点のファイル名と送信内容を照合するための記録です。</summary>
    internal IReadOnlyList<UploadRequest> Uploads => uploads;

    /// <summary>送信窓口でコピー先が削除される前に取得したパスとバイト列です。</summary>
    internal sealed record UploadRequest(string Path, byte[] Bytes);

    /// <summary>ブラウザーなどを実際に起動せず、外部シェル窓口へ渡された要求を観測します。</summary>
    internal IReadOnlyList<ExternalShellRequest> ShellRequests => shellRequests.ToArray();

    /// <summary>標準構成の確認へ同意し、確認と通知の要求を記録します。</summary>
    internal PlaylistWorkspaceFixturePorts.PlaylistWorkspaceDialogService Dialogs { get; } =
        new() { ConfirmationResult = UiDialogResult.FromMessageBoxResult(MessageBoxResult.Yes) };

    /// <summary>表示・終了・共有資源の復元を共通ハーネスで回収し、未解放の通信を終了前に解放します。</summary>
    internal void Run(TestWindowPresentationScope scope,
        Action<MainWindowViewModel, MainWindow, Task> test,
        Action? observeShutdownRequest = null,
        ApplicationPathSnapshot? paths = null,
        Action<MainWindowViewModel, Settings>? beforeShow = null,
        IUiDialogService? dialogService = null)
    {
        Settings settings = TestSettingsFactory.CreateIsolatedSettings(values =>
        {
            values.OperationModeLR2DB = false;
            values.ShowScoreViewerRegisterConfirmMsg = true;
        });
        var lifetime = new MainWindowPresentationTestHarness.PresentationApplicationLifetime(observeShutdownRequest);
        MainWindowViewModel viewModel = new ApplicationComposition(
            runtimeOptions: MainWindowViewModelTestFactory.CreateRuntimeOptions(paths),
            settingsEditSession: new NoOpSettingsEditSession(settings),
            uiScheduler: new TestUiScheduler(() => TestUiDispatcherHost.Dispatcher),
            applicationLifetime: lifetime,
            cultureCatalog: TestApplicationContext.CreateCultureCatalog(),
            externalShellGateway: this,
            scoreViewerRegistrationGateway: this,
            playlistWorkspaceDialogService: Dialogs,
            dialogService: dialogService ?? UndeclaredDialogs.Create())
            .CreateMainWindowViewModelForTest();
        var ownership = new MainWindowTestLifetime(viewModel, lifetime.ShutdownRequested.Task);
        ownership.Run(() =>
        {
            try
            {
                MainWindowPresentationTestHarness.PrepareConstructorOnlyShell(viewModel);
                viewModel.StartupUpdateWorkflow.NotifyClosing();
                viewModel.ProgressHub.StartupProgress.SetStartupUiInteractionBlocked(false);
                beforeShow?.Invoke(viewModel, settings);
                MainWindow window = ownership.CreateWindow(() => new MainWindow(viewModel));
                MainWindowViewHostTests.ShowMainWindow(scope, window);
                test(viewModel, window, lifetime.ShutdownRequested.Task);
            }
            finally
            {
                ReleaseQuery();
                ReleaseUpload();
            }
        });
    }

    /// <summary>ケースが所有するディレクトリへ、登録のMD5と実バイト列が一致するBMSを作ります。</summary>
    internal static ChartFile CreateChart(string root, string title)
    {
        string path = Path.Combine(root, title + ".bms");
        File.WriteAllText(path, $"#PLAYER 1\r\n#TITLE {title}\r\n#BPM 120\r\n#00111:01\r\n");
        return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
    }

    /// <summary>保留した個別照会から未登録の応答を返せるようにします。</summary>
    internal void ReleaseQuery() => queryRelease.TrySetResult();

    /// <summary>保留した最初の送信から成功の応答を返せるようにします。</summary>
    internal void ReleaseUpload() => uploadRelease.TrySetResult();

    Task<FrozenSet<string>> IScoreViewerRegistrationGateway.GetPublicHashesAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref publicHashRequestCount);
        return PublicHashesRequest?.Invoke(cancellationToken)
            ?? throw new NotSupportedException("このテストで公開一覧を照会する設定がありません。");
    }

    ScoreViewerChartStatus IScoreViewerRegistrationGateway.QueryStatus(string hash)
    {
        queriedHashes.Add(hash);
        if (HeldQueryNumber == queriedHashes.Count)
        {
            QueryEntered.TrySetResult();
            queryRelease.Task.GetAwaiter().GetResult();
        }
        return ScoreViewerChartStatus.NotFound;
    }

    ScoreViewerUploadResponse IScoreViewerRegistrationGateway.Upload(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        uploads.Add(new(path, bytes));
        if (UploadEntered.TrySetResult(path))
        {
            uploadRelease.Task.GetAwaiter().GetResult();
        }
        return ScoreViewerUploadResponse.Success(Convert.ToHexStringLower(MD5.HashData(bytes)));
    }

    void IExternalShellGateway.Open(ExternalShellRequest request) => shellRequests.Enqueue(request);

    ExplorerOpenResult IExternalShellGateway.OpenFileAndSelect(string filePath) => throw new NotSupportedException();

    ExplorerOpenResult IExternalShellGateway.OpenDirectory(string directoryPath) => throw new NotSupportedException();

    bool IExternalShellGateway.TryOpenDirectoryWithExplorerProcess(string directoryPath, out string failureReason)
        => throw new NotSupportedException();
}
