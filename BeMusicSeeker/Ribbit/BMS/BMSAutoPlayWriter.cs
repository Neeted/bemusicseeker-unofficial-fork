using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Ribbit.Logging;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace Ribbit.BMS;

public class BMSAutoPlayWriter : BMSAutoPlayer
{
    public BMSAutoPlayWriter(BMSFile bms) : base(bms) { }

    /// <summary>形式共通の譜面を同じPCM render・正規化・encoder経路へ接続します。</summary>
    public BMSAutoPlayWriter(PlaybackChart chart) : base(chart) { }
    private const int PullBlockFrames = 4096;
    public enum Normalization
    {
        NONE,
        PEAK_LEVEL,
        RMS_VALUE
    }

    /// <inheritdoc />
    protected override float ResourceSourceGain => 1f;

    public override void Pause()
    {
        throw new NotImplementedException();
    }

    public override Task Start()
    {
        throw new NotImplementedException();
    }

    public override void Stop()
    {
        throw new NotImplementedException();
    }

    /// <summary>曲を一度だけfloat PCMへrenderし、同じPCMを測定・正規化してencoderへ供給します。</summary>
    /// <param name="encodetype">使用するencoder形式です。</param>
    /// <param name="quality">encoder固有の品質値です。</param>
    /// <param name="filePathWithoutExtension">非空の、拡張子を除いた出力ファイルpathです。同名directoryが存在してもファイル名として扱います。</param>
    /// <param name="normalize">PCM全体へ適用する正規化方式です。</param>
    /// <param name="normalizationAmplifier">正規化後に適用する追加amplifierです。</param>
    /// <param name="cancellationToken">合成の各ブロックと書出しの供給ごとに確認する取消トークンです。取消時は <see cref="OperationCanceledException"/> を返し、書出しを始めていた場合は未完成の出力ファイルを削除します。</param>
    /// <param name="reportSynthesisProgress">合成済みフレームの割合(0以上1以下)の通知先です。合成の開始時に0、各ブロックの後に通知し、合成の完了時に1を通知します。音声処理の呼出し側から呼ぶため、軽い処理だけを渡します。</param>
    /// <param name="reportWriting">合成の完了後、出力ファイルを作る前に一度だけ呼ぶ通知先です。</param>
    public void Write(
        EncoderType encodetype,
        float quality,
        string filePathWithoutExtension,
        Normalization normalize = Normalization.NONE,
        float normalizationAmplifier = 1f,
        CancellationToken cancellationToken = default,
        Action<double> reportSynthesisProgress = null,
        Action reportWriting = null)
    {
        if (normalize is not Normalization.NONE
            and not Normalization.PEAK_LEVEL
            and not Normalization.RMS_VALUE)
        {
            throw new ArgumentOutOfRangeException(nameof(normalize));
        }
        if (!float.IsFinite(normalizationAmplifier) || normalizationAmplifier < 0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(normalizationAmplifier),
                "Normalization amplifier must be finite and non-negative.");
        }

        (AudioPcmFormat format, float[] renderedPcm) = RenderRawPcm(cancellationToken, reportSynthesisProgress);
        int channels = format.ChannelCount;
        string artist = ((base.Chart.Artist.Trim() ?? string.Empty) + " " + (base.Chart.Subartist?.Trim() ?? string.Empty)).Trim();
        string title = ((base.Chart.Title.Trim() ?? string.Empty) + " " + (base.Chart.Subtitle?.Trim() ?? string.Empty)).Trim();
        AudioTagInfo tagInfo = new(
            artist,
            title,
            genre: base.Chart.Genre.Trim() ?? string.Empty,
            durationSeconds: (double)format.FrameCount / format.SampleRate,
            bpm: (base.Bms?.Bpm?.ToDouble() ?? base.Chart.Bpm.ToDouble()).ToString(CultureInfo.InvariantCulture),
            fileName: base.Chart.Path,
            comment: base.Chart.Hash + ((base.Bms?.RandomPattern.Count > 0)
                ? (" \n" + string.Join(", ", [.. base.Bms.RandomPattern.Select(i => i.ToString())]))
                : string.Empty));

        reportWriting?.Invoke();
        AudioPcmLevels levels = AudioPcmRenderer.Measure(renderedPcm, channels);
        double gain = GetNormalizationGain(normalize, levels, normalizationAmplifier);
        double finalPeak = AudioOutputProcessor.ApplyConstantGain(renderedPcm, gain);

