using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;

namespace BeMusicSeeker.TestSupport.Verification;

/// <summary>実cleanup後に残った音声ownerの観測結果です。通常の例外やhandle破棄失敗とは区別します。</summary>
internal enum AudioEncoderCleanupObservation
{
    /// <summary>未開始、または停止と子終端を確認済みです。</summary>
    NoUnconfirmedOwner,
    /// <summary>取得済みnative encoderの停止を確認できません。</summary>
    NativeStopUnconfirmed,
    /// <summary>native停止後も子の実exitを取得できないか、STILL_ACTIVEです。</summary>
    ChildExitUnconfirmed,
    /// <summary>writerの最終解放要求がfalseを返し、owner解放を確認できません。</summary>
    WriterOwnerUnreleased
}

/// <summary>未解放の音声ownerを次caseへ渡さず、診断と媒体を残して専有test processを非成功終了します。</summary>
internal static class AudioEncoderTestTermination
{
    /// <summary>診断を保存した未解放owner専用の終了値です。通常の失敗や親による強制回収とは区別します。</summary>
    internal const int UnreleasedOwnerExitCode = 0xD5;

    /// <summary>実未解放観測だけを非正常終了へ接続します。通常失敗は呼出元の回収と再送出へ戻します。</summary>
    internal static void Complete(AudioEncoderCleanupObservation observation, TestWorkspace workspace,
        ProcessDeadline deadline, Exception? primaryFailure, string lastObservation)
    {
        if (observation == AudioEncoderCleanupObservation.NoUnconfirmedOwner) { return; }
        if (observation is not (AudioEncoderCleanupObservation.NativeStopUnconfirmed
            or AudioEncoderCleanupObservation.ChildExitUnconfirmed or AudioEncoderCleanupObservation.WriterOwnerUnreleased))
        { throw new ArgumentOutOfRangeException(nameof(observation)); }
        workspace.PreserveArtifacts();
        Exception failure = primaryFailure ?? new InvalidOperationException("音声ownerの解放を確認できません。");
        string Describe()
        {
            StringBuilder text = new StringBuilder()
                .AppendLine("音声testの未解放ownerを後続caseへ渡さず、専有processを非正常終了します。")
                .AppendLine("observation=" + observation)
                .AppendLine("last=" + lastObservation)
                .AppendLine("suite-cutoff=" + deadline.Export())
                .AppendLine("workspace=" + workspace.RootDirectory)
                .AppendLine(failure.ToString());
            if (failure.Data["AudioSmoke.CleanupFailures"] is List<Exception> cleanupFailures)
            {
                foreach (Exception cleanup in cleanupFailures) { text.AppendLine("cleanup: " + cleanup); }
            }
            return text.ToString();
        }
        void AddDiagnosticFailure(Exception diagnosticFailure)
        {
            if (failure.Data["AudioSmoke.CleanupFailures"] is not List<Exception> failures)
            { failures = []; failure.Data["AudioSmoke.CleanupFailures"] = failures; }
            failures.Add(diagnosticFailure);
        }
        try { File.WriteAllText(workspace.GetPath("audio-owner-unreleased.txt"), Describe()); }
        catch (Exception diagnosticFailure) { AddDiagnosticFailure(diagnosticFailure); }
        try
        {
            // テストランナーによる Console.Error の捕捉を通すと、結果を発行しない終了時に診断が失われる。
            using Stream stderr = Console.OpenStandardError();
            stderr.Write(Encoding.UTF8.GetBytes(Describe() + Environment.NewLine));
            stderr.Flush();
        }
        catch (Exception diagnosticFailure) { AddDiagnosticFailure(diagnosticFailure); }

        // 未解放資源のある専有テストプロセスで、CLRの終了通知やDLLの終了処理を走らせない。
        // 自プロセスの正常な強制終了は戻らず、Windowsのクラッシュ報告も起こさない。
        bool returnedSuccess = TerminateProcess(GetCurrentProcess(), UnreleasedOwnerExitCode);
        Exception terminationFailure = returnedSuccess
            ? new InvalidOperationException("自プロセスの終了が成功を返しましたが、実行が続いています。")
            : new Win32Exception(Marshal.GetLastWin32Error(), "専有テストプロセスを終了できません。");
        AddDiagnosticFailure(terminationFailure);
        Environment.FailFast(Describe(), failure);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
}
