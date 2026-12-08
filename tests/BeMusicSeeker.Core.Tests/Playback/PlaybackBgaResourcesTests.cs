using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackBgaResourcesTests
{
    /// <summary>通常配置では発火時の配置と親参照を使い、指定画像と同名の対応画像を順に選びます。動画と音源の拡張子を画像へ読み替えません。</summary>
    [TestMethod]
    public void Resolve_UsesCurrentPlacementAndImageExtensionsOnly()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chart = WriteFile(workspace, "song/charts/chart.bms");
        var resources = new PlaybackBgaResources(chart);

        string png = WriteFile(workspace, "song/visuals/title.png");
        string bmp = WriteFile(workspace, "song/visuals/title.bmp");
        string movie = WriteFile(workspace, "song/visuals/title.avi");
        WriteFile(workspace, "song/visuals/title.wav");

        Assert.AreEqual(bmp, resources.Resolve("../visuals/title.bmp"));
        Assert.AreEqual(png, resources.Resolve("../visuals/title.jpeg"));
        Assert.AreEqual(movie, resources.Resolve("../visuals/title.avi"));
        Assert.IsNull(resources.Resolve("../visuals/title.mpg"));
        Assert.IsNull(resources.Resolve("../visuals/title.wav"));
    }

    /// <summary>一時コピー画像と未コピー動画の原本を回収前後とも取得します。通常のWindows宛先で一致する画像は、大小文字を区別する原本にも実綴りで到達します。</summary>
    [TestMethod]
    public void Resolve_FolderPreviewContinuesReadingOriginalsAfterCleanup()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("package");
        string destination = Directory.CreateDirectory(workspace.GetPath("library")).FullName;
        string chart = WriteFile(workspace, "package/charts/preview_.bms");
        if (OperatingSystem.IsWindows()) { EnableCaseSensitiveDirectory(workspace.GetPath("package/visuals")); }
        string image = WriteFile(workspace, "package/visuals/title.png");
        string otherImage = WriteFile(workspace, "package/charts/visuals/title.png");
        string movie = WriteFile(workspace, "package/visuals/intro.mpg");
        string copiedChart = workspace.GetPath("library/charts/preview_.bms");
        string copiedImage = workspace.GetPath("library/visuals/title.png");

        PlaybackBgaResources resources;
        using (var copies = new temporarilyCopyFiles())
        {
            copies.CopyFiles([chart, image, otherImage], source, destination);
            resources = copies.CreateBgaResources(copiedChart, source, destination, directoryPackage: true);

            Assert.IsTrue(File.Exists(copiedImage));
            Assert.IsFalse(File.Exists(workspace.GetPath("library/visuals/intro.mpg")));
            Assert.AreEqual(image, resources.Resolve("../visuals/title.bmp"));
            if (OperatingSystem.IsWindows()) { Assert.AreEqual(image, resources.Resolve("../VISUALS/TITLE.BMP")); }
            Assert.AreEqual(otherImage, resources.Resolve("visuals/title.png"));
            Assert.AreEqual(movie, resources.Resolve("../visuals/intro.mpg"));
        }

        Assert.IsFalse(File.Exists(copiedChart));
        Assert.IsFalse(File.Exists(copiedImage));
        Assert.IsFalse(Directory.Exists(workspace.GetPath("library/visuals")));
        Assert.AreEqual(image, resources.Resolve("../visuals/title.bmp"));
        if (OperatingSystem.IsWindows()) { Assert.AreEqual(image, resources.Resolve("../VISUALS/TITLE.BMP")); }
        Assert.AreEqual(otherImage, resources.Resolve("visuals/title.png"));
        Assert.AreEqual(movie, resources.Resolve("../visuals/intro.mpg"));
    }

    /// <summary>大小文字を区別する一時配置で、既存のTITLE.PNGと別々に公開した所有画像を取り違えません。回収された子も親から継承した比較で解決します。</summary>
    [TestMethod]
    public void Resolve_FolderPreviewKeepsDistinctCaseSensitiveDestinations()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("package");
        string destination = workspace.GetPath("library");
        if (OperatingSystem.IsWindows())
        {
            EnableCaseSensitiveDirectory(workspace.GetPath("package/visuals"));
            EnableCaseSensitiveDirectory(workspace.GetPath("library/visuals"));
        }
        string chart = WriteFile(workspace, "package/chart.bms");
        string lowerImage = WriteFile(workspace, "package/visuals/title.png", "first original");
        string mixedImage = WriteFile(workspace, "package/visuals/Title.png", "second original");
        string nestedImage = WriteFile(workspace, "package/visuals/nested/clip.png");
        string existingImage = WriteFile(workspace, "library/visuals/TITLE.PNG", "existing destination");
        string lowerCopy = workspace.GetPath("library/visuals/title.png");
        string mixedCopy = workspace.GetPath("library/visuals/Title.png");

        using var copies = new temporarilyCopyFiles();
        copies.CopyFiles([chart, lowerImage, mixedImage, nestedImage], source, destination);
        PlaybackBgaResources resources = copies.CreateBgaResources(workspace.GetPath("library/chart.bms"), source, destination, directoryPackage: true);

        Assert.AreEqual("first original", File.ReadAllText(lowerCopy));
        Assert.AreEqual("second original", File.ReadAllText(mixedCopy));
        Assert.AreEqual(existingImage, resources.Resolve("visuals/TITLE.PNG"));
        Assert.AreEqual(lowerImage, resources.Resolve("visuals/title.png"));
        Assert.AreEqual(mixedImage, resources.Resolve("visuals/Title.png"));
        Assert.IsNull(resources.Resolve("visuals/TiTlE.PnG"));
        Assert.AreEqual(nestedImage, resources.Resolve("visuals/nested/clip.png"));
        Assert.IsNull(resources.Resolve("visuals/nested/CLIP.PNG"));

        copies.Dispose();

        Assert.IsFalse(copies.HasCleanupFailure);
        Assert.IsFalse(File.Exists(lowerCopy));
        Assert.IsFalse(File.Exists(mixedCopy));
        Assert.IsFalse(Directory.Exists(workspace.GetPath("library/visuals/nested")));
        Assert.AreEqual("existing destination", File.ReadAllText(existingImage));
        Assert.AreEqual(existingImage, resources.Resolve("visuals/TITLE.PNG"));
        Assert.AreEqual(lowerImage, resources.Resolve("visuals/title.png"));
        Assert.AreEqual(mixedImage, resources.Resolve("visuals/Title.png"));
        Assert.IsNull(resources.Resolve("visuals/TiTlE.PnG"));
        Assert.AreEqual(nestedImage, resources.Resolve("visuals/nested/clip.png"));
        Assert.IsNull(resources.Resolve("visuals/nested/CLIP.PNG"));
    }

    /// <summary>既存宛先の破損画像や動画を優先します。親参照の動画は同じ配置ルートを指すときだけ原本を使い、名前の先頭が一致する別のルートへは流用しません。</summary>
    [TestMethod]
    public void Resolve_FolderPreviewPrefersExistingDestinationAndLimitsOriginalsToPackage()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("input/pack");
        string destination = workspace.GetPath("library/pack");
        string chart = WriteFile(workspace, "input/pack/charts/preview.bms");
        string image = WriteFile(workspace, "input/pack/visuals/title.bmp");
        string alternative = WriteFile(workspace, "input/pack/visuals/title.png");
        WriteFile(workspace, "input/pack/visuals/intro.avi");
        string originalMovie = WriteFile(workspace, "input/pack/visuals/original.mp4");
        WriteFile(workspace, "input/pack-neighbor/outside.avi");
        string existingImage = WriteFile(workspace, "library/pack/visuals/title.bmp", "broken image");
        string existingMovie = WriteFile(workspace, "library/pack/visuals/intro.avi");
        string existingParentMovie = WriteFile(workspace, "library/pack-neighbor/borrowed.avi");
        string copiedChart = workspace.GetPath("library/pack/charts/preview.bms");

        using var copies = new temporarilyCopyFiles();
        copies.CopyFiles([chart, image, alternative], source, destination);
        PlaybackBgaResources resources = copies.CreateBgaResources(copiedChart, source, destination, directoryPackage: true);
        copies.Dispose();

        Assert.AreEqual(existingImage, resources.Resolve("../visuals/title.bmp"));
        Assert.AreEqual("broken image", File.ReadAllText(existingImage));
        Assert.AreEqual(existingMovie, resources.Resolve("../visuals/intro.avi"));
        if (OperatingSystem.IsWindows()) { Assert.AreEqual(originalMovie, resources.Resolve("../../PACK/visuals/original.mp4")); }
        Assert.AreEqual(existingParentMovie, resources.Resolve("../../pack-neighbor/borrowed.avi"));
        Assert.IsNull(resources.Resolve("../../pack-neighbor/outside.avi"));
    }

    /// <summary>大小文字を区別する親ではpackとPACKは別の配置です。兄弟への動画参照はその実物がある時だけ解決し、packの原本へ流用しません。</summary>
    [TestMethod]
    public void Resolve_FolderPreviewKeepsCaseSensitiveSiblingOutsidePackage()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        if (OperatingSystem.IsWindows()) { EnableCaseSensitiveDirectory(workspace.GetPath("library")); }
        string destination = Directory.CreateDirectory(workspace.GetPath("library/pack")).FullName;
        Directory.CreateDirectory(workspace.GetPath("library/PACK"));
        string source = workspace.GetPath("package");
        string chart = WriteFile(workspace, "package/chart.bms");
        string original = WriteFile(workspace, "package/intro.mp4");

        using var copies = new temporarilyCopyFiles();
        copies.CopyFiles([chart], source, destination);
        PlaybackBgaResources resources = copies.CreateBgaResources(workspace.GetPath("library/pack/chart.bms"), source, destination, directoryPackage: true);

        Assert.AreEqual(original, resources.Resolve("intro.mp4"));
        Assert.IsNull(resources.Resolve("../PACK/intro.mp4"));
        string sibling = WriteFile(workspace, "library/PACK/intro.mp4");
        Assert.AreEqual(sibling, resources.Resolve("../PACK/intro.mp4"));
        Assert.AreEqual(original, resources.Resolve("intro.mp4"));
    }

    /// <summary>単一譜面の一時配置は実配置だけを参照し、入力元の兄弟画像・兄弟動画・親の動画を使いません。</summary>
    [TestMethod]
    public void Resolve_SingleChartPreviewDoesNotSearchOriginalSiblingsOrParents()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = workspace.GetPath("input/song");
        string destination = workspace.GetPath("library/song");
        string chart = WriteFile(workspace, "input/song/chart.bms");
        WriteFile(workspace, "input/song/image.png");
        WriteFile(workspace, "input/song/intro.mpg");
        WriteFile(workspace, "input/shared.avi");
        string existing = WriteFile(workspace, "library/song/borrowed.jpg");

        using var copies = new temporarilyCopyFiles();
        copies.CopyFiles([chart], source, destination);
        PlaybackBgaResources resources = copies.CreateBgaResources(workspace.GetPath("library/song/chart.bms"), source, destination, directoryPackage: false);
        copies.Dispose();

        Assert.AreEqual(existing, resources.Resolve("borrowed.jpg"));
        Assert.IsNull(resources.Resolve("image.png"));
        Assert.IsNull(resources.Resolve("intro.mpg"));
        Assert.IsNull(resources.Resolve("../shared.avi"));
    }

    private static string WriteFile(TestWorkspace workspace, string relativePath, string content = "")
    {
        string path = workspace.GetPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException());
        File.WriteAllText(path, content);
        return path;
    }

    [SupportedOSPlatform("windows")]
    private static void EnableCaseSensitiveDirectory(string directory)
    {
        const int fileCaseSensitiveInfo = 23;
        const uint caseSensitiveDirectory = 1;
        const uint updateDirectoryAttributes = 0x100 | 0x02 | 0x04 | 0x40;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        DirectoryInfo folder = Directory.CreateDirectory(directory);
        // 実行領域から継承する変更権限に含まれない子削除権を、この空のテストディレクトリにだけ付与します。
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User ?? throw new InvalidOperationException("テストの実行ユーザーを取得できません。");
        DirectorySecurity security = folder.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Allow));
        folder.SetAccessControl(security);

        using SafeFileHandle handle = CreateFileW(directory, updateDirectoryAttributes, 7, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid || !SetFileInformationByHandle(handle, fileCaseSensitiveInfo, caseSensitiveDirectory, sizeof(uint)))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, in uint flags, uint size);
}
