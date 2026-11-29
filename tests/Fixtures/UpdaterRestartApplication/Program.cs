using System;
using System.IO;
using System.Text.Json;

namespace BeMusicSeeker.Tests.Fixtures.UpdaterRestartApplication;

/// <summary>更新テストの再起動先を、consoleを作らない本番相当のGUIプロセスとして実行します。</summary>
internal static class Program
{
    /// <summary>隣接する版ごとの入力からmarkerやargvの記録を生成するか、準備通知後に標準入力のreleaseを待ちます。入力不備は終了1で報告します。</summary>
    private static int Main(string[] args)
    {
        try
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("実行パスを取得できません。");
            Configuration configuration = JsonSerializer.Deserialize<Configuration>(File.ReadAllText(Path.ChangeExtension(executable, ".json")))
                ?? throw new InvalidDataException("fixture入力がありません。");
            if (configuration.ArgumentsFile is string argumentsFile)
            {
                // 受け取ったargvを製品と同じMainの引数から記録する。生のコマンドラインは診断用に別名で残す。
                string argumentsDirectory = Path.GetDirectoryName(executable) ?? throw new InvalidDataException("実行ディレクトリがありません。");
                File.WriteAllText(Path.Combine(argumentsDirectory, argumentsFile), JsonSerializer.Serialize(args));
                File.WriteAllText(Path.Combine(argumentsDirectory, argumentsFile + ".commandline.txt"), Environment.CommandLine);
            }
            if (configuration.LaunchRecordPrefix is string launchRecordPrefix)
            {
                // 起動ごとに一意な記録を残し、更新ツールと監視プロセスによる起動回数と引数を数えられるようにする。
                string recordDirectory = Path.GetDirectoryName(executable) ?? throw new InvalidDataException("実行ディレクトリがありません。");
                File.WriteAllText(
                    Path.Combine(recordDirectory, launchRecordPrefix + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N") + ".json"),
                    JsonSerializer.Serialize(new LaunchRecord(Environment.ProcessId, args, GetParentProcessId())));
            }
            if (configuration.WaitForRelease)
            {
                Console.WriteLine("BMS_TEST_FIXTURE_READY");
                Console.Out.Flush();
                if (Console.ReadLine() != "release")
                {
                    throw new InvalidDataException("release入力がありません。");
                }
            }
            else if (configuration.MarkerFile is string marker)
            {
                string directory = Path.GetDirectoryName(executable) ?? throw new InvalidDataException("実行ディレクトリがありません。");
                File.WriteAllText(Path.Combine(directory, marker), configuration.MarkerContents ?? throw new InvalidDataException("marker内容がありません。"));
            }
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    /// <summary>packageやbackupとともに移動する版固有のfixture入力です。</summary>
    /// <param name="ArgumentsFile">指定すると、起動時のargvをJSON文字列配列としてこの名前で実行ディレクトリへ記録します。</param>
    /// <param name="LaunchRecordPrefix">指定すると、起動のたびにこの接頭辞のファイルへPIDとargvを一意な名前で記録します。</param>
    private sealed record Configuration(bool WaitForRelease, string? MarkerFile, string? MarkerContents, string? ArgumentsFile = null, string? LaunchRecordPrefix = null);

    /// <summary>起動ごとの記録です。</summary>
    private sealed record LaunchRecord(int ProcessId, string[] Arguments, int ParentProcessId);

    /// <summary>起動したプロセス（更新ツールか監視プロセスか）を区別するため、親のPIDを返します。取得できなければ0です。</summary>
    private static int GetParentProcessId()
    {
        var information = new ProcessBasicInformation();
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return NtQueryInformationProcess(self.Handle, 0, ref information, System.Runtime.InteropServices.Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0
            ? (int)information.InheritedFromUniqueProcessId
            : 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int informationClass, ref ProcessBasicInformation information, int size, out int returnLength);
}
