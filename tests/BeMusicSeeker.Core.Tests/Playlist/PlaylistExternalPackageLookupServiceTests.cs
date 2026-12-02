using BeMusicSeeker.Models;

namespace BeMusicSeeker.Tests;


/// <summary>外部索引の応答から配布候補を解析する契約を検証します。</summary>
/// <remarks>索引応答を解析器へ直接渡します。取得順・重複共有・取消は選択行から収集を動かすケースへ分担します。</remarks>
[TestClass]
public sealed class PlaylistExternalPackageLookupServiceTests
{
    private const string SampleMd5 = "f8dcdfe070630bbb365323c662561a1a";

    /// <summary>Ginger応答のHTTPアーカイブURLとファイル情報を抽出する。応答フィールドの誤対応と照会対象の取り違えを検出する。</summary>
    [TestMethod]
    public void GingerProvider_ParsesValidDownloadUrl()
    {
        string json = @"{
  ""shardMD5"": ""8f074cec5e1fd331c02f36c1cd3a158c"",
  ""fileName"": ""星の器～STAR OF ANDROMEDA.7z"",
  ""fileSize"": 18927067,
  ""downloadURL"": ""https://pixeldrain.com/api/filesystem/SicwJL1j/package.7z""
}";

        PlaylistExternalPackageLookupResult result = PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, json);

        Assert.IsNotNull(result);
        Assert.AreEqual("GingerRush", result.ProviderId);
        Assert.AreEqual(SampleMd5, result.ChartMd5);
        Assert.AreEqual("https://pixeldrain.com/api/filesystem/SicwJL1j/package.7z", result.DownloadUri.ToString());
        Assert.AreEqual("星の器～STAR OF ANDROMEDA.7z", result.FileName);
        Assert.AreEqual(18927067L, result.FileSize);
    }

    /// <summary>URL欠損・不正形式・FTP・不正JSON・不正なサイズ型を拒否します。候補の有効なHTTP(S) URIと、値の型の検査を確認します。</summary>
    [TestMethod]
    public void GingerProvider_RejectsMissingInvalidAndNonHttpDownloadUrl()
    {
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"{""fileName"":""package.7z""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"{""downloadURL"":""not a url""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"{""downloadURL"":""ftp://example.invalid/package.7z""}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, "not-json"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"42"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"{""downloadURL"":{}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5, @"{""downloadURL"":""https://example.invalid/package.zip"",""fileSize"":{}}"));
    }

    /// <summary>Konmai成功応答のネストしたsong_urlと曲名を取得する。別階層の解析や対象ハッシュの誤配送を検出する。</summary>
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

        PlaylistExternalPackageLookupResult result = PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, json);

        Assert.IsNotNull(result);
        Assert.AreEqual("Konmai", result.ProviderId);
        Assert.AreEqual(SampleMd5, result.ChartMd5);
        Assert.AreEqual("https://bms.alvorna.com/bms/zipped/package.7z", result.DownloadUri.ToString());
        Assert.AreEqual("星の器～STAR OF ANDROMEDA", result.FileName);
    }

    /// <summary>失敗応答・URL欠損・不正形式・ローカルファイル・不正JSONを候補にしません。成功判定と例外型の扱いを確認します。</summary>
    [TestMethod]
    public void KonmaiProvider_RejectsNonSuccessMissingInvalidAndNonHttpSongUrl()
    {
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""error"",""data"":{""song_url"":""https://example.invalid/package.7z""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":{}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":{""song_url"":""not a url""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":{""song_url"":""file:///C:/package.7z""}}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, "not-json"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"42"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":42}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":[]}"));
        Assert.IsNull(PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5, @"{""result"":""success"",""data"":{""song_url"":{}}}"));
    }

    /// <summary>索引に明示されたHTTP(S)共有ページと拡張子なしのURLを取得後の判定へ渡します。</summary>
    [TestMethod]
    [DataRow("https://www.mediafire.com/file/abc/package.7z/file")]
    [DataRow("https://example.invalid/download")]
    public void Providers_AcceptExplicitShareAndExtensionlessUrls(string url)
    {
        PlaylistExternalPackageLookupResult ginger = PlaylistExternalPackageLookupService.ParseGinger("GingerRush", SampleMd5,
            "{\"downloadURL\":\"" + url + "\"}");
        PlaylistExternalPackageLookupResult konmai = PlaylistExternalPackageLookupService.ParseKonmai(SampleMd5,
            "{\"result\":\"success\",\"data\":{\"song_url\":\"" + url + "\"}}");

        Assert.IsNotNull(ginger);
        Assert.IsNotNull(konmai);
        Assert.AreEqual(url, ginger.DownloadUri.AbsoluteUri);
        Assert.AreEqual(url, konmai.DownloadUri.AbsoluteUri);
    }
}
