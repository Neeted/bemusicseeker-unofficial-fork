using BeMusicSeeker.Models;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartResourceKeyHashTests
{
    /// <summary>
    /// 保証：同名ファイルの名前ハッシュを共有しても階層付き照合キーは区別し、別フォルダのリソースを同一候補へ混同しない。
    /// </summary>
    [TestMethod]
    public void LookupHash_DistinguishesPathAwareKeyWhileFileNameHashCollapsesToBaseName()
    {
        uint baseNameHash = ChartResourceKeyHash.GetFileNameHash("bgm1.wav");
        uint nestedBaseNameHash = ChartResourceKeyHash.GetFileNameHash(Path.Combine("sound", "bgm1.wav"));
        uint flatLookupHash = ChartResourceKeyHash.GetLookupHash("bgm1.wav");
        uint nestedLookupHash = ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "bgm1.wav"));

        Assert.AreEqual(baseNameHash, nestedBaseNameHash);
        Assert.AreNotEqual(flatLookupHash, nestedLookupHash);
    }

    /// <summary>
    /// 保証：連結済みのキーと「大文字化済み接頭辞＋末尾名」は、大文字化したUTF-16LEのxxHash32（seed 0）という同じ値になる。
    /// 期待値は製品と別の実装で計算した。入口ごとの計算の違い、区切り漏れ、U+01CBの大文字変換の違い、長さ境界の切詰めを検出する。
    /// </summary>
    [TestMethod]
    [DataRow("", "tone", 0x324026B0u)]
    [DataRow("CHILD\\", "tone", 0x37F66D88u)]
    [DataRow("AUDIO.OGG\\", "cover", 0x064FF08Eu)]
    [DataRow("PACK.OGG\\SOUND.JPG\\", "video", 0xCE65FD42u)]
    [DataRow("日本語.OGG\\", "tone", 0xE7D2C09Cu)]
    [DataRow("", "\u01CB", 0x745CF05Cu)]
    [DataRow("", "\u01CA", 0x745CF05Cu)]
    [DataRow("\u01CA\\", "tone", 0x9292FF39u)]
    [DataRow("\u01CB\\", "tone", 0x9292FF39u, false)]
    [DataRow("", "a.b", 0xC0821887u)]
    [DataRow("", "\U0001F600", 0x9FEC023Au)]
    [DataRow("", " ", 0x7422D837u)]
    [DataRow("", "\u3000", 0x4CFDF4D7u)]
    [DataRow("SUB\\", "\u3000", 0x3E62482Fu)]
    [DataRow("", "foo ", 0xE282EE50u)]
    public void LookupHash_AllEntrancesMatchIndependentValues(string prefix, string stem, uint expected, bool prefixIsUpper = true)
    {
        string key = prefix + stem;

        Assert.AreEqual(expected, ChartResourceKeyHash.GetLookupHash(key));
        Assert.AreEqual(expected, ChartResourceKeyHash.GetLookupHash(key.ToLowerInvariant().AsSpan()));
        if (prefixIsUpper)
        {
            Assert.AreEqual(expected, ChartResourceKeyHash.GetLookupHash(prefix.AsSpan(), stem.AsSpan()));
        }
    }

    /// <summary>
    /// 保証：短いキーと、作業領域を借りる長いキーで計算が変わらない。長いキーの後に短いキーを計算しても前の内容が混ざらない。
    /// </summary>
    [TestMethod]
    public void LookupHash_LengthBoundariesDoNotTruncateOrReuseStaleCharacters()
    {
        (int Length, uint Expected)[] cases =
        [
            (1025, 0xAF7F7A35u), (1024, 0x63F7DA16u), (257, 0xBBC99E8Bu), (256, 0x5E019E34u), (255, 0x0243E594u),
            (9, 0x19A27F88u), (8, 0xE32A59D3u), (7, 0xE9FDA3BBu)
        ];
        foreach ((int length, uint expected) in cases)
        {
            Assert.AreEqual(expected, ChartResourceKeyHash.GetLookupHash(new string('a', length)), "length=" + length);
        }

        string prefix = string.Concat(Enumerable.Repeat("DIR\\", 300));
        Assert.AreEqual(0x9CFF652Cu, ChartResourceKeyHash.GetLookupHash(prefix.AsSpan(), "tone".AsSpan()));
    }

    /// <summary>保証：空のキーは、どの入口でも索引に入れない0になる。空白だけのキーは名前であり、独立した照合値を持つ。</summary>
    [TestMethod]
    [DataRow("")]
    public void LookupHash_EmptyKeysAreExcluded(string key)
    {
        Assert.AreEqual(0u, ChartResourceKeyHash.GetLookupHash(key));
        Assert.AreEqual(0u, ChartResourceKeyHash.GetLookupHash([], key.AsSpan()));
    }

}
