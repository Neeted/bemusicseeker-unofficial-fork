using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.DuplicateMergeAudioTestFiles;

namespace BeMusicSeeker.Tests;

/// <summary>曲の仮想整理と一時PCMの実パスを、専有媒体のジャンクションで確認します。</summary>
[TestClass]
[TestCategory("Suite.Junction")]
public sealed class DuplicateAudioPreviewJunctionTests
{
    /// <summary>退避先または登録ルートの祖先がジャンクションでも、ライブラリ内と同じ位置なら未作成の退避先を作らない。リンク経由でも物理的に外側なら保存する。</summary>
    [TestMethod]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    [DataRow(true)]
    [DataRow(false)]
    public void TemporaryPcmRemainsOutsideRegisteredLibraryThroughAncestorJunction(bool aliasIsTemporaryPath)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string physical = Directory.CreateDirectory(workspace.GetPath("physical")).FullName;
        string alias = workspace.GetPath("alias");
        string library = Directory.CreateDirectory(Path.Combine(physical, "library")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(physical, "library-other")).FullName;
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        var target = new DuplicateAudioInspectionTarget("test", source, [], [], [], [], true);

        DirectoryJunctionFixture.Run(workspace, alias, physical, () =>
        {
            string registered = aliasIsTemporaryPath ? library : Path.Combine(alias, "library");
            string blocked = Path.Combine(aliasIsTemporaryPath ? Path.Combine(alias, "library") : library, "not-created", "pcm");
            CheckTemporaryPcmLocation(target, registered, blocked, allowed: false);
            Assert.IsFalse(Directory.Exists(Path.Combine(library, "not-created")));
            CheckTemporaryPcmLocation(target, registered, Path.Combine(alias, "library-other", "new-managed-root"), allowed: true);
            Assert.IsFalse(Directory.EnumerateFiles(sibling, "*.pcm", SearchOption.AllDirectories).Any());
        });
    }

    /// <summary>選択元と登録ルートが大小文字だけ違っても、別の登録実体の内側にはPCMを作らない。登録外の兄弟には保存して回収できる。</summary>
    [TestMethod]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    public void TemporaryPcmRejectsPhysicalTargetOfCaseDistinctRegisteredJunction()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string caseParent = workspace.GetPath("case-sensitive");
        CaseSensitiveDirectoryFixture.Enable(caseParent);
        string source = Directory.CreateDirectory(Path.Combine(caseParent, "song")).FullName;
        string registered = Path.Combine(caseParent, "Song");
        string library = Directory.CreateDirectory(workspace.GetPath("physical-library")).FullName;
        string outside = Directory.CreateDirectory(workspace.GetPath("physical-library-other")).FullName;
        string original = Path.Combine(library, "original.wav");
        File.WriteAllBytes(original, [11, 22]);
        var target = new DuplicateAudioInspectionTarget("test", source, [], [], [], [], true);

        DirectoryJunctionFixture.Run(workspace, registered, library, () =>
        {
            Assert.IsFalse(File.Exists(Path.Combine(source, "original.wav")));
            CollectionAssert.AreEqual(new byte[] { 11, 22 }, File.ReadAllBytes(Path.Combine(registered, "original.wav")));
            CheckTemporaryPcmLocation(target, registered, Path.Combine(library, "not-created", "pcm"), allowed: false);
            Assert.IsFalse(Directory.Exists(Path.Combine(library, "not-created")));
            CollectionAssert.AreEqual(new byte[] { 11, 22 }, File.ReadAllBytes(original));
            CheckTemporaryPcmLocation(target, registered, Path.Combine(outside, "managed"), allowed: true);
            Assert.IsFalse(Directory.EnumerateFiles(outside, "*.pcm", SearchOption.AllDirectories).Any());
        });
    }

    /// <summary>共通親の独立した管理子には保存し、同一・照合不能・登録済みセッションで作成前に止める。作成後に登録が変わった場合もPCMを開かない。</summary>
    [TestMethod]
    [DataRow("same")]
    [DataRow("unknown")]
    [DataRow("separate")]
    [DataRow("common-parent")]
    [DataRow("protected-session")]
    [DataRow("post-create")]
    public async Task TemporaryPcmRequiresPhysicalSeparationBeforeCreatingManagedChild(string relation)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string caseParent = workspace.GetPath("case-sensitive");
        CaseSensitiveDirectoryFixture.Enable(caseParent);
        string selected = Directory.CreateDirectory(Path.Combine(caseParent, "keep")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(caseParent, "KEEP")).FullName;
        string effective = Path.Combine(sibling, "managed");
        string marker = Path.Combine(selected, "original.wav");
        File.WriteAllBytes(marker, [7, 12]);
        Assert.IsFalse(File.Exists(Path.Combine(sibling, "original.wav")), "大小文字だけ違う別実体を使う。");

        var session = new TemporaryDirectorySession(effective);
        await session.StartAsync(null);
        try
        {
            string registered = relation == "protected-session" ? Path.GetDirectoryName(session.Get("existing"))!
                : Directory.CreateDirectory(relation == "common-parent" ? Path.Combine(effective, "registered")
                    : workspace.GetPath("registered")).FullName;
            string? child = null;
            int validated = 0;
            var storage = new DuplicateAudioTemporaryStorage();
            var target = new DuplicateAudioInspectionTarget("test", selected, [], [], [], [], true);
            var format = new AudioPcmFormat(48000, AudioChannelLayout.CreateStandard(2), 1);
            using (var temporary = DuplicateAudioTemporaryWorkspace.ForManagedStorage(target, () => session.Resolution,
                check => session.Get("audio-inspection", path => { child = path; check(path); validated++; }),
                session.IsManagedPath, CaptureRoots, storage, resolvePhysicalDirectory: ResolveDirectory))
            {
                if (relation is "separate" or "common-parent")
                {
                    using Stream writer = temporary.Open(true, format, out FloatPcmFile pcm);
                    writer.Write(new byte[8]);
                    Assert.IsTrue(File.Exists(pcm.Path));
                    Assert.AreEqual(1, validated);
                }
                else
                {
                    DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => temporary.Open(true, format, out _));
                    Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, failure.Reason);
                    if (relation is "same" or "unknown")
                    {
                        Assert.AreEqual(effective, failure.Detail);
                        Assert.IsNull(child, "管理ルートが未証明なら子の取得に進まない。");
                    }
                    else
                    {
                        Assert.IsNotNull(child);
                        Assert.AreEqual(child, failure.Detail);
                        if (relation == "protected-session")
                        {
                            Assert.AreEqual(0, validated);
                            Assert.IsFalse(Directory.Exists(child), "実子が登録先の中ならそれを作らない。");
                        }
                        else
                        {
                            Assert.AreEqual(1, validated);
                            Assert.IsFalse(File.Exists(Path.Combine(child, "a.pcm")), "作成後の再検査でPCMを開かない。");
                        }
                    }
                }
            }
            if (relation is "separate" or "common-parent") { Assert.IsFalse(Directory.Exists(child)); }
            CollectionAssert.AreEqual(new byte[] { 7, 12 }, File.ReadAllBytes(marker));

            IReadOnlyList<string> CaptureRoots() => relation == "post-create" && child is { } created && Directory.Exists(created)
                ? [registered, created] : [registered];

            string ResolveDirectory(string path, bool allowUncreated)
            {
                if (path == registered)
                {
                    if (relation == "same") { return LongPathFileSystem.ResolvePhysicalDirectoryPath(sibling); }
                    if (relation == "unknown") { return @"\Device\Mup\unverified-host\share\registered"; }
                }
                return LongPathFileSystem.ResolvePhysicalDirectoryPath(path, allowUncreated);
            }
        }
        finally { await session.RemoveAllAsync(); }
    }

    private static void CheckTemporaryPcmLocation(DuplicateAudioInspectionTarget target, string registered, string effective, bool allowed)
    {
        var session = new TemporaryDirectorySession(effective);
        session.StartAsync(null).GetAwaiter().GetResult();
        var format = new AudioPcmFormat(48000, AudioChannelLayout.CreateStandard(2), 1);
        try
        {
            using var temporary = DuplicateAudioTemporaryWorkspace.ForManagedStorage(target, () => session.Resolution,
                check => session.Get("audio-inspection", check), session.IsManagedPath, () => [registered]);
            if (!allowed)
            {
                DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => temporary.Open(true, format, out _).Dispose());
                Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, failure.Reason);
                Assert.AreEqual(effective, failure.Detail);
                return;
            }

            using Stream writer = temporary.Open(true, format, out FloatPcmFile pcm);
            writer.Write(new byte[8]);
            Assert.IsTrue(File.Exists(pcm.Path));
        }
        finally { session.RemoveAllAsync().GetAwaiter().GetResult(); }
    }

    /// <summary>祖先だけがジャンクションでもKEEP・移動元間や移動元同士の物理的な同一・親子は投影しない。別の兄弟は移動せずに参照できる。</summary>
    [TestMethod]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    public void MergeRootsCannotPhysicallyOverlapThroughAnAncestorAlias()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = Directory.CreateDirectory(workspace.GetPath("original")).FullName;
        string keep = Directory.CreateDirectory(Path.Combine(root, "keep")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(keep, "child")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(root, "keep-other")).FullName;
        string sample = Path.Combine(sibling, "sample.wav");
        File.WriteAllBytes(sample, [31, 41]);
        string alias = workspace.GetPath("alias");
        DirectoryJunctionFixture.Run(workspace, alias, root, () =>
        {
            string same = Path.Combine(alias, "keep"), nested = Path.Combine(same, "child");
            Assert.IsFalse((File.GetAttributes(nested) & FileAttributes.ReparsePoint) != 0);
            Reject(keep, same);
            Reject(keep, nested);
            Reject(child, same);
            Reject(sibling, keep, same);
            Reject(sibling, nested, keep);
            string viaSibling = Path.Combine(alias, "keep-other");
            Assert.AreEqual(Path.Combine(viaSibling, "sample.wav"), Capture(keep, viaSibling).Resolve(Path.Combine(keep, "sample.wav"), true));
            CollectionAssert.AreEqual(new byte[] { 31, 41 }, File.ReadAllBytes(sample));
            Assert.IsFalse(File.Exists(Path.Combine(keep, "sample.wav")));
        });

        static DuplicateAudioPreviewPlacement Capture(string keep, params string[] sources)
            => DuplicateAudioPreviewPlacement.Capture(new("test", keep, sources, [], [], [], true), false, false, CancellationToken.None);
        static void Reject(string keep, params string[] sources)
            => Assert.AreEqual(DuplicateAudioPreviewFailure.Placement,
                Assert.ThrowsExactly<DuplicateAudioPreviewException>(() => Capture(keep, sources)).Reason);
    }

    /// <summary>単一フォルダの親別名でも、各版の保持音と検査後の消失を同じ実体で照合する。別親の同名には案内せず、投影できない別名は一致にしない。</summary>
    [TestMethod]
    [TestCategory("ProcessIntegration")]
    [TestCategory("EnvironmentIntegration")]
    [DoNotParallelize]
    public void DirectoryAliasUsesTheRetainedAudioAtEachEdition()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.GetPath("original");
        string samples = Path.Combine(root, "samples"), alias = Path.Combine(root, "sounds");
        string wav = WriteWave(Path.Combine(samples, "hit.wav"), 48000, 1, Enumerable.Repeat(.25f, 24100).ToArray());
        string ogg = Path.Combine(samples, "hit.ogg");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "audio", "nvorbis-1test.ogg"), ogg);
        string direct = Chart(root, "direct.bms", "samples/hit.wav");
        string throughAlias = Chart(root, "alias.bms", "sounds/hit.wav");
        string apparentOutside = Chart(samples, "unprojectable.bms", "../sounds/hit.wav");
        string notBuilt = Chart(samples, "not-built.bms", "../sounds/later/hit.wav");
        string other = Directory.CreateDirectory(workspace.GetPath("other-source")).FullName;
        string laterSource = Path.Combine(Directory.CreateDirectory(Path.Combine(other, "later")).FullName, "hit.wav");
        File.Copy(wav, laterSource);

        string baselineWav = Chart(workspace.GetPath("wav-only"), "reference.bms", "hit.wav");
        File.Copy(wav, Path.Combine(Path.GetDirectoryName(baselineWav)!, "hit.wav"));
        string baselineOgg = Chart(workspace.GetPath("ogg-only"), "reference.bms", "hit.wav");
        File.Copy(ogg, Path.Combine(Path.GetDirectoryName(baselineOgg)!, "hit.ogg"));
        string[] originals = [wav, ogg, direct, throughAlias, apparentOutside, notBuilt, laterSource];
        byte[][] before = [.. originals.Select(File.ReadAllBytes)];
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            DirectoryJunctionFixture.Run(workspace, alias, samples, () =>
            {
                AudioDuplicateFolderInspection found = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(root, null));
                CollectionAssert.AreEqual(new[] { @"samples\hit" }, found.CollisionNames.ToArray());
                var target = new DuplicateAudioInspectionTarget("test", root, [], [], found.CollisionNames, found.PairDiagnostics, true);
                float[] wavPcm = RenderPlain(baselineWav), oggPcm = RenderPlain(baselineOgg);
                foreach (string chart in new[] { direct, throughAlias })
                {
                    using DuplicateAudioPreviewPair result = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
                    CollectionAssert.AreEqual(wavPcm, Samples(result.A));
                    CollectionAssert.AreEqual(oggPcm, Samples(result.B));
                    Assert.IsTrue(result.Waves.Residual?.Rms > 0, "異なる素材は共通区間の差分にも現れる。");
                }

                DuplicateAudioInspectionTarget merge = target with { Folder = samples, SourceFolders = [other], CollisionNames = ["hit"] };
                foreach (string chart in new[] { apparentOutside, notBuilt })
                {
                    using DuplicateAudioPreviewPair invalid = maker.RenderChart(merge, chart, false, false, settings, CancellationToken.None);
                    Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, invalid.A.Failure);
                    Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, invalid.B.Failure);
                    Assert.IsNull(invalid.Waves.Residual);
                }
                for (int index = 0; index < originals.Length; index++)
                {
                    CollectionAssert.AreEqual(before[index], File.ReadAllBytes(originals[index]));
                }
                File.Delete(ogg);
                using DuplicateAudioPreviewPair lost = maker.RenderChart(target, throughAlias, false, false, settings, CancellationToken.None);
                CollectionAssert.AreEqual(wavPcm, Samples(lost.A));
                CollectionAssert.AreEqual(wavPcm, Samples(lost.B));
                Assert.AreEqual((false, true, @"samples\hit", DuplicateAudioInputIssueKind.MissingKeptFormat),
                    lost.ReportedInputs().Select(item => (item.A, item.B, item.Issue.Name, item.Issue.Kind)).Single());
                string unrelated = Chart(root, "other.bms", Path.GetRelativePath(root, laterSource));
                using DuplicateAudioPreviewPair separate = maker.RenderChart(target, unrelated, false, false, settings, CancellationToken.None);
                Assert.AreEqual(laterSource, separate.B.UsedPaths?.Values.Single());
                Assert.IsEmpty(separate.ReportedInputs());
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        float[] RenderPlain(string chart)
        {
            BassAudioWriter.InitializeOwnedSession(out BassAudioSession owned, SampleRate.SAMPLE_RATE_48000Hz,
                settings.SampleRateConversionQuality, NullOutputProcessing.Raw, 1f);
            try
            {
                using var writer = new Ribbit.BMS.BMSAutoPlayWriter(Ribbit.BMS.PlaybackChart.Load(chart, settings.InternalBmsPlaybackTimingMode));
                writer.LoadResources();
                return writer.RenderRawPcm(CancellationToken.None).Samples;
            }
            finally { Assert.IsTrue(BassAudioPlayer.Free(owned)); }
        }

        static float[] Samples(DuplicateAudioPreviewSide side)
            => side.Audio?.Memory is { } decoded ? decoded.Samples.ToArray()
                : throw new AssertFailedException($"合成済みPCMがありません: {side.Failure} {side.Detail}");

        static string Chart(string folder, string name, string sample)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, $"#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 {sample}\n#00101:01\n");
            return path;
        }
    }
}
