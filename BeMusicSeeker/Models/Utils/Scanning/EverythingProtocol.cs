using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;

namespace BeMusicSeeker.Models.Utils;

/// <summary>検索結果の一行です。</summary>
/// <param name="path">UTF-8のフルパス。空ではなく、NULを含みません。</param>
/// <param name="nameStart">ファイルの末尾名の開始位置。フォルダの検索では0です。</param>
/// <param name="lastWriteTimeUtc">更新日時。要求していない場合と、索引に日時がない場合は <see langword="null"/>。</param>
internal readonly ref struct EverythingRow(ReadOnlySpan<byte> path, int nameStart, DateTime? lastWriteTimeUtc)
{
    internal ReadOnlySpan<byte> Path { get; } = path;

    internal int NameStart { get; } = nameStart;

    internal DateTime? LastWriteTimeUtc { get; } = lastWriteTimeUtc;

    /// <summary>ファイルの親ディレクトリ。ドライブルートでは末尾の区切りを含みます（<c>C:\</c>）。</summary>
    internal ReadOnlySpan<byte> ParentDirectory => NameStart == 3 && Path[1] == (byte)':' ? Path[..3] : Path[..(NameStart - 1)];

    internal ReadOnlySpan<byte> Name => Path[NameStart..];
}

/// <summary>検索結果の行の受取り先です。</summary>
internal delegate void EverythingRowHandler(EverythingRow row);

/// <summary>
/// Everythingが返すUTF-8の名前を文字列へ変換します。
/// </summary>
/// <remarks>
/// NTFSの名前は対にならないサロゲートを含められ、Everythingはそれを3バイトで符号化して返します。
/// 置換文字にすると実在しないパスになるため、16ビットの値のまま復元します。それ以外の不正な列は問い合わせの失敗です。
/// </remarks>
internal static class EverythingText
{
    /// <summary>変換先へ書き込み、文字数を返します。変換先には <paramref name="source"/> のバイト数以上の長さが必要です。</summary>
    internal static int Decode(ReadOnlySpan<byte> source, Span<char> destination)
    {
        int written = 0;
        while (true)
        {
            OperationStatus status = Utf8.ToUtf16(source, destination[written..], out int bytesRead, out int charsWritten, replaceInvalidSequences: false);
            written += charsWritten;
            if (status == OperationStatus.Done)
            {
                return written;
            }
            source = source[bytesRead..];
            if (status != OperationStatus.InvalidData || !StartsWithSurrogate(source))
            {
                throw new EverythingQueryException("everything_response_invalid_text");
            }
            destination[written++] = (char)(0xD000 | ((source[1] & 0x3F) << 6) | (source[2] & 0x3F));
            source = source[3..];
        }
    }

