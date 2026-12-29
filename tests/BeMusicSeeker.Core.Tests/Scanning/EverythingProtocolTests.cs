using System.Diagnostics;
using System.Text;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using Item = BeMusicSeeker.TestSupport.Components.EverythingResponseBuilder.Item;
using Property = BeMusicSeeker.TestSupport.Components.EverythingResponseBuilder.Property;

namespace BeMusicSeeker.Tests;

/// <summary>Everything 1.5との要求・応答のバイト列を、公開されている形式から書いた既知の列と照合します。</summary>
[TestClass]
public sealed class EverythingProtocolTests
{
    /// <summary>保証：非ASCIIの検索式を文字数ではなくUTF-8のバイト数で送り、全件・並べ替えなし・フルパスだけ（または更新日時付き）を求める。</summary>
    [TestMethod]
    [DataRow(false, "0700000023000000004000000 4E8AD9C61 0000000000000000 FFFFFFFFFFFFFFFF 00 01 F000000000000000")]
    [DataRow(true, "070000002B0000000040000004E8AD9C61 0000000000000000 FFFFFFFFFFFFFFFF 00 02 F000000000000000 0500000000000000")]
    public void SearchRequest_MatchesKnownBytes(bool includeTime, string expectedHex)
        => Assert.AreEqual(expectedHex.Replace(" ", string.Empty), Convert.ToHexString(EverythingProtocol.CreateSearchRequest("譜a", includeTime)));

    /// <summary>保証：検索式の長さは1・3・7バイトの順に広がり、各境界で一つもずれない。</summary>
    [TestMethod]
    [DataRow(254, "FE")]
    [DataRow(255, "FF0000")]
    [DataRow(65789, "FFFEFF")]
    [DataRow(65790, "FFFFFF00000000")]
    public void SearchRequest_LengthPrefixBoundaries(int length, string expectedPrefix)
    {
        byte[] request = EverythingProtocol.CreateSearchRequest(new string('q', length), false);

        Assert.AreEqual(expectedPrefix + "71", Convert.ToHexString(request.AsSpan(12, expectedPrefix.Length / 2 + 1)));
        Assert.AreEqual(12 + expectedPrefix.Length / 2 + length + 26, request.Length);
        Assert.AreEqual((uint)request.Length - 8u, BitConverter.ToUInt32(request, 4));
    }

    /// <summary>保証：手で書いた応答を、試験用の組立て処理に依存せずに読める。</summary>
    [TestMethod]
    public void Response_ReadsHandWrittenBytes()
    {
        const string Header = "C8000000" + "3A000000";
        const string Counts = "00000000" + "00000000" + "01000000" + "00000000" + "01000000" + "00";
        const string Properties = "02" + "F0000000" + "00000000" + "08" + "05000000" + "00000000" + "05";
        const string FileItem = "00" + "08" + "433A5C612E776176" + "00005AF64CF5D401";

        List<(string Path, DateTime? Time)> rows = Read(Convert.FromHexString(Header + Counts + Properties + FileItem), includeTime: true);

        CollectionAssert.AreEqual(new[] { (@"C:\a.wav", (DateTime?)DateTime.FromFileTimeUtc(132000000000000000L)) }, rows);
    }

    /// <summary>保証：件数の幅、合計サイズ、並べ替え情報、属性の順序、文字列の型の違いを、応答の宣言どおりに解釈する。</summary>
    [TestMethod]
    [DataRow(true, false, 0, false, (byte)8)]
    [DataRow(false, false, 1, false, (byte)9)]
    [DataRow(true, true, 2, true, (byte)10)]
    [DataRow(false, true, 0, true, (byte)14)]
    [DataRow(true, true, 1, false, (byte)15)]
    public void Response_FollowsDeclaredLayout(bool use64BitSizes, bool totalSize, int sorts, bool timeFirst, byte pathType)
    {
        Property path = new(240u, 0u, pathType);
        Property time = new(5u, 0u, 5);
        var builder = new EverythingResponseBuilder
        {
            Use64BitSizes = use64BitSizes,
            IncludeTotalSize = totalSize,
            SortCount = sorts,
            Properties = timeFirst ? [time, path] : [path, time],
            Items = [new(Utf8(@"C:\Songs\a.bms"), 132000000000000000uL), new(Utf8(@"D:\b.bms"), 0uL)]
        };

        List<(string Path, DateTime? Time)> rows = Read(builder.ToResponse(), includeTime: true);

        CollectionAssert.AreEqual(new[] { @"C:\Songs\a.bms", @"D:\b.bms" }, rows.Select(row => row.Path).ToArray());
        Assert.AreEqual(DateTime.FromFileTimeUtc(132000000000000000L), rows[0].Time);
        Assert.IsNull(rows[1].Time);
    }

