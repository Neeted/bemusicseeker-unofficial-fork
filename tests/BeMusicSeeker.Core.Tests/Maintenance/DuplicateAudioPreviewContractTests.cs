using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Core.Library")]
public sealed class DuplicateAudioPreviewContractTests
{
    /// <summary>同じ名前で3フォルダが競合しても、直前までの勝者を使い、検査対象で両形式がある名前だけを仮想削除する。元ファイルは変えない。</summary>
    [TestMethod]
    public void ProjectionAccumulatesWinnersAndHidesOnlyInspectedPairs()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), first = workspace.GetPath("src1"), last = workspace.GetPath("src2");
        var time = new DateTime(2024, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        string keepWav = Write(keep, "sub/hit.wav", [1, 1], time);
        string earlyWav = Write(first, "sub/hit.wav", [2, 2, 2], time.AddMinutes(1));
        string lateWav = Write(last, "sub/hit.wav", [3, 3, 3], time.AddMinutes(1).AddSeconds(1));
        string ogg = Write(last, "sub/hit.ogg", [4, 4], time);
        string solo = Write(first, "solo.wav", [5], time);
        string uninspected = Write(first, "other.ogg", [6], time);
        Write(keep, "other.wav", [7], time);
        var target = new DuplicateAudioInspectionTarget("test", keep, [first, last], [], [@"sub\hit", "solo"], [], true);
        string projectedWav = Path.Combine(keep, "sub", "hit.wav");
        string projectedOgg = Path.Combine(keep, "sub", "hit.ogg");

        foreach (bool smart in new[] { false, true })
        {
            var projection = DuplicateAudioPreviewPlacement.Capture(target, smart, keepProtectedByRenaming: false, CancellationToken.None);
            Assert.AreEqual(smart ? earlyWav : lateWav, projection.Resolve(projectedWav, keepWav: true));
            Assert.AreEqual(ogg, projection.Resolve(projectedOgg, keepWav: false));
            Assert.ThrowsExactly<FileNotFoundException>(() => projection.Resolve(projectedWav, keepWav: false));
            Assert.ThrowsExactly<FileNotFoundException>(() => projection.Resolve(projectedOgg, keepWav: true));
            Assert.ThrowsExactly<FileNotFoundException>(() => projection.Resolve(earlyWav, keepWav: true), "元の移動元へ戻らない。");
            Assert.AreEqual(solo, projection.Resolve(Path.Combine(keep, "solo.wav"), keepWav: false));
            Assert.AreEqual(uninspected, projection.Resolve(Path.Combine(keep, "other.ogg"), keepWav: true));
            Assert.AreEqual(Path.Combine(keep, "sub"), projection.GetChartBase(Path.Combine(first, "sub", "chart.bms")));
        }

        Assert.IsFalse(File.Exists(projectedOgg));
        CollectionAssert.AreEqual(new byte[] { 1, 1 }, File.ReadAllBytes(keepWav));
        CollectionAssert.AreEqual(new byte[] { 2, 2, 2 }, File.ReadAllBytes(earlyWav));
        CollectionAssert.AreEqual(new byte[] { 3, 3, 3 }, File.ReadAllBytes(lateWav));
        CollectionAssert.AreEqual(new byte[] { 4, 4 }, File.ReadAllBytes(ogg));
    }

    /// <summary>単一フォルダの実在する両形式だけを切り替え、別フォルダや未検査名を消さず、型が変わった複数フォルダは比較しない。</summary>
    [TestMethod]
    public void SingleFolderUsesLiveExistenceAndMultiFolderRejectsTypeConflict()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), other = workspace.GetPath("other");
        DateTime time = new(2024, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        string wav = Write(keep, "old.wav", [1], time);
        Directory.CreateDirectory(Path.Combine(keep, "old.ogg"));
        var target = new DuplicateAudioInspectionTarget("test", keep, [], [], ["old"], [], true);
        var projection = DuplicateAudioPreviewPlacement.Capture(target, false, false, CancellationToken.None);
        Assert.AreEqual(wav, projection.Resolve(wav, keepWav: false), "ディレクトリは『OGGが実在』ではない。");
        Write(other, "old.ogg", [2], time);
        DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() =>
            DuplicateAudioPreviewPlacement.Capture(target with { SourceFolders = [other] }, false, false, CancellationToken.None));
        Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, failure.Reason);
        Assert.IsTrue(Directory.Exists(Path.Combine(keep, "old.ogg")));
        Assert.IsTrue(File.Exists(wav));
    }

    /// <summary>保護設定は実際の衝突元名に既存のファイルを維持し、無関係な保護拡張子や既存の連番名を隠さない。</summary>
    [TestMethod]
    public void ProtectedRenameOnlyMakesTheIndeterminateAliasUnavailable()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), other = workspace.GetPath("other");
        DateTime time = new(2024, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        string original = Write(keep, "voice.txt", [1], time);
        string occupied = Write(keep, "voice(1).txt", [2], time);
        string incoming = Write(other, "voice.txt", [3, 4], time.AddMinutes(5));
        string unrelated = Write(other, "unique.bmx", [5], time);
        var target = new DuplicateAudioInspectionTarget("test", keep, [other], [], [], [], true);
        var projection = DuplicateAudioPreviewPlacement.Capture(target, true, true, CancellationToken.None);
        Assert.AreEqual(original, projection.Resolve(original, keepWav: true));
        Assert.AreEqual(occupied, projection.Resolve(occupied, keepWav: true));
        Assert.AreEqual(unrelated, projection.Resolve(Path.Combine(keep, "unique.bmx"), keepWav: false));
        string alias = Path.Combine(keep, "voice(2).txt");
        DuplicateAudioPreviewException unavailable = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() =>
            projection.Resolve(alias, keepWav: true));
        Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, unavailable.Reason);
        Assert.AreEqual(alias, unavailable.Detail);
        Assert.ThrowsExactly<FileNotFoundException>(() => projection.Resolve(Path.Combine(keep, "missing.txt"), keepWav: false));
        var withoutProtection = DuplicateAudioPreviewPlacement.Capture(target, true, false, CancellationToken.None);
        Assert.AreEqual(incoming, withoutProtection.Resolve(original, keepWav: true));
        CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(original));
        Assert.IsFalse(File.Exists(alias));
    }

    /// <summary>先行する所持譜面の採番先が後続ファイルの親になると整理を仮定しない。単なる同名譜面や移さない空フォルダは拒否しない。</summary>
    [TestMethod]
    public void LaterRequiredDirectoryCannotUseAnEarlierChartDestination()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), first = workspace.GetPath("first"), last = workspace.GetPath("last");
        DateTime now = DateTime.UtcNow;
        string kept = Write(keep, "song.bms", "#TITLE keep\n#BPM 120\n"u8.ToArray(), now);
        string incoming = Write(first, "song.bms", "#TITLE incoming\n#BPM 150\n"u8.ToArray(), now);
        ChartFile[] charts = [.. new[] { kept, incoming }.Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))];
        string allowed = Write(last, "song(1).bms/hit.wav", [3], now);
        Directory.CreateDirectory(Path.Combine(last, "song_.bms"));
        var target = new DuplicateAudioInspectionTarget("test", keep, [first, last], charts, [], [], true);
        var projection = DuplicateAudioPreviewPlacement.Capture(target, true, true, CancellationToken.None);
        Assert.AreEqual(allowed, projection.Resolve(Path.Combine(keep, "song(1).bms", "hit.wav"), keepWav: true));

        string hit = Write(last, "song_.bms/hit.wav", [7], now);
        DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => DuplicateAudioPreviewPlacement.Capture(target, true, true, CancellationToken.None));
        Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, failure.Reason);
        Assert.AreEqual(Path.Combine(keep, "song_.bms"), failure.Detail);
        CollectionAssert.AreEqual(new byte[] { 7 }, File.ReadAllBytes(hit));
        Assert.IsFalse(Directory.Exists(failure.Detail));
        Assert.IsFalse(File.Exists(failure.Detail));
    }

    /// <summary>同じ移動元の子階層で所持譜面だけが採番先を親にする場合は未投影とする。同梱素材もその親を使う場合は先に予約されるので投影できる。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SameSourceChartOnlyParentIsNotAnEarlyComponentReservation(bool hasComponent)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), source = workspace.GetPath("source");
        var time = new DateTime(2024, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        string kept = Write(keep, "song.bms", "#TITLE keep\n#BPM 120\n"u8.ToArray(), time);
        string incoming = Write(source, "song.bms", "#TITLE incoming\n#BPM 150\n"u8.ToArray(), time);
        string nested = Write(source, "song_.bms/another.bms", "#TITLE child\n#BPM 160\n"u8.ToArray(), time);
        static ChartFile Parse(string path) => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
        var target = new DuplicateAudioInspectionTarget("test", keep, [source], [Parse(kept), Parse(incoming)], [], [], true);
        ChartFile[] ownedInSource = [Parse(incoming), Parse(nested)];
        DuplicateAudioPreviewPlacement Capture() => DuplicateAudioPreviewPlacement.Capture(target, false, false,
            CancellationToken.None, _ => ownedInSource);

        string affected = Path.Combine(keep, "song_.bms");
        if (hasComponent)
        {
            string hit = Write(source, "song_.bms/hit.wav", [51], time);
            Assert.AreEqual(hit, Capture().Resolve(Path.Combine(affected, "hit.wav"), keepWav: true));
        }
        else
        {
            DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => Capture());
            Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, failure.Reason);
            Assert.AreEqual(affected, failure.Detail);
        }
        Assert.IsTrue(File.Exists(nested));
        Assert.IsFalse(File.Exists(affected));
        Assert.IsFalse(Directory.Exists(affected));
    }

    /// <summary>失敗した旧PCMの予約は次の準備にも残す。削除または不存在を確認したファイル分は、親フォルダの削除可否と分けて返す。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnconfirmedDiscardReservesCapacityAcrossPreparations(bool removedIndependently)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        var storage = new DuplicateAudioTemporaryStorage();
        var stereo = AudioChannelLayout.CreateStandard(2);
        var small = new AudioPcmFormat(48000, stereo, 32768);
        bool canRemove = false;
        try
        {
            FloatPcmFile incomplete;
            using (var temporary = new DuplicateAudioTemporaryWorkspace(() => session.Get("previous"),
                path => canRemove && session.IsManagedPath(path), _ => ulong.MaxValue, storage: storage))
            {
                using (Stream writer = temporary.Open(true, small, out incomplete)) { writer.WriteByte(42); }
                temporary.Discard(incomplete);
            }
            storage.RetryPending();
            Assert.IsTrue(File.Exists(incomplete.Path));

            using (var valid = new DuplicateAudioTemporaryWorkspace(() => session.Get("fits"),
                session.IsManagedPath, _ => ulong.MaxValue, storage: storage))
            using (Stream writer = valid.Open(true, small, out _)) { writer.WriteByte(51); }

            long remaining = DuplicateAudioTemporaryWorkspace.DiskPcmBudget - small.ByteCount;
            var large = new AudioPcmFormat(48000, stereo, remaining / (2 * sizeof(float)) + 16384);
            string blocked = workspace.GetPath("blocked-before-allocation");
            using var next = new DuplicateAudioTemporaryWorkspace(
                () => Directory.CreateDirectory(blocked).FullName, session.IsManagedPath, _ => 0, storage: storage);
            DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => next.Open(false, large, out _));
            Assert.AreEqual(DuplicateAudioPreviewFailure.TooLong, failure.Reason);
            Assert.AreEqual(DuplicateAudioPreview.FormatByteLimit(large.ByteCount, remaining), failure.Detail);
            Assert.IsFalse(Directory.Exists(blocked), "実ディスク容量の照会・確保に進まない。");

            if (removedIndependently) { File.Delete(incomplete.Path); }
            else { canRemove = true; }
            storage.RetryPending();
            Assert.IsFalse(File.Exists(incomplete.Path));
            // 上限を通過したら空き容量0で止めるので、実際には大容量を確保しない。
            using var reclaimed = new DuplicateAudioTemporaryWorkspace(() => session.Get("after"),
                session.IsManagedPath, _ => 0, storage: storage);
            failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => reclaimed.Open(false, large, out _));
            Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, failure.Reason);
            Assert.AreEqual(DuplicateAudioPreview.FormatByteLimit(large.ByteCount, 0), failure.Detail);
        }
        finally { await session.RemoveAllAsync(); }
    }

    /// <summary>曲の準備後に整理元を移しても、準備したPCMと空の専有子を回収し、次の準備の容量枠を戻す。元と隣の領域には触れない。</summary>
    [TestMethod]
    public async Task RetiredPcmIsReclaimedAfterSourceMoves()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        string moved = workspace.GetPath("source-moved");
        File.WriteAllBytes(Path.Combine(source, "kept.wav"), [12, 19]);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        await session.StartAsync(null);
        var storage = new DuplicateAudioTemporaryStorage();
        var stereo = AudioChannelLayout.CreateStandard(2);
        try
        {
            string neighbor = Path.Combine(session.Get("neighbor"), "a.pcm");
            File.WriteAllBytes(neighbor, [23, 42]);
            FloatPcmFile file;
            var target = new DuplicateAudioInspectionTarget("test", source, [], [], [], [], true);
            using (var temp = DuplicateAudioTemporaryWorkspace.ForManagedStorage(target, () => session.Resolution,
                check => session.Get("comparison", check), session.IsManagedPath, storage: storage))
            {
                using (Stream writer = temp.Open(true, new(48000, stereo, 32768), out file)) { writer.WriteByte(61); }
                Directory.Move(source, moved);
            }
            Assert.IsFalse(File.Exists(file.Path));
            Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(file.Path)));
            CollectionAssert.AreEqual(new byte[] { 12, 19 }, File.ReadAllBytes(Path.Combine(moved, "kept.wav")));
            CollectionAssert.AreEqual(new byte[] { 23, 42 }, File.ReadAllBytes(neighbor));
            var limit = new AudioPcmFormat(48000, stereo, DuplicateAudioTemporaryWorkspace.DiskPcmBudget / (2 * sizeof(float)));
            using var next = new DuplicateAudioTemporaryWorkspace(() => session.Get("next"), session.IsManagedPath,
                _ => 0, storage: storage);
            DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => next.Open(false, limit, out _));
            Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, failure.Reason);
            Assert.AreEqual(DuplicateAudioPreview.FormatByteLimit(limit.ByteCount, 0), failure.Detail);
        }
        finally { await session.RemoveAllAsync(); }
    }

    /// <summary>同名の別物は、作成後に差し替えられたPCMでもCreateNewが拒否した既存ファイルでも削除しない。回収の再試行でも同じ。</summary>
    [TestMethod]
    public async Task CleanupDoesNotClaimOtherFilesAtReservedNames()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        await session.StartAsync(null);
        var storage = new DuplicateAudioTemporaryStorage();
        var format = new AudioPcmFormat(48000, AudioChannelLayout.CreateStandard(2), 4);
        try
        {
            FloatPcmFile file;
            string existing;
            var target = new DuplicateAudioInspectionTarget("test", source, [], [], [], [], true);
            using (var temp = DuplicateAudioTemporaryWorkspace.ForManagedStorage(target, () => session.Resolution,
                check => session.Get("comparison", check), session.IsManagedPath, storage: storage))
            {
                using (Stream writer = temp.Open(true, format, out file)) { writer.WriteByte(18); }
                File.Move(file.Path, workspace.GetPath("previous.pcm"));
                File.WriteAllBytes(file.Path, [22, 34]);
                existing = Path.Combine(Path.GetDirectoryName(file.Path)!, "b.pcm");
                File.WriteAllBytes(existing, [7, 11]);
                DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => temp.Open(false, format, out _));
                Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, failure.Reason);
            }
            storage.RetryPending();
            CollectionAssert.AreEqual(new byte[] { 22, 34 }, File.ReadAllBytes(file.Path));
            CollectionAssert.AreEqual(new byte[] { 7, 11 }, File.ReadAllBytes(existing));
        }
        finally { await session.RemoveAllAsync(); }
    }

    /// <summary>反対符号のステレオやごく小さい片側の差を平均化で失わず、差の位置と未共有の余韻を分離する。</summary>
    [TestMethod]
    public void ResidualKeepsSignSpeakerAndTimeAndDoesNotPadMissingAudio()
    {
        var stereo = AudioChannelLayout.CreateStandard(2);
        var a = new DecodedAudio(4, stereo, [0, 0, 0.25f, -0.25f, 0, 0]);
        var b = new DecodedAudio(4, stereo, [0, 0, 0.125f, 0.25f, 0, 0, 0.7f, 0]);
        DuplicateAudioWaveforms result = MakeWaveforms(a, b);

        Assert.IsNotNull(result.Difference);
        Assert.IsNotNull(result.Residual);
        DuplicateAudioResidual stats = result.Residual.Value;
        Assert.AreEqual(Math.Sqrt((.125 * .125 + .5 * .5) / 6), stats.Rms, 1e-9);
        Assert.AreEqual(.7, stats.TailPeak, 1e-6);
        int bucket = DuplicateAudioEnvelope.BucketCount / 4;
        Assert.AreEqual(-.125, result.Difference.Buckets[0, bucket].Low, 1e-9);
        Assert.AreEqual(.5, result.Difference.Buckets[1, bucket].High, 1e-9);
        Assert.IsNull(MakeWaveforms(a, null).Residual);
        Assert.IsNull(MakeWaveforms(a, new DecodedAudio(3, stereo, [0, 0])).Difference);
        Assert.IsNull(MakeWaveforms(a, new DecodedAudio(4, AudioChannelLayout.CreateStandard(1), [0])).Difference);

        var quiet = new DecodedAudio(4, stereo, [0, 0, 0.125f, -0.125f, 0, 0]);
        DuplicateAudioWaveforms gains = MakeWaveforms(a, quiet);
        Assert.AreEqual((0.5f, 1f), gains.ListeningLevelMatch);
        Assert.IsNull(MakeWaveforms(a, new DecodedAudio(4, stereo, [0, 0])).ListeningLevelMatch,
            "共通区間が無音の側に合わせるために、もう一方を消音しない。");
        Assert.AreEqual(.125 / Math.Sqrt(3), gains.Residual!.Value.Rms, 1e-9, "音量合わせは生の差を変更しない。");

        var loudA = new DecodedAudio(4, stereo, [.9f, .9f]);
        var invertedB = new DecodedAudio(4, stereo, [-.9f, -.9f]);
        DuplicateAudioWaveforms inverted = MakeWaveforms(loudA, invertedB);
        Assert.IsTrue(inverted.Scale > 1, "符号が反転した差分も同じ縦軸で描く。");
        Assert.AreEqual(1f, inverted.OutputGain, "残差だけが1を超えても実音は減衰しない。");
        DuplicateAudioWaveforms overload = MakeWaveforms(new DecodedAudio(4, stereo, [2f, 0]), loudA);
        Assert.IsTrue(overload.OutputGain * 2 < 1, "実音が出力の範囲を超える場合だけ共通ゲインで保護する。");
    }

    /// <summary>対応する変換方向なら、素材の検査で許容されない長さ差でも表示用残差を算出し、片側だけの余韻を残す。</summary>
    [TestMethod]
    public void DisplayConversionComparesOverlapWithoutChangingMaterialJudge()
    {
        var mono = AudioChannelLayout.CreateStandard(1);
        float[] wavSamples = new float[480];
        wavSamples[240] = .25f; // フレームの始点は共通区間内、終点は共通区間外。
        wavSamples[241] = .125f;
        var wav = new DecodedAudio(48000, mono, wavSamples);
        var ogg = new DecodedAudio(44100, mono, new float[221]);
        DuplicateAudioWaveforms result = MakeWaveforms(wav, ogg, allowVorbisRateConversion: true);
        Assert.IsNotNull(result.Residual);
        Assert.IsTrue(result.Residual.Value.Resampled);
        Assert.IsFalse(result.Residual.Value.SameLength);
        Assert.IsTrue(result.Difference?.DurationFraction is > .48 and < .51);
        Assert.AreEqual(.25 / Math.Sqrt(241), result.Residual.Value.Rms, 1e-9);
        Assert.AreEqual(.125, result.Residual.Value.TailPeak, 1e-9);
        Assert.AreEqual(241d / 48000, result.Residual.Value.TailAtSeconds, 1e-9);
    }

    /// <summary>実際のKEEPで開けない大小文字違いのWAVは採用・仮想削除に使わない。別々の実体が同じ走査キーになる配置も一致とみなさない。</summary>
    [TestMethod]
    public void ProjectedAudioUsesDestinationCasingForReadAndDiscard()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), source = workspace.GetPath("source");
        string mix = Path.Combine(keep, "mix");
        if (OperatingSystem.IsWindows()) { CaseSensitiveDirectoryFixture.Enable(mix); }
        DateTime time = DateTime.UtcNow;
        string upper = Write(keep, "mix/Beat.wav", [11], time);
        string ogg = Write(keep, "mix/beat.ogg", [22], time);
        Write(source, "extra.wav", [33], time);
        string lower = Path.Combine(mix, "beat.wav");
        Assert.ThrowsExactly<FileNotFoundException>(() => File.ReadAllBytes(lower), "対照の実フォルダは大小文字を区別する。");
        var target = new DuplicateAudioInspectionTarget("test", keep, [source], [], [Path.Combine("mix", "beat")], [], true);
        DuplicateAudioPreviewPlacement Capture() => DuplicateAudioPreviewPlacement.Capture(target, false, false, CancellationToken.None);
        DuplicateAudioPreviewPlacement placement = Capture();
        foreach (bool keepWav in new[] { true, false })
        {
            Assert.ThrowsExactly<FileNotFoundException>(() => placement.Resolve(lower, keepWav));
            Assert.AreEqual(upper, placement.Resolve(upper, keepWav));
            Assert.AreEqual(ogg, placement.Resolve(ogg, keepWav), "誤綴りのWAVが存在するものとしてOGGを隠さない。");
        }

        Write(keep, "mix/beat.wav", [44], time);
        Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => Capture()).Reason);
        CollectionAssert.AreEqual(new byte[] { 11 }, File.ReadAllBytes(upper));
        CollectionAssert.AreEqual(new byte[] { 44 }, File.ReadAllBytes(lower));
    }

    private static DuplicateAudioWaveforms MakeWaveforms(DecodedAudio a, DecodedAudio? b, bool allowVorbisRateConversion = false)
        => DuplicateAudioWaveforms.CreatePcm(new(a), b == null ? null : new(b), CancellationToken.None, allowVorbisRateConversion);

    private static string Write(string root, string relative, byte[] bytes, DateTime utc)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, utc);
        return path;
    }
}