        switch (encodetype)
        {
            case EncoderType.WAVE:
                BassAudioWriter.CreateEncoderWAV(filePathWithoutExtension);
                break;
            case EncoderType.MP3_LAME:
                BassAudioWriter.CreateEncoderLAME(filePathWithoutExtension, quality);
                break;
            case EncoderType.AAC_NERO:
                BassAudioWriter.CreateEncoderNeroAAC(filePathWithoutExtension, quality);
                break;
            case EncoderType.OPUS:
                BassAudioWriter.CreateEncoderOPUS(filePathWithoutExtension, quality);
                break;
            case EncoderType.FLAC:
                BassAudioWriter.CreateEncoderFLAC(filePathWithoutExtension, quality);
                break;
            case EncoderType.OGG_VORBIS:
                BassAudioWriter.CreateEncoderOGG(filePathWithoutExtension, quality);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(encodetype), encodetype, "Unknown encoder type.");
        }

        try
        {
            BassAudioWriter.ValidateOutputPeakForEncoder(finalPeak);
            BassAudioWriter.SetTagInfo(tagInfo);
            NLogWrapper.DebuggerLogger?.Trace(BassAudioWriter.EncoderCommandLine);
            cancellationToken.ThrowIfCancellationRequested();
            BassAudioWriter.StartRecording();
            BassAudioWriter.WritePcm(renderedPcm, cancellationToken);
            BassAudioWriter.StopRecording();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 完全に書き出せなかった出力を残さず、取消を呼出元へ返します。
            BassAudioWriter.TryDiscardIncompleteOutput();
            throw;
        }
        ResetPlaybackState();
    }

    /// <summary>正規化・エンコード前のfloat PCMを、同じスケジューラ・余韻でメモリか一時出力へ合成します。</summary>
    /// <param name="cancellationToken">処理中に確認する取消。</param>
    /// <param name="reportSynthesisProgress">合成済みの割合。</param>
    /// <param name="openTemporaryOutput">確保前の出力選択。nullを返せばRAM、ストリームを返せば完了まで所有してfloat32を順に書きます。</param>
    internal (AudioPcmFormat Format, float[] Samples) RenderRawPcm(CancellationToken cancellationToken,
        Action<double> reportSynthesisProgress = null, Func<AudioPcmFormat, Stream> openTemporaryOutput = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ResetPlaybackState();
        if (base.Duration < TimeSpan.Zero)
        {
            throw new InvalidOperationException("The BMS render duration must not be negative.");
        }

        AudioPcmRenderer renderer = BassAudioWriter.CreatePcmRenderer();
        long totalFrames = GetRenderFrameCount(renderer.SampleRate);
        if (totalFrames <= 0)
        {
            // BASSencはPCMを供給しないとWAVヘッダーも出力しません。
            throw new InvalidOperationException("The chart contains no audio frames to encode.");
        }
        var format = new AudioPcmFormat(renderer.SampleRate, AudioChannelLayout.CreateBassOutput(renderer.ChannelCount), totalFrames);
        using Stream temporary = openTemporaryOutput?.Invoke(format);
        int capacity = checked((int)(temporary == null ? totalFrames : System.Math.Min(totalFrames, PullBlockFrames)) * renderer.ChannelCount);
        float[] buffer = new float[capacity];
        using (var scheduledMixer = new BmsScheduledAudioMixer(
                   base.AudioSchedule,
                   base.AudioResourcesByIndex,
                   base.ResourceSession,
                   new BassMixerSourceNativeBoundary(),
                   directVoices: base.DirectVoices))
        {
            long renderedFrames = 0;
            reportSynthesisProgress?.Invoke(0d);
            while (renderedFrames < totalFrames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int intervalFrames = checked((int)System.Math.Min(
                    PullBlockFrames,
                    totalFrames - renderedFrames));
                long nextRenderFrame = checked(renderedFrames + intervalFrames);
                scheduledMixer.ReserveBeforeFrame(
                    nextRenderFrame,
                    renderedFrames,
                    audioEvent => audioEvent.AbsoluteTime <= base.Duration);
                renderer.ReadFramesExactly(buffer, temporary == null ? checked((int)renderedFrames) : 0, intervalFrames);
                temporary?.Write(MemoryMarshal.AsBytes(buffer.AsSpan(0, intervalFrames * renderer.ChannelCount)));
                renderedFrames = nextRenderFrame;
                scheduledMixer.AdvanceAndRetire();
                reportSynthesisProgress?.Invoke((double)renderedFrames / totalFrames);
            }

            scheduledMixer.AdvanceAndRetire();
        }
        cancellationToken.ThrowIfCancellationRequested();
        return (format, temporary == null ? buffer : null);
    }

    private long GetRenderFrameCount(int outputSampleRate)
    {
        if (base.Chart.Bms == null)
        {
            return base.AudioSchedule.Events.Select(item => item.EndFrame ?? item.StartFrame).DefaultIfEmpty(0).Max();
        }

        long totalFrames = AudioFrameMath.TimeToFrame(base.Duration, outputSampleRate);
        foreach (BmsAudioFrameEvent audioEvent in base.AudioSchedule.Events)
        {
            if (audioEvent.AbsoluteTime > base.Duration)
            {
                continue;
            }

            BmsAudioResource source = base.AudioResourcesByIndex[audioEvent.WavIndex];
            if (source == null)
            {
                continue;
            }

            long eventEndFrame = checked(
                audioEvent.StartFrame + source.GetOutputFrameCount(outputSampleRate));
            totalFrames = System.Math.Max(totalFrames, eventEndFrame);
        }

        return totalFrames;
    }

    private static double GetNormalizationGain(
        Normalization normalization,
        AudioPcmLevels levels,
        double amplifier)
    {
        double gain = normalization switch
        {
            Normalization.NONE => 0.16d * amplifier,
            Normalization.PEAK_LEVEL => levels.Peak == 0d
                ? amplifier
                : (0.99d / levels.Peak) * amplifier,
            Normalization.RMS_VALUE => levels.Rms == 0d
                ? amplifier
                : (0.4d / levels.Rms) * amplifier,
            _ => throw new ArgumentOutOfRangeException(nameof(normalization))
        };
        if (!double.IsFinite(gain))
        {
            throw new InvalidOperationException("The normalization gain is not finite.");
        }

        return gain;
    }
}
