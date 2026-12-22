using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Properties;
using BeMusicSeeker.Runtime;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.ViewModels;
using BeMusicSeeker.Views;
using Ribbit.Media;
using Ribbit.Media.Audio;
using static BeMusicSeeker.TestSupport.Components.BmsLibraryDuplicateServiceTestSupport;
using static BeMusicSeeker.TestSupport.Components.DuplicateMergeAudioTestFiles;

namespace BeMusicSeeker.Tests;

[TestClass]
[TestCategory("Windows.Library")]
[DoNotParallelize]
public sealed class DuplicateAudioPreviewWindowsTests
{
    private static string OggFixture => Path.Combine(AppContext.BaseDirectory, "TestData", "audio", "nvorbis-1test.ogg");

    /// <summary>実WAV/OGGを直接復号する。欠落したWAVを同名OGGで代用せずに、読めるOGGと元の素材判定を返す。</summary>
    [TestMethod]
    public void MaterialUsesExactPathsAndReleasesSession()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var admission = new ChartFileOperationSynchronizer();
        var maker = new DuplicateAudioPreview(admission);
        string folder = workspace.GetPath("material");
        string wav = Path.Combine(folder, "hit.wav");
        string ogg = Path.Combine(folder, "hit.ogg");
        WriteWave(wav, 44100, 1, Noise(17318, seed: 9));
        File.Copy(OggFixture, ogg);
        try
        {
            AudioDuplicateFolderInspection result = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(folder, null));
            DuplicateMergeAudioPairDiagnostic diagnostic = result.PairDiagnostics.Single();
            Assert.AreEqual(DuplicateMergeAudioPairResult.NonEquivalent, diagnostic.Measurement.Result);
            DuplicateAudioPreviewPair pair = maker.ReadPair(diagnostic, AudioResamplingQuality.Default, CancellationToken.None);
            Assert.IsNotNull(pair.A.Audio);
            Assert.IsNotNull(pair.B.Audio);
            Assert.IsTrue(pair.Waves.Residual?.Rms > 0);
            Assert.IsNull(BassAudioPlayer.ActiveSession);
            Assert.IsFalse(admission.IsActive);

