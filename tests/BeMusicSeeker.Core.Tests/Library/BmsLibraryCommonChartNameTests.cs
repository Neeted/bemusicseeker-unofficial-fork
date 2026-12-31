using BeMusicSeeker.Models;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Core.Library")]
public sealed class BmsLibraryCommonChartNameTests
{
    /// <summary>
    /// 同じフォルダのタイトル・アーティスト群から選ぶ名前を固定する。組の作り方、括弧の除去、候補の重み、後処理の一つでも変わると、自動命名の結果が既存のフォルダ名と食い違う。
    /// </summary>
    /// <remarks>先頭が空の行は意図した仕様ではなく、既存の結果を変えないために固定している。命名規則を変えるときは該当する行を更新する。</remarks>
    [TestMethod]
    [DataRow(new[] { "Song [ANOTHER] Long", "Song [ANOTHER]" }, "Song [ANOTHER]", DisplayName = "括弧の除去は組の先だけに適用する")]
    [DataRow(new[] { "Song [ANOTHER]", "Song [ANOTHER] Long" }, "Song", DisplayName = "組の先の末尾の括弧を除いて比較する")]
    [DataRow(new[] { "", "Alpha One", "Alpha Two" }, "Alpha One", DisplayName = "先頭が空なら比較相手の開始位置がずれ、同点は先の候補を選ぶ")]
    [DataRow(new[] { "Kiri", "Kiri", "Moonlight Sonata" }, "Kiri", DisplayName = "同名の組も共通部分に数える")]
    [DataRow(new[] { "Air", "Aurora [HYPER]" }, "Aurora", DisplayName = "一文字の共通部分は使わず各文字列から選ぶ")]
    [DataRow(new[] { "Song One", "Song Dream A", "Song Dream B" }, "Song", DisplayName = "出現数が長さの差を上回る")]
    [DataRow(new[] { "Song One", "Song Dreaming A", "Song Dreaming B" }, "Song Dreaming", DisplayName = "長さが出現数の差を上回る")]
    [DataRow(new[] { "Kiri", "BMS: Kiri", "Moonlit" }, "Kiri", DisplayName = "後処理で同じになった候補をまとめて数える")]
    [DataRow(new[] { "Ｗｈａｔ？　Ａ", "What? B" }, "What？", DisplayName = "幅を揃えて比較し、禁止文字を全角へ戻す")]
    [DataRow(new[] { "Composer / obj:Alice", "Composer / obj:Bob" }, "Composer", DisplayName = "担当表記を除く")]
    [DataRow(new string[0], null, DisplayName = "入力がなければnull")]
    public void GetLongestCommonChartInfo_SelectsExistingCommonName(string[] names, string? expected)
    {
        Assert.AreEqual(expected, BMSLibrary.GetLongestCommonChartInfo(names));
    }
}
