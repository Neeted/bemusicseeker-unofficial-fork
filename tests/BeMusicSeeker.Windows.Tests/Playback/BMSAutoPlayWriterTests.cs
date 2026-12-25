using System.Buffers.Binary;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using ManagedBass.Enc;
using Ribbit.BMS;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Tests;

[TestClass]
[DoNotParallelize]
public sealed class BMSAutoPlayWriterTests
{
    private SampleRate previousFrequency;
    private SampleFormat previousFormat;
    private float previousDefaultVolume;
    private float previousDeviceVolume;
    private bool previousDeviceMuted;
    private BassAudioSession? ownedSession;

    [TestInitialize]
    public void InitializeAudioRuntime()
    {
        previousFrequency = BassAudioPlayer.Frequency;
        previousFormat = BassAudioPlayer.Format;
        previousDefaultVolume = BassAudioPlayer.DefaultVolume;
        previousDeviceVolume = BassAudioPlayer.DeviceVolume;
        previousDeviceMuted = BassAudioPlayer.IsDeviceMuted;

        BassAudioPlayer.Free();
        BassAudioRuntime.Shutdown();
        BassAudioPlayer.Frequency = SampleRate.SAMPLE_RATE_48000Hz;
        BassAudioPlayer.Format = SampleFormat.SAMPLE_FLOAT_32BIT;
        BassAudioWriter.InitializeOwnedSession(out ownedSession);
        BassAudioPlayer.IsDeviceMuted = false;
        BassAudioPlayer.DeviceVolume = 0.23f;
        BassAudioPlayer.IsDeviceMuted = true;
    }

    [TestCleanup]
    public void ShutdownAudioRuntime()
    {
        ExceptionDispatchInfo? failure = null;
        CaptureCleanup(ref failure, () =>
        {
            if (!BassAudioWriter.TryReleaseEncoder())
            {
                throw new InvalidOperationException("The writer encoder owner did not release.");
            }
        });
        CaptureCleanup(ref failure, () =>
        {
            if (ownedSession == null)
            {
                BassAudioPlayer.Free();
            }
            else if (!BassAudioPlayer.Free(ownedSession))
            {
                throw new InvalidOperationException("The writer audio session did not release.");
            }
        });
        CaptureCleanup(ref failure, BassAudioRuntime.Shutdown);
        CaptureCleanup(ref failure, () => BassAudioPlayer.IsDeviceMuted = previousDeviceMuted);
        CaptureCleanup(ref failure, () => BassAudioPlayer.DeviceVolume = previousDeviceVolume);
        CaptureCleanup(ref failure, () => BassAudioPlayer.DefaultVolume = previousDefaultVolume);
        CaptureCleanup(ref failure, () => BassAudioPlayer.Frequency = previousFrequency);
        CaptureCleanup(ref failure, () => BassAudioPlayer.Format = previousFormat);
        ownedSession = null;
        failure?.Throw();
    }

    /// <summary>特殊STOPの譜面も書き出しは標準時刻を使い、発音位置と最後の音源EOFを出力WAVに保ちます。</summary>
    [TestMethod]
    public void WriterKeepsStandardTimingForLr2SpecialStop()
    {
        using var directory = new TemporaryDirectory();
        string path = directory.File("special-stop.bms");
        Lr2SpecialStopAudioFixture.Write(path);
        const string outputName = "standard";
        using var writer = new BMSAutoPlayWriter(PlaybackChart.Load(path));
        writer.LoadResources();
        writer.Write(EncoderType.WAVE, 0.4f, directory.File(outputName), BMSAutoPlayWriter.Normalization.NONE);
        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(File.ReadAllBytes(directory.File(outputName + ".wav")));
        Assert.AreEqual(58800, wave.DataLength / (wave.Channels * sizeof(float)));
        foreach ((int start, float sample) in new[] { (45600, 0.0625f), (46800, 0.125f), (48000, 0.1875f), (49200, 0.25f) })
        {
            Assert.AreEqual(0f, ReadFloatSample(wave, start - 1, 0), 1e-6f);
            Assert.AreEqual(sample * 0.16f, ReadFloatSample(wave, start, 0), 1e-6f);
        }
        Assert.AreEqual(0.04f, ReadFloatSample(wave, 58799, 0), 1e-6f);
    }

