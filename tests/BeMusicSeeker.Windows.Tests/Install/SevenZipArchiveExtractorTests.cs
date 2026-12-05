using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
public sealed class SevenZipArchiveExtractorTests
{
    /// <summary>明示項目または子の祖先とファイルが同じ宛先を使う書庫は、どちらの順でも先行する正常ファイルを書き出す前に拒否します。</summary>
    [TestMethod]
    [DataRow("readme/", true)]
    [DataRow("readme/", false)]
    [DataRow("./readme/deep/credits.txt", true)]
    [DataRow("./readme/deep/credits.txt", false)]
    public void ArchiveLayout_RejectsFileDirectoryConflictBeforeWriting(string directoryEntry, bool fileFirst)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string input = workspace.GetPath("conflict.zip");
        string destination = workspace.GetPath("extracted");
        (string, byte[]) file = ("README", [1]);
        (string, byte[]) directoryOrChild = (directoryEntry, []);
        WriteZip(input, ("first.txt", [2]), fileFirst ? file : directoryOrChild, fileFirst ? directoryOrChild : file);

        ArchiveInputRejectedException rejection = Assert.ThrowsExactly<ArchiveInputRejectedException>(() =>
            SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null));

        Assert.AreEqual(PlaylistCollectionEmptyReason.ArchivePathTypeConflict, rejection.Reason);
        Assert.IsFalse(Directory.Exists(destination));
    }

    /// <summary>同じ親を使う子と明示ディレクトリの重複を含む書庫は、すべての子の内容を展開します。</summary>
    [TestMethod]
    public void ArchiveLayout_ExtractsChildrenOfRepeatedDirectories()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string input = workspace.GetPath("directories.zip");
        string destination = workspace.GetPath("extracted");
        WriteZip(input, ("docs/one.txt", [1]), ("DOCS/", []), ("Docs/", []), ("docs/two.txt", [2]));

        SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null);

        CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(destination, "docs", "one.txt")));
        CollectionAssert.AreEqual(new byte[] { 2 }, File.ReadAllBytes(Path.Combine(destination, "docs", "two.txt")));
    }

    /// <summary>個々のファイルが収まっても合計が1バイト超過する場合は出力せず、合計と同じ空きでは実バイトを展開します。</summary>
    [TestMethod]
    public void ExtractionSpace_RequiresTotalBytesBeforeWritingAndAllowsExactFit()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        byte[] first = [1, 2, 3];
        byte[] second = [4, 5, 6, 7];
        string input = workspace.GetPath("input.zip");
        WriteZip(input, ("first.bin", first), ("sub/second.bin", second));
        string destination = workspace.GetPath("missing/extracted");
        ulong required = (ulong)(first.Length + second.Length);

        ArchiveInsufficientSpaceException failure = Assert.ThrowsExactly<ArchiveInsufficientSpaceException>(() => SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(
            input, () => destination, null, _ => required - 1));
        Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
        Assert.AreEqual((UInt128)required, failure.RequiredBytes);
        Assert.AreEqual(required - 1, failure.AvailableBytes);
        Assert.IsFalse(Directory.Exists(workspace.GetPath("missing")));

        SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, _ => required);

        CollectionAssert.AreEqual(first, File.ReadAllBytes(Path.Combine(destination, "first.bin")));
        CollectionAssert.AreEqual(second, File.ReadAllBytes(Path.Combine(destination, "sub", "second.bin")));
    }

    /// <summary>既存出力と大文字小文字だけが異なる二つ目の宛先を加算せず、一度だけ書く分の空きで展開します。</summary>
    [TestMethod]
    public void ExtractionSpace_CountsOnlyNewDistinctDestinations()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string destination = Directory.CreateDirectory(workspace.GetPath("extracted")).FullName;
        string existingPath = Path.Combine(destination, "existing.bin");
        byte[] original = [11, 12, 13, 14];
        byte[] newBytes = [1, 2, 3];
        File.WriteAllBytes(existingPath, original);
        string input = workspace.GetPath("input.zip");
        WriteZip(input, ("existing.bin", [15, 16, 17, 18]), ("new.bin", newBytes), ("NEW.bin", [4, 5, 6]));

        SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, _ => (ulong)newBytes.Length);

        CollectionAssert.AreEqual(original, File.ReadAllBytes(existingPath));
        CollectionAssert.AreEqual(newBytes, File.ReadAllBytes(Path.Combine(destination, "new.bin")));
    }

    /// <summary>同梱7zが各2^63バイトと読む書庫は、空きがulongの最大値でも展開せず、合計の折返し・飽和を検出します。</summary>
    /// <remarks>ZIP64の格納エントリ2件の宣言長だけを大きくし、実データは各4バイトです。</remarks>
    [TestMethod]
    public void ExtractionSpace_RejectsTotalBeyondUnsigned64BitCapacity()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string destination = workspace.GetPath("extracted");
        string input = Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "collection-insufficient-disk-space.zip");

        ArchiveInsufficientSpaceException failure = Assert.ThrowsExactly<ArchiveInsufficientSpaceException>(() => SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(
            input, () => destination, null, _ => ulong.MaxValue));

        Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
        Assert.AreEqual((UInt128)1 << 64, failure.RequiredBytes);
        Assert.AreEqual(ulong.MaxValue, failure.AvailableBytes);
        Assert.IsFalse(Directory.Exists(destination));
    }

    /// <summary>実展開で短いファイルができたとき、不足分より1バイト少ない空きはI/O故障に、不足分と同じ空きは内容不良になります。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExtractionSpace_DistinguishesShortOutputFromInsufficientSpace(bool insufficient)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string destination = workspace.GetPath("extracted");
        string input = Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "collection-truncated-body.zip");
        const ulong chartSize = 4075;
        const ulong declaredSoundSize = 20000;
        const int actualSoundSize = 3097;
        int capacityQueries = 0;
        ulong GetAvailableBytes(string directory)
        {
            Assert.AreEqual(destination, directory);
            capacityQueries++;
            if (capacityQueries == 1)
            {
                Assert.IsFalse(Directory.Exists(destination));
                return chartSize + declaredSoundSize;
            }
            Assert.AreEqual(actualSoundSize, new FileInfo(Path.Combine(directory, "a.wav")).Length);
            return declaredSoundSize - actualSoundSize - (insufficient ? 1UL : 0);
        }
        void Extract() => SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, GetAvailableBytes);

        if (insufficient)
        {
            ArchiveInsufficientSpaceException failure = Assert.ThrowsExactly<ArchiveInsufficientSpaceException>(Extract);
            Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
            Assert.AreEqual((UInt128)(declaredSoundSize - actualSoundSize), failure.RequiredBytes);
            Assert.AreEqual(declaredSoundSize - actualSoundSize - 1, failure.AvailableBytes);
        }
        else
        {
            ArchiveInputRejectedException rejection = Assert.ThrowsExactly<ArchiveInputRejectedException>(Extract);
            Assert.AreEqual(PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch, rejection.Reason);
            Assert.AreEqual("a.wav", rejection.EntryName);
        }
        Assert.AreEqual(2, capacityQueries);
    }

    /// <summary>事前の容量照会が失敗しても全エントリの実バイトを展開し、Win32コードを一度だけ記録します。</summary>
    [TestMethod]
    [DoNotParallelize]
    public Task ExtractionSpace_QueryFailureAllowsCompleteOutput()
        => ApplicationLoggingTestScope.RunAsync(logging =>
        {
            string logPath = logging.ConfigureFileLog();
            byte[] first = [1, 2, 3];
            byte[] second = [4, 5, 6, 7];
            string input = Path.Combine(logging.RootDirectory, "input.zip");
            WriteZip(input, ("first.bin", first), ("sub/second.bin", second));
            string destination = Path.Combine(logging.RootDirectory, "extracted");

            SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, _ => throw new Win32Exception(5));

            CollectionAssert.AreEqual(first, File.ReadAllBytes(Path.Combine(destination, "first.bin")));
            CollectionAssert.AreEqual(second, File.ReadAllBytes(Path.Combine(destination, "sub", "second.bin")));
            AssertSpaceQueryFailureLoggedOnce(logPath, 5);
            return Task.CompletedTask;
        });

    /// <summary>短い出力の容量照会に失敗すると実長不一致で拒否し、事前照会も失敗した場合は最初のWin32コードだけを記録します。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [DoNotParallelize]
    public Task ExtractionSpace_QueryFailureRejectsShortOutputAsContentFailure(bool failBeforeExtraction)
        => ApplicationLoggingTestScope.RunAsync(logging =>
        {
            string logPath = logging.ConfigureFileLog();
            string destination = Path.Combine(logging.RootDirectory, "extracted");
            string input = Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "collection-truncated-body.zip");
            int capacityQueries = 0;
            ulong GetAvailableBytes(string directory)
            {
                Assert.AreEqual(destination, directory);
                capacityQueries++;
                if (capacityQueries == 1)
                {
                    Assert.IsFalse(Directory.Exists(destination));
                    return failBeforeExtraction ? throw new Win32Exception(5) : ulong.MaxValue;
                }

                Assert.AreEqual(3097L, new FileInfo(Path.Combine(directory, "a.wav")).Length);
                throw new Win32Exception(32);
            }

            ArchiveInputRejectedException rejection = Assert.ThrowsExactly<ArchiveInputRejectedException>(() =>
                SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, GetAvailableBytes));

            Assert.AreEqual(PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch, rejection.Reason);
            Assert.AreEqual("a.wav", rejection.EntryName);
            Assert.AreEqual(2, capacityQueries);
            AssertSpaceQueryFailureLoggedOnce(logPath, failBeforeExtraction ? 5 : 32);
            return Task.CompletedTask;
        });

    /// <summary>同名の後続ファイルの宣言が実長と一致しても、採用した先頭ファイルが宣言より短ければ内容不良として拒否します。</summary>
    [TestMethod]
    public void DuplicateArchiveEntries_RejectShortFirstEntry()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string destination = workspace.GetPath("extracted");
        // stored形式で、先頭は宣言5バイト・実長3バイト、後続は宣言・実長ともに3バイトです。
        string input = Path.Combine(AppContext.BaseDirectory, "TestData", "archives", "duplicate-short-first.zip");
        ArchiveInputRejectedException rejection = Assert.ThrowsExactly<ArchiveInputRejectedException>(() =>
            SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(input, () => destination, null, _ => 100));

        Assert.AreEqual(PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch, rejection.Reason);
        Assert.AreEqual("a.wav", rejection.EntryName);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(destination, "a.wav")));
    }

    private static void AssertSpaceQueryFailureLoggedOnce(string logPath, int expectedErrorCode)
    {
        const string marker = "archive_space_query_failed";
        string[] diagnostics = [.. ApplicationLoggingTestScope.ReadFileLog(logPath).Split(Environment.NewLine)
            .Where(line => line.Contains(marker, StringComparison.Ordinal))];
        Assert.HasCount(1, diagnostics);
        string expected = FormattableString.Invariant($"{marker} error_code={expectedErrorCode}");
        Assert.IsTrue(diagnostics[0].TrimEnd().EndsWith(expected, StringComparison.Ordinal), diagnostics[0]);
    }

    private static void WriteZip(string path, params (string Name, byte[] Content)[] entries)
    {
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, byte[] content) in entries)
        {
            using Stream output = archive.CreateEntry(name).Open();
            output.Write(content);
        }
    }
}
