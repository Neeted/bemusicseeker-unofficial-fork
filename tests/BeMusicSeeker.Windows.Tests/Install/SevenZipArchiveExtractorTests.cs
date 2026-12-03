using System.IO;
using System.IO.Compression;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class SevenZipArchiveExtractorTests
{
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

        IOException failure = Assert.ThrowsExactly<IOException>(() => SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(
            input, () => destination, null, _ => required - 1));
        Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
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

        IOException failure = Assert.ThrowsExactly<IOException>(() => SevenZipArchiveExtractor.ExtractArchiveEntriesForInstall(
            input, () => destination, null, _ => ulong.MaxValue));

        Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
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
            IOException failure = Assert.ThrowsExactly<IOException>(Extract);
            Assert.AreEqual(Resources.Warn_ArchiveExtractionDiskSpaceInsufficientDetail, failure.Message);
        }
        else
        {
            ArchiveInputRejectedException rejection = Assert.ThrowsExactly<ArchiveInputRejectedException>(Extract);
            Assert.AreEqual(PlaylistCollectionEmptyReason.ArchiveEntrySizeMismatch, rejection.Reason);
            Assert.AreEqual("a.wav", rejection.EntryName);
        }
        Assert.AreEqual(2, capacityQueries);
    }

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