            File.Delete(wav);
            pair = maker.ReadPair(diagnostic, AudioResamplingQuality.Default, CancellationToken.None);
            Assert.AreEqual(DuplicateAudioPreviewFailure.MissingResource, pair.A.Failure);
            Assert.IsNull(pair.A.Audio);
            Assert.IsNotNull(pair.B.Audio);
            Assert.IsNull(pair.Waves.Difference);
            Assert.AreEqual(DuplicateMergeAudioPairResult.NonEquivalent, diagnostic.Measurement.Result);
            Assert.IsNull(BassAudioPlayer.ActiveSession);
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>正の長さで等長のWAVとOGGが同一のPCMに復号されるとき、素材と曲の要約は残差ゼロを −∞ dBFS と表示する。</summary>
    /// <remarks>復号済みOGGと同じサンプルをfloat32 WAVで保存し、実窓で素材読込みと曲合成を通して表示を確認する。</remarks>
    [TestMethod]
    public void EqualMaterialAndChartShowZeroResidualInTheirSummaries()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("equal");
        try
        {
            DuplicateMergeAudioReader.EnsureRuntime();
            DecodedAudio decoded = VorbisDecoder.Decode(OggFixture);
            WriteWave(Path.Combine(folder, "same.wav"), decoded.SampleRate, decoded.ChannelCount, decoded.Samples.ToArray());
            File.Copy(OggFixture, Path.Combine(folder, "same.ogg"));
            string chart = Path.Combine(folder, "same.bms");
            File.WriteAllText(chart, "#PLAYER 1\n#TITLE same\n#BPM 120\n#WAV01 same.wav\n#00101:01\n");
            AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(folder, null));
            var target = new DuplicateAudioInspectionTarget("same", folder, [],
                [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))],
                inspection.CollisionNames, inspection.PairDiagnostics, true);
            string zeroResidual = string.Format(Resources.AudioInspectionDelta, "−∞");
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow();
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([target]);
                    Wait(window, "同じPCMの素材を準備");
                    AssertZeroResidual((DuplicateAudioDeck)window.FindName("materials"), ((TextBlock)window.FindName("materialSummary")).Text);
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    Click(PlayPause(song));
                    Wait(window, "保持形式だけが異なる曲の準備");
                    AssertZeroResidual(song, ((TextBox)window.FindName("songSummary")).Text);
                }
                finally
                {
                    window.Close();
                    Wait(window, "残差表示後の詳細窓と音声の回収");
                }
            });

            void AssertZeroResidual(DuplicateAudioDeck deck, string summary)
            {
                DuplicateAudioPreviewPair pair = deck.Pair ?? throw new AssertFailedException("比較結果が必要です。");
                Assert.IsTrue(pair.Waves.Duration > 0);
                Assert.IsTrue(pair.Waves.Residual is { Rms: 0, SameLength: true, Resampled: false });
                StringAssert.Contains(summary, zeroResidual);
            }
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>同じ元譜面のイベントから実音を合成し、両形式残しの候補順ではなく検査済み名に対する各仮想整理の選択音を鳴らす。使用しない素材の差は曲に出ない。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChartMixKeepsTimingAndTailsAndLeavesFilesIntact(bool bmson)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var admission = new ChartFileOperationSynchronizer();
        var maker = new DuplicateAudioPreview(admission);
        string folder = workspace.GetPath("chart");
        string wav = WriteWave(Path.Combine(folder, "sub", "hit.wav"), 48000, 1, Enumerable.Repeat(.25f, 24000).ToArray());
        string ogg = Path.Combine(folder, "sub", "hit.ogg");
        File.Copy(OggFixture, ogg);
        WriteWave(Path.Combine(folder, "untouched.wav"), 48000, 1, Enumerable.Repeat(.15f, 60000).ToArray());
        string chart = Path.Combine(folder, bmson ? "test.bmson" : "test.bms");
        const string bms = "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 sub/hit.ogg\n#WAV02 untouched.wav\n#00101:01\n#00201:02\n";
        const string bmsonText = "{\"info\":{\"init_bpm\":120,\"resolution\":240},\"sound_channels\":["
            + "{\"name\":\"sub/hit.ogg\",\"notes\":[{\"y\":960,\"x\":0},{\"y\":1080,\"x\":0,\"c\":true}]},"
            + "{\"name\":\"untouched.wav\",\"notes\":[{\"y\":1920,\"x\":0}]}]}";
        File.WriteAllText(chart, bmson ? bmsonText : bms);
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], [@"sub\hit"], [], true);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        byte[] beforeA = File.ReadAllBytes(wav), beforeB = File.ReadAllBytes(ogg), beforeChart = File.ReadAllBytes(chart);
        try
        {
            DuplicateAudioPreviewPair result = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
            DecodedAudio a = result.A.Audio?.Memory ?? throw new AssertFailedException($"A: {result.A.Failure} {result.A.Detail}");
            DecodedAudio b = result.B.Audio?.Memory ?? throw new AssertFailedException($"B: {result.B.Failure} {result.B.Detail}");
            CollectionAssert.Contains(result.A.UsedPaths!.Values.ToArray(), wav);
            CollectionAssert.Contains(result.B.UsedPaths!.Values.ToArray(), ogg);
            Assert.IsNotNull(result.Waves.Residual);
            Assert.IsEmpty(result.ReportedInputs(), "予定どおり廃棄した形式や、元から一形式だけの音源は警告しない。");
            Assert.AreEqual(0, a.GetSample(47999 * a.ChannelCount), 1e-8);
            Assert.AreEqual(0, b.GetSample(47999 * b.ChannelCount), 1e-8);
            Assert.IsTrue(a.FrameCount >= 48000 * 5, "末尾の発音と余韻を曲に含む。");
            Assert.IsTrue(b.FrameCount >= 48000 * 5, "両版が同じ発音時刻の余韻を持つ。");
            Assert.IsFalse(a.Samples.Slice(2 * 48000 * a.ChannelCount, 48000 * a.ChannelCount)
                .SequenceEqual(b.Samples.Slice(2 * 48000 * b.ChannelCount, 48000 * b.ChannelCount)),
                "音源を差し替える2～3秒の発音に差がある。");

            // 共通の欠落を除いた各版の音を、実際の残存候補から合成した通常のPCMと照合する。
            string missing = Path.Combine(folder, "missing" + Path.GetExtension(chart));
            File.WriteAllText(missing, (bmson ? bmsonText : bms).Replace("sub/hit.ogg", "missing.wav", StringComparison.Ordinal));
            using DuplicateAudioPreviewPair partial = maker.RenderChart(target, missing, false, false, settings, CancellationToken.None);
            CollectionAssert.AreEqual(RenderOrdinaryCopy(workspace.GetPath("wav"), missing, [@"sub\hit.wav", "untouched.wav"]), Samples(partial.A));
            CollectionAssert.AreEqual(RenderOrdinaryCopy(workspace.GetPath("ogg"), missing, [@"sub\hit.ogg", "untouched.wav"]), Samples(partial.B));
            Assert.IsNotNull(partial.Waves.Residual);
            Assert.IsEmpty(partial.ReportedInputs());
            CollectionAssert.AreEqual(beforeA, File.ReadAllBytes(wav));
            CollectionAssert.AreEqual(beforeB, File.ReadAllBytes(ogg));
            CollectionAssert.AreEqual(beforeChart, File.ReadAllBytes(chart));
            Assert.IsNull(BassAudioPlayer.ActiveSession);
            Assert.IsFalse(admission.IsActive);
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>検査後にOGGだけ消えた使用名は、両版とも第1候補のWAVで鳴る。案内は片版だけで、実窓から一部を選んでコピーできる。</summary>
    [TestMethod]
    public void BothEditionsCanPlayWhileOnlyTheLostKeptFormatIsReported()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("inspected");
        foreach (string name in new[] { "sub/hit", "sub/gone", "unused" })
        {
            WriteWave(Path.Combine(folder, name + ".wav"), 48000, 1, Noise(3703, 3));
            File.Copy(OggFixture, Path.Combine(folder, name + ".ogg"));
        }
        string[] remaining = ["sub/hit.wav", "gone.wav", "solo.ogg", "unused.wav"];
        WriteWave(Path.Combine(folder, "gone.wav"), 48000, 1, Noise(4131, 21));
        File.Copy(OggFixture, Path.Combine(folder, "solo.ogg"));
        string chart = Path.Combine(folder, "used.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 sub/hit.ogg\n#WAV02 sub/gone.wav\n#WAV03 solo.wav\n#00101:010203\n");
        AudioDuplicateFolderInspection inspected = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(folder, null));
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))],
            inspected.CollisionNames, inspected.PairDiagnostics, true);
        foreach (string lost in new[] { "sub/hit.ogg", "sub/gone.wav", "sub/gone.ogg", "unused.ogg" }) { File.Delete(Path.Combine(folder, lost)); }
        try
        {
            float[] expectedA = RenderOrdinaryCopy(workspace.GetPath("wav"), chart, remaining);
            float[] expectedB = RenderOrdinaryCopy(workspace.GetPath("ogg"), chart, remaining);
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow();
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([target]);
                    Wait(window, "素材を準備");
                    var deck = (DuplicateAudioDeck)window.FindName("song");
                    Click(PlayPause(deck));
                    Wait(window, "消失後の2通りを準備して再生");
                    Assert.IsTrue(IsPlaying(deck) && Side(deck, false).IsEnabled && Side(deck, true).IsEnabled);
                    Assert.IsNotNull(deck.Pair?.Waves.Difference);
                    CollectionAssert.AreEqual(expectedA, Samples(deck.Pair.A));
                    CollectionAssert.AreEqual(expectedB, Samples(deck.Pair.B));
                    Assert.AreEqual((false, true, @"sub\hit", DuplicateAudioInputIssueKind.MissingKeptFormat),
                        deck.Pair.ReportedInputs().Select(item => (item.A, item.B, item.Issue.Name, item.Issue.Kind)).Single());
                    var summary = (TextBox)window.FindName("songSummary");
                    string name = @"sub\hit.ogg";
                    Assert.IsTrue(summary.IsReadOnly && summary.IsVisible);
                    StringAssert.StartsWith(summary.Text, "B");
                    StringAssert.Contains(summary.Text, name);
                    summary.Select(summary.Text.IndexOf(name, StringComparison.Ordinal), name.Length);
                    Assert.AreEqual(name, summary.SelectedText);
                    Assert.IsTrue(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, summary));
                }
                finally { window.Close(); Wait(window, "詳細窓の回収"); }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>同じIDでも欠落・破損を混同しない。別IDが同じ排他中の実体へ達した場合も共通の入力不良を失わず、両版の残った実音は通常合成と一致する。</summary>
    [TestMethod]
    public void MixedInputFailuresAreComparedByUsedReferenceAndReason()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("mixed");
        foreach (string name in new[] { "hit", "vanished", "locked", "tail" })
        {
            WriteWave(Path.Combine(folder, name + ".wav"), 48000, 1, Noise(6203, name.Length));
        }
        File.WriteAllBytes(Path.Combine(folder, "hit.ogg"), "OggSbad input"u8.ToArray());
        File.Copy(Path.Combine(folder, "hit.ogg"), Path.Combine(folder, "vanished.ogg"));
        string chart = Path.Combine(folder, "mixed.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 hit.wav\n#WAV02 locked.wav\n#WAV03 vanished.wav\n"
            + "#WAV04 tail.wav\n#WAV05 nested/locked.wav\n#00101:01020305\n#00201:04\n");
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], ["hit", "vanished"], [], true);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            float[] expectedA = RenderOrdinaryCopy(workspace.GetPath("wav"), chart, ["hit.wav", "tail.wav", "locked.wav"], lockName: "locked.wav");
            float[] expectedB = RenderOrdinaryCopy(workspace.GetPath("ogg"), chart, ["hit.ogg", "vanished.ogg", "tail.wav", "locked.wav"], lockName: "locked.wav");
            using FileStream held = File.Open(Path.Combine(folder, "locked.wav"), FileMode.Open, FileAccess.Read, FileShare.None);
            var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
            bool disappeared = false;
            using DuplicateAudioPreviewPair result = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None, (b, _) =>
            {
                // 配置を決めてから保持側のWAVを失う。実整理で除外する他形式を読み戻してはならない。
                if (!b && !disappeared)
                {
                    File.Delete(Path.Combine(folder, "vanished.wav"));
                    disappeared = true;
                }
            });
            CollectionAssert.AreEqual(expectedA, Samples(result.A));
            CollectionAssert.AreEqual(expectedB, Samples(result.B));
            CollectionAssert.AreEquivalent(new[]
            {
                (false, true, "hit.wav", DuplicateAudioInputIssueKind.Unreadable),
                (true, true, "locked.wav", DuplicateAudioInputIssueKind.Unreadable),
                (true, false, "vanished.wav", DuplicateAudioInputIssueKind.Missing),
                (false, true, "vanished.wav", DuplicateAudioInputIssueKind.Unreadable),
                (true, true, "nested/locked.wav", DuplicateAudioInputIssueKind.Unreadable)
            }, result.ReportedInputs().Select(item => (item.A, item.B, item.Issue.Name.Replace('\\', '/'), item.Issue.Kind)).ToArray());
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>正の長さで復号した無音は試聴できるが、発音をすべて失った側は差分の対象にしない。どちらにも何もない場合も同等な無音を作らない。</summary>
    [TestMethod]
    public void SilentDecodedFramesAreNotAnEditionWithoutAudio()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("silent");
        string wav = WriteWave(Path.Combine(folder, "sound.wav"), 48000, 1, new float[2400]);
        string ogg = Path.Combine(folder, "sound.ogg");
        File.WriteAllBytes(ogg, "OggSbad input"u8.ToArray());
        string chart = Path.Combine(folder, "silent.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 sound.wav\n#00101:01\n");
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], ["sound"], [], true);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            float[] expected = RenderOrdinaryCopy(workspace.GetPath("silent-wav"), chart, ["sound.wav"]);
            Assert.IsTrue(expected.Length > 0 && expected.All(value => value == 0));
            using DuplicateAudioPreviewPair one = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
            CollectionAssert.AreEqual(expected, Samples(one.A));
            Assert.AreEqual(DuplicateAudioPreviewFailure.NoAudio, one.B.Failure);
            Assert.IsNull(one.B.Audio);
            Assert.IsNull(one.Waves.Residual);
            Assert.IsNull(one.Waves.Difference);
            File.Delete(wav);
            File.Delete(ogg);
            using DuplicateAudioPreviewPair neither = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
            Assert.AreEqual(DuplicateAudioPreviewFailure.NoAudio, neither.A.Failure);
            Assert.AreEqual(DuplicateAudioPreviewFailure.NoAudio, neither.B.Failure);
            Assert.IsNull(neither.A.Audio);
            Assert.IsNull(neither.B.Audio);
            Assert.IsNull(neither.Waves.Difference);
            Assert.IsEmpty(neither.ReportedInputs());
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    // 独立した実フォルダに残る候補だけを置き、仮想配置や比較器を経由せず、通常の読込みとWriterで対照PCMを作る。
    private static float[] RenderOrdinaryCopy(string folder, string chart, string[] inputs, string? lockName = null)
    {
        string source = Path.GetDirectoryName(chart) ?? throw new AssertFailedException("譜面の親が必要です。");
        foreach (string name in inputs.Append(Path.GetFileName(chart)))
        {
            string destination = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new AssertFailedException("対照フォルダが必要です。"));
            File.Copy(Path.Combine(source, name), destination);
        }
        using FileStream? held = lockName == null ? null : File.Open(Path.Combine(folder, lockName), FileMode.Open, FileAccess.Read, FileShare.None);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        BassAudioWriter.InitializeOwnedSession(out BassAudioSession session, SampleRate.SAMPLE_RATE_48000Hz,
            settings.SampleRateConversionQuality, NullOutputProcessing.Raw, 1f);
        try
        {
            using var writer = new Ribbit.BMS.BMSAutoPlayWriter(Ribbit.BMS.PlaybackChart.Load(
                Path.Combine(folder, Path.GetFileName(chart)), settings.InternalBmsPlaybackTimingMode));
            writer.LoadResources();
            return writer.RenderRawPcm(CancellationToken.None).Samples;
        }
        finally { Assert.IsTrue(BassAudioPlayer.Free(session)); }
    }

    /// <summary>ローカル譜面の絶対参照でも、同じ廃棄エントリならBだけ次候補へ進む。別親の同名と別名のハードリンクは残し、名前空間が照合不能ならBを合成しない。</summary>
    [TestMethod]
    [DataRow("same")]
    [DataRow("unknown")]
    [DataRow("separate")]
    [DataRow("hard-link")]
    public void AbsoluteAudioUsesPhysicalDiscardEvidence(string observation)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("library"), separate = workspace.GetPath("independent");
        string wave = WriteWave(Path.Combine(keep, "hit.wav"), 48000, 1, Noise(7010, 33));
        string ogg = Path.Combine(keep, "hit.ogg");
        File.Copy(OggFixture, ogg);
        Directory.CreateDirectory(separate);
        string candidate = Path.Combine(separate, "hit.wav"), alternate = Path.Combine(separate, "hit.ogg");
        File.Copy(wave, candidate);
        File.Copy(ogg, alternate);
        if (observation == "hard-link")
        {
            candidate = Path.Combine(keep, "independent-hard-link.wav");
            Assert.IsTrue(CreateHardLinkW(candidate, wave, IntPtr.Zero), $"専有媒体のハードリンク作成: {Marshal.GetLastWin32Error()}");
        }

        string chart = Path.Combine(keep, "local.bmson");
        string name = System.Text.Json.JsonSerializer.Serialize(candidate.Replace('\\', '/'));
        File.WriteAllText(chart, """{"info":{"init_bpm":120,"resolution":240},"sound_channels":[{"name":RESOURCE,"notes":[{"y":960,"x":0}]},{"name":"absent.wav","notes":[{"y":480,"x":0}]}]}"""
            .Replace("RESOURCE", name, StringComparison.Ordinal));
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), resolvePhysicalDirectory: ResolveDirectory);
        var target = new DuplicateAudioInspectionTarget("test", keep, [], [], ["hit"], [], true);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            using DuplicateAudioPreviewPair pair = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
            Assert.AreEqual(candidate, pair.A.UsedPaths?.Values.Single());
            if (observation == "unknown")
            {
                Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, pair.B.Failure);
                Assert.IsNull(pair.B.Audio);
                Assert.IsNull(pair.Waves.Residual);
                Assert.IsEmpty(pair.ReportedInputs(), "Bの配置が未確定なら、Aの欠落を片版だけと断定しない。");
            }
            else
            {
                Assert.AreEqual(observation == "same" ? alternate : candidate, pair.B.UsedPaths?.Values.Single());
                if (observation == "same")
                {
                    float[] a = Samples(pair.A), b = Samples(pair.B);
                    int common = Math.Min(a.Length, b.Length);
                    Assert.IsFalse(a.AsSpan(0, common).SequenceEqual(b.AsSpan(0, common)), "曲の長さだけでなく共通区間の出音が変わる。");
                }
                else { CollectionAssert.AreEqual(Samples(pair.A), Samples(pair.B)); }
            }
            Assert.IsTrue(File.Exists(wave) && File.Exists(ogg) && File.Exists(candidate));
        }
        finally { BassAudioRuntime.Shutdown(); }

        string ResolveDirectory(string path, bool allowUncreated)
        {
            if (string.Equals(path, separate, StringComparison.OrdinalIgnoreCase))
            {
                // 書込・読取はローカルの専有データのまま。OSが返す物理位置だけを代替します。
                if (observation == "same") { return LongPathFileSystem.ResolvePhysicalDirectoryPath(keep, allowUncreated); }
                if (observation == "unknown") { return @"\Device\Mup\unverified-host\share\audio"; }
            }
            return LongPathFileSystem.ResolvePhysicalDirectoryPath(path, allowUncreated);
        }
    }

    /// <summary>無関係な長名の移動があっても、欠落した通常WAVはOGGへ進み、短縮名風の実名はその音で鳴る。元と仮想配置を混同しない。</summary>
    [TestMethod]
    [DataRow("kick.wav")]
    [DataRow("fx~1.wav")]
    public void OrdinaryResourceUsesTheProjectedFileOrOgg(string name)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = Directory.CreateDirectory(workspace.GetPath("keep")).FullName;
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        string reference = Directory.CreateDirectory(workspace.GetPath("reference")).FullName;
        string picture = Path.Combine(source, "unrelated long image name.png");
        File.WriteAllBytes(picture, [31, 41]);
        string ogg = Path.Combine(keep, "kick.ogg");
        File.Copy(OggFixture, ogg);
        string expected = name == "kick.wav" ? ogg : WriteWave(Path.Combine(source, name), 48000, 1, Noise(4010, 27));
        byte[] original = File.ReadAllBytes(expected);
        string chart = WriteChart(keep, name);
        string referenceName = Path.GetFileName(expected);
        File.Copy(expected, Path.Combine(reference, referenceName));
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            using DuplicateAudioPreviewPair normal = maker.RenderChart(new("reference", reference, [], [], [], [], true),
                WriteChart(reference, referenceName), false, false, settings, CancellationToken.None);
            using DuplicateAudioPreviewPair pair = maker.RenderChart(new("test", keep, [source], [], ["kick"], [], true),
                chart, false, false, settings, CancellationToken.None);
            Assert.AreEqual(expected, pair.A.UsedPaths?.Values.Single());
            Assert.AreEqual(expected, pair.B.UsedPaths?.Values.Single());
            CollectionAssert.AreEqual(Samples(normal.A), Samples(pair.A));
            CollectionAssert.AreEqual(Samples(normal.A), Samples(pair.B));
            Assert.IsFalse(File.Exists(Path.Combine(keep, name)));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(expected));
            CollectionAssert.AreEqual(new byte[] { 31, 41 }, File.ReadAllBytes(picture));
        }
        finally { BassAudioRuntime.Shutdown(); }

        static string WriteChart(string folder, string resource)
        {
            string path = Path.Combine(folder, "test.bms");
            File.WriteAllText(path, $"#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 {resource}\n#00101:01\n");
            return path;
        }
    }

    /// <summary>別の親の通常ファイルが上流で候補を塞ぐならbasenameの実PCMへ進み、同じ配置でも物理位置が未確認なら後続の音へ進まない。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AnOutsideFileAncestorAllowsTheNormalBasenameFallback(bool physicallyOutside)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), outside = workspace.GetPath("outside");
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        Directory.CreateDirectory(outside);
        string blocker = Path.Combine(outside, "block");
        File.WriteAllBytes(blocker, [17, 21]);
        string fallback = WriteWave(Path.Combine(keep, "kick.wav"), 48000, 1, Noise(4650, 73));
        var target = new DuplicateAudioInspectionTarget("test", keep, [source], [], [], [], true);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), resolvePhysicalDirectory: ResolveDirectory);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            using DuplicateAudioPreviewPair pair = Render("../outside/block/mid/kick.wav");
            if (physicallyOutside)
            {
                using DuplicateAudioPreviewPair normal = Render("kick.wav");
                Assert.AreEqual(fallback, pair.A.UsedPaths?.Values.Single());
                Assert.AreEqual(fallback, pair.B.UsedPaths?.Values.Single());
                CollectionAssert.AreEqual(Samples(normal.A), Samples(pair.A));
                CollectionAssert.AreEqual(Samples(normal.A), Samples(pair.B));
            }
            else
            {
                Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, pair.A.Failure);
                Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, pair.B.Failure);
                Assert.IsNull(pair.Waves.Residual);
            }
            CollectionAssert.AreEqual(new byte[] { 17, 21 }, File.ReadAllBytes(blocker));
        }
        finally { BassAudioRuntime.Shutdown(); }

        DuplicateAudioPreviewPair Render(string resource)
        {
            string chart = Path.Combine(keep, "test.bms");
            File.WriteAllText(chart, $"#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 {resource}\n#00101:01\n");
            return maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
        }

        string ResolveDirectory(string path, bool allowUncreated)
            => !physicallyOutside && path.Equals(outside, StringComparison.OrdinalIgnoreCase) ? @"\Device\Mup\unverified-host\share\outside"
                : LongPathFileSystem.ResolvePhysicalDirectoryPath(path, allowUncreated);
    }

    /// <summary>実整理後の両版と仮想曲PCMを照合します。所持済みや移動元で削除される譜面は公開せず、必須譜面が欠ける移動元は採用しません。</summary>
    [TestMethod]
    [DataRow("winners")]
    [DataRow("already-owned")]
    [DataRow("source-duplicate")]
    [DataRow("missing-required")]
    public void PreviewMatchesOrganizedWavAndOggForAnInspectedGroup(string scenario)
    {
        var scope = new ApplicationDatabaseScope();
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        bool alreadyOwned = scenario == "already-owned";
        bool sourceDuplicate = scenario == "source-duplicate";
        string hit = alreadyOwned ? Path.Combine("same_.bms", "hit") : sourceDuplicate ? Path.Combine("audio", "hit") : "hit";
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        DateTime time = new(2024, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        try
        {
            WithLibrary((library, keep, sources, charts) =>
            {
                string[] folders = [keep, .. sources];
                object group = new();
                DuplicateMergeGroupInspection inspection = new DuplicateMergeSafetyInspector(library).Inspect(new DuplicateMergeInspectionRequest(
                    folders, [], new DuplicateMergeFolderIndex([(group, folders)]), group, SizeAndTimeOnly: false, AudioEquivalence: false));
                DuplicateMergeVerificationResult verified = inspection.Evaluate(keep);
                Assert.IsTrue(verified.Stage is DuplicateMergeVerificationStage.Safe or DuplicateMergeVerificationStage.Caution, verified.Stage.ToString());
                string[] collisions = [.. verified.WavOggCollisionNames];
                CollectionAssert.AreEqual(new[] { hit }, collisions);
                var target = new DuplicateAudioInspectionTarget("test", keep, sources, charts, collisions, [], true);
                var current = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), captureMergeInputs: library.CaptureDuplicateAudioMergeInputs);

                if (scenario == "missing-required")
                {
                    File.Delete(charts[1].Path);
                    Assert.IsTrue(File.Exists(Path.Combine(sources[0], "hit.wav")), "旧移動元には誤って採用しうる素材が残る。");
                    DuplicateAudioPreviewException failure = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() =>
                        current.RenderChart(target, charts[0].Path, true, false, settings, CancellationToken.None).Dispose());
                    Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, failure.Reason);
                    Assert.AreEqual(charts[1].Path, failure.Detail);
                    return;
                }

                if (alreadyOwned)
                {
                    CollectionAssert.AreEqual(File.ReadAllBytes(charts[0].Path), File.ReadAllBytes(charts[1].Path));
                    string key = ChartLookupKey.GetPrimaryHash(charts[0]);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(key));
                    Assert.AreEqual(key, ChartLookupKey.GetPrimaryHash(charts[1]));
                    Assert.IsFalse(Directory.Exists(Path.Combine(keep, "same_.bms")));
                }
                if (sourceDuplicate)
                {
                    CollectionAssert.AreEqual(File.ReadAllBytes(charts[^2].Path), File.ReadAllBytes(charts[^1].Path));
                    string key = ChartLookupKey.GetPrimaryHash(charts[^2]);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(key));
                    Assert.AreEqual(key, ChartLookupKey.GetPrimaryHash(charts[^1]));
                    Assert.AreEqual(2, charts.Count(chart => key == ChartLookupKey.GetPrimaryHash(chart)));
                    Assert.IsTrue(File.GetLastWriteTimeUtc(charts[^2].Path) < File.GetLastWriteTimeUtc(charts[^1].Path));
                }
                using DuplicateAudioPreviewPair virtualPair = current.RenderChart(target, charts[0].Path, true, false, settings, CancellationToken.None);
                string winner = Path.Combine(sources[alreadyOwned ? 1 : 0], hit + ".wav"), ogg = Path.Combine(sources[^1], hit + ".ogg");
                Assert.IsNull(virtualPair.A.Failure, virtualPair.A.Detail);
                Assert.IsNull(virtualPair.B.Failure, virtualPair.B.Detail);
                CollectionAssert.Contains(virtualPair.A.UsedPaths?.Values.ToArray(), winner);
                CollectionAssert.Contains(virtualPair.B.UsedPaths?.Values.ToArray(), ogg);
                if (alreadyOwned)
                {
                    foreach (DuplicateAudioPreviewSide side in new[] { virtualPair.A, virtualPair.B })
                    {
                        CollectionAssert.Contains(side.UsedPaths?.Values.ToArray(), Path.Combine(sources[0], "carry.wav"),
                            "譜面を一件も移動しない移動元の通常音源も採用する。");
                    }
                }
                if (alreadyOwned || sourceDuplicate)
                {
                    foreach (DuplicateAudioPreviewSide side in new[] { virtualPair.A, virtualPair.B })
                    {
                        CollectionAssert.Contains(side.UsedPaths?.Values.ToArray(), Path.Combine(keep, "kick.ogg"),
                            "配置しない長名譜面は、欠落の kick.wav を不確定にしない。");
                    }
                }
                if (sourceDuplicate)
                {
                    Assert.IsTrue(File.Exists(charts[^2].Path) && File.Exists(charts[^1].Path), "仮想比較は移動元の譜面を変更しない。");
                }
                Assert.IsTrue(virtualPair.Waves.Residual?.Rms > 0);
                CompareRealEdition(true, virtualPair.A, File.ReadAllBytes(winner));
                CompareRealEdition(false, virtualPair.B, File.ReadAllBytes(ogg));
                Assert.IsTrue(File.Exists(winner) && File.Exists(ogg));
                Assert.IsFalse(File.Exists(Path.Combine(keep, hit + ".ogg")));
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        void CompareRealEdition(bool keepWav, DuplicateAudioPreviewSide expected, byte[] expectedContents)
        {
            WithLibrary((library, keep, sources, charts) =>
            {
                string keptExt = keepWav ? ".wav" : ".ogg", discardedExt = keepWav ? ".ogg" : ".wav";
                var cleanup = new DuplicateBatchAudioCollisionCleanup(discardedExt, [hit]);
                var request = new DuplicateBatchOrganizeRequest([new DuplicateBatchOrganizeGroup(keep, sources, cleanup)],
                    DuplicateOrganizeDeleteMethod.DeletePermanently);
                DuplicateBatchOrganizeGroupResult organized = library.OrganizeDuplicateGroups(request, 1, new LibraryOperationNotices(), null, CancellationToken.None).Groups.Single();
                Assert.AreEqual(DuplicateBatchOrganizeGroupStatus.Completed, organized.Status);
                CollectionAssert.AreEqual(sources, organized.MergedSources.ToArray());
                Assert.AreEqual(1, organized.DeletedAudioCount);
                if (sourceDuplicate)
                {
                    Assert.AreEqual(1, organized.DeletedChartCount);
                    Assert.IsTrue(File.Exists(Path.Combine(keep, Path.GetFileName(charts[^2].Path))));
                    Assert.IsFalse(File.Exists(Path.Combine(keep, Path.GetFileName(charts[^1].Path))));
                    Assert.IsFalse(File.Exists(charts[^1].Path));
                }
                Assert.IsFalse(File.Exists(Path.Combine(keep, hit + discardedExt)));
                string adopted = Path.Combine(keep, hit + keptExt);
                CollectionAssert.AreEqual(expectedContents, File.ReadAllBytes(adopted));

                var actual = new DuplicateAudioInspectionTarget("organized", keep, [], [], [], [], true);
                using DuplicateAudioPreviewPair actualPair = maker.RenderChart(actual, charts[0].Path, false, false, settings, CancellationToken.None);
                CollectionAssert.Contains(actualPair.A.UsedPaths?.Values.ToArray(), adopted);
                if (alreadyOwned || sourceDuplicate)
                {
                    CollectionAssert.Contains(actualPair.A.UsedPaths?.Values.ToArray(), Path.Combine(keep, "kick.ogg"));
                }
                CollectionAssert.AreEqual(Samples(expected), Samples(actualPair.A));
            });
        }

        void WithLibrary(Action<TestBmsLibrary, string, string[], ChartFile[]> run)
        {
            WithTemporarySongDb(scope, dbPath =>
            {
                string root = Path.Combine(Path.GetDirectoryName(dbPath)!, "library");
                string[] names = alreadyOwned ? ["keep", "source-a", "source-b", "source-c"] : ["keep", "source-a", "source-b"];
                string[] folders = [.. names.Select(folder => Directory.CreateDirectory(Path.Combine(root, folder)).FullName)];
                File.SetLastWriteTimeUtc(WriteWave(Path.Combine(folders[2], hit + ".wav"), 48000, 1, Noise(5000, 46)), time.AddMinutes(1).AddSeconds(1));
                string ogg = Path.Combine(folders[^1], hit + ".ogg");
                Directory.CreateDirectory(Path.GetDirectoryName(ogg)!);
                File.Copy(OggFixture, ogg);
                if (!alreadyOwned)
                {
                    File.SetLastWriteTimeUtc(WriteWave(Path.Combine(folders[0], hit + ".wav"), 48000, 1, Noise(8000, 91)), time);
                    File.SetLastWriteTimeUtc(WriteWave(Path.Combine(folders[1], hit + ".wav"), 48000, 1, Noise(5000, 32)), time.AddMinutes(1));
                }
                else
                {
                    WriteWave(Path.Combine(folders[1], "carry.wav"), 48000, 1, Noise(3810, 42));
                }
                if (alreadyOwned || sourceDuplicate) { File.Copy(OggFixture, Path.Combine(folders[0], "kick.ogg")); }

                var charts = new List<ChartFile>();
                for (int i = 0; i < folders.Length; i++)
                {
                    string chartName = alreadyOwned && i < 2 ? "same.bms" : $"song{i}.bms";
                    string title = alreadyOwned && i < 2 ? "same" : $"test {i}";
                    string notes = $"#WAV01 {hit.Replace('\\', '/')}.wav\n#00101:01\n";
                    if (alreadyOwned && i < 2) { notes += "#WAV02 carry.wav\n#00201:02\n"; }
                    if ((alreadyOwned && i < 2) || (sourceDuplicate && i == 0)) { notes += "#WAV03 kick.wav\n#00301:03\n"; }
                    charts.Add(Chart(folders[i], chartName, $"#PLAYER 1\n#TITLE {title}\n#BPM 120\n{notes}"));
                }
                if (alreadyOwned)
                {
                    const string guide = "#PLAYER 1\n#TITLE guide\n#BPM 120\n";
                    charts.Add(Chart(folders[0], "long matching chart name.bms", guide));
                    charts.Add(Chart(folders[1], "long incoming chart name.bms", guide));
                }
                if (sourceDuplicate)
                {
                    const string guide = "#PLAYER 1\n#TITLE source guide\n#BPM 120\n";
                    charts.Add(Chart(folders[1], "dup.bms", guide));
                    charts.Add(Chart(folders[1], "long duplicate chart name.bms", guide));
                    File.SetLastWriteTimeUtc(charts[^2].Path, time);
                    File.SetLastWriteTimeUtc(charts[^1].Path, time.AddMinutes(1));
                }
                ChartFile[] owned = [.. charts];
                var options = new BmsLibraryOptionsSnapshot { EnableSmartComponentOverwrite = true, BMSInstallDir = root };
                var library = new TestBmsLibrary(scope, dbPath, null, null, new TestFileMutationService(),
                    new RecordingDialogService(), new TestUiScheduler(() => null), () => options, settings: TestBmsFactory.CreateRootSettings([root]))
                { BmsCharts = owned };
                try
                {
                    var gateway = new BmsLibraryDbGateway(scope, new BmsDatabaseLoadOptions(true, true, true), dbPath);
                    gateway.UpsertSongs(owned);
                    LibraryResourceIndexTestSupport.GetOwner(library).Replace(
                        LibraryResourceIndex.CreateFromScanResult(ChartDirectoryScanBuilder.BuildFromRoots([root])));
                    run(library, folders[0], folders[1..], owned);
                }
                finally { library.RequestShutdown("preview-organized-audio-fixture"); }
            });
        }

        static ChartFile Chart(string folder, string filename, string text)
        {
            string path = Path.Combine(folder, filename);
            File.WriteAllText(path, text);
            return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path));
        }
    }

    private static float[] Samples(DuplicateAudioPreviewSide side)
        => side.Audio?.Memory?.Samples.ToArray() ?? throw new AssertFailedException($"{side.Failure}: {side.Detail}");

    /// <summary>発音後にBGAだけが続く場合は、使用しない素材の差もBGA側の譜面長も曲のPCMへ反映しない。</summary>
    [TestMethod]
    public void AudioEndDeterminesBudgetAndUnusedSoundsDoNotChangePcm()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("bga-tail");
        WriteWave(Path.Combine(folder, "unused.wav"), 48000, 1, Noise(8000, seed: 22));
        File.Copy(OggFixture, Path.Combine(folder, "unused.ogg"));
        WriteWave(Path.Combine(folder, "short.wav"), 48000, 1, Noise(16000, seed: 18));
        string chart = Path.Combine(folder, "test.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 short.wav\n#BMP01 end.png\n#00101:01\n#22004:01\n");
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], ["unused"], [], true);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            DuplicateAudioPreviewPair result = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
            CollectionAssert.AreEqual(Samples(result.A), Samples(result.B));
            Assert.IsTrue(result.Waves.Duration is > 2 and < 10);
            Assert.IsNull(BassAudioPlayer.ActiveSession);
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>保護された同名の勝者は鳴らせるが、未確定の連番先への参照は通常の欠落扱いや内部失敗にしない。</summary>
    [TestMethod]
    public void ChartPreviewPlaysRetainedProtectedFileButDoesNotAssumeNumberedAlias()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("keep"), other = workspace.GetPath("other");
        string existing = WriteWave(Path.Combine(folder, "voice.txt"), 48000, 1, Noise(16000, seed: 18));
        WriteWave(Path.Combine(other, "voice.txt"), 48000, 1, Noise(8000, seed: 22));
        string chart = Path.Combine(folder, "test.bms");
        const string text = "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 voice.txt\n#00101:01\n";
        File.WriteAllText(chart, text);
        var target = new DuplicateAudioInspectionTarget("test", folder, [other], [], [], [], true);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            DuplicateAudioPreviewPair result = maker.RenderChart(target, chart, true, true, settings, CancellationToken.None);
            Assert.AreEqual(existing, result.A.UsedPaths?.Values.Single());
            Assert.AreEqual(existing, result.B.UsedPaths?.Values.Single());
            CollectionAssert.AreEqual(Samples(result.A), Samples(result.B));

            string unknown = Path.Combine(folder, "numbered.bms");
            File.WriteAllText(unknown, text.Replace("voice.txt", "voice(1).txt", StringComparison.Ordinal));
            result = maker.RenderChart(target, unknown, true, true, settings, CancellationToken.None);
            Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, result.A.Failure);
            Assert.AreEqual(Path.Combine(folder, "voice(1).txt"), result.A.Detail);
            Assert.AreEqual(DuplicateAudioPreviewFailure.Placement, result.B.Failure);
            Assert.IsNull(result.Waves.Residual);
            Assert.IsFalse(File.Exists(result.A.Detail));
            Assert.IsNull(BassAudioPlayer.ActiveSession);
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>KEEPで実際には開けない綴りは曲の音にならず、通常の候補順でbasenameの異なるWAV/OGGを鳴らす。正しい綴りなら元の同じ音を鳴らす。</summary>
    [TestMethod]
    public void CaseSensitiveMissingCandidateKeepsNormalSongFallback()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string keep = workspace.GetPath("keep"), mix = Path.Combine(keep, "mix");
        CaseSensitiveDirectoryFixture.Enable(mix);
        string correct = WriteWave(Path.Combine(mix, "Beat.wav"), 48000, 1, Noise(6000, seed: 7));
        string wav = WriteWave(Path.Combine(keep, "beat.wav"), 48000, 1, Noise(9000, seed: 23));
        string ogg = Path.Combine(keep, "beat.ogg");
        File.Copy(OggFixture, ogg);
        string source = Directory.CreateDirectory(workspace.GetPath("source")).FullName;
        var target = new DuplicateAudioInspectionTarget("test", keep, [source], [], ["beat"], [], true);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer());
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            Assert.IsFalse(File.Exists(Path.Combine(mix, "beat.wav")));
            using DuplicateAudioPreviewPair fallback = Render("beat");
            Assert.AreEqual(wav, fallback.A.UsedPaths?.Values.Single());
            Assert.AreEqual(ogg, fallback.B.UsedPaths?.Values.Single());
            Assert.IsTrue(fallback.Waves.Residual?.Rms > 0);
            using DuplicateAudioPreviewPair exact = Render("Beat");
            Assert.AreEqual(correct, exact.A.UsedPaths?.Values.Single());
            Assert.AreEqual(correct, exact.B.UsedPaths?.Values.Single());
            CollectionAssert.AreEqual(Samples(exact.A), Samples(exact.B));
        }
        finally { BassAudioRuntime.Shutdown(); }

        DuplicateAudioPreviewPair Render(string name)
        {
            // BMSの資源登録は小文字化する。2種類の綴りをloaderへそのまま渡すBMSONで確かめる。
            string chart = Path.Combine(keep, "chart.bmson");
            File.WriteAllText(chart, """{"info":{"init_bpm":120,"resolution":240},"sound_channels":[{"name":"mix/NAME.wav","notes":[{"y":960,"x":0}]}]}"""
                .Replace("NAME", name, StringComparison.Ordinal));
            return maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string target, IntPtr securityAttributes);

    /// <summary>どちらのデッキもタイマー前の自然終端で先頭へ戻す。一時停止・範囲外の切替・明示シークでは位置を巻き戻さない。</summary>
    /// <remarks>実デッキのボタンと無音出力を使い、短い側の末尾を消費した同じDispatcherターンで次の操作を渡す。</remarks>
    [TestMethod]
    public void MaterialEndRewindsTheSharedCursorWithoutChangingPauseOrOutOfRangeSwitch()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("material-end");
        // 先頭と後半で左右の値を変え、次の実出力が末尾の続きではないことを区別する。
        float[] samples = new float[72000];
        for (int i = 0; i < samples.Length; i += 2)
        {
            samples[i] = i < 12000 ? .375f : -.25f;
            samples[i + 1] = i < 12000 ? -.125f : .5f;
        }
        WriteWave(Path.Combine(folder, "hit.wav"), 48000, 2, samples);
        File.Copy(OggFixture, Path.Combine(folder, "hit.ogg"));
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(folder, null));
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], inspection.CollisionNames, inspection.PairDiagnostics, true);
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow();
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([target]);
                    Wait(window, "最初に選ばれた素材の準備");
                    var deck = (DuplicateAudioDeck)window.FindName("materials");
                    var seek = (Slider)deck.FindName("seek");
                    ToggleButton playPause = PlayPause(deck);
                    Assert.IsTrue(Side(deck, false).IsChecked == true);
                    seek.Value = .25;
                    Click(playPause);
                    Wait(window, "素材Aの途中から開始");
                    ClaimMarker(-.25f, .5f);
                    Click(playPause);
                    Wait(window, "手動一時停止");
                    Assert.AreEqual(.25 + MarkerFrames / 48000d, deck.Position, .002);

                    seek.Value = .5;
                    Click(playPause);
                    Wait(window, "長い素材Aを再生");
                    Assert.IsFalse(Side(deck, true).IsEnabled, "短い素材は範囲外なので切り替えられない。");
                    Assert.AreEqual(.5, deck.Position, .001);
                    Assert.IsTrue(IsPlaying(deck) && Side(deck, false).IsChecked == true);
                    Assert.IsFalse(((TextBox)deck.FindName("actionError")).IsVisible);
                    ClaimMarker(-.25f, .5f);

                    double nearEnd = DuplicateAudioWaveforms.Seconds(deck.Pair!.B.Audio) - .025;
                    ReachEndBeforeTick();
                    Click(Side(deck, false));
                    Wait(window, "タイマー処理前に他方へ切替");
                    Assert.AreEqual(0d, deck.Position);
                    ClaimMarker(.375f, -.125f);

                    ReachEndBeforeTick();
                    Click(playPause);
                    Wait(window, "自然終端直後の一時停止");
                    Assert.IsFalse(IsPlaying(deck));
                    Assert.AreEqual(0d, deck.Position);
                    Click(Side(deck, false));
                    ReplayFromHead("終端直後の一時停止を経た素材");

                    var song = (DuplicateAudioDeck)window.FindName("song");
                    // 両版で同じ48 kHzステレオPCMを採用した準備済みの曲を、素材の先頭とは違う音から試聴する。
                    DuplicateAudioPreviewSide side = deck.Pair.A;
                    song.ShowPair(new(side, side, DuplicateAudioWaveforms.CreatePcm(side.Audio, side.Audio, CancellationToken.None)), .25);
                    ReachEndBeforeTick();
                    Click(PlayPause(song));
                    Wait(window, "素材終端直後に準備済みの曲を試聴");
                    Assert.IsTrue(IsPlaying(song) && !IsPlaying(deck));
                    ClaimMarker(-.25f, .5f);
                    Assert.AreEqual(0d, deck.Position);
                    double songEnd = DuplicateAudioWaveforms.Seconds(side.Audio);
                    ((Slider)song.FindName("seek")).Value = songEnd - .025;
                    ConsumeShortRemainder();
                    Assert.IsTrue(IsPlaying(song), "曲の終端をタイマーはまだ処理していない。");
                    Click(Side(deck, false));
                    ReplayFromHead("タイマー処理前の曲終端から素材へ切替");
                    Assert.AreEqual(0d, song.Position, "曲の位置は素材へ切り替える直前に先頭へ戻る。");

                    ReachEndBeforeTick();
                    seek.Value = .5;
                    Wait(window, "自然終端直後の明示シーク");
                    Assert.AreEqual(.5, deck.Position);
                    Assert.IsFalse(playPause.IsEnabled, "短い側を選んだまま範囲外へシークすると再生できない。");
                    Click(Side(deck, false));
                    Assert.IsFalse(IsPlaying(deck));
                    Click(playPause);
                    Wait(window, "明示した時刻からの試聴");
                    ClaimMarker(-.25f, .5f);

                    seek.Value = nearEnd;
                    Click(Side(deck, true));
                    Wait(window, "短い素材の終端をタイマーで処理");
                    FinishShortRemainder(window, deck);
                    Assert.AreEqual(0d, deck.Position);
                    Click(Side(deck, false));
                    ReplayFromHead("タイマーが終端を処理した後の素材");

                    void ReachEndBeforeTick()
                    {
                        seek.Value = nearEnd;
                        if (!IsPlaying(deck))
                        {
                            Click(Side(deck, true));
                            Click(playPause);
                        }
                        else { Click(Side(deck, true)); }
                        Wait(window, "同じ位置から短い素材へ切替");
                        ConsumeShortRemainder();
                        Assert.IsTrue(IsPlaying(deck), "窓はまだタイマーで自然終端を処理していない。");
                    }

                    void ReplayFromHead(string stage)
                    {
                        Click(playPause);
                        Wait(window, stage);
                        Assert.AreEqual(0d, deck.Position);
                        ClaimMarker(.375f, -.125f);
                    }
                }
                finally
                {
                    window.Close();
                    Wait(window, "素材試聴の回収");
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }
    }

    /// <summary>曲のA・Bは同じ時刻を実出力で引き継ぎ、セッションを共有する。音量合わせは再生中の大きい側だけに効き、表示の初期化で解放前の出力を変えない。</summary>
    [TestMethod]
    public void AAndBStartAtSameCursorAndUseOneOwnedSession()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var stereo = AudioChannelLayout.CreateStandard(2);
        const float leftA = .4f, rightA = -.15f, leftB = -1.2f, rightB = .25f;
        var a = new DuplicateAudioPreviewPcm(new DecodedAudio(48000, stereo, Marker(leftA, rightA)));
        string path = workspace.GetPath("right.pcm");
        File.WriteAllBytes(path, MemoryMarshal.AsBytes(Marker(leftB, rightB).AsSpan()).ToArray());
        var b = new DuplicateAudioPreviewPcm(new FloatPcmFile(path, new AudioPcmFormat(48000, stereo, 48000)));
        var waves = DuplicateAudioWaveforms.CreatePcm(a, b, CancellationToken.None);
        var pair = new DuplicateAudioPreviewPair(new(a), new(b), waves);
        double protection = .98 / Math.Abs(leftB);
        double match = Math.Sqrt((leftA * leftA + rightA * rightA) / (leftB * leftB + rightB * rightB));
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                int opens = 0;
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow(() => opens++);
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var deck = (DuplicateAudioDeck)window.FindName("song");
                    var level = (CheckBox)deck.FindName("level");
                    var seek = (Slider)deck.FindName("seek");
                    ToggleButton playPause = PlayPause(deck);
                    RadioButton sideA = Side(deck, false);
                    RadioButton sideB = Side(deck, true);
                    deck.ShowPair(pair);
                    Assert.IsTrue(level.IsVisible && level.IsEnabled && level.IsChecked == false);

                    seek.Value = .625;
                    Click(playPause);
                    Wait(window, "曲Aを途中から開始");
                    ClaimA();
                    Click(sideB);
                    Wait(window, "同じ時刻の曲Bへ切替");
                    ClaimB();
                    Assert.AreEqual(1, opens);
                    Click(playPause);
                    Wait(window, "曲Bの実出力時計から一時停止位置を確定");
                    Assert.AreEqual(.625 + 2 * MarkerFrames / 48000d, deck.Position, .002);

                    Click(sideA);
                    Click(sideB);
                    Assert.IsNull(BassAudioPlayer.ActiveSession, "一時停止中の側変更では再生しない。");
                    Click(playPause);
                    Wait(window, "一時停止位置から曲Bを再開");
                    level.IsChecked = true;
                    ClaimB(match);
                    Click(sideA);
                    Wait(window, "音量合わせを有効にして小さい側へ切替");
                    ClaimA();
                    Click(sideB);
                    Wait(window, "音量合わせを有効にして大きい側へ切替");
                    ClaimB(match);
                    level.IsChecked = false;
                    ClaimB();
                    DuplicateAudioWaveforms shown = deck.Pair!.Waves;
                    int bucket = (int)(.625 * DuplicateAudioEnvelope.BucketCount);
                    Assert.AreEqual(leftB, shown.B!.Buckets[0, bucket].Low, 1e-6);
                    Assert.AreEqual(leftB - leftA, shown.Difference!.Buckets[0, bucket].Low, 1e-6);
                    var difference = (RadioButton)deck.FindName("difference");
                    Click(difference);
                    Assert.IsTrue(difference.IsChecked == true && sideB.IsChecked == true && IsPlaying(deck));
                    Click(sideA);
                    Wait(window, "差分を表示したまま再生側だけ変更");
                    Assert.IsTrue(difference.IsChecked == true && sideA.IsChecked == true && IsPlaying(deck));
                    ClaimA();
                    Click(sideB);
                    Wait(window, "元の再生側へ戻す");
                    Assert.AreEqual(2, opens, "一時停止後の複数回の切替でも、再開した一つの出力だけを使う。");
                    bool admitted = BassAudioRuntime.TryEnterAudioRequest(out IDisposable unavailable);
                    unavailable?.Dispose();
                    Assert.IsFalse(admitted, "試聴を回収する前に、別の論理要求が受付を持てない。");

                    level.IsChecked = true;
                    deck.ShowPair(null);
                    ClaimB(match);
                    deck.ShowPair(pair);
                    Assert.IsFalse(level.IsChecked);
                    Click(playPause);
                    Wait(window, "再表示した曲の終端を確認するため開始");
                    seek.Value = .99;
                    FinishShortRemainder(window, deck);
                    Assert.AreEqual(0d, deck.Position, "曲が自然に終わったら先頭へ戻る。");
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.IsTrue(BassAudioRuntime.TryEnterAudioRequest(out IDisposable available));
                    available.Dispose();
                    using var exclusiveRead = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    Assert.AreEqual(b.PcmByteCount, exclusiveRead.Length);
                }
                finally
                {
                    window.Close();
                    Wait(window, "曲試聴の回収");
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        void ClaimA() => ClaimMarker(leftA * protection, rightA * protection);
        void ClaimB(double attenuation = 1) => ClaimMarker(leftB * protection * attenuation, rightB * protection * attenuation);

        static float[] Marker(float left, float right)
        {
            float[] samples = new float[96000];
            for (int sample = 48000; sample < 90000; sample += 2)
            {
                samples[sample] = left;
                samples[sample + 1] = right;
            }
            return samples;
        }
    }

    /// <summary>同じグループで素材を選んでも曲は継続し、最新素材だけを曲の終端後か明示再生で準備する。別グループを選ぶと曲を解放し、双方の選択側を個別に保つ。</summary>
    /// <remarks>実窓の選択とNull出力のPCMを照合し、素材の選択・停止が別デッキの音声に干渉しないことを確認する。</remarks>
    [TestMethod]
    public void SelectingMaterialsWithinPlayingGroupKeepsSongAndLoadsOnlyTheCurrentPair()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("group"), other = workspace.GetPath("other");
        WritePair(folder, "alpha", 6000, frame => frame < 1800 ? .125f : frame < 2312 ? .25f : .375f);
        WritePair(folder, "beta", 12000, _ => .625f);
        WritePair(folder, "gamma", 16000, _ => -.375f);
        WritePair(other, "other", 10000, _ => .5f);
        try
        {
            DuplicateAudioInspectionTarget group = Inspect(folder, "alpha", "first", "second");
            DuplicateAudioInspectionTarget next = Inspect(other, "other", "next");
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow();
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([group, next]);
                    Wait(window, "最初の素材");
                    var pairs = (DataGrid)window.FindName("pairs");
                    var charts = (ListBox)window.FindName("charts");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    var material = (DuplicateAudioDeck)window.FindName("materials");
                    ToggleButton playMaterial = PlayPause(material);
                    var seek = (Slider)song.FindName("seek");
                    charts.SelectedIndex = 1;
                    object chosen = charts.SelectedItem;
                    Assert.IsNull(song.Pair, "譜面選択だけでは合成しない。");
                    Click(PlayPause(song));
                    Wait(window, "2番目の元譜面で両版を準備して再生");
                    DuplicateAudioPreviewPair rendered = song.Pair ?? throw new AssertFailedException("曲が未準備");
                    double songEnd = DuplicateAudioWaveforms.Seconds(rendered.A.Audio);
                    Assert.IsLessThan(DuplicateAudioWaveforms.Seconds(rendered.B.Audio), songEnd, "試聴するAの方が短い。");
                    seek.Value = 2.025;
                    ClaimMarker(.125, -.125);
                    Select("beta");
                    Assert.IsNull(material.Pair, "旧素材の音と波形は選択と同時に取り下げる。");
                    Assert.IsTrue(IsPlaying(song), "同じグループで素材を選んでも曲は続く。");
                    Click(Side(material, true));
                    Assert.IsTrue(IsPlaying(song) && !IsPlaying(material), "素材側を変更するだけでは曲から切り替えない。");
                    ClaimMarker(.25, -.25);
                    Select("gamma");
                    Assert.AreSame(chosen, charts.SelectedItem);
                    Assert.AreSame(rendered, song.Pair);
                    ClaimMarker(.375, -.375);

                    seek.Value = songEnd - .025;
                    FinishShortRemainder(window, song);
                    Assert.AreEqual(0d, song.Position);
                    Assert.AreEqual(-.375f, material.Pair?.A.Audio?.Memory?.GetSample(0), "自然終端後は最後に選んだ素材だけを自動で準備する。");
                    Assert.IsTrue(playMaterial.IsEnabled);
                    Assert.IsTrue(material.SideB);
                    Assert.IsFalse(song.SideB);
                    Assert.IsNull(BassAudioPlayer.ActiveSession, "行の選択だけでは素材を自動再生しない。");

                    StartSong();
                    Select("beta");
                    Assert.IsTrue(playMaterial.IsEnabled && Side(material, true).IsEnabled);
                    Click(Side(material, false));
                    Assert.IsTrue(IsPlaying(song) && !IsPlaying(material));
                    Click(playMaterial);
                    Wait(window, "曲の途中で明示した素材Aの試聴");
                    Assert.IsTrue(IsPlaying(material));
                    ClaimMarker(.625, -.625);
                    Click(Stop(song));
                    Wait(window, "試聴中の素材と別のデッキを停止");
                    Assert.AreEqual(0d, song.Position);
                    Assert.IsTrue(IsPlaying(material));
                    ClaimMarker(.625, -.625);

                    Click(Side(song, true));
                    Assert.IsFalse(material.SideB);
                    Assert.IsTrue(IsPlaying(material));
                    Click(PlayPause(song));
                    Wait(window, "曲Bへ切替");
                    Select("other");
                    Wait(window, "別グループへの切替");
                    Assert.IsNull(song.Pair);
                    Assert.AreNotSame(chosen, charts.SelectedItem);
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreEqual(.5f, material.Pair?.A.Audio?.Memory?.GetSample(0));
                    Assert.IsTrue(song.SideB);
                    Assert.IsFalse(material.SideB);
                    void StartSong()
                    {
                        seek.Value = 2.025;
                        Click(PlayPause(song));
                        Wait(window, "選択譜面のマーカーから試聴");
                    }
                    void Select(string name)
                    {
                        pairs.SelectedItem = pairs.Items.Cast<DuplicateAudioInspectionWindow.PairRow>().Single(row => row.Name == name);
                        StringAssert.Contains(((TextBox)window.FindName("materialTitle")).Text, name);
                    }
                }
                finally
                {
                    window.Close();
                    Wait(window, "曲と素材の解放");
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        static void WritePair(string parent, string name, int frames, Func<int, float> marker)
        {
            float[] pcm = new float[frames * 2];
            for (int i = 0; i < frames; i++) { pcm[2 * i] = marker(i); pcm[2 * i + 1] = -pcm[2 * i]; }
            WriteWave(Path.Combine(parent, name + ".wav"), 48000, 2, pcm);
            File.Copy(OggFixture, Path.Combine(parent, name + ".ogg"));
        }

        static DuplicateAudioInspectionTarget Inspect(string parent, string sound, params string[] titles)
        {
            AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(parent, null));
            ChartFile[] charts = titles.Select(title =>
            {
                string chart = Path.Combine(parent, title + ".bms");
                File.WriteAllText(chart, $"#PLAYER 1\n#TITLE {title}\n#BPM 120\n#WAV01 {sound}.wav\n#00101:01\n");
                return BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart));
            }).ToArray();
            return new("test", parent, [], charts, inspection.CollisionNames, inspection.PairDiagnostics, true);
        }
    }

    private const int MarkerFrames = 512;

    private static void ClaimMarker(double left, double right)
    {
        float[] buffer = new float[MarkerFrames * 2];
        BassAudioWriter.CreatePcmRenderer().ReadFramesExactly(buffer, 0, MarkerFrames);
        Assert.AreEqual(left, buffer[^2], 1e-5);
        Assert.AreEqual(right, buffer[^1], 1e-5);
    }

    private static DuplicateAudioInspectionWindow CreateNullOutputWindow(Action? opened = null)
    {
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        return new(new DuplicateAudioPreview(new ChartFileOperationSynchronizer()), () => (settings, false, false), static () => false,
            (PlayerSettingsSnapshot _, out BassAudioSession session) =>
            {
                opened?.Invoke();
                OpenNullOutput(settings, out session);
            });
    }

    private static void OpenNullOutput(PlayerSettingsSnapshot _, out BassAudioSession session)
        => BassAudioWriter.InitializeOwnedSession(out session, SampleRate.SAMPLE_RATE_48000Hz, AudioResamplingQuality.Default, NullOutputProcessing.Raw, 1f);

    private static void FinishShortRemainder(DuplicateAudioInspectionWindow window, DuplicateAudioDeck deck)
        => WaitForPlaybackStop(window, deck, ConsumeShortRemainder, "自然終端");

    private static void WaitForPlaybackStop(DuplicateAudioInspectionWindow window, DuplicateAudioDeck deck, Action trigger, string stage)
    {
        ToggleButton playPause = PlayPause(deck);
        Assert.IsTrue(playPause.IsChecked == true);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUnchecked(object sender, RoutedEventArgs args) => stopped.TrySetResult();
        playPause.Unchecked += OnUnchecked;
        try
        {
            trigger();
            TestUiDispatcherHost.AwaitPresentationOnDispatcher(stopped.Task, stage);
            Wait(window, stage + "の音声解放");
        }
        finally { playPause.Unchecked -= OnUnchecked; }
    }

    // 残りが0.1秒未満の音を実ミキサーで終端まで進める。Dispatcherはここでは消化しない。
    private static void ConsumeShortRemainder()
        => BassAudioWriter.CreatePcmRenderer().ReadFrames(new float[9600], 0, 4800);

    private static RadioButton Side(DuplicateAudioDeck deck, bool sideB) => (RadioButton)deck.FindName(sideB ? "sideB" : "sideA");

    private static ToggleButton PlayPause(DuplicateAudioDeck deck) => (ToggleButton)deck.FindName("playPause");

    private static Button Stop(DuplicateAudioDeck deck) => (Button)deck.FindName("stop");

    private static bool IsPlaying(DuplicateAudioDeck deck) => PlayPause(deck).IsChecked == true;

    // タイマーに割り込ませず、チェック更新も含むWPFのクリックを同じDispatcherターンで処理する。
    private static void Click(ButtonBase button)
    {
        Assert.IsTrue(button.IsEnabled, $"{button.Name} を操作できること。");
        MethodInfo handler = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new AssertFailedException("WPFのクリック経路が見つからない。");
        handler.Invoke(button, BindingFlags.DoNotWrapExceptions, binder: null, parameters: null, culture: null);
    }

    private static void Wait(DuplicateAudioInspectionWindow window, string stage)
        => TestUiDispatcherHost.AwaitTaskOnDispatcher(window.WorkCompletion, stage);

    /// <summary>
    /// シークの値の変更は再生を続けたまま移り、マウスで押したまま動かす間は一時停止する。離すと、ドラッグで一時停止した試聴だけを
    /// その位置から一回だけ再開する。解放の完了前に離しても再開を取りこぼさず、範囲外の側は再開しない。
    /// </summary>
    /// <remarks>実窓とNull出力で、再生表示・出力の初期化回数・出力PCMの位置を観測する。ポインター座標はシークの実配置から求める。</remarks>
    [TestMethod]
    public void MouseSeekPausesWhileDraggingAndResumesFromTheReleasedPosition()
    {
        var stereo = AudioChannelLayout.CreateStandard(2);
        var a = new DuplicateAudioPreviewPcm(new DecodedAudio(48000, stereo, Steps(8, .1f)));
        var b = new DuplicateAudioPreviewPcm(new DecodedAudio(48000, stereo, Steps(4, -.15f)));
        var waves = DuplicateAudioWaveforms.CreatePcm(a, b, CancellationToken.None);
        var pair = new DuplicateAudioPreviewPair(new(a), new(b), waves);
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                int opens = 0;
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow(() => opens++);
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var deck = (DuplicateAudioDeck)window.FindName("song");
                    var seek = (Slider)deck.FindName("seek");
                    ToggleButton playPause = PlayPause(deck);
                    deck.ShowPair(pair);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Click(playPause);
                    Wait(window, "曲Aを先頭から開始");

                    seek.Value = 1.125;
                    ReleaseMouse(seek);
                    Wait(window, "動かさずに離す");
                    Assert.IsTrue(IsPlaying(deck), "位置を移すだけでは一時停止しない。");
                    Assert.AreEqual(1, opens);
                    ClaimA(1.125);

                    deck.SeekDragFromPoint(PointAt(seek, .625));
                    Wait(window, "押したまま動かして一時停止");
                    Assert.IsFalse(IsPlaying(deck));
                    Assert.IsNull(BassAudioPlayer.ActiveSession, "ドラッグ中の一時停止も出力を解放する。");
                    Assert.AreEqual(.625, deck.Position, .01);
                    deck.SeekDragFromPoint(PointAt(seek, 1.625));
                    Wait(window, "一時停止したまま位置だけを移す");
                    Assert.IsFalse(IsPlaying(deck));
                    Assert.AreEqual(1.625, deck.Position, .01);
                    Assert.AreEqual(1, opens);
                    ReleaseMouse(seek);
                    Wait(window, "離した位置から再開");
                    Assert.IsTrue(IsPlaying(deck));
                    Assert.AreEqual(2, opens, "終了の通知が重なっても再開は一回だけ。");
                    ClaimA(1.625);

                    deck.SeekDragFromPoint(PointAt(seek, .375));
                    ReleaseMouse(seek);
                    Wait(window, "解放の完了前に離した一時停止");
                    Wait(window, "解放の完了後の再開");
                    Assert.IsTrue(IsPlaying(deck), "解放の完了前に離しても再開する。");
                    Assert.AreEqual(3, opens);
                    ClaimA(.375);

                    Click(playPause);
                    Wait(window, "ボタンで一時停止");
                    deck.SeekDragFromPoint(PointAt(seek, .875));
                    ReleaseMouse(seek);
                    Wait(window, "一時停止中のドラッグ");
                    Assert.IsFalse(IsPlaying(deck), "ドラッグ前から止まっていれば再開しない。");
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreEqual(.875, deck.Position, .01);

                    Click(Side(deck, true));
                    Click(playPause);
                    Wait(window, "短い曲Bを開始");
                    Assert.AreEqual(4, opens);
                    ClaimMarker(Level(4, -.15f, .875) * waves.OutputGain, -Level(4, -.15f, .875) / 2 * waves.OutputGain);
                    deck.SeekDragFromPoint(PointAt(seek, 1.375));
                    ReleaseMouse(seek);
                    Wait(window, "曲Bの範囲外で離す");
                    Wait(window, "範囲外の再開を見送る");
                    Assert.IsFalse(IsPlaying(deck), "範囲外の側は再開しない。");
                    Assert.IsTrue(deck.SideB, "反対側へ自動で切り替えない。");
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreEqual(4, opens);
                }
                finally
                {
                    window.Close();
                    Wait(window, "シーク後の試聴の回収");
                }

                void ClaimA(double seconds)
                {
                    double left = Level(8, .1f, seconds) * waves.OutputGain;
                    ClaimMarker(left, -left / 2);
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        // 0.25秒ごとに左の値を段階的に変え、出力の位置を値で区別できるステレオPCM。
        static float[] Steps(int count, float step)
        {
            float[] samples = new float[count * 12000 * 2];
            for (int frame = 0; frame < count * 12000; frame++)
            {
                float left = step * (frame / 12000 + 1);
                samples[frame * 2] = left;
                samples[frame * 2 + 1] = -left / 2;
            }
            return samples;
        }

        static float Level(int count, float step, double seconds) => step * (Math.Min(count - 1, (int)(seconds * 4)) + 1);

        static Point PointAt(Slider seek, double seconds)
        {
            var track = (Track)seek.Template.FindName("PART_Track", seek);
            track.UpdateLayout();
            double low = 0, high = track.ActualWidth, y = track.ActualHeight / 2;
            for (int step = 0; step < 40; step++)
            {
                double middle = (low + high) / 2;
                if (track.ValueFromPoint(new Point(middle, y)) < seconds) { low = middle; }
                else { high = middle; }
            }
            return track.TranslatePoint(new Point((low + high) / 2, y), seek);
        }

        // ボタンの解放と捕捉の喪失を重ねて送り、終了の通知が一回にまとまることも確かめる。
        static void ReleaseMouse(Slider seek)
        {
            seek.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent
            });
            seek.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.LostMouseCaptureEvent });
        }
    }

    /// <summary>
    /// 三つの段はどの高さでも重ならない。高さが足りないときは、表を見出しと4行まで縮め、次に譜面の比較の要約と採用元だけを
    /// 枠の内側でスクロールさせ、それでも足りないときだけウィンドウ全体をスクロールする。十分な高さでは譜面の比較が内容に合わせて伸びる。
    /// </summary>
    /// <remarks>音声は使わず、表示入力を直接与え、段の実際の位置とスクロール量を観測する。高さは十分な高さで測った値から導く。</remarks>
    [TestMethod]
    public void SectionsShrinkInOrderWithoutOverlappingWhenTheWindowIsLowered()
    {
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                const double Tall = 1000;
                DuplicateAudioInspectionWindow window = CreateNullOutputWindow();
                window.SizeToContent = SizeToContent.Manual;
                window.Width = 1030;
                window.Height = Tall;
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var body = (ScrollViewer)window.FindName("body");
                    var pairs = (DataGrid)window.FindName("pairs");
                    var table = (Border)window.FindName("pairsSection");
                    var chart = (Border)window.FindName("chartsSection");
                    var charts = (ListBox)window.FindName("charts");
                    var details = (ScrollViewer)window.FindName("songDetails");
                    var summary = (TextBox)window.FindName("songSummary");
                    var sources = (Expander)window.FindName("changedSources");
                    var sourceText = (TextBox)window.FindName("sourceText");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    var layout = (Panel)VisualTreeHelper.GetParent(table);
                    var viewport = (FrameworkElement)VisualTreeHelper.GetParent(layout);
                    var material = (FrameworkElement)layout.Children[0];
                    FrameworkElement[] fixedParts = [.. new[] { "sideA", "playPause", "seek", "separate", "waveBox" }
                        .Select(name => (FrameworkElement)song.FindName(name))];
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    double tableTop = Top(pairs);
                    double tableHeight = table.ActualHeight;
                    double chartHeight = chart.ActualHeight;
                    AssertStacked("十分な高さ");
                    Assert.AreEqual(0d, body.ScrollableHeight, "十分な高さでは全体をスクロールしない。");

                    summary.Text = string.Join(Environment.NewLine, "残差 RMS", "片側だけの末尾");
                    sourceText.Text = string.Join(Environment.NewLine, Enumerable.Range(0, 4).Select(index => "A · source" + index));
                    sources.Visibility = Visibility.Visible;
                    sources.IsExpanded = true;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    double grown = chart.ActualHeight - chartHeight;
                    Assert.IsTrue(grown > 60, "要約と採用元の分だけ譜面の比較が伸びる。");
                    AssertStacked("十分な高さで内容が増えた");
                    Assert.AreEqual(tableTop, Top(pairs), 1, "表の上端は動かない。");
                    Assert.AreEqual(tableHeight - grown, table.ActualHeight, 1, "伸びた分だけ表が縮む。");
                    AssertNoScroll();
                    AssertListMatchesDetails();
                    double materialHeight = material.ActualHeight;
                    double spare = table.ActualHeight - table.MinHeight;
                    double cuttable = details.ExtentHeight;
                    Assert.IsTrue(spare > 40 && cuttable > 60, $"縮める余地を持つ高さから始める（表の余り {spare}、内側へ移せる高さ {cuttable}）。");

                    double before = table.ActualHeight;
                    chartHeight = chart.ActualHeight;
                    Lower(Tall - spare / 2, "表が縮む範囲");
                    Assert.AreEqual(before - spare / 2, table.ActualHeight, 1, "最初は表だけが縮む。");
                    Assert.AreEqual(chartHeight, chart.ActualHeight, 1);
                    AssertNoScroll();

                    foreach (double part in new[] { .25, .5 })
                    {
                        Lower(Tall - spare - cuttable * part, "表が最小の後");
                        Assert.AreEqual(table.MinHeight, table.ActualHeight, 1, "表は最小の高さを保つ。");
                        Assert.AreEqual(chartHeight - cuttable * part, chart.ActualHeight, 1, "次に譜面の比較が縮む。");
                        Assert.AreEqual(0d, body.ScrollableHeight, 1, "内側で吸収できる間は全体をスクロールしない。");
                        Assert.IsTrue(details.ScrollableHeight > 0 && details.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                            "要約と採用元を内側でスクロールする。");
                        AssertFixedPartsVisible();
                        AssertListMatchesDetails();
                        double[] fixedTops = [.. fixedParts.Select(Top)];
                        details.ScrollToBottom();
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        CollectionAssert.AreEqual(fixedTops, fixedParts.Select(Top).ToArray(), "A/Bから波形までは内側のスクロールで動かない。");
                        Assert.IsTrue(Bottom(sourceText) <= Bottom(details) + .5, "内側のスクロールで採用元の最後の行へ届く。");
                        details.ScrollToTop();
                    }

                    ((Expander)window.FindName("inspectionDetails")).IsExpanded = true;
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    materialHeight = material.ActualHeight;
                    Lower(window.MinHeight, "最小の高さで検査の詳細を開いた");
                    Assert.AreEqual(window.MinHeight, window.ActualHeight, .5);
                    Assert.AreEqual(table.MinHeight, table.ActualHeight, 1);
                    Assert.IsTrue(body.ScrollableHeight > 0, "それでも足りないときだけ全体をスクロールする。");
                    AssertFixedPartsInside();
                    Assert.IsTrue(details.ActualHeight >= ((ViewportFillStackPanel)layout).OverflowMinHeight - .5 && details.ScrollableHeight > 0,
                        "全体をスクロールする場合も、要約と採用元の表示域を残して内側でスクロールする。");
                    details.ScrollToBottom();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(Bottom(sourceText) <= Bottom(details) + .5, "最小の高さでも採用元の最後の行へ届く。");
                    details.ScrollToTop();
                    body.ScrollToTop();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(Top(material) >= -.5, "全体を先頭へスクロールすると素材の比較の上端が見える。");
                    body.ScrollToBottom();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsTrue(Bottom(chart) <= viewport.ActualHeight + .5, "全体を末尾へスクロールすると譜面の比較の下端が見える。");

                    void Lower(double height, string stage)
                    {
                        Assert.IsTrue(height >= window.MinHeight, stage + "の高さはウィンドウの最小以上。");
                        window.Height = height;
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        AssertStacked(stage);
                        Assert.AreEqual(materialHeight, material.ActualHeight, 1, "素材の比較は縮めない。");
                    }

                    // 段の高さだけでは重なりを検出できないため、実際の位置で順序と表の行数を確かめる。
                    void AssertStacked(string stage)
                    {
                        FrameworkElement[] sections = [material, table, chart];
                        Assert.IsTrue(sections.All(section => section.ActualHeight > 0), stage + "：どの段も消えない。");
                        for (int index = 1; index < sections.Length; index++)
                        {
                            Assert.IsTrue(Bottom(sections[index - 1]) <= Top(sections[index]) + .5, stage + "：段が重ならない。");
                        }
                        Assert.IsTrue(Bottom(chart) - Top(material) <= body.ExtentHeight + .5, stage + "：全体のスクロールで最後の段へ届く。");
                        DataGridColumnHeadersPresenter header = FindDescendant<DataGridColumnHeadersPresenter>(pairs)
                            ?? throw new AssertFailedException("表の列見出しが見つからない。");
                        Assert.IsTrue(pairs.ActualHeight - header.ActualHeight - pairs.BorderThickness.Top - pairs.BorderThickness.Bottom
                            >= 4 * pairs.RowHeight - .5, stage + "：表は見出しと4行を表示できる。");
                    }

                    void AssertNoScroll()
                    {
                        Assert.AreEqual(0d, body.ScrollableHeight, "全体をスクロールしない。");
                        Assert.AreEqual(0d, details.ScrollableHeight, "譜面の比較の内側をスクロールしない。");
                        Assert.AreNotEqual(Visibility.Visible, details.ComputedVerticalScrollBarVisibility);
                    }

                    void AssertFixedPartsInside()
                    {
                        foreach (FrameworkElement part in fixedParts)
                        {
                            Assert.IsTrue(Top(part) >= Top(chart) - .5 && Bottom(part) <= Bottom(chart) + .5, part.Name + " は譜面の比較の中にある。");
                        }
                    }

                    void AssertFixedPartsVisible()
                    {
                        AssertFixedPartsInside();
                        foreach (FrameworkElement part in fixedParts)
                        {
                            Assert.IsTrue(Top(part) >= -.5 && Bottom(part) <= viewport.ActualHeight + .5, part.Name + " は表示域にある。");
                        }
                    }

                    void AssertListMatchesDetails()
                    {
                        Assert.AreEqual(Top(song), Top(charts), 1, "譜面の一覧の上端は右側と揃う。");
                        Assert.AreEqual(Bottom(details), Bottom(charts), 1, "譜面の一覧の下端は右側の表示の下端と揃う。");
                    }

                    double Top(FrameworkElement element) => element.TransformToAncestor(viewport).Transform(new Point()).Y;

                    double Bottom(FrameworkElement element) => Top(element) + element.ActualHeight;
                }
                finally
                {
                    window.Close();
                    Wait(window, "配置確認の窓の終了");
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, index);
                if (child is T found) { return found; }
                if (FindDescendant<T>(child) is { } nested) { return nested; }
            }
            return null;
        }
    }

    /// <summary>1版ずつはRAMに収まるが、合計が超える場合にだけ2版目を保存し、完成PCMの全フレームと差を変えない。</summary>
    [TestMethod]
    public async Task TemporaryChartPcmMatchesMemoryWhenOnlyTheSecondSideSpills()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        var admission = new ChartFileOperationSynchronizer();
        try
        {
            using DuplicateAudioPreviewPair memory = new DuplicateAudioPreview(admission)
                .RenderChart(target, chart, false, false, settings, CancellationToken.None);
            DuplicateAudioPreviewPcm wav = memory.A.Audio ?? throw new AssertFailedException("RAM WAV");
            DuplicateAudioPreviewPcm ogg = memory.B.Audio ?? throw new AssertFailedException("RAM OGG");
            string? temporaryFolder = null;
            var maker = new DuplicateAudioPreview(admission, Math.Max(wav.PcmByteCount, ogg.PcmByteCount), (_, storage) =>
                new(() => temporaryFolder = session.Get("comparison"), session.IsManagedPath, storage: storage));
            Assert.IsNull(temporaryFolder);
            using (DuplicateAudioPreviewPair spilled = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None))
            {
                Assert.IsNotNull(spilled.A.Audio?.Memory);
                FloatPcmFile file = spilled.B.Audio?.File ?? throw new AssertFailedException($"一時PCMがありません: {spilled.B.Failure}");
                Assert.IsTrue(File.Exists(file.Path));
                Assert.AreEqual(ogg.PcmByteCount, new FileInfo(file.Path).Length);
                Assert.IsTrue(wav.Memory!.Samples.ToArray().Any(sample => Math.Abs(sample) > .05f));
                Assert.IsTrue(memory.Waves.Residual?.Rms > 0);
                Assert.AreEqual(memory.Waves.Residual, spilled.Waves.Residual);
                // RAM側の完成PCMから、共通時間に鳴る両チャンネルのエネルギー比を独立に求めます。
                int commonSamples = checked((int)Math.Min(wav.FrameCount, ogg.FrameCount) * wav.ChannelCount);
                double squaresA = SumSquares(wav.Memory!.Samples[..commonSamples]);
                double squaresB = SumSquares(ogg.Memory!.Samples[..commonSamples]);
                float ratio = (float)Math.Sqrt(Math.Min(squaresA, squaresB) / Math.Max(squaresA, squaresB));
                Assert.IsTrue(ratio is > 0 and < .99f, "この譜面には試聴補正が必要な音量差がある。");
                foreach (DuplicateAudioWaveforms waves in new[] { memory.Waves, spilled.Waves })
                {
                    (float A, float B) gains = waves.ListeningLevelMatch ?? throw new AssertFailedException("両版の曲を音量合わせできる。");
                    Assert.AreEqual(squaresA > squaresB ? ratio : 1f, gains.A, 1e-6f);
                    Assert.AreEqual(squaresB > squaresA ? ratio : 1f, gains.B, 1e-6f);
                }
                using var reader = new DuplicateAudioPreviewPcm.Reader(spilled.B.Audio!);
                for (long offset = 0; offset < ogg.FrameCount; offset += 777)
                {
                    int frames = (int)Math.Min(777, ogg.FrameCount - offset);
                    CollectionAssert.AreEqual(
                        MemoryMarshal.AsBytes(ogg.Memory!.Samples.Slice(checked((int)offset * ogg.ChannelCount), frames * ogg.ChannelCount)).ToArray(),
                        MemoryMarshal.AsBytes(reader.Read(offset, frames)).ToArray());
                }
            }
            Assert.IsNotNull(temporaryFolder);
            Assert.IsFalse(Directory.Exists(temporaryFolder));
            Assert.IsFalse(admission.IsActive);
            Assert.IsNull(BassAudioPlayer.ActiveSession);
        }
        finally
        {
            await session.RemoveAllAsync();
            BassAudioRuntime.Shutdown();
        }
    }

    private static double SumSquares(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (double sample in samples) { sum += sample * sample; }
        return sum;
    }

    /// <summary>先に完成した側の長さが比較までに変わると、その側だけを捨て、逆側の完成音を一致と扱わない。</summary>
    [TestMethod]
    public async Task ChangedTemporaryLengthBeforeComparisonKeepsOnlyTheReadableSide()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        string? folder = null, failedPath = null;
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 0, (_, storage) =>
            new(() => folder = session.Get("comparison"), session.IsManagedPath, storage: storage));
        try
        {
            using DuplicateAudioPreviewPair pair = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None, (isB, _) =>
            {
                if (!isB || failedPath != null) { return; }
                failedPath = Directory.GetFiles(folder!, "*.pcm").Single();
                using FileStream writer = File.OpenWrite(failedPath);
                writer.SetLength(writer.Length - sizeof(float));
            });
            Assert.IsNotNull(failedPath);
            Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, pair.A.Failure);
            Assert.AreEqual(failedPath, pair.A.Detail);
            Assert.IsNull(pair.A.Audio);
            Assert.IsNull(pair.Waves.A);
            Assert.IsFalse(File.Exists(failedPath));
            Assert.IsTrue(File.Exists(pair.B.Audio?.File?.Path));
            Assert.IsNotNull(pair.Waves.B);
            Assert.IsNull(pair.Waves.Residual);
        }
        finally
        {
            await session.RemoveAllAsync();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>Bでの容量不足が入力診断を変えず、Aだけを試聴できる。Bの書込み途中の取消は両方を回収して結果を返さない。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TemporaryCapacityAndCancellationLeaveNoUnownedPcm(bool cancel)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        if (!cancel)
        {
            File.AppendAllText(chart, "#WAV02 missing.wav\n#WAV03 broken.ogg\n#00101:0203\n");
            File.WriteAllBytes(Path.Combine(target.Folder, "broken.ogg"), "OggSbad input"u8.ToArray());
        }
        byte[] original = File.ReadAllBytes(chart);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        var admission = new ChartFileOperationSynchronizer();
        using var stop = new CancellationTokenSource();
        string? temporaryFolder = null;
        int capacityChecks = 0;
        var maker = new DuplicateAudioPreview(admission, 0, (_, storage) => new(() => temporaryFolder = session.Get("comparison"),
            session.IsManagedPath, _ => ++capacityChecks == 1 || cancel ? ulong.MaxValue : 0, storage: storage));
        try
        {
            if (cancel)
            {
                Assert.ThrowsExactly<OperationCanceledException>(() => maker.RenderChart(target, chart, false, false, settings,
                    stop.Token, (isB, ratio) =>
                    {
                        if (!isB || ratio <= 0 || ratio >= 1) { return; }
                        Assert.IsNotNull(temporaryFolder);
                        Assert.AreEqual(2, Directory.GetFiles(temporaryFolder, "*.pcm").Length, "両版の書込みを始めたところで取り消す。");
                        stop.Cancel();
                    }));
            }
            else
            {
                using DuplicateAudioPreviewPair partial = maker.RenderChart(target, chart, false, false, settings, CancellationToken.None);
                Assert.IsTrue(File.Exists(partial.A.Audio?.File?.Path));
                Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, partial.B.Failure);
                Assert.IsNull(partial.B.Audio);
                Assert.IsNull(partial.Waves.Residual);
                Assert.AreEqual((true, true, DuplicateAudioInputIssueKind.Unreadable),
                    partial.ReportedInputs().Select(item => (item.A, item.B, item.Issue.Kind)).Single(),
                    "共通欠落の誤警告はなく、共通の入力不良はAだけでなく両版に一度だけ表示する。");
            }
            Assert.IsNotNull(temporaryFolder);
            Assert.IsFalse(Directory.Exists(temporaryFolder));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(chart));
            Assert.IsFalse(admission.IsActive);
            Assert.IsNull(BassAudioPlayer.ActiveSession);
        }
        finally
        {
            await session.RemoveAllAsync();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>結果を開いている間だけ完成PCMが残る。譜面変更と窓閉鎖は音声処理を待って旧結果の管理領域を回収する。</summary>
    [TestMethod]
    public void ChangingChartAndClosingReleasePreparedTemporaryAudio()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        string second = Path.Combine(target.Folder, "second.bms");
        File.WriteAllText(second, File.ReadAllText(chart));
        AudioDuplicateFolderInspection verification = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        target = target with
        {
            Diagnostics = verification.PairDiagnostics,
            Charts = new[] { chart, second }.Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path))).ToArray()
        };
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 0, (_, storage) =>
            new(() => session.Get("comparison"), session.IsManagedPath, storage: storage));
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                var window = new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), static () => false, OpenNullOutput);
                scope.ShowAndWaitForContentRendered(window);
                window.ShowTargets([target]);
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.WorkCompletion, "素材の準備");
                var charts = (ListBox)window.FindName("charts");
                var deck = (DuplicateAudioDeck)window.FindName("song");

                string Prepare()
                {
                    Click(PlayPause(deck));
                    Wait(window, "選択譜面の曲の準備と再生");
                    string path = deck.Pair?.A.Audio?.File?.Path ?? throw new AssertFailedException("ファイル出力の未採用");
                    Assert.IsTrue(File.Exists(path));
                    return Path.GetDirectoryName(path)!;
                }

                string first = Prepare();
                charts.SelectedIndex = 1;
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.WorkCompletion, "古い譜面の破棄");
                Assert.IsNull(deck.Pair);
                Assert.IsFalse(Directory.Exists(first));
                string last = Prepare();
                window.Close();
                TestUiDispatcherHost.AwaitTaskOnDispatcher(window.WorkCompletion, "詳細窓の実終端");
                Assert.IsFalse(Directory.Exists(last));
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>試聴開始時の同じ長さの別PCM・長さの変更や、途中の短読で該当側と曲の比較を取り下げる。健全側への切替直前と切替中の短読では、実位置を引き継いで音量合わせなしで鳴らす。機器の失敗や別のPCMの通知は曲の失敗にしない。</summary>
    /// <remarks>非アクティブの詳細窓で短読発生直後にボタンを押し、タイマーを待たない操作と、無音出力で健全な側を試聴できることを確認する。</remarks>
    [TestMethod]
    [DataRow("start")]
    [DataRow("replaced")]
    [DataRow("pause")]
    [DataRow("material")]
    [DataRow("selectPair")]
    [DataRow("switchSongSide")]
    [DataRow("switchAfterShortRead")]
    public void PlaybackReadFailureWithdrawsOnlyTheAffectedSongSide(string action)
    {
        bool replacedBeforePlayback = action == "replaced";
        bool duringPlayback = action != "start" && !replacedBeforePlayback;
        bool switchAfterShortRead = action == "switchAfterShortRead";
        bool switchSongSide = action == "switchSongSide" || switchAfterShortRead;
        const double start = 2.125;
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        if (switchSongSide)
        {
            // 失うBよりも音の大きいAで、時刻と音量合わせと共通クリップ保護を区別する。
            float[] marker = new float[48000 * 2];
            for (int i = 0; i < marker.Length; i += 2)
            {
                bool afterMarker = i >= 48000 * 2 / 10;
                marker[i] = afterMarker ? 1.5f : -.75f;
                marker[i + 1] = afterMarker ? -.375f : .25f;
            }
            WriteWave(Path.Combine(target.Folder, "test.wav"), 48000, 2, marker);
        }
        string otherOgg = Path.Combine(target.Folder, "zzz.ogg");
        if (action == "selectPair")
        {
            File.Copy(Path.Combine(target.Folder, "test.wav"), Path.Combine(target.Folder, "zzz.wav"));
            File.Copy(OggFixture, otherOgg);
        }
        AudioDuplicateFolderInspection diagnostics = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        if (action == "selectPair") { File.Delete(otherOgg); }
        target = target with
        {
            Diagnostics = diagnostics.PairDiagnostics,
            Charts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))],
            CollisionNames = replacedBeforePlayback ? [] : target.CollisionNames
        };
        // 素材のWAVをRAMで読めるが、比較する曲はいずれも収まらない上限を使います。
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 512 * 1024, (_, storage) =>
            new(() => session.Get("comparison"), session.IsManagedPath, storage: storage));
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                bool deviceUnavailable = false;
                (string Path, byte[] Bytes)? replacement = null;
                Action? beforeSwitch = null;
                var window = new DuplicateAudioInspectionWindow(maker, () =>
                {
                    beforeSwitch?.Invoke();
                    return (settings, false, false);
                }, static () => false,
                    (PlayerSettingsSnapshot _, out BassAudioSession owned) =>
                    {
                        if (deviceUnavailable) { throw new IOException("Output unavailable"); }
                        OpenNullOutput(settings, out owned);
                    });
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([target]);
                    Wait("素材");
                    var deck = (DuplicateAudioDeck)window.FindName("song");
                    var material = (DuplicateAudioDeck)window.FindName("materials");
                    var summary = (TextBox)window.FindName("songSummary");
                    Click(PlayPause(deck));
                    Wait("曲の準備と初回再生");
                    Click(PlayPause(deck));
                    Wait("完成した両側を残して一時停止");
                    DuplicateAudioPreviewPair pair = deck.Pair ?? throw new AssertFailedException("曲が未準備");
                    // 曲同士の切替では小さい方を失う。他の切替では短い側の包絡線が元の秒軸に残ることを確かめる。
                    bool failB = switchSongSide || !duringPlayback || pair.B.Audio!.FrameCount > pair.A.Audio!.FrameCount;
                    FloatPcmFile failed = pair.GetSide(failB).Audio!.File!;
                    DuplicateAudioPreviewPair unaffected = pair.WithoutUnreadableFile(new FloatPcmFile(failed.Path, failed.Format));
                    Assert.IsNotNull(unaffected.GetSide(failB).Audio, "同じパスでも前の準備のファイルIDは現在の曲ではない。");
                    Assert.AreEqual(pair.Waves.Residual, unaffected.Waves.Residual);
                    RadioButton brokenButton = Side(deck, failB);
                    RadioButton goodButton = Side(deck, !failB);
                    ToggleButton playPause = PlayPause(deck);
                    DuplicateAudioEnvelope? healthyWave = failB ? pair.Waves.A : pair.Waves.B;
                    Assert.IsNotNull(healthyWave);
                    var level = (CheckBox)deck.FindName("level");
                    deck.SetPosition(switchSongSide ? start : 0.125);
                    if (duringPlayback)
                    {
                        if (!switchSongSide) { Assert.IsTrue(healthyWave.DurationFraction < 1); }
                        int armed = 0, shortRead = 0;
                        // 実ファイルはFileShare.Readで保護される。短読だけを入力境界で発生させ、nativeのコールバックは置換しない。
                        FloatPcmFile file = failed with
                        {
                            OpenSource = path => new ShortReadingFile(path, () =>
                        {
                            if (Volatile.Read(ref armed) == 0) { return false; }
                            Interlocked.Exchange(ref shortRead, 1);
                            return true;
                        })
                        };
                        DuplicateAudioPreviewSide side = pair.GetSide(failB) with { Audio = new(file) };
                        pair = failB ? pair with { B = side } : pair with { A = side };
                        deck.ShowPair(pair, deck.Position);
                        if (switchSongSide)
                        {
                            Assert.IsTrue(pair.Waves.ListeningLevelMatch?.A is > 0 and < .5f && pair.Waves.OutputGain < 1);
                            Assert.IsTrue(level.IsEnabled);
                            level.IsChecked = true;
                        }
                        Click(brokenButton);
                        Click(playPause);
                        Wait("短読前の試聴");
                        Assert.IsTrue(IsPlaying(deck));
                        if (switchAfterShortRead)
                        {
                            BassAudioWriter.CreatePcmRenderer().ReadFramesExactly(new float[MarkerFrames * 2], 0, MarkerFrames);
                            InjectShortRead();
                            Assert.AreEqual(1, Volatile.Read(ref shortRead));
                            Assert.AreSame(pair, deck.Pair, "短読を起こしたターンのまま、画面の失効処理に先行して側を選ぶ。");
                            Assert.IsTrue(IsPlaying(deck) && brokenButton.IsChecked == true);
                            Click(goodButton);
                        }
                        else if (switchSongSide)
                        {
                            // 曲Aの時刻と音量を捕捉した後、音声の切替前に、旧側Bの実ファイルに途中のEOFを返させる。
                            beforeSwitch = InjectShortRead;
                            Click(goodButton);
                            beforeSwitch = null;
                        }
                        else
                        {
                            InjectShortRead();
                            switch (action)
                            {
                                case "pause":
                                    Click(playPause);
                                    Assert.IsNull(deck.Pair!.GetSide(failB).Audio, "停止の非同期回収前に実ファイルの失効を表示する。");
                                    break;
                                case "material":
                                    ToggleButton materialPlay = PlayPause(material);
                                    Assert.IsTrue(materialPlay.IsEnabled);
                                    Click(materialPlay);
                                    break;
                                case "selectPair":
                                    WaitForPlaybackStop(window, deck, () => ((DataGrid)window.FindName("pairs")).SelectedIndex = 1, "実際の短読の検出");
                                    break;
                            }
                        }
                        Assert.AreEqual(1, Volatile.Read(ref shortRead), "実際のPCM入力が途中のEOFを返した。");

                        void InjectShortRead()
                        {
                            Volatile.Write(ref armed, 1);
                            float[] block = new float[8192];
                            AudioPcmRenderer renderer = BassAudioWriter.CreatePcmRenderer();
                            for (long frames = 0; frames < file.Format.FrameCount && Volatile.Read(ref shortRead) == 0; frames += block.Length / 2)
                            {
                                renderer.ReadFrames(block, 0, block.Length / 2);
                            }
                        }
                    }
                    else
                    {
                        Assert.IsNotNull(pair.Waves.Difference);
                        if (replacedBeforePlayback)
                        {
                            string original = workspace.GetPath("previous.pcm");
                            File.Move(failed.Path, original);
                            byte[] otherPcm = new byte[checked((int)failed.Format.ByteCount)];
                            MemoryMarshal.Cast<byte, float>(otherPcm.AsSpan()).Fill(.25f);
                            Assert.IsFalse(File.ReadAllBytes(original).AsSpan().SequenceEqual(otherPcm), "完成音とは異なる別ファイルを置く。");
                            File.WriteAllBytes(failed.Path, otherPcm);
                            Assert.AreEqual(new FileInfo(original).Length, new FileInfo(failed.Path).Length, "長さでは区別できない。");
                            replacement = (failed.Path, otherPcm);
                        }
                        else
                        {
                            Assert.IsTrue(pair.Waves.Residual?.Rms > 0);
                            string comparison = summary.Text;
                            Assert.IsFalse(string.IsNullOrWhiteSpace(comparison));
                            deviceUnavailable = true;
                            Click(brokenButton);
                            Click(playPause);
                            Wait("機器の開始失敗");
                            var error = (TextBox)deck.FindName("actionError");
                            Assert.IsTrue(error.IsVisible);
                            Assert.AreEqual(Resources.AudioInspectionPlaybackFailed, error.Text);
                            Assert.IsFalse(summary.Text.Contains(error.Text, StringComparison.Ordinal), "出力機器の失敗を比較結果へ重ねて載せない。");
                            Assert.IsTrue(brokenButton.IsEnabled && goodButton.IsEnabled);
                            Assert.AreEqual(comparison, summary.Text, "音声機器の失敗では準備済みの比較表示を消さない。");
                            deviceUnavailable = false;
                            using FileStream writer = File.OpenWrite(failed.Path);
                            writer.SetLength(writer.Length - 8);
                        }
                        Click(brokenButton);
                        Click(playPause);
                    }
                    Wait("失敗側の実終端");
                    DuplicateAudioPreviewPair remaining = deck.Pair!;
                    Assert.IsNull(remaining.GetSide(failB).Audio);
                    Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, remaining.GetSide(failB).Failure);
                    Assert.IsNull(failB ? remaining.Waves.B : remaining.Waves.A);
                    Assert.IsNull(remaining.Waves.Difference);
                    Assert.IsNull(remaining.Waves.Residual);
                    Assert.AreEqual(pair.Waves.Duration, remaining.Waves.Duration);
                    DuplicateAudioEnvelope? survivingWave = failB ? remaining.Waves.A : remaining.Waves.B;
                    Assert.IsNotNull(survivingWave);
                    Assert.AreEqual(healthyWave.DurationFraction, survivingWave.DurationFraction);
                    CollectionAssert.AreEqual(healthyWave.Buckets, survivingWave.Buckets);
                    Assert.IsFalse(brokenButton.IsEnabled);
                    Assert.IsTrue(goodButton.IsEnabled && goodButton.IsChecked == true);
                    StringAssert.Contains(summary.Text, Resources.AudioInspectionTemporary);
                    Assert.IsFalse(((TextBox)deck.FindName("actionError")).IsVisible, "一時PCMの失敗は該当側の結果だけで知らせる。");
                    if (switchSongSide)
                    {
                        Assert.IsTrue(IsPlaying(deck));
                        Assert.IsTrue(!level.IsEnabled && level.IsChecked == false);
                        ClaimMarker(.98, -.245);
                        using (var read = new FileStream(failed.Path, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                            Assert.AreEqual(failed.Format.ByteCount, read.Length);
                        }
                        Click(playPause);
                        Wait("健全側の一時停止位置と出力の解放");
                        // 短読を起こしたブロックでミキサーが返す無音は、旧側の再生位置に含まれない。
                        int playedFrames = switchAfterShortRead ? 2 * MarkerFrames : MarkerFrames;
                        Assert.AreEqual(start + playedFrames / 48000d, deck.Position, .002);
                        Assert.IsNull(BassAudioPlayer.ActiveSession);
                    }
                    else if (action == "material")
                    {
                        Assert.IsTrue(IsPlaying(material));
                        float[] materialSamples = new float[2048];
                        BassAudioWriter.CreatePcmRenderer().ReadFramesExactly(materialSamples, 0, materialSamples.Length / 2);
                        Assert.IsTrue(materialSamples.Any(sample => Math.Abs(sample) > .001f), "切替先は曲の短読に巻き込まれず実際に試聴できる。");
                    }
                    else { Assert.IsNull(BassAudioPlayer.ActiveSession); }
                    Assert.IsNotNull(material.Pair?.A.Audio);
                    if (action == "selectPair")
                    {
                        Assert.AreEqual(DuplicateAudioPreviewFailure.MissingResource, material.Pair.B.Failure);
                        Assert.AreEqual(otherOgg, material.Pair.B.Detail);
                        Assert.IsTrue(PlayPause(material).IsEnabled && Side(material, false).IsChecked == true && !Side(material, true).IsEnabled,
                            "別行を選ぶだけで残った側を準備する。");
                    }

                    if (!switchSongSide)
                    {
                        deck.SetPosition(2);
                        Click(playPause);
                        Wait("残った完成音での試聴");
                        Assert.IsTrue(IsPlaying(deck));
                        float[] samples = new float[48000];
                        AudioPcmReadResult played = BassAudioWriter.CreatePcmRenderer().ReadFrames(samples, 0, samples.Length / 2);
                        Assert.IsTrue(played.FramesRead > 0 && samples.Any(sample => Math.Abs(sample) > .001f));
                    }
                }
                finally
                {
                    window.Close();
                    Wait("閉鎖後の音声回収");
                }
                if (replacement is { } foreign)
                {
                    CollectionAssert.AreEqual(foreign.Bytes, File.ReadAllBytes(foreign.Path), "詳細窓の回収は同じ名前の別物を削除しない。");
                }
                void Wait(string stage) => TestUiDispatcherHost.AwaitTaskOnDispatcher(window.WorkCompletion, stage);
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>曲の初回再生は両版が完成するまで開始せず、停止で準備を取り消せる。競合と準備失敗を区別し、同じグループで素材を選び直しても元の譜面を鳴らす。停止後は完成PCMを再利用する。</summary>
    /// <remarks>実窓で一時PCMの確保を止め、進捗、側の固定、出力の開始前後、停止と再利用を観測する。</remarks>
    [TestMethod]
    public void ChartPreparationProgressEndsAtCancellationFailureAndSuccess()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        File.Copy(Path.Combine(target.Folder, "test.wav"), Path.Combine(target.Folder, "zzz.wav"));
        File.Copy(OggFixture, Path.Combine(target.Folder, "zzz.ogg"));
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        target = target with
        {
            Diagnostics = inspection.PairDiagnostics,
            Charts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))]
        };
        using var release = new ManualResetEventSlim();
        var preparing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int capacityChecks = 0;
        bool preparationUnavailable = false;
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 512 * 1024, (_, storage) => preparationUnavailable
            ? throw new IOException("Preparation unavailable")
            : new(() => session.Get("comparison"), session.IsManagedPath, _ =>
            {
                if (Interlocked.Increment(ref capacityChecks) == 2)
                {
                    // 2版目のPCM確保直前で、取消または別素材の選択を待つ。
                    preparing.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(20))) { throw new TimeoutException("曲の準備中の操作待ち"); }
                }
                return ulong.MaxValue;
            }, storage: storage));
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                bool otherIsPlaying = false;
                int outputOpens = 0;
                var window = new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), () => otherIsPlaying,
                    (PlayerSettingsSnapshot player, out BassAudioSession output) =>
                    {
                        Interlocked.Increment(ref outputOpens);
                        OpenNullOutput(player, out output);
                    });
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var progress = (ProgressBar)window.FindName("chartProgress");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    ToggleButton playPause = PlayPause(song);
                    Button stop = Stop(song);
                    var error = (TextBox)song.FindName("actionError");
                    window.ShowTargets([target]);
                    Assert.IsFalse(progress.IsVisible);
                    Wait(window, "素材準備");
                    Assert.IsNull(song.Pair);
                    Assert.AreEqual(0, Volatile.Read(ref capacityChecks));
                    Click(Side(song, true));
                    Assert.AreEqual(0, Volatile.Read(ref outputOpens), "側を選ぶだけでは準備を開始しない。");
                    Click(playPause);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(preparing.Task, "実際の曲準備が2版目に入る");
                    AssertPreparing();
                    Click(stop);
                    release.Set();
                    AssertIdle("曲の取消");
                    Assert.IsNull(song.Pair);
                    Assert.IsFalse(error.IsVisible);
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreEqual(0, Volatile.Read(ref outputOpens), "取消した準備の音声は開始しない。");

                    otherIsPlaying = true;
                    Click(playPause);
                    AssertIdle("競合による曲準備の失敗");
                    Assert.IsNull(song.Pair);
                    Assert.IsTrue(error.IsVisible);
                    Assert.AreEqual(Resources.AudioInspectionBusy, error.Text);

                    otherIsPlaying = false;
                    preparationUnavailable = true;
                    Click(playPause);
                    AssertIdle("曲の準備中の入出力エラー");
                    Assert.IsNull(song.Pair);
                    Assert.IsTrue(error.IsVisible);
                    Assert.AreEqual(Resources.AudioInspectionPrepareFailed, error.Text);
                    Assert.IsFalse(((TextBox)window.FindName("songSummary")).Text.Contains(error.Text, StringComparison.Ordinal));

                    preparationUnavailable = false;
                    release.Reset();
                    preparing = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Interlocked.Exchange(ref capacityChecks, 0);
                    Click(playPause);
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(preparing.Task, "再準備中の実合成");
                    var materials = (DuplicateAudioDeck)window.FindName("materials");
                    ((DataGrid)window.FindName("pairs")).SelectedIndex = 1;
                    StringAssert.Contains(((TextBox)window.FindName("materialTitle")).Text, "zzz");
                    Assert.IsNull(materials.Pair);
                    AssertPreparing();
                    Assert.IsFalse(PlayPause(materials).IsEnabled);
                    release.Set();
                    AssertIdle("素材選択後の再準備の成功");
                    Assert.IsNotNull(song.Pair?.Waves.Residual);
                    Assert.IsTrue(((TextBox)window.FindName("songSummary")).IsVisible, "準備が終わると進捗に代わって要約を表示する。");
                    Assert.AreEqual(Path.Combine(target.Folder, "test.wav"), song.Pair.A.UsedPaths?.Values.Single());
                    Assert.IsFalse(error.IsVisible);
                    Assert.IsTrue(IsPlaying(song) && song.SideB);
                    Assert.AreEqual(1, Volatile.Read(ref outputOpens));
                    Assert.IsNull(materials.Pair, "曲の再生中は最新素材の準備を保留する。");
                    ((Slider)song.FindName("seek")).Value = 2;
                    DuplicateAudioPreviewPair prepared = song.Pair;
                    int completedChecks = Volatile.Read(ref capacityChecks);
                    Click(stop);
                    AssertIdle("再生を停止");
                    Assert.AreEqual(0d, song.Position);
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreSame(prepared, song.Pair);
                    Assert.IsNotNull(materials.Pair?.A.Audio);
                    Click(playPause);
                    AssertIdle("完成PCMを再利用して先頭から曲Bを再生");
                    Assert.IsTrue(IsPlaying(song) && song.SideB);
                    Assert.AreEqual(0d, song.Position);
                    Assert.AreEqual(2, Volatile.Read(ref outputOpens));
                    Assert.AreEqual(completedChecks, Volatile.Read(ref capacityChecks));

                    void AssertPreparing()
                    {
                        TestUiDispatcherHost.ProcessQueuedBackground();
                        Assert.IsTrue(progress.IsVisible && stop.IsEnabled);
                        Assert.IsFalse(((TextBox)window.FindName("songSummary")).IsVisible, "準備中は要約の位置に進捗だけを表示する。");
                        Assert.IsFalse(((Expander)window.FindName("changedSources")).IsVisible);
                        Assert.IsFalse(progress.IsIndeterminate);
                        Assert.IsTrue(progress.Value >= .5 && progress.Value < 1, "進捗は2版目の準備位置を示す。");
                        Assert.IsFalse(playPause.IsEnabled || Side(song, false).IsEnabled || Side(song, true).IsEnabled);
                        Assert.IsTrue(song.SideB);
                        Assert.IsFalse(IsPlaying(song));
                        Assert.AreEqual(0, Volatile.Read(ref outputOpens));
                    }

                    void AssertIdle(string operation)
                    {
                        Wait(window, operation);
                        TestUiDispatcherHost.ProcessQueuedBackground();
                        Assert.IsFalse(progress.IsVisible);
                        Assert.IsTrue(playPause.IsEnabled);
                    }
                }
                finally
                {
                    release.Set();
                    window.Close();
                    Wait(window, "取消・成功を通した曲試聴の回収");
                }
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>初回再生で要求したBの合成だけが容量不足になった場合、選択は読めるAへ移る。Aが鳴るのは次の明示再生からで、完成PCMを再利用する。</summary>
    /// <remarks>実窓とNull出力で、容量不足後の選択表示、出力初期化の有無、次の再生で流れるPCMを観測する。</remarks>
    [TestMethod]
    public void FirstChartPlayDoesNotFallBackToTheAvailableSide()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        float[] marker = new float[96000];
        for (int sample = 0; sample < marker.Length; sample += 2)
        {
            marker[sample] = .25f;
            marker[sample + 1] = -.25f;
        }
        WriteWave(Path.Combine(target.Folder, "test.wav"), 48000, 2, marker);
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        target = target with
        {
            Diagnostics = inspection.PairDiagnostics,
            Charts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))]
        };
        int capacityChecks = 0;
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 512 * 1024, (_, storage) =>
            new(() => session.Get("comparison"), session.IsManagedPath,
                _ => Interlocked.Increment(ref capacityChecks) == 1 ? ulong.MaxValue : 0, storage: storage));
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                int outputOpens = 0;
                var window = new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), static () => false,
                    (PlayerSettingsSnapshot player, out BassAudioSession output) =>
                    {
                        Interlocked.Increment(ref outputOpens);
                        OpenNullOutput(player, out output);
                    });
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    window.ShowTargets([target]);
                    Wait(window, "素材の準備");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    Click(Side(song, true));
                    Click(PlayPause(song));
                    Wait(window, "Bを要求した初回準備の終端");
                    DuplicateAudioPreviewPair partial = song.Pair ?? throw new AssertFailedException("読めるAの完成PCMが必要です。");
                    Assert.IsTrue(File.Exists(partial.A.Audio?.File?.Path));
                    Assert.IsNull(partial.B.Audio);
                    Assert.AreEqual(DuplicateAudioPreviewFailure.TemporaryUnavailable, partial.B.Failure);
                    Assert.IsTrue(Side(song, false).IsChecked == true && !Side(song, true).IsEnabled);
                    Assert.IsFalse(IsPlaying(song));
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                    Assert.AreEqual(0, Volatile.Read(ref outputOpens));
                    Assert.AreEqual(2, Volatile.Read(ref capacityChecks));

                    Click(PlayPause(song));
                    Wait(window, "次の明示操作でAを再生");
                    Assert.IsTrue(IsPlaying(song));
                    Assert.AreEqual(1, Volatile.Read(ref outputOpens));
                    Assert.AreEqual(2, Volatile.Read(ref capacityChecks));
                    Assert.AreSame(partial, song.Pair);
                    ((Slider)song.FindName("seek")).Value = 2.125;
                    ClaimMarker(.25, -.25);
                }
                finally
                {
                    window.Close();
                    Wait(window, "完成PCMと試聴出力の回収");
                }
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>素材名と警告の長さ、読み込み中の表示、詳細欄の内容が変わっても検査結果の表は画面上で動かない。展開した検査値とフルパスを選択してコピーできる。
    /// 上段の要約は複数の診断や診断内の改行があっても1行で、改行付きの全文をツールチップと検査の詳細で確認できる。読込み前と未選択では表示しない。</summary>
    /// <remarks>実窓の配置確定後に同じ座標系で表の位置を比較する。曲の合成を待ち合わせ、読み込み前と欠落警告の反映後を区別する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InspectionTableKeepsItsPositionAsMaterialDiagnosisChanges(bool expanded)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        string longName = string.Join(' ', Enumerable.Repeat("z素材の長い名前", 15));
        string wav = Path.Combine(target.Folder, longName + ".wav");
        string ogg = Path.Combine(target.Folder, longName + ".ogg");
        WriteWave(wav, 32000, 1, Noise(2048, seed: 7));
        File.Copy(OggFixture, ogg);
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        File.Delete(ogg);
        // 検査後にWAVを書き直し、短い素材はサイズ変更・残差・末尾、長い名前の素材は欠落・サイズ変更の診断を同時に出す。
        WriteWave(Path.Combine(target.Folder, "test.wav"), 44100, 1, Noise(20000, seed: 16));
        WriteWave(wav, 32000, 1, Noise(2049, seed: 7));
        target = target with
        {
            Diagnostics = inspection.PairDiagnostics,
            Charts = [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))]
        };
        using var release = new ManualResetEventSlim();
        var reachedPreparation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), 512 * 1024, (_, storage) =>
            new(() => session.Get("comparison"), session.IsManagedPath, _ =>
            {
                reachedPreparation.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(20))) { throw new TimeoutException("配置確認中の曲準備待ち"); }
                return ulong.MaxValue;
            }, storage: storage));
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                var window = new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), static () => false, OpenNullOutput);
                window.SizeToContent = SizeToContent.Manual;
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var pairs = (DataGrid)window.FindName("pairs");
                    var details = (Expander)window.FindName("inspectionDetails");
                    var title = (TextBox)window.FindName("materialTitle");
                    var summary = (TextBlock)window.FindName("materialSummary");
                    var fullSummary = (TextBox)window.FindName("materialSummaryDetails");
                    var measurement = (DataGrid)window.FindName("measurementGrid");
                    var paths = (TextBox)window.FindName("materialPaths");
                    var material = (DuplicateAudioDeck)window.FindName("materials");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    window.ShowTargets([target]);
                    pairs.SelectedItem = FindRow("test");
                    details.IsExpanded = expanded;
                    Wait(window, "短い素材の準備");
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    pairs.BringIntoView();
                    Point before = TableOrigin();
                    StringAssert.Contains(title.Text, "test");
                    string firstPaths = paths.Text;
                    Assert.IsNotNull(material.Pair?.B.Audio);
                    Assert.IsTrue(material.Pair is { A.SizeChanged: true, Waves.Residual.SameLength: false }, "前提: 三つの診断が同時に出る。");
                    AssertOneLineSummary(Resources.AudioInspectionChanged, Fixed(Resources.AudioInspectionDelta), Fixed(Resources.AudioInspectionTail));
                    Click(Side(material, true));
                    Click(PlayPause(song));
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(reachedPreparation.Task, "曲合成が確保に到達");

                    pairs.SelectedItem = FindRow(longName);
                    AssertTableOrigin(before, "長い素材名や準備中の表示で表が移動しない。");
                    StringAssert.Contains(title.Text, longName);
                    Assert.IsNull(material.Pair);
                    Assert.AreEqual(string.Empty, material.ActionError, "前提: 試聴欄の案内で要約欄が隠れていない。");
                    AssertNoSummary("読込み前");
                    Assert.AreNotEqual(firstPaths, paths.Text);
                    StringAssert.Contains(paths.Text, wav);
                    StringAssert.Contains(paths.Text, ogg);
                    if (expanded)
                    {
                        Assert.IsTrue(measurement.IsVisible && measurement.IsReadOnly && measurement.Items.Count > 0);
                        measurement.SelectAllCells();
                        Assert.IsTrue(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, measurement));
                        Assert.IsTrue(paths.IsVisible && paths.IsReadOnly);
                        paths.Select(paths.Text.IndexOf(ogg, StringComparison.Ordinal), ogg.Length);
                        Assert.AreEqual(ogg, paths.SelectedText);
                        Assert.IsTrue(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, paths));
                    }

                    Click(Stop(song));
                    release.Set();
                    Wait(window, "最新素材の欠落警告を反映");
                    AssertTableOrigin(before, "欠落警告を表示しても表が移動しない。");
                    Assert.AreEqual(expanded, details.IsExpanded);
                    Assert.AreEqual(DuplicateAudioPreviewFailure.MissingResource, material.Pair?.B.Failure);
                    Assert.IsTrue(Side(material, false).IsChecked == true && !Side(material, true).IsEnabled);
                    StringAssert.Contains(summary.Text, ogg);
                    Assert.IsTrue(material.Pair?.A.SizeChanged, "前提: 欠落とサイズ変更が同時に出る。");
                    AssertOneLineSummary(Resources.AudioInspectionMissing, Resources.AudioInspectionChanged);
                    Assert.AreEqual(fullSummary.Text, ReadWrappedToolTip(scope, summary), "ツールチップは改行付きの全文を示す。");
                    if (expanded)
                    {
                        Assert.IsTrue(fullSummary.IsVisible && fullSummary.IsReadOnly);
                        fullSummary.Select(fullSummary.Text.IndexOf(Resources.AudioInspectionChanged, StringComparison.Ordinal), Resources.AudioInspectionChanged.Length);
                        Assert.AreEqual(Resources.AudioInspectionChanged, fullSummary.SelectedText);
                        Assert.IsTrue(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, fullSummary));
                    }
                    Assert.IsNull(BassAudioPlayer.ActiveSession);

                    // 比較の上限を超えた素材の診断は、一件の中にパスと容量の改行を含む。
                    WriteWave(wav, 32000, 1, new float[200_000]);
                    pairs.SelectedItem = FindRow("test");
                    Wait(window, "短い素材の再準備");
                    pairs.SelectedItem = FindRow(longName);
                    Wait(window, "上限を超えた素材の警告を反映");
                    Assert.AreEqual(DuplicateAudioPreviewFailure.TooLong, material.Pair?.A.Failure);
                    Assert.IsGreaterThanOrEqualTo(3, fullSummary.Text.ReplaceLineEndings("\n").Split('\n').Length, "前提: 診断の中にも改行がある。");
                    Assert.IsFalse(summary.Text.AsSpan().ContainsAny('\r', '\n'), "診断の中の改行も1行にまとめる。");
                    StringAssert.Contains(summary.Text, wav);
                    StringAssert.Contains(summary.Text, ogg);

                    window.ShowTargets([]);
                    Wait(window, "選択の解除");
                    AssertNoSummary("未選択");

                    void AssertOneLineSummary(params string[] diagnoses)
                    {
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        string[] lines = fullSummary.Text.Split(Environment.NewLine);
                        Assert.HasCount(diagnoses.Length, lines, "全文は診断ごとに改行する。");
                        for (int index = 0; index < lines.Length; index++) { StringAssert.Contains(lines[index], diagnoses[index]); }
                        Assert.AreEqual(string.Join(" | ", lines), summary.Text, "要約は全文と同じ順の1行にする。");
                        Assert.IsTrue(summary.IsVisible);
                        Assert.AreEqual(TextWrapping.NoWrap, summary.TextWrapping);
                        Assert.AreEqual(TextTrimming.CharacterEllipsis, summary.TextTrimming);
                    }

                    void AssertNoSummary(string state)
                    {
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.AreEqual(string.Empty, summary.Text, state);
                        Assert.AreEqual(string.Empty, fullSummary.Text, state);
                        Assert.IsFalse(summary.IsVisible, state + "は要約欄を表示しない。");
                    }

                    DuplicateAudioInspectionWindow.PairRow FindRow(string name)
                        => pairs.Items.Cast<DuplicateAudioInspectionWindow.PairRow>().Single(row => row.Name == name);

                    void AssertTableOrigin(Point expected, string message)
                    {
                        Point current = TableOrigin();
                        Assert.AreEqual(expected.X, current.X, .5, message);
                        Assert.AreEqual(expected.Y, current.Y, .5, message);
                    }

                    Point TableOrigin()
                    {
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        Assert.IsTrue(pairs.IsVisible && pairs.ActualHeight > 0);
                        Point origin = pairs.TransformToAncestor(window).Transform(new Point());
                        Assert.IsTrue(origin.Y >= 0 && origin.Y < window.ActualHeight);
                        return origin;
                    }
                }
                finally
                {
                    release.Set();
                    window.Close();
                    Wait(window, "詳細窓の終了と資源解放");
                }
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>
    /// 表示中の窓は表示言語の変更に同じ窓のまま追従する。素材の判定・検査の詳細・要約、表の判定・理由・品質の目安、診断なしの案内、
    /// 譜面の要約と配置の案内、波形の案内、試聴欄の競合の案内が現在の言語になり、読込み・合成・試聴・選択・行の順は変わらない。
    /// 文言で並べた列は言語の変更では並べ直さず、次の並べ替えで現在の言語の文言を使う。閉じた窓は言語の変更で書き換えない。
    /// </summary>
    /// <remarks>
    /// 実体化済みのセルと実コントロールの文字列を観測し、テーマ変更・行の差し替え・選択のやり直しによる偶然の再表示に頼らない。
    /// 理由の2語は英語と仏語で文字順が逆になるため、旧言語の文言で並べ直す誤りと、即座に並べ直す誤りを区別できる。
    /// </remarks>
    [TestMethod]
    public void LanguageChangeRelocalizesTheOpenWindowWithoutRedoingWorkOrReordering()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("group"), placed = workspace.GetPath("placed");
        // 復号済みOGGと同じPCMのWAVにして、上段・下段とも残差を要約に出す。
        DuplicateMergeAudioReader.EnsureRuntime();
        DecodedAudio decoded = VorbisDecoder.Decode(OggFixture);
        WriteWave(Path.Combine(folder, "alpha.wav"), decoded.SampleRate, decoded.ChannelCount, decoded.Samples.ToArray());
        File.Copy(OggFixture, Path.Combine(folder, "alpha.ogg"));
        string chart = Path.Combine(folder, "first.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE first\n#BPM 120\n#WAV01 alpha.wav\n#00101:01\n");
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(folder, null));
        DuplicateAudioInspectionTarget playable = new("group", folder, [], [BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(chart))],
            inspection.CollisionNames, inspection.PairDiagnostics, true);
        // 試聴できない候補は検査済みの診断だけを受け取るため、文言の役割が分かる診断を直接与える。
        DuplicateAudioInspectionTarget unplaced = new("placed", placed, [], [], ["channels", "volume"],
            [Synthetic("channels", DuplicateMergeAudioPairReason.ChannelCountMismatch), Synthetic("volume", DuplicateMergeAudioPairReason.Volume)], false);
        DuplicateAudioInspectionTarget empty = new("empty", workspace.GetPath("empty"), [], [], [], [], true);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        bool ordinaryPlaying = false;
        int outputs = 0;
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                string previous = Resources.Culture?.Name ?? "ja-JP";
                ResourceService.Current.ChangeCulture("en-US");
                var window = new DuplicateAudioInspectionWindow(new DuplicateAudioPreview(new ChartFileOperationSynchronizer()),
                    () => (settings, false, false), () => ordinaryPlaying, (PlayerSettingsSnapshot _, out BassAudioSession session) =>
                    {
                        outputs++;
                        OpenNullOutput(settings, out session);
                    });
                bool open = true;
                scope.ShowAndWaitForContentRendered(window);
                try
                {
                    var pairs = (DataGrid)window.FindName("pairs");
                    var resultColumn = (DataGridColumn)window.FindName("resultColumn");
                    var reasonColumn = (DataGridColumn)window.FindName("reasonColumn");
                    var hintColumn = (DataGridColumn)window.FindName("hintColumn");
                    var itemColumn = (DataGridColumn)window.FindName("itemColumn");
                    var measurement = (DataGrid)window.FindName("measurementGrid");
                    var details = (Expander)window.FindName("inspectionDetails");
                    var charts = (ListBox)window.FindName("charts");
                    var materialResult = (TextBox)window.FindName("materialResult");
                    var materialDetails = (TextBox)window.FindName("materialDetails");
                    var materialSummary = (TextBlock)window.FindName("materialSummary");
                    var materialSummaryDetails = (TextBox)window.FindName("materialSummaryDetails");
                    var songSummary = (TextBox)window.FindName("songSummary");
                    var noDiagnostics = (TextBox)window.FindName("noDiagnostics");
                    var material = (DuplicateAudioDeck)window.FindName("materials");
                    var song = (DuplicateAudioDeck)window.FindName("song");
                    var songHint = (TextBlock)song.FindName("waveHint");

                    window.ShowTargets([playable, unplaced, empty]);
                    pairs.SelectedItem = Row("alpha");
                    details.IsExpanded = true;
                    Wait(window, "素材の準備");
                    Click(PlayPause(song));
                    Wait(window, "譜面の合成と試聴");
                    Assert.IsTrue(IsPlaying(song));
                    ordinaryPlaying = true;
                    Click(PlayPause(material));
                    ordinaryPlaying = false;
                    Assert.AreEqual(Resources.AudioInspectionBusy, material.ActionError, "準備: 競合の案内を出す。");
                    Click(Header(reasonColumn));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsLessThan(Order("volume"), Order("channels"), "英語では理由の昇順で Channel… が先になる。");

                    string[] english =
                    [
                        Resources.Duplicate_merge_candidate_audio_result_non_equivalent, Resources.Duplicate_merge_candidate_audio_reason_volume,
                        Resources.Duplicate_merge_candidate_audio_hint_wav_8bit, Resources.AudioInspectionBusy, Fixed(Resources.AudioInspectionDelta),
                        Fixed(Resources.AudioInspectionNoDiagnostics), Fixed(Resources.AudioInspectionWaveHint), Fixed(Resources.AudioInspectionLengthStats),
                        Resources.AudioInspectionDuration, Resources.AudioInspectionPlacement, Resources.AudioInspectionMissing
                    ];
                    string materialResultBefore = materialResult.Text;
                    object selected = pairs.SelectedItem, chosenChart = charts.SelectedItem;
                    DuplicateAudioPreviewPair? materialPair = material.Pair, songPair = song.Pair;
                    string[] orderBefore = Names();
                    int outputsBefore = outputs;
                    double positionBefore = song.Position;

                    ResourceService.Current.ChangeCulture("fr-FR");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();

                    string[] french =
                    [
                        Resources.Duplicate_merge_candidate_audio_result_non_equivalent, Resources.Duplicate_merge_candidate_audio_reason_volume,
                        Resources.Duplicate_merge_candidate_audio_hint_wav_8bit, Resources.AudioInspectionBusy, Fixed(Resources.AudioInspectionDelta),
                        Fixed(Resources.AudioInspectionNoDiagnostics), Fixed(Resources.AudioInspectionWaveHint), Fixed(Resources.AudioInspectionLengthStats),
                        Resources.AudioInspectionDuration, Resources.AudioInspectionPlacement, Resources.AudioInspectionMissing
                    ];
                    for (int index = 0; index < english.Length; index++)
                    {
                        Assert.AreNotEqual(english[index], french[index], $"前提: 役割 {index} の文言が英仏で異なる。");
                    }
                    // 表のセルが最初に検出する不具合のため、先に表明する。
                    AssertCurrent(Cell(resultColumn, "volume"), 0, "表の判定");
                    AssertCurrent(Cell(reasonColumn, "volume"), 1, "表の理由");
                    AssertCurrent(Cell(hintColumn, "volume"), 2, "表の品質の目安");
                    Assert.AreEqual(Cell(resultColumn, "alpha"), materialResult.Text, "素材の判定は選択行の判定と同じ現在の文言。");
                    Assert.AreNotEqual(materialResultBefore, materialResult.Text, "素材の判定を現在の言語にする。");
                    AssertCurrent(material.ActionError, 3, "試聴欄の競合の案内");
                    AssertCurrent(materialSummary.Text, 4, "上段の要約");
                    AssertCurrent(materialSummaryDetails.Text, 4, "検査の詳細の要約の全文");
                    AssertCurrent(songSummary.Text, 4, "下段の要約");
                    AssertCurrent(noDiagnostics.Text, 5, "診断なしの案内");
                    AssertCurrent(songHint.Text, 6, "波形の案内");
                    AssertCurrent(materialDetails.Text, 7, "検査の詳細の統計");
                    AssertCurrent(((TextBlock)itemColumn.GetCellContent(measurement.Items[0])).Text, 8, "検査の詳細の項目名");

                    Assert.AreSame(selected, pairs.SelectedItem, "選択行を保つ。");
                    Assert.AreSame(chosenChart, charts.SelectedItem, "譜面の選択を保つ。");
                    Assert.AreSame(materialPair, material.Pair, "素材を読み直さない。");
                    Assert.AreSame(songPair, song.Pair, "譜面を合成し直さない。");
                    Assert.AreEqual(outputsBefore, outputs, "出力を開き直さない。");
                    Assert.IsTrue(IsPlaying(song), "試聴を続ける。");
                    Assert.IsGreaterThanOrEqualTo(positionBefore, song.Position, "再生位置を先頭へ戻さない。");
                    Assert.IsTrue(details.IsExpanded);
                    CollectionAssert.AreEqual(orderBefore, Names(), "言語の変更だけでは並べ直さない。");

                    Click(Header(reasonColumn));
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.IsLessThan(Order("volume"), Order("channels"), "次の降順は仏語の文言（Nombre… > Différence…）で並べる。");

                    pairs.SelectedItem = Row("channels");
                    Wait(window, "試聴できない候補の素材");
                    AssertCurrent(songSummary.Text, 9, "配置の案内");
                    Assert.IsTrue(material.Pair is { A.Failure: DuplicateAudioPreviewFailure.MissingResource, B.Failure: DuplicateAudioPreviewFailure.MissingResource },
                        "前提: 両側の欠落を要約に出す。");
                    ResourceService.Current.ChangeCulture("en-US");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(english[9], songSummary.Text, "英語へ戻すと配置の案内も英語になる。");
                    foreach (string text in new[] { materialSummary.Text, materialSummaryDetails.Text, ReadWrappedToolTip(scope, materialSummary) })
                    {
                        StringAssert.Contains(text, english[10], "英語へ戻すと上段の要約・全文・ツールチップも英語になる。");
                        Assert.IsFalse(text.Contains(french[10], StringComparison.Ordinal), "上段の要約に旧言語の文言を残さない。");
                    }
                    Assert.AreEqual(english[0], Cell(resultColumn, "channels").TrimStart('!', ' '), "英語へ戻すと表の判定も英語になる。");

                    window.Close();
                    open = false;
                    Wait(window, "窓の終了");
                    string closedResult = materialResult.Text, closedNoDiagnostics = noDiagnostics.Text;
                    ResourceService.Current.ChangeCulture("fr-FR");
                    TestUiDispatcherHost.ProcessQueuedBackground();
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                    Assert.AreEqual(closedResult, materialResult.Text, "閉じた窓は書き換えない。");
                    Assert.AreEqual(closedNoDiagnostics, noDiagnostics.Text, "閉じた窓は書き換えない。");

                    void AssertCurrent(string actual, int role, string label)
                    {
                        StringAssert.Contains(actual, french[role], label + "は現在の言語。");
                        Assert.IsFalse(actual.Contains(english[role], StringComparison.Ordinal), label + "に旧言語の文言を残さない。");
                    }

                    DuplicateAudioInspectionWindow.PairRow Row(string name)
                        => pairs.Items.Cast<DuplicateAudioInspectionWindow.PairRow>().Single(row => row.Name == name);

                    string[] Names() => pairs.Items.Cast<DuplicateAudioInspectionWindow.PairRow>().Select(row => row.Name).ToArray();

                    int Order(string name) => Array.IndexOf(Names(), name);

                    string Cell(DataGridColumn column, string name)
                    {
                        pairs.ScrollIntoView(Row(name));
                        TestUiDispatcherHost.ProcessQueuedPresentation();
                        return ((TextBlock)(column.GetCellContent(Row(name)) ?? throw new AssertFailedException(name + " のセルが未実体化"))).Text;
                    }

                    DataGridColumnHeader Header(DataGridColumn column)
                        => Descendants<DataGridColumnHeader>(pairs).Single(header => header.Column == column);
                }
                finally
                {
                    if (open)
                    {
                        window.Close();
                        Wait(window, "窓の終了");
                    }
                    ResourceService.Current.ChangeCulture(previous);
                    TestUiDispatcherHost.ProcessQueuedPresentation();
                }
            });
        }
        finally { BassAudioRuntime.Shutdown(); }

        DuplicateMergeAudioPairDiagnostic Synthetic(string name, DuplicateMergeAudioPairReason reason) => new(name, placed, name + ".wav", placed, name + ".ogg",
            new(DuplicateMergeAudioPairResult.NonEquivalent, reason, DuplicateMergeAudioQualityHints.Wav8Bit,
                new(1, 8, 22050, 2, 22050, 44144), new(44100, 2, 44100, 20000), null, null, null));

        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, index);
                if (child is T found) { yield return found; }
                foreach (T nested in Descendants<T>(child)) { yield return nested; }
            }
        }
    }

    private sealed class ShortReadingFile(string path, Func<bool> reachedEarlyEnd) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public override int Read(Span<byte> buffer) => reachedEarlyEnd() ? 0 : base.Read(buffer);
    }

    /// <summary>試聴で使った一時PCMを外部ハンドルが保持しているとき、音声は先に解放し、旧PCMを削除済みとしない。外部解放後の次の準備または再表示で回収する。</summary>
    /// <remarks>詳細窓・窓管理主体と無音の実BASS出力を使い、アプリ一括回収や時間経過の前にファイルの実在を観測する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LockedRetiredPcmIsReclaimedOnNextPrepareOrReopen(bool reopen)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, string chart) = CreateSpillFixture(workspace);
        string next = Path.Combine(target.Folder, "next.bms");
        File.Copy(chart, next);
        AudioDuplicateFolderInspection inspection = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        target = target with
        {
            Diagnostics = inspection.PairDiagnostics,
            Charts = [.. new[] { chart, next }.Select(path => BmsChartFileParser.ParseSnapshot(ChartFileContentReader.ReadSnapshot(path)))]
        };
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        var admission = new ChartFileOperationSynchronizer();
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                var owner = new Window { Content = new TextBlock { Text = "PCM fixture" } };
                scope.ShowAndWaitForContentRendered(owner);
                var manager = new DuplicateAudioInspectionWindowManager(owner) { PrepareWindowForShow = scope.PrepareForOwnedPresentation };
                try
                {
                    DuplicateAudioInspectionWindow window = Open();
                    var deck = (DuplicateAudioDeck)window.FindName("song");
                    Click(PlayPause(deck));
                    Wait(window.WorkCompletion, "最初の曲の準備と再生");
                    string playedFile = deck.Pair?.A.Audio?.File?.Path ?? throw new AssertFailedException("試聴用一時PCMが必要です。");
                    string unplayedFile = deck.Pair?.B.Audio?.File?.Path ?? throw new AssertFailedException("反対側の一時PCMが必要です。");
                    string retiredFolder = Path.GetDirectoryName(playedFile) ?? throw new AssertFailedException("管理領域が必要です。");
                    Assert.IsTrue(IsPlaying(deck));
                    Assert.IsNotNull(BassAudioPlayer.ActiveSession);

                    using (var otherReader = new FileStream(playedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (reopen) { window.Close(); }
                        else { ((ListBox)window.FindName("charts")).SelectedIndex = 1; }
                        Wait(window.WorkCompletion, "旧音声を閉じて一時PCMを回収");
                        Assert.IsNull(deck.Pair);
                        Assert.IsNull(BassAudioPlayer.ActiveSession);
                        Assert.IsTrue(File.Exists(playedFile), "削除を共有していないPCMはまだ実在する。");
                    }
                    // 他者の読み取りを閉じた直後は残り、次の明示操作で回収される。
                    Assert.IsTrue(File.Exists(playedFile));
                    if (reopen)
                    {
                        window = Open();
                        Assert.IsFalse(Directory.Exists(retiredFolder), "新しい窓を開いた時点で前の窓の領域を回収する。");
                    }
                    else
                    {
                        Click(PlayPause(deck));
                        Wait(window.WorkCompletion, "次の譜面を準備");
                        Assert.IsFalse(Directory.Exists(retiredFolder));
                        Assert.IsTrue(File.Exists(deck.Pair?.A.Audio?.File?.Path));
                    }
                    Assert.IsFalse(File.Exists(playedFile) || File.Exists(unplayedFile));
                }
                finally
                {
                    Wait(manager.CompleteShutdownAsync(), "回収確認後にテストの詳細窓を終了");
                    owner.Close();
                }

                DuplicateAudioInspectionWindow Open()
                {
                    Wait(manager.OpenAsync([target], budget =>
                    {
                        var maker = new DuplicateAudioPreview(admission, 0, (_, storage) =>
                            new(() => session.Get("comparison"), session.IsManagedPath, storage: storage),
                            temporaryStorage: budget);
                        return new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), static () => false,
                            (PlayerSettingsSnapshot _, out BassAudioSession owned) =>
                                BassAudioWriter.InitializeOwnedSession(out owned, SampleRate.SAMPLE_RATE_48000Hz,
                                    AudioResamplingQuality.Default, NullOutputProcessing.Raw, 1f));
                    }), "詳細窓を表示");
                    DuplicateAudioInspectionWindow shown = manager.ActiveWindow ?? throw new AssertFailedException("詳細窓が未表示");
                    Wait(shown.WorkCompletion, "素材の準備");
                    return shown;
                }

                static void Wait(Task task, string stage) => TestUiDispatcherHost.AwaitTaskOnDispatcher(task, stage);
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>閉鎖前の再表示は失効し、その後の表示は旧音声を待つ。終了時は旧窓と音声が先に終わっても進行中のPCM削除を最後まで待つ。</summary>
    /// <remarks>画面外の実窓から素材を再生し、Null出力の初期化と専有PCMの削除だけを入口で待ち合わせる。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ClosingInvalidatesRedisplayWaitingForPendingPcm(bool shuttingDown)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var session = new TemporaryDirectorySession(workspace.GetPath("managed"));
        (DuplicateAudioInspectionTarget target, _) = CreateSpillFixture(workspace);
        AudioDuplicateFolderInspection found = new AudioDuplicateFolderInspector().Inspect(new AudioDuplicateInspectionRequest(target.Folder, null));
        target = target with { Diagnostics = found.PairDiagnostics };
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        using var releaseAudio = new ManualResetEventSlim();
        using var releaseCleanup = new ManualResetEventSlim();
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            TestUiDispatcherHost.RunWindowTest(scope =>
            {
                var owner = new Window { Content = new TextBlock { Text = "redisplay fixture" } };
                scope.ShowAndWaitForContentRendered(owner);
                var manager = new DuplicateAudioInspectionWindowManager(owner) { PrepareWindowForShow = scope.PrepareForOwnedPresentation };
                int created = 0;
                Task? redisplay = null;
                string? oldPcm = null;
                try
                {
                    WaitTask(Open(), "最初の窓の表示");
                    DuplicateAudioInspectionWindow first = manager.ActiveWindow ?? throw new AssertFailedException("窓が未表示");
                    Wait(first, "素材の準備");
                    Click(PlayPause((DuplicateAudioDeck)first.FindName("materials")));
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(playing.Task, "旧窓がNull出力を所有");
                    redisplay = Open();
                    TestUiDispatcherHost.AwaitPresentationOnDispatcher(retrying.Task, "再表示が旧PCMの削除を再試行");
                    if (shuttingDown)
                    {
                        Task shutdown = manager.CompleteShutdownAsync();
                        releaseAudio.Set();
                        Wait(first, "先に閉鎖と音声の回収を完了");
                        TestUiDispatcherHost.ProcessQueuedBackground();
                        Assert.IsNull(BassAudioPlayer.ActiveSession);
                        Assert.IsNull(manager.ActiveWindow);
                        Assert.IsTrue(File.Exists(oldPcm));
                        Assert.IsFalse(shutdown.IsCompleted, "閉鎖した窓の外で始めたPCM削除もまだ終わっていない。");
                        WaitTask(Open(), "終了受付を閉じた後の表示要求");
                        releaseCleanup.Set();
                        WaitTask(shutdown, "PCM削除後の終了");
                        Assert.IsFalse(File.Exists(oldPcm));
                        WaitTask(redisplay, "終了で失効した再表示");
                        Assert.IsNull(manager.ActiveWindow);
                        Assert.AreEqual(1, created);
                        return;
                    }
                    first.Close();
                    releaseCleanup.Set();
                    WaitTask(redisplay, "閉じる前の再表示の終端");
                    Assert.IsNull(manager.ActiveWindow);
                    Assert.AreEqual(1, created);
                    Assert.IsNotNull(BassAudioPlayer.ActiveSession);
                    Task fresh = Open();
                    Assert.IsFalse(fresh.IsCompleted);
                    Assert.IsNull(manager.ActiveWindow);
                    releaseAudio.Set();
                    WaitTask(fresh, "閉じた後に明示した表示");
                    Assert.AreEqual(2, created);
                    Assert.IsNotNull(manager.ActiveWindow);
                    Assert.AreNotSame(first, manager.ActiveWindow);
                    Wait(manager.ActiveWindow, "新しい窓の素材の準備");
                    Assert.IsNull(BassAudioPlayer.ActiveSession);
                }
                finally
                {
                    releaseCleanup.Set();
                    releaseAudio.Set();
                    WaitTask(manager.CompleteShutdownAsync(), "詳細窓を終了");
                    if (redisplay != null) { WaitTask(redisplay, "テストのPCM削除を回収"); }
                    owner.Close();
                }

                Task Open() => manager.OpenAsync([target], storage =>
                {
                    Assert.IsNull(BassAudioPlayer.ActiveSession, "新しい窓は旧セッションを所有したまま開かない。");
                    if (++created == 1)
                    {
                        // 過去の削除失敗としてこの専有PCMを残し、次の再表示が実際に再試行へ入ったことを観測する。
                        int retired = 0;
                        using (var previous = new DuplicateAudioTemporaryWorkspace(() => session.Get("previous"), path =>
                        {
                            if (Volatile.Read(ref retired) == 0) { return false; }
                            retrying.TrySetResult();
                            if (!releaseCleanup.Wait(TimeSpan.FromSeconds(20))) { throw new TimeoutException("PCM回収待ち"); }
                            return session.IsManagedPath(path);
                        }, _ => ulong.MaxValue, storage: storage))
                        using (Stream writer = previous.Open(true, new(48000, AudioChannelLayout.CreateStandard(2), 1), out FloatPcmFile pcm))
                        {
                            oldPcm = pcm.Path;
                            writer.Write(new byte[8]);
                        }
                        Volatile.Write(ref retired, 1);
                    }
                    var maker = new DuplicateAudioPreview(new ChartFileOperationSynchronizer(), temporaryStorage: storage);
                    return new DuplicateAudioInspectionWindow(maker, () => (settings, false, false), static () => false,
                        (PlayerSettingsSnapshot _, out BassAudioSession owned) =>
                        {
                            BassAudioWriter.InitializeOwnedSession(out owned, SampleRate.SAMPLE_RATE_48000Hz,
                                AudioResamplingQuality.Default, NullOutputProcessing.Raw, 1f);
                            playing.TrySetResult();
                            if (!releaseAudio.Wait(TimeSpan.FromSeconds(20))) { throw new TimeoutException("旧窓の音声待ち"); }
                        });
                });
                static void WaitTask(Task task, string stage) => TestUiDispatcherHost.AwaitTaskOnDispatcher(task, stage);
            });
        }
        finally
        {
            session.RemoveAllAsync().GetAwaiter().GetResult();
            BassAudioRuntime.Shutdown();
        }
    }

    /// <summary>書式文字列の最初の引数より前の固定部分。引数の値に依存せずに文言の役割を判定する。</summary>
    private static string Fixed(string format) => format[..format.IndexOf('{', StringComparison.Ordinal)].Trim();

    /// <summary>ツールチップを実際に開き、折り返して表示する文字列を返す。</summary>
    private static string ReadWrappedToolTip(TestWindowPresentationScope scope, FrameworkElement owner)
    {
        var tip = (ToolTip)owner.ToolTip;
        scope.TrackToolTip(tip);
        tip.PlacementTarget = owner;
        try
        {
            tip.IsOpen = true;
            TestUiDispatcherHost.ProcessQueuedPresentation();
            var text = (TextBlock)tip.Content;
            Assert.AreEqual(TextWrapping.Wrap, text.TextWrapping);
            return text.Text;
        }
        finally { tip.IsOpen = false; }
    }

    private static (DuplicateAudioInspectionTarget Target, string Chart) CreateSpillFixture(TestWorkspace workspace)
    {
        string folder = workspace.GetPath("original");
        WriteWave(Path.Combine(folder, "test.wav"), 48000, 2, Noise(48000, seed: 16));
        File.Copy(OggFixture, Path.Combine(folder, "test.ogg"));
        string chart = Path.Combine(folder, "test.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 test.wav\n#00101:01\n#00201:01\n");
        return (new DuplicateAudioInspectionTarget("test", folder, [], [], ["test"], [], true), chart);
    }

    /// <summary>実の合成の途中の取消で出音を採用せず、ネイティブとライブラリの受付を解放する。別所有者の音声がある場合は取り上げない。</summary>
    [TestMethod]
    public void CancelDuringRenderAndRejectOtherOwnerWithoutReleasingIt()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string folder = workspace.GetPath("cancel");
        WriteWave(Path.Combine(folder, "test.wav"), 48000, 2, Noise(48000, seed: 42));
        string chart = Path.Combine(folder, "chart.bms");
        File.WriteAllText(chart, "#PLAYER 1\n#TITLE test\n#BPM 120\n#WAV01 test.wav\n#00101:01\n#00401:01\n");
        var target = new DuplicateAudioInspectionTarget("test", folder, [], [], ["test"], [], true);
        PlayerSettingsSnapshot settings = new SettingsPlayerSettingsGateway(static () => new Settings()).CaptureSnapshot();
        var admission = new ChartFileOperationSynchronizer();
        var maker = new DuplicateAudioPreview(admission);
        using var cancel = new CancellationTokenSource();
        try
        {
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                maker.RenderChart(target, chart, false, false, settings, cancel.Token,
                    (_, ratio) => { if (ratio > 0 && ratio < 1) { cancel.Cancel(); } }));
            Assert.IsNull(BassAudioPlayer.ActiveSession);
            Assert.IsFalse(admission.IsActive);
            BassAudioWriter.InitializeOwnedSession(out BassAudioSession other);
            try
            {
                DuplicateAudioPreviewException exception = Assert.ThrowsExactly<DuplicateAudioPreviewException>(() =>
                    maker.RenderChart(target, chart, false, false, settings, CancellationToken.None));
                Assert.AreEqual(DuplicateAudioPreviewFailure.Busy, exception.Reason);
                Assert.AreSame(other, BassAudioPlayer.ActiveSession);
            }
            finally { Assert.IsTrue(BassAudioPlayer.Free(other)); }
        }
        finally { BassAudioRuntime.Shutdown(); }
    }
}
