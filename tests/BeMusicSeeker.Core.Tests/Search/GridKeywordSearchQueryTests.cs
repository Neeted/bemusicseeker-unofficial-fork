using System.Globalization;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class GridKeywordSearchQueryTests
{
    /// <summary>通常語が題名・ジャンル・MD5・SHA256へ一致することを確認し、全体検索からメタデータや識別子を落とす誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_GlobalKeywordSearchesMetadataAndHashes()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("genrex").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("abcdef").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("1234567890").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>題名・作者・ハッシュを含む複数語は全て一致した場合だけ通すことを確認し、一語の一致でAND条件を満たす誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_UsesAndForMultipleTokens()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("alpha artistx abcdef").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("alpha missing").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>題名・作者・各ハッシュの指定は指定項目だけへ一致し、別項目の値や非対応memoは通さないことを確認し、指定項目を全体検索へ広げる誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_FieldQueryLimitsSearchTarget()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:alpha artist:artistx md5:abcdef sha256:123456").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("title:artistx").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("memo:alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>複数の参照表を持つ譜面でplaylist・ref・tableと正規表現が表名へ一致し、記号だけでは一致しないことを確認し、表名を記号と取り違える誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_PlaylistFieldSearchesReferenceNames()
    {
        ChartFile file = CreateFile();
        BMSTable[] tables =
        [
            CreateTable("Satellite sl", "★"),
            CreateTable("Second Table", "★★"),
            CreateTable("GENOSIDE", "▽")
        ];
        PlaylistReferenceIndex index = CreatePlaylistReferenceIndex(file, tables);
        var libraryRow = LibraryChartRow.FromChartFile(file);
        libraryRow.SetPlaylistReferenceDisplayProvider(row => index.Find(row.Chart));

        Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:\"Satellite sl\"").MatchesLibraryChartRow(libraryRow));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("ref:\"Second Table\"").MatchesLibraryChartRow(libraryRow));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("table:GENOSIDE").MatchesLibraryChartRow(libraryRow));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:re:^GENOSIDE$").MatchesLibraryChartRow(libraryRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("playlist:★").MatchesLibraryChartRow(libraryRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("playlist:★★").MatchesLibraryChartRow(libraryRow));

        var playlistRow = new PlaylistDetailSourceRow(
            new BMSTableEntry(file),
            (file),
            playlistReferenceDisplayProvider: chart => index.Find(chart));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:\"Satellite sl\"").MatchesLibraryChartRow(libraryRow));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:\"Second Table\"").MatchesPlaylistDetail(playlistRow));
    }

    /// <summary>SHA256で参照したbmsonでも表名の三別名検索が通り、記号だけは通らないことを確認し、BMS専用識別子に依存して参照表検索を欠落させる誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_PlaylistFieldSearchesBmsonReferenceProjection()
    {
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Songs\Bmson\chart.bmson",
            Folder = "BmsonFolder",
            Title = "BmsonTitle",
            RawTitle = "BmsonTitle",
            Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Sha256 = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
        };
        var table = new BMSTable
        {
            name = "Bmson Table",
            symbol = "BMSN",
            entries = [CreateBmsonPlaylistEntry(song.Sha256)]
        };
        PlaylistReferenceIndex index = PlaylistReferenceIndex.Empty;
        index.ReplaceTables([new PlaylistReferenceTableSnapshot(table, table.symbol, table.name, table.entries)]);
        var row = LibraryChartRow.FromChartFile((song));
        row.SetPlaylistReferenceDisplayProvider(row => index.Find(row.hash, row.sha256));

        Assert.AreEqual("BMSN", row.RefTablesSymbols);
        Assert.AreEqual("Bmson Table", row.RefTablesNames);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("playlist:\"Bmson Table\"").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("ref:\"Bmson Table\"").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("table:\"Bmson Table\"").MatchesLibraryChartRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("playlist:BMSN").MatchesLibraryChartRow(row));
    }

    /// <summary>source行の題名・作者・分類・パス・各ハッシュと参照表に同時一致し、library行と同じ結果となることを確認し、source経路の投影または検索項目の欠落を検出します。</summary>
    [TestMethod]
    public void MatchesChartListSourceRow_UsesSafeIdentityFieldsWithoutLibraryChartRow()
    {
        ChartFile file = CreateFile();
        BMSTable[] tables =
        [
            CreateTable("Satellite sl", "★"),
            CreateTable("GENOSIDE", "▽")
        ];
        PlaylistReferenceIndex index = CreatePlaylistReferenceIndex(file, tables);
        ChartListSourceRow sourceRow = CreateSourceRow(file, row => index.Find(row.Chart));
        var libraryRow = LibraryChartRow.FromChartFile(file);
        libraryRow.SetPlaylistReferenceDisplayProvider(row => index.Find(row.Chart));

        var query = GridKeywordSearchQuery.Parse("alpha artist:artistx genre:genrex tag:tagx path:alpha md5:abcdef sha256:123456 playlist:GENOSIDE");

        Assert.AreEqual(sourceRow.Chart.Title, sourceRow.Title);
        Assert.AreEqual(sourceRow.Chart.Artist, sourceRow.Artist);
        Assert.AreEqual(sourceRow.Chart.Genre, sourceRow.Genre);
        Assert.AreEqual(sourceRow.Chart.Folder, sourceRow.Folder);
        Assert.AreEqual(sourceRow.Chart.Tag, sourceRow.Tag);
        Assert.AreEqual(sourceRow.Chart.Path, sourceRow.Path);
        Assert.AreEqual(sourceRow.Chart.Md5, sourceRow.Hash);
        Assert.AreEqual(sourceRow.Chart.Sha256, sourceRow.Sha256);
        Assert.IsTrue(query.MatchesChartListSourceRow(sourceRow));
        Assert.AreEqual(query.MatchesLibraryChartRow(libraryRow), query.MatchesChartListSourceRow(sourceRow));
    }

    /// <summary>bmsonの通常メタデータとモード・レベルをsource行に投影してlibrary行と同じ検索結果を得ることを確認し、BMS用投影に依存してbmsonの値を落とす誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartListSourceRow_UsesBmsonFallbackValues()
    {
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Songs\Bmson\chart.bmson",
            Folder = "BmsonFolder",
            Title = "BmsonTitle Sub",
            RawTitle = "BmsonTitle",
            Subtitle = "Sub",
            Artist = "BmsonArtist",
            RawArtist = "BmsonArtist",
            Genre = "BmsonGenre",
            ModeHint = "beat-7k",
            Mode = 7,
            Level = 7,
            LevelText = "7",
            Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Sha256 = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
        };
        ChartListSourceRow sourceRow = CreateSourceRow(song);

        var query = GridKeywordSearchQuery.Parse("title:BmsonTitle artist:BmsonArtist genre:BmsonGenre path:bmson md5:bbbb sha256:cccc");

        Assert.AreEqual(sourceRow.Chart.Title, sourceRow.Title);
        Assert.AreEqual(sourceRow.Chart.Artist, sourceRow.Artist);
        Assert.AreEqual(sourceRow.Chart.Genre, sourceRow.Genre);
        Assert.AreEqual(sourceRow.Chart.Folder, sourceRow.Folder);
        Assert.AreEqual(sourceRow.Chart.LevelText, sourceRow.Level);
        Assert.AreEqual(sourceRow.Chart.Path, sourceRow.Path);
        Assert.AreEqual(sourceRow.Chart.Mode, sourceRow.Mode);
        Assert.AreEqual(sourceRow.Chart.Level, sourceRow.LevelValue);
        Assert.AreEqual(sourceRow.Chart.Md5, sourceRow.Hash);
        Assert.AreEqual(sourceRow.Chart.Sha256, sourceRow.Sha256);
        Assert.IsTrue(query.MatchesChartListSourceRow(sourceRow));
        Assert.AreEqual(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile((song))), query.MatchesChartListSourceRow(sourceRow));
    }

    /// <summary>BMSとbmsonの新しい捕捉入力から作ると表示と識別子が更新され、詳細提供元のレベルと詳細参照は保持することを確認し、古い表示や詳細投影の切断を検出します。</summary>
    [TestMethod]
    public void ChartListSourceRow_AppliesCommonCurrentAndReadsChartInfoProvider()
    {
        ChartFile file = CreateFile() with { Token = new OwnedChartToken() };
        ChartFile captured = file;
        BeMusicSeeker.Models.ChartDetails bmsChartInfo = CreateChartInfo(level: 10, sha256: file.Sha256, md5: file.Md5);
        ChartListSourceRow bmsSourceRow = CreateSourceRow(file, chartInfo: bmsChartInfo);

        file = file with { Title = "Changed Title", RawTitle = "Changed Title" };
        file = file with { Genre = "Changed Genre" };
        file = file with { Tag = "Changed Tag" };
        file = file with { Path = @"C:\Songs\Changed\chart.bms" };
        file = file with { Md5 = "ffffffffffffffffffffffffffffffff" };

        bmsSourceRow = CreateSourceRow(file, chartInfo: bmsChartInfo);
        Assert.AreEqual("Alpha Title", captured.Title);
        Assert.AreEqual("Changed Title", bmsSourceRow.Title);
        Assert.AreEqual("Changed Genre", bmsSourceRow.Genre);
        Assert.AreEqual("Changed Tag", bmsSourceRow.Tag);
        Assert.AreEqual(@"C:\Songs\Changed\chart.bms", bmsSourceRow.Path);
        Assert.AreEqual("ffffffffffffffffffffffffffffffff", bmsSourceRow.Hash);
        Assert.AreSame(bmsChartInfo, bmsSourceRow.ChartInfo);
        Assert.AreSame(bmsChartInfo, bmsSourceRow.Chart.ChartInfo);
        Assert.AreEqual(10, bmsSourceRow.ChartLevelSortKey);

        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Songs\Bmson\chart.bmson",
            Title = "BmsonTitle",
            RawTitle = "BmsonTitle",
            Artist = "BmsonArtist",
            RawArtist = "BmsonArtist",
            ModeHint = "beat-7k",
            Mode = 7,
            Level = 7,
            LevelText = "7",
            Md5 = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            Sha256 = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc"
        };
        song = song with { Token = new OwnedChartToken() };
        BeMusicSeeker.Models.ChartDetails bmsonChartInfo = CreateChartInfo(level: 11, sha256: song.Sha256, md5: song.Md5);
        ChartListSourceRow bmsonSourceRow = CreateSourceRow(song, chartInfo: bmsonChartInfo);

        song = song with { Title = "Changed Bmson", RawTitle = "Changed Bmson" };
        song = song with { Genre = "Changed Genre" };
        song = song with { Level = 9, LevelText = "9" };
        song = song with { ModeHint = "beat-5k", Mode = 5 };
        song = song with { Path = @"C:\Songs\Changed\chart.bmson" };
        song = song with { Md5 = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee" };

        bmsonSourceRow = CreateSourceRow(song, chartInfo: bmsonChartInfo);
        Assert.AreEqual("Changed Bmson", bmsonSourceRow.Title);
        Assert.AreEqual("Changed Genre", bmsonSourceRow.Genre);
        Assert.AreEqual("9", bmsonSourceRow.Level);
        Assert.AreEqual(5, bmsonSourceRow.Mode);
        Assert.AreEqual(@"C:\Songs\Changed\chart.bmson", bmsonSourceRow.Path);
        Assert.AreEqual("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", bmsonSourceRow.Hash);
        Assert.AreSame(bmsonChartInfo, bmsonSourceRow.ChartInfo);
        Assert.AreSame(bmsonChartInfo, bmsonSourceRow.Chart.ChartInfo);
        Assert.AreEqual(11, bmsonSourceRow.ChartLevelSortKey);
    }

    /// <summary>詳細とHARD・AAの成績を持つsource行で数値範囲と別名を組み合わせた検索がlibrary行と一致することを確認し、source経路だけ詳細や成績条件を落とす誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartListSourceRow_ScoreAndChartInfoFieldsMatchLibraryChartRow()
    {
        ChartFile file = CreateFile();
        BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo(sha256: file.Sha256, md5: file.Md5);
        file = ChartFileProjection.WithScore(file, ChartTestValues.Score(ClearType.HARD, RankType.AA, 850, 100, 1000, 900, 8, 0, false));
        ChartListSourceRow sourceRow = CreateSourceRow(file, chartInfo: chartInfo);
        var libraryRow = LibraryChartRow.FromChartFile(file);
        libraryRow.SetChartInfoProjectionProvider(CreateChartInfoProvider(chartInfo));

        var query = GridKeywordSearchQuery.Parse("level:12 feature:random notes:>=2000 clear:HC rank:AA score:>=1800 bp:<10");

        Assert.IsTrue(query.MatchesChartListSourceRow(sourceRow));
        Assert.AreEqual(query.MatchesLibraryChartRow(libraryRow), query.MatchesChartListSourceRow(sourceRow));
    }

    /// <summary>特徴・判定・クリア・ランク・EXスコア・BPの正規表現がsource行とlibrary行で一致することを確認し、数値や分類の検索文字列を経路ごとに変える誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartListSourceRow_RegexScoreAndChartInfoFieldsMatchLibraryChartRow()
    {
        ChartFile file = CreateFile();
        BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo(sha256: file.Sha256, md5: file.Md5);
        file = ChartFileProjection.WithScore(file, ChartTestValues.Score(ClearType.HARD, RankType.AA, 850, 100, 1000, 900, 8, 0, false));
        ChartListSourceRow sourceRow = CreateSourceRow(file, chartInfo: chartInfo);
        var libraryRow = LibraryChartRow.FromChartFile(file);
        libraryRow.SetChartInfoProjectionProvider(CreateChartInfoProvider(chartInfo));

        var query = GridKeywordSearchQuery.Parse("feature:re:RANDOM judge:re:EASY clear:re:HARD rank:re:^AA$ score:re:^1800$ bp:re:^8$");

        Assert.IsTrue(query.MatchesChartListSourceRow(sourceRow));
        Assert.AreEqual(query.MatchesLibraryChartRow(libraryRow), query.MatchesChartListSourceRow(sourceRow));
    }

    /// <summary>未知の項目・空の値・空の項目名は譜面に一致しないことを確認し、不完全な指定を通常語や無条件一致へ置き換える誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_UnknownOrEmptyFieldQueryDoesNotMatch()
    {
        ChartFile file = CreateFile();

        Assert.IsFalse(GridKeywordSearchQuery.Parse("unknown:alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("title:").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse(":alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>ドライブ付きパス・ドライブ名だけ・小文字パスが警告なしで一致することを確認し、Windowsのコロンを未知の検索項目と解釈する誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_WindowsDriveLetterTokenIsGlobalKeyword()
    {
        ChartFile file = CreateFile();
        file = file with { Path = @"D:\BMS\Alpha\chart.bms" };

        var drivePathQuery = GridKeywordSearchQuery.Parse(@"D:\BMS\");
        var driveRelativeQuery = GridKeywordSearchQuery.Parse("D:");
        var lowerDrivePathQuery = GridKeywordSearchQuery.Parse(@"d:\bms\");

        Assert.IsTrue(drivePathQuery.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(driveRelativeQuery.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(lowerDrivePathQuery.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.AreEqual(0, drivePathQuery.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
        Assert.AreEqual(0, driveRelativeQuery.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
        Assert.AreEqual(0, lowerDrivePathQuery.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
    }

    /// <summary>引用した複合題名とエスケープ引用符、閉じ引用符欠落を受理し、異なる句は除くことを確認し、引用句を単語へ分割したり互換入力を拒否する誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_QuoteSearchTreatsPhraseAsSingleToken()
    {
        ChartFile file = CreateFile();
        ChartFile quotedFile = ChartTestValues.Empty();
        quotedFile = quotedFile with { Title = "Alpha \"Quoted\"", RawTitle = "Alpha \"Quoted\"" };

        Assert.IsTrue(GridKeywordSearchQuery.Parse("\"Alpha Title\"").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:\"Alpha Title\"").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:\"Alpha \\\"Quoted\\\"\"").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(quotedFile)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("\"Alpha Title").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("\"Alpha Missing\"").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>否定した作者だけを除外し、単独の否定記号は一致せず題名内のハイフンは保持することを確認し、否定の範囲や記号の解釈を取り違える誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_NegationExcludesMatchingRows()
    {
        ChartFile file = CreateFile();
        ChartFile hyphenatedFile = ChartTestValues.Empty();
        hyphenatedFile = hyphenatedFile with { Title = "foo-bar", RawTitle = "foo-bar" };

        Assert.IsTrue(GridKeywordSearchQuery.Parse("alpha -artist:other").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("alpha -artist:artistx").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("-").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("foo-bar").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(hyphenatedFile)));
    }

    /// <summary>同じ項目の選択肢と引用句にORを適用し、全選択肢不一致や空ORを除外することを確認し、ORを式全体の無条件一致へ広げる誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_OrSearchIsLimitedToTokenAlternatives()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:missing|alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:\"Alpha Title\"|missing").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("title:missing|other").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("|").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>全体および題名指定の正規表現が一致し、作者不一致と壊れた式は一致しないことを確認し、適用先の混同や不正正規表現の受理を検出します。</summary>
    [TestMethod]
    public void MatchesChartList_RegexSearchSupportsGlobalAndFieldQueries()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("re:^alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:re:^alpha\\s+title$").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("artist:re:^alpha").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("title:re:[").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>各検索入口で実在する表示候補の空文字とnullを空欄として評価し、空白・文字ありと区別します。候補を除外したり、nullをそのままRegexへ渡す誤りを検出します。</summary>
    [TestMethod]
    [DataRow(null, true)]
    [DataRow("", true)]
    [DataRow(" ", false)]
    [DataRow("text", false)]
    public void MatchesRegex_DisplayBlankCandidatesAreEvaluated(string? value, bool blank)
    {
        ChartFile file = CreateFile() with { Tag = value };
        var libraryRow = LibraryChartRow.FromChartFile(file);
        ChartListSourceRow sourceRow = CreateSourceRow(file);
        var detailRow = new PlaylistDetailSourceRow(new BMSTableEntry(file) { memo = value, comment = value }, file);
        var summaryRow = new PlaylistSummaryRow { Name = value };
        (string Field, Func<GridKeywordSearchQuery, bool> Matches)[] targets =
        [
            ("tag", query => query.MatchesLibraryChartRow(libraryRow)),
            ("tag", query => query.MatchesChartListSourceRow(sourceRow)),
            ("memo", query => query.MatchesPlaylistDetail(detailRow)),
            ("comment", query => query.MatchesPlaylistDetail(detailRow)),
            ("name", query => query.MatchesPlaylistSummary(summaryRow))
        ];
        foreach ((string field, Func<GridKeywordSearchQuery, bool> matches) in targets)
        {
            foreach ((string pattern, bool expected) in new[] { ("^$", blank), (".*", true), (".+", !blank) })
            {
                Assert.AreEqual(expected, matches(GridKeywordSearchQuery.Parse(field + ":re:" + pattern)), field + ":" + pattern);
                Assert.AreEqual(!expected, matches(GridKeywordSearchQuery.Parse("-" + field + ":re:" + pattern)), "-" + field + ":" + pattern);
            }
        }
    }

    /// <summary>全体検索の既存候補にも空欄を評価し、参照名の0候補や非対応項目には空文字を捏造しません。履歴の未解決MD5空欄も同じ規則へ渡します。</summary>
    [TestMethod]
    public void MatchesRegex_BlankCandidateDiffersFromAbsentCandidates()
    {
        ChartFile file = CreateFile();
        var display = new PlaylistReferenceDisplay([new PlaylistReferenceTableDisplaySnapshot("SL", "Satellite")]);
        var libraryRow = LibraryChartRow.FromChartFile(file);
        libraryRow.SetPlaylistReferenceDisplayProvider(_ => display);
        ChartListSourceRow sourceRow = CreateSourceRow(file, _ => display);
        Assert.IsFalse(GridKeywordSearchQuery.Parse("re:^$").MatchesLibraryChartRow(libraryRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("re:^$").MatchesChartListSourceRow(sourceRow));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("re:^$").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file with { Sha256 = string.Empty })));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("re:^$").MatchesChartListSourceRow(CreateSourceRow(file with { Sha256 = string.Empty })));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("sha256:re:^$").MatchesChartListSourceRow(CreateSourceRow(file with { Sha256 = null })));

        var detailRow = new PlaylistDetailSourceRow(new BMSTableEntry(file), file);
        PlayHistoryRow historyRow = CreateRegexHistoryRow(beatoraja: true, new DateTime(2026, 8, 27, 12, 34, 56, DateTimeKind.Local));
        foreach (string pattern in new[] { "^$", ".*", ".+" })
        {
            var query = GridKeywordSearchQuery.Parse("playlist:re:" + pattern);
            var negated = GridKeywordSearchQuery.Parse("-playlist:re:" + pattern);
            Assert.IsFalse(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
            Assert.IsFalse(query.MatchesChartListSourceRow(CreateSourceRow(file)));
            Assert.IsFalse(query.MatchesPlaylistDetail(detailRow));
            Assert.IsFalse(query.MatchesPlayHistoryRow(historyRow));
            Assert.IsTrue(negated.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
            Assert.IsTrue(negated.MatchesChartListSourceRow(CreateSourceRow(file)));
            Assert.IsTrue(negated.MatchesPlaylistDetail(detailRow));
            Assert.IsTrue(negated.MatchesPlayHistoryRow(historyRow));
            Assert.AreEqual(pattern != ".+", GridKeywordSearchQuery.Parse("md5:re:" + pattern).MatchesPlayHistoryRow(historyRow));
            Assert.AreEqual(pattern == ".+", GridKeywordSearchQuery.Parse("-md5:re:" + pattern).MatchesPlayHistoryRow(historyRow));
        }
        foreach (string expression in new[] { "unknown:re:.*", "-unknown:re:.*", "memo:re:^$", "-memo:re:^$" })
        {
            var query = GridKeywordSearchQuery.Parse(expression);
            Assert.IsFalse(query.MatchesLibraryChartRow(libraryRow));
            Assert.IsFalse(query.MatchesChartListSourceRow(sourceRow));
            Assert.IsTrue(query.GetDiagnostics(GridKeywordSearchContext.ChartList).Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.UnknownField));
        }
    }

    /// <summary>単一バックスラッシュの文字クラスと補集合を通常一覧の表示行・source行で評価し、式全体の大小文字変換や二重escapeを検出します。</summary>
    [TestMethod]
    [DataRow(@"title:re:^\d$", "1", "A")]
    [DataRow(@"title:re:^\D$", "A", "1")]
    [DataRow(@"title:re:^A\sB$", "A B", "AxB")]
    [DataRow(@"title:re:^A\SB$", "AxB", "A B")]
    [DataRow(@"title:re:^\w$", "A", "!")]
    [DataRow(@"title:re:^\W$", "!", "A")]
    public void MatchesChartList_RegexCharacterClassCasePreservesMeaning(string expression, string matchingTitle, string otherTitle)
    {
        var query = GridKeywordSearchQuery.Parse(expression);
        ChartFile matching = ChartTestValues.Empty() with { Title = matchingTitle, RawTitle = matchingTitle };
        ChartFile other = ChartTestValues.Empty() with { Title = otherTitle, RawTitle = otherTitle };

        Assert.IsTrue(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(matching)));
        Assert.IsFalse(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(other)));
        Assert.IsTrue(query.MatchesChartListSourceRow(ChartListSourceRow.FromChartFile(matching)));
        Assert.IsFalse(query.MatchesChartListSourceRow(ChartListSourceRow.FromChartFile(other)));
    }

    /// <summary>正規表現本体の縦線を選択肢の区切りへ分割せず一つの式として評価することを確認し、群の途中で式を割る誤り、引用本体の再分割、通常値のORまで正規表現にする誤りを検出します。</summary>
    /// <remarks>通常一覧の表示行だけを入口にします。履歴DATEの本体全体は <c>MatchesPlayHistoryRow_DateRegexIncludesDisplayedTimestamp</c> が担当します。</remarks>
    [TestMethod]
    [DataRow("title:re:^(alpha|beta)$", "alpha", true)]
    [DataRow("title:re:^(alpha|beta)$", "beta", true)]
    [DataRow("title:re:^(alpha|beta)$", "alphabeta", false)]
    [DataRow("title:re:^(alpha|beta)$", "gamma", false)]
    [DataRow("-title:re:^(alpha|beta)$", "alpha", false)]
    [DataRow("-title:re:^(alpha|beta)$", "gamma", true)]
    [DataRow("re:^(alpha|beta)$", "beta", true)]
    [DataRow("re:^(alpha|beta)$", "alphabeta", false)]
    [DataRow("re:alpha|beta", "alpha", true)]
    [DataRow("re:alpha|beta", "alphabeta", true)]
    [DataRow("re:alpha|beta", "gamma", false)]
    [DataRow("title:re:alpha|beta", "beta", true)]
    [DataRow("title:re:alpha|beta", "alphabeta", true)]
    [DataRow("title:re:alpha|beta", "gamma", false)]
    [DataRow("title:re:\"^a b|c$\"", "a b x", true)]
    [DataRow("title:re:\"^a b|c$\"", "xc", true)]
    [DataRow("title:re:\"^a b|c$\"", "a", false)]
    [DataRow("title:re:\"^(alpha|beta)$\"", "alpha", true)]
    [DataRow("title:re:\"^(alpha|beta)$\"", "alphabeta", false)]
    [DataRow("title:abc|re:x.", "re:x.", true)]
    [DataRow("title:abc|re:x.", "xy", false)]
    public void MatchesRegex_PipeInsideBodyIsOneExpression(string expression, string title, bool expected)
    {
        ChartFile file = ChartTestValues.Empty() with { Title = title, RawTitle = title };

        var query = GridKeywordSearchQuery.Parse(expression);

        Assert.AreEqual(expected, query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)), expression + " / " + title);
        Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.ChartList).Count, expression);
    }

    /// <summary>本体全体が無効な正規表現は否定形を含め全行不一致で、本体全体を値とする警告を一件だけ出すことを確認し、選択肢ごとの部分有効判定や警告の重複・値の欠落を検出します。</summary>
    [TestMethod]
    [DataRow("title:re:(a|", "(a|")]
    [DataRow("title:re:(alpha|beta", "(alpha|beta")]
    [DataRow("re:(alpha|beta", "(alpha|beta")]
    public void GetDiagnostics_InvalidRegexBodyInvalidatesWholeConditionWithOneDiagnostic(string expression, string body)
    {
        ChartFile file = ChartTestValues.Empty() with { Title = "alpha", RawTitle = "alpha" };
        var row = LibraryChartRow.FromChartFile(file);

        foreach (string text in new[] { expression, "-" + expression })
        {
            var query = GridKeywordSearchQuery.Parse(text);
            IReadOnlyList<GridKeywordSearchDiagnostic> diagnostics = query.GetDiagnostics(GridKeywordSearchContext.ChartList);

            Assert.IsFalse(query.MatchesLibraryChartRow(row), text);
            Assert.AreEqual(1, diagnostics.Count, text);
            Assert.AreEqual(GridKeywordSearchDiagnosticKind.InvalidRegex, diagnostics[0].Kind, text);
            Assert.AreEqual(body, diagnostics[0].Value, text);
        }
        IReadOnlyList<GridKeywordSearchDiagnostic> history = GridKeywordSearchQuery.Parse("date:re:(2026|").GetDiagnostics(GridKeywordSearchContext.PlayHistory);
        Assert.AreEqual(1, history.Count);
        Assert.AreEqual(GridKeywordSearchDiagnosticKind.InvalidRegex, history[0].Kind);
        Assert.AreEqual("(2026|", history[0].Value);
        Assert.AreEqual(0, GridKeywordSearchQuery.Parse("title:re:^(alpha|beta)$").GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
    }

    /// <summary>memoの対応画面と非対応画面、および日時列を持つ画面だけの空date警告を区別することを確認し、表示先に関係なく同じ診断を出す誤りを検出します。</summary>
    [TestMethod]
    public void GetDiagnostics_ReportsContextSpecificWarnings()
    {
        var memoQuery = GridKeywordSearchQuery.Parse("memo:alpha");

        Assert.AreEqual(0, memoQuery.GetDiagnostics(GridKeywordSearchContext.PlaylistDetail).Count);
        Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, memoQuery.GetDiagnostics(GridKeywordSearchContext.ChartList)[0].Kind);
        Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, memoQuery.GetDiagnostics(GridKeywordSearchContext.PlaylistSummary)[0].Kind);

        var emptyDateQuery = GridKeywordSearchQuery.Parse("date:");
        foreach (GridKeywordSearchContext context in new[] { GridKeywordSearchContext.PlayHistory, GridKeywordSearchContext.PlaylistDetail, GridKeywordSearchContext.PlaylistSummary })
        {
            Assert.IsTrue(emptyDateQuery.GetDiagnostics(context)
                .Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.InvalidDate), context.ToString());
        }
        Assert.IsFalse(emptyDateQuery.GetDiagnostics(GridKeywordSearchContext.ChartList)
            .Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.InvalidDate));
    }

    /// <summary>未知項目・空指定・否定・OR・壊れた正規表現を同時に診断して検索結果は不一致を維持することを確認し、診断の欠落や警告による検索式の意味変更を検出します。</summary>
    [TestMethod]
    public void GetDiagnostics_ReportsInvalidConditionsWithoutChangingMatchSemantics()
    {
        ChartFile file = CreateFile();
        var query = GridKeywordSearchQuery.Parse("unknown:alpha title: - | title:re:[");
        GridKeywordSearchDiagnosticKind[] kinds = [.. query.GetDiagnostics(GridKeywordSearchContext.ChartList).Select(diagnostic => diagnostic.Kind)];

        CollectionAssert.Contains(kinds, GridKeywordSearchDiagnosticKind.UnknownField);
        CollectionAssert.Contains(kinds, GridKeywordSearchDiagnosticKind.EmptyFieldTerm);
        CollectionAssert.Contains(kinds, GridKeywordSearchDiagnosticKind.EmptyNegation);
        CollectionAssert.Contains(kinds, GridKeywordSearchDiagnosticKind.EmptyOr);
        CollectionAssert.Contains(kinds, GridKeywordSearchDiagnosticKind.InvalidRegex);
        Assert.IsFalse(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>引用句・否定・OR・正規表現を併用する正常式へ診断を出さないことを確認し、高度な有効構文を不正と判定する誤りを検出します。</summary>
    [TestMethod]
    public void GetDiagnostics_DoesNotReportValidAdvancedSyntax()
    {
        var query = GridKeywordSearchQuery.Parse("title:\"Alpha Title\" -artist:other title:alpha|beta title:re:^alpha");

        Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
    }

    /// <summary>異文化でも整数と小数・ミリ秒時間・丸め・難度・判定・複合特徴を固定数値表記へ変換することを確認し、検索にも使う表示値の単位や分類の変換誤りを検出します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    [DataRow("fr-FR")]
    [DataRow("th-TH")]
    public void ChartInfoDisplayFormatter_FormatsDisplayValues(string cultureName)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo();

            Assert.AreEqual("180", ChartInfoDisplayFormatter.FormatOptionalDouble(180.0));
            Assert.AreEqual("180.25", ChartInfoDisplayFormatter.FormatOptionalDouble(180.25));
            Assert.AreEqual("123.13 s", ChartInfoDisplayFormatter.FormatDuration(123130));
            Assert.AreEqual("2.47", ChartInfoDisplayFormatter.FormatFixedTwo(2.468));
            Assert.AreEqual("ANOTHER", ChartInfoDisplayFormatter.FormatDifficulty(4));
            Assert.AreEqual("EASY", ChartInfoDisplayFormatter.FormatJudge(100));
            Assert.AreEqual("LN RANDOM STOP", ChartInfoDisplayFormatter.FormatFeature(chartInfo.feature));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    /// <summary>詳細の閉区間・比較・開区間と難度・特徴・scratchの条件で一致と不一致を区別することを確認し、範囲演算や詳細別名の誤解釈を検出します。</summary>
    [TestMethod]
    public void MatchesChartList_ChartInfoNumericRangeAndAliases()
    {
        ChartFile file = CreateFile();
        BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo(sha256: file.Sha256, md5: file.Md5);
        var row = LibraryChartRow.FromChartFile(file);
        row.SetChartInfoProjectionProvider(CreateChartInfoProvider(chartInfo));

        Assert.IsTrue(GridKeywordSearchQuery.Parse("level:10..12 notes:>=2000 duration:<124").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("difficulty:another feature:random tn:2.0..").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("-feature:mine scratch:12").MatchesLibraryChartRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("feature:mine").MatchesLibraryChartRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("difficulty:insane").MatchesLibraryChartRow(row));
    }

    /// <summary>値欠落と定義フラグ未設定をundefined・undef・nullで検索し、詳細全体の有無も区別することを確認し、欠損をゼロや定義済みとして扱う誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_ChartInfoDefinedUndefinedTerms()
    {
        ChartFile file = CreateFile();
        BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo(level: null, difficultyDefined: false, totalDefined: false, sha256: file.Sha256, md5: file.Md5);
        var row = LibraryChartRow.FromChartFile(file);
        row.SetChartInfoProjectionProvider(CreateChartInfoProvider(chartInfo));

        Assert.IsTrue(GridKeywordSearchQuery.Parse("level:undefined difficulty:undefined total:undefined").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("level:undef difficulty:null total:undef").MatchesLibraryChartRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("level:defined").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("feature:defined").MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("feature:undefined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(CreateFile())));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("feature:null").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(CreateFile())));
    }

    /// <summary>クリアとDJランクの別名・率の0から1の尺度・EXスコア等の範囲を検索し、EXH・PF・MAXも一致することを確認し、成績分類や率の百分率解釈を検出します。</summary>
    [TestMethod]
    public void MatchesChartList_ScoreFieldsSupportAliasesAndNumericRanges()
    {
        ChartFile file = CreateFile();
        file = ChartFileProjection.WithScore(file, ChartTestValues.Score(ClearType.HARD, RankType.AAA, 900, 100, 1000, 1200, 5, 0, false));

        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:HC").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:\"HARD CLEAR\"").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("rank:AAA").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("djlevel:AAA").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("rate:0.95").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("rate:>=0.9").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("rate:95").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("score:>=1700 combo:1000.. bp:0..10").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:defined score:defined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));

        file = ChartFileProjection.WithScore(file, new ChartScoreSnapshot(ClearType.EX_HARD, RankType.AAA));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:EXH").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        file = ChartFileProjection.WithScore(file, new ChartScoreSnapshot(ClearType.PA, RankType.AAA));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:PF").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        file = ChartFileProjection.WithScore(file, new ChartScoreSnapshot(ClearType.MAX, RankType.MAX));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:MAX dj:MAX").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>通常一覧の二入口と表詳細でRATEの数値・正規表現は0～1のinvariant文字列を使い、百分率と文化圏依存の小数カンマを受け付けません。表示百分率は列表示テストへ分担します。</summary>
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    public void RateSearch_NumericAndRegexUseInvariantFractionAcrossRowSources(string cultureName)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName, useUserOverride: false);
            ChartFile file = ChartFileProjection.WithScore(CreateFile(), ChartTestValues.Score(ClearType.HARD, RankType.AAA, 900, 100, 1000, 1200, 5, 0, false));
            var library = LibraryChartRow.FromChartFile(file);
            ChartListSourceRow source = CreateSourceRow(file);
            var detail = new PlaylistDetailSourceRow(new BMSTableEntry(file), file);
            foreach ((string text, bool expected) in new[] { ("rate:0.95", true), ("rate:>=0.9", true), ("rate:re:^0[.]95$", true), ("rate:95", false), ("rate:re:^95$", false), ("rate:re:^0,95$", false) })
            {
                var query = GridKeywordSearchQuery.Parse(text);
                Assert.AreEqual(expected, query.MatchesLibraryChartRow(library), text + " library");
                Assert.AreEqual(expected, query.MatchesChartListSourceRow(source), text + " source");
                Assert.AreEqual(expected, query.MatchesPlaylistDetail(detail), text + " detail");
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>
    /// 通常一覧の二入口と表詳細で、WAV・BGA・MOVIEの存在率を表示の百分率を100で割った0～1の値として検索することを確認します。
    /// 値のない行は未定義で数値条件に一致せず、正規表現では空欄として評価します。百分率のままの比較、乗算による小数誤差、
    /// 未定義と0%の混同、3項目の取り違え、項目指定のない語への混入、文化圏依存の小数カンマを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    public void ResourceHealthSearch_FractionDefinedRegexAndFieldIndependenceAcrossRowSources(string cultureName)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName, useUserOverride: false);
            ChartFile[] files =
            [
                CreateFile() with { WAVHealth = 100, BGAHealth = 57, MovieHealth = null },
                CreateFile() with { WAVHealth = 0, BGAHealth = null, MovieHealth = 87 },
                CreateFile() with { WAVHealth = null, BGAHealth = null, MovieHealth = null }
            ];
            (string Text, bool[] Expected)[] cases =
            [
                ("wav:1", [true, false, false]),
                ("wav:100", [false, false, false]),
                ("wav:0", [false, true, false]),
                ("wav:<1", [false, true, false]),
                ("wav:>=0", [true, true, false]),
                ("wav:defined", [true, true, false]),
                ("wav:undefined", [false, false, true]),
                ("wav:undef", [false, false, true]),
                ("wav:null", [false, false, true]),
                ("bga:0.57", [true, false, false]),
                ("bga:>=0.5", [true, false, false]),
                ("bga:0.5..0.57", [true, false, false]),
                ("bga:57", [false, false, false]),
                ("bga:undefined", [false, true, true]),
                ("movie:0.87", [false, true, false]),
                ("movie:0.5..0.9", [false, true, false]),
                ("movie:87", [false, false, false]),
                ("movie:defined", [false, true, false]),
                ("wav:re:^1$", [true, false, false]),
                ("bga:re:^0[.]57$", [true, false, false]),
                ("movie:re:^0[.]87$", [false, true, false]),
                ("movie:re:^0,87$", [false, false, false]),
                ("wav:re:^100", [false, false, false]),
                ("wav:re:^$", [false, false, true]),
                ("movie:re:^$", [true, false, true]),
                ("bga:1", [false, false, false]),
                ("bga:0", [false, false, false]),
                ("wav:0.87", [false, false, false]),
                ("movie:0.57", [false, false, false]),
                ("0.87", [false, false, false]),
                ("0.57", [false, false, false]),
                ("re:^0[.]87$", [false, false, false]),
                ("wav:1|undefined", [true, false, true]),
                ("-wav:1", [false, true, true])
            ];
            for (int index = 0; index < files.Length; index++)
            {
                var library = LibraryChartRow.FromChartFile(files[index]);
                ChartListSourceRow source = CreateSourceRow(files[index]);
                var detail = new PlaylistDetailSourceRow(new BMSTableEntry(files[index]), files[index]);
                foreach ((string text, bool[] expected) in cases)
                {
                    var query = GridKeywordSearchQuery.Parse(text);
                    string label = text + " row" + (index + 1);
                    Assert.AreEqual(expected[index], query.MatchesLibraryChartRow(library), label + " library");
                    Assert.AreEqual(expected[index], query.MatchesChartListSourceRow(source), label + " source");
                    Assert.AreEqual(expected[index], query.MatchesPlaylistDetail(detail), label + " detail");
                }
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>
    /// プレイ履歴・プレイリスト一覧・統合候補一覧では wav / bga / movie が未対応項目で、否定でも不一致となり項目ごとに未知の項目の診断を出すことと、
    /// 通常一覧と表詳細では診断を出さないことを確認します。対応画面の項目一覧を他の画面へ広げる誤りと、対応画面で警告を出す誤りを検出します。
    /// </summary>
    [TestMethod]
    public void ResourceHealthFields_UnsupportedContextsMismatchAndReportUnknownField()
    {
        PlayHistoryRow history = CreatePlayHistoryRow(finalized: true);
        var summary = new PlaylistSummaryRow { Name = "Alpha" };
        foreach (string text in new[] { "wav:undefined", "-wav:1", "bga:undefined", "-movie:1" })
        {
            var query = GridKeywordSearchQuery.Parse(text);
            Assert.IsFalse(query.MatchesPlayHistoryRow(history), text + " history");
            Assert.IsFalse(query.MatchesPlaylistSummary(summary), text + " summary");
            Assert.IsFalse(query.MatchesDuplicateMergeCandidate(@"C:\Songs\Alpha", "Alpha", "Alpha Title", "ArtistX", "status"), text + " candidate");
        }

        var fields = GridKeywordSearchQuery.Parse("wav:1 bga:defined movie:re:^$");
        foreach (GridKeywordSearchContext context in new[] { GridKeywordSearchContext.PlayHistory, GridKeywordSearchContext.PlaylistSummary, GridKeywordSearchContext.DuplicateMergeCandidate })
        {
            CollectionAssert.AreEquivalent(
                new[] { "wav", "bga", "movie" },
                fields.GetDiagnostics(context).Where(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.UnknownField).Select(diagnostic => diagnostic.Value).ToArray(),
                context.ToString());
        }
        Assert.AreEqual(0, fields.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
        Assert.AreEqual(0, fields.GetDiagnostics(GridKeywordSearchContext.PlaylistDetail).Count);
    }

    /// <summary>
    /// 3つの譜面検索入口でNPはプレイの有無、Fは記録されたランク、definedはランクの値の有無を判定します。
    /// 明示NPと記録済み0点の併存、プレイ済みかつランク不明、実際の未プレイを混同する誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow(ClearType.NO_SONG, false, false)]
    [DataRow(ClearType.NO_PLAY, false, false)]
    [DataRow(ClearType.NO_PLAY, true, false)]
    [DataRow(ClearType.NO_PLAY, true, true)]
    public void MatchesScore_RankNpUsesPlayStateAndPreservesManualRankAndClearTerms(
        ClearType clear, bool played, bool hasRank)
    {
        var score = new ChartScoreSnapshot(clear, hasRank ? RankType.F : RankType.INVALID,
            score: hasRank ? 0 : null, totalNotes: hasRank ? 100 : null, isPlayed: played);
        ChartFile file = ChartFileProjection.WithScore(CreateFile(), score);
        var libraryRow = LibraryChartRow.FromChartFile(file);
        ChartListSourceRow sourceRow = CreateSourceRow(file);
        var detailRow = new PlaylistDetailSourceRow(new BMSTableEntry(file), file);
        Func<GridKeywordSearchQuery, bool>[] targets =
        [
            query => query.MatchesLibraryChartRow(libraryRow),
            query => query.MatchesChartListSourceRow(sourceRow),
            query => query.MatchesPlaylistDetail(detailRow)
        ];
        foreach (Func<GridKeywordSearchQuery, bool> matches in targets)
        {
            Assert.AreEqual(!played, matches(GridKeywordSearchQuery.Parse("rank:NP")));
            Assert.AreEqual(!played, matches(GridKeywordSearchQuery.Parse("djlevel:nP")));
            Assert.AreEqual(!played, matches(GridKeywordSearchQuery.Parse("DJ:Np")));
            Assert.AreEqual(hasRank, matches(GridKeywordSearchQuery.Parse("rank:f")));
            Assert.AreEqual(hasRank, matches(GridKeywordSearchQuery.Parse("rank:defined")));
            Assert.AreEqual(!hasRank, matches(GridKeywordSearchQuery.Parse("rank:undefined")));
            Assert.AreEqual(clear == ClearType.NO_PLAY, matches(GridKeywordSearchQuery.Parse("clear:np")));
        }
    }

    /// <summary>未登録成績のランク・スコア・率・コンボ・BPは欠損別名に一致し、クリアの既定状態は定義済みとなることを確認し、成績項目の欠損区分を一律にする誤りを検出します。</summary>
    [TestMethod]
    public void MatchesChartList_ScoreFieldsSupportUndefinedTerms()
    {
        ChartFile file = CreateFile();

        Assert.IsTrue(GridKeywordSearchQuery.Parse("rank:undefined score:undefined rate:undefined combo:undefined bp:undefined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("rank:undef score:null rate:undef combo:null bp:undef").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:defined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("rank:defined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("score:defined").MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
    }

    /// <summary>共通スコアのBP欠損と実績0・正数を3検索入口で同じように判定し、欠損の0扱いや特定の行投影だけ古い値を読む誤りを検出します。</summary>
    [TestMethod]
    [DataRow(null)]
    [DataRow(0)]
    [DataRow(7)]
    public void MatchesScore_MinBpProjectionPreservesMissingAndRecordedValues(int? minBp)
    {
        ChartFile file = ChartFileProjection.WithScore(CreateFile(), new ChartScoreSnapshot(ClearType.HARD, minBp: minBp));
        var libraryRow = LibraryChartRow.FromChartFile(file);
        ChartListSourceRow sourceRow = CreateSourceRow(file);
        var detailRow = new PlaylistDetailSourceRow(new BMSTableEntry(file), file);
        Func<GridKeywordSearchQuery, bool>[] targets =
        [
            query => query.MatchesLibraryChartRow(libraryRow),
            query => query.MatchesChartListSourceRow(sourceRow),
            query => query.MatchesPlaylistDetail(detailRow)
        ];
        foreach (Func<GridKeywordSearchQuery, bool> matches in targets)
        {
            Assert.AreEqual(!minBp.HasValue, matches(GridKeywordSearchQuery.Parse("bp:undefined")));
            Assert.AreEqual(minBp.HasValue, matches(GridKeywordSearchQuery.Parse("bp:defined")));
            Assert.AreEqual(minBp.HasValue, matches(GridKeywordSearchQuery.Parse("bp:>=0")));
            Assert.AreEqual(minBp == 0, matches(GridKeywordSearchQuery.Parse("bp:0")));
            Assert.AreEqual(minBp > 0, matches(GridKeywordSearchQuery.Parse("bp:>0")));
        }
    }

    /// <summary>bmsonの詳細提供元からレベル・ノート数を表示し通常語と詳細検索が通ることを確認し、SHA256参照の詳細を表示や検索へ渡さない誤りを検出します。</summary>
    [TestMethod]
    public void LibraryChartRow_FromBmsonChart_ExposesChartInfoForDisplayAndSearch()
    {
        BeMusicSeeker.Models.ChartDetails chartInfo = CreateChartInfo();
        ChartFile song = ChartTestValues.Empty(ChartFileKind.Bmson) with
        {
            Path = @"C:\Songs\Alpha\chart.bmson",
            Title = "Alpha Bmson",
            RawTitle = "Alpha Bmson",
            Artist = "ArtistX",
            RawArtist = "ArtistX",
            Genre = "GenreX",
            Folder = "Alpha",
            ModeHint = "beat-7k",
            Mode = 7,
            Md5 = chartInfo.md5,
            Sha256 = chartInfo.sha256
        };

        var row = LibraryChartRow.FromChartFile((song));
        row.SetChartInfoProjectionProvider(CreateChartInfoProvider(chartInfo));

        Assert.AreSame(chartInfo, row.ChartInfo);
        Assert.AreEqual("12", row.ChartLevelText);
        Assert.AreEqual(2500, row.ChartNotes);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("alpha artistx genrex sha256:" + chartInfo.sha256.Substring(0, 8)).MatchesLibraryChartRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("level:12 feature:random notes:>=2000").MatchesLibraryChartRow(row));
    }

    /// <summary>LR2のAssist履歴・forceEasy・Easy併用と内部Easyを区別してAEとEC検索へ反映することを確認し、画面のASSIST分類と検索用クリアの不一致を検出します。</summary>
    [TestMethod]
    public void MatchesLibraryChartRow_Lr2AssistClearUsesOptionHistory()
    {
        ChartFile assistFile = CreateFile();
        assistFile = ChartFileProjection.WithScore(assistFile, ChartTestValues.Score(ClearType.EASY, RankType.F, 100, 50, 200, 120, 20, ClearTypeStorageConverter.OptionHistoryAssist, true));
        var assistRow = LibraryChartRow.FromChartFile(assistFile);

        Assert.AreEqual(ClearType.INVALID, assistRow.clear);
        Assert.AreEqual("ASSIST", assistRow.ClearDisplayText);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:AE").MatchesLibraryChartRow(assistRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("clear:EC").MatchesLibraryChartRow(assistRow));

        ChartFile forceEasyFile = CreateFile();
        forceEasyFile = ChartFileProjection.WithScore(forceEasyFile, ChartTestValues.Score(ClearType.EASY, RankType.F, 100, 50, 200, 120, 20, 0, true));
        var forceEasyRow = LibraryChartRow.FromChartFile(forceEasyFile);

        Assert.AreEqual(ClearType.INVALID, forceEasyRow.clear);
        Assert.AreEqual("ASSIST", forceEasyRow.ClearDisplayText);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:AE").MatchesLibraryChartRow(forceEasyRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("clear:EC").MatchesLibraryChartRow(forceEasyRow));

        ChartFile easyFile = CreateFile();
        easyFile = ChartFileProjection.WithScore(easyFile, ChartTestValues.Score(ClearType.EASY, RankType.F, 100, 50, 200, 120, 20, ClearTypeStorageConverter.OptionHistoryAssist | ClearTypeStorageConverter.OptionHistoryEasy, true));
        var easyRow = LibraryChartRow.FromChartFile(easyFile);

        Assert.AreEqual(ClearType.EASY, easyRow.clear);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:EC").MatchesLibraryChartRow(easyRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("clear:AE").MatchesLibraryChartRow(easyRow));

        ChartFile internalEasyFile = CreateFile();
        internalEasyFile = ChartFileProjection.WithScore(internalEasyFile, ChartTestValues.Score(ClearType.EASY, RankType.F, 100, 50, 200, 120, 20, 0, false));
        var internalEasyRow = LibraryChartRow.FromChartFile(internalEasyFile);

        Assert.AreEqual(ClearType.EASY, internalEasyRow.clear);
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:EC").MatchesLibraryChartRow(internalEasyRow));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("clear:AE").MatchesLibraryChartRow(internalEasyRow));
    }

    /// <summary>プレイリスト詳細の所持譜面成績でHARD表記とEXスコア・BP範囲が一致することを確認し、詳細行の成績投影を検索に使わない誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlaylistDetail_ScoreFieldsUseSourceSnapshot()
    {
        ChartFile file = CreateFile();
        file = ChartFileProjection.WithScore(file, ChartTestValues.Score(ClearType.HARD, RankType.AA, 850, 100, 1000, 900, 8, 0, false));
        var row = new PlaylistDetailSourceRow(new BMSTableEntry(file), (file));

        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:\"HARD CLEAR\" score:>=1800 bp:0..10").MatchesPlaylistDetail(row));
    }

    /// <summary>確定LR2履歴に対して日時・年月・種類・前後クリア・識別子・出典を検索し、異なる日付や未確定条件を除くことを確認し、履歴専用項目の混同を検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryRow_SearchesPlayHistoryFields()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(finalized: true);

        Assert.IsTrue(GridKeywordSearchQuery.Parse("alpha artistx").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("title:alpha artist:artistx folder:SL playlist:\"Satellite sl\"").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("date:2026-06-19 year:2026 month:06 month:2026-06 type:score kind:score clear:HC finalized:true").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("oldclear:NC newclear:HC").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("oldclear:HC").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("newclear:EASY").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("md5:abcdef sha256:123456 source:LR2").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("date:2026-06-18").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("month:2026").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("finalized:false").MatchesPlayHistoryRow(row));
    }

    /// <summary>実際のローカル再生日時で両端を含む秒単位閉区間と外側の不一致を確認し、UTCのまま比較したり境界秒を落とす誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryRow_DateSupportsClosedLocalTimestampRanges()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(
            finalized: true,
            playedAt: new DateTimeOffset(2026, 6, 19, 12, 34, 56, TimeSpan.Zero));
        DateTime localPlayedAt = row.PlayedAt;
        string start = localPlayedAt.AddSeconds(-1).ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        string end = localPlayedAt.AddSeconds(1).ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        string expression = $"date:\"{start}..{end}\"";

        Assert.IsTrue(GridKeywordSearchQuery.Parse(expression).MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse($"date:\"{start}..{localPlayedAt:yyyy/MM/dd HH:mm:ss}\"").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse($"date:\"{localPlayedAt:yyyy/MM/dd HH:mm:ss}..{end}\"").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse($"date:\"{localPlayedAt.AddSeconds(1):yyyy/MM/dd HH:mm:ss}..{end}\"").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse($"date:\"{start}..{localPlayedAt.AddSeconds(-1):yyyy/MM/dd HH:mm:ss}\"").MatchesPlayHistoryRow(row));
    }

    /// <summary>ハイフン・スラッシュ・連結の日付と秒単位時刻、および最大日を受理することを確認し、日付互換形式の拒否や最終日の上限溢れを検出します。</summary>
    [TestMethod]
    [DoNotParallelize]
    [DataRow("en-US")]
    [DataRow("de-DE")]
    [DataRow("fr-FR")]
    [DataRow("th-TH")]
    public void MatchesPlayHistoryRow_DateSupportsExactDayAndLocalTimestampForms(string cultureName)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            PlayHistoryRow row = CreatePlayHistoryRow(
                finalized: true,
                playedAt: new DateTimeOffset(new DateTime(2026, 6, 19, 12, 34, 56, DateTimeKind.Local)));

            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:2026-06-19").MatchesPlayHistoryRow(row));
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:2026/6/19").MatchesPlayHistoryRow(row));
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:2026/06/19").MatchesPlayHistoryRow(row));
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:20260619").MatchesPlayHistoryRow(row));
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:\"2026/06/19 12:34:56\"").MatchesPlayHistoryRow(row));

            var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
            settings.PlayHistoryPlayedAt.Visibility = System.Windows.Visibility.Visible;
            CustomTableColumn dateColumn = CustomTableColumnFactory.CreateMainColumns(settings).Single(column => column.Id == "PlayedAt");
            string copiedDate = dateColumn.GetText(row);
            Assert.AreEqual("2026-06-19 12:34:56", copiedDate);
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:\"" + copiedDate + "\"").MatchesPlayHistoryRow(row));
            Assert.IsTrue(GridKeywordSearchQuery.Parse("date:\"" + copiedDate + ".." + copiedDate + "\"").MatchesPlayHistoryRow(row));

            Assert.IsTrue(DateSearchTerm.TryParse("9999-12-31", out DateSearchTerm maximumDay));
            Assert.IsTrue(maximumDay.Matches(WallClockSecond.FromDateTime(DateTime.MaxValue)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    /// <summary>両取得元のDATE正規表現を実列表示の秒まで評価し、同日内の時刻・秒差と否定を区別します。旧ハイフン・スラッシュ日付候補も維持します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MatchesPlayHistoryRow_DateRegexIncludesDisplayedTimestamp(bool beatoraja)
    {
        DateTime[] dates =
        [
            new(2026, 8, 27, 12, 34, 56, DateTimeKind.Local),
            new(2026, 8, 27, 13, 34, 56, DateTimeKind.Local),
            new(2026, 8, 27, 12, 34, 57, DateTimeKind.Local),
            new(2026, 8, 28, 12, 34, 56, DateTimeKind.Local)
        ];
        PlayHistoryRow[] rows = dates.Select(date => CreateRegexHistoryRow(beatoraja, date)).ToArray();
        var settings = new CustomTableColumnSettings(CustomTableColumnSettings.ViewKind.PLAY_HISTORY);
        settings.PlayHistoryPlayedAt.Visibility = System.Windows.Visibility.Visible;
        CustomTableColumn dateColumn = CustomTableColumnFactory.CreateMainColumns(settings).Single(column => column.Id == "PlayedAt");
        Assert.AreEqual("2026-08-27 12:34:56", dateColumn.GetText(rows[0]));
        (string Expression, bool[] Expected)[] cases =
        [
            ("date:re:\"^2026-08-27 12:\"", [true, false, true, false]),
            ("date:re:\"^2026-08-27 12:34:56$\"", [true, false, false, false]),
            ("date:re:^2026-08-27$", [true, true, true, false]),
            ("date:re:^2026/08/27$", [true, true, true, false]),
            ("date:re:^2026-08-(28|27.13:)", [false, true, false, true])
        ];
        foreach ((string expression, bool[] expected) in cases)
        {
            var query = GridKeywordSearchQuery.Parse(expression);
            var negated = GridKeywordSearchQuery.Parse("-" + expression);
            for (int index = 0; index < rows.Length; index++)
            {
                Assert.AreEqual(expected[index], query.MatchesPlayHistoryRow(rows[index]), expression + ":" + index);
                Assert.AreEqual(!expected[index], negated.MatchesPlayHistoryRow(rows[index]), "-" + expression + ":" + index);
            }
        }
    }

    /// <summary>項目を指定しない日時文字列は履歴の日付検索へ昇格しないことを確認し、通常語に暗黙のdate条件を追加する誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryRow_UnqualifiedTimestampIsNotPromotedToDateCondition()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(
            finalized: true,
            playedAt: new DateTimeOffset(2026, 6, 19, 12, 34, 56, TimeSpan.Zero));

        Assert.IsFalse(GridKeywordSearchQuery.Parse(
            row.PlayedAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture)).MatchesPlayHistoryRow(row));
    }

    /// <summary>開区間・逆順・小数秒・時差・空白・区切り過多等の不正dateを診断して不一致とし、否定も全件一致にせず有効ORだけ通すことを確認し、日付エラーの隠蔽を検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryRow_InvalidDateAndNegatedInvalidDateMatchNone()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(
            finalized: true,
            playedAt: new DateTimeOffset(2026, 6, 19, 12, 34, 56, TimeSpan.Zero));

        foreach (string expression in new[]
        {
            "date:\"2026/06/19 12:34:56..\"",
            "date:\"2026/06/19 12:34:56..2026/06/19 12:34:55\"",
            "date:\"2026/06/19 12:34:56.000\"",
            "date:\"2026/06/19 12:34:56+09:00\"",
            "date:\"2026/06/19 12:34:56 ..2026/06/19 12:34:57\"",
            "date:\"2026/06/19 12:34:56.. 2026/06/19 12:34:57\"",
            "date:\"2026/06/19 12:34:56..2026/06/19 12:34:57..2026/06/19 12:34:58\"",
            "date:\"2026/06/19 12:34:56..2026/06/19 12:34:57",
            "date:>=2026/06/19",
            "date:"
        })
        {
            var query = GridKeywordSearchQuery.Parse(expression);
            Assert.IsFalse(query.MatchesPlayHistoryRow(row), expression);
            Assert.IsTrue(
                query.GetDiagnostics(GridKeywordSearchContext.PlayHistory)
                    .Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.InvalidDate),
                expression);
        }

        var negatedInvalid = GridKeywordSearchQuery.Parse("-date:not-a-date");
        Assert.IsFalse(negatedInvalid.MatchesPlayHistoryRow(row));
        Assert.IsTrue(negatedInvalid.GetDiagnostics(GridKeywordSearchContext.PlayHistory)
            .Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.InvalidDate));

        var mixedOr = GridKeywordSearchQuery.Parse(
            $"date:not-a-date|{row.PlayedAt:yyyy/MM/dd}");
        Assert.IsTrue(mixedOr.MatchesPlayHistoryRow(row));
        Assert.IsTrue(mixedOr.GetDiagnostics(GridKeywordSearchContext.PlayHistory)
            .Any(diagnostic => diagnostic.Kind == GridKeywordSearchDiagnosticKind.InvalidDate));
    }

    /// <summary>同じ秒の二履歴を選ぶと同一の開始秒と終了秒を持つ検索句となることを確認し、同時刻選択を単一日や空の範囲へ広げる誤りを検出します。</summary>
    [TestMethod]
    public void PlayHistoryDateSearchTerm_SameSecondSelectionRemainsClosedRange()
    {
        DateTimeOffset playedAt = new(2026, 6, 19, 12, 34, 56, TimeSpan.Zero);
        PlayHistoryRow first = CreatePlayHistoryRow(finalized: true, playedAt: playedAt);
        PlayHistoryRow second = CreatePlayHistoryRow(finalized: true, playedAt: playedAt);

        Assert.IsTrue(DateSearchTerm.TryCreate([first, second], out DateSearchTerm term));

        string timestamp = first.PlayedAt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.AreEqual($"date:\"{timestamp}..{timestamp}\"", term.Clause);
    }

    /// <summary>夏時間終了時の異なる二UTC時刻を指定地域の同じ壁時計秒として照合し、UTC表記では一致しないことを確認し、曖昧時刻の検索を絶対時刻へ置き換える誤りを検出します。</summary>
    [TestMethod]
    public void PlayHistoryDateSearchTerm_UsesExplicitZoneWallClockForAmbiguousSeconds()
    {
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        DateTimeOffset firstInstant = new(2026, 11, 1, 5, 30, 0, TimeSpan.Zero);
        DateTimeOffset secondInstant = new(2026, 11, 1, 6, 30, 0, TimeSpan.Zero);

        var firstEastern = WallClockSecond.FromUnixSeconds(
            firstInstant.ToUnixTimeSeconds(),
            eastern);
        var secondEastern = WallClockSecond.FromUnixSeconds(
            secondInstant.ToUnixTimeSeconds(),
            eastern);

        Assert.AreNotEqual(firstInstant.UtcDateTime, secondInstant.UtcDateTime);
        Assert.AreEqual("2026/11/01 01:30:00", firstEastern.ToCanonicalTimestamp());
        Assert.AreEqual(firstEastern, secondEastern);
        Assert.AreEqual(2026, firstEastern.Year);
        Assert.AreEqual(11, firstEastern.Month);
        Assert.AreEqual(1, firstEastern.Day);
        Assert.AreEqual(1, firstEastern.Hour);
        Assert.AreEqual(30, firstEastern.Minute);
        Assert.AreEqual(0, firstEastern.Second);

        Assert.IsTrue(DateSearchTerm.TryParse(
            "2026/11/01 01:30:00",
            out DateSearchTerm singleTimestamp));
        Assert.IsTrue(DateSearchTerm.TryParse(
            "2026/11/01 01:29:59..2026/11/01 01:30:01",
            out DateSearchTerm containingRange));
        Assert.IsTrue(singleTimestamp.Matches(firstEastern));
        Assert.IsTrue(singleTimestamp.Matches(secondEastern));
        Assert.IsTrue(containingRange.Matches(firstEastern));
        Assert.IsTrue(containingRange.Matches(secondEastern));

        var firstUtc = WallClockSecond.FromUnixSeconds(
            firstInstant.ToUnixTimeSeconds(),
            TimeZoneInfo.Utc);
        var secondUtc = WallClockSecond.FromUnixSeconds(
            secondInstant.ToUnixTimeSeconds(),
            TimeZoneInfo.Utc);

        Assert.AreNotEqual(firstEastern, firstUtc);
        Assert.AreNotEqual(secondEastern, secondUtc);
        Assert.IsFalse(singleTimestamp.Matches(firstUtc));
        Assert.IsFalse(singleTimestamp.Matches(secondUtc));
        Assert.IsFalse(containingRange.Matches(firstUtc));
        Assert.IsFalse(containingRange.Matches(secondUtc));
    }

    /// <summary>未確定履歴が0・pendingと定義済みclearへ一致して確定後のHCへは一致しないことを確認し、未確定履歴へ完成成績を混ぜる誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryRow_SupportsDiagnosticsFields()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(finalized: false);

        Assert.IsTrue(GridKeywordSearchQuery.Parse("finalized:0").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("finalized:pending").MatchesPlayHistoryRow(row));
        Assert.IsTrue(GridKeywordSearchQuery.Parse("clear:defined").MatchesPlayHistoryRow(row));
        Assert.IsFalse(GridKeywordSearchQuery.Parse("clear:HC").MatchesPlayHistoryRow(row));
    }

    /// <summary>通常検索をAND、選択した集計カード同士をORとして適用することを確認し、カードの一致だけで通常検索を通したり全カードをANDにする誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlayHistoryKeywordAndSummaryFilters_CombinesKeywordAndCards()
    {
        PlayHistoryRow row = CreatePlayHistoryRow(finalized: true);

        Assert.IsTrue(PlayHistoryWorkflowOwner.MatchesKeywordAndSummaryFilters(row, "artist:artistx", "type:bp", "type:score"));
        Assert.IsFalse(PlayHistoryWorkflowOwner.MatchesKeywordAndSummaryFilters(row, "artist:missing", "type:score"));
        Assert.IsFalse(PlayHistoryWorkflowOwner.MatchesKeywordAndSummaryFilters(row, "artist:artistx", "type:bp", "type:clear newclear:EC"));
    }

    /// <summary>output項目が出力先の表示名に一致する行だけを通すことを確認し、別の出力先や内部名で一覧検索を判定する誤りを検出します。</summary>
    [TestMethod]
    public void MatchesPlaylistSummary_OutputFieldUsesOutputBaseDisplayName()
    {
        PlaylistSummaryRow positive = new() { OutputBaseDisplayName = "Output Alpha" };
        PlaylistSummaryRow negative = new() { OutputBaseDisplayName = "Output Beta" };
        var query = GridKeywordSearchQuery.Parse("output:\"Output Alpha\"");

        Assert.IsTrue(query.MatchesPlaylistSummary(positive));
        Assert.IsFalse(query.MatchesPlaylistSummary(negative));
    }

    /// <summary>予約構文・空白・引用符・バックスラッシュ・縦棒を持つ表名候補を実検索へ渡し、通常名としての一致、否定・前後句・OR選択肢・caretを保ちます。</summary>
    /// <remarks>候補生成からparserのsource行評価までを接続し、re:を落とした名前への誤一致や後続条件の欠落を検出します。</remarks>
    [TestMethod]
    [DataRow("playlist:r", " title:x", "re:mix", "playlist:\"re:mix\" title:x", false)]
    [DataRow("ref:R", "", "RE:mix", "ref:\"RE:mix\" ", false)]
    [DataRow("table:r", " title:x", "re:[", "table:\"re:[\" title:x", false)]
    [DataRow("table:\"Re:", "\" title:x", "Re:mix", "table:\"Re:mix\" title:x", false)]
    [DataRow("playlist:\"re:", "", "re:\"Mix\\A|B", "playlist:\"re:\\\"Mix\\\\A|B\" ", false)]
    [DataRow("artist:artistx -playlist:r", "   title:x", "re:mix", "artist:artistx -playlist:\"re:mix\" title:x", true)]
    [DataRow("playlist:", "\"re:old\"|Beta title:x", "re:mix", "playlist:\"re:mix\"|Beta title:x", false)]
    [DataRow("playlist:Beta|\"Al", "pha\" title:x", "Alpha One", "playlist:Beta|\"Alpha One\" title:x", false)]
    [DataRow("playlist:\"Al", "pha\"|Beta title:x", "Alpha\"Mix", "playlist:\"Alpha\\\"Mix\"|Beta title:x", false)]
    [DataRow("playlist:\"Al", "pha\"|Beta title:x", "Alpha\\Mix", "playlist:\"Alpha\\\\Mix\"|Beta title:x", false)]
    [DataRow("playlist:\"Al", "pha\"|Beta title:x", "Alpha|Mix", "playlist:\"Alpha|Mix\"|Beta title:x", false)]
    public void KeywordSearchAssistance_ReservedPrefixCandidatesRemainLiteralThroughParser(
        string beforeCaret, string suffix, string candidateName, string expectedText, bool negated)
    {
        SearchAssistanceSettingsStore store = new();
        KeywordSearchSavedQueryOwner savedQueries = new(KeywordSearchSavedQueryScope.Normal, store, store);
        KeywordSearchAssistanceOwner assistance = new(savedQueries, GridKeywordSearchContext.ChartList,
            new KeywordSearchCatalogSnapshot(54L, [candidateName]));
        string input = beforeCaret + suffix;
        KeywordSearchPresentationState state = assistance.Focus(input, beforeCaret.Length);
        KeywordSearchPresentationItem candidate = state.VisibleItems.Single(item => item.DisplayText == candidateName);

        KeywordSearchApplyResult result = assistance.TryApply(candidate, input, beforeCaret.Length,
            GridKeywordSearchContext.ChartList, 54L);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(expectedText, result.Text);
        int followingClause = expectedText.IndexOf(" title:x", StringComparison.Ordinal);
        int followingAlternative = expectedText.IndexOf("|Beta", StringComparison.Ordinal);
        Assert.AreEqual(followingAlternative >= 0 ? followingAlternative : followingClause < 0 ? expectedText.Length : followingClause + 1, result.CaretIndex);
        var query = GridKeywordSearchQuery.Parse(result.Text);
        Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);

        ChartFile matchingFile = CreateFile() with { Title = "x", RawTitle = "x" };
        PlaylistReferenceIndex literalIndex = CreatePlaylistReferenceIndex(matchingFile, CreateTable(candidateName, "L"));
        PlaylistReferenceIndex bareIndex = CreatePlaylistReferenceIndex(matchingFile, CreateTable(candidateName[3..], "B"));
        Assert.AreEqual(!negated, query.MatchesChartListSourceRow(CreateSourceRow(matchingFile, row => literalIndex.Find(row.Chart))));
        Assert.AreEqual(negated, query.MatchesChartListSourceRow(CreateSourceRow(matchingFile, row => bareIndex.Find(row.Chart))));
        if (expectedText.Contains("|Beta", StringComparison.Ordinal) || expectedText.Contains("Beta|", StringComparison.Ordinal))
        {
            PlaylistReferenceIndex retainedIndex = CreatePlaylistReferenceIndex(matchingFile, CreateTable("Beta", "R"));
            Assert.IsTrue(query.MatchesChartListSourceRow(CreateSourceRow(matchingFile, row => retainedIndex.Find(row.Chart))),
                "置換対象外のOR選択肢も同じ結果集合へ残る。");
        }
        if (followingClause >= 0)
        {
            ChartFile wrongTitle = matchingFile with { Title = "other", RawTitle = "other" };
            PlaylistReferenceIndex matchingIndex = negated ? bareIndex : literalIndex;
            Assert.IsFalse(query.MatchesChartListSourceRow(CreateSourceRow(wrongTitle, row => matchingIndex.Find(row.Chart))),
                "後続title条件は表名が一致していても評価する。");
        }
    }

    /// <summary>ORの途中補完から実検索・履歴とお気に入り・空入力への再適用・再編集まで原文と結果集合を確認し、保存往復で補完した条件が変質する誤りを検出します。</summary>
    [TestMethod]
    public void KeywordSearchAssistance_CompletionSurvivesSavedQueryRoundTripAndReediting()
    {
        SearchAssistanceSettingsStore store = new();
        KeywordSearchSavedQueryOwner savedQueries = new(KeywordSearchSavedQueryScope.Normal, store, store);
        KeywordSearchAssistanceOwner assistance = new(savedQueries, GridKeywordSearchContext.ChartList,
            new KeywordSearchCatalogSnapshot(55L, ["Alpha One", "Alpine", "Beta"]));
        const string input = "playlist:aXYZ|Beta title:x";
        int caret = "playlist:a".Length;
        KeywordSearchPresentationItem candidate = assistance.Focus(input, caret).VisibleItems.Single(item => item.DisplayText == "Alpha One");
        KeywordSearchApplyResult completed = assistance.TryApply(candidate, input, caret, GridKeywordSearchContext.ChartList, 55L);
        const string expected = "playlist:\"Alpha One\"|Beta title:x";
        Assert.IsTrue(completed.Succeeded);
        Assert.AreEqual(expected, completed.Text);
        AssertResults(completed.Text, ["Alpha One", "Beta"]);
        Assert.IsTrue(savedQueries.TryCommitHistory(completed.Text).Succeeded);
        Assert.IsTrue(assistance.TryAddFavorite(completed.Text).Succeeded);
        CollectionAssert.AreEqual(new[] { expected }, KeywordSearchHistoryStore.Deserialize(store.KeywordSearchHistory).ToArray());
        CollectionAssert.AreEqual(new[] { expected }, KeywordSearchFavoritesStore.Deserialize(store.KeywordSearchFavorites).ToArray());

        KeywordSearchPresentationItem favorite = assistance.Refresh(string.Empty, 0).VisibleItems.Single(item => item.Kind == KeywordSearchPresentationItemKind.Favorite);
        KeywordSearchApplyResult restored = assistance.TryApply(favorite, string.Empty, 0, GridKeywordSearchContext.ChartList, 55L);
        Assert.IsTrue(restored.Succeeded);
        Assert.AreEqual(expected, restored.Text);
        AssertResults(restored.Text, ["Alpha One", "Beta"]);
        int editCaret = "playlist:\"Al".Length;
        KeywordSearchPresentationItem alternative = assistance.Refresh(restored.Text, editCaret).VisibleItems.Single(item => item.DisplayText == "Alpine");
        KeywordSearchApplyResult edited = assistance.TryApply(alternative, restored.Text, editCaret, GridKeywordSearchContext.ChartList, 55L);
        Assert.IsTrue(edited.Succeeded);
        Assert.AreEqual("playlist:\"Alpine\"|Beta title:x", edited.Text);
        Assert.AreEqual("playlist:\"Alpine\"".Length, edited.CaretIndex);
        AssertResults(edited.Text, ["Alpine", "Beta"]);
        CollectionAssert.AreEqual(new[] { expected }, savedQueries.Favorites.ToArray());
        CollectionAssert.AreEqual(new[] { expected }, savedQueries.History.ToArray());

        static void AssertResults(string text, string[] expectedNames)
        {
            var query = GridKeywordSearchQuery.Parse(text);
            List<string> matched = [];
            foreach (string name in new[] { "Alpha One", "Alpine", "Beta", "aXYZ" })
            {
                ChartFile file = CreateFile() with { Title = "x", RawTitle = "x" };
                PlaylistReferenceIndex index = CreatePlaylistReferenceIndex(file, CreateTable(name, "L"));
                if (query.MatchesChartListSourceRow(CreateSourceRow(file, row => index.Find(row.Chart))))
                {
                    matched.Add(name);
                }
                ChartFile wrongTitle = file with { Title = "other", RawTitle = "other" };
                Assert.IsFalse(query.MatchesChartListSourceRow(CreateSourceRow(wrongTitle, row => index.Find(row.Chart))));
            }
            CollectionAssert.AreEqual(expectedNames, matched.ToArray());
        }
    }

    /// <summary>引用外のTab後は項目候補、引用内のTab後は表名値候補を出すことを確認し、候補解析で引用状態を無視して区切る誤りを検出します。</summary>
    [TestMethod]
    public void KeywordSearchAssistance_TabSeparatorUsesFieldsAndQuotedTabStaysValueContext()
    {
        SearchAssistanceSettingsStore store = new();
        KeywordSearchSavedQueryOwner savedQueries = new(
            KeywordSearchSavedQueryScope.Normal,
            store,
            store);
        KeywordSearchAssistanceOwner assistance = new(
            savedQueries,
            GridKeywordSearchContext.ChartList,
            new KeywordSearchCatalogSnapshot(52L, ["Alpha\tOne"]));

        const string unquotedSeparator = "clear:NP\t";
        KeywordSearchPresentationState fields = assistance.Focus(
            unquotedSeparator,
            unquotedSeparator.Length);

        Assert.AreEqual(KeywordSearchPresentationSectionKind.Fields, fields.Sections.Single().Kind);
        Assert.IsTrue(fields.VisibleItems.Any(item => item.DisplayText == "title:"));

        const string quotedTab = "playlist:\"Alpha\t";
        KeywordSearchPresentationState values = assistance.Focus(quotedTab, quotedTab.Length);

        Assert.AreEqual(KeywordSearchPresentationSectionKind.Values, values.Sections.Single().Kind);
        Assert.IsTrue(values.VisibleItems.Any(item => item.DisplayText == "Alpha\tOne"));
        Assert.IsFalse(values.Sections.Any(section => section.Kind == KeywordSearchPresentationSectionKind.Fields));
    }

    /// <summary>開始引用符の直前にバックスラッシュがある未完引用句内のTabでは項目・値候補を開かないことを確認し、検索と支援で引用句の境界を変える誤りを検出します。</summary>
    [TestMethod]
    public void KeywordSearchAssistance_BackslashBeforeOpeningQuoteKeepsTabInUnmatchedQuotedToken()
    {
        SearchAssistanceSettingsStore store = new();
        KeywordSearchSavedQueryOwner savedQueries = new(
            KeywordSearchSavedQueryScope.Normal,
            store,
            store);
        KeywordSearchAssistanceOwner assistance = new(
            savedQueries,
            GridKeywordSearchContext.ChartList,
            new KeywordSearchCatalogSnapshot(53L, ["Alpha\tOne"]));

        const string unmatchedQuotedTab = "playlist:\\\"\t";
        KeywordSearchPresentationState state = assistance.Focus(
            unmatchedQuotedTab,
            unmatchedQuotedTab.Length);

        Assert.IsFalse(state.IsOpen);
        Assert.IsFalse(state.Sections.Any(section =>
            section.Kind == KeywordSearchPresentationSectionKind.Fields
            || section.Kind == KeywordSearchPresentationSectionKind.Values));
    }

    /// <summary>各表示先と項目別名に対応する挿入可能な分類値・欠損語・動的表名だけを返すことを確認し、非対応項目や解析専用の別名を候補へ混入させる誤りを検出します。</summary>
    [TestMethod]
    public void KsaCatalog_ExactAuthoritySetsCoverEveryFieldAliasAndContext()
    {
        KeywordSearchCatalogSnapshot snapshot = new(41L, ["Alpha", "Beta"]);
        string[] mainClear = ["nosong", "NP", "F", "AE", "LAE", "EC", "NC", "HC", "EXH", "FC", "PF", "MAX"];
        string[] playHistoryClear = ["nosong", "NP", "F", "AE", "LAE", "EC", "NC", "HC", "EXH", "FC", "PF", "MAX", "defined", "undefined"];
        string[] rank = ["F", "E", "D", "C", "B", "A", "AA", "AAA", "MAX", "NP", "defined", "undefined"];
        string[] difficulty = ["beginner", "normal", "hyper", "another", "insane", "defined", "undefined"];
        string[] judge = ["veryhard", "hard", "normal", "easy", "veryeasy", "defined", "undefined"];
        string[] defined = ["defined", "undefined"];
        string[] feature = ["ln", "mine", "random", "lnmode", "cn", "hcn", "stop", "scroll", "defined", "undefined"];
        string[] months = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12"];
        string[] playHistoryTypes = ["score", "bp", "clear", "combo", "play"];

        AssertSetEqual(mainClear, snapshot.GetValues(GridKeywordSearchContext.ChartList, "clear"));
        AssertSetEqual(mainClear, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "clear"));
        AssertSetEqual(playHistoryClear, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "clear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "clear"));
        AssertSetEqual(playHistoryClear, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "oldclear"));
        AssertSetEqual(playHistoryClear, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "newclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, "oldclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, "newclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "oldclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "newclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "oldclear"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "newclear"));

        foreach (string field in new[] { "rank", "djlevel", "dj" })
        {
            AssertSetEqual(rank, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(rank, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
            var query = GridKeywordSearchQuery.Parse(field + ":NP");
            Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.ChartList).Count);
            Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.PlaylistDetail).Count);
            Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, query.GetDiagnostics(GridKeywordSearchContext.PlayHistory).Single().Kind);
            Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, query.GetDiagnostics(GridKeywordSearchContext.PlaylistSummary).Single().Kind);
        }
        foreach (string field in new[] { "difficulty" })
        {
            AssertSetEqual(difficulty, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(difficulty, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }
        foreach (string field in new[] { "judge" })
        {
            AssertSetEqual(judge, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(judge, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }
        foreach (string field in new[] { "judge%", "judgepct" })
        {
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }
        foreach (string field in new[] { "feature" })
        {
            AssertSetEqual(feature, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(feature, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }

        string[] chartInfoAliases =
        [
            "level", "mainbpm", "maxbpm", "minbpm", "duration", "length", "notes",
            "long", "ln", "scratch", "total", "tn", "t/n", "density", "peak",
            "peakdensity", "end", "enddensity", "soflan"
        ];
        foreach (string field in chartInfoAliases)
        {
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }
        foreach (string field in new[] { "rate", "score", "combo", "bp", "wav", "bga", "movie" })
        {
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(defined, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }

        AssertSetEqual(new[] { "true", "false" }, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "finalized"));
        AssertSetEqual(months, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "month"));
        AssertSetEqual(playHistoryTypes, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "type"));
        AssertSetEqual(playHistoryTypes, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "kind"));
        AssertSetEqual(months, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "month"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, "month"));
        foreach (string field in new[] { "finalized", "type", "kind" })
        {
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
        }
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "finalized"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "month"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "type"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "kind"));

        // 本体候補の真偽値の検索項目 base は、プレイリスト詳細でだけ true / false を候補にする。
        AssertSetEqual(new[] { "true", "false" }, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "base"));
        foreach (GridKeywordSearchContext context in new[]
        {
            GridKeywordSearchContext.ChartList, GridKeywordSearchContext.PlaylistSummary, GridKeywordSearchContext.PlayHistory,
            GridKeywordSearchContext.DuplicateMergeCandidate, GridKeywordSearchContext.AudioDuplicateCandidate
        })
        {
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(context, "base"));
            Assert.IsFalse(snapshot.IsValueField(context, "base"), context.ToString());
        }
        Assert.IsTrue(snapshot.IsValueField(GridKeywordSearchContext.PlaylistDetail, "base"));

        foreach (string field in new[] { "playlist", "ref", "table" })
        {
            AssertSetEqual(new[] { "Alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.ChartList, field));
            AssertSetEqual(new[] { "Alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, field));
            AssertSetEqual(new[] { "Alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, field));
            AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, field));
        }

        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, "undef"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.ChartList, "null"));
        Assert.IsFalse(snapshot.GetValues(GridKeywordSearchContext.ChartList, "clear").Contains("defined"));
        Assert.IsFalse(snapshot.GetValues(GridKeywordSearchContext.ChartList, "clear").Contains("undefined"));
    }

    /// <summary>空白付き・大小文字重複・空の表名を受け取り、正規化済み候補と指定版を各対応画面へ渡すことを確認し、重複候補や異なる版の候補を使う誤りを検出します。</summary>
    [TestMethod]
    public void KsaCatalog_DynamicPlaylistSnapshotIsTrimmedDedupedSortedAndRevisionStamped()
    {
        KeywordSearchCatalogSnapshot snapshot = new(
            31L,
            new[] { " Beta ", "alpha", "ALPHA", string.Empty, "  " });

        Assert.AreEqual(31L, snapshot.Revision);
        CollectionAssert.AreEqual(new[] { "alpha", "Beta" }, snapshot.PlaylistNames.ToArray());
        AssertSetEqual(new[] { "alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.ChartList, "playlist"));
        AssertSetEqual(new[] { "alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.PlaylistDetail, "ref"));
        AssertSetEqual(new[] { "alpha", "Beta" }, snapshot.GetValues(GridKeywordSearchContext.PlayHistory, "table"));
        AssertSetEqual(Array.Empty<string>(), snapshot.GetValues(GridKeywordSearchContext.PlaylistSummary, "playlist"));
    }

    /// <summary>
    /// 判定の3値の行（A=Available、N=None、O=Owned）に対し、<c>base</c> の真偽値の語・否定・OR・正規表現・項目指定のない語が、仕様どおりの行だけへ一致することを確認します。
    /// 真偽の語の取り違え、Owned を値ありとして扱う誤り、否定の反転の誤り、正規表現の候補値（true / false / 空欄）の誤り、
    /// 項目指定のない語や受理しない語（finalized・pending）への一致を検出します。
    /// </summary>
    [TestMethod]
    public void BaseSearch_TrueFalseNegationRegexAndUnqualifiedTerms()
    {
        PlaylistDetailSourceRow available = BaseRow(PlaylistBaseCandidateState.Available);
        PlaylistDetailSourceRow none = BaseRow(PlaylistBaseCandidateState.None);
        PlaylistDetailSourceRow owned = BaseRow(PlaylistBaseCandidateState.Owned);
        Assert.AreEqual(PlaylistBaseCandidateState.Available, available.BaseCandidateState);
        Assert.AreEqual(PlaylistBaseCandidateState.None, none.BaseCandidateState);
        Assert.AreEqual(PlaylistBaseCandidateState.Owned, owned.BaseCandidateState);

        (string Query, string Expected)[] cases =
        [
            ("base:true", "A"), ("base:1", "A"), ("base:yes", "A"), ("base:y", "A"),
            ("base:false", "N"), ("base:0", "N"), ("base:no", "N"), ("base:n", "N"),
            ("-base:true", "NO"), ("-base:false", "AO"), ("base:true|false", "AN"),
            ("base:re:^true$", "A"), ("base:re:^false$", "N"), ("base:re:^$", "O"), ("base:re:.*", "ANO"), ("base:re:^1$", ""),
            ("true", ""), ("false", ""),
            // 大文字小文字を区別せず、履歴の確定状態の語（finalized・pending）は受理しない。
            ("base:TRUE", "A"), ("base:No", "N"), ("base:finalized", ""), ("base:pending", ""), ("base:unfinalized", ""), ("base:maybe", "")
        ];
        foreach ((string query, string expected) in cases)
        {
            string actual = string.Concat(
                GridKeywordSearchQuery.Parse(query).MatchesPlaylistDetail(available) ? "A" : "",
                GridKeywordSearchQuery.Parse(query).MatchesPlaylistDetail(none) ? "N" : "",
                GridKeywordSearchQuery.Parse(query).MatchesPlaylistDetail(owned) ? "O" : "");
            Assert.AreEqual(expected, actual, query);
            Assert.AreEqual(string.Empty, KeywordSearchPresentationText.BuildWarningText(query, GridKeywordSearchContext.PlaylistDetail), query + " は未知の項目の診断を出さない。");
        }
        CollectionAssert.Contains(GridKeywordSearchQuery.GetKnownFields(GridKeywordSearchContext.PlaylistDetail).ToArray(), "base");
    }

    /// <summary>
    /// <c>base</c> は通常の譜面一覧・プレイ履歴・プレイリスト一覧・統合候補一覧では未対応の項目で、真・否定・正規表現のどれもが不一致になり、
    /// 未知の項目 <c>base</c> の診断が一件だけ出ることを確認します。プレイリスト詳細の項目を他の画面へ流用する誤りと、診断の欠落・重複を検出します。
    /// </summary>
    [TestMethod]
    public void BaseField_UnsupportedContextsMismatchAndReportUnknownField()
    {
        ChartFile file = CreateFile();
        var libraryRow = LibraryChartRow.FromChartFile(file);
        ChartListSourceRow sourceRow = CreateSourceRow(file);
        PlayHistoryRow historyRow = CreatePlayHistoryRow(finalized: true);
        var summaryRow = new PlaylistSummaryRow();
        foreach (string query in new[] { "base:true", "-base:true", "base:re:^$" })
        {
            var parsed = GridKeywordSearchQuery.Parse(query);
            Assert.IsFalse(parsed.MatchesLibraryChartRow(libraryRow), query + " / 通常一覧");
            Assert.IsFalse(parsed.MatchesChartListSourceRow(sourceRow), query + " / 通常一覧の元行");
            Assert.IsFalse(parsed.MatchesPlayHistoryRow(historyRow), query + " / プレイ履歴");
            Assert.IsFalse(parsed.MatchesPlaylistSummary(summaryRow), query + " / プレイリスト一覧");
            Assert.IsFalse(parsed.MatchesDuplicateMergeCandidate("p", "f", "t", "a", "s"), query + " / 統合候補一覧");
            foreach (GridKeywordSearchContext context in new[]
            {
                GridKeywordSearchContext.ChartList, GridKeywordSearchContext.PlayHistory, GridKeywordSearchContext.PlaylistSummary,
                GridKeywordSearchContext.DuplicateMergeCandidate, GridKeywordSearchContext.AudioDuplicateCandidate
            })
            {
                GridKeywordSearchDiagnostic diagnostic = parsed.GetDiagnostics(context).Single();
                Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, diagnostic.Kind, query + " / " + context);
                Assert.AreEqual("base", diagnostic.Value, query + " / " + context);
            }
            Assert.AreEqual(0, parsed.GetDiagnostics(GridKeywordSearchContext.PlaylistDetail).Count, query + " / プレイリスト詳細");
        }
    }

    /// <summary>
    /// 本体候補の判定の3値を持つ元行を作ります。Available と None は未所持行で、索引に一致する題名・作者の組があるかだけが異なります。
    /// 他の項目に <c>true</c>・<c>false</c>・<c>base</c> を含めません。
    /// </summary>
    private static PlaylistDetailSourceRow BaseRow(PlaylistBaseCandidateState state)
    {
        if (state == PlaylistBaseCandidateState.Owned) { return new PlaylistDetailSourceRow(new BMSTableEntry(CreateFile()), CreateFile()); }
        var builder = new CatalogBaseCandidateIndex.Builder();
        builder.Add(new BaseCandidateKey("song", "abc", @"C:\BaseCandidates\F1"));
        var entry = new BMSTableEntry { md5 = new string('9', 32), title = "x", artist = "y" };
        return new PlaylistDetailSourceRow(entry, null).WithBaseCandidate(
            state == PlaylistBaseCandidateState.Available ? ("song", "abc") : ("nothing", "abc"), builder.ToIndex());
    }

    /// <summary>
    /// プレイリスト詳細の追加日時（所持・未所持行）とプレイリスト一覧の更新日時を、プレイログと同じ日付・秒・両端を含む範囲・年・月・否定・OR・正規表現で検索でき、
    /// 項目指定のない語は日時に一致しないことを確認します。秒未満の比較、境界の脱落、時刻帯の変換、対象日時の取り違え、正規表現候補の欠落、通常語への混入を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("date:2026-08-27", "AB")]
    [DataRow("date:2026/8/27", "AB")]
    [DataRow("date:20260827", "AB")]
    [DataRow("date:\"2026-08-27 12:34:56\"", "A")]
    [DataRow("date:\"2026/08/27 12:34:56..2026/08/27 13:34:56\"", "AB")]
    [DataRow("date:\"2026/08/27 00:00:00..2026/08/27 12:34:56\"", "A")]
    [DataRow("-date:2026-08-27", "CD")]
    [DataRow("date:2026-08-28|2025-08-27", "CD")]
    [DataRow("year:2026", "ABC")]
    [DataRow("-year:2026", "D")]
    [DataRow("month:8", "ABCD")]
    [DataRow("month:2026-08", "ABC")]
    [DataRow("month:2025/8", "D")]
    [DataRow("date:re:\"^2026-08-27 12:34:56$\"", "A")]
    [DataRow("date:re:^2026/08/27$", "AB")]
    [DataRow("date:re:^2026-08-27$", "AB")]
    [DataRow("year:re:^2026$", "ABC")]
    [DataRow("month:re:^2026-08$", "ABC")]
    [DataRow("month:re:^08$", "ABCD")]
    [DataRow("2026", "")]
    [DataRow("2026-08-27", "")]
    [DataRow("re:^2026-08-27", "")]
    public void DateSearch_PlaylistDetailAndSummaryFollowPlayHistorySemantics(string expression, string expected)
    {
        var query = GridKeywordSearchQuery.Parse(expression);
        Assert.AreEqual(expected, MatchingDateRows(value => query.MatchesPlaylistDetail(DateRow(value, owned: false))), "未所持行");
        Assert.AreEqual(expected, MatchingDateRows(value => query.MatchesPlaylistDetail(DateRow(value, owned: true))), "所持行");
        Assert.AreEqual(expected, MatchingDateRows(value => query.MatchesPlaylistSummary(new PlaylistSummaryRow { LastUpdate = value })), "プレイリスト一覧");
        Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.PlaylistDetail).Count);
        Assert.AreEqual(0, query.GetDiagnostics(GridKeywordSearchContext.PlaylistSummary).Count);
    }

    /// <summary>
    /// プレイリスト詳細・一覧の不正なdateは、否定でも不一致になって日付の警告だけを出し、有効なOR候補は通常どおり一致することを確認します。
    /// 警告がプレイログに限られたまま残る誤り、不正値の否定が全件一致になる誤りを検出します。不正な書式の網羅はプレイログのテストが分担します。
    /// </summary>
    [TestMethod]
    [DataRow("date:", "")]
    [DataRow("date:>=2026-08-27", "")]
    [DataRow("date:\"2026/08/28 00:00:00..2026/08/27 00:00:00\"", "")]
    [DataRow("-date:bad", "")]
    [DataRow("date:bad|2026-08-28", "C")]
    public void DateSearch_InvalidTermsMismatchAndWarnInPlaylistContexts(string expression, string expected)
    {
        var query = GridKeywordSearchQuery.Parse(expression);
        Assert.AreEqual(expected, MatchingDateRows(value => query.MatchesPlaylistDetail(DateRow(value, owned: false))));
        Assert.AreEqual(expected, MatchingDateRows(value => query.MatchesPlaylistSummary(new PlaylistSummaryRow { LastUpdate = value })));
        foreach (GridKeywordSearchContext context in new[] { GridKeywordSearchContext.PlaylistDetail, GridKeywordSearchContext.PlaylistSummary })
        {
            Assert.AreEqual(GridKeywordSearchDiagnosticKind.InvalidDate, query.GetDiagnostics(context).Single().Kind, context.ToString());
        }
    }

    /// <summary>
    /// 日時列のない通常一覧と統合・整理候補一覧では、日時の項目が否定・正規表現・不正値でも不一致で、未知の項目の診断が一件だけ出ることを確認します。
    /// 他の画面への対応の漏れ出し、否定の全件一致、日付の警告の重複を検出します。
    /// </summary>
    [TestMethod]
    [DataRow("date:2026-08-27", "date")]
    [DataRow("-date:2026-08-27", "date")]
    [DataRow("date:re:.*", "date")]
    [DataRow("date:bad", "date")]
    [DataRow("year:2026", "year")]
    [DataRow("-year:2026", "year")]
    [DataRow("month:8", "month")]
    [DataRow("-month:8", "month")]
    public void DateFields_UnsupportedContextsMismatchAndReportUnknownField(string expression, string field)
    {
        ChartFile file = CreateFile();
        var query = GridKeywordSearchQuery.Parse(expression);
        Assert.IsFalse(query.MatchesLibraryChartRow(LibraryChartRow.FromChartFile(file)));
        Assert.IsFalse(query.MatchesChartListSourceRow(CreateSourceRow(file)));
        Assert.IsFalse(query.MatchesDuplicateMergeCandidate("p", "f", "t", "a", "s"));
        foreach (GridKeywordSearchContext context in new[]
        {
            GridKeywordSearchContext.ChartList, GridKeywordSearchContext.DuplicateMergeCandidate, GridKeywordSearchContext.AudioDuplicateCandidate
        })
        {
            GridKeywordSearchDiagnostic diagnostic = query.GetDiagnostics(context).Single();
            Assert.AreEqual(GridKeywordSearchDiagnosticKind.UnknownField, diagnostic.Kind, context.ToString());
            Assert.AreEqual(field, diagnostic.Value, context.ToString());
        }
    }

    /// <summary>秒未満、同日の別時刻、翌日の零時、前年の四つの日時のうち、条件に一致した行の名前を返します。</summary>
    private static string MatchingDateRows(Func<DateTime, bool> matches)
    {
        (string Name, DateTime Value)[] rows =
        [
            ("A", new DateTime(2026, 8, 27, 12, 34, 56).AddTicks(9999999)),
            ("B", new DateTime(2026, 8, 27, 13, 34, 56, DateTimeKind.Utc)),
            ("C", new DateTime(2026, 8, 28)),
            ("D", new DateTime(2025, 8, 27, 12, 34, 56, DateTimeKind.Local))
        ];
        return string.Concat(rows.Where(row => matches(row.Value)).Select(row => row.Name));
    }

    /// <summary>追加日時以外に日付と一致する文字列を持たない元行を作ります。</summary>
    private static PlaylistDetailSourceRow DateRow(DateTime addDate, bool owned)
    {
        var entry = new BMSTableEntry { md5 = new string('9', 32), title = "x", artist = "y", adddate = addDate };
        ChartFile? chart = owned ? ChartTestValues.Empty() with { Path = @"C:\Songs\x.bms", Md5 = new string('9', 32), Title = "x", Artist = "y" } : null;
        var row = new PlaylistDetailSourceRow(entry, chart);
        Assert.AreEqual(owned, row.IsOwned);
        return row;
    }

    private sealed class SearchAssistanceSettingsStore : IKeywordSearchHistorySettingsStore, IKeywordSearchFavoritesSettingsStore
    {
        public string KeywordSearchHistory { get; set; } = string.Empty;

        public string PlaylistSummaryKeywordSearchHistory { get; set; } = string.Empty;

        public void DeleteHistory(KeywordSearchSavedQueryScope scope, string normalizedQuery, string sessionHistory)
        {
            if (scope == KeywordSearchSavedQueryScope.PlaylistSummary)
            {
                PlaylistSummaryKeywordSearchHistory = sessionHistory;
            }
            else
            {
                KeywordSearchHistory = sessionHistory;
            }
        }

        public string KeywordSearchFavorites { get; set; } = string.Empty;

        public string PlaylistSummaryKeywordSearchFavorites { get; set; } = string.Empty;
    }

    private static void AssertSetEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        HashSet<T> expectedSet = new(expected);
        HashSet<T> actualSet = new(actual);
        Assert.IsTrue(
            expectedSet.SetEquals(actualSet),
            $"Expected {{{string.Join(", ", expectedSet)}}}, actual {{{string.Join(", ", actualSet)}}}.");
    }

    private static ChartFile CreateFile()
    {
        ChartFile file = ChartTestValues.Empty();
        file = file with { Title = "Alpha Title", RawTitle = "Alpha Title", Artist = "ArtistX", RawArtist = "ArtistX", Genre = "GenreX", Tag = "TagX", Path = @"C:\Songs\Alpha\chart.bms", Md5 = "abcdefabcdefabcdefabcdefabcdefab", Sha256 = "1234567890123456789012345678901234567890123456789012345678901234" };
        return file;
    }

    private static BMSTable CreateTable(string name, string symbol)
    {
        return new BMSTable
        {
            name = name,
            symbol = symbol
        };
    }

    private static PlaylistReferenceIndex CreatePlaylistReferenceIndex(ChartFile file, params BMSTable[] tables)
    {
        PlaylistReferenceIndex index = PlaylistReferenceIndex.Empty;
        foreach (BMSTable table in tables ?? [])
        {
            table.entries = [new BMSTableEntry(file)];
            index.ReplaceTables([new PlaylistReferenceTableSnapshot(table, table.symbol, table.name, table.entries)]);
        }
        return index;
    }

    private static PlayHistoryRow CreateRegexHistoryRow(bool beatoraja, DateTime playedAt)
    {
        long timestamp = new DateTimeOffset(playedAt).ToUnixTimeSeconds();
        return beatoraja
            ? PlayHistoryRow.ProjectBeatorajaRows(new BeatorajaPlayHistoryReadResult(PlayHistorySourceProfile.Beatoraja("score.db"),
                [new BeatorajaPlayHistoryRecord { history_id = 1, sha256 = new string('a', 64), played_at = timestamp }], [], Lr2PlayHistorySchemaStatus.Installed), PlayHistoryProjectionIndex.Empty).Rows.Single()
            : PlayHistoryRow.ProjectLr2Rows(new Lr2PlayHistoryReadResult(PlayHistorySourceProfile.Lr2("score.db"),
                [new Lr2PlayHistoryRecord { history_id = 1, hash = new string('b', 32), played_at = timestamp }], [], Lr2PlayHistorySchemaStatus.Installed), PlayHistoryProjectionIndex.Empty).Rows.Single();
    }

    private static PlayHistoryRow CreatePlayHistoryRow(bool finalized, DateTimeOffset? playedAt = null)
    {
        ChartFile file = CreateFile();
        BMSTable table = CreateTable("Satellite sl", "SL");
        PlayHistoryProjectionIndex projectionIndex = PlayHistoryCatalogTestSupport.Create(
            [file],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [file.Md5] = file.Sha256 },
            (md5, sha256) => new PlaylistReferenceDisplay(
                [new PlaylistReferenceTableDisplaySnapshot(table.symbol, table.name)]),
            (sha256, md5) => null);
        PlayHistoryProjectionResult projected = PlayHistoryRow.ProjectLr2Rows(
            new Lr2PlayHistoryReadResult(
                PlayHistorySourceProfile.Lr2(@"C:\LR2\score.db"),
                [
                    new Lr2PlayHistoryRecord
                    {
                        history_id = 1,
                        hash = file.Md5,
                        played_at = (playedAt ?? new DateTimeOffset(2026, 6, 19, 12, 34, 56, TimeSpan.Zero)).ToUnixTimeSeconds(),
                        finalized = finalized ? 1 : 0,
                        score_write_type = "update",
                        old_clear = 3,
                        new_clear = finalized ? 4 : 3,
                        old_exscore = finalized ? 1000 : null,
                        new_exscore = finalized ? 1200 : null,
                        new_totalnotes = 1000,
                        new_playcount = 1,
                        playcount_delta = 1
                    }
                ],
                [],
                Lr2PlayHistorySchemaStatus.Installed),
            projectionIndex);
        return projected.Rows.Single();
    }

    private static BMSTableEntry CreateBmsonPlaylistEntry(string sha256)
    {
        var entry = new BMSTableEntry();
        entry.MarkAsBmsonPlaylistIdentity(sha256);
        return entry;
    }

    private static ChartListSourceRow CreateSourceRow(ChartFile file, Func<ChartListSourceRow, PlaylistReferenceDisplay>? playlistReferenceDisplayProvider = null, BeMusicSeeker.Models.ChartDetails? chartInfo = null)
    {
        return ChartListSourceRow.FromChartFile(
            (file),
            ChartListSourceProjectionMode.OwnerBacked,
            playlistReferenceDisplayProvider: playlistReferenceDisplayProvider,
            chartInfoProjectionProvider: CreateChartInfoProvider(chartInfo));
    }

    private static Func<ChartFile, BeMusicSeeker.Models.ChartDetails> CreateChartInfoProvider(params BeMusicSeeker.Models.ChartDetails?[] rows)
    {
        return chart => ResolveChartInfoByIdentity(chart, rows);
    }

    private static BeMusicSeeker.Models.ChartDetails ResolveChartInfoByIdentity(ChartFile chart, IEnumerable<BeMusicSeeker.Models.ChartDetails?> rows)
    {
        if (chart == null)
        {
            return null!;
        }
        return rows
            .Where(row => row != null)
            .FirstOrDefault(row => !string.IsNullOrWhiteSpace(chart.Sha256) && string.Equals(row!.sha256, chart.Sha256, StringComparison.OrdinalIgnoreCase))
            ?? rows
                .Where(row => row != null)
                .FirstOrDefault(row => !string.IsNullOrWhiteSpace(chart.Md5) && string.Equals(row!.md5, chart.Md5, StringComparison.OrdinalIgnoreCase))
            ?? null!;
    }

    private static BeMusicSeeker.Models.ChartDetails CreateChartInfo(int? level = 12, bool difficultyDefined = true, bool totalDefined = true, string? sha256 = null, string? md5 = null)
    {
        return new BeMusicSeeker.Models.ChartDetails
        {
            sha256 = sha256 ?? "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            md5 = md5 ?? "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            charthash = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            level = level,
            difficulty = 4,
            difficulty_defined = difficultyDefined,
            mainbpm = 180,
            maxbpm = 220.5,
            minbpm = 90,
            length = 123130,
            judge = 100,
            feature = ChartInfoDisplayFormatter.FeatureUndefinedLongNote
                | ChartInfoDisplayFormatter.FeatureRandom
                | ChartInfoDisplayFormatter.FeatureStopSequence,
            notes = 2500,
            ln = 30,
            s = 10,
            ls = 2,
            total = 6169.0,
            total_defined = totalDefined,
            density = 20.3,
            peakdensity = 42,
            enddensity = 12,
            speedchange_count = 3
        };
    }

}
