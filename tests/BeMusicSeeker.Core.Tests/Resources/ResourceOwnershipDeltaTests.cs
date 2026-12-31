using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

/// <summary>
/// 操作の事実だけから作った資源索引の差分を、変更前後のパス一覧からそれぞれ独立に構築した索引で照合します。
/// 差分の計算規則を期待値の生成に使わず、実ファイルも使いません。
/// </summary>
[TestClass]
public sealed class ResourceOwnershipDeltaTests
{
    private const string Root = @"C:\Library\R";
    private const string Outside = @"C:\Outside\N";

    /// <summary>
    /// 保証：譜面の有無の変化・移動・削除・配置と、それらの混在のどれでも、差分を当てた索引が変更後の構成から作り直した索引と一致する。
    /// 最寄りの所有者の取違え、旧新の境界の混同、同じ語幹の資源の取りこぼし、逆引きの古い候補を検出する。
    /// </summary>
    [TestMethod]
    [DataRow("lastChart", false)]
    [DataRow("lastChart", true)]
    [DataRow("firstChart", false)]
    [DataRow("firstChart", true)]
    [DataRow("moveAcross", false)]
    [DataRow("moveAcross", true)]
    [DataRow("renameWithinParent", false)]
    [DataRow("removeSubtree", false)]
    [DataRow("removeSubtree", true)]
    [DataRow("placeNested", false)]
    [DataRow("sameStem", false)]
    [DataRow("boundariesSwap", false)]
    [DataRow("boundariesSwap", true)]
    [DataRow("combined", false)]
    [DataRow("combined", true)]
    public void ApplyFolderChanges_MatchesIndexRebuiltFromFinalPaths(string scenario, bool full)
    {
        var tree = new Tree(
            @"R\r.bms", @"R\r.wav", @"R\A\a.bms", @"R\A\a.wav", @"R\A\a.png", @"R\A\B\b.bms", @"R\A\B\b.wav", @"R\A\B\b.mpg",
            @"R\A\B\media\deep.wav", @"R\A\B\media\deep.png", @"R\S\s.bms", @"R\S\s.wav", @"R\S\empty\note.wav", @"N\n.bms", @"N\n.wav");
        var owner = new LibraryResourceIndexOwner(full ? CreateFullIndex(tree.BuildIndex()) : tree.BuildIndex());
        LibraryResourceIndexSnapshot before = owner.CaptureSnapshot();
        // 初回索引でも、変更前の全候補を計算済みにしてから変更します。
        LibraryResourceIndexTestSupport.AssertEquivalent(before.DirectoryLookupCache, before.DirectoryLookupCache, tree.BuildIndex().DirectoryLookupCache);
        string a = Root + @"\A", b = a + @"\B", s = Root + @"\S";
        List<LibraryFolderPathChange> moves = [];
        List<string> removedScopes = [], lost = [], gained = [], removedFiles = [], addedFiles = [];
        void LoseChart(string directory, string chart)
        {
            tree.Delete(chart);
            lost.Add(directory);
            Reenumerate(directory);
        }
        void GainChart(string directory, string chart)
        {
            tree.Add(chart);
            gained.Add(directory);
            Reenumerate(directory);
        }
        void Reenumerate(string directory)
        {
            removedFiles.AddRange(tree.Under(directory));
            addedFiles.AddRange(tree.Under(directory));
        }
        void Move(string from, string to)
        {
            removedFiles.AddRange(tree.Under(from));
            tree.Move(from, to);
            moves.Add(new LibraryFolderPathChange { OldFolderPath = from, NewFolderPath = to });
            addedFiles.AddRange(tree.Under(to));
        }
        void Place(string file)
        {
            tree.Add(file);
            addedFiles.Add(file);
        }
        void Remove(string directory)
        {
            removedFiles.AddRange(tree.Under(directory));
            tree.DeleteUnder(directory);
            removedScopes.Add(directory);
        }
        switch (scenario)
        {
            case "lastChart": LoseChart(b, b + @"\b.bms"); break;
            case "firstChart": GainChart(b + @"\media", b + @"\media\first.bmson"); break;
            case "moveAcross": Move(b, s + @"\Moved"); break;
            case "renameWithinParent": Move(b, a + @"\Renamed"); break;
            case "removeSubtree": Remove(b); break;
            case "placeNested":
                Place(b + @"\media\new.ogg");
                Place(b + @"\added.png");
                Place(s + @"\empty\note.mpg");
                break;
            case "sameStem": Place(b + @"\b.ogg"); break;
            case "boundariesSwap":
                // 親が譜面を失い、同時に子が譜面を得ます。移動の祖先側の境界も同じ操作で変わります。
                LoseChart(a, a + @"\a.bms");
                GainChart(b + @"\media", b + @"\media\first.bms");
                break;
            default:
                Move(b, s + @"\Moved");
                LoseChart(a, a + @"\a.bms");
                GainChart(s + @"\empty", s + @"\empty\first.bms");
                Place(Root + @"\r2.wav");
                Remove(Outside);
                break;
        }
        var transition = new ResourceEntryTransition(directory => before.DirectoryLookupCache.GetEntryOrNull(directory) != null, moves, removedScopes);
        transition.Lost.UnionWith(lost);
        transition.Gained.UnionWith(gained);
        var builder = new ResourceOwnershipDeltaBuilder(transition);
        builder.Remove(removedFiles);
        builder.Add(addedFiles);

        LibraryResourceIndexSnapshot after = owner.ApplyFolderChanges(moves, removedScopes, lost, builder.Build()).Receipt.Snapshot;

        LibraryResourceIndexTestSupport.AssertEquivalent(before.DirectoryLookupCache, after.DirectoryLookupCache, tree.BuildIndex().DirectoryLookupCache);
        Assert.AreEqual(before.Generation + (scenario == "sameStem" ? 0 : 1), after.Generation);
    }

