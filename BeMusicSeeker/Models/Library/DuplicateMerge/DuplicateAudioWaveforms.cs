#nullable enable
using System;
using System.Threading;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Models;

/// <summary>共通の秒軸に並べた一音源（または差分）の各チャンネルの最小・最大値です。</summary>
internal sealed class DuplicateAudioEnvelope
{
    /// <summary>同じ秒軸の区画数。長さに比例する描画資源を保持しません。</summary>
    internal const int BucketCount = 2048;

    internal DuplicateAudioEnvelope(AudioChannelLayout layout, double fraction)
    {
        Layout = layout;
        DurationFraction = fraction;
        Buckets = new (double Low, double High)[layout.ChannelCount, BucketCount];
        for (int channel = 0; channel < layout.ChannelCount; channel++)
        {
            for (int bucket = 0; bucket < BucketCount; bucket++)
            {
                Buckets[channel, bucket] = (double.PositiveInfinity, double.NegativeInfinity);
            }
        }
    }

    /// <summary>スピーカーの順。左右を平均しません。</summary>
    internal AudioChannelLayout Layout { get; }

    /// <summary>長い方を1としたときに、この包絡線に値がある最後の位置です。</summary>
    internal double DurationFraction { get; }

    /// <summary>同じ秒軸の区画ごとの包絡線です。</summary>
    internal (double Low, double High)[,] Buckets { get; }

    internal void Add(int channel, int bucket, double value)
    {
        ref (double Low, double High) bounds = ref Buckets[channel, bucket];
        bounds.Low = Math.Min(bounds.Low, value);
        bounds.High = Math.Max(bounds.High, value);
    }
}

/// <summary>比較できたPCMの共通区間の測定結果。長い側だけの範囲は別測定です。</summary>
/// <param name="Rms">共通区間の残差RMS。</param>
/// <param name="TailPeak">片側だけにある末尾区間の最大絶対振幅。末尾がなければ0。</param>
/// <param name="TailAtSeconds">片側だけの末尾でのピークの時刻。ピークが0のときは用いません。</param>
/// <param name="SameLength">同一の秒数だけ比較したか。曲では同一のレート上でのフレーム数です。</param>
/// <param name="Resampled">差分のためにOGGを48 kHzへ変換したか。</param>
internal readonly record struct DuplicateAudioResidual(
    double Rms, double TailPeak, double TailAtSeconds, bool SameLength, bool Resampled);

