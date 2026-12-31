using System.Reflection;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.TestSupport.Components;

/// <summary>実ライブラリの変更入口を使いながら、リソース管理主体の反映結果を観測します。</summary>
internal static class LibraryResourceIndexTestSupport
{
    /// <summary>
    /// 初回走査の準備とsnapshotの観測に限って既存管理主体を取得します。
    /// 検査する変更はライブラリの公開入口へ渡し、非公開の変更処理を直接起動しません。
    /// </summary>
    internal static LibraryResourceIndexOwner GetOwner(BMSLibrary library)
    {
        FieldInfo field = typeof(BMSLibrary).GetField(
            "libraryResourceIndexOwner", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (LibraryResourceIndexOwner)field.GetValue(library)!;
    }

    /// <summary>
    /// 現在の実ファイルから初期走査と同じ索引を作って設定し、変更前の世代を返します。
    /// 全照合値の逆引きを計算済みにするため、以後の変更で古い候補が残る誤りも観測できます。
    /// </summary>
    internal static LibraryResourceIndexSnapshot ReplaceFromFilesystem(BMSLibrary library, params string[] roots)
    {
        LibraryResourceIndexOwner owner = GetOwner(library);
        owner.Replace(LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots(roots)));
        LibraryResourceIndexSnapshot snapshot = owner.CaptureSnapshot();
        for (int category = 0; category < 3; category++)
        {
            foreach (uint hash in AllHashes(snapshot.DirectoryLookupCache, category)) { _ = Lookup(snapshot.DirectoryLookupCache, category, hash); }
        }
        return snapshot;
    }

    /// <summary>
    /// 反映後の索引を、最終的な実ファイル全体から独立に作り直した索引と、フォルダ・六分類・三分類の逆引きで照合します。
    /// </summary>
    /// <param name="before">変更前の索引。消えるべき照合値の逆引きも照合に含めます。</param>
    internal static void AssertMatchesFilesystem(DirectoryResourceLookupCache before, DirectoryResourceLookupCache current, params string[] roots)
        => AssertEquivalent(before, current,
            LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanTestSupport.BuildFromRoots(roots)).DirectoryLookupCache);

    /// <summary>二つの索引のフォルダ・六分類・三分類の逆引きを、順序によらず照合します。</summary>
    internal static void AssertEquivalent(DirectoryResourceLookupCache before, DirectoryResourceLookupCache current, DirectoryResourceLookupCache expected)
    {
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), current.Keys.ToArray(), "Entry のあるフォルダ");
        foreach (string directory in expected.Keys)
        {
            uint[][] expectedValues = Categories(expected.GetEntryOrNull(directory));
            uint[][] actualValues = Categories(current.GetEntryOrNull(directory));
            for (int category = 0; category < 6; category++)
            {
                CollectionAssert.AreEquivalent(expectedValues[category], actualValues[category], directory + " category=" + category);
            }
        }
        for (int category = 0; category < 3; category++)
        {
            foreach (uint hash in AllHashes(before, category).Union(AllHashes(current, category)).Union(AllHashes(expected, category)))
            {
                CollectionAssert.AreEquivalent(Lookup(expected, category, hash), Lookup(current, category, hash), "reverse category=" + category + " hash=" + hash);
            }
        }
    }

    private static uint[][] Categories(DirectoryResourceLookupCache.Entry entry) =>
        [entry.AudioRelativePathHashArray, entry.ImageRelativePathHashArray, entry.MovieRelativePathHashArray,
            entry.SelfOwnedAudioRelativePathHashArray, entry.SelfOwnedImageRelativePathHashArray, entry.SelfOwnedMovieRelativePathHashArray];

    private static uint[] AllHashes(DirectoryResourceLookupCache cache, int category)
        => [.. cache.Keys.SelectMany(directory => Categories(cache.GetEntryOrNull(directory))[category]).Distinct()];

    private static string[] Lookup(DirectoryResourceLookupCache cache, int category, uint hash) => category switch
    {
        0 => [.. cache.GetDirectoriesByAudioRelativeHash(hash)],
        1 => [.. cache.GetDirectoriesByImageRelativeHash(hash)],
        _ => [.. cache.GetDirectoriesByMovieRelativeHash(hash)]
    };

    /// <summary>既知の実ファイルを作り、通常parserで所持token付きの共通譜面を準備します。</summary>
    internal static ChartFile CreateChart(string directory, string name, string references = "")
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "#PLAYER 1\n#TITLE " + name + "\n#BPM 120\n" + references);
        return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)) with { Token = new OwnedChartToken() };
    }

    /// <summary>期待集合の決定とは分けて、既存の相対資源key正規化/hash契約だけを使います。</summary>
    internal static uint ResourceHash(string path) => ChartResourceKeyHash.GetLookupHash(ChartResourcePathNormalizer.NormalizeResourceKeyForLookup(path));

    /// <summary>テストで作った配置から明記した六分類と、索引Entryの実集合を照合します。製品scanを正解生成に使いません。</summary>
    internal static void AssertEntry(DirectoryResourceLookupCache cache, string directory,
        string[] audio, string[] image, string[] movie, string[] selfAudio, string[] selfImage, string[] selfMovie)
    {
        DirectoryResourceLookupCache.Entry entry = cache.GetEntryOrNull(directory);
        Assert.IsNotNull(entry, directory);
        string[][] expected = [audio, image, movie, selfAudio, selfImage, selfMovie];
        uint[][] actual = Categories(entry);
        for (int category = 0; category < expected.Length; category++)
        {
            CollectionAssert.AreEquivalent(expected[category].Select(ResourceHash).Distinct().ToArray(), actual[category], directory + " category=" + category);
        }
    }
}
