using System.Text;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.LR2;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class Lr2CompatibilityGoldenTests
{
    /// <summary>末尾区切りを一つにし、大小文字・日本語・既知相対表記・空親の意味を独立固定値で維持します。参照計算も固定値で照合します。</summary>
    [TestMethod]
    [DataRow(@"D:\", "ac06268")]
    [DataRow(@"D:\\", "ac06268")]
    [DataRow(@"C:\Library", "d04e1bd9")]
    [DataRow(@"C:\Library\", "d04e1bd9")]
    [DataRow(@"\\server\share\", "fcdbcd31")]
    [DataRow(@"D:\BMS\あいう\", "51aa0c67")]
    [DataRow(@"D:\BMS\表ソ\", "e2ffc2f3")]
    [DataRow(@"LR2files\CustomFolder\RANDOM\", "757007d0")]
    [DataRow(null, "57d700a7")]
    [DataRow("", "57d700a7")]
    public void DirectoryHashMatchesStoredPathGoldenValues(string? directory, string expected)
    {
        Assert.AreEqual(expected, Lr2SongFolderParentNormalizer.ComputeDirectoryHash(directory));
        // 参照側の入力は保存形式の固定文字列です。製品の末尾補正は使いません。
        string stored = directory == @"D:\\" ? @"D:\" : directory == @"C:\Library" ? @"C:\Library\" : directory ?? @"\";
        if (stored == "") { stored = @"\"; }
        Assert.AreEqual(expected, Lr2StoredPathReference.Compute(stored));
    }

    /// <summary>
    /// LR2のROOT親識別子を独立した互換値と照合し、ルート行を別階層へ接続する変更を検出する。
    /// </summary>
    [TestMethod]
    public void RootParentHashMatchesLr2RootSentinel()
    {
        Assert.AreEqual("e2977170", Lr2SongFolderParentNormalizer.RootParentHash);
        Assert.AreEqual("e2977170", Lr2SongFolderParentNormalizer.ComputeRootHash());
        Assert.AreEqual("e2977170", Lr2StoredPathReference.Compute("ROOT"));
        Assert.AreNotEqual(Lr2SongFolderParentNormalizer.ComputeDirectoryHash(@"C:\Library"), Lr2SongFolderParentNormalizer.ComputeDirectoryHash(@"c:\Library"));
    }

    /// <summary>
    /// CP932のROOT文字列に対する既知CRCを照合し、LR2と異なるCRC計算への退行を検出する。
    /// </summary>
    [TestMethod]
    public void Lr2Crc32MatchesRootTextGoldenValue()
    {
        byte[] bytes = System.Text.Encoding.GetEncoding("shift_jis").GetBytes("ROOT");

        Assert.AreEqual("206114ef", LR2CRC32.Compute(bytes).ToString("x"));
    }

    /// <summary>
    /// 通常階層・ドライブ直下・UNC・日本語パスのフォルダと親CRCを独立値で照合し、パス別の互換誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(@"D:\BMS\Pack\Song\chart.bms", "f002e300", "a777506c")]
    [DataRow(@"D:\root.bms", "ac06268", "57d700a7")]
    [DataRow(@"\\server\share\Pack\chart.bms", "34521cee", "fcdbcd31")]
    [DataRow(@"D:\BMS\あいう\chart.bms", "51aa0c67", "8c132896")]
    public void FolderParentHashesMatchLr2DirectoryGoldenValues(string chartPath, string expectedFolder, string expectedParent)
    {
        bool success = Lr2SongFolderParentNormalizer.TryComputeExpectedHashes(chartPath, out string folder, out string parent);

        Assert.IsTrue(success);
        Assert.AreEqual(expectedFolder, folder);
        Assert.AreEqual(expectedParent, parent);
    }

    /// <summary>
    /// CP932へ表現できない譜面パスからCRCを作らず、誤ったフォルダ・親識別子を返すことを防ぐ。
    /// </summary>
    [TestMethod]
    public void FolderParentHashRejectsCp932UnsupportedPath()
    {
        bool success = Lr2SongFolderParentNormalizer.TryComputeExpectedHashes(
            @"D:\BMS\emoji_😀\chart.bms",
            out string folder,
            out string parent);

        Assert.IsFalse(success);
        Assert.IsNull(folder);
        Assert.IsNull(parent);
    }

    /// <summary>
    /// 未対応パスへ残った旧フォルダ・親CRCを消し、互換警告も成立して無効な階層参照の温存を検出する。
    /// </summary>
    [TestMethod]
    public void UnsupportedPathClearsFolderParentAndMarksWarning()
    {

        ChartFile file = ChartTestValues.Empty() with
        {
            Path = @"D:\BMS\emoji_😀\chart.bms",
            Folder = "f002e300"
        };

        var row = new BeMusicSeeker.Models.LR2.LR2SongDB.song { path = file.Path, folder = file.Folder, parent = "stale-parent" };
        bool changed = Lr2SongFolderParentNormalizer.ApplyIfMissingOrInvalid(row);

        Assert.IsTrue(changed);
        Assert.IsNull(row.folder);
        Assert.IsNull(row.parent);
        Assert.IsTrue(Lr2CompatibilityEvaluator.EvaluateChartPath(file.Path).WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.PathEncodingUnsupported));
    }

    /// <summary>
    /// 通常パスを警告なしと判定し既知フォルダ・親CRCを返して、評価窓口での互換値の取り違えを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorMatchesExistingFolderParentHashes()
    {
        const string chartPath = @"D:\BMS\Pack\Song\chart.bms";

        Lr2ChartPathEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateChartPath(chartPath);

        Assert.AreEqual(Lr2CompatibilityWarningFlags.None, evaluation.WarningFlags);
        Assert.IsTrue(evaluation.CanComputeFolderParent);
        Assert.AreEqual("f002e300", evaluation.FolderHash);
        Assert.AreEqual("a777506c", evaluation.ParentHash);
    }

    /// <summary>
    /// 絵文字を含むパスを未対応と通知し、計算可能なCRCがあると誤報することを防ぐ。
    /// </summary>
    [TestMethod]
    public void EvaluatorFlagsCp932UnsupportedPath()
    {
        Lr2ChartPathEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateChartPath(@"D:\BMS\emoji_😀\chart.bms");

        Assert.IsTrue(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.PathEncodingUnsupported));
        Assert.IsFalse(evaluation.CanComputeFolderParent);
        Assert.IsNull(evaluation.FolderHash);
        Assert.IsNull(evaluation.ParentHash);
    }

    /// <summary>
    /// 譜面パスの259バイトを許容し260バイトを警告して、LR2の長さ境界のずれを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorFlagsChartPathByteBoundary()
    {
        Lr2ChartPathEvaluation max = Lr2CompatibilityEvaluator.EvaluateChartPath(BuildAsciiChartPath(259));
        Lr2ChartPathEvaluation tooLong = Lr2CompatibilityEvaluator.EvaluateChartPath(BuildAsciiChartPath(260));

        Assert.IsFalse(max.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.PathTooLong));
        Assert.IsTrue(tooLong.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.PathTooLong));
    }

    /// <summary>
    /// CP932で表現できる短い登録ルートを許容し、互換ルートを不必要に拒否する退行を検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorAcceptsLegacyCompatibleRootPath()
    {
        Assert.IsTrue(Lr2CompatibilityEvaluator.IsLegacyRootPathCompatible(@"D:\BMS"));
    }

    /// <summary>
    /// 長すぎるルート・未対応文字・GLOBALROOT指定を拒否し、LR2が扱えないルートを互換と誤判定することを防ぐ。
    /// </summary>
    [TestMethod]
    public void EvaluatorRejectsLegacyIncompatibleRootPath()
    {
        string tooLongRoot = @"D:\" + new string('a', Lr2CompatibilityEvaluator.MaxLegacyPathBytes);

        Assert.IsFalse(Lr2CompatibilityEvaluator.IsLegacyRootPathCompatible(tooLongRoot));
        Assert.IsFalse(Lr2CompatibilityEvaluator.IsLegacyRootPathCompatible(@"D:\BMS\emoji_😀"));
        Assert.IsFalse(Lr2CompatibilityEvaluator.IsLegacyRootPathCompatible(@"\\?\GLOBALROOT\Device\HarddiskVolume1\BMS"));
    }

    /// <summary>
    /// 音声参照の元拡張子を含むCP932長さを記録し、検索用キーの長さへ置き換える誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorUsesRawResourcePathWithExtensionForByteFacts()
    {
        ChartFile file = CreateBmsFileWithResource(
            @"D:\BMS\Pack\Song\chart.bms",
            ChartResourceReference.Parse("4.org1_1.wav", ChartResourceKind.Audio));
        var snapshot = ChartResourceSnapshot.Create(CreateChart(file));

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.AreEqual(Lr2CompatibilityWarningFlags.None, evaluation.WarningFlags);
        Assert.AreEqual(StrictShiftJisByteCount("4.org1_1.wav"), evaluation.MaxRelativeCp932Bytes);
        Assert.IsFalse(evaluation.HasParentTraversal);
    }

    /// <summary>
    /// 通常参照と親参照を混ぜても親参照の長さと有無を記録し、親参照を落とす誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorIncludesParentTraversalResourcePathInByteFacts()
    {
        const string chartPath = @"D:\BMS\Pack\Song\chart.bms";
        const string parentTraversalPath = @"..\Shared\hit.wav";
        ChartFile file = CreateBmsFileWithResource(chartPath, ChartResourceReference.Parse("sound.wav", ChartResourceKind.Audio));
        file = ParseCp932(chartPath, "#WAV01 sound.wav\n#WAV02 " + parentTraversalPath + "\n#00111:0102\n");
        var snapshot = ChartResourceSnapshot.Create(CreateChart(file));

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.AreEqual(Lr2CompatibilityWarningFlags.None, evaluation.WarningFlags);
        Assert.AreEqual(StrictShiftJisByteCount(parentTraversalPath), evaluation.MaxRelativeCp932Bytes);
        Assert.IsTrue(evaluation.HasParentTraversal);
    }

    /// <summary>
    /// BMSの参照一覧から親参照と長さを捕捉し、一覧から共通入力へ渡す経路での情報欠落を検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorDetectsParentTraversalFromRawBmsResourceLists()
    {
        const string parentTraversalPath = @"..\Shared\hit.wav";
        ChartFile file = ParseCp932(@"D:\BMS\Pack\Song\chart.bms", "#WAV01 " + parentTraversalPath + "\n#00111:01\n");

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.AreEqual(Lr2CompatibilityWarningFlags.None, evaluation.WarningFlags);
        Assert.AreEqual(StrictShiftJisByteCount(parentTraversalPath), evaluation.MaxRelativeCp932Bytes);
        Assert.IsTrue(evaluation.HasParentTraversal);
    }

    /// <summary>
    /// 親参照を解決したパスが長すぎる場合に長さ警告を出し、相対文字列だけで安全と判定する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorFlagsParentTraversalResolvedPathLength()
    {
        string chartPath = BuildAsciiChartPathWithDirectorySegment(242);
        const string parentTraversalPath = @"..\Shared\hit.wav";
        ChartFile file = CreateBmsFileWithResource(chartPath, ChartResourceReference.Parse("sound.wav", ChartResourceKind.Audio));
        file = ParseCp932(chartPath, "#WAV01 sound.wav\n#WAV02 " + parentTraversalPath + "\n#00111:0102\n");
        var snapshot = ChartResourceSnapshot.Create(CreateChart(file));

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.IsTrue(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.IsTrue(evaluation.HasParentTraversal);
    }

    /// <summary>区切り後の全角空白を含む名前を、そのままバイト長と親参照の判定に使います。</summary>
    [TestMethod]
    public void EvaluatorKeepsIdeographicSpaceInResourceNames()
    {
        const string path = @"D:\BMS\Pack\Song\chart.bms";
        Lr2ResourceReferenceEvaluation name = Lr2CompatibilityEvaluator.EvaluateResourceReferences(
            ParseCp932(path, "#WAV01 \u3000foo.wav\r\n#00111:01\r\n"));
        Lr2ResourceReferenceEvaluation folder = Lr2CompatibilityEvaluator.EvaluateResourceReferences(
            ParseCp932(path, "#WAV01 \u3000..\\foo.wav\r\n#00111:01\r\n"));

        Assert.AreEqual(9, name.MaxRelativeCp932Bytes);
        Assert.IsFalse(folder.HasParentTraversal);
    }

    /// <summary>
    /// 実bytesの復号不能な音声定義を警告し、復号不能な原文へバイト長を付ける誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorFlagsCp932DecodeFailureWithoutRelativeByteCount()
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes("#WAV01 sound/"), 0x81, .. Encoding.ASCII.GetBytes("\r\n#00111:01\r\n")];
        ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.CreateSnapshot(@"D:\BMS\Pack\Song\chart.bms", bytes, DateTime.UnixEpoch));
        var snapshot = ChartResourceSnapshot.Create(CreateChart(file));

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.IsTrue(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported));
        Assert.IsNull(evaluation.MaxRelativeCp932Bytes);
    }

    /// <summary>
    /// 復号不能参照を個別・集約入力で保持し、他の長い参照の評価も続けて最初の不正参照で診断を打ち切る誤りを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorFlagsCp932DecodeUnsupportedResourceAndContinuesLengthEvaluation()
    {
        string longRawPath = new string('a', 260) + ".wav";
        byte[] bytes = Encoding.UTF8.GetBytes("#WAV01 sound😀.wav\r\n#00101:01\r\n#WAV02 " + longRawPath + "\r\n");
        var snapshot = new ChartFileSnapshot(
            @"D:\BMS\Pack\Song\chart.bms",
            bytes,
            DateTime.UtcNow,
            "0123456789abcdef0123456789abcdef",
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        BmsEncodingDetectionResult detectionResult = BmsEncodingDetector.Detect((snapshot).Bytes);
        ChartFile file = BmsChartFileParser.ParseSnapshot(snapshot, detectionResult);
        var resources = ChartResourceSnapshot.Create(CreateChart(file));
        var aggregate = ChartResourceSnapshot.CreateAggregate([CreateChart(file)]);

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.IsTrue(file.Resources.All(reference => reference.Status != ChartResourcePathNormalizationStatus.MalformedSyntax));
        foreach (ChartResourceSnapshot resourceSnapshot in new[] { resources, aggregate })
        {
            Assert.AreEqual(1, resourceSnapshot.AudioReferenceCount);
            Assert.IsFalse(resourceSnapshot.HasUnsupportedParentTraversalReference);
        }
        Assert.IsTrue(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported));
        Assert.IsTrue(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.AreEqual(StrictShiftJisByteCount(longRawPath), evaluation.MaxRelativeCp932Bytes);
    }

    /// <summary>
    /// 同じ検索キーへ正規化される参照を保持し、正規化後の短いパスに長さ判定を揃えて冗長な相対指定による誤警告を検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorUsesAllRawResourceReferencesEvenWhenLookupKeyIsDuplicate()
    {
        string longRawPath = string.Concat(Enumerable.Repeat(@".\", 130)) + "sound.wav";
        ChartFile file = ParseCp932(@"D:\BMS\Pack\Song\chart.bms", "#WAV01 .\\sound.wav\n#WAV02 " + longRawPath + "\n#00111:0102\n");
        var snapshot = ChartResourceSnapshot.Create(CreateChart(file));

        Lr2ResourceReferenceEvaluation evaluation = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);

        Assert.AreEqual(1, snapshot.AudioReferenceCount);
        Assert.AreEqual(2, snapshot.ResourceReferences.Count);
        Assert.IsFalse(evaluation.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.AreEqual(StrictShiftJisByteCount("sound.wav"), evaluation.MaxRelativeCp932Bytes);
    }

    /// <summary>
    /// リソース未取得の移動後でも既存の親参照・長さ・符号化警告を保持し、再取得前に保存診断を失うことを防ぐ。
    /// </summary>
    [TestMethod]
    public void RelocatedParentTraversalFactsArePreservedWithoutAcquiredResources()
    {
        ResourceHealthMaintenanceSnapshot info = MaintenanceStorageMapping.ToCommon(new LR2SongDBExtended.maintenance
        {
            lr2_warning_flags = (int)(Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported
                | Lr2CompatibilityWarningFlags.ResourcePathTooLong),
            lr2_resource_max_relative_cp932_bytes = 120,
            lr2_resource_has_parent_traversal = true
        });

        info = Lr2CompatibilityEvaluator.RefreshRelocatedMaintenanceFacts(
            info,
            @"D:\BMS\Moved\chart.bms");

        var flags = (Lr2CompatibilityWarningFlags)info.Lr2WarningFlags.GetValueOrDefault();
        Assert.IsTrue(flags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported));
        Assert.IsTrue(flags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.AreEqual(120, info.Lr2ResourceMaxRelativeCp932Bytes);
        Assert.IsTrue(info.Lr2ResourceHasParentTraversal.GetValueOrDefault());
    }

    /// <summary>
    /// 音声flacと画像jpegの元拡張子を259・260バイト境界に含め、検索用拡張子への置換で警告境界が変わる誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(".flac", 259, false)]
    [DataRow(".flac", 260, true)]
    [DataRow(".jpeg", 259, false)]
    [DataRow(".jpeg", 260, true)]
    public void EvaluatorCountsOriginalExtensionAtCp932Boundary(string extension, int resolvedBytes, bool tooLong)
    {
        string raw = "resource" + extension;
        string path = BuildAsciiChartPathWithDirectorySegment(resolvedBytes - 4 - raw.Length);
        var reference = ChartResourceReference.Parse(raw, extension == ".flac" ? ChartResourceKind.Audio : ChartResourceKind.Unknown);
        var index = ChartResourceSnapshot.Create(TestChartResources.Create(
            extension == ".flac" ? [raw] : [], extension == ".jpeg" ? [raw] : []));
        Lr2ResourceReferenceEvaluation result = Lr2CompatibilityEvaluator.EvaluateResourceReferences(ParseCp932(path, (extension == ".flac" ? "#WAV01 " : "#BMP01 ") + raw + "\n"));
        Assert.AreEqual(raw.Length, result.MaxRelativeCp932Bytes);
        Assert.AreEqual(tooLong, result.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.AreEqual(raw, reference.RawPath);
        Assert.AreEqual(extension == ".flac" ? "resource.wav" : "resource.png", reference.NormalizedPath);
    }

    /// <summary>
    /// BMS・bmsonの空参照は長い親フォルダでも無警告とし、検索キーが空でも非空の.wav参照は長さ評価して両者の混同を防ぐ。
    /// </summary>
    [TestMethod]
    public void EvaluatorIgnoresTrulyEmptyPathsAtCp932DirectoryBoundary()
    {
        string path = BuildAsciiChartPathWithDirectorySegment(256);
        string directory = System.IO.Path.GetDirectoryName(path)
            ?? throw new AssertFailedException("長さ境界の入力には親フォルダが必要です。");
        Assert.AreEqual(259, StrictShiftJisByteCount(directory));
        ChartFileSnapshot bmsSnapshot = ChartFileContentReader.CreateSnapshot(path,
            Encoding.UTF8.GetBytes("#WAV01 \r\n#00101:01\r\n#WAV02 \t \r\n#00101:02\r\n#WAV03 \r\n#00101:03\r\n#BMP01 \t\r\n#00104:01\r\n#STAGEFILE \r\n#BACKBMP \t\r\n#BANNER \t \r\n"), DateTime.UnixEpoch);
        ChartFileSnapshot bmsonSnapshot = ChartFileContentReader.CreateSnapshot(System.IO.Path.ChangeExtension(path, ".bmson"),
            Encoding.UTF8.GetBytes("{\"info\":{\"title\":\"Empty\",\"banner_image\":\"\",\"back_image\":\" \\t \",\"eyecatch_image\":\"\",\"preview_music\":\"\"},\"sound_channels\":[{\"name\":\"\",\"notes\":[{\"x\":1,\"y\":0}]},{\"name\":\" \\t \",\"notes\":[{\"x\":1,\"y\":0}]}],\"bga\":{\"bga_header\":[{\"id\":1,\"name\":\"\"}],\"bga_events\":[{\"id\":1,\"y\":0}]}}"), DateTime.UnixEpoch);
        ChartFile[] charts =
        [
            (BmsChartFileParser.ParseSnapshot(bmsSnapshot)),
            (BmsonChartFileParser.ParseSnapshot(bmsonSnapshot))
        ];
        foreach (ChartFile chart in charts)
        {
            // 空原文が残る場合も通常要求へ含めません。省略された任意画像も既知0件です。
            Assert.IsTrue(chart.Resources.All(reference => reference.Status == ChartResourcePathNormalizationStatus.Empty));
            Assert.IsTrue(chart.Resources.All(reference => string.IsNullOrWhiteSpace(reference.RawPath)));
            var snapshot = ChartResourceSnapshot.Create(chart);
            Lr2ResourceReferenceEvaluation empty = Lr2CompatibilityEvaluator.EvaluateResourceReferences(chart);

            Assert.AreEqual(0, snapshot.TotalReferenceCount);
            Assert.AreEqual(Lr2CompatibilityWarningFlags.None, empty.WarningFlags);
            Assert.IsNull(empty.MaxRelativeCp932Bytes);
            Assert.IsFalse(empty.HasParentTraversal);


        }
    }

    /// <summary>
    /// 通常要求が0でも、対象外の先頭画像・後続画像の復号不能と親参照・未使用の名前なし親参照を全原文から評価し、復号不能後の長さと親参照の取り落としを検出する。
    /// </summary>
    [TestMethod]
    public void EvaluatorIncludesExcludedDefinitionsAndContinuesAfterCp932DecodeFailure()
    {
        byte[] bytes = [.. Encoding.ASCII.GetBytes("#WAV01 "), 0x81, .. Encoding.ASCII.GetBytes("\r\n#WAV02 .wav\r\n#BMP01 " + new string('a', 260) + ".xyz\r\n#STAGEFILE .png\r\n#STAGEFILE ../image"), 0x81, 0x30,
            .. Encoding.ASCII.GetBytes(".png\r\n#WAV03 ../.wav\r\n")];
        ChartFile file = BmsChartFileParser.ParseSnapshot(ChartFileContentReader.CreateSnapshot(@"D:\BMS\chart.bms", bytes, DateTime.UnixEpoch));
        Lr2ResourceReferenceEvaluation result = Lr2CompatibilityEvaluator.EvaluateResourceReferences(file);
        Assert.AreEqual(0, ChartResourceSnapshot.Create(file).TotalReferenceCount);
        Assert.AreEqual(264, result.MaxRelativeCp932Bytes);
        Assert.IsTrue(result.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathEncodingUnsupported));
        Assert.IsTrue(result.WarningFlags.HasFlag(Lr2CompatibilityWarningFlags.ResourcePathTooLong));
        Assert.IsTrue(result.HasParentTraversal);
    }

    private static int StrictShiftJisByteCount(string value)
    {
        return Encoding.GetEncoding(
            "shift_jis",
            EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback)
            .GetByteCount(value);
    }

    private static string BuildAsciiChartPath(int byteCount)
    {
        const string prefix = @"D:\";
        const string suffix = ".bms";
        return prefix + new string('a', byteCount - prefix.Length - suffix.Length) + suffix;
    }

    private static string BuildAsciiChartPathWithDirectorySegment(int directoryNameByteCount)
    {
        return @"D:\" + new string('a', directoryNameByteCount) + @"\chart.bms";
    }

    private static ChartFile CreateBmsFileWithResource(string path, ChartResourceReference reference)
    {
        return ParseCp932(path, "#WAV01 " + reference.RawPath + "\n#00111:01\n");
    }

    private static ChartFile ParseCp932(string path, string text)
        => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.CreateSnapshot(path, Encoding.GetEncoding(932).GetBytes(text), DateTime.UnixEpoch));

    private static ChartFile CreateChart(ChartFile file) => file;
}
