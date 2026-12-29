using System.Collections.Immutable;
using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class ChartResourceSnapshotTests
{
    /// <summary>整数62の表記差と大小IDの逆配置で、WAV/BMPの使用・未使用・未定義を同じ規則で区別します。</summary>
    [TestMethod]
    [DataRow("62")]
    [DataRow("+62")]
    [DataRow("062")]
    [DataRow("  +62  ")]
    public void ParseSnapshot_IntegerBase62KeepsResourceIdsDistinct(string numberBase)
    {
        foreach (string source in new[] { "WAV", "BMP" })
        {
            foreach (string used in new[] { "AA", "aa" })
            {
                string other = used == "AA" ? "aa" : "AA";
                string extension = source == "WAV" ? "wav" : "png";
                string channel = source == "WAV" ? "11" : "04";
                string body = $"#BASE {numberBase}\n#{source}AA upper.{extension}\n#{source}aa lower.{extension}\n#001{channel}:{used}ZZ\n";
                var details = new ChartResourceParseDetails();
                ChartFile chart = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.CreateSnapshot(@"C:\test\base.bms", Encoding.ASCII.GetBytes(body), DateTime.UnixEpoch), details: details);
                Assert.AreEqual(used, details.Definitions.Single(d => d.Reference.IsUsed).Id);
                Assert.AreEqual(other, details.Definitions.Single(d => !d.Reference.IsUsed).Id);
                Assert.AreEqual("ZZ", details.UndefinedReferences.Single().Id);
                Assert.AreEqual(1, chart.Resources.Count(r => r.IsUsed));
            }
        }
    }

    /// <summary>BMS/PMSの先頭UTF-8 BOMだけを除き、可視ノート・全分岐とBGMのみの従来判定を保持します。</summary>
    [TestMethod]
    [DataRow(".bms", false)]
    [DataRow(".bms", true)]
    [DataRow(".pms", false)]
    [DataRow(".pms", true)]
    public void IsZeroNote_RecognizesFirstUtf8BomWithoutRemovingBodyCharacters(string extension, bool bom)
    {
        string path = Path.Combine(CaseWorkspace.RootDirectory, "zero" + extension);
        foreach ((string body, bool zero) in new[] {
            ("#00111:01010101\n#BPM 120", false),
            ("#BPM 120\n#00111:01", false),
            ("#RANDOM 2\n#IF 2\n#00111:01\n#ENDIF", false),
            ("#WAV01 audio.wav", true), ("#00101:01", true),
            ("#TITLE text\n\uFEFF#00111:01", true), ("#00111:0000", true) })
        {
            File.WriteAllBytes(path, [.. bom ? Encoding.UTF8.GetPreamble() : [], .. Encoding.UTF8.GetBytes(body)]);
            Assert.AreEqual(zero, BmsChartFileParser.IsZeroNote(path), body);
        }
    }

    private TestWorkspace? ownedWorkspace;

    /// <summary>ケース開始後だけ利用できる、可変ファイル領域の所有者です。</summary>
    private TestWorkspace CaseWorkspace => ownedWorkspace
        ?? throw new InvalidOperationException("ケースの可変媒体はTestInitialize後に利用します。");

    /// <summary>constructorと既存field準備の成功後にケース専有領域を取得します。</summary>
    [TestInitialize]
    public void InitializeWorkspace() => ownedWorkspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);

    /// <summary>既存finallyと接続・Task終端の後にケース専有領域を回収します。</summary>
    [TestCleanup]
    public void CleanupWorkspace() => ownedWorkspace?.Dispose();

    /// <summary>非照合の同一性はカテゴリ・相対配置・区切り/大小文字だけを揃えた原文で決め、拡張子差を潰さず架空キーを作りません。</summary>
    [TestMethod]
    public void CreatePlacedAggregate_CountsNamedUnmatchableIdentityWithoutFabricatedKeys()
    {
        ChartResourceReference[] first = [
            ChartResourceReference.Parse("../tone.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse(@"..\TONE.WAV", ChartResourceKind.Audio),
            ChartResourceReference.Parse("../tone.ogg", ChartResourceKind.Audio),
            ChartResourceReference.Parse("../tone.wav", ChartResourceKind.Image),
            ChartResourceReference.Parse("../.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse("../unknown.xyz", ChartResourceKind.Unknown)];
        var result = ChartResourceSnapshot.CreatePlacedAggregate([(first, "sub"), (first, "SUB"), (first, "other")]);
        Assert.AreEqual(4, result.AudioReferenceCount);
        Assert.AreEqual(2, result.VisualReferenceCount);
        Assert.AreEqual(0, result.EnumerateAllRelativePaths().Count());
        Assert.AreEqual(0, result.EnumerateAllRelativePathHashes().Count);
        Assert.IsTrue(result.HasUnsupportedParentTraversalReference);
    }

    /// <summary>用途・原文末尾の名前本体・パスをこの順で分類し、対象外へキーや親参照禁止理由を与えません。</summary>
    [TestMethod]
    [DataRow("", false, "Empty", "")]
    [DataRow("../.wav", false, "MissingFileName", "")]
    [DataRow("audio/", false, "MissingFileName", "")]
    [DataRow("audio/..", false, "MissingFileName", "")]
    [DataRow(".hidden.wav", false, "Valid", ".hidden")]
    [DataRow("stem", false, "Valid", "stem")]
    [DataRow("stem.", false, "Valid", "stem")]
    [DataRow("sound.xyz", false, "Valid", "sound")]
    [DataRow("../sound.xyz", false, "ParentTraversalUnsupported", "")]
    [DataRow("../unknown.xyz", true, "UnknownKind", "")]
    [DataRow("../unknown.wav", true, "UnknownKind", "")]
    [DataRow("bg", true, "UnknownKind", "")]
    [DataRow("movie.mp4", true, "Valid", "movie")]
    [DataRow("\u3000.wav", false, "Valid", "\u3000")]
    [DataRow(" .wav", false, "Valid", " ")]
    [DataRow(@"dir\.wav", false, "MissingFileName", "")]
    [DataRow("dir\u3000\\", false, "MissingFileName", "")]
    [DataRow("dir\\\u3000", false, "MissingFileName", "")]
    [DataRow(".\\\u3000", false, "MissingFileName", "")]
    [DataRow("foo.wav\u3000", false, "Valid", "foo")]
    public void ParseReference_ClassifiesBeforeNormalizing(string raw, bool bga, string status, string key)
    {
        var reference = ChartResourceReference.Parse(raw, bga ? ChartResourceKind.Unknown : ChartResourceKind.Audio);
        Assert.AreEqual(status, reference.Status.ToString());
        Assert.AreEqual(key, reference.LookupKey);
        Assert.AreEqual(raw, reference.RawPath);
        Assert.AreEqual(status == "Valid" ? ChartResourceClassification.Matchable
            : status == "ParentTraversalUnsupported" ? ChartResourceClassification.Unmatchable : ChartResourceClassification.Excluded,
            reference.Classification);
    }

    /// <summary>実bytesの採用本文から音声・任意画像・PREVIEWを取り、CP932保存画像の先頭非空と原入力hashを維持します。</summary>
    [TestMethod]
    [DataRow("utf-8", true, false)]
    [DataRow("big5", false, true)]
    [DataRow("shift_jis", false, false)]
    public void ParseSnapshot_AdoptsResourcesWithMetadataAndPreservesSavedImages(string name, bool bom, bool fixedEncoding)
    {
        Encoding enc = name == "utf-8" ? new UTF8Encoding(bom) : Encoding.GetEncoding(name);
        string prefix = name == "big5" ? "中文" : "日本語";
        string text = $"#PLAYER 1\n#TITLE {prefix}\n#WAV01 {prefix}.wav\n#WAV02 ascii.wav\n#00111:0102\n#STAGEFILE {prefix}.png\n#STAGEFILE later.png\n#PREVIEW {prefix}.ogg\n";
        byte[] bytes = [.. enc.GetPreamble(), .. enc.GetBytes(text)];
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");
        ChartFile parsed = BmsChartFileParser.ParseSnapshotWithEncodingDetection(input, out string preview, fixedEncoding ? name : null);
        Assert.AreEqual(prefix, parsed.RawTitle);
        CollectionAssert.AreEquivalent(new[] { prefix + ".wav", "ascii.wav" }, parsed.Resources.Where(r => r.Usage == ChartResourceUsage.Normal).Select(r => r.RawPath).ToArray());
        Assert.AreEqual(prefix + ".png", parsed.Resources.Single(r => r.Usage == ChartResourceUsage.Stagefile).RawPath);
        Assert.AreEqual(prefix + ".ogg", preview);
        Assert.AreEqual(Encoding.GetEncoding(932).GetString(enc.GetBytes(prefix + ".png")), parsed.Stagefile);
        Assert.AreEqual("md5", parsed.Md5);
        Assert.AreEqual("sha256", parsed.Sha256);
    }

    /// <summary>unknownと推定末尾?はCP932初期経路、明示CP932はDecodeBytesのBOM認識へ従い、コードページ一致だけで共用しません。</summary>
    [TestMethod]
    [DataRow("unknown")]
    [DataRow("utf-8?")]
    [DataRow("shift_jis")]
    public void ParseSnapshot_SeparatesInitialCp932FromExplicitBomDecoding(string detected)
    {
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("#PLAYER 1\n#TITLE ASCII\n#WAV01 é.wav\n#00111:01\n")];
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");
        var detection = new BmsEncodingDetectionResult(detected, BmsEncodingDetectionOutcome.Other, false, null);
        ChartFile automatic = BmsChartFileParser.ParseSnapshot(input, detection);
        ChartFile explicitCp932 = BmsChartFileParser.ParseSnapshot(input, "shift_jis");
        Assert.AreEqual("ﾃｩ.wav", automatic.Resources.Single().RawPath);
        Assert.AreEqual("é.wav", explicitCp932.Resources.Single().RawPath);
        Assert.AreEqual("ASCII", explicitCp932.RawTitle);
    }

    /// <summary>明示CP932でも既存StreamReaderが認識する全Unicode BOMを優先します。文字コード名一致だけで初期CP932結果を共用する退行を検出します。</summary>
    [TestMethod]
    [DataRow(65001)]
    [DataRow(1200)]
    [DataRow(1201)]
    [DataRow(12000)]
    [DataRow(12001)]
    public void ParseSnapshot_ExplicitCp932PreservesUnicodeBomRecognition(int codepage)
    {
        var encoding = Encoding.GetEncoding(codepage);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("#WAV01 é.wav\n#00111:01\n")];
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");
        ChartFile parsed = BmsChartFileParser.ParseSnapshot(input, "shift_jis");
        Assert.AreEqual("é.wav", parsed.Resources.Single().RawPath);
        Assert.AreEqual("md5", parsed.Md5);
        Assert.AreEqual("sha256", parsed.Sha256);
    }

    /// <summary>
    /// 資源命令は直後の半角空白・タブをすべて区切りとして消費し、行末の半角空白・タブだけを除きます。
    /// 全角空白は区切りにせず、名前の一部として残します。区切りの欠落を救済して別の名前へ読み替える誤りを検出します。
    /// </summary>
    [TestMethod]
    [DataRow("#BMP15 \u3000.bmp", "\u3000.bmp", "Valid", "\u3000", 1)]
    [DataRow("#BMP15 \tfoo.bmp \t", "foo.bmp", "Valid", "foo", 1)]
    [DataRow("#BMP15\t \u3000foo.bmp", "\u3000foo.bmp", "Valid", "\u3000foo", 1)]
    [DataRow("#BMP15 .\\ foo.bmp", ".\\ foo.bmp", "Valid", " foo", 1)]
    [DataRow("#BMP15\u3000foo.bmp", null, "MalformedSyntax", "", 0)]
    [DataRow("#BMP15\u3000 foo.bmp", null, "MalformedSyntax", "", 0)]
    [DataRow("#BMP15 foo .bmp", "foo .bmp", "Valid", "foo ", 1)]
    [DataRow("#BMP15 foo.bmp\u3000 \t", "foo.bmp\u3000", "UnknownKind", "", 0)]
    [DataRow("#WAV15 \u3000tone.wav", "\u3000tone.wav", "Valid", "\u3000tone", 1)]
    public void ParseSnapshot_ResourceDefinitionUsesAsciiSeparatorsOnly(string definition, string? rawPath, string status, string key, int required)
    {
        bool audio = definition.StartsWith("#WAV", StringComparison.Ordinal);
        byte[] bytes = Encoding.GetEncoding(932).GetBytes(definition + "\n#001" + (audio ? "11" : "04") + ":15\n");
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");

        ChartResourceReference reference = BmsChartFileParser.ParseSnapshot(input, "shift_jis").Resources.Single();

        // 区切りのない定義は照合する値を持たず、原文の行全体だけを残します。
        Assert.AreEqual(rawPath ?? definition, reference.RawPath);
        Assert.AreEqual(status, reference.Status.ToString());
        Assert.AreEqual(key, reference.LookupKey);
        Assert.AreEqual(audio ? ChartResourceKind.Audio : status == "Valid" ? ChartResourceKind.Image : ChartResourceKind.Unknown, reference.Kind);
        var resources = ChartResourceSnapshot.Create([reference]);
        Assert.AreEqual(required, resources.AudioReferenceCount + resources.VisualReferenceCount);
    }

    /// <summary>
    /// 任意画像は区切りのない行を採用せず、区切り後の全角空白を残した同じ値を参照と保存値にします。
    /// </summary>
    [TestMethod]
    [DataRow("STAGEFILE")]
    [DataRow("BANNER")]
    [DataRow("BACKBMP")]
    public void ParseSnapshot_OptionalImageSeparatorAppliesToReferenceAndSavedValue(string name)
    {
        byte[] bytes = Encoding.GetEncoding(932).GetBytes($"#{name}\u3000bad.png\n#{name} \u3000stage.png \t\n#{name} later.png\n");
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");

        ChartFile parsed = BmsChartFileParser.ParseSnapshot(input, "shift_jis");

        Assert.AreEqual("\u3000stage.png", parsed.Resources.Single().RawPath);
        Assert.AreEqual("\u3000stage.png", name switch { "STAGEFILE" => parsed.Stagefile, "BANNER" => parsed.Banner, _ => parsed.Backbmp });
    }

    /// <summary>CP932とUTF-8のどちらの採用本文でも、区切り後の全角空白を名前に含めます。</summary>
    [TestMethod]
    [DataRow("shift_jis")]
    [DataRow("utf-8")]
    public void ParseSnapshot_KeepsIdeographicSpaceNameAcrossEncodings(string name)
    {
        byte[] bytes = Encoding.GetEncoding(name).GetBytes("#WAV01 \u3000tone.wav\n#00111:01\n");
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");

        ChartFile parsed = BmsChartFileParser.ParseSnapshot(input, name);

        Assert.AreEqual("\u3000tone.wav", parsed.Resources.Single().RawPath);
    }

    /// <summary>資源命令以外の行は区切りと値の扱いを変えず、行頭の全角空白の資源定義も従来どおり解釈します。</summary>
    [TestMethod]
    public void ParseSnapshot_KeepsNonResourceHeaderAndIndentationInterpretation()
    {
        byte[] bytes = Encoding.GetEncoding(932).GetBytes("#TITLE\u3000title\n#PLAYLEVEL\u300012\n\u3000#WAV01 a.wav\n#00111:01\n");
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");

        ChartFile parsed = BmsChartFileParser.ParseSnapshot(input, "shift_jis");

        Assert.AreEqual("title", parsed.Title);
        Assert.AreEqual(12d, parsed.Level);
        Assert.AreEqual("a.wav", parsed.Resources.Single().RawPath);
    }

    /// <summary>任意画像は先頭非空を分類後も採用し、後続は原文・位置・分類を診断だけへ渡します。不正WAV構文も未定義IDへ重複表示しません。</summary>
    [TestMethod]
    public void ParseSnapshot_KeepsAllOptionalDefinitionsOnlyInDiagnosticLifetime()
    {
        byte[] bytes = Encoding.ASCII.GetBytes("#STAGEFILE \n#STAGEFILE .png\n#WAV01broken.wav\n#STAGEFILE later.png\n#BANNER live.png\n#BANNER ../later.png\n#WAV02 valid.wav\n#00111:0102\n");
        var input = new ChartFileSnapshot(@"C:\resource\chart.bms", bytes, DateTime.UtcNow, "md5", "sha256");
        var details = new ChartResourceParseDetails();
        ChartFile parsed = BmsChartFileParser.ParseSnapshot(input, details: details);
        Assert.AreEqual(4, parsed.Resources.Count);
        Assert.AreEqual(".png", parsed.Resources.Single(r => r.Usage == ChartResourceUsage.Stagefile).RawPath);
        Assert.AreEqual(ChartResourceClassification.Excluded, parsed.Resources.Single(r => r.Usage == ChartResourceUsage.Stagefile).Classification);
        Assert.IsFalse(parsed.Resources.Any(r => r.RawPath == "later.png" || r.RawPath == "../later.png"));
        Assert.AreEqual(7, details.Definitions.Count);
        Assert.AreEqual(ChartResourcePathNormalizationStatus.MalformedSyntax, details.Definitions.Single(d => d.Id == "01").Reference.Status);
        Assert.AreEqual(0, details.UndefinedReferences.Count);
        Assert.AreEqual(4, details.Definitions.Single(d => d.Reference.RawPath == "later.png").LineNumber);
    }

    /// <summary>同名のroot/子参照を最終配置で区別し、全種類の索引だけに一度prefixを付けます。原文・用途・不正状態・未使用は保持し、空keyや親参照を有効化しません。</summary>
    [TestMethod]
    public void CreatePlacedAggregate_ProjectsIndexKeysAndPreservesOriginalReferences()
    {
        ChartResourceReference[] common = [
            ChartResourceReference.Parse("kick.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse("cover.png", ChartResourceKind.Image),
            ChartResourceReference.Parse("movie.mp4", ChartResourceKind.Movie),
            ChartResourceReference.Parse("stage.v2.png", ChartResourceKind.Image, ChartResourceUsage.Stagefile)];
        ChartResourceReference[] childReferences = [.. common,
            ChartResourceReference.Parse(".wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse(@"..\parent.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse("unused.wav", ChartResourceKind.Audio).WithUsage(false)];
        var root = ChartResourceSnapshot.Create(common);
        var child = ChartResourceSnapshot.Create(childReferences);

        var aggregate = ChartResourceSnapshot.CreatePlacedAggregate([(root.ResourceReferences, ""), (child.ResourceReferences, "sub")]);

        CollectionAssert.AreEquivalent(new[] { "kick", Path.Combine("sub", "kick") }, aggregate.AudioRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { "cover", Path.Combine("sub", "cover") }, aggregate.VisualRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { "movie", Path.Combine("sub", "movie") }, aggregate.MovieRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { "stage.v2", Path.Combine("sub", "stage.v2") }, aggregate.OptionalImageRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { ChartResourceKeyHash.GetLookupHash("kick"), ChartResourceKeyHash.GetLookupHash(Path.Combine("sub", "kick")) }, aggregate.AudioRelativePathHashes.ToArray());
        Assert.AreEqual(4, aggregate.PathSegmentReferenceCount);
        Assert.AreEqual(1, aggregate.UnmatchableAudioReferenceCount);
        Assert.IsTrue(aggregate.HasUnsupportedParentTraversalReference);
        CollectionAssert.AreEqual(common.Concat(childReferences).ToArray(), aggregate.ResourceReferences.ToArray());
        CollectionAssert.AreEqual(new[] { "kick" }, child.AudioRelativePaths.ToArray());
        CollectionAssert.AreEqual(childReferences, child.ResourceReferences.ToArray());
    }

    /// <summary>対象外の空名は音声非照合へ加えず、使用中の通常音声の名前付き非照合だけを区別します。</summary>
    [TestMethod]
    [DataRow(".wav", (int)ChartResourceKind.Audio, (int)ChartResourceUsage.Normal, true, false)]
    [DataRow(@"..\tone.wav", (int)ChartResourceKind.Audio, (int)ChartResourceUsage.Normal, true, true)]
    [DataRow("tone.wav", (int)ChartResourceKind.Audio, (int)ChartResourceUsage.Normal, true, false)]
    [DataRow(".wav", (int)ChartResourceKind.Audio, (int)ChartResourceUsage.Normal, false, false)]
    [DataRow(".wav", (int)ChartResourceKind.Audio, (int)ChartResourceUsage.Stagefile, true, false)]
    [DataRow(".png", (int)ChartResourceKind.Image, (int)ChartResourceUsage.Normal, true, false)]
    [DataRow(".mp4", (int)ChartResourceKind.Movie, (int)ChartResourceUsage.Normal, true, false)]
    public void Create_UnmatchableAudioCountsKeepUsedNormalAudioBoundary(string path, int kind,
        int usage, bool used, bool expected)
    {
        ChartResourceReference reference = ChartResourceReference.Parse(path, (ChartResourceKind)kind, (ChartResourceUsage)usage).WithUsage(used);
        foreach (bool includeUnused in new[] { false, true })
        {
            Assert.AreEqual(expected ? 1 : 0, ChartResourceSnapshot.Create([reference], includeUnused).UnmatchableAudioReferenceCount);
        }
    }

    /// <summary>複数譜面の同一キーを一件へ集約しても、後続譜面の使用音声の照合不能を保持します。</summary>
    [TestMethod]
    public void CreateAggregate_UnmatchableAudioCountsSurviveDuplicateKeysAcrossCharts()
    {
        ChartFile first = ChartTestValues.Empty() with
        {
            Resources = ImmutableList.Create(ChartResourceReference.Parse("tone.wav", ChartResourceKind.Audio))
        };
        ChartFile second = first with
        {
            Resources = ImmutableList.Create(ChartResourceReference.Parse("tone.ogg", ChartResourceKind.Audio),
                ChartResourceReference.Parse(".wav", ChartResourceKind.Audio).WithUsage(false))
        };
        var resolved = ChartResourceSnapshot.CreateAggregate([first, second]);
        Assert.AreEqual(1, resolved.AudioReferenceCount);
        Assert.AreEqual(0, resolved.UnmatchableAudioReferenceCount);

        ChartFile unresolved = second with
        {
            Resources = second.Resources.Add(ChartResourceReference.Parse("../other.wav", ChartResourceKind.Audio))
        };
        var aggregate = ChartResourceSnapshot.CreateAggregate([first, second, unresolved]);
        Assert.AreEqual(2, aggregate.AudioReferenceCount);
        Assert.AreEqual(1, aggregate.UnmatchableAudioReferenceCount);
    }

    /// <summary>実BMS/PMSの全行から使用チャンネル・特殊ID・BASE62・同IDの全定義先を収集します。LNOBJを除外せず、未定義IDと地雷ダメージをファイルへ加えません。</summary>
    [TestMethod]
    [DataRow("bms", "")]
    [DataRow("pms", "")]
    [DataRow("bms", " \t")]
    [DataRow("pms", " \t")]
    [DataRow("bms", "\u3000")]
    [DataRow("pms", "\u3000")]
    public void ParseSnapshot_CollectsUsedResourceIdsWithoutCountingUnusedDefinitions(string extension, string prefix)
    {
        const string text = """
            #BASE 62
            #LNOBJ ZZ
            #WAV01 same.wav
            #WAV02 same.ogg
            #WAV03 hidden.wav
            #WAV04 long.wav
            #WAV05 unused.wav
            #WAV06 bgm.wav
            #WAVZZ terminal.wav
            #WAV0F damage.wav
            #WAV00 mine.wav
            #WAVAA upper.wav
            #WAVaa lower.wav
            #BMP00 poor.png
            #BMP01 bg.png
            #BMP02 movie.mp4
            #BMP03 unused.png
            #00111:0102ZZAA
            #00131:03
            #00151:04
            #00101:06
            #001D1:0F
            #00104:01
            #00106:02
            #00107:01
            #0010A:02
            #RANDOM 2
            #IF 1
            #WAV07 branch1.wav
            #00101:07
            #ELSE
            #WAV07 branch2.wav
            #ENDIF
            #WAV07 unconditional.wav
            #WAV07 unconditional.ogg
            #00121:09
            #00104:0A
            """;
        string prefixed = string.Join("\n", text.Split('\n').Select(line => prefix + line));
        ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"C:\Pending\chart." + extension,
            Encoding.GetEncoding("shift_jis").GetBytes(prefixed), DateTime.UtcNow, "md5", "sha256"));
        var used = ChartResourceSnapshot.Create(chart);
        CollectionAssert.AreEquivalent(new[] { "same", "hidden", "long", "bgm", "mine", "upper", "branch1", "branch2", "unconditional", "terminal" }, used.AudioRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { "poor", "bg" }, used.VisualRelativePaths.ToArray());
        CollectionAssert.AreEquivalent(new[] { "movie" }, used.MovieRelativePaths.ToArray());
        Assert.AreEqual(0, used.UnmatchableAudioReferenceCount);
        Assert.AreEqual(0, used.UnmatchableVisualReferenceCount);
        Assert.AreEqual(0, used.UnmatchableMovieReferenceCount);
        var all = ChartResourceSnapshot.Create(chart.Resources, includeUnused: true);
        Assert.AreEqual(used.AudioReferenceCount + 3, all.AudioReferenceCount);
        Assert.AreEqual(used.VisualReferenceCount + 1, all.VisualReferenceCount);
        Assert.IsFalse(used.AudioRelativePaths.Contains("unused"));
        Assert.IsFalse(used.AudioRelativePaths.Contains("lower"));
    }

    /// <summary>軽量検査はRANDOM上限・不成立IF・入れ子の相関を評価せず、LNOBJ定義先も通常の使用音声として収集します。</summary>
    [TestMethod]
    [DataRow("#RANDOM 1\n#IF 2\n#LNOBJ 01\n#00111:01\n#ENDIF\n#ENDRANDOM\n", "r01")]
    [DataRow("#RANDOM 2\n#IF 1\n#IF 2\n#00111:02\n#ENDIF\n#ELSE\n#00111:03\n#ENDIF\n#ENDRANDOM\n#LNOBJ 02\n", "r02,r03")]
    public void ParseSnapshot_CollectsAllLinesWithoutEvaluatingConditions(string body, string expected)
    {
        foreach (string extension in new[] { "bms", "pms" })
        {
            string definitions = "#WAV01 r01.wav\n#WAV02 r02.wav\n#WAV03 r03.wav\n";
            ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"C:\Pending\branch." + extension,
                Encoding.ASCII.GetBytes(definitions + body), DateTime.UnixEpoch, "md5", "sha256"));
            CollectionAssert.AreEquivalent(expected.Split(','), ChartResourceSnapshot.Create(chart).AudioRelativePaths.ToArray());
        }
    }
    /// <summary>軽量検査では全音声チャンネルでLNOBJの定義先を要求します。</summary>
    [TestMethod]
    [DataRow("01", true)]
    [DataRow("11", true)]
    [DataRow("21", true)]
    [DataRow("31", true)]
    [DataRow("41", true)]
    [DataRow("51", true)]
    [DataRow("61", true)]
    public void ParseSnapshot_LnobjDefinitionIsRequiredForEveryAudioChannel(string channel, bool required)
    {
        string text = "#WAV01 sound.wav\n#LNOBJ 01\n#001" + channel + ":01\n";
        ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"C:\Pending\role.bms",
            Encoding.ASCII.GetBytes(text), DateTime.UnixEpoch, "md5", "sha256"));
        var resources = ChartResourceSnapshot.Create(chart);
        Assert.AreEqual(required ? 1 : 0, resources.AudioReferenceCount);
        Assert.AreEqual(0, resources.UnmatchableAudioReferenceCount);
    }

    /// <summary>チャンネル行頭の空白を許容して原文を二文字ずつ切り、コロン後の空白除去や末尾一文字の補修で別IDを作りません。コロンなしは従来どおり行全体をデータとして解釈します。</summary>
    [TestMethod]
    [DataRow("#00111: 100", "")]
    [DataRow("#00011: 0102", "10")]
    [DataRow("#00111:0 10", "10")]
    [DataRow("#00111:1", "")]
    [DataRow("#00111:010", "01")]
    [DataRow("#00111 :01", "01")]
    [DataRow("#00111 10", "01,11")]
    [DataRow(" \t#00111:01", "01")]
    [DataRow("\u3000#00111:01", "01")]
    [DataRow(" \t#00111: 100", "")]
    [DataRow("\u3000#00111: 100", "")]
    [DataRow(" \t#00111:0 10", "10")]
    [DataRow("\u3000#00111:010", "01")]
    [DataRow("\u3000#00111 10", "01,11")]
    public void ParseSnapshot_ResourceUsagePreservesChannelPairBoundaries(string channelLine, string expectedIds)
    {
        string text = "#WAV01 one.wav\n#WAV02 two.wav\n#WAV10 ten.wav\n#WAV11 eleven.wav\n" + channelLine + "\n";
        ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"C:\Pending\pairs.bms",
            Encoding.GetEncoding("shift_jis").GetBytes(text), DateTime.UtcNow, "md5", "sha256"));
        var resources = ChartResourceSnapshot.Create(chart);
        string[] expectedPaths = expectedIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => id switch
        { "01" => "one", "10" => "ten", _ => "eleven" }).ToArray();
        CollectionAssert.AreEquivalent(expectedPaths, resources.AudioRelativePaths.ToArray());
        Assert.AreEqual(0, resources.UnmatchableAudioReferenceCount);
    }

    /// <summary>WAV00は地雷がある時だけ、BMP00は定義だけでも要求し、LNOBJ終端は要求へ含め、地雷ダメージと同じIDの定義は除きます。</summary>
    [TestMethod]
    public void ParseSnapshot_SpecialResourceIdsFollowTheirPlaybackRole()
    {
        foreach (bool mine in new[] { false, true })
        {
            string text = "#WAV00 mine.wav\n#WAVZZ terminal.wav\n#WAV12 damage.wav\n#BMP00 poor.png\n#LNOBJ ZZ\n#00111:ZZ\n" + (mine ? "#001E1:12\n" : "");
            ChartFile chart = BmsChartFileParser.ParseSnapshot(new ChartFileSnapshot(@"C:\Pending\chart.bms", Encoding.ASCII.GetBytes(text), DateTime.UtcNow, "md5", "sha256"));
            var resources = ChartResourceSnapshot.Create(chart);
            Assert.AreEqual(mine ? 2 : 1, resources.AudioReferenceCount);
            Assert.IsTrue(resources.AudioRelativePaths.Contains("terminal"));
            Assert.IsFalse(resources.AudioRelativePaths.Contains("damage"));
            Assert.AreEqual(1, resources.VisualReferenceCount);
            Assert.AreEqual(0, resources.UnmatchableAudioReferenceCount);
        }
    }

    /// <summary>
    /// 保証：リソース集合の捕捉後に元の資源を追加しても既存のパス・ハッシュ集合を変更せず、操作途中の入力を固定する。
    /// </summary>
    [TestMethod]
    public void ResourcesSnapshotsRemainImmutableAfterOwnerMutation()
    {
        var resources = new Ribbit.BMS.Resources();
        resources.AddFilePath("sound.wav");
        ImmutableHashSet<string> paths = resources.FilePaths;
        ImmutableHashSet<uint> hashes = resources.FilePathsHashSet;

        resources.AddFilePath("image.png");

        Assert.AreEqual(1, paths.Count);
        Assert.AreEqual(1, hashes.Count);
        CollectionAssert.Contains(paths.ToArray(), "sound.wav");
        CollectionAssert.DoesNotContain(paths.ToArray(), "image.png");
    }

    /// <summary>
    /// 保証：音声・画像・動画の集約は最後の拡張子だけを除き、名前途中の点を保持して別リソースへ照合しない。
    /// </summary>
    [TestMethod]
    public void CreateAggregate_PreservesExtensionlessResourceKeysWithDotsInStem()
    {
        ChartFile file = CreateBmsFile(
            "C:\\Pending\\dot-stem.bms",
            ["4.org1_1.wav", "4.org1_2.wav", "5.bell_1.wav"],
            ["bg.final.png", "movie.opening.mpg"]);
        ChartFile chart = (file);

        var single = ChartResourceSnapshot.Create(chart);
        var aggregate = ChartResourceSnapshot.CreateAggregate([chart]);

        Assert.AreEqual(3, single.AudioReferenceCount);
        Assert.AreEqual(1, single.VisualReferenceCount);
        Assert.AreEqual(1, single.MovieReferenceCount);
        Assert.AreEqual(single.AudioReferenceCount, aggregate.AudioReferenceCount);
        Assert.AreEqual(single.VisualReferenceCount, aggregate.VisualReferenceCount);
        Assert.AreEqual(single.MovieReferenceCount, aggregate.MovieReferenceCount);
        CollectionAssert.AreEquivalent(single.AudioRelativePaths.ToArray(), aggregate.AudioRelativePaths.ToArray());
        CollectionAssert.Contains(aggregate.AudioRelativePaths.ToArray(), "4.org1_1");
        CollectionAssert.Contains(aggregate.AudioRelativePaths.ToArray(), "4.org1_2");
        CollectionAssert.DoesNotContain(aggregate.AudioRelativePaths.ToArray(), "4");
        CollectionAssert.Contains(aggregate.VisualRelativePaths.ToArray(), "bg.final");
        CollectionAssert.DoesNotContain(aggregate.VisualRelativePaths.ToArray(), "bg");
        CollectionAssert.Contains(aggregate.MovieRelativePaths.ToArray(), "movie.opening");
        CollectionAssert.DoesNotContain(aggregate.MovieRelativePaths.ToArray(), "movie");
    }

    /// <summary>
    /// 保証：階層付きリソース名から照合用のbasenameを作るときも途中の点を保持し、拡張子除去で名前を短縮しない。
    /// </summary>
    [TestMethod]
    public void GetLookupFileName_PreservesDotsInStem()
    {
        Assert.AreEqual("4.org1_1", ChartResourcePathNormalizer.GetLookupFileName(Path.Combine("sound", "4.org1_1.wav")));
        Assert.AreEqual("bg.final", ChartResourcePathNormalizer.GetLookupFileName(Path.Combine("visual", "bg.final.png")));
    }

    /// <summary>
    /// 保証：相対リソースの現在ディレクトリ記号だけを除き、先頭・途中に記号があっても同じ階層付きキーへ正規化する。
    /// </summary>
    [TestMethod]
    public void NormalizeReferencePathForLookup_SkipsCurrentDirectorySegments()
    {
        Assert.AreEqual("foo", ChartResourcePathNormalizer.NormalizeResourceKeyForLookup(@".\foo.wav"));
        Assert.AreEqual(Path.Combine("sound", "foo"), ChartResourcePathNormalizer.NormalizeResourceKeyForLookup(@".\sound\foo.wav"));
        Assert.AreEqual(Path.Combine("sound", "foo"), ChartResourcePathNormalizer.NormalizeResourceKeyForLookup(@"sound\.\foo.wav"));
    }

    /// <summary>
    /// 保証：親参照のあるリソースを名前付き非照合として保持し、架空の照合キーを作らず自動制限理由を保持する。
    /// </summary>
    [TestMethod]
    public void AnalyzeReferencePathForLookup_RejectsParentTraversalAsUnsupported()
    {
        ChartResourcePathNormalizationResult result = ChartResourcePathNormalizer.AnalyzeReferencePathForLookup(@"..\pkg\foo.wav");

        Assert.AreEqual(ChartResourcePathNormalizationStatus.ParentTraversalUnsupported, result.Status);
        Assert.IsFalse(result.IsValid);
        Assert.AreEqual(string.Empty, result.NormalizedPath);
    }

    /// <summary>
    /// 保証：親参照・空・NUL・絶対パスを区別し、名前中の二連点や先頭区切りは従来の有効入力として保持する。
    /// </summary>
    [TestMethod]
    [DataRow(@"sound\..\foo.wav", "ParentTraversalUnsupported", "")]
    [DataRow("foo..bar.wav", "Valid", "foo..bar.wav")]
    [DataRow("", "Empty", "")]
    [DataRow("bad\0.wav", "InvalidPath", "")]
    [DataRow(@"C:\sound\foo.wav", "RootedOrAbsolute", "")]
    [DataRow(@"\sound\foo.wav", "Valid", @"sound\foo.wav")]
    [DataRow(@"\\server\share\foo.wav", "Valid", @"server\share\foo.wav")]
    [DataRow(@"\C:\foo.wav", "RootedOrAbsolute", "")]
    [DataRow(@"dir\\foo.wav", "Valid", @"dir\foo.wav")]
    [DataRow("\u3000foo.bmp", "Valid", "\u3000foo.png")]
    [DataRow(".\\\u3000foo.bmp", "Valid", "\u3000foo.png")]
    [DataRow("./\u3000foo.bmp", "Valid", "\u3000foo.png")]
    [DataRow(" foo.bmp", "Valid", " foo.png")]
    [DataRow("\u3000dir\\x.bmp", "Valid", "\u3000dir\\x.png")]
    [DataRow("dir\\\u3000x.bmp", "Valid", "dir\\\u3000x.png")]
    [DataRow("\u3000\\foo.wav", "Valid", "\u3000\\foo.wav")]
    [DataRow("\u3000..\\foo.wav", "Valid", "\u3000..\\foo.wav")]
    [DataRow(" ", "Empty", "")]
    [DataRow("\u3000", "Empty", "")]
    [DataRow(" \u3000\t", "Empty", "")]
    public void AnalyzeReferencePathForLookup_PreservesExistingPathClassification(string path, string status, string normalizedPath)
    {
        ChartResourcePathNormalizationResult result = ChartResourcePathNormalizer.AnalyzeReferencePathForLookup(path);

        Assert.AreEqual(status, result.Status.ToString());
        Assert.AreEqual(normalizedPath, result.NormalizedPath);
    }

    /// <summary>
    /// 保証：未知BMPは要求対象外とし、親参照を含んでも自動処理の禁止理由へ戻さない。
    /// </summary>
    [TestMethod]
    [DataRow("mystery.xyz", false)]
    [DataRow("mystery..xyz", false)]
    [DataRow(@".\mystery.xyz", false)]
    [DataRow(@"sound\..\mystery.xyz", false)]
    [DataRow("", false)]
    [DataRow("bad\0.xyz", false)]
    [DataRow(@"C:\sound\mystery.xyz", false)]
    public void Create_UnknownVisualResourcesDoNotCreateRequirementsOrAutomaticRestrictions(string path, bool hasParentTraversal)
    {
        ChartFile file = CreateBmsFile(@"C:\Pending\unknown.bms", [], [path]);
        ChartFile chart = (file);
        foreach (ChartResourceSnapshot snapshot in new[] { ChartResourceSnapshot.Create(chart), ChartResourceSnapshot.CreateAggregate([chart]) })
        {
            Assert.AreEqual(0, snapshot.TotalReferenceCount);
            Assert.AreEqual(hasParentTraversal, snapshot.HasUnsupportedParentTraversalReference);
            Assert.AreEqual(hasParentTraversal ? 1 : 0, snapshot.ResourceReferences.Count(reference => reference.Classification == ChartResourceClassification.Unmatchable));
        }
    }

    /// <summary>
    /// 保証：実BMSの拡張子だけの空キーは要求対象外とし、正常要求の評価を妨げない。通常キーと未知記述の取得・正規化・親参照判定を維持する。
    /// </summary>
    /// <remarks>本番のファイル読取り・解析から資源分類へ接続し、合成済みreferenceでは分からない空キーの生産を確認する。</remarks>
    [TestMethod]
    public void Create_ExtensionOnlyBmsResourcesKeepNormalKeysWithoutParentTraversal()
    {
        string tempDirectory = Path.Combine(CaseWorkspace.RootDirectory, "ChartResourceSnapshotTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string chartPath = Path.Combine(tempDirectory, "resources.bms");
            File.WriteAllText(chartPath,
                "#PLAYER 1\r\n#TITLE Resources\r\n"
                + "#WAVAA .\\sound\\kick.wav\r\n#WAVAB .wav\r\n#00101:AB\r\n#WAVAC .ogg\r\n#00101:AC\r\n"
                + "#BMPAA bg.final.png\r\n#00104:AA\r\n#BMPAB movie.mpg\r\n#00104:AB\r\n#BMPAC .png\r\n#00104:AC\r\n#BMPAE .mp4\r\n#00104:AE\r\n#BMPAD mystery.xyz\r\n#00104:AD\r\n"
                + "#BANNER .png\r\n#BACKBMP \r\n#STAGEFILE .png\r\n#00111:AA\r\n");
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            Assert.AreEqual(ChartResourcePathNormalizationStatus.UnknownKind, file.Resources.Single(reference => reference.RawPath == "mystery.xyz").Status);
            Assert.IsTrue(file.Resources.Any(reference => reference.Kind == ChartResourceKind.Unknown && reference.RawPath == "mystery.xyz"));

            ChartFile chart = (file);
            foreach (ChartResourceSnapshot snapshot in new[] { ChartResourceSnapshot.Create(chart), ChartResourceSnapshot.CreateAggregate([chart]) })
            {
                Assert.AreEqual(1, snapshot.AudioReferenceCount);
                Assert.AreEqual(1, snapshot.VisualReferenceCount);
                Assert.AreEqual(1, snapshot.MovieReferenceCount);
                Assert.AreEqual(0, snapshot.OptionalImageReferenceCount);
                Assert.AreEqual(0, snapshot.UnmatchableAudioReferenceCount);
                Assert.AreEqual(0, snapshot.UnmatchableVisualReferenceCount);
                Assert.AreEqual(0, snapshot.UnmatchableMovieReferenceCount);
                CollectionAssert.AreEquivalent(new[] { Path.Combine("sound", "kick"), "bg.final", "movie" }, snapshot.EnumerateAllRelativePaths().ToArray());
                CollectionAssert.AreEquivalent(new[] { ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "kick")), ChartResourceKeyHash.GetLookupHash("bg.final"), ChartResourceKeyHash.GetLookupHash("movie") }, snapshot.EnumerateAllRelativePathHashes().ToArray());
                Assert.AreEqual(0, snapshot.ResourceReferences.Count(reference => reference.Classification == ChartResourceClassification.Unmatchable));
                Assert.IsFalse(snapshot.HasUnsupportedParentTraversalReference);
            }
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    /// <summary>
    /// 保証：実BMSの音声・動画の親参照は種別付きの個別非照合数へ含め、通常の照合キーを作らず未充足として数える。
    /// </summary>
    /// <remarks>本番解析で原文を取得し、集約側の分類との接続を確認する。</remarks>
    [TestMethod]
    public void CreateAggregate_PreservesUnsupportedParentTraversalReferencesWithoutLookupKeys()
    {
        string tempDirectory = Path.Combine(CaseWorkspace.RootDirectory, "ChartResourceSnapshotTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        string chartPath = Path.Combine(tempDirectory, "parent-resource.bms");
        try
        {
            File.WriteAllText(
                chartPath,
                "#PLAYER 1\r\n"
                + "#TITLE Parent Resource\r\n"
                + "#WAVAA ..\\Base\\sound.wav\r\n"
                + "#BMPAA ..\\Base\\movie.mpg\r\n"
                + "#00111:AA\r\n"
                + "#00104:AA\r\n");
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            ChartFile chart = (file);

            var snapshot = ChartResourceSnapshot.CreateAggregate([chart]);

            Assert.AreEqual(1, snapshot.AudioReferenceCount);
            Assert.AreEqual(1, snapshot.MovieReferenceCount);
            Assert.AreEqual(2, snapshot.ResourceReferences.Count(reference => reference.Classification == ChartResourceClassification.Unmatchable));
            Assert.IsTrue(snapshot.HasUnsupportedParentTraversalReference);
            Assert.AreEqual(1, snapshot.UnmatchableAudioReferenceCount);
            Assert.AreEqual(1, snapshot.UnmatchableMovieReferenceCount);
            CollectionAssert.DoesNotContain(snapshot.AudioRelativePaths.ToArray(), Path.Combine("Base", "sound"));
            CollectionAssert.DoesNotContain(snapshot.MovieRelativePaths.ToArray(), Path.Combine("Base", "movie"));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>
    /// 保証：実BMSから取得したリソース原文を単体・集約で保持し、検索キーだけを拡張子なしへ正規化して原文を上書きしない。
    /// </summary>
    /// <remarks>本番の取得と解析を通し、表記・階層・種別の受渡しを両snapshotで観測する。</remarks>
    [TestMethod]
    public void Create_PreservesAcquiredBmsRawResourcePaths()
    {
        string tempDirectory = Path.Combine(CaseWorkspace.RootDirectory, "ChartResourceSnapshotTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        string chartPath = Path.Combine(tempDirectory, "raw-resource.bms");
        try
        {
            File.WriteAllText(
                chartPath,
                "#PLAYER 1\r\n"
                + "#TITLE Raw Resource\r\n"
                + "#WAVAA .\\sound\\kick.wav\r\n"
                + "#BMPAA visual\\bg.final.png\r\n#00104:AA\r\n"
                + "#BMPAB movie\\op.mpg\r\n"
                + "#00111:AA\r\n"
                + "#00104:AB\r\n");
            ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chartPath));
            ChartFile chart = (file);

            var snapshot = ChartResourceSnapshot.Create(chart);
            var aggregate = ChartResourceSnapshot.CreateAggregate([chart]);

            Assert.AreEqual(1, snapshot.AudioReferenceCount);
            Assert.AreEqual(1, snapshot.VisualReferenceCount);
            Assert.AreEqual(1, snapshot.MovieReferenceCount);
            Assert.AreEqual(@".\sound\kick.wav", snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Audio).RawPath);
            Assert.AreEqual(Path.Combine("sound", "kick"), snapshot.AudioReferences.Single().LookupKey);
            Assert.AreEqual(ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "kick")), snapshot.AudioReferences.Single().RelativePathHash);
            CollectionAssert.Contains(snapshot.AudioRelativePathHashes.ToArray(), ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "kick")));
            CollectionAssert.DoesNotContain(snapshot.AudioRelativePathHashes.ToArray(), ChartResourceKeyHash.GetLookupHash(Path.Combine("sound", "kick.wav")));
            Assert.AreEqual(@"visual\bg.final.png", snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Image).RawPath);
            Assert.AreEqual(Path.Combine("visual", "bg.final"), snapshot.VisualReferences.Single().LookupKey);
            Assert.AreEqual(@"movie\op.mpg", snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Movie).RawPath);
            Assert.AreEqual(Path.Combine("movie", "op"), snapshot.MovieReferences.Single().LookupKey);
            Assert.AreEqual(snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Audio).RawPath, aggregate.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Audio).RawPath);
            Assert.AreEqual(snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Image).RawPath, aggregate.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Image).RawPath);
            Assert.AreEqual(snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Movie).RawPath, aggregate.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Movie).RawPath);
            Assert.AreEqual(3, snapshot.ResourceReferences.Count);
            CollectionAssert.AreEquivalent(
                snapshot.ResourceReferences.Select(reference => reference.RawPath).ToArray(),
                aggregate.ResourceReferences.Select(reference => reference.RawPath).ToArray());
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    /// <summary>
    /// 保証：リソースsnapshotは渡した譜面の共通値を正本とし、元の別値を探索して投影したリソースを上書きしない。
    /// </summary>
    [TestMethod]
    public void Create_ResourcesRemainAuthoritativeWhenStorageOwnerHasDifferentResources()
    {
        ChartFile file = CreateBmsFile("C:\\Pending\\owner.bms", ["owner.wav"], []);
        file = file with
        {
            Resources = [
            ChartResourceReference.Parse("owner.wav", ChartResourceKind.Audio)
        ]
        };
        var chart = new ChartFile(ChartFileKind.Bms, file.Path, file.Md5, file.Sha256, file.Title, file.RawTitle, file.Artist, file.Genre, "Pending", file.Tag, file.Level?.ToString(), null, file.Mode, null, resources: TestChartResources.Create(["projected.wav"]));

        var snapshot = ChartResourceSnapshot.Create(chart);

        CollectionAssert.Contains(snapshot.AudioRelativePaths.ToArray(), "projected");
        CollectionAssert.DoesNotContain(snapshot.AudioRelativePaths.ToArray(), "owner");
        Assert.AreEqual("projected.wav", snapshot.ResourceReferences.Single(reference => reference.Kind == ChartResourceKind.Audio).RawPath);
    }

    /// <summary>
    /// 保証：同じ照合キーを持つ異拡張子は件数を重複計上せず、互換判定に必要な全原文とその順序は保持する。
    /// </summary>
    [TestMethod]
    public void Create_DuplicateNormalizedResourceKeepsUniqueLookupAndAllRawReferences()
    {
        ChartFile file = CreateBmsFile("C:\\Pending\\duplicate.bms", ["sound.wav", "sound.ogg"], []);
        file = file with
        {
            Resources = [
            ChartResourceReference.Parse(@".\sound.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse("sound.ogg", ChartResourceKind.Audio)
        ]
        };
        var chart = new ChartFile(ChartFileKind.Bms, file.Path, file.Md5, file.Sha256, file.Title, file.RawTitle, file.Artist, file.Genre, "Pending", file.Tag, file.Level?.ToString(), null, file.Mode, null, resources: file.Resources);

        var snapshot = ChartResourceSnapshot.Create(chart);

        Assert.AreEqual(1, snapshot.AudioReferenceCount);
        Assert.AreEqual(@".\sound.wav", snapshot.ResourceReferences.First(reference => reference.Kind == ChartResourceKind.Audio).RawPath);
        CollectionAssert.Contains(snapshot.AudioRelativePaths.ToArray(), "sound");
        Assert.AreEqual(2, snapshot.ResourceReferences.Count);
        CollectionAssert.AreEqual(
            new[] { @".\sound.wav", "sound.ogg" },
            snapshot.ResourceReferences.Select(reference => reference.RawPath).ToArray());
    }

    /// <summary>
    /// 保証：導入推定に捕捉済みの定義リソースを明示した場合はその入力を使い、対象譜面から再捕捉して別内容へ変えない。
    /// </summary>
    [TestMethod]
    public void PackageInstallEstimationSnapshotBuilder_UsesPrecomputedDefinedResources()
    {
        var targetEntry = PackageChartEntry.FromChart((CreateBmsFile("C:\\Pending\\target.bms", ["target.wav"], [])));
        var precomputedResources = ChartResourceSnapshot.CreateAggregate([
            (CreateBmsFile("C:\\Pending\\precomputed.bms", ["precomputed.wav"], []))
        ]);

        PackageInstallEstimationSnapshot snapshot = PackageInstallEstimationSnapshotBuilder.Build(
            ChartPackage.FromChartEntries([targetEntry]),
            [targetEntry],
            PackageInstallSurfaceSnapshot.Empty,
            sourceSurfaceCacheHit: false,
            definedResources: precomputedResources);

        Assert.AreSame(precomputedResources, snapshot.DefinedResources);
        CollectionAssert.Contains(snapshot.DefinedResources.AudioRelativePaths.ToArray(), "precomputed");
        CollectionAssert.DoesNotContain(snapshot.DefinedResources.AudioRelativePaths.ToArray(), "target");
    }

    /// <summary>
    /// 保証：未取得リソースは単体・集約で失敗させ、取得済みの空集合だけを正常な零件として扱う。
    /// </summary>
    [TestMethod]
    public void Create_UnacquiredResourcesFailAndSuccessfulEmptyResourcesRemainEmpty()
    {
        ChartFile owner = (ChartTestValues.Empty() with { Path = @"C:\Missing\chart.bms" });
        ChartFile unacquired = (owner);
        Assert.IsNull(unacquired.Resources);
        Assert.ThrowsExactly<InvalidOperationException>(() => ChartResourceSnapshot.Create(unacquired));
        Assert.ThrowsExactly<InvalidOperationException>(() => ChartResourceSnapshot.CreateAggregate([unacquired]));
        owner = owner with { Resources = [] };
        ChartFile acquired = (owner);
        Assert.IsNotNull(acquired.Resources);
        Assert.AreEqual(0, ChartResourceSnapshot.Create(acquired).TotalReferenceCount);
        ChartFile omitted = owner with { Resources = null };
        Assert.ThrowsExactly<InvalidOperationException>(() => ChartResourceSnapshot.Create(omitted));
    }

    /// <summary>
    /// 保証：譜面削除後も取得済みreferenceをコピー・パッケージへ保持し、健全性とLR2互換性を原文・任意画像・親参照に基づいて判定できる。
    /// </summary>
    /// <remarks>実ファイルから原文を取得して削除した後、投影・パッケージ・保守・互換評価の接続を確認する。</remarks>
    [TestMethod]
    public void AcquiredResourcesRemainSharedAcrossOwnerlessCopiesAfterChartDeletion()
    {
        string directory = Path.Combine(CaseWorkspace.RootDirectory, nameof(ChartResourceSnapshotTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "chart.bms");
            File.WriteAllText(path, "#WAV01 .\\audio\\foo.v2.flac\n#00101:01\n#WAV02 audio/foo.v2.ogg\n#00101:02\n#BMP01 mystery.xyz\n#00104:01\n#BMP02 .png\n#00104:02\n#WAV03 ..\\base\\hit.wav\n#00101:03\n#BANNER .\\banner.jpeg\n#BACKBMP ..\\back.png\n#STAGEFILE stage.png\n");
            ChartFile owner = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
            ChartFile chart = (owner);
            ChartFile detached = ChartFileProjection.ToImmutableSnapshot(chart);
            File.Delete(path);
            owner = owner with { Resources = [] };
            owner = owner with { Banner = "different.png" };
            var entry = PackageChartEntry.FromChart(detached);
            ChartFile copy = ChartFileProjection.WithWarnings(entry.Chart, []);
            foreach (ChartFile result in new[] { detached, entry.Chart, copy })
            {
                Assert.IsNull(result.Token);
                Assert.AreSame(chart.Resources, result.Resources);
                Assert.AreEqual(8, result.Resources.Count);
                ChartResourceReference audio = result.Resources[0];
                Assert.AreEqual(@".\audio\foo.v2.flac", audio.RawPath);
                Assert.AreEqual(@"audio\foo.v2.wav", audio.NormalizedPath);
                Assert.AreEqual(@"audio\foo.v2", audio.LookupKey);
                Assert.AreEqual(ChartResourceUsage.Normal, audio.Usage);
                Assert.AreEqual(ChartResourcePathNormalizationStatus.Valid, audio.Status);
                Assert.AreEqual("banner.png", result.Resources.Single(reference => reference.Usage == ChartResourceUsage.Banner).NormalizedPath);
                Assert.AreEqual(".\\banner.jpeg", result.Resources.Single(reference => reference.Usage == ChartResourceUsage.Banner).RawPath);
                var index = ChartResourceSnapshot.Create(result);
                Assert.AreEqual(2, index.AudioReferenceCount);
                Assert.AreEqual(2, index.ResourceReferences.Count(reference => reference.Classification == ChartResourceClassification.Unmatchable));
                Assert.AreEqual(8, index.ResourceReferences.Count);
                CollectionAssert.AreEqual(chart.Resources.ToArray(), index.ResourceReferences.ToArray());
                CollectionAssert.AreEqual(chart.Resources.ToArray(), ChartResourceSnapshot.CreateAggregate([result]).ResourceReferences.ToArray());
                ResourceHealthMaintenanceSnapshot health = BmsLibraryMaintenanceService.BuildResourceHealthSnapshot(result);
                Assert.AreEqual(2, health.WavFilesDefined);
                Assert.AreEqual(0, health.WavFilesExisting);
                Assert.IsTrue(health.IsInformationChecked);
                Assert.AreEqual(true, health.StagefileDefined);
                Assert.AreEqual(true, health.BannerDefined);
                Assert.AreEqual(true, health.BackbmpDefined);
                Assert.AreEqual(false, health.StagefileExisting);
                Assert.AreEqual(false, health.BannerExisting);
                Assert.AreEqual(false, health.BackbmpExisting);
                Lr2ResourceReferenceEvaluation compatibility = Lr2CompatibilityEvaluator.EvaluateResourceReferences(result);
                Assert.IsTrue(compatibility.HasParentTraversal);
                Assert.AreEqual(@"audio\foo.v2.flac".Length, compatibility.MaxRelativeCp932Bytes);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// 保証：BMS・bmsonの基本・一覧・一時状態・パッケージ・保存対象へのコピーは元の取得済み原文を保持し、未取得を空集合へ変換しない。
    /// </summary>
    [TestMethod]
    public void ChartCopiesPreserveSourceResourcesAndUnacquiredState()
    {
        ImmutableList<ChartResourceReference> resources =
        [
            ChartResourceReference.Parse(@".\audio\foo.v2.flac", ChartResourceKind.Audio),
            ChartResourceReference.Parse(@"..\base\sound.wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse("mystery.xyz", ChartResourceKind.Unknown),
            ChartResourceReference.Parse(".wav", ChartResourceKind.Audio),
            ChartResourceReference.Parse(@".\banner.jpeg", ChartResourceKind.Image, ChartResourceUsage.Banner),
            ChartResourceReference.Parse("stage.png", ChartResourceKind.Image, ChartResourceUsage.Stagefile),
            ChartResourceReference.Parse(@"..\back.png", ChartResourceKind.Image, ChartResourceUsage.Backbmp)
        ];
        ChartFile bmsOwner = (ChartTestValues.Empty() with { Path = @"C:\Missing\source.bms", Md5 = new string('a', 32), RawTitle = "before", Resources = resources });
        ChartFile bmsonOwner = ChartTestValues.Empty(ChartFileKind.Bmson) with { Path = @"C:\Missing\source.bmson", Md5 = new string('b', 32), RawTitle = "before", Resources = resources };
        ChartFile[] sources = [(bmsOwner), (bmsonOwner)];
        ChartFile[] unacquiredSources =
        [
            bmsOwner with { Resources = null },
            bmsonOwner with { Resources = null }
        ];
        foreach (ChartFile source in sources)
        {
            ChartFile[] copies =
            [
                ChartFileProjection.CaptureBasicSnapshot(source),
                ChartFileProjection.CaptureBasicSnapshotWithTransientState(source, ChartFileTransientState.Empty),
                ChartFileProjection.CaptureListSnapshot(source),
                PackageChartEntry.FromChart(source).Chart,
                ChartStorageTargetSet.FromCharts([source]).Charts.Single()
            ];
            foreach (ChartFile copy in copies)
            {
                Assert.AreEqual("before", copy.RawTitle);
                Assert.AreSame(resources, copy.Resources);
                CollectionAssert.AreEqual(resources.ToArray(), ChartResourceSnapshot.Create(copy).ResourceReferences.ToArray());
                Assert.AreEqual(@"audio\foo.v2", copy.Resources[0].LookupKey);
                Assert.AreEqual(2, ChartResourceSnapshot.Create(copy).ResourceReferences.Count(reference => reference.Classification == ChartResourceClassification.Unmatchable));
            }
        }
        foreach (ChartFile source in unacquiredSources)
        {
            foreach (ChartFile copy in new[]
            {
                ChartFileProjection.CaptureBasicSnapshot(source),
                ChartFileProjection.CaptureBasicSnapshotWithTransientState(source, ChartFileTransientState.Empty),
                ChartFileProjection.CaptureListSnapshot(source),
                PackageChartEntry.FromChart(source).Chart,
                ChartStorageTargetSet.FromCharts([source]).Charts.Single()
            })
            {
                Assert.IsNull(copy.Resources);
                Assert.ThrowsExactly<InvalidOperationException>(() => ChartResourceSnapshot.Create(copy));
            }
        }
    }

    private static ChartFile CreateBmsFile(string path, IEnumerable<string> wavFiles, IEnumerable<string> bgaFiles)
    {
        return ChartTestValues.Empty() with
        {
            Path = path,
            Resources = TestChartResources.Create(wavFiles, bgaFiles)
        };
    }
}
