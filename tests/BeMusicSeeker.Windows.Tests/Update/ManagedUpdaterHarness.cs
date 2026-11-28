using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using BeMusicSeeker.TestSupport.Components.Update;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using static BeMusicSeeker.TestSupport.Components.Update.UpdaterPackageTestSupport;

namespace BeMusicSeeker.Tests;

/// <summary>
/// managed更新ツールのfixtureを同一プロセスへ読み込み、再試行の入口・ファイル操作・<c>ApplyUpdate</c>を反射で呼ぶ共通の準備です。
/// 時刻と待機だけを呼出し単位で代替し、実ファイル・実ハンドルはそのまま使います。
/// </summary>
internal static class ManagedUpdaterHarness
{
    internal const string OldApp = "old-app";
    internal const string NewApp = "new-app";

    private static readonly Lazy<Assembly> Updater = new(() => Assembly.LoadFrom(AssemblyPath));

    internal static string AssemblyPath => Path.Combine(
        AppContext.BaseDirectory, "fixtures", "windows-process-probe", "fixtures", "managed-updater", "BeMusicSeeker.Updater.dll");

    internal static Type Program => Updater.Value.GetType("BeMusicSeeker.Updater.Program", throwOnError: true)!;

    internal static Type FileSystem => Updater.Value.GetType("BeMusicSeeker.Updater.UpdaterFileSystem", throwOnError: true)!;

    internal static Type Retry => Updater.Value.GetType("BeMusicSeeker.Updater.UpdaterFileRetry", throwOnError: true)!;

    internal static Type ScopeType => Updater.Value.GetType("BeMusicSeeker.Updater.UpdaterRetryScope", throwOnError: true)!;

    /// <summary>更新ツールの静的メソッドを呼び、反射の包みを外して元の例外を投げます。</summary>
    internal static object? Invoke(Type type, string name, params object?[] arguments)
    {
        MethodInfo method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.Name == name
                && !candidate.IsGenericMethodDefinition
                && candidate.GetParameters().Length == arguments.Length);
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    /// <summary>再試行の入口を、名前で選んだ操作の種類（Common・DirectoryDelete・FileReplace）で呼びます。</summary>
    internal static T Run<T>(string scopeName, Func<T> operation)
    {
        MethodInfo run = Retry.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(candidate => candidate.Name == "Run" && candidate.IsGenericMethodDefinition)
            .MakeGenericMethod(typeof(T));
        try
        {
            return (T)run.Invoke(null, [Enum.Parse(ScopeType, scopeName), operation, null])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    /// <summary>終了済みプロセスのPIDを返します。更新ツールの親アプリ終了待ちを即時に通すために使い、起動と回収は<see cref="OwnedProcess"/>で行います。</summary>
    internal static int GetExitedProcessId()
    {
        var deadline = ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30));
        string[] arguments = ["/d", "/q", "/c", "exit /b 0"];
        var process = OwnedProcess.Start(
            new ProcessStartRequest(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", arguments, Environment.SystemDirectory),
            () => ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(10)));
        try
        {
            int id = process.ProcessId;
            process.WaitForExitAsync(deadline).GetAwaiter().GetResult();
            return id;
        }
        finally
        {
            process.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// 旧アプリ（BeMusicSeeker.exe・restart.exe）・新版ZIP・管理ファイル一覧を持つ更新の入力を作り、本番のジャーナル準備まで通します。
    /// 再起動先はファイルの存在だけが使われるため、実行できない固定内容にします。
    /// </summary>
    internal static ManagedUpdate CreateUpdate(TestWorkspace workspace, string? restartArgumentsJson = null, string manifest = "BeMusicSeeker.exe\nrestart.exe", Action<string, string>? customize = null)
    {
        string app = workspace.GetPath("app");
        string source = workspace.GetPath("package-source");
        string package = Path.Combine(app, "update_work", "downloads", "package.zip");
        string backup = Path.Combine(app, "update_backup");
        WriteTextFile(app, "BeMusicSeeker.exe", OldApp);
        WriteTextFile(app, "restart.exe", "old-restart");
        WriteTextFile(app, "update-managed-files.txt", manifest);
        WriteTextFile(source, "BeMusicSeeker.exe", NewApp);
        WriteTextFile(source, "restart.exe", "new-restart");
        WriteTextFile(source, "update-managed-files.txt", manifest);
        customize?.Invoke(app, source);
        Directory.CreateDirectory(Path.GetDirectoryName(package)!);
        ZipFile.CreateFromDirectory(source, package);
        return Prepare(app, package, backup, restartArgumentsJson);
    }

    internal static ManagedUpdate Prepare(string app, string package, string backup, string? restartArgumentsJson = null)
    {
        (Type program, object request) = UpdaterPackageTestSupport.PrepareManagedUpdate(AssemblyPath, GetExitedProcessId(), app, package, backup, restartArgumentsJson);
        return new ManagedUpdate(program, request, app, package, backup);
    }

    /// <summary>実際の更新が使う<c>ApplyUpdate</c>を呼び、失敗した場合は反射の包みを外した元の例外を返します。</summary>
    internal static Exception? ApplyUpdate(ManagedUpdate update, Func<ProcessStartInfo, Process?> startApplication)
    {
        Func<ProcessStartInfo, Process> bridge = startInfo => startApplication(startInfo)!;
        try
        {
            update.Program.GetMethod("ApplyUpdate", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [update.Request, bridge]);
            return null;
        }
        catch (TargetInvocationException exception)
        {
            return exception.InnerException;
        }
    }

    /// <summary>成功した起動の結果として返す、必ず存在する別の実プロセスです（破棄しません）。</summary>
    internal static Process CurrentProcess() => Process.GetCurrentProcess();
}

/// <summary>準備済みの更新と、その入力の絶対パスです。</summary>
internal sealed record ManagedUpdate(Type Program, object Request, string App, string Package, string Backup)
{
    internal string ExtractDirectory => Path.Combine(App, "update_work", "extracted");

    internal string JournalPath => Path.Combine(App, "update_work", "update-transaction.json");

    internal string ReceiptPath => Path.Combine(App, "update_work", "update-failure.txt");

    internal string RestartExe => Path.Combine(App, "restart.exe");

    internal string AppExe => Path.Combine(App, "BeMusicSeeker.exe");
}
