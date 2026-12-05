using System.Text.Json;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using BeMusicSeeker.TestSupport.Verification;

namespace BeMusicSeeker.Core.Tests.Verification;

/// <summary>実Gitの変更集合と外部formatterへの受渡しを検査します。</summary>
[TestClass]
public sealed class RepositoryFormatterTests
{
    /// <summary>stage・未stage・未追跡の和集合から生成先・削除・未変更を除き、日本語・空白・renameのpathをそのまま受け渡します。</summary>
    [TestMethod]
    public async Task ChangedFilesAreSelectedOnceWithLiteralPaths()
    {
        using var repository = new Repository();
        await repository.InitializeWithCommittedSourcesAsync("base.cs", "removed.cs", "unchanged.cs");
        File.WriteAllText(repository.Path("base.cs"), "changed");
        File.Move(repository.Path("removed.cs"), repository.Path("名前 [変更].cs"));
        await repository.GitAsync("add", "--all");
        File.AppendAllText(repository.Path("base.cs"), "unstaged");
        foreach (string path in new[] { "未追跡 空白.cs", "obj/generated.cs", "bin/generated.cs", ".tmp/generated.cs", "artifacts/verification/generated.cs", "note.md" })
        {
            repository.Write(path);
        }

        await RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, Deadline());
        Assert.AreEqual(2, repository.Formats.Count);
        CollectionAssert.AreEqual(new[] { "./base.cs", "./名前 [変更].cs", "./未追跡 空白.cs" }, Includes(repository.Formats[0]));
        CollectionAssert.AreEqual(Includes(repository.Formats[0]), Includes(repository.Formats[1]));
        Assert.AreEqual("style", repository.Formats[0][1]);
        Assert.AreEqual("whitespace", repository.Formats[1][1]);
        Assert.IsTrue(repository.Formats[0].Contains("--no-restore"));
        Assert.IsTrue(repository.Formats[1].Contains("--folder"));
        Assert.IsFalse(repository.Formats[1].Contains("--no-restore"));
    }

    /// <summary>コミット済みC#を変更せずMarkdownだけを追加したとき、formatterが全体整形を始める誤りを検出します。</summary>
    [TestMethod]
    public async Task NoChangedCSharpDoesNotStartFormatter()
    {
        using var repository = new Repository();
        await repository.InitializeWithCommittedSourcesAsync("unchanged.cs");
        repository.Write("notes.md");
        await RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, Deadline());
        Assert.AreEqual(0, repository.Formats.Count);
    }

    /// <summary>Fullはsource数によらず標準全体適用を各一回だけ行い、Git列挙やinclude分割でsolution読込みを繰り返しません。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(180)]
    public async Task FullUsesTwoStandardFormattingCommandsRegardlessOfSourceCount(int sourceCount)
    {
        using var repository = new Repository { RejectGit = true };
        for (int index = 0; index < sourceCount; index++)
        {
            repository.Write($"long-{index:D3}-{new string('x', 90)}.cs");
        }
        ProcessDeadline deadline = Deadline();
        await RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, deadline, allSources: true);
        Assert.AreEqual(2, repository.Formats.Count);
        Assert.IsTrue(repository.Formats.All(arguments => !arguments.Contains("--include")));
        Assert.IsTrue(repository.FormatDeadlines.All(actual => ReferenceEquals(deadline, actual)));
        Assert.AreEqual("style", repository.Formats[0][1]);
        Assert.AreEqual("whitespace", repository.Formats[1][1]);
    }

    /// <summary>実folder formatterで通常sourceを整形し、root直下とネストした四生成領域の通常C#は変更しないことを保証します。</summary>
    [TestMethod]
    public async Task FullWhitespaceFormatsOrdinarySourcesAndPreservesEveryGeneratedTree()
    {
        using var repository = new Repository { RejectGit = true, RunWhitespace = true };
        File.WriteAllText(repository.Path(".editorconfig"), "root = true\n[*.cs]\nindent_style = space\nindent_size = 4\n");
        const string original = "class Example\n{\npublic void M() { }\n}\n";
        string[] ordinary = ["source.cs", "nested/source.cs"];
        string[] generated = (from prefix in new[] { "", "nested/" }
                              from directory in new[] { "bin", "obj", ".tmp", "artifacts/verification" }
                              select prefix + directory + "/source.cs").ToArray();
        foreach (string path in ordinary.Concat(generated))
        {
            repository.Write(path);
            File.WriteAllText(repository.Path(path), original);
        }
        byte[] expectedGenerated = File.ReadAllBytes(repository.Path(generated[0]));
        await RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, Deadline(), allSources: true);
        foreach (string path in ordinary) { StringAssert.Contains(File.ReadAllText(repository.Path(path)), "    public void M()"); }
        foreach (string path in generated) { CollectionAssert.AreEqual(expectedGenerated, File.ReadAllBytes(repository.Path(path)), path); }
        Assert.AreEqual(2, repository.Formats.Count);
    }

    /// <summary>長いpath集合を分割しても全styleが先に完了し、途中失敗ではwhitespaceへ進まないことを保証します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AllStyleBatchesPrecedeWhitespaceAndFailureStops(bool fail)
    {
        using var repository = new Repository { FailStyle = fail };
        await repository.GitAsync("init");
        for (int index = 0; index < 180; index++)
        {
            repository.Write($"long-{index:D3}-{new string('x', 90)}.cs");
        }

        if (fail)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, Deadline()));
            Assert.AreEqual(1, repository.Formats.Count);
            Assert.AreEqual("style", repository.Formats[0][1]);
        }
        else
        {
            await RepositoryFormatter.FormatAsync(repository.Root, repository.ExecuteAsync, Deadline());
            int styleCount = repository.Formats.TakeWhile(arguments => arguments[1] == "style").Count();
            Assert.IsTrue(styleCount > 1);
            Assert.AreEqual(styleCount * 2, repository.Formats.Count);
            Assert.IsTrue(repository.Formats.Skip(styleCount).All(arguments => arguments[1] == "whitespace"));
            Assert.AreEqual(180, repository.Formats.Take(styleCount).Sum(arguments => Includes(arguments).Length));
        }
    }

    /// <summary>手動入口のrestore要否・対象ゼロ・Allを照合し、Gitから最後のbatchまで同一期限であることを保証します。</summary>
    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(false, false, true)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    public async Task ManualRestoreSharesSelectionAndFormattingDeadline(bool allSources, bool restore, bool changed)
    {
        using var repository = new Repository();
        if (allSources)
        {
            repository.Write("source.cs");
        }
        else if (changed)
        {
            await repository.GitAsync("init");
            repository.Write("日本語 [対象].cs");
        }
        else
        {
            await repository.InitializeWithCommittedSourcesAsync("unchanged.cs");
        }
        var calls = new List<(string Executable, string[] Arguments, ProcessDeadline Deadline)>();
        ProcessDeadline deadline = Deadline();
        await RepositoryFormatter.FormatAsync(repository.Root, async (executable, arguments, actual) =>
        {
            calls.Add((executable, arguments.ToArray(), actual));
            return arguments[0] == "restore" ? new ProcessCompletion(0, "", "")
                : await repository.ExecuteAsync(executable, arguments, actual);
        }, deadline, allSources, restore);
        Assert.IsTrue(calls.All(call => ReferenceEquals(deadline, call.Deadline)));
        string[] expected = allSources ? ["restore", "format", "format"]
            : !changed ? ["diff", "diff", "ls-files"]
            : restore ? ["diff", "diff", "ls-files", "restore", "format", "format"]
            : ["diff", "diff", "ls-files", "format", "format"];
        CollectionAssert.AreEqual(expected, calls.Select(call => call.Arguments[0]).ToArray());
        if (restore && (allSources || changed))
        {
            CollectionAssert.AreEqual(new[] { "restore", repository.Path("BeMusicSeeker.sln"), "--locked-mode", "--disable-build-servers", "-p:Platform=x64" },
                calls.Single(call => call.Arguments[0] == "restore").Arguments);
        }
    }

    /// <summary>手動format/nativeの実PowerShell入口を外CWDから呼び、固定Release未準備の拒否とliteral引数・元診断・非zero・CWD復元を確認します。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task ManualPowerShellAdapterRequiresFixedRunnerAndPreservesArgumentsAndExit(bool prepared, bool nativeQuery)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string repository = workspace.GetPath("日本語 [repository]");
        string scriptRelative = nativeQuery ? "native/EverythingBridge/test-x64.ps1" : "scripts/format-code.ps1";
        string script = System.IO.Path.Combine(repository, scriptRelative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(script) ?? throw new InvalidOperationException());
        File.Copy(System.IO.Path.Combine(BeMusicSeeker.TestSupport.Components.ThemeTestFiles.FindRepositoryRoot(), scriptRelative), script);
        string runnerDirectory = System.IO.Path.Combine(repository, "tools", "BeMusicSeeker.Verify", "bin", "x64", "Release", "net10.0-windows");
        string receipt = workspace.GetPath("adapter.json");
        if (prepared)
        {
            Directory.CreateDirectory(runnerDirectory);
            foreach (string source in Directory.EnumerateFiles(System.IO.Path.Combine(AppContext.BaseDirectory, "ProcessFixture")))
            {
                File.Copy(source, System.IO.Path.Combine(runnerDirectory, System.IO.Path.GetFileName(source)));
            }
            File.Move(System.IO.Path.Combine(runnerDirectory, "ProcessFixture.exe"), System.IO.Path.Combine(runnerDirectory, "BeMusicSeeker.Verify.exe"));
        }
        string scriptArguments = nativeQuery ? "-BuildPathIdentityFixture" : prepared ? "-Scope All -NoRestore" : "-Scope Changed -NoRestore";
        string command = "$ErrorActionPreference='Stop'; & '" + script.Replace("'", "''", StringComparison.Ordinal)
            + $"' {scriptArguments}; $result=$LASTEXITCODE; [Console]::WriteLine('after=' + (Get-Location).Path); exit $result";
        await using var process = OwnedProcess.Start(new ProcessStartRequest("pwsh", ["-NoProfile", "-Command", command], workspace.RootDirectory,
            new Dictionary<string, string?> { ["BMS_TEST_FORMAT_ADAPTER_OUTPUT"] = receipt }, ownershipPolicy: ProcessOwnershipPolicy.Preparation));
        ProcessCompletion result = await process.WaitForExitAsync(Deadline());
        Assert.AreNotEqual(0, result.ExitCode);
        if (prepared)
        {
            Assert.AreEqual(37, result.ExitCode);
            StringAssert.Contains(result.StandardError, "format-adapter-original-diagnostic");
            StringAssert.Contains(result.StandardOutput, "after=" + workspace.RootDirectory);
            using var observed = JsonDocument.Parse(File.ReadAllText(receipt));
            string[] expectedArguments = nativeQuery ? ["native-query", "--build-path-identity-fixture"] : ["format", "--scope", "All", "--no-restore"];
            CollectionAssert.AreEqual(expectedArguments,
                observed.RootElement.GetProperty("Arguments").EnumerateArray().Select(argument => argument.GetString()).ToArray());
            Assert.AreEqual(repository, observed.RootElement.GetProperty("Directory").GetString());
        }
        else
        {
            Assert.IsFalse(File.Exists(receipt));
            Assert.IsFalse(Directory.Exists(runnerDirectory));
        }
    }

    private static string[] Includes(string[] arguments) => arguments.Skip(Array.IndexOf(arguments, "--include") + 1).ToArray();
    private static ProcessDeadline Deadline() => ProcessDeadline.FromTimeout(TimeSpan.FromSeconds(30));

    private sealed class Repository : IDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        internal string Root => workspace.RootDirectory;
        internal List<string[]> Formats { get; } = [];
        internal List<ProcessDeadline> FormatDeadlines { get; } = [];
        internal bool FailStyle { get; init; }
        internal bool RejectGit { get; init; }
        internal bool RunWhitespace { get; init; }
        internal string Path(string relative) => workspace.GetPath(relative);
        internal void Write(string relative)
        {
            string path = Path(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? throw new InvalidOperationException());
            File.WriteAllText(path, "fixture");
        }
        /// <summary>指定したC#を初期コミットに記録し、変更検出の比較元を作ります。</summary>
        internal async Task InitializeWithCommittedSourcesAsync(params string[] sources)
        {
            await GitAsync("init");
            foreach (string source in sources) { Write(source); }
            await GitAsync("add", "--all");
            await GitAsync("-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path("hooks"), "commit", "-m", "fixture");
        }
        internal Task<ProcessCompletion> GitAsync(params string[] arguments) => ExecuteAsync("git", arguments, Deadline());
        internal async Task<ProcessCompletion> ExecuteAsync(string executable, IReadOnlyList<string> arguments, ProcessDeadline deadline)
        {
            if (executable == "dotnet")
            {
                Formats.Add(arguments.ToArray());
                FormatDeadlines.Add(deadline);
                if (!RunWhitespace || arguments[1] != "whitespace")
                {
                    return new ProcessCompletion(FailStyle && arguments[1] == "style" ? 1 : 0, "", "");
                }
            }
            else { Assert.IsFalse(RejectGit, "全体適用はGitのファイル一覧へ依存しません。"); }
            await using var process = OwnedProcess.Start(new ProcessStartRequest(executable, arguments, Root, ownershipPolicy: ProcessOwnershipPolicy.Preparation));
            ProcessCompletion result = await process.WaitForExitAsync(deadline);
            Assert.AreEqual(0, result.ExitCode, result.StandardError);
            return result;
        }
        public void Dispose()
        {
            // Gitが自分で作ったobjectを読取り専用にするため、このfixtureのobjectだけを削除可能へ戻します。
            string objects = Path(".git/objects");
            if (Directory.Exists(objects))
            {
                foreach (string file in Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                }
            }
            workspace.Dispose();
        }
    }
}