    /// <summary>同じ内容で、逆引きを全件構築済みの索引を作ります。</summary>
    private static LibraryResourceIndex CreateFullIndex(LibraryResourceIndex source)
    {
        string[] keys = [.. source.DirectoryLookupCache.Keys];
        DirectoryResourceLookupCache.Entry[] entries = [.. keys.Select(source.DirectoryLookupCache.GetEntryOrNull)];
        uint[][] audio = [.. entries.Select(entry => entry.AudioRelativePathHashArray)];
        uint[][] image = [.. entries.Select(entry => entry.ImageRelativePathHashArray)];
        uint[][] movie = [.. entries.Select(entry => entry.MovieRelativePathHashArray)];
        return LibraryResourceIndex.CreateFromCanonicalArrays(keys, audio, image, movie,
            [.. entries.Select(entry => entry.SelfOwnedAudioRelativePathHashArray)],
            [.. entries.Select(entry => entry.SelfOwnedImageRelativePathHashArray)],
            [.. entries.Select(entry => entry.SelfOwnedMovieRelativePathHashArray)],
            Reverse(audio), Reverse(image), Reverse(movie));

        Dictionary<uint, string[]> Reverse(uint[][] hashes) => keys.SelectMany((key, index) => hashes[index].Select(hash => (hash, key)))
            .GroupBy(pair => pair.hash, pair => pair.key).ToDictionary(group => group.Key, group => group.ToArray());
    }

    /// <summary>仮想の配置です。先頭の R と N だけを、登録ルートの内外の実パスへ置き換えます。</summary>
    private sealed class Tree
    {
        private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);

        internal Tree(params string[] relative)
        {
            foreach (string path in relative) { files.Add(path.StartsWith('N') ? @"C:\Outside\" + path : @"C:\Library\" + path); }
        }

        internal void Add(string path) => files.Add(path);

        internal void Delete(string path) => Assert.IsTrue(files.Remove(path), path);

        internal string[] Under(string directory) => [.. files.Where(path => path.StartsWith(directory + @"\", StringComparison.OrdinalIgnoreCase))];

        internal void DeleteUnder(string directory) => files.ExceptWith(Under(directory));

        internal void Move(string from, string to)
        {
            string[] moved = Under(from);
            files.ExceptWith(moved);
            files.UnionWith(moved.Select(path => to + path[from.Length..]));
        }

        internal LibraryResourceIndex BuildIndex() => LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanBuilder.BuildFromAbsolutePaths(
            Of(".bms", ".bmson"), Of(".wav", ".ogg"), Of(".png"), Of(".mpg")));

        private string[] Of(params string[] extensions) => [.. files.Where(path => extensions.Contains(Path.GetExtension(path)))];
    }
}
