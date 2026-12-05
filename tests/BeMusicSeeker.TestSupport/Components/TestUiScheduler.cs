using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>
/// Keeps headless tests deterministic without changing the production WPF scheduler contract.
/// </summary>
internal sealed class TestUiScheduler : IUiScheduler
{
    private readonly WpfUiScheduler scheduler;

    /// <summary>Dispatcherがない場合は本番アダプターのインライン実行契約で動くテスト窓口を作ります。</summary>
    internal TestUiScheduler(Func<Dispatcher?> dispatcherProvider)
    {
        scheduler = new WpfUiScheduler(dispatcherProvider ?? throw new ArgumentNullException(nameof(dispatcherProvider)));
    }

    /// <summary>
    /// 既定の窓口を作ります。構築スレッドが共有WPFホストのDispatcherスレッドならそのDispatcherを使い、それ以外はDispatcherを持たない本番アダプターのインライン実行契約で動かします。
    /// </summary>
    internal static TestUiScheduler CreateDefault() => new(ResolveOwnedDispatcher);

    /// <summary>
    /// 呼出しスレッドが共有WPFホストのDispatcherスレッドならそのDispatcherを、それ以外はnullを返します。
    /// </summary>
    /// <remarks>
    /// <c>Dispatcher.CurrentDispatcher</c>は、MSTestのworkerのようにメッセージポンプを持たないスレッドでも新しいDispatcherを作って捕捉させます。
    /// そのDispatcherへ予約した操作は実行されず、継続がプールスレッドへ移ってからの同期実行は戻りません。
    /// 共有ホストの未起動時にここでホストを起動せず、<see cref="Application.Current"/>が所有するDispatcherだけを対象にします。
    /// </remarks>
    internal static Dispatcher? ResolveOwnedDispatcher()
        => Application.Current?.Dispatcher is { } dispatcher && dispatcher.CheckAccess() ? dispatcher : null;

    public bool IsAvailable => scheduler.IsAvailable;

    public bool CanExecuteInline => scheduler.CanExecuteInline;

    public bool CheckAccess() => scheduler.CheckAccess();

    public IUiScheduledOperation Schedule(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => scheduler.Schedule(action, priority);

    public void Invoke(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => scheduler.Invoke(action, priority);

    public T Invoke<T>(Func<T> action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => scheduler.Invoke(action, priority);

    public Task InvokeAsync(Action action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => scheduler.InvokeAsync(action, priority);

    public Task InvokeAsync(Func<Task> action, UiSchedulePriority priority = UiSchedulePriority.Normal)
        => scheduler.InvokeAsync(action, priority);
}

internal static class TestApplicationContext
{
    /// <summary>フォールバックなしで確定済みの、管理一時領域の確定結果です。headless構成の既定値です。</summary>
    internal static Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> CompletedResolution { get; }
        = Task.FromResult(new BeMusicSeeker.Runtime.TemporaryDirectoryResolution(null, Path.Combine(Path.GetTempPath(), "BeMusicSeeker"), null));

    /// <param name="resolution">管理一時領域の確定結果。未指定ならフォールバックなしで完了済みを返し、テストはフォールバックや未完了を差し込めます。</param>
    internal static IApplicationLifetimePort CreateLifetime(bool firstStartup = false, Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution>? resolution = null)
        => new TestApplicationLifetime(firstStartup, resolution);

    internal static ICultureCatalog CreateCultureCatalog()
        => new TestCultureCatalog();
}

internal sealed class TestApplicationLifetime : IApplicationLifetimePort
{
    private bool firstStartup;
    private readonly Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> resolution;

    internal TestApplicationLifetime(bool firstStartup = false, Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution>? resolution = null)
    {
        this.firstStartup = firstStartup;
        this.resolution = resolution ?? TestApplicationContext.CompletedResolution;
    }

    public bool IsFirstStartup => firstStartup;

    public void CompleteFirstStartup() => firstStartup = false;

    public void MarkCoordinatedShutdownStarted(string reason)
    {
    }

    public void ExitForUnrestoredDestination(System.Exception failure)
        => throw new System.InvalidOperationException("Unexpected unrestored destination exit.", failure);

    /// <summary>テストが所有する一時入力は各fixtureで回収し、アプリ全体の回収を行いません。</summary>
    public Task CompleteTemporaryDirectoriesAsync(Action<string, Exception> logWarning) => Task.CompletedTask;

    /// <summary>注入された確定結果を返します。既定はフォールバックなしで確定済みです。</summary>
    public Task<BeMusicSeeker.Runtime.TemporaryDirectoryResolution> GetTemporaryDirectoryResolutionAsync() => resolution;

    public void RequestShutdown()
    {
    }

    public Task RestartApplicationAsync() => Task.CompletedTask;
}

internal sealed class TestCultureCatalog : ICultureCatalog
{
    internal TestCultureCatalog(IReadOnlyDictionary<string, string>? cultures = null)
    {
        Cultures = cultures
            ?? new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
            {
                ["Default(日本語)"] = "ja-JP",
                ["English"] = "en-US"
            });
    }

    public IReadOnlyDictionary<string, string> Cultures { get; }
}
