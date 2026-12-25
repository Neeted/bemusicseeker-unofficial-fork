using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 同名の WAV と OGG の組の集計規則と、Everything の結果の採用・切替え・失敗の選択を、固定の入力で確認します。
/// 集計規則は Everything の応答と管理側の列挙が共用するため、条件表は集計の入口だけで持ちます。
/// </summary>
[TestClass]
public sealed class WavOggCollisionFinderTests
{
    /// <summary>
    /// 保証：同じディレクトリで拡張子を除いた名前が大文字小文字を無視して一致する <c>.wav</c> と <c>.ogg</c> だけが組になり、
    /// 表記は <c>.wav</c> のものになる。複数のピリオドを持つ名前は最後のピリオドで拡張子を分け、空の名前・片方だけ・別のディレクトリ・
    /// <c>.wav</c> という名前のディレクトリ・<c>.mp3</c>/<c>.flac</c> だけの名前は組にならない。結果はディレクトリ、名前の序数順。
    /// 検出する誤り：拡張子の大文字小文字の見落とし、複数ピリオドの名前の誤分割、空の名前の計上、ディレクトリをまたいだ組の成立。
    /// </summary>
    [TestMethod]
    public void Collect_PairsOnlyWavAndOggWithSameDirectoryAndName()
    {
        (string Label, string[] Paths, (string Directory, string Name)[] Expected)[] table =
        [
            ("名前の大文字小文字を無視", [@"C:\a\Foo.wav", @"C:\a\foo.ogg"], [(@"C:\a", "Foo")]),
            ("大文字の拡張子", [@"C:\a\bar.WAV", @"C:\a\bar.OGG"], [(@"C:\a", "bar")]),
            ("複数ピリオドの名前", [@"C:\a\foo.v2.wav", @"C:\a\foo.v2.ogg"], [(@"C:\a", "foo.v2")]),
            ("mp3とflacが並ぶ名前", [@"C:\a\baz.wav", @"C:\a\baz.mp3", @"C:\a\baz.flac", @"C:\a\baz.ogg"], [(@"C:\a", "baz")]),
            ("oggが先でも表記はwav", [@"C:\a\q.ogg", @"C:\a\Q.wav"], [(@"C:\a", "Q")]),
            ("ディレクトリの大文字小文字を無視し表記はwav", [@"C:\A\k.wav", @"C:\a\K.OGG"], [(@"C:\A", "k")]),
            ("日本語", [@"C:\日本語\音.wav", @"C:\日本語\音.ogg"], [(@"C:\日本語", "音")]),
            ("ドライブ直下", [@"C:\r.wav", @"C:\r.ogg"], [(@"C:\", "r")]),
            ("同じディレクトリが連続せず交互に現れる", [@"C:\a\i.wav", @"C:\b\j.ogg", @"C:\A\i.OGG", @"C:\c\k.wav", @"C:\b\J.wav", @"C:\a\x.wav", @"C:\c\k.ogg", @"C:\a\x.mp3"], [(@"C:\a", "i"), (@"C:\b", "J"), (@"C:\c", "k")]),
            ("表記は組で最初の.wavのもの", [@"C:\A\x.wav", @"C:\a\k.wav", @"C:\a\k.ogg"], [(@"C:\a", "k")]),
            ("名前が空", [@"C:\a\.wav", @"C:\a\.ogg"], []),
            ("片方の形式だけ", [@"C:\a\w.wav", @"C:\a\o.ogg"], []),
            ("別のディレクトリ", [@"C:\a\x.wav", @"C:\b\x.ogg"], []),
            ("wavという名前のディレクトリ", [@"C:\a\x.wav\z.wav", @"C:\a\x.ogg"], []),
            ("mp3とflacだけ", [@"C:\a\m.mp3", @"C:\a\m.flac"], []),
            ("ディレクトリにだけピリオド", [@"C:\a.b\wav", @"C:\a.b\ogg"], []),
            ("並び：ディレクトリ、名前の順",
                [@"C:\b\z.wav", @"C:\b\z.ogg", @"C:\a\y.wav", @"C:\a\y.ogg", @"C:\a\b.wav", @"C:\a\b.ogg"],
                [(@"C:\a", "b"), (@"C:\a", "y"), (@"C:\b", "z")]),
            ("入力なし", [], []),
        ];

        foreach ((string label, string[] paths, (string Directory, string Name)[] expected) in table)
        {
            WavOggCollision[] actual = [.. WavOggCollisionAggregator.Collect(paths)];
            CollectionAssert.AreEqual(
                expected.Select(pair => new WavOggCollision(pair.Directory, pair.Name)).ToArray(), actual, label);
        }
    }

    /// <summary>
    /// 保証：Everything の問い合わせが成功した結果は0組でもそのまま採用して管理側の列挙を実行せず、失敗は種類によらず
    /// 管理側の列挙へ一回だけ切り替える。
    /// 検出する誤り：0組を理由にした歩き直し、失敗時の切替えの欠落。
    /// </summary>
    [TestMethod]
    [DataRow(true, 0, "", false)]
    [DataRow(true, 2, "", false)]
    [DataRow(false, 0, "everything_not_running", true)]
    [DataRow(false, 0, "everything_response_invalid_text", true)]
    public void SelectResult_AdoptsSuccessAndFallsBackOnceOnFailure(
        bool everythingSucceeded, int everythingCollisionCount, string everythingFailureReason, bool expectsManagedFallback)
    {
        WavOggCollisionSearchResult everything = everythingSucceeded
            ? WavOggCollisionSearchResult.Succeeded(
                EverythingRootFileEnumerator.EverythingBackendName,
                [.. Enumerable.Range(0, everythingCollisionCount).Select(index => new WavOggCollision(@"C:\a", "n" + index))], 1L, 1L, hitCount: null)
            : WavOggCollisionSearchResult.Failed(EverythingRootFileEnumerator.EverythingBackendName, everythingFailureReason);
        var managed = WavOggCollisionSearchResult.Succeeded("fast", [new WavOggCollision(@"C:\managed", "only")], 1L, 1L, hitCount: null);
        int managedCount = 0;

        WavOggCollisionSearchResult selected = WavOggCollisionFinder.SelectResult(everything, () =>
        {
            managedCount++;
            return managed;
        });

        Assert.AreEqual(expectsManagedFallback ? 1 : 0, managedCount);
        Assert.AreSame(expectsManagedFallback ? managed : everything, selected);
    }

    /// <summary>
    /// 保証：順不同に届くEverythingの応答を同じ規則で集計し、管理側の列挙へ切り替えずに返す。
    /// 応答が途中で切れたら部分結果を採用せず、管理側の列挙で実ファイルから集める。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Find_AggregatesResponseOrFallsBackWithoutPartialResult(bool truncated)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.RootDirectory;
        File.WriteAllText(Path.Combine(root, "real.wav"), string.Empty);
        File.WriteAllText(Path.Combine(root, "real.ogg"), string.Empty);
        byte[] response = EverythingResponseBuilder.ForFiles(false,
            Path.Combine(root, "x", "a.v2.OGG"), @"C:\r.ogg", Path.Combine(root, "X", "A.v2.wav"), @"C:\R.wav", Path.Combine(root, "single.wav"));
        var transport = new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(_ => truncated ? response[..^1] : response));

        WavOggCollisionSearchResult result = WavOggCollisionFinder.Find([root], transport.CreateClient());

        Assert.IsTrue(result.Success, result.FailureReason);
        Assert.AreEqual(truncated ? "fast" : EverythingRootFileEnumerator.EverythingBackendName, result.BackendName);
        CollectionAssert.AreEquivalent(
            truncated ? new[] { new WavOggCollision(root, "real") } : [new WavOggCollision(@"C:\", "R"), new WavOggCollision(Path.Combine(root, "X"), "A.v2")],
            result.Collisions.ToArray());
    }

    /// <summary>保証：Everythingと管理側の列挙がどちらも失敗したら、両方の理由を残して失敗を返す。</summary>
    [TestMethod]
    public void Find_KeepsBothReasonsWhenBothFail()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Directory.CreateDirectory(Path.Combine(workspace.RootDirectory, "Gone")).FullName;
        var transport = new ScriptedEverythingTransport(_ =>
        {
            Directory.Delete(root);
            throw new EverythingQueryException("everything_test_failure");
        });

        WavOggCollisionSearchResult result = WavOggCollisionFinder.Find([root], transport.CreateClient());

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.FailureReason, "everything_test_failure");
        StringAssert.Contains(result.FailureReason, root);
    }
}
