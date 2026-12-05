namespace BeMusicSeeker.TestSupport.Verification;

/// <summary>同一ビルドのテストと短命な子プロセスの間で、実行するコマンドの入出力条件を受け渡します。</summary>
/// <param name="StandardOutput">標準出力へそのまま書く内容です。</param>
/// <param name="StandardError">標準エラーへそのまま書く内容です。</param>
/// <param name="ExitCode">rootが返す終了コードです。</param>
/// <param name="Ready">rootの準備完了をPIDで通知するファイルです。</param>
/// <param name="Release">rootの終了を許可するgateです。</param>
/// <param name="WritePath">このコマンドが変更する専有入力です。</param>
/// <param name="WriteContent">専有入力へ書く内容です。</param>
/// <param name="RequirePath">前段のコマンドから受け取る入力です。</param>
/// <param name="RequireContent">前段から受け取るべき内容です。</param>
/// <param name="ReportSource">report境界への合成TRX入力です。</param>
/// <param name="ReportDestination">runnerが要求したreport出力先です。</param>
/// <param name="ChildReady">所有childの準備完了をPIDで通知するファイルです。</param>
/// <param name="ChildRelease">所有childの終了を許可するgateです。</param>
/// <param name="ExitBeforeChild">childを生存させたままrootを先に終端させます。</param>
internal sealed record RunnerFixtureCommand(
    string StandardOutput = "stdout", string StandardError = "stderr", int ExitCode = 0,
    string? Ready = null, string? Release = null, string? WritePath = null, string? WriteContent = null,
    string? RequirePath = null, string? RequireContent = null, string? ReportSource = null, string? ReportDestination = null,
    string? ChildReady = null, string? ChildRelease = null, bool ExitBeforeChild = false)
{
    /// <summary>引数長を制限せずにNULや改行を渡せるよう、文字列を長さ付きUTF-8で専有ファイルに書きます。</summary>
    internal void Write(string path)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(StandardOutput);
        writer.Write(StandardError);
        writer.Write(ExitCode);
        WriteOptional(Ready);
        WriteOptional(Release);
        WriteOptional(WritePath);
        WriteOptional(WriteContent);
        WriteOptional(RequirePath);
        WriteOptional(RequireContent);
        WriteOptional(ReportSource);
        WriteOptional(ReportDestination);
        WriteOptional(ChildReady);
        WriteOptional(ChildRelease);
        writer.Write(ExitBeforeChild);

        void WriteOptional(string? value)
        {
            writer.Write(value is not null);
            if (value is not null) { writer.Write(value); }
        }
    }

    /// <summary>子プロセスで型情報を構築せず、書込み側と同じ順に入力を復元します。</summary>
    internal static RunnerFixtureCommand Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        return new RunnerFixtureCommand(
            StandardOutput: reader.ReadString(), StandardError: reader.ReadString(), ExitCode: reader.ReadInt32(),
            Ready: ReadOptional(), Release: ReadOptional(), WritePath: ReadOptional(), WriteContent: ReadOptional(),
            RequirePath: ReadOptional(), RequireContent: ReadOptional(), ReportSource: ReadOptional(), ReportDestination: ReadOptional(),
            ChildReady: ReadOptional(), ChildRelease: ReadOptional(), ExitBeforeChild: reader.ReadBoolean());

        string? ReadOptional() => reader.ReadBoolean() ? reader.ReadString() : null;
    }
}