/// <summary>同じ時刻・縦倍率で描く波形、曲の相違、および試聴だけに適用する減衰量です。</summary>
internal sealed record DuplicateAudioWaveforms(
    DuplicateAudioEnvelope? A, DuplicateAudioEnvelope? B, DuplicateAudioEnvelope? Difference,
    DuplicateAudioResidual? Residual, double Duration, double Scale, float OutputGain, (float A, float B)? ListeningLevelMatch)
{
    /// <summary>準備したPCMを変更せず、チャンネル別の生波形とB−Aを区画ごとに縮約します。</summary>
    internal static DuplicateAudioWaveforms CreatePcm(DuplicateAudioPreviewPcm? a, DuplicateAudioPreviewPcm? b, CancellationToken token,
        bool allowVorbisRateConversion = false)
    {
        double sa = Seconds(a), sb = Seconds(b);
        double duration = Math.Max(sa, sb);
        double common = Math.Min(sa, sb);
        double peak = 1;
        DuplicateAudioEnvelope? envA = MeasureSide(a, b, duration, token, ref peak, out double rmsA, out (double Peak, double Seconds) tailA);
        DuplicateAudioEnvelope? envB = MeasureSide(b, a, duration, token, ref peak, out double rmsB, out (double Peak, double Seconds) tailB);
        float outputGain = peak > 1 ? (float)(0.98 / peak) : 1;
        (float A, float B)? levelMatch = rmsA > 0 && rmsB > 0
            ? ((float)Math.Min(1, rmsB / rmsA), (float)Math.Min(1, rmsA / rmsB)) : null;
        if (a == null || b == null || !SameLayout(a.ChannelLayout, b.ChannelLayout))
        {
            return new(envA, envB, null, null, duration, peak, outputGain, levelMatch);
        }
        bool resampled = a.SampleRate != b.SampleRate;
        if (resampled && (!allowVorbisRateConversion || a.SampleRate != 48000 || b.SampleRate != 44100 || b.Memory == null))
        {
            return new(envA, envB, null, null, duration, peak, outputGain, levelMatch);
        }

        int channels = a.ChannelCount;
        // 短い側が終わった後は共通区間に含めず、末尾として別に扱います。
        long count = CommonFrames(a, b);
        var residualEnvelope = new DuplicateAudioEnvelope(a.ChannelLayout, duration == 0 ? 0 : common / duration);
        double sum = 0;
        double scale = peak;
        Span<double> converted = stackalloc double[channels];
        ReadOnlySpan<float> originalOgg = resampled ? b.Memory!.Samples : default;
        double framesPerBucket = duration * a.SampleRate / DuplicateAudioEnvelope.BucketCount;
        using var readerA = new DuplicateAudioPreviewPcm.Reader(a);
        using DuplicateAudioPreviewPcm.Reader? readerB = resampled ? null : new DuplicateAudioPreviewPcm.Reader(b);
        for (long start = 0; start < count; start += DuplicateAudioPreviewPcm.Reader.BlockFrames)
        {
            token.ThrowIfCancellationRequested();
            int length = (int)Math.Min(count - start, DuplicateAudioPreviewPcm.Reader.BlockFrames);
            ReadOnlySpan<float> blockA = readerA.Read(start, length);
            ReadOnlySpan<float> blockB = readerB == null ? default : readerB.Read(start, length);
            for (int frame = 0; frame < length; frame++)
            {
                long absoluteFrame = start + frame;
                if (resampled) { DuplicateMergeAudioResampler.InterpolateFrame(originalOgg, channels, checked((int)absoluteFrame), converted); }
                int bucket = Bucket(absoluteFrame, framesPerBucket);
                int index = frame * channels;
                for (int channel = 0; channel < channels; channel++)
                {
                    double left = blockA[index + channel];
                    double right = resampled ? converted[channel] : blockB[index + channel];
                    double delta = right - left;
                    residualEnvelope.Add(channel, bucket, delta);
                    double absolute = Math.Abs(delta);
                    sum += delta * delta;
                    if (absolute > scale) { scale = absolute; }
                }
            }
        }
        (double Peak, double Seconds) tail = sa > sb ? tailA : tailB;
        var residual = new DuplicateAudioResidual(count == 0 ? 0 : Math.Sqrt(sum / ((double)count * channels)),
            tail.Peak, tail.Seconds, sa == sb, resampled);
        return new(envA, envB, residualEnvelope, residual, duration, scale, outputGain, levelMatch);
    }

    private static DuplicateAudioEnvelope? MeasureSide(DuplicateAudioPreviewPcm? audio, DuplicateAudioPreviewPcm? other, double duration, CancellationToken token,
        ref double peak, out double rms, out (double Peak, double Seconds) tail)
    {
        rms = 0;
        tail = default;
        if (audio == null) { return null; }
        var envelope = new DuplicateAudioEnvelope(audio.ChannelLayout, duration == 0 ? 0 : Seconds(audio) / duration);
        double framesPerBucket = duration * audio.SampleRate / DuplicateAudioEnvelope.BucketCount;
        long commonFrames = CommonFrames(audio, other);
        int channels = audio.ChannelCount;
        double squares = 0;
        using var reader = new DuplicateAudioPreviewPcm.Reader(audio);
        for (long start = 0; start < audio.FrameCount; start += DuplicateAudioPreviewPcm.Reader.BlockFrames)
        {
            token.ThrowIfCancellationRequested();
            int length = (int)Math.Min(audio.FrameCount - start, DuplicateAudioPreviewPcm.Reader.BlockFrames);
            ReadOnlySpan<float> samples = reader.Read(start, length);
            for (int frame = 0; frame < length; frame++)
            {
                long absoluteFrame = start + frame;
                int index = frame * channels, bucket = Bucket(absoluteFrame, framesPerBucket);
                for (int ch = 0; ch < channels; ch++)
                {
                    double sample = samples[index + ch], absolute = Math.Abs(sample);
                    envelope.Add(ch, bucket, sample);
                    peak = Math.Max(peak, absolute);
                    if (absoluteFrame < commonFrames) { squares += sample * sample; }
                    else if (absolute > tail.Peak) { tail = (absolute, (double)absoluteFrame / audio.SampleRate); }
                }
            }
        }
        if (commonFrames > 0) { rms = Math.Sqrt(squares / ((double)commonFrames * channels)); }
        return envelope;
    }

    // 始点が共通区間の終わりより前にあるフレームを含めるため、レート換算は整数で切り上げます。
    private static long CommonFrames(DuplicateAudioPreviewPcm audio, DuplicateAudioPreviewPcm? other)
        => other == null ? 0 : Math.Min(audio.FrameCount,
            checked(other.FrameCount * audio.SampleRate + other.SampleRate - 1L) / other.SampleRate);

    private static int Bucket(long frame, double framesPerBucket)
        => Math.Min(DuplicateAudioEnvelope.BucketCount - 1, (int)(frame / framesPerBucket));

    private static bool SameLayout(AudioChannelLayout a, AudioChannelLayout b)
    {
        if (a.SpeakerMask != b.SpeakerMask) { return false; }
        for (int channel = 0; channel < a.ChannelCount; channel++)
        {
            if (a[channel] != b[channel]) { return false; }
        }
        return true;
    }

    internal static double Seconds(DuplicateAudioPreviewPcm? audio) => audio == null ? 0 : (double)audio.FrameCount / audio.SampleRate;
}
