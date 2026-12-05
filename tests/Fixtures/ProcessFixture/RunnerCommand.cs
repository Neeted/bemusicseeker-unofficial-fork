using System.Diagnostics;
using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.ProcessFixture;

/// <summary>runnerのcommand/I/O境界へ渡された操作だけを実行する非テストfixtureです。</summary>
internal static class RunnerCommand
{
    /// <summary>ファイルの受渡しと明示gateでcommandを制御し、test発見やpipeline判断は呼出し側に委ねます。</summary>
    internal static int Execute(string path)
    {
        var command = RunnerFixtureCommand.Read(path);
        Console.Out.Write(command.StandardOutput);
        Console.Error.Write(command.StandardError);
        if (command.RequirePath is not null && File.ReadAllText(command.RequirePath) != command.RequireContent)
        {
            Console.Error.Write("前段からの入力が一致しません。");
            return 19;
        }
        if (command.WritePath is not null) { File.WriteAllText(command.WritePath, command.WriteContent); }
        if (command.ReportSource is not null && command.ReportDestination is not null)
        {
            File.Copy(command.ReportSource, command.ReportDestination);
        }
        Process? child = null;
        try
        {
            if (command.ChildReady is not null && command.ChildRelease is not null)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException()) { UseShellExecute = false };
                foreach (string argument in new[] { "hang", command.ChildReady, command.ChildRelease }) { start.ArgumentList.Add(argument); }
                child = Process.Start(start) ?? throw new InvalidOperationException();
                WaitForFile(command.ChildReady);
            }
            if (command.Ready is not null) { PublishReady(command.Ready); }
            if (command.ExitBeforeChild) { return command.ExitCode; }
            if (command.Release is not null) { WaitForFile(command.Release); }
            child?.WaitForExit();
            return command.ExitCode;
        }
        finally { child?.Dispose(); }
    }

    /// <summary>読み手が完全なPIDを取得できるよう、書き終えたファイルをready名で公開します。</summary>
    internal static void PublishReady(string path)
    {
        File.WriteAllText(path + ".tmp", Environment.ProcessId.ToString());
        File.Move(path + ".tmp", path);
    }

    /// <summary>fixtureプロセスを生存させたまま、指定されたgateの公開を待ちます。</summary>
    internal static void WaitForFile(string path)
    {
        while (!File.Exists(path)) { Thread.Sleep(10); }
    }
}