    /// <summary>bmson継続ノートの挿入は昇降rateでも物理PCMとEOFを変えず、最初の継続指定と後続継続で二重発音しない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow(48000, 48000, 100, 100, 120)]
    [DataRow(48000, 44100, 100, 92, 120)]
    [DataRow(44100, 48000, 92, 101, 120)]
    [DataRow(32000, 48000, 4, 6, 16000)]
    public void BmsonWriterContinuationInsertionKeepsContinuousPcmAndPhysicalEof(
        int sourceRate, int outputRate, int sourceFrames, int expectedFrames, int bpm)
    {
        ReinitializeAudioRuntime(SampleFormat.SAMPLE_FLOAT_32BIT, (SampleRate)outputRate);
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(sourceRate, sourceFrames, frame => 0.05f + frame * 0.0001f));
        string prefix = "{\"info\":{\"init_bpm\":" + bpm + "},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":";
        AudioTestWaveFile baseline = WriteBmsonOutput(directory, "restart-only", prefix + "[{\"y\":0}]}]}");
        Assert.AreEqual(expectedFrames, baseline.DataLength / (baseline.Channels * sizeof(float)));
        foreach (bool firstContinues in new[] { false, true })
        {
            string json = prefix + "[{\"y\":0,\"c\":" + (firstContinues ? "true" : "false")
                + "},{\"y\":1,\"c\":true},{\"y\":2,\"c\":true}]}]}";
            PlaybackChart logical = BmsonPlaybackFixture.Parse(json);
            Assert.AreEqual(3, logical.AudioEvents.Count);
            AudioTestWaveFile withContinuations = WriteBmsonOutput(directory, "continuations-" + firstContinues, json);
            AssertSamePcm(baseline, withContinuations);
        }
        if (sourceRate == outputRate)
        {
            for (int frame = 0; frame < sourceFrames; frame++)
            {
                Assert.AreEqual((0.05f + frame * 0.0001f) * 0.16f, ReadFloatSample(baseline, frame, 0), 1e-6f);
            }
        }
    }

    /// <summary>同一channel同時sliceは一回だけ発音し、別channelの同path音声は重ねて加算する。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void BmsonWriterSharedSliceIsOnceButSeparateChannelsOverlap()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, 4800, _ => 0.125f));
        AudioTestWaveFile wave = WriteBmsonOutput(directory, "shared", "{\"info\":{\"init_bpm\":120},\"sound_channels\":["
            + "{\"name\":\"audio.wav\",\"notes\":[{\"y\":0,\"x\":1},{\"y\":0,\"x\":2},{\"y\":0}]},"
            + "{\"name\":\"audio.wav\",\"notes\":[{\"y\":0,\"x\":1}]}]}");
        Assert.AreEqual(4800, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreEqual(0.04f, ReadFloatSample(wave, 10, 0), 1e-6f);
    }

    /// <summary>継続を挟む再開始のPCMと終端を独立再開始入力と一致させ、別channelでは音量を重ねる。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void BmsonWriterContinuationRunsPreserveRestartAndSamePathChannelOverlap()
    {
        using var directory = new TemporaryDirectory();
        float[] samples = new float[48000 * 2];
        Array.Fill(samples, 0.125f);
        File.WriteAllBytes(directory.File("audio.wav"), ScheduledAudioFixture.BuildFloatWave(48000, samples));
        const string prefix = "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":";
        AudioTestWaveFile restarted = WriteBmsonOutput(directory, "restarted", prefix
            + "[{\"y\":0},{\"y\":60,\"c\":true},{\"y\":120},{\"y\":180,\"c\":true}]}]}");
        AudioTestWaveFile restartOnly = WriteBmsonOutput(directory, "restart-pair", prefix + "[{\"y\":0},{\"y\":120}]}]}");
        AssertSamePcm(restartOnly, restarted);
        Assert.AreEqual(60000, restarted.DataLength / (restarted.Channels * sizeof(float)));
        Assert.AreEqual(0.02f, ReadFloatSample(restarted, 1000, 0), 1e-6f);
        Assert.AreEqual(0.04f, ReadFloatSample(restarted, 24000, 0), 1e-6f);
        Assert.AreEqual(0.02f, ReadFloatSample(restarted, 50000, 0), 1e-6f);

        AudioTestWaveFile single = WriteBmsonOutput(directory, "one-channel", prefix + "[{\"y\":0},{\"y\":60,\"c\":true}]}]}");
        AudioTestWaveFile separate = WriteBmsonOutput(directory, "two-channels", prefix
            + "[{\"y\":0},{\"y\":60,\"c\":true}]},{\"name\":\"audio.wav\",\"notes\":[{\"y\":0},{\"y\":60,\"c\":true}]}]}");
        Assert.AreEqual(single.DataLength, separate.DataLength);
        for (int frame = 0; frame < 48000; frame++)
        {
            for (int channel = 0; channel < single.Channels; channel++)
            {
                Assert.AreEqual(2 * ReadFloatSample(single, frame, channel), ReadFloatSample(separate, frame, channel), 1e-6f);
            }
        }
    }

    /// <summary>後続の再開始が先行継続runのEOF尾部を切らず、重なり区間と最後のframeを出力に残す。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void BmsonWriterRestartDoesNotCutAnEarlierContinuationEofTail()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, 144000, _ => 0.125f));
        AudioTestWaveFile wave = WriteBmsonOutput(directory, "overlap", "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":["
            + "{\"y\":0},{\"y\":240,\"c\":true},{\"y\":480},{\"y\":720,\"c\":true}]}]}");
        Assert.AreEqual(192000, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreEqual(0.02f, ReadFloatSample(wave, 12000, 0), 1e-6f);
        Assert.AreEqual(0.04f, ReadFloatSample(wave, 60000, 0), 1e-6f);
        Assert.AreEqual(0.02f, ReadFloatSample(wave, 156000, 0), 1e-6f);
        Assert.AreNotEqual(0f, ReadFloatSample(wave, 191999, 0));
    }

    /// <summary>LNの論理終端で音声を切らず、明示upと孤立upを各pulseで発音し、未対象key／mine音源を混入しない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void BmsonWriterLongNoteDoesNotCutAudioAndExplicitOrphanUpSoundsAtItsOwnPulse()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, 48000, _ => 0.125f));
        File.WriteAllBytes(directory.File("release.wav"), BuildFloatWave(48000, 480, _ => 0.25f));
        File.WriteAllBytes(directory.File("ignored.wav"), BuildFloatWave(48000, 48000, _ => 0.75f));
        AudioTestWaveFile wave = WriteBmsonOutput(directory, "release", "{\"info\":{\"init_bpm\":120,\"mode_hint\":\"custom\"},\"sound_channels\":["
            + "{\"name\":\"audio.wav\",\"notes\":[{\"y\":0,\"x\":1,\"l\":240}]},"
            + "{\"name\":\"release.wav\",\"notes\":[{\"y\":240,\"x\":1,\"up\":true}]},"
            + "{\"name\":\"release.wav\",\"notes\":[{\"y\":360,\"x\":99,\"up\":true}]}],"
            + "\"key_channels\":[{\"name\":\"ignored.wav\",\"notes\":[{\"y\":0}]}],\"mine_channels\":[{\"name\":\"ignored.wav\",\"notes\":[{\"y\":0}]}],\"scroll_events\":[{\"y\":0,\"rate\":3}]}");
        Assert.AreEqual(48000, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreEqual(0.02f, ReadFloatSample(wave, 100, 0), 1e-6f);
        Assert.AreEqual(0.06f, ReadFloatSample(wave, 24010, 0), 1e-6f);
        Assert.AreEqual(0.06f, ReadFloatSample(wave, 36010, 0), 1e-6f);
        Assert.AreEqual(0.02f, ReadFloatSample(wave, 40000, 0), 1e-6f);
    }

    /// <summary>BMSの親参照と譜面側同名別音源、bmsonの通常参照で破損wavから正常oggへ代替した実保存が直接正常入力と全PCM・長さで一致する。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WriterFallbackMatchesDirectHealthySourcePcmAndFrames(bool bmson)
    {
        using var directory = new TemporaryDirectory();
        byte[] input = BuildFloatWave(48000, 17, frame => 0.05f + frame * 0.001f);
        string sourceDirectory = directory.File(bmson ? "" : "a");
        string chartDirectory = directory.File(bmson ? "" : "a/b/c");
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(chartDirectory);
        File.WriteAllBytes(Path.Combine(sourceDirectory, "tone.wav"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(sourceDirectory, "tone.ogg"), input);
        File.WriteAllBytes(Path.Combine(chartDirectory, "direct.wav"), input);
        if (!bmson)
        {
            File.WriteAllBytes(Path.Combine(chartDirectory, "tone.wav"), BuildFloatWave(48000, 9, _ => 0.25f));
        }
        AudioTestWaveFile Render(string name, string resource)
        {
            string path = Path.Combine(chartDirectory, name + (bmson ? ".bmson" : ".bms"));
            File.WriteAllText(path, bmson
                ? "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"" + resource + "\",\"notes\":[{\"y\":0}]}]}"
                : "#BPM 120\n#WAV01\t" + resource + "\n#00011:01\n");
            using var writer = new BMSAutoPlayWriter(PlaybackChart.Load(path));
            writer.LoadResources();
            Assert.AreEqual(0, writer.OmittedAudioSources.Count);
            writer.Write(EncoderType.WAVE, 0.4f, directory.File(name + "-out"), BMSAutoPlayWriter.Normalization.NONE);
            return AudioTestWaveFileReader.Read(File.ReadAllBytes(directory.File(name + "-out.wav")));
        }
        AssertSamePcm(Render("direct", "direct.wav"), Render("fallback", bmson ? "tone" : "../../tone.wav"));
    }

    /// <summary>BMS・bmsonとも同名directoryを出力ベース名として扱い、既存完成fileがある場合は親directory直下で採番し、入力と既存file・directoryを保全する。</summary>
    /// <remarks>実NULL_DEVICEの読込み・render・WAVE保存を通し、名前だけでなく既知入力のNONE増幅PCMと副作用を確認する。共有native状態は既存fixtureが直列所有・復元する。</remarks>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void WriterTreatsExistingDirectoryAsFileBaseAndPreservesExistingEntries(bool bmson, bool existingOutput)
    {
        using var directory = new TemporaryDirectory();
        string inputDirectory = directory.File("Input");
        string outputDirectory = directory.File("Out");
        string outputBase = Path.Combine(outputDirectory, "Song");
        Directory.CreateDirectory(inputDirectory);
        Directory.CreateDirectory(outputBase);
        string keepPath = Path.Combine(outputBase, "keep.bin");
        byte[] keepBytes = [4, 8, 15, 16, 23, 42];
        File.WriteAllBytes(keepPath, keepBytes);
        string sourcePath = Path.Combine(inputDirectory, "audio.wav");
        byte[] sourceBytes = BuildFloatWave(48000, 480, _ => 0.125f);
        File.WriteAllBytes(sourcePath, sourceBytes);
        string chartPath = Path.Combine(inputDirectory, bmson ? "chart.bmson" : "chart.bms");
        File.WriteAllText(chartPath, bmson
            ? "{\"info\":{\"title\":\"Different title\",\"artist\":\"Different artist\",\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":[{\"y\":0}]}]}"
            : "#TITLE Different title\n#ARTIST Different artist\n#BPM 120\n#WAV01 audio.wav\n#00011:01\n");
        byte[] chartBytes = File.ReadAllBytes(chartPath);
        string existingPath = outputBase + ".wav";
        byte[] existingBytes = BuildFloatWave(48000, 7, _ => -0.25f);
        if (existingOutput)
        {
            File.WriteAllBytes(existingPath, existingBytes);
        }

        using (var writer = new BMSAutoPlayWriter(PlaybackChart.Load(chartPath)))
        {
            writer.LoadResources();
            writer.Write(EncoderType.WAVE, 0.4f, outputBase, BMSAutoPlayWriter.Normalization.NONE);
        }

        string expectedOutputPath = outputBase + (existingOutput ? " (2).wav" : ".wav");
        CollectionAssert.AreEquivalent(
            existingOutput ? new[] { existingPath, expectedOutputPath } : new[] { expectedOutputPath },
            Directory.GetFiles(outputDirectory));
        CollectionAssert.AreEqual(new[] { outputBase }, Directory.GetDirectories(outputDirectory));
        CollectionAssert.AreEqual(new[] { keepPath }, Directory.GetFileSystemEntries(outputBase));
        CollectionAssert.AreEqual(keepBytes, File.ReadAllBytes(keepPath));
        CollectionAssert.AreEqual(chartBytes, File.ReadAllBytes(chartPath));
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(sourcePath));
        if (existingOutput)
        {
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
        }

        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(File.ReadAllBytes(expectedOutputPath));
        Assert.AreEqual((ushort)3, wave.Format);
        Assert.AreEqual((ushort)32, wave.BitsPerSample);
        Assert.AreEqual(48000, wave.SampleRate);
        Assert.AreEqual((ushort)2, wave.Channels);
        int frameSize = wave.Channels * sizeof(float);
        Assert.IsTrue(wave.DataLength >= 480 * frameSize);
        Assert.AreEqual(0, wave.DataLength % frameSize);
        for (int frame = 0; frame < wave.DataLength / frameSize; frame++)
        {
            for (int channel = 0; channel < wave.Channels; channel++)
            {
                float sample = ReadFloatSample(wave, frame, channel);
                Assert.IsTrue(float.IsFinite(sample));
                if (frame < 480)
                {
                    // 固定入力0.125とNONE係数0.16から独立に求めたPCM。
                    Assert.AreEqual(0.02f, sample, 1e-6f);
                }
            }
        }
    }

    /// <summary>
    /// エンコーダーの作成と開始の後に取消済みの状態でPCMを供給すると供給が取消で終わり、未完成出力の破棄が採番した出力だけを削除することを確認します。
    /// 出力先には同名の既存ファイルがあり、内容も含めて保全され、エンコーダーが解放されます。
    /// </summary>
    /// <remarks>
    /// 書出し段階の取消で未完成ファイルを削除する経路(WritePcmの取消と出力の破棄)を、実encoderで直接通します。
    /// 合成中の取消ではencoder未作成のため通らない経路です。未完成ファイルの残留、既存ファイルの削除、encoderの解放漏れを検出します。
    /// </remarks>
    [TestMethod]
    public void WriterCancelledWhileWritingPcmDiscardsOnlyTheNumberedIncompleteOutput()
    {
        using var directory = new TemporaryDirectory();
        byte[] existingBytes = [1, 2, 3, 4];
        File.WriteAllBytes(directory.File("X.wav"), existingBytes);
        string numbered = directory.File("X (2).wav");

        BassAudioWriter.CreateEncoderWAV(directory.File("X"));
        BassAudioWriter.StartRecording();
        Assert.IsTrue(File.Exists(numbered), "開始後は採番した出力が作られている必要があります。");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(
            () => BassAudioWriter.WritePcm(new float[2 * 4800], cancellation.Token));

        Assert.IsTrue(BassAudioWriter.TryDiscardIncompleteOutput());

        Assert.IsFalse(File.Exists(numbered));
        CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(directory.File("X.wav")));
        Assert.IsNull(BassAudioWriter.EncoderCommandLine);
        Assert.AreEqual(PlayState.Stopped, BassAudioWriter.RecordState);
    }

    /// <summary>
    /// 変換の書出しへ進む通知で取り消すと、<see cref="BMSAutoPlayWriter.Write"/> が取消で終わり、出力が作られず、同名の既存ファイルが保全されエンコーダーが解放されることを確認します。
    /// </summary>
    /// <remarks>書出し段階の取消の入口(Writeの取消の捕捉と破棄)を通し、取消で出力や所有が残る誤りを検出します。</remarks>
    [TestMethod]
    public void WriterCancelledAtTheWritingStageLeavesNoOutputAndKeepsTheExistingFile()
    {
        using var directory = new TemporaryDirectory();
        byte[] existingBytes = [1, 2, 3, 4];
        File.WriteAllBytes(directory.File("X.wav"), existingBytes);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, 4800, _ => 0.125f));
        string chartPath = directory.File("chart.bmson");
        File.WriteAllText(chartPath, "{\"info\":{\"init_bpm\":120},\"sound_channels\":[{\"name\":\"audio.wav\",\"notes\":[{\"y\":0}]}]}");
        using var cancellation = new CancellationTokenSource();
        using var writer = new BMSAutoPlayWriter(PlaybackChart.Load(chartPath));
        writer.LoadResources();

        Assert.ThrowsExactly<OperationCanceledException>(() => writer.Write(
            EncoderType.WAVE,
            0.4f,
            directory.File("X"),
            BMSAutoPlayWriter.Normalization.NONE,
            1f,
            cancellation.Token,
            reportWriting: cancellation.Cancel));

        CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(directory.File("X.wav")));
        Assert.IsFalse(File.Exists(directory.File("X (2).wav")));
        Assert.IsNull(BassAudioWriter.EncoderCommandLine);
    }

    private static AudioTestWaveFile WriteBmsonOutput(TemporaryDirectory directory, string name, string json)
    {
        string path = directory.File(name + ".bmson");
        File.WriteAllText(path, json);
        using var writer = new BMSAutoPlayWriter(PlaybackChart.Load(path));
        writer.LoadResources();
        writer.Write(EncoderType.WAVE, 0.4f, directory.File(name + "-output"), BMSAutoPlayWriter.Normalization.NONE);
        return AudioTestWaveFileReader.Read(File.ReadAllBytes(directory.File(name + "-output.wav")));
    }

    /// <summary>欠落・ゼロ・空窓の後続音を音声終端へ含めず、正常な再開始と別channelだけを延長し、全空入力はencoder作成前に拒否する。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow("missing", 480)]
    [DataRow("zero", 480)]
    [DataRow("empty-window", 480)]
    [DataRow("restart", 24480)]
    [DataRow("separate-channel", 24480)]
    [DataRow("zero-only", 0)]
    [DataRow("empty-window-only", 0)]
    public void BmsonAudioEndUsesOnlyNonemptyVoicesAcrossLoadPreparationAndWriter(string laterKind, int expectedFrames)
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(48000, 480, _ => 0.125f));
        using var zero = AudioMixerSignalFixture.TemporaryFloatWave.Create(48000, 0, _ => 0f);
        File.Copy(zero.Path, directory.File("zero.wav"));
        const string first = "{\"name\":\"audio.wav\",\"notes\":[{\"y\":0,\"x\":1}]}";
        bool onlyEmpty = laterKind.EndsWith("-only", StringComparison.Ordinal);
        string laterName = laterKind == "missing" ? "missing.wav" : laterKind.StartsWith("zero", StringComparison.Ordinal) ? "zero.wav" : "audio.wav";
        string channels = laterKind == "restart"
            ? "{\"name\":\"audio.wav\",\"notes\":[{\"y\":0,\"x\":1},{\"y\":240,\"x\":1}]}"
            : (onlyEmpty ? "" : first + ",") + "{\"name\":\"" + laterName + "\",\"notes\":[{\"y\":240,\"x\":2}]}";
        string json = "{\"info\":{\"init_bpm\":120,\"resolution\":240},\"sound_channels\":[" + channels + "],\"lines\":[{\"y\":240}]}";
        string path = directory.File("chart.bmson");
        File.WriteAllText(path, json);
        var chart = PlaybackChart.Load(path);
        if (laterKind.StartsWith("empty-window", StringComparison.Ordinal))
        {
            // 解析情報を保ったまま、共通音声入口の空source窓を復号PCMで検査します。
            PlaybackAudioEvent[] events = chart.AudioEvents.ToArray();
            events[^1] = events[^1] with { SourceStart = PlaybackTime.FromTimeSpan(TimeSpan.FromSeconds(0.5)) };
            chart = new PlaybackChart(chart.Path, chart.Hash, chart.Title, chart.Subtitle, chart.Artist, chart.Subartist,
                chart.Genre, chart.Bpm, chart.MinBpm, chart.MaxBpm, chart.Total, chart.ModeHint,
                PlaybackTime.FromTimeSpan(chart.Duration), chart.ResourceNames.ToArray(), events,
                chart.Controls.ToArray(), chart.CountTimes.ToArray());
        }
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), chart.Duration);
        Assert.AreEqual(onlyEmpty ? 1 : 2, chart.TotalNoteCount);
        Assert.AreEqual(TimeSpan.FromSeconds(0.5), chart.AudioEvents[^1].Start.ToTimeSpan());
        var expectedDuration = TimeSpan.FromTicks(expectedFrames * TimeSpan.TicksPerSecond / 48000);
        void AssertLoaded(BMSAutoPlayer player)
        {
            Assert.AreSame(chart, player.Chart);
            Assert.AreEqual(expectedDuration, player.MusicDuration);
            Assert.AreEqual(chart.Duration, player.BmsDuration);
            Assert.AreEqual(chart.TotalNoteCount, player.Chart.TotalNoteCount);
            Assert.AreEqual(expectedFrames == 0 ? 0 : laterKind is "restart" or "separate-channel" ? 2 : 1, player.AudioSchedule.Events.Count);
            Assert.AreEqual(laterKind == "missing" ? 1 : 0, player.OmittedAudioSources.Count);
        }
        using (var normal = new BMSAutoPlayer(chart))
        {
            normal.LoadResources();
            AssertLoaded(normal);
        }
        var prepared = PreparedBmsSong.Prepare(chart, 1f, AudioCandidateOrder.Default);
        using (var adopted = new BMSAutoPlayer(chart))
        {
            adopted.AdoptPreparedSong(prepared);
            AssertLoaded(adopted);
        }
        using var writer = new BMSAutoPlayWriter(chart);
        writer.LoadResources();
        AssertLoaded(writer);
        string output = directory.File("actual-output");
        if (expectedFrames == 0)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => writer.Write(EncoderType.WAVE, 0.4f, output, BMSAutoPlayWriter.Normalization.NONE));
            Assert.IsFalse(File.Exists(output + ".wav"), "0frameはencoder作成前に拒否します。");
            return;
        }
        writer.Write(EncoderType.WAVE, 0.4f, output, BMSAutoPlayWriter.Normalization.NONE);
        AudioTestWaveFile actual = AudioTestWaveFileReader.Read(File.ReadAllBytes(output + ".wav"));
        Assert.AreEqual(expectedFrames, actual.DataLength / (actual.Channels * sizeof(float)));
        if (expectedFrames == 480)
        {
            AssertSamePcm(WriteBmsonOutput(directory, "healthy", "{\"info\":{\"init_bpm\":120},\"sound_channels\":[" + first + "]}"), actual);
        }
        else
        {
            Assert.AreEqual(0f, ReadFloatSample(actual, 1000, 0));
            Assert.AreEqual(0.02f, ReadFloatSample(actual, 24479, 0), 1e-6f);
        }
    }

    private static void AssertSamePcm(AudioTestWaveFile expected, AudioTestWaveFile actual)
    {
        Assert.AreEqual(expected.Format, actual.Format);
        Assert.AreEqual(expected.SampleRate, actual.SampleRate);
        Assert.AreEqual(expected.Channels, actual.Channels);
        Assert.AreEqual(expected.DataLength, actual.DataLength);
        int frames = expected.DataLength / (expected.Channels * sizeof(float));
        for (int frame = 0; frame < frames; frame++)
        {
            for (int channel = 0; channel < expected.Channels; channel++)
            {
                Assert.AreEqual(ReadFloatSample(expected, frame, channel), ReadFloatSample(actual, frame, channel), 1e-6f);
            }
        }
    }

    /// <summary>UTF-8 BOM有無の先頭BPMを通常読込みし、2秒の初回発音を一回描画・peak正規化して、前方無音と可聴deviceの音量・muteを保つ。</summary>
    /// <remarks>PlaybackChart.Loadから実NULL_DEVICEの音源読込み・描画・encoder保存まで接続し、BOM補正が有限PCMの発音位置と保存長へ届くことを確認するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Write_RendersInitialNoteOnceAndIgnoresDeviceVolumeAndMute(bool includeBom)
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildPcmWave());
        File.WriteAllText(
            directory.File("chart.bms"),
            "#BPM 120\n#PLAYER 1\n#TITLE offline output\n#ARTIST test\n"
                + "#WAV01 audio.wav\n#00101:01\n",
            new UTF8Encoding(includeBom));
        string outputWithoutExtension = directory.File("converted");

        var chart = PlaybackChart.Load(directory.File("chart.bms"));
        Assert.AreEqual(20000000L, chart.AudioEvents.Single().Start.ToTimeSpan().Ticks);
        using var writer = new BMSAutoPlayWriter(chart);
        writer.LoadResources();
        // #001は120 BPMの2秒地点で、0.1秒の音源を含むチャート長は2.1秒です。
        const long expectedFrameCount = 2L * 48000 + 4800;

        writer.Write(
            EncoderType.WAVE,
            quality: 0.4f,
            outputWithoutExtension,
            BMSAutoPlayWriter.Normalization.PEAK_LEVEL);

        Assert.AreEqual(0.23f, BassAudioPlayer.DeviceVolume);
        Assert.IsTrue(BassAudioPlayer.IsDeviceMuted);

        byte[] output = File.ReadAllBytes(outputWithoutExtension + ".wav");
        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(output);
        Assert.AreEqual((ushort)3, wave.Format);
        int channels = wave.Channels;
        int sampleRate = wave.SampleRate;
        int dataLength = wave.DataLength;
        Assert.AreEqual(48000, sampleRate);
        Assert.AreEqual(0, dataLength % (channels * sizeof(float)));
        Assert.AreEqual(expectedFrameCount, dataLength / (channels * sizeof(float)));

        float peak = 0f;
        float leadingSilencePeak = 0f;
        float audioPeak = 0f;
        for (int offset = wave.DataOffset; offset < wave.DataOffset + dataLength; offset += sizeof(float))
        {
            float sample = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(offset, sizeof(float))));
            Assert.IsTrue(float.IsFinite(sample));
            peak = Math.Max(peak, Math.Abs(sample));
            int frame = (offset - wave.DataOffset) / (channels * sizeof(float));
            if (frame < 96000)
            {
                leadingSilencePeak = Math.Max(leadingSilencePeak, Math.Abs(sample));
            }
            else
            {
                audioPeak = Math.Max(audioPeak, Math.Abs(sample));
            }
        }
        Assert.AreEqual(0f, leadingSilencePeak, "初回発音前の96000frameを全channelで無音に保ちます。");
        Assert.IsTrue(audioPeak > 0f, "2秒以降に初回発音の非零PCMを残します。");
        Assert.IsTrue(peak > 0.98f, "The note at two seconds must be rendered and normalized.");
        Assert.IsTrue(peak <= 0.991f, "Peak normalization must use the rendered PCM without clipping.");
    }

    /// <summary>BGM・可視・LN開始の各音声groupを品質2～6で描画し、有限sourceの切上げ出力長と最終frameを残す。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow("01", 2, 4411)] // BGM。
    [DataRow("11", 3, 4411)] // 1P可視音符。
    [DataRow("21", 4, 4411)] // 2P可視音符。
    [DataRow("51", 5, 4411)] // 1P LN開始。
    [DataRow("61", 6, 4411)] // 2P LN開始。
    [DataRow("01", 2, 441)] // 50ms以下で直接合成の対象になる短い音源。
    [DataRow("01", 6, 441)]
    public void Write_UsesCeilingFiniteSourceFramesForEveryAudioEventGroup(string channel, int sampleRateConversionQuality, int sourceFrames)
    {
        const int sourceRate = 44100;
        const int outputRate = 48000;
        ReinitializeAudioRuntime(
            SampleFormat.SAMPLE_FLOAT_32BIT,
            SampleRate.SAMPLE_RATE_48000Hz,
            sampleRateConversionQuality);
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(sourceRate, sourceFrames, _ => 0.25f));
        string channelLine = BuildChannelLine(channel, 1, (0, "01"));
        AudioTestWaveFile wave = WriteOutputChart(
            directory,
            "finite-source-" + channel,
            "#WAV01 audio.wav\n" + channelLine + "\n");

        Assert.AreEqual((ushort)3, wave.Format);
        Assert.AreEqual(outputRate, wave.SampleRate);
        Assert.AreEqual((ushort)2, wave.Channels);
        int expectedFrames = CeilingFrameRatio(sourceFrames, outputRate, sourceRate);
        Assert.AreEqual(expectedFrames, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, expectedFrames - 1, 0));
    }

    /// <summary>同じindexの再発音で50ms以下に打ち切られた長い音源の出力の先頭Tフレームが、同じ音源を単独で鳴らした出力の先頭Tフレームと一致することを確認します。</summary>
    /// <remarks>打切り後の短い発音は直接合成の対象になるため、SRCが入る44.1kHzモノラルから48kHzへの変換でも、現行の経路と同じ波形になることを検出します。T以降の再発音は照合しません。</remarks>
    [TestMethod]
    public void Write_DirectlyMixesAShortCutVoiceWithTheSamePcmAsAFreshVoice()
    {
        const int sourceRate = 44100;
        const int sourceFrames = 44100;
        const int outputRate = 48000;
        const int cutFrames = 1920; // 48kHzで50ms(2400frame)以下。
        ReinitializeAudioRuntime(SampleFormat.SAMPLE_FLOAT_32BIT, SampleRate.SAMPLE_RATE_48000Hz);
        using var directory = new TemporaryDirectory();
        float Sample(int frame) => 0.25f * MathF.Sin(frame * 0.05f);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(sourceRate, sourceFrames, Sample));
        // 1小節を3840フレームに縮め、1 slotを1フレームにします。Dは1920 slot後に置きます。
        string line = "#00002:0.04\n#00001:" + "01" + new string('0', 2 * (cutFrames - 1)) + "01" + new string('0', 2 * (3840 - cutFrames - 1));
        string chartName = "cut-voice";
        File.WriteAllText(
            directory.File(chartName + ".bms"),
            "#PLAYER 1\n#TITLE cut\n#ARTIST test\n#BPM 120\n#WAV01 audio.wav\n" + line + "\n",
            Encoding.ASCII);
        AudioTestWaveFile cut = WriteOutputChart(directory, chartName, null);

        // 期待値: 同じ音源を一回だけ鳴らした出力の先頭Tフレーム。
        string singleName = "single-voice";
        File.WriteAllText(
            directory.File(singleName + ".bms"),
            "#PLAYER 1\n#TITLE single\n#ARTIST test\n#BPM 120\n#WAV01 audio.wav\n#00001:01\n",
            Encoding.ASCII);
        AudioTestWaveFile single = WriteOutputChart(directory, singleName, null);

        int singleFrames = single.DataLength / (single.Channels * sizeof(float));
        int cutTotalFrames = cut.DataLength / (cut.Channels * sizeof(float));
        Assert.AreEqual(cutFrames + singleFrames, cutTotalFrames);
        for (int frame = 0; frame < cutFrames; frame++)
        {
            Assert.AreEqual(ReadFloatSample(single, frame, 0), ReadFloatSample(cut, frame, 0), 1e-6f, $"frame {frame}");
        }
    }

    /// <summary>各発音の絶対時刻を独立丸めし、downsample後の先頭・再発音・最終frameを欠落させない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void Write_RoundsEachAbsoluteStartAndKeepsTheLastDownsampledFrame()
    {
        const int sourceRate = 48000;
        const int sourceFrames = 4801;
        const int outputRate = 44100;
        using var directory = new TemporaryDirectory();
        ReinitializeAudioRuntime(SampleFormat.SAMPLE_FLOAT_32BIT, SampleRate.SAMPLE_RATE_44100Hz);
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(sourceRate, sourceFrames, _ => 0.25f));
        string eventLine = BuildChannelLine("01", 4, (1, "01"), (3, "01"));
        const string chartName = "downsampled-endpoints";
        File.WriteAllText(
            directory.File(chartName + ".bms"),
            "#PLAYER 1\n#TITLE downsampled endpoints\n#BPM 120\n#00002:0.01\n#WAV01 audio.wav\n"
                + eventLine + "\n",
            Encoding.ASCII);

        AudioTestWaveFile wave = WriteOutputChart(directory, chartName, null);

        const int firstStartFrame = 220;
        const int secondStartFrame = 662;
        const int expectedEndFrame = 5073;
        Assert.AreEqual(outputRate, wave.SampleRate);
        Assert.AreEqual(expectedEndFrame, wave.DataLength / (wave.Channels * sizeof(float)));
        for (int frame = 0; frame < firstStartFrame; frame++)
        {
            Assert.AreEqual(0f, ReadFloatSample(wave, frame, 0), $"Unexpected audio before the first start at frame {frame}.");
        }
        Assert.AreNotEqual(0f, ReadFloatSample(wave, firstStartFrame, 0));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, secondStartFrame, 0));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, expectedEndFrame - 1, 0));
    }

    /// <summary>後から短いvoiceが鳴っても先行長voiceの切上げ終端を保存長へ残す。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void Write_KeepsTheLongerEarlierVoiceThroughItsCeilingEnd()
    {
        const int outputRate = 48000;
        const int longFrames = 4411;
        const int shortFrames = 441;
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("long.wav"), BuildFloatWave(44100, longFrames, _ => 0.25f));
        File.WriteAllBytes(directory.File("short.wav"), BuildFloatWave(44100, shortFrames, _ => 0.125f));
        string laterShortNote = BuildChannelLine("01", 2, (1, "02"));
        AudioTestWaveFile wave = WriteOutputChart(
            directory,
            "long-before-short",
            "#WAV01 long.wav\n#WAV02 short.wav\n#00002:0.01\n#00051:01\n" + laterShortNote + "\n");

        int expectedFrames = CeilingFrameRatio(longFrames, outputRate, 44100);
        Assert.AreEqual(expectedFrames, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, expectedFrames - 1, 0));
    }

    /// <summary>同じsourceの再発音では再開始位置から終端を延ばし、旧発音だけの長さで切らない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void Write_RetriggerExtendsEndFromTheRestartedSource()
    {
        const int sourceRate = 44100;
        const int sourceFrames = 4411;
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildFloatWave(sourceRate, sourceFrames, _ => 0.25f));
        string eventLine = BuildChannelLine("01", 2, (0, "01"), (1, "01"));
        AudioTestWaveFile wave = WriteOutputChart(
            directory,
            "retriggered-source",
            "#WAV01 audio.wav\n#00002:0.01\n" + eventLine + "\n");

        const int expectedEndFrame = 5282;
        Assert.AreEqual(expectedEndFrame, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, expectedEndFrame - 1, 0));
    }

    /// <summary>後続の欠落BGMやLN終端まで無音を保持し、正常初期PCMを残して保存長を早めない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow("missing-bgm")]
    [DataRow("long-end-1p")]
    [DataRow("long-end-2p")]
    public void Write_PreservesSilenceUntilLaterMissingOrLongEndEvent(string eventKind)
    {
        const int sourceRate = 44100;
        const int sourceFrames = 32;
        const int expectedFrames = 720;
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("short.wav"), BuildFloatWave(sourceRate, sourceFrames, _ => 0.25f));
        string longEndOrMissingEvent = eventKind switch
        {
            "missing-bgm" => BuildChannelLine("01", 2, (0, "01"), (1, "02")),
            "long-end-1p" => BuildChannelLine("51", 2, (0, "01"), (1, "02")),
            "long-end-2p" => BuildChannelLine("61", 2, (0, "01"), (1, "02")),
            _ => throw new ArgumentOutOfRangeException(nameof(eventKind))
        };
        string resourceLines = "#WAV01 short.wav\n#WAV02 missing.wav\n#00002:0.015\n";
        string chartName = "preserved-silence-" + eventKind;
        string chartPath = directory.File(chartName + ".bms");
        File.WriteAllText(
            chartPath,
            "#PLAYER 1\n#TITLE " + chartName + "\n#ARTIST test\n#BPM 120\n"
                + resourceLines + longEndOrMissingEvent + "\n",
            Encoding.ASCII);
        string outputPath = directory.File(chartName + "-output");
        using var writer = new BMSAutoPlayWriter(new BMSFile(chartPath));
        writer.LoadResources();
        Assert.AreEqual(eventKind == "missing-bgm" ? 1 : 0, writer.OmittedAudioSources.Count);
        writer.Write(EncoderType.WAVE, 0.4f, outputPath, BMSAutoPlayWriter.Normalization.NONE);
        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPath + ".wav"));

        Assert.AreEqual(expectedFrames, wave.DataLength / (wave.Channels * sizeof(float)));
        Assert.AreNotEqual(0f, ReadFloatSample(wave, 0, 0));
        Assert.AreEqual(0f, ReadFloatSample(wave, expectedFrames - 1, 0));
    }

    /// <summary>実描画全体からpeak／RMS gainを求め、Noneの固定gainと利用者のamplifierを指定どおり保存PCMへ適用する。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void OfflineNormalizationUsesWholeRenderRmsAndFixedNoneGain()
    {
        using var directory = new TemporaryDirectory();

        AudioTestWaveFile peakOutput = RenderChart(
            directory,
            "peak",
            BMSAutoPlayWriter.Normalization.PEAK_LEVEL,
            silentInput: false);
        AudioTestWaveFile rmsOutput = RenderChart(
            directory,
            "rms",
            BMSAutoPlayWriter.Normalization.RMS_VALUE,
            silentInput: false);
        AudioTestWaveFile noneOutput = RenderChart(
            directory,
            "none",
            BMSAutoPlayWriter.Normalization.NONE,
            silentInput: false);
        AudioTestWaveFile amplifiedNoneOutput = RenderChart(
            directory,
            "amplified-none",
            BMSAutoPlayWriter.Normalization.NONE,
            silentInput: false,
            normalizationAmplifier: 0.5f);

        Assert.AreEqual(0.99d, MeasureWave(peakOutput).Peak, 0.002d);
        Assert.AreEqual(0.4d, MeasureWave(rmsOutput).Rms, 0.002d);
        Assert.AreEqual(0.08d, MeasureWave(noneOutput).Peak, 0.002d);
        Assert.AreEqual(0.04d, MeasureWave(amplifiedNoneOutput).Peak, 0.002d);
    }

    /// <summary>
    /// KEYとBGMの再生設定が非対称でも、Writerは混在する継続音と重なった短音の両方を元のゲインで合成します。
    /// NONEとPEAKの出力WAVを、等倍の全曲PCMから求めた各フレームと比較します。
    /// </summary>
    [TestMethod]
    [DataRow(BMSAutoPlayWriter.Normalization.NONE, 0.16d)]
    [DataRow(BMSAutoPlayWriter.Normalization.PEAK_LEVEL, 0.99d / 0.375d)]
    public void WriterKeepsUnchangedPcmAndNormalizationWithDifferentBusVolumes(
        BMSAutoPlayWriter.Normalization normalization, double gain)
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("long.wav"), BuildFloatWave(48000, 4800, _ => 0.125f));
        File.WriteAllBytes(directory.File("short.wav"), BuildFloatWave(48000, 960, _ => 0.25f));
        string path = directory.File("buses.bmson");
        File.WriteAllText(path,
            """
            {"info":{"init_bpm":120},"sound_channels":[
              {"name":"long.wav","notes":[{"y":0},{"y":12,"x":1,"c":true}]},
              {"name":"short.wav","notes":[{"y":36,"x":2}]}
            ]}
            """);
        BassAudioPlayer.DefaultVolume = 0.5f;
        using var writer = new BMSAutoPlayWriter(PlaybackChart.Load(path));
        writer.SetBusVolumes(0, 25);
        writer.LoadResources();
        string outputPath = directory.File("converted");
        writer.Write(EncoderType.WAVE, 0.4f, outputPath, normalization);

        AudioTestWaveFile wave = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPath + ".wav"));
        Assert.AreEqual((ushort)3, wave.Format);
        Assert.AreEqual((ushort)2, wave.Channels);
        Assert.AreEqual(48000, wave.SampleRate);
        Assert.AreEqual(4800, wave.DataLength / (wave.Channels * sizeof(float)));
        for (int frame = 0; frame < 4800; frame++)
        {
            float dry = frame is >= 3600 and < 4560 ? 0.375f : 0.125f;
            for (int channel = 0; channel < wave.Channels; channel++)
            {
                Assert.AreEqual((float)(dry * gain), ReadFloatSample(wave, frame, channel), 1e-6f,
                    $"frame {frame}, channel {channel}");
            }
        }
    }

    /// <summary>無音入力のpeak／RMS正規化をゼロのまま保存し、ゼロ除算による非有限PCMを作らない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    [DataRow(BMSAutoPlayWriter.Normalization.PEAK_LEVEL)]
    [DataRow(BMSAutoPlayWriter.Normalization.RMS_VALUE)]
    public void SilentInputRemainsSilentForPeakAndRmsNormalization(
        BMSAutoPlayWriter.Normalization normalization)
    {
        using var directory = new TemporaryDirectory();
        AudioTestWaveFile output = RenderChart(directory, "silent", normalization, silentInput: true);
        (double peak, double rms) = MeasureWave(output);

        Assert.AreEqual(0d, peak);
        Assert.AreEqual(0d, rms);
    }

    /// <summary>空描画はencoder作成前に失敗し、既存出力・encoder command・状態を変更せず衝突先も作らない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void EmptyRenderFailsBeforeEncoderCreationWithoutChangingExistingOutput()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllText(
            directory.File("empty.bms"),
            "#PLAYER 1\n#TITLE empty\n#ARTIST test\n#BPM 120\n#00011:00\n",
            Encoding.ASCII);
        byte[] existingOutput = [1, 2, 3];
        File.WriteAllBytes(directory.File("empty-output.wav"), existingOutput);
        string? existingCommand = BassAudioWriter.EncoderCommandLine;
        PlayState existingState = BassAudioWriter.RecordState;
        using (var writer = new BMSAutoPlayWriter(new BMSFile(directory.File("empty.bms"))))
        {
            writer.LoadResources();
            Assert.AreEqual(TimeSpan.Zero, writer.Duration);
            Assert.ThrowsExactly<InvalidOperationException>(() => writer.Write(
                EncoderType.WAVE,
                quality: 0.4f,
                directory.File("empty-output"),
                BMSAutoPlayWriter.Normalization.PEAK_LEVEL));
        }
        CollectionAssert.AreEqual(existingOutput, File.ReadAllBytes(directory.File("empty-output.wav")));
        Assert.IsFalse(File.Exists(directory.File("empty-output (2).wav")));
        Assert.AreEqual(existingCommand, BassAudioWriter.EncoderCommandLine);
        Assert.AreEqual(existingState, BassAudioWriter.RecordState);
    }

    /// <summary>負値・非有限amplifierをencoder作成前に拒否し、既存commandと保存先を変更しない。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void InvalidAmplifiersFailBeforeEncoderCreation()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildPcmWave(false));
        File.WriteAllText(directory.File("chart.bms"),
            "#PLAYER 1\n#TITLE valid\n#ARTIST test\n#BPM 120\n#WAV01 audio.wav\n#00001:01\n", Encoding.ASCII);
        using var invalidWriter = new BMSAutoPlayWriter(new BMSFile(directory.File("chart.bms")));
        invalidWriter.LoadResources();
        Assert.IsTrue(invalidWriter.Duration > TimeSpan.Zero);
        string? existingEncoderCommand = BassAudioWriter.EncoderCommandLine;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => invalidWriter.Write(
            EncoderType.WAVE,
            0.4f,
            directory.File("negative-amplifier"),
            BMSAutoPlayWriter.Normalization.NONE,
            normalizationAmplifier: -0.1f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => invalidWriter.Write(
            EncoderType.WAVE,
            0.4f,
            directory.File("non-finite-amplifier"),
            BMSAutoPlayWriter.Normalization.NONE,
            normalizationAmplifier: float.NaN));
        Assert.AreEqual(existingEncoderCommand, BassAudioWriter.EncoderCommandLine);
        Assert.IsFalse(File.Exists(directory.File("negative-amplifier.wav")));
        Assert.IsFalse(File.Exists(directory.File("non-finite-amplifier.wav")));
    }

    /// <summary>整数出力で過大peakの描画を開始前に拒否し、修正に必要な減衰量と整数化／ditherの条件を保持する。</summary>
    /// <remarks>実NULL_DEVICEの共通譜面読込み・描画・encoder保存を接続し、native PCMと出力副作用を検査するため共有native状態を直列所有する。</remarks>
    [TestMethod]
    public void IntegerOutputRejectsAnOverRangeNormalizedRenderBeforeEncoderStart()
    {
        ReinitializeAudioRuntime(SampleFormat.SAMPLE_INT_16BIT);
        using var directory = new TemporaryDirectory();
        File.WriteAllBytes(directory.File("audio.wav"), BuildPcmWave());
        File.WriteAllText(
            directory.File("chart.bms"),
            "#PLAYER 1\n#TITLE integer range\n#ARTIST test\n#BPM 120\n"
                + "#WAV01 audio.wav\n#00101:01\n",
            Encoding.ASCII);
        using var writer = new BMSAutoPlayWriter(new BMSFile(directory.File("chart.bms")));
        writer.LoadResources();

        AudioOutputRangeException exception = Assert.ThrowsExactly<AudioOutputRangeException>(() => writer.Write(
            EncoderType.WAVE,
            0.4f,
            directory.File("over-range"),
            BMSAutoPlayWriter.Normalization.NONE,
            normalizationAmplifier: 16f));

        Assert.IsTrue(exception.Peak > 1d);
        Assert.AreEqual(20d * Math.Log10(exception.Peak), exception.RequiredAttenuationDb, 1e-12d);
        Assert.AreEqual(PlayState.Stopped, BassAudioWriter.RecordState);
        Assert.IsTrue(BassAudioWriter.EncoderFlags.HasFlag(EncodeFlags.ConvertFloatTo16BitInt));
        Assert.IsTrue(BassAudioWriter.EncoderFlags.HasFlag(EncodeFlags.Dither));
    }

    private static AudioTestWaveFile RenderChart(
        TemporaryDirectory directory,
        string name,
        BMSAutoPlayWriter.Normalization normalization,
        bool silentInput,
        float normalizationAmplifier = 1f)
    {
        File.WriteAllBytes(directory.File(name + ".wav"), BuildPcmWave(silentInput));
        File.WriteAllText(
            directory.File(name + ".bms"),
            "#PLAYER 1\n#TITLE " + name + "\n#ARTIST test\n#BPM 120\n"
                + "#WAV01 " + name + ".wav\n#00101:01\n",
            Encoding.ASCII);
        string outputWithoutExtension = directory.File(name + "-output");
        using (var writer = new BMSAutoPlayWriter(new BMSFile(directory.File(name + ".bms"))))
        {
            writer.LoadResources();
            // #001は120 BPMの2秒地点で、0.1秒の音源を含むチャート長は2.1秒です。
            const long expectedFrames = 2L * 48000 + 4800;
            writer.Write(
                EncoderType.WAVE,
                0.4f,
                outputWithoutExtension,
                normalization,
                normalizationAmplifier);
            AudioTestWaveFile output = AudioTestWaveFileReader.Read(File.ReadAllBytes(outputWithoutExtension + ".wav"));
            int sampleCount = output.DataLength / sizeof(float);
            Assert.AreEqual(expectedFrames, sampleCount / output.Channels);
            return output;
        }
    }

    private void ReinitializeAudioRuntime(
        SampleFormat outputFormat,
        SampleRate outputRate = SampleRate.SAMPLE_RATE_48000Hz,
        int sampleRateConversionQuality = AudioResamplingQuality.Default)
    {
        if (!BassAudioWriter.TryReleaseEncoder())
        {
            throw new InvalidOperationException("The prior encoder did not release before output-format setup.");
        }
        if (ownedSession != null && !BassAudioPlayer.Free(ownedSession))
        {
            throw new InvalidOperationException("The prior audio session did not release before output-format setup.");
        }

        ownedSession = null;
        BassAudioRuntime.Shutdown();
        BassAudioPlayer.Frequency = outputRate;
        BassAudioPlayer.Format = outputFormat;
        BassAudioWriter.InitializeOwnedSession(out ownedSession, sampleRateConversionQuality);
    }

    private static AudioTestWaveFile WriteOutputChart(
        TemporaryDirectory directory,
        string name,
        string? chartBody)
    {
        string chartPath = directory.File(name + ".bms");
        if (chartBody != null)
        {
            File.WriteAllText(
                chartPath,
                "#PLAYER 1\n#TITLE " + name + "\n#ARTIST test\n#BPM 120\n" + chartBody,
                Encoding.ASCII);
        }

        string outputPathWithoutExtension = directory.File(name + "-output");
        using var writer = new BMSAutoPlayWriter(new BMSFile(chartPath));
        writer.LoadResources();
        writer.Write(
            EncoderType.WAVE,
            0.4f,
            outputPathWithoutExtension,
            BMSAutoPlayWriter.Normalization.NONE);
        return AudioTestWaveFileReader.Read(File.ReadAllBytes(outputPathWithoutExtension + ".wav"));
    }

    private static string BuildChannelLine(string channel, int slotCount, params (int Slot, string Index)[] notes)
    {
        string[] slots = new string[slotCount];
        Array.Fill(slots, "00");
        foreach ((int slot, string index) in notes)
        {
            if (slot < 0 || slot >= slots.Length || index.Length != 2)
            {
                throw new ArgumentOutOfRangeException(nameof(notes));
            }
            slots[slot] = index;
        }

        return "#000" + channel + ":" + string.Concat(slots);
    }

    private static byte[] BuildFloatWave(int sampleRate, int frameCount, Func<int, float> sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        int dataLength = checked(frameCount * sizeof(float));
        byte[] wave = new byte[checked(44 + dataLength)];
        using var stream = new MemoryStream(wave);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(checked(36 + dataLength));
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((ushort)3);
        writer.Write((ushort)1);
        writer.Write(sampleRate);
        writer.Write(checked(sampleRate * sizeof(float)));
        writer.Write((ushort)sizeof(float));
        writer.Write((ushort)(sizeof(float) * 8));
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataLength);
        for (int frame = 0; frame < frameCount; frame++)
        {
            float value = sample(frame);
            if (!float.IsFinite(value))
            {
                throw new ArgumentException("The generated float WAVE must contain only finite samples.", nameof(sample));
            }
            writer.Write(value);
        }

        return wave;
    }

    private static int CeilingFrameRatio(long sourceFrames, int outputRate, int sourceRate)
    {
        long numerator = checked(sourceFrames * outputRate);
        long quotient = numerator / sourceRate;
        return checked((int)(quotient + (numerator % sourceRate == 0 ? 0 : 1)));
    }

    private static float ReadFloatSample(AudioTestWaveFile wave, int frame, int channel)
    {
        if (frame < 0 || frame >= wave.DataLength / (wave.Channels * sizeof(float))
            || channel < 0 || channel >= wave.Channels)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        int sampleIndex = checked(frame * wave.Channels + channel);
        int offset = checked(wave.DataOffset + sampleIndex * sizeof(float));
        int sampleBits = BinaryPrimitives.ReadInt32LittleEndian(wave.Bytes.AsSpan(offset, sizeof(float)));
        return BitConverter.Int32BitsToSingle(sampleBits);
    }

    private static (double Peak, double Rms) MeasureWave(AudioTestWaveFile wave)
    {
        Assert.AreEqual((ushort)3, wave.Format);
        Assert.AreEqual((ushort)32, wave.BitsPerSample);
        double peak = 0d;
        double squareSum = 0d;
        int sampleCount = wave.DataLength / sizeof(float);
        for (int offset = wave.DataOffset; offset < wave.DataOffset + wave.DataLength; offset += sizeof(float))
        {
            float sample = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(
                wave.Bytes.AsSpan(offset, sizeof(float))));
            Assert.IsTrue(float.IsFinite(sample));
            peak = Math.Max(peak, Math.Abs((double)sample));
            squareSum += (double)sample * sample;
        }

        return (peak, sampleCount == 0 ? 0d : Math.Sqrt(squareSum / sampleCount));
    }

    private static byte[] BuildPcmWave(bool silence = false)
    {
        const int sampleRate = 44100;
        const int sampleCount = sampleRate / 10;
        int dataLength = sampleCount * sizeof(short);
        byte[] wave = new byte[44 + dataLength];
        using var stream = new MemoryStream(wave);
        using var output = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        output.Write(Encoding.ASCII.GetBytes("RIFF"));
        output.Write(36 + dataLength);
        output.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        output.Write(16);
        output.Write((short)1);
        output.Write((short)1);
        output.Write(sampleRate);
        output.Write(sampleRate * sizeof(short));
        output.Write((short)sizeof(short));
        output.Write((short)16);
        output.Write(Encoding.ASCII.GetBytes("data"));
        output.Write(dataLength);
        for (int index = 0; index < sampleCount; index++)
        {
            double phase = 2d * Math.PI * 440d * index / sampleRate;
            output.Write(silence
                ? (short)0
                : (short)Math.Round(Math.Sin(phase) * short.MaxValue * 0.5d));
        }

        return wave;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly TestWorkspace workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        private string path => workspace.RootDirectory;


        internal string File(string name) => Path.Combine(path, name);

        public void Dispose() => workspace.Dispose();
    }

    private static void CaptureCleanup(ref ExceptionDispatchInfo? primaryFailure, Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            primaryFailure ??= ExceptionDispatchInfo.Capture(exception);
        }
    }
}
