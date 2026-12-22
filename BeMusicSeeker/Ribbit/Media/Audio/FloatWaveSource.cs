#nullable enable
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Ribbit.Media.Audio;

/// <summary>変更不能な復号音源をシーク可能なIEEE float32 WAVEとして公開します。</summary>
internal sealed class FloatWaveSource : IDisposable
{
    private const int HeaderLength = 80;
    private readonly byte[] header;
    private readonly DecodedAudio? memory;
    private readonly FloatPcmFile.Reader? file;
    private readonly int[] sourceChannelIndexesInWaveOrder;
    private readonly bool hasIdentityChannelOrder;
    private long position;

    /// <summary>共有PCMを複写せず、任意の有限終端までを独立cursorのWAVEとして公開します。</summary>
    /// <param name="audio">path単位で共有する復号PCMです。</param>
    /// <param name="path">失敗診断に使う入力pathです。</param>
    /// <param name="endFrame">絶対source終端です。nullは元のEOFを維持します。</param>
    internal FloatWaveSource(DecodedAudio audio, string path, long? endFrame = null)
        : this(new AudioPcmFormat((audio ?? throw new ArgumentNullException(nameof(audio))).SampleRate, audio.ChannelLayout, audio.FrameCount), path, endFrame)
    {
        memory = audio;
    }

    /// <summary>完成PCMを全量読み込まず、同じ仮想WAVEの本文としてシーク可能にします。</summary>
    internal FloatWaveSource(FloatPcmFile source, string path)
        : this(source.Format, path, null)
    {
        if (!hasIdentityChannelOrder) { throw new ArgumentException("Temporary PCM must be stored in WAVE channel order.", nameof(source)); }
        file = source.OpenRead();
    }

    private FloatWaveSource(AudioPcmFormat format, string path, long? endFrame)
    {
        SampleRate = format.SampleRate;
        ChannelLayout = format.ChannelLayout.ToWaveOrder(out sourceChannelIndexesInWaveOrder);
        hasIdentityChannelOrder = true;
        for (int channel = 0; channel < sourceChannelIndexesInWaveOrder.Length; channel++)
        {
            if (sourceChannelIndexesInWaveOrder[channel] != channel)
            {
                hasIdentityChannelOrder = false;
                break;
            }
        }

        FrameCount = endFrame ?? format.FrameCount;
        if (FrameCount < 0 || FrameCount > format.FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(endFrame));
        }

        long dataLength = checked(FrameCount * format.ChannelCount * sizeof(float));
        long riffLength = checked(HeaderLength - 8L + dataLength);
        if (dataLength > uint.MaxValue || riffLength > uint.MaxValue || FrameCount > uint.MaxValue)
        {
            throw new AudioSourceLoadException(
                AudioSourceLoadStage.CreateBassSource,
                path,
                "The decoded audio is too large for the WAVE container used by BASS.");
        }

        long blockAlign = checked((long)format.ChannelCount * sizeof(float));
        long averageBytesPerSecond = checked((long)SampleRate * blockAlign);
        if (blockAlign > ushort.MaxValue || averageBytesPerSecond > uint.MaxValue)
        {
            throw new AudioSourceLoadException(
                AudioSourceLoadStage.CreateBassSource,
                path,
                "The decoded audio format exceeds the WAVE header limits.");
        }

