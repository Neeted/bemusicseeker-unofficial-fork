using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Tests;

/// <summary>詳細の元集合の逆引きを、大きな元集合で直接検証します。画面への接続は <see cref="PlaylistCatalogViewChangeTests"/> が担います。</summary>
[TestClass]
public sealed class PlaylistDetailDependenciesTests
{
    private static readonly string sharedMd5 = new('d', 32);
    private static readonly string sharedSha256 = new('e', 64);

    /// <summary>
    /// 索引ごとに分けて作る件数でも、どのキーの逆引きもそのキーを持つ全行と過不足なく一致し、置換・除去・追加の後も一致する。
    /// 登録漏れ、索引の取り違え、二件目以降の消失、譜面側と項目側の片方だけの登録、旧依存の残り、除去後の位置ずれを検出する。
    /// </summary>
    [TestMethod]
    public void LargeSource_IndexesEveryDependentAndFollowsReplaceAddRemove()
    {
        const int count = IndexedWork.ParallelThreshold;
        ChartFile a = Chart("a"), b = Chart("b"), c = Chart("c") with { Md5 = sharedMd5 };
        ChartFile OwnedBy(int index) => index / 4 % 2 == 0 ? a : b;
        BMSTableEntry[] entries = [.. Enumerable.Range(0, count).Select(index => (index % 4) switch
        {
            0 => new BMSTableEntry { md5 = OwnedBy(index).Md5.ToUpperInvariant(), sha256 = sharedSha256 },
            1 => new BMSTableEntry { sha256 = OwnedBy(index).Sha256 },
            2 => new BMSTableEntry { md5 = index.ToString("x32"), sha256 = index.ToString("x64") },
            _ => new BMSTableEntry { md5 = sharedMd5 }
        })];
        var rows = entries.Select((entry, index) => new PlaylistDetailSourceRow(entry, index % 4 < 2 ? OwnedBy(index) : null)).ToList();
        int[] Of(params int[] kinds) => [.. Enumerable.Range(0, count).Where(index => kinds.Contains(index % 4))];
        int[] OfA(params int[] kinds) => [.. Of(kinds).Where(index => index / 4 % 2 == 0)];

        var dependencies = new PlaylistDetailDependencies(rows);

        void AssertDependents(IEnumerable<BMSTableEntry> expected, Action<HashSet<BMSTableEntry>> query, string label)
        {
            var actual = new HashSet<BMSTableEntry>();
            query(actual);
            Assert.IsTrue(actual.SetEquals(expected), label);
        }
        IEnumerable<BMSTableEntry> At(int[] indexes) => indexes.Select(index => entries[index]);
        AssertDependents(At(OfA(0, 1)), target => dependencies.AddTokenDependents(a.Token, target), "譜面識別子");
        AssertDependents(At(OfA(0)), target => dependencies.AddLookupDependents(new(PlaylistEntryLookupKeyKind.Md5, a.Md5), target), "照会キー MD5");
        AssertDependents(At(OfA(1)), target => dependencies.AddLookupDependents(new(PlaylistEntryLookupKeyKind.Sha256, a.Sha256), target), "照会キー SHA-256");
        AssertDependents(At(Of(3)), target => dependencies.AddLookupDependents(new(PlaylistEntryLookupKeyKind.Md5, sharedMd5), target), "共有 MD5");
        AssertDependents(At(OfA(0, 1)), target => dependencies.AddDetailDependents([a.Md5], [], target), "MD5");
        AssertDependents(At(OfA(0, 1)), target => dependencies.AddDetailDependents([], [a.Sha256], target), "SHA-256");
        AssertDependents(At(Of(0)), target => dependencies.AddDetailDependents([], [sharedSha256], target), "譜面と異なる項目側の SHA-256");
        AssertDependents(At(Of(2, 3)), target => target.UnionWith(dependencies.EntryChartInfoRows().Select(row => row.Entry)), "未所持の詳細");
        for (int index = 0; index < count; index++)
        {
            Assert.IsTrue(dependencies.TryGet(entries[index], out PlaylistDetailSourceRow row));
            Assert.AreSame(entries[index], row.Entry);
        }

        var removedKey = new PlaylistEntryLookupKey(PlaylistEntryLookupKeyKind.Md5, entries[2].md5);
        Assert.IsTrue(dependencies.IncludesReferenceKey(removedKey));
        var replaced = new PlaylistDetailSourceRow(entries[3], c);
        dependencies.Replace(replaced);
        dependencies.Remove(entries[2]);
        var added = new PlaylistDetailSourceRow(new BMSTableEntry { md5 = sharedMd5 }, null);
        dependencies.Add(added);

        AssertDependents(At(Of(3)).Append(added.Entry), target => dependencies.AddDetailDependents([sharedMd5], [], target), "変更後の共有 MD5");
        AssertDependents([entries[3]], target => dependencies.AddTokenDependents(c.Token, target), "置換後の譜面識別子");
        AssertDependents(At(Of(2, 3)).Except([entries[2], entries[3]]).Append(added.Entry),
            target => target.UnionWith(dependencies.EntryChartInfoRows().Select(row => row.Entry)), "変更後の未所持の詳細");
        AssertDependents(At(OfA(0, 1)), target => dependencies.AddTokenDependents(a.Token, target), "変更しない譜面識別子");
        Assert.IsFalse(dependencies.TryGet(entries[2], out _));
        Assert.IsFalse(dependencies.IncludesReferenceKey(removedKey));
        Assert.AreEqual(count, dependencies.Rows.Count);
        foreach (BMSTableEntry entry in entries.Where(entry => !ReferenceEquals(entry, entries[2])).Append(added.Entry))
        {
            Assert.IsTrue(dependencies.TryGet(entry, out PlaylistDetailSourceRow row));
            Assert.AreSame(entry, row.Entry);
        }
        Assert.IsTrue(dependencies.TryGet(entries[3], out PlaylistDetailSourceRow current));
        Assert.AreSame(replaced, current);
    }

    private static ChartFile Chart(string digit) => ChartTestValues.Empty() with
    {
        Token = new OwnedChartToken(),
        Path = @"C:\Dependencies\" + digit + ".bms",
        Md5 = string.Concat(Enumerable.Repeat(digit, 32)),
        Sha256 = string.Concat(Enumerable.Repeat(digit, 64))
    };
}