    /// <summary>文字列を作らずに、<see cref="Decode"/> が受理する列かを確認します。</summary>
    internal static void Validate(ReadOnlySpan<byte> source)
    {
        if (Utf8.IsValid(source))
        {
            return;
        }
        char[] rented = ArrayPool<char>.Shared.Rent(source.Length);
        try
        {
            Decode(source, rented);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    internal static string DecodeToString(ReadOnlySpan<byte> source)
    {
        char[] rented = null;
        Span<char> buffer = source.Length <= 512 ? stackalloc char[512] : rented = ArrayPool<char>.Shared.Rent(source.Length);
        try
        {
            return new string(buffer[..Decode(source, buffer)]);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private static bool StartsWithSurrogate(ReadOnlySpan<byte> source)
        => source.Length >= 3 && source[0] == 0xED && source[1] is >= 0xA0 and <= 0xBF && source[2] is >= 0x80 and <= 0xBF;
}

/// <summary>
/// Everything 1.5の名前付きパイプで検索を一往復します。
/// </summary>
/// <remarks>
/// 要求も応答も、32ビットの種別と本文長に続く本文で構成されます。応答は複数の区切りに分かれ、区切りは項目や文字の途中にも現れます。
/// 最終の区切りまで読み、件数と余剰を確かめてから成功とします。接続の終了は待ちません。
/// </remarks>
internal static class EverythingProtocol
{
    internal const uint FullPathPropertyId = 240u;

    internal const uint LastWriteTimePropertyId = 5u;

    private const uint SearchCommand = 7u;

    private const uint Use64BitSizes = 0x4000u;

    /// <summary>要求を送り、応答の全行を <paramref name="query"/> の受取り先へ渡します。</summary>
    /// <param name="stopwatch">接続の開始から測っている時計。応答の先頭が届いた時間の記録に使います。</param>
    internal static void Execute(Stream stream, EverythingQuery query, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        try
        {
            byte[] request = CreateSearchRequest(query.SearchText, query.IncludeLastWriteTime);
            Task write = stream.WriteAsync(request, cancellationToken).AsTask();
            write.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EverythingQueryException("everything_request_write_failed", ex);
        }
        new EverythingResponseReader(stream, cancellationToken).ReadSearchResponse(query, stopwatch);
    }

    /// <summary>並べ替えを指定せず、全件のフルパスと、必要なら更新日時を求める要求を作ります。</summary>
    internal static byte[] CreateSearchRequest(string searchText, bool includeLastWriteTime)
    {
        byte[] search;
        try
        {
            search = new UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(searchText);
        }
        catch (EncoderFallbackException ex)
        {
            throw new EverythingQueryException("everything_request_invalid_text", ex);
        }

        var body = new ArrayBufferWriter<byte>(search.Length + 64);
        WriteUInt32(body, SearchCommand);
        WriteUInt32(body, 0u);
        WriteUInt32(body, Use64BitSizes);
        WriteLength(body, (uint)search.Length);
        body.Write<byte>(search);
        WriteUInt64(body, 0uL);
        WriteUInt64(body, ulong.MaxValue);
        WriteLength(body, 0u);
        WriteLength(body, includeLastWriteTime ? 2u : 1u);
        WriteUInt32(body, FullPathPropertyId);
        WriteUInt32(body, 0u);
        if (includeLastWriteTime)
        {
            WriteUInt32(body, LastWriteTimePropertyId);
            WriteUInt32(body, 0u);
        }
        byte[] request = body.WrittenSpan.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), (uint)(request.Length - 8));
        return request;
    }

    /// <summary>可変長の長さを、1・2・4バイトの順に広げて書きます。</summary>
    private static void WriteLength(ArrayBufferWriter<byte> writer, uint value)
    {
        if (value < 0xFFu)
        {
            writer.Write<byte>([(byte)value]);
            return;
        }
        writer.Write<byte>([0xFF]);
        value -= 0xFFu;
        if (value < 0xFFFFu)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(writer.GetSpan(2), (ushort)value);
            writer.Advance(2);
            return;
        }
        writer.Write<byte>([0xFF, 0xFF]);
        WriteUInt32(writer, value - 0xFFFFu);
    }

    private static void WriteUInt32(ArrayBufferWriter<byte> writer, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(writer.GetSpan(4), value);
        writer.Advance(4);
    }

    private static void WriteUInt64(ArrayBufferWriter<byte> writer, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(writer.GetSpan(8), value);
        writer.Advance(8);
    }
}

/// <summary>一つの検索応答を読みます。区切りの宣言長だけを根拠に領域を確保しません。</summary>
internal sealed class EverythingResponseReader(Stream stream, CancellationToken cancellationToken)
{
    private const uint ContinuedCode = 100u;

    private const uint CompletedCode = 200u;

    private const uint FolderItem = 0x01u;

    private const uint HasTotalSize = 0x800u;

    private const uint Has64BitSizes = 0x4000u;

    private const int BufferSize = 64 * 1024;

    private readonly byte[] buffer = new byte[BufferSize];

    /// <summary>受信領域の境界をまたぐ値と、後続の属性を読む間のパスを保持する領域。</summary>
    private byte[] spill = new byte[1024];

    private byte[] savedPath = [];

    private int position;

    private int end;

    private uint frameRemaining;

    private bool isLastFrame;

    private bool uses64BitSizes;