        TotalLength = checked(HeaderLength + dataLength);
        header = CreateHeader(
            format,
            ChannelLayout,
            FrameCount,
            checked((uint)dataLength),
            checked((uint)riffLength),
            checked((ushort)blockAlign),
            checked((uint)averageBytesPerSecond));
    }

    /// <summary>仮想WAVE全体のバイト長を取得します。</summary>
    internal long TotalLength { get; }

    internal int SampleRate { get; }

    /// <summary>native streamの実解放後に、専用の読取りハンドルを閉じます。</summary>
    public void Dispose() => file?.Dispose();

    /// <summary>復号されたPCMが0フレームかを取得します。</summary>
    internal bool IsEmpty => FrameCount == 0;

    /// <summary>共有PCMの開始から仮想EOFまでのframe数です。slice本体は複製しません。</summary>
    internal long FrameCount { get; }

    /// <summary>BASS が読む WAVE 順に並べたチャンネル配置を取得します。</summary>
    internal AudioChannelLayout ChannelLayout { get; }

    /// <summary>出力レートにおいて有限音源が占めるSRC後のフレーム数を切り上げて取得します。</summary>
    /// <param name="outputSampleRate">出力サンプルレート。</param>
    /// <returns>区間 [0, FrameCount / SampleRate) に含まれる出力格子のフレーム数。</returns>
    internal long GetOutputFrameCount(int outputSampleRate)
    {
        return AudioFrameMath.CeilingOutputFrameCount(
            FrameCount,
            SampleRate,
            outputSampleRate);
    }

    /// <summary>現在位置からWAVEヘッダーとインターリーブPCMをまたいで読み取ります。</summary>
    internal int Read(IntPtr destination, int requestedLength)
    {
        if (destination == IntPtr.Zero || requestedLength < 0)
        {
            return -1;
        }
        if (position >= TotalLength)
        {
            return -1;
        }

        int count = checked((int)System.Math.Min(requestedLength, TotalLength - position));
        if (count == 0)
        {
            return 0;
        }

        int copied = 0;
        if (position < header.Length)
        {
            int headerBytes = (int)System.Math.Min(count, header.Length - position);
            Marshal.Copy(header, checked((int)position), destination, headerBytes);
            position += headerBytes;
            copied += headerBytes;
        }

        if (copied < count)
        {
            long pcmByteOffset = position - header.Length;
            CopyPcmBytes(IntPtr.Add(destination, copied), pcmByteOffset, count - copied);
            position += count - copied;
        }

        return count;
    }

    /// <summary>ファイル先頭から正確な終端までの任意のバイト位置へシークします。</summary>
    internal bool Seek(long offset)
    {
        if (offset < 0 || offset > TotalLength)
        {
            return false;
        }
        position = offset;
        return true;
    }

    private unsafe void CopyPcmBytes(IntPtr destination, long sourceByteOffset, int byteCount)
    {
        if (file != null)
        {
            file.ReadExactly(sourceByteOffset, new Span<byte>(destination.ToPointer(), byteCount));
            return;
        }

        DecodedAudio audio = memory!;
        int copied = 0;
        int remainder = (int)(sourceByteOffset & (sizeof(float) - 1));
        if (remainder != 0)
        {
            int leadingBytes = System.Math.Min(sizeof(float) - remainder, byteCount);
            for (int index = 0; index < leadingBytes; index++)
            {
                WritePcmByte(audio, destination, index, sourceByteOffset + index);
            }
            copied += leadingBytes;
            sourceByteOffset += leadingBytes;
        }

        int alignedBytes = (byteCount - copied) & ~(sizeof(float) - 1);
        if (alignedBytes > 0)
        {
            int sampleIndex = checked((int)(sourceByteOffset / sizeof(float)));
            int sampleCount = alignedBytes / sizeof(float);
            if (hasIdentityChannelOrder)
            {
                audio.CopySamplesTo(IntPtr.Add(destination, copied), sampleIndex, sampleCount);
            }
            else
            {
                int channelCount = audio.ChannelCount;
                for (int index = 0; index < sampleCount; index++)
                {
                    int outputSampleIndex = sampleIndex + index;
                    int frameIndex = outputSampleIndex / channelCount;
                    int outputChannel = outputSampleIndex % channelCount;
                    int inputSampleIndex = checked(
                        frameIndex * channelCount + sourceChannelIndexesInWaveOrder[outputChannel]);
                    int bits = BitConverter.SingleToInt32Bits(audio.GetSample(inputSampleIndex));
                    Marshal.WriteInt32(
                        IntPtr.Add(destination, copied + index * sizeof(float)),
                        bits);
                }
            }
            copied += alignedBytes;
            sourceByteOffset += alignedBytes;
        }

        int trailingBytes = byteCount - copied;
        for (int index = 0; index < trailingBytes; index++)
        {
            WritePcmByte(audio, destination, copied + index, sourceByteOffset + index);
        }
    }

    private void WritePcmByte(DecodedAudio audio, IntPtr destination, int destinationOffset, long sourceByteOffset)
    {
        int sampleIndex = checked((int)(sourceByteOffset / sizeof(float)));
        int frameIndex = sampleIndex / audio.ChannelCount;
        int outputChannel = sampleIndex % audio.ChannelCount;
        int inputSampleIndex = checked(
            frameIndex * audio.ChannelCount + sourceChannelIndexesInWaveOrder[outputChannel]);
        int byteInSample = (int)(sourceByteOffset & (sizeof(float) - 1));
        int bits = BitConverter.SingleToInt32Bits(audio.GetSample(inputSampleIndex));
        Marshal.WriteByte(destination, destinationOffset, (byte)(bits >> (byteInSample * 8)));
    }

    private static byte[] CreateHeader(
        AudioPcmFormat format,
        AudioChannelLayout channelLayout,
        long frameCount,
        uint dataLength,
        uint riffLength,
        ushort blockAlign,
        uint averageBytesPerSecond)
    {
        byte[] bytes = new byte[HeaderLength];
        WriteFourCc(bytes, 0, "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), riffLength);
        WriteFourCc(bytes, 8, "WAVE");
        WriteFourCc(bytes, 12, "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 40);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), checked((ushort)format.ChannelCount));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), checked((uint)format.SampleRate));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), averageBytesPerSecond);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(36), 22);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(38), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), channelLayout.SpeakerMask);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(48), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(50), 0x0010);
        bytes[52] = 0x80;
        bytes[53] = 0x00;
        bytes[54] = 0x00;
        bytes[55] = 0xAA;
        bytes[56] = 0x00;
        bytes[57] = 0x38;
        bytes[58] = 0x9B;
        bytes[59] = 0x71;
        WriteFourCc(bytes, 60, "fact");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(64), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(68), checked((uint)frameCount));
        WriteFourCc(bytes, 72, "data");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), dataLength);
        return bytes;
    }

    private static void WriteFourCc(Span<byte> destination, int offset, string value)
    {
        for (int index = 0; index < 4; index++)
        {
            destination[offset + index] = checked((byte)value[index]);
        }
    }
}
