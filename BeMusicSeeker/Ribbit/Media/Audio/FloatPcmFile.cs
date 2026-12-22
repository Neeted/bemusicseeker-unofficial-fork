#nullable enable
using System;
using System.IO;

namespace Ribbit.Media.Audio;

/// <summary>正規化前の有限float32 PCMのレート、インターリーブ順、実フレーム数です。</summary>
internal readonly record struct AudioPcmFormat(int SampleRate, AudioChannelLayout ChannelLayout, long FrameCount)
{
    internal int ChannelCount => ChannelLayout.ChannelCount;
    internal long ByteCount => checked(FrameCount * ChannelCount * sizeof(float));
}

/// <summary>ヘッダーなしの完成済みfloat32 PCMです。置き場の削除は準備した比較の所有者が担当します。</summary>
/// <param name="Path">同じ準備で確保した一時ファイルのパスです。</param>
/// <param name="Format">その準備で確定したPCMの形式と長さです。</param>
/// <param name="OpenSource">独立したシーク可能な読取りストリームを開く境界です。既定は書込みを共有しません。</param>
internal sealed record FloatPcmFile(string Path, AudioPcmFormat Format, Func<string, Stream>? OpenSource = null)
{
    /// <summary>ブロック比較や音声出力ごとに独立した読取り位置を取得します。</summary>
    internal Reader OpenRead() => new(this);

    /// <summary>比較と試聴で同じ完成時の長さを確認し、短読や入出力異常をこのファイルに紐付けます。</summary>
    internal sealed class Reader : IDisposable
    {
        private readonly FloatPcmFile source;
        private readonly Stream stream;

        internal Reader(FloatPcmFile source)
        {
            this.source = source;
            try
            {
                stream = source.OpenSource is { } open ? open(source.Path) : new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    if (stream.Length != source.Format.ByteCount) { throw new InvalidDataException("The temporary PCM length changed."); }
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new TemporaryPcmReadException(source, failure);
            }
        }

        /// <summary>要求した完成PCMの区間を全て読みます。途中のEOFを曲の自然終端にしません。</summary>
        internal void ReadExactly(long offset, Span<byte> destination)
        {
            try
            {
                if (stream.Position != offset) { stream.Position = offset; }
                stream.ReadExactly(destination);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                throw new TemporaryPcmReadException(source, failure);
            }
        }

        public void Dispose() => stream.Dispose();
    }
}

/// <summary>特定の完成PCMを読めない失敗です。音声出力機器・別の比較結果の失敗とは区別します。</summary>
internal sealed class TemporaryPcmReadException(FloatPcmFile file, Exception innerException)
    : IOException(file.Path, innerException)
{
    internal FloatPcmFile File { get; } = file;
}