    internal void ReadSearchResponse(EverythingQuery query, Stopwatch stopwatch)
    {
        uint flags = ReadUInt32();
        query.FirstResponseMs = stopwatch.ElapsedMilliseconds;
        uses64BitSizes = (flags & Has64BitSizes) != 0u;
        ulong folderCount = ReadSize();
        ulong fileCount = ReadSize();
        if ((flags & HasTotalSize) != 0u)
        {
            ReadUInt64();
        }
        ulong offset = ReadSize();
        ulong count = ReadSize();
        ulong unexpectedCount = query.Folders ? fileCount : folderCount;
        ulong expectedCount = query.Folders ? folderCount : fileCount;
        if (offset != 0uL || unexpectedCount != 0uL || count != expectedCount)
        {
            throw new EverythingQueryException("everything_response_count_mismatch");
        }

        for (ulong remainingSorts = ReadLength(); remainingSorts > 0uL; remainingSorts--)
        {
            ReadUInt64();
        }
        bool pathFirst = ReadProperties(query.IncludeLastWriteTime);

        for (ulong index = 0; index < count; index++)
        {
            bool isFolder = (ReadByte() & FolderItem) != 0u;
            if (isFolder != query.Folders)
            {
                throw new EverythingQueryException("everything_response_item_kind_mismatch");
            }
            DateTime? lastWriteTimeUtc = null;
            ReadOnlySpan<byte> path;
            if (!query.IncludeLastWriteTime)
            {
                path = ReadText();
            }
            else if (pathFirst)
            {
                // 日時を読むと受信領域が上書きされるため、先にパスを退避する。
                ReadOnlySpan<byte> received = ReadText();
                if (savedPath.Length < received.Length)
                {
                    savedPath = new byte[Math.Max(1024, received.Length)];
                }
                received.CopyTo(savedPath);
                path = savedPath.AsSpan(0, received.Length);
                lastWriteTimeUtc = ConvertFileTimeUtc(ReadUInt64());
            }
            else
            {
                lastWriteTimeUtc = ConvertFileTimeUtc(ReadUInt64());
                path = ReadText();
            }
            query.OnRow(CreateRow(path, isFolder, lastWriteTimeUtc));
        }
        ReadToEnd();
        query.HitCount = count;
    }

    /// <summary>応答が返す属性が、要求した属性と過不足なく一致することを確かめます。並び順は応答に従います。</summary>
    /// <returns>パスが先に並ぶなら <see langword="true"/>。</returns>
    private bool ReadProperties(bool includeLastWriteTime)
    {
        ulong expectedCount = includeLastWriteTime ? 2uL : 1uL;
        if (ReadLength() != expectedCount)
        {
            throw new EverythingQueryException("everything_response_property_mismatch");
        }
        bool hasPath = false;
        bool hasTime = false;
        bool pathFirst = false;
        for (ulong index = 0; index < expectedCount; index++)
        {
            uint id = ReadUInt32();
            uint flags = ReadUInt32();
            byte type = ReadByte();
            // 文字列には、参照の種類が異なるだけで同じ形式の型が複数ある。
            if (id == EverythingProtocol.FullPathPropertyId && !hasPath && flags == 0u && type is 8 or 9 or 10 or 14 or 15)
            {
                hasPath = true;
                pathFirst = index == 0uL;
            }
            else if (id == EverythingProtocol.LastWriteTimePropertyId && includeLastWriteTime && !hasTime && flags == 0u && type == 5)
            {
                hasTime = true;
            }
            else
            {
                throw new EverythingQueryException("everything_response_property_mismatch");
            }
        }
        return pathFirst;
    }

    private static EverythingRow CreateRow(ReadOnlySpan<byte> path, bool isFolder, DateTime? lastWriteTimeUtc)
    {
        if (path.IsEmpty || path.Contains((byte)0))
        {
            throw new EverythingQueryException("everything_response_invalid_path");
        }
        if (isFolder)
        {
            return new EverythingRow(path, 0, lastWriteTimeUtc);
        }
        int separator = path.LastIndexOf((byte)'\\');
        if (separator <= 0 || separator == path.Length - 1)
        {
            throw new EverythingQueryException("everything_response_invalid_path");
        }
        return new EverythingRow(path, separator + 1, lastWriteTimeUtc);
    }

