using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartResourceFolderListingsTests
{
    /// <summary>保証：フォルダの一覧による照合は、一件ずつのファイル確認と同じ結果になる。同名フォルダの誤認、隠し・システム属性の見落とし、存在しない親フォルダの扱いの誤りを検出する。</summary>
    [TestMethod]
    [DataRow("kick", "kick.ogg", null, false, true)]
    [DataRow("kick", "KICK.OGG", null, false, true)]
    [DataRow("kick", "other.ogg", null, false, false)]
    [DataRow("kick", null, "kick.ogg", false, false)]
    [DataRow("kick", "kick.mp3", "kick.wav", false, true)]
    [DataRow("kick", "kick.ogg", null, true, true)]
    [DataRow(@"missing\kick", "kick.ogg", null, false, false)]
    [DataRow(@"kick.wav\tone", "kick.wav", null, false, false)]
    public void Query_ListingMatchesIndividualFileChecks(string key, string? file, string? directory, bool hidden, bool expected)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        if (directory != null) { Directory.CreateDirectory(workspace.GetPath(directory)); }
        string? path = file == null ? null : workspace.GetPath(file);
        if (path != null) { File.WriteAllBytes(path, [1]); }
        try
        {
            if (hidden && path != null) { File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System); }
            AssertBoth(workspace.RootDirectory, key, expected);
        }
        finally { if (path != null) { File.SetAttributes(path, FileAttributes.Normal); } }
    }

    /// <summary>保証：大小文字を区別するフォルダでは、大小文字だけが違うファイルとサブフォルダを別のものとして扱う。</summary>
    [TestMethod]
    public void Query_CaseSensitiveFolderKeepsNamesDistinct()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.GetPath("sensitive");
        Directory.CreateDirectory(root);
        if (OperatingSystem.IsWindows()) { CaseSensitiveDirectoryFixture.Enable(root); }
        File.WriteAllBytes(Path.Combine(root, "KICK.ogg"), [1]);
        AssertBoth(root, "kick", false);
        File.WriteAllBytes(Path.Combine(root, "kick.ogg"), [1]);
        AssertBoth(root, "kick", true);

        Directory.CreateDirectory(Path.Combine(root, "Visuals"));
        Directory.CreateDirectory(Path.Combine(root, "visuals"));
        File.WriteAllBytes(Path.Combine(root, "visuals", "tone.wav"), [1]);
        var shared = new ChartResourceFolderListings();
        Assert.AreEqual(false, Query(root, @"Visuals\tone", shared));
        Assert.AreEqual(true, Query(root, @"visuals\tone", shared));
    }

    /// <summary>保証：列挙に現れない8.3短縮名の参照も、一件ずつの確認と同じ結果になる。</summary>
    /// <remarks>短縮名を発行しないボリュームでは不在が正しいため、期待値を実際のファイル確認から得る。</remarks>
    [TestMethod]
    public void Query_ShortFileNamesMatchTheFileSystem()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        File.WriteAllBytes(workspace.GetPath("ReferenceTrack.wav"), [1]);
        File.WriteAllBytes(workspace.GetPath("ABC~1.wav"), [1]);
        AssertBoth(workspace.RootDirectory, "REFERE~1", File.Exists(workspace.GetPath("REFERE~1.WAV")));
        AssertBoth(workspace.RootDirectory, "ABC~1", true);
        AssertBoth(workspace.RootDirectory, "MISSIN~1", false);
    }

    /// <summary>保証：一つの一覧は最初の照合時点の内容を保ち、新しい一覧は現在のディスクを見る。照合のたびに列挙し直す実装と、一覧を処理の外へ持ち越す実装を検出する。</summary>
    [TestMethod]
    public void Query_ListingIsFixedForItsLifetimeOnly()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var listings = new ChartResourceFolderListings();
        Assert.AreEqual(false, Query(workspace.RootDirectory, "kick", listings));
        File.WriteAllBytes(workspace.GetPath("kick.ogg"), [1]);
        Assert.AreEqual(false, Query(workspace.RootDirectory, "kick", listings));
        AssertBoth(workspace.RootDirectory, "kick", true);
    }

    private static void AssertBoth(string directory, string key, bool expected)
    {
        Assert.AreEqual(expected, Query(directory, key, null), "前提：一件ずつの確認。");
        Assert.AreEqual(expected, Query(directory, key, new ChartResourceFolderListings()), "フォルダの一覧。");
    }

    private static bool? Query(string directory, string key, ChartResourceFolderListings? listings)
        => ChartResourceExistence.QueryWithCompatibleExtensions(directory, key, ChartResourceExtensions.AudioExtensions, confirmMissing: false, listings);
}