    /// <summary>
    /// 保証：区切りと受信の単位が整数・長さ・文字の途中に来ても、未分割と同じ結果になる。
    /// 長短が交互に並ぶ名前と、受信領域の補助領域の境界（1,024バイト前後）で、前の名前の残骸が混ざらない。
    /// </summary>
    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(3, 7)]
    [DataRow(int.MaxValue, 5)]
    [DataRow(1000, int.MaxValue)]
    public void Response_FragmentationDoesNotChangeRows(int readLength, int frameLength)
    {
        string[] paths =
        [
            @"C:\" + new string('長', 341) + ".wav", @"C:\x.wav", @"C:\" + new string('y', 1021), @"C:\" + new string('z', 1022),
            @"C:\😀\譜面.ogg", @"C:\x.wav", @"C:\" + new string('w', 70000)
        ];
        byte[] body = new EverythingResponseBuilder
        {
            Properties = EverythingResponseBuilder.PathAndTime,
            Items = [.. paths.Select((path, index) => new Item(Utf8(path), 132000000000000000uL + (ulong)index))]
        }.ToBody();
        byte[] response = frameLength == int.MaxValue
            ? EverythingResponseBuilder.Frame(200u, body)
            : EverythingResponseBuilder.FrameInParts(body, frameLength);

        List<(string Path, DateTime? Time)> rows = Read(response, includeTime: true, readLength: readLength);

        CollectionAssert.AreEqual(paths, rows.Select(row => row.Path).ToArray());
        CollectionAssert.AreEqual(
            paths.Select((_, index) => (DateTime?)DateTime.FromFileTimeUtc(132000000000000000L + index)).ToArray(),
            rows.Select(row => row.Time).ToArray());
    }

    /// <summary>
    /// 保証：単独のサロゲートと、3バイトずつ符号化された対は、16ビットの値のまま復元する。
    /// 置換文字にすると実在するファイルを別のパスとして扱う。
    /// </summary>
    [TestMethod]
    public void Response_PreservesSurrogatesEncodedAsThreeBytes()
    {
        byte[] prefix = Utf8(@"C:\a");
        byte[][] paths =
        [
            [.. prefix, 0xED, 0xA0, 0x80, .. Utf8("b.wav")],
            [.. prefix, 0xED, 0xBF, 0xBF],
            [.. prefix, 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80, .. Utf8("\U0001F600")]
        ];

        List<(string Path, DateTime? Time)> rows = Read(new EverythingResponseBuilder { Items = [.. paths.Select(path => new Item(path))] }.ToResponse());

        CollectionAssert.AreEqual(new[] { "C:\\a\uD800b.wav", "C:\\a\uDFFF", "C:\\a\uD83D\uDE00\uD83D\uDE00" }, rows.Select(row => row.Path).ToArray());
    }

    /// <summary>保証：日時がないことを表す値と範囲外の値だけを「日時なし」とし、表現できる最大の日時は失わない。</summary>
    [TestMethod]
    [DataRow(0uL, false)]
    [DataRow(ulong.MaxValue, false)]
    [DataRow(2650467744000000000uL, false)]
    [DataRow(2650467743999999999uL, true)]
    [DataRow(1uL, true)]
    public void FileTime_DistinguishesMissingAndOutOfRangeValues(ulong fileTime, bool hasValue)
    {
        DateTime? actual = EverythingResponseReader.ConvertFileTimeUtc(fileTime);

        Assert.AreEqual(hasValue, actual.HasValue);
        if (hasValue)
        {
            Assert.AreEqual(new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks((long)fileTime), actual);
        }
    }

    /// <summary>保証：最終の区切りで読み終え、相手が接続を保っていても切断を待たない。直後に別の応答が続いても読まない。</summary>
    [TestMethod]
    public void Response_CompletesAtFinalFrame()
    {
        byte[] response = EverythingResponseBuilder.ForFiles(false, @"C:\a.wav");

        Assert.AreEqual(1, Read(response, staysConnected: true).Count);
        Assert.AreEqual(1, Read([.. response, 1, 2, 3], staysConnected: true).Count);
    }

    public static IEnumerable<object[]> InvalidResponses()
    {
        Item file = new(Utf8(@"C:\a.wav"), 1uL);
        EverythingResponseBuilder valid = new() { Items = [file, file] };
        byte[] validResponse = valid.ToResponse();
        byte[] validBody = valid.ToBody();
        yield return ["エラー応答", EverythingResponseBuilder.Frame(500u, []), false];
        yield return ["未知の種別", EverythingResponseBuilder.Frame(300u, validBody), false];
        yield return ["途中で切断", validResponse[..^3], false];
        yield return ["最終の区切りがない", EverythingResponseBuilder.Frame(100u, validBody), false];
        yield return ["最終の区切りが早い", EverythingResponseBuilder.Frame(200u, validBody.AsSpan(0, validBody.Length - 4)), false];
        yield return ["同じ区切りの余剰", new EverythingResponseBuilder { Items = [file], Trailing = [0] }.ToResponse(), false];
        yield return ["次の区切りの余剰", (byte[])[.. EverythingResponseBuilder.Frame(100u, validBody), .. EverythingResponseBuilder.Frame(200u, [0])], false];
        yield return ["巨大な宣言長", EverythingResponseBuilder.Frame(200u, [0, 0, 0, 0], uint.MaxValue), false];
        yield return ["巨大なパスの長さ", EverythingResponseBuilder.Frame(200u,
            [.. new EverythingResponseBuilder { Items = [file] }.ToBody()[..^9], 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x70]), false];
        yield return ["開始位置がずれる", new EverythingResponseBuilder { Items = [file], Offset = 1uL }.ToResponse(), false];
        yield return ["件数の不足", new EverythingResponseBuilder { Items = [file, file], FileCount = 3uL }.ToResponse(), false];
        yield return ["項目の不足", new EverythingResponseBuilder { Items = [file], FileCount = 2uL, ViewportCount = 2uL }.ToResponse(), false];
        yield return ["項目の超過", new EverythingResponseBuilder { Items = [file, file], FileCount = 1uL, ViewportCount = 1uL }.ToResponse(), false];
        yield return ["件数のあふれ", new EverythingResponseBuilder { Items = [file], FileCount = ulong.MaxValue, FolderCount = 2uL }.ToResponse(), false];
        yield return ["項目がフォルダ", new EverythingResponseBuilder { Items = [file with { ItemFlags = 1 }] }.ToResponse(), false];
        yield return ["応答がフォルダ", new EverythingResponseBuilder { Items = [file], Folders = true }.ToResponse(), false];
        yield return ["属性の不足", new EverythingResponseBuilder { Items = [file] }.ToResponse(), true];
        yield return ["属性の重複", new EverythingResponseBuilder { Items = [file], Properties = [new(240u, 0u, 8), new(240u, 0u, 8)] }.ToResponse(), true];
        yield return ["要求していない属性", new EverythingResponseBuilder { Items = [file], Properties = EverythingResponseBuilder.PathAndTime }.ToResponse(), false];
        yield return ["異なる属性", new EverythingResponseBuilder { Items = [file], Properties = [new(0u, 0u, 8)] }.ToResponse(), false];
        yield return ["パスの未対応の型", new EverythingResponseBuilder { Items = [file], Properties = [new(240u, 0u, 5)] }.ToResponse(), false];
        yield return ["日時の未対応の型", new EverythingResponseBuilder { Items = [file], Properties = [new(240u, 0u, 8), new(5u, 0u, 4)] }.ToResponse(), true];
        yield return ["書式付きの属性", new EverythingResponseBuilder { Items = [file], Properties = [new(240u, 1u, 8)] }.ToResponse(), false];
        yield return ["空のパス", new EverythingResponseBuilder { Items = [new([])] }.ToResponse(), false];
        yield return ["区切りのないパス", new EverythingResponseBuilder { Items = [new(Utf8("a.wav"))] }.ToResponse(), false];
        yield return ["末尾名のないパス", new EverythingResponseBuilder { Items = [new(Utf8(@"C:\a\"))] }.ToResponse(), false];
        yield return ["NULを含むパス", new EverythingResponseBuilder { Items = [new(Utf8("C:\\a\0b.wav"))] }.ToResponse(), false];
        yield return ["不正なUTF-8", new EverythingResponseBuilder { Items = [file, new([.. Utf8(@"C:\a"), 0xC3, 0x28])] }.ToResponse(), false];
        yield return ["途中で終わるUTF-8", new EverythingResponseBuilder { Items = [new([.. Utf8(@"C:\a"), 0xED, 0xA0])] }.ToResponse(), false];
        yield return ["日時の途中で切断", new EverythingResponseBuilder { Items = [file], Properties = EverythingResponseBuilder.PathAndTime }.ToResponse()[..^2], true];
        // フラグ、件数（0、0、0、0）の後、並べ替え数の長さが64ビットを超える。桁あふれで0とみなすと、残りは項目のない正しい応答になる。
        yield return ["長さのあふれ", EverythingResponseBuilder.Frame(200u,
            [.. new byte[20], .. Enumerable.Repeat((byte)0xFF, 7), .. BitConverter.GetBytes(18446744069414518531uL), 1, 240, 0, 0, 0, 0, 0, 0, 0, 8]), false];
    }

    /// <summary>保証：形式・件数・種別・文字のどれか一つでも不正なら、途中までの行があっても検索全体を失敗とする。</summary>
    [TestMethod]
    [DynamicData(nameof(InvalidResponses))]
    public void Response_RejectsInvalidData(string condition, byte[] response, bool includeTime)
    {
        EverythingQueryException failure = Assert.ThrowsExactly<EverythingQueryException>(() => Read(response, includeTime), condition);

        StringAssert.StartsWith(failure.Reason, "everything_");
        Assert.IsFalse(failure.Reason.Contains("a.wav", StringComparison.Ordinal));
    }

    private static List<(string Path, DateTime? Time)> Read(byte[] response, bool includeTime = false, int readLength = int.MaxValue, bool staysConnected = false)
    {
        List<(string, DateTime?)> rows = [];
        using var stream = new ScriptedEverythingStream(_ => response, readLength) { StaysConnected = staysConnected };
        var query = new EverythingQuery("q", folders: false, includeTime, row => rows.Add((EverythingText.DecodeToString(row.Path), row.LastWriteTimeUtc)));
        EverythingProtocol.Execute(stream, query, Stopwatch.StartNew(), CancellationToken.None);
        Assert.AreEqual((ulong)rows.Count, query.HitCount);
        return rows;
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
}