    /// <summary>索引に日時がないことを表す値と、表現できない値は「日時なし」とします。</summary>
    internal static DateTime? ConvertFileTimeUtc(ulong fileTime)
        => fileTime is 0uL or ulong.MaxValue || fileTime > (ulong)DateTime.MaxValue.ToFileTimeUtc()
            ? null
            : DateTime.FromFileTimeUtc((long)fileTime);

    private byte ReadByte()
    {
        if (position == end)
        {
            Fill();
        }
        return buffer[position++];
    }

    private uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Read(4));

    private ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Read(8));

    private ulong ReadSize() => uses64BitSizes ? ReadUInt64() : ReadUInt32();

    private ReadOnlySpan<byte> ReadText()
    {
        ulong length = ReadLength();
        if (length > (ulong)Array.MaxLength)
        {
            throw new EverythingQueryException("everything_response_length_overflow");
        }
        return Read((int)length);
    }

    private ulong ReadLength()
    {
        uint value = ReadByte();
        if (value < 0xFFu)
        {
            return value;
        }
        value = BinaryPrimitives.ReadUInt16LittleEndian(Read(2));
        if (value < 0xFFFFu)
        {
            return 0xFFuL + value;
        }
        value = ReadUInt32();
        if (value < uint.MaxValue)
        {
            return 0xFFuL + 0xFFFFuL + value;
        }
        const ulong Base = 0xFFuL + 0xFFFFuL + uint.MaxValue;
        ulong large = ReadUInt64();
        if (large > ulong.MaxValue - Base)
        {
            throw new EverythingQueryException("everything_response_length_overflow");
        }
        return Base + large;
    }

    /// <summary>連続した領域として読みます。返す領域は次の読取りまで有効です。</summary>
    private ReadOnlySpan<byte> Read(int length)
    {
        if (length <= end - position)
        {
            position += length;
            return buffer.AsSpan(position - length, length);
        }

        int copied = 0;
        while (copied < length)
        {
            if (position == end)
            {
                Fill();
            }
            int part = Math.Min(length - copied, end - position);
            if (spill.Length < copied + part)
            {
                // 宣言長ではなく、実際に届いた量に応じて広げる。
                Array.Resize(ref spill, (int)Math.Min(Array.MaxLength, Math.Max((long)spill.Length * 2, copied + part)));
            }
            buffer.AsSpan(position, part).CopyTo(spill.AsSpan(copied));
            position += part;
            copied += part;
        }
        return spill.AsSpan(0, length);
    }

    /// <summary>空の区切りを読み飛ばし、本文を1バイト以上受信します。</summary>
    private void Fill()
    {
        while (frameRemaining == 0u)
        {
            if (isLastFrame)
            {
                throw new EverythingQueryException("everything_response_truncated");
            }
            ReadFrameHeader();
        }
        int received = Receive(buffer.AsMemory(0, (int)Math.Min((uint)BufferSize, frameRemaining)));
        frameRemaining -= (uint)received;
        position = 0;
        end = received;
    }

    private void ReadFrameHeader()
    {
        // 本文は読み終えているため、受信領域の先頭を使う。
        for (int received = 0; received < 8;)
        {
            received += Receive(buffer.AsMemory(received, 8 - received));
        }
        uint code = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        frameRemaining = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        position = end = 0;
        if (code is not (ContinuedCode or CompletedCode))
        {
            throw new EverythingQueryException("everything_response_code:" + code);
        }
        isLastFrame = code == CompletedCode;
    }

    /// <summary>最終の区切りまで、項目の後ろに余剰がないことを確かめます。</summary>
    private void ReadToEnd()
    {
        while (position == end && frameRemaining == 0u)
        {
            if (isLastFrame)
            {
                return;
            }
            ReadFrameHeader();
        }
        throw new EverythingQueryException("everything_response_trailing_data");
    }

    /// <remarks>検索ごとの専用スレッドで完了を待ちます。取消は実行中の受信へ届きます。</remarks>
    private int Receive(Memory<byte> destination)
    {
        int received;
        try
        {
            ValueTask<int> read = stream.ReadAsync(destination, cancellationToken);
            received = read.IsCompleted ? read.GetAwaiter().GetResult() : read.AsTask().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EverythingQueryException("everything_response_read_failed", ex);
        }
        return received > 0 ? received : throw new EverythingQueryException("everything_response_truncated");
    }
}
