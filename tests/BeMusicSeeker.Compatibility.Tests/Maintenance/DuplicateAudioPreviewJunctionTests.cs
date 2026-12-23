using BeMusicSeeker.Models;
using BeMusicSeeker.Properties;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.DuplicateMergeAudioTestFiles;

namespace BeMusicSeeker.Tests;

/// <summary>曲の仮想整理の実パスを、専有媒体のジャンクションで確認します。</summary>
[TestClass]
[TestCategory("Suite.Junction")]
public sealed class DuplicateAudioPreviewJunctionTests
{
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
