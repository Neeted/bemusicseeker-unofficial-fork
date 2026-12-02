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
    /// 初回入力は先頭のUTF-8 BOMとJSONの空白を除く最初のバイトで判定し、固定JSONはJSON上限を使います。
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
            if (isJson == null)
            {
                ReadOnlySpan<byte> body = content.GetBuffer().AsSpan(0, (int)content.Length);
                isJson = ReadKind(body, ref inspected);
                if (content.Length > LimitFor(isJson))
                {
                    ThrowSizeLimit(LimitFor(isJson));
                }
            }
        }

        ReadOnlySpan<byte> bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
        isJson ??= false;
        if (content.Length > LimitFor(isJson))
        {
            ThrowSizeLimit(LimitFor(isJson));
        }
        if (isJson == false)
        {
            return (PlaylistHtmlDocument.DecodeHtml(bytes, htmlCharset), false);
        }
        (Encoding bomEncoding, int preambleLength) = PlaylistHtmlDocument.GetBom(bytes);
        return ((bomEncoding ?? Encoding.UTF8).GetString(bytes[preambleLength..]), true);
    }

    private static bool? ReadKind(ReadOnlySpan<byte> bytes, ref int inspected)
    {
        if (inspected == 0)
        {
            ReadOnlySpan<byte> bom = Encoding.UTF8.Preamble;
            if (bytes.StartsWith(bom))
            {
                inspected = bom.Length;
            }
            else if (bom.StartsWith(bytes))
            {
                return null;
            }
        }
        while (inspected < bytes.Length)
        {
            byte value = bytes[inspected++];
            if (!PlaylistHtmlDocument.IsJsonWhitespace(value))
            {
                return value is (byte)'{' or (byte)'[';
            }
        }
        return null;
    }

    private static void ThrowSizeLimit(int limit)
    {
        throw new InvalidDataException(string.Format(BeMusicSeeker.Properties.Resources.Error_ExternalPlaylistBodySizeLimitExceeded, limit));
    }
}
