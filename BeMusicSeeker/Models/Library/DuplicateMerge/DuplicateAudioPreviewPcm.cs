#nullable enable
using System;
using System.Runtime.InteropServices;
using Ribbit.Media;
using Ribbit.Media.Audio;

namespace BeMusicSeeker.Models;

/// <summary>一側の完成PCMです。メモリかアプリ管理下のファイルかによってサンプルの意味は変わりません。</summary>
internal sealed class DuplicateAudioPreviewPcm
{
    internal DuplicateAudioPreviewPcm(DecodedAudio memory)
    {
        Memory = memory;
        Format = new AudioPcmFormat(memory.SampleRate, memory.ChannelLayout, memory.FrameCount);
    }

    internal DuplicateAudioPreviewPcm(FloatPcmFile file)
    {
        File = file;
        Format = file.Format;
    }

    internal DecodedAudio? Memory { get; }
    internal FloatPcmFile? File { get; }
    internal AudioPcmFormat Format { get; }
    internal int SampleRate => Format.SampleRate;
    internal AudioChannelLayout ChannelLayout => Format.ChannelLayout;
    internal int ChannelCount => Format.ChannelCount;
    internal long FrameCount => Format.FrameCount;
    internal long PcmByteCount => Format.ByteCount;

    internal BassAudioPlayer CreateVoice(string name, BassAudioSession session) => File is { } file
        ? BassAudioPlayer.OpenTemporaryPcm(name, file, session)
        : new BassAudioPlayer(name, Memory!, session);

    /// <summary>比較のブロックごとにRAMを参照するか、読み取りバッファを再利用します。</summary>
    internal sealed class Reader(DuplicateAudioPreviewPcm pcm) : IDisposable
    {
        internal const int BlockFrames = 4096;
        private readonly FloatPcmFile.Reader? file = pcm.File?.OpenRead();
        private float[]? buffer;

        internal ReadOnlySpan<float> Read(long start, int frames)
        {
            long offset = checked(start * pcm.ChannelCount);
            int count = checked(frames * pcm.ChannelCount);
            if (file == null) { return pcm.Memory!.Samples.Slice(checked((int)offset), count); }
            buffer ??= new float[BlockFrames * pcm.ChannelCount];
            Span<float> block = buffer.AsSpan(0, count);
            file.ReadExactly(checked(offset * sizeof(float)), MemoryMarshal.AsBytes(block));
            return block;
        }

        public void Dispose() => file?.Dispose();
    }
}
