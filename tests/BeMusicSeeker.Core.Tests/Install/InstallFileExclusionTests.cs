using BeMusicSeeker.Models.BmsLibraryInternal;
using static BeMusicSeeker.TestSupport.Components.InstallServiceComponentTestSupport;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class InstallFileExclusionTests
{
    /// <summary>ファイルとフォルダの名前を区別し、祖先も要素単位で照合します。</summary>
    [TestMethod]
    [DataRow("song/DeSkTop.InI", true, false)]
    [DataRow("song/THUMBS.DB", true, false)]
    [DataRow("song/.ds_store", true, false)]
    [DataRow("song/desktop.ini.bms", false, false)]
    [DataRow("song/__macosx", false, true)]
    [DataRow(@"song\__MacOSX\dir\track.bme", true, true)]
    [DataRow("song/__MACOSX2/track.bme", false, false)]
    public void NamesRespectEntryKindAndDirectoryBoundaries(string path, bool file, bool directory)
    {
        Assert.AreEqual(file, InstallFileExclusion.IsFileExcluded(path));
        Assert.AreEqual(directory, InstallFileExclusion.IsDirectoryExcluded(path));
    }

    /// <summary>名前と識別子が揃う場合だけ除外し、短い入力や読めないファイルを削除候補にしません。</summary>
    [TestMethod]
    public void AppleDoubleRequiresPrefixAndReadableSignature()
    {
        WithTemporaryDirectory(root =>
        {
            string path = Path.Combine(root, "._song.bme");
            byte[] signature = [0, 5, 22, 7];
            for (int length = 0; length < signature.Length; length++)
            {
                File.WriteAllBytes(path, signature[..length]);
                Assert.IsFalse(InstallFileExclusion.IsFileExcluded(path));
            }
            File.WriteAllBytes(path, [0, 5, 22, 0]);
            Assert.IsFalse(InstallFileExclusion.IsFileExcluded(path));
            File.WriteAllBytes(path, signature);
            Assert.IsTrue(InstallFileExclusion.IsFileExcluded(path));
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.IsFalse(InstallFileExclusion.IsFileExcluded(path));
            }
            string ordinary = Path.Combine(root, "song.bme");
            File.Move(path, ordinary);
            Assert.IsFalse(InstallFileExclusion.IsFileExcluded(ordinary));
            Assert.IsTrue(InstallFileExclusion.IsFileExcluded(ordinary, "._download.bme"));
        });
    }
}
