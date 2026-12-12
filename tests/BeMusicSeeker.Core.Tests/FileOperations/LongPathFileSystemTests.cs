using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class LongPathFileSystemTests
{
    /// <summary>ディレクトリ改名の大小文字変更に通常ファイルを渡した場合は拒否し、元の表記と内容を保持します。</summary>
    [TestMethod]
    public void MoveDirectory_CaseOnlyRejectsFileSourceWithoutRenaming()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = Path.Combine(workspace.RootDirectory, "song");
        string destination = Path.Combine(workspace.RootDirectory, "Song");
        File.WriteAllText(source, "preserved");
        Assert.ThrowsExactly<IOException>(() => LongPathFileSystem.MoveDirectory(source, destination, overwrite: false));
        CollectionAssert.AreEqual(new[] { source }, Directory.EnumerateFiles(workspace.RootDirectory).ToArray());
        Assert.AreEqual("preserved", File.ReadAllText(source));
    }

    /// <summary>外部で実表記が変わりDBの表記が古いまま実表記を入力した場合のように、大小文字だけ異なる両パスが同一の物理フォルダを指すなら宛先衝突とせず、同名の完全一致や別フォルダは衝突、存在しない宛先は衝突なしとすることを確認します。</summary>
    [TestMethod]
    public void HasDirectoryMoveDestinationConflict_SamePhysicalDirectoryWithDifferentSpellingIsNotConflict()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string actual = Path.Combine(workspace.RootDirectory, "Song");
        Directory.CreateDirectory(actual);
        string stale = Path.Combine(workspace.RootDirectory, "song");
        Assert.IsFalse(LongPathFileSystem.HasDirectoryMoveDestinationConflict(stale, actual));
        Assert.IsTrue(LongPathFileSystem.HasDirectoryMoveDestinationConflict(actual, actual));
        Assert.IsFalse(LongPathFileSystem.HasDirectoryMoveDestinationConflict(actual, Path.Combine(workspace.RootDirectory, "missing")));
        string other = Path.Combine(workspace.RootDirectory, "Other");
        Directory.CreateDirectory(other);
        Assert.IsTrue(LongPathFileSystem.HasDirectoryMoveDestinationConflict(actual, other));
    }

    /// <summary>代替方式のネイティブ構造体がBY_HANDLE_FILE_INFORMATIONと同じ52バイトであり、識別子の読取り位置がずれないことを確認します。</summary>
    [TestMethod]
    public void ByHandleFileInformation_MatchesNativeSize()
        => Assert.AreEqual(52, System.Runtime.InteropServices.Marshal.SizeOf<LongPathFileSystem.ByHandleFileInformation>());

    /// <summary>代替方式(GetFileInformationByHandle)でも、同一ディレクトリを別表記で読むと識別子が一致し、別ディレクトリでは異なり、存在しないパスは読取りに失敗することを確認します。</summary>
    [TestMethod]
    public void TryReadDirectoryIdentity_LegacyDistinguishesDirectories()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string first = Path.Combine(workspace.RootDirectory, "Song");
        string second = Path.Combine(workspace.RootDirectory, "Other");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        Assert.IsTrue(LongPathFileSystem.TryReadDirectoryIdentity(first, true, out (ulong Volume, ulong IdLow, ulong IdHigh) a));
        Assert.IsTrue(LongPathFileSystem.TryReadDirectoryIdentity(Path.Combine(workspace.RootDirectory, "song"), true, out (ulong Volume, ulong IdLow, ulong IdHigh) sameDirectory));
        Assert.IsTrue(LongPathFileSystem.TryReadDirectoryIdentity(second, true, out (ulong Volume, ulong IdLow, ulong IdHigh) b));
        Assert.AreEqual(a, sameDirectory);
        Assert.AreNotEqual(a, b);
        Assert.IsFalse(LongPathFileSystem.TryReadDirectoryIdentity(Path.Combine(workspace.RootDirectory, "missing"), true, out _));
    }

    /// <summary>正規化済み包含はdrive/UNCrootと末尾区切りを保持し、要素境界のない接頭辞兄弟を含めません。実ドライブ・共有の列挙は行いません。</summary>
    [TestMethod]
    [DataRow(@"D:\Songs\a.bms", @"D:\", true)]
    [DataRow(@"d:\Songs\a.bms", @"D:\Songs\", true)]
    [DataRow(@"D:\Songs2\a.bms", @"D:\Songs", false)]
    [DataRow(@"\\server\share\Songs\a.bmson", @"\\server\share\", true)]
    [DataRow(@"\\server\share2\Songs\a.bmson", @"\\server\share", false)]
    public void NormalizedDirectoryContainment_RespectsRootAndElementBoundaries(string candidate, string ancestor, bool expected)
        => Assert.AreEqual(expected, LongPathFileSystem.IsSameOrDescendantNormalizedDirectoryPath(candidate, ancestor));

    /// <summary>
    /// 保存表記と実名の表記を要素ごとに大文字小文字を区別せず比べ、ルート部分より下に異なる要素がある場合だけ短縮名を含むと判定することを確認します。
    /// 実名の読取りは差し替え、実際の8.3名の生成に依存しません。
    /// </summary>
    /// <remarks>
    /// <c>~数字</c> の形だけで判定する誤り（実名が <c>ABC~1</c> の要素、UNCのサーバー名・共有名）、文字列全体の完全一致で比べる誤り（大文字小文字・末尾の区切り）、
    /// 確認できないパスを短縮名とする誤り、<c>~</c> を含まないパスまで照会する誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(@"D:\PROGRA~1\Songs", @"D:\Program Files\Songs", true)]
    [DataRow(@"D:\PROGRA~1\Songs\", @"D:\Program Files\Songs", true)]
    [DataRow(@"D:\Songs\LONGNA~1", @"D:\Songs\Long name", true)]
    [DataRow(@"\\server\share\SONGSL~1", @"\\server\share\Songs long name", true)]
    [DataRow(@"D:\abc~1\Songs", @"D:\ABC~1\Songs\", false)]
    [DataRow(@"\\SERVER~1\SHARE~1\Songs", @"\\server long\share long\Songs", false)]
    [DataRow(@"D:\PROGRA~1\Songs", null, false)]
    [DataRow(@"D:\Songs", @"D:\Other", false)]
    [DataRow(@"C:\", @"D:\Other", false)]
    [DataRow("", @"D:\Other", false)]
    public void ContainsShortNameElement_ComparesElementsBelowRootWithActualNames(string saved, string? actual, bool expected)
    {
        var queried = new List<string>();
        bool result = LongPathFileSystem.ContainsShortNameElement(saved, path => { queried.Add(path); return actual; });
        Assert.AreEqual(expected, result);
        // 短縮名は必ず ~ を含むため、含まないパスでは実名を照会しません。
        Assert.AreEqual(saved.Contains('~', StringComparison.Ordinal) ? 1 : 0, queried.Count);
    }

    /// <summary>
    /// 実際のファイルシステムの実名の読取りで、通常の名前、実名が <c>ABC~1</c> のディレクトリ、存在しないパスを短縮名と判定せず、
    /// 長い名前のディレクトリに8.3の別名が実在すれば短縮名と判定することを確認します。
    /// </summary>
    /// <remarks>
    /// 8.3名を生成しないボリュームでは別名が存在せず、存在しないパスとして短縮名なしを期待します。どちらの環境でもスキップしません。
    /// 実名の読取りが失敗した場合に例外を伝える誤り、実名の展開を接続し損ねる誤りを検出します。
    /// </remarks>
    [TestMethod]
    public void ContainsShortNameElement_UsesActualFileSystemNames()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string normal = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "Songs")).FullName;
        string tildeName = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "ABC~1")).FullName;
        Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "Long directory name for short name"));
        string alias = Path.Combine(workspace.RootDirectory, "LONGDI~1");
        string missing = Path.Combine(workspace.RootDirectory, "MISSIN~1");

        Assert.IsTrue(string.Equals(normal, LongPathFileSystem.TryReadLongPath(normal), StringComparison.OrdinalIgnoreCase));
        Assert.IsNull(LongPathFileSystem.TryReadLongPath(missing));
        Assert.IsFalse(LongPathFileSystem.ContainsShortNameElement(normal, LongPathFileSystem.TryReadLongPath));
        Assert.IsFalse(LongPathFileSystem.ContainsShortNameElement(tildeName, LongPathFileSystem.TryReadLongPath));
        Assert.IsFalse(LongPathFileSystem.ContainsShortNameElement(missing, LongPathFileSystem.TryReadLongPath));
        Assert.AreEqual(Directory.Exists(alias), LongPathFileSystem.ContainsShortNameElement(alias, LongPathFileSystem.TryReadLongPath));
    }

}
