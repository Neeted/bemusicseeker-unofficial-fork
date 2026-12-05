using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace Ribbit.Net;

internal sealed partial class AppHttpClient
{
    private abstract class ReadOnlyCollectionStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
            => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public abstract override int Read(Span<byte> buffer);
        public abstract override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default);
    }

    // HTTPのdeflateはzlib形式と裸のdeflateの両方が流通します。.NETと同じ先頭nibbleによる
    // 判定を本文の初回読取りまで遅らせ、その1バイトにも呼出し元の無受信期限を適用します。
    private sealed class CollectionDeflateStream(Stream source) : ReadOnlyCollectionStream
    {
        private Stream decoder;

        public override int Read(Span<byte> buffer)
        {
            decoder ??= OpenDecoder(source.ReadByte());
            return decoder.Read(buffer);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (decoder == null)
            {
                byte[] first = new byte[1];
                int count = await source.ReadAsync(first.AsMemory(), token).ConfigureAwait(false);
                decoder = OpenDecoder(count == 0 ? -1 : first[0]);
            }
            return await decoder.ReadAsync(buffer, token).ConfigureAwait(false);
        }

        private Stream OpenDecoder(int first)
        {
            var input = new PrefixReadStream(source, first);
            return (first & 0x0f) == 8
                ? new ZLibStream(input, CompressionMode.Decompress)
                : new DeflateStream(input, CompressionMode.Decompress);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { decoder?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // 元のHTTPストリームは応答が所有します。非seekの接続から読んだ先頭を伸張器へ一度だけ渡します。
    private sealed class PrefixReadStream(Stream source, int first) : ReadOnlyCollectionStream
    {
        public override int Read(Span<byte> buffer) => first < 0 ? source.Read(buffer) : CopyFirst(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            => first < 0 ? source.ReadAsync(buffer, token) : ValueTask.FromResult(CopyFirst(buffer.Span));

        private int CopyFirst(Span<byte> buffer)
        {
            if (buffer.IsEmpty) { return 0; }
            buffer[0] = (byte)first;
            first = -1;
            return 1;
        }
    }
}
