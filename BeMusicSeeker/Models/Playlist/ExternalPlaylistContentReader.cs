using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BeMusicSeeker.Models;

/// <summary>外部表の展開済み本文を、種別に応じたバイト上限内で読み取ってから復号します。</summary>
internal static class ExternalPlaylistContentReader
{
    /// <summary>
    /// 初回入力はBOM・空白後の構造またはコメントの開始で判定し、固定JSONはJSON上限を使います。
    /// 種別が確定するまでは両上限の大きい方まで読み、確定した時点で、それまでの累積量（BOMと空白を含む）を該当する上限と比べます。
    /// 上限超過は解析前に失敗します。
    /// </summary>
    /// <param name="source">展開後の本文ストリーム。</param>
    /// <param name="detectKind">先頭文字でHTMLとJSONを判定するか。falseではJSONとして読みます。</param>
    /// <param name="htmlLimitBytes">HTMLとして確定した本文の上限（バイト）。</param>
    /// <param name="jsonLimitBytes">JSONとして確定した本文の上限（バイト）。</param>
    /// <param name="cancellationToken">読取りを取り消すトークン。</param>
    /// <param name="htmlCharset">HTML応答で宣言された文字コード。</param>
    internal static async Task<(string Text, bool IsJson)> ReadAsync(
        Stream source, bool detectKind, int htmlLimitBytes, int jsonLimitBytes, CancellationToken cancellationToken, string htmlCharset = null)
    {
        int LimitFor(bool? kind) => kind switch { true => jsonLimitBytes, false => htmlLimitBytes, null => Math.Max(htmlLimitBytes, jsonLimitBytes) };
        using var content = new MemoryStream();
        byte[] buffer = new byte[81920];
        bool? isJson = detectKind ? null : true;
        Decoder decoder = null;
        bool waitingForCommentMarker = false;
        int inspected = 0;
        while (true)
        {
            int limit = LimitFor(isJson);
            int count = await source.ReadAsync(buffer.AsMemory(0,
                (int)Math.Min(buffer.Length, (long)limit + 1 - content.Length)), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                break;
            }
            if (content.Length + count > limit)
            {
                ThrowSizeLimit(limit);
            }
            content.Write(buffer, 0, count);
            if (isJson == null && content.Length >= 4)
            {
                // UTF-16LEとUTF-32LEのBOMは最初の2バイトが共通なので、4バイトを受信してから判定します。
                ReadOnlySpan<byte> bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
                if (decoder == null)
                {
                    (Encoding encoding, int preambleLength) = PlaylistHtmlDocument.GetBom(bytes);
                    decoder = (encoding ?? Encoding.UTF8).GetDecoder();
                    inspected = preambleLength;
                }
                isJson = ReadKind(decoder, bytes[inspected..], ref waitingForCommentMarker);
                inspected = bytes.Length;
                if (content.Length > LimitFor(isJson))
                {
                    ThrowSizeLimit(LimitFor(isJson));
                }
            }
        }

        ReadOnlySpan<byte> body = content.GetBuffer().AsSpan(0, (int)content.Length);
        isJson ??= body.Length < 4 && PlaylistHtmlDocument.StartsLikeJson(PlaylistHtmlDocument.DecodeJson(body));
        if (content.Length > LimitFor(isJson))
        {
            ThrowSizeLimit(LimitFor(isJson));
        }
        bool json = isJson == true;
        return (json ? PlaylistHtmlDocument.DecodeJson(body) : PlaylistHtmlDocument.DecodeHtml(body, htmlCharset), json);
    }

    private static bool? ReadKind(Decoder decoder, ReadOnlySpan<byte> bytes, ref bool waitingForCommentMarker)
    {
        Span<char> characters = stackalloc char[256];
        while (!bytes.IsEmpty)
        {
            decoder.Convert(bytes, characters, flush: false, out int bytesUsed, out int charsUsed, out _);
            ReadOnlySpan<char> text = characters[..charsUsed];
            if (!text.IsEmpty && waitingForCommentMarker)
            {
                return PlaylistHtmlDocument.IsJsonStart('/', text[0]);
            }
            text = text.TrimStart();
            if (!text.IsEmpty)
            {
                // スラッシュの直後に続く文字で判定するため、readや復号の境界をまたいでも空白を飛ばしません。
                if (text.Length != 1 || text[0] != '/')
                {
                    return PlaylistHtmlDocument.StartsLikeJson(text);
                }
                waitingForCommentMarker = true;
            }
            bytes = bytes[bytesUsed..];
        }
        return null;
    }

    private static void ThrowSizeLimit(int limit)
    {
        throw new InvalidDataException(string.Format(BeMusicSeeker.Properties.Resources.Error_ExternalPlaylistBodySizeLimitExceeded, limit));
    }
}
