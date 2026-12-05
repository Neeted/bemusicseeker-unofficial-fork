using BeMusicSeeker.Models;

namespace BeMusicSeeker.Tests;


/// <summary>外部索引の応答から配布候補を解析する契約を検証します。</summary>
/// <remarks>索引応答を解析器へ直接渡します。取得順・重複共有・取消は選択行から収集を動かすケースへ分担します。</remarks>
[TestClass]
public sealed class PlaylistExternalPackageLookupServiceTests
{
    /// <summary>Ginger応答からパッケージのHTTPアーカイブURLを抽出します。配布欄の読み違いを検出します。</summary>
    [TestMethod]
    public void GingerProvider_ParsesValidDownloadUrl()
    {
        string json = @"{
  ""shardMD5"": ""8f074cec5e1fd331c02f36c1cd3a158c"",
  ""fileName"": ""星の器～STAR OF ANDROMEDA.7z"",
  ""fileSize"": 18927067,
  ""downloadURL"": ""https://pixeldrain.com/api/filesystem/SicwJL1j/package.7z""
}";

        PlaylistExternalPackageLookupResult result = PlaylistExternalPackageLookupService.ParseGinger(json);

        Assert.IsNotNull(result);
        Assert.AreEqual(PlaylistPackageCandidateRole.Package, result.Role);
        Assert.AreEqual("https://pixeldrain.com/api/filesystem/SicwJL1j/package.7z", result.DownloadUri.ToString());
    }

    /// <summary>URL欠損・不正形式・FTP・不正JSONを拒否します。候補の有効なHTTP(S) URIと、配布欄の型の検査を確認します。</summary>
    [TestMethod]
    public void GingerProvider_RejectsMissingInvalidAndNonHttpDownloadUrl()
    {
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger(@"{""fileName"":""package.7z""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger(@"{""downloadURL"":""not a url""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger(@"{""downloadURL"":""ftp://example.invalid/package.7z""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("not-json"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger(@"42"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger(@"{""downloadURL"":{}}"));
    }

    /// <summary>Konmai成功応答のネストしたsong_urlからパッケージの配布URLを取得します。別階層の解析を検出します。</summary>
    [TestMethod]
    public void KonmaiProvider_ParsesSuccessSongUrl()
    {
        string json = @"{
  ""result"": ""success"",
  ""msg"": """",
  ""data"": {
    ""song_name"": ""星の器～STAR OF ANDROMEDA"",
    ""song_url"": ""https://bms.alvorna.com/bms/zipped/package.7z""
  }
}";

        PlaylistExternalPackageLookupResult result = PlaylistExternalPackageLookupService.ParseKonmai(json);

        Assert.IsNotNull(result);
        Assert.AreEqual(PlaylistPackageCandidateRole.Package, result.Role);
        Assert.AreEqual("https://bms.alvorna.com/bms/zipped/package.7z", result.DownloadUri.ToString());
    }

    /// <summary>失敗応答・URL欠損・不正形式・ローカルファイル・不正JSONを候補にしません。成功判定と配布欄の型の扱いを確認します。</summary>
    [TestMethod]
    public void KonmaiProvider_RejectsNonSuccessMissingInvalidAndNonHttpSongUrl()
    {
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""error"",""data"":{""song_url"":""https://example.invalid/package.7z""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":{}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":{""song_url"":""not a url""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":{""song_url"":""file:///C:/package.7z""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai("not-json"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"42"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":42}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":[]}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(@"{""result"":""success"",""data"":{""song_url"":{}}}"));
    }

    /// <summary>索引に明示されたHTTP(S)共有ページと拡張子なしのURLを取得後の判定へ渡します。</summary>
    [TestMethod]
    [DataRow("https://www.mediafire.com/file/abc/package.7z/file")]
    [DataRow("https://example.invalid/download")]
    public void Providers_AcceptExplicitShareAndExtensionlessUrls(string url)
    {
        PlaylistExternalPackageLookupResult ginger = PlaylistExternalPackageLookupService.ParseGinger(
            "{\"downloadURL\":\"" + url + "\"}");
        PlaylistExternalPackageLookupResult konmai = PlaylistExternalPackageLookupService.ParseKonmai(
            "{\"result\":\"success\",\"data\":{\"song_url\":\"" + url + "\"}}");

        Assert.IsNotNull(ginger);
        Assert.IsNotNull(konmai);
        Assert.AreEqual(url, ginger.DownloadUri.AbsoluteUri);
        Assert.AreEqual(url, konmai.DownloadUri.AbsoluteUri);
    }
}
