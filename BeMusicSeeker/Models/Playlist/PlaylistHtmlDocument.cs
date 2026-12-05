using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace BeMusicSeeker.Models;

/// <summary>取得済みのHTMLを復号し、DOMから文書の明示参照を読み取ります。</summary>
internal static class PlaylistHtmlDocument
{
    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: true);

    /// <summary>HTMLはBOM・HTTP charset・先頭4096バイト内のHTML宣言・UTF-8の順で復号します。</summary>
    internal static string DecodeHtml(ReadOnlySpan<byte> bytes, string charset)
    {
        (Encoding bomEncoding, int preambleLength) = GetBom(bytes);
        Encoding encoding = bomEncoding ?? GetEncoding(charset) ?? FindMetaEncoding(bytes) ?? Encoding.UTF8;
        return encoding.GetString(bytes[preambleLength..]);
    }

    /// <summary>配布・収集文書を復号します。JSONにはBOM、有効なHTTP charset、UTF-8を順に適用します。</summary>
    internal static string DecodeDownloadDocument(ReadOnlySpan<byte> bytes, string charset)
    {
        (Encoding bomEncoding, int preambleLength) = GetBom(bytes);
        Encoding encoding = bomEncoding ?? GetEncoding(charset);
        if (encoding == null)
        {
            int first = 0;
            while (first < bytes.Length && IsJsonWhitespace(bytes[first]))
            {
                first++;
            }
            if (first < bytes.Length && bytes[first] is not ((byte)'{' or (byte)'['))
            {
                encoding = FindMetaEncoding(bytes);
            }
        }
        return (encoding ?? Encoding.UTF8).GetString(bytes[preambleLength..]);
    }

    /// <summary>構造の先頭に置けるJSONの空白を判定します。</summary>
    internal static bool IsJsonWhitespace(int value) => value is ' ' or '\t' or '\r' or '\n';

    /// <summary>空白の後にJSONのオブジェクトまたは配列が始まるかを判定します。</summary>
    internal static bool StartsLikeJson(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty && IsJsonWhitespace(text[0]))
        {
            text = text[1..];
        }
        return !text.IsEmpty && text[0] is '{' or '[';
    }

    /// <summary>UTF-32のBOMをUTF-16より先に識別し、復号時に取り除くバイト数を返します。</summary>
    internal static (Encoding Encoding, int Length) GetBom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF32.Preamble))
        {
            return (Encoding.UTF32, 4);
        }
        if (bytes.StartsWith(Utf32BigEndian.Preamble))
        {
            return (Utf32BigEndian, 4);
        }
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            return (Encoding.UTF8, 3);
        }
        if (bytes.StartsWith(Encoding.Unicode.Preamble))
        {
            return (Encoding.Unicode, 2);
        }
        return bytes.StartsWith(Encoding.BigEndianUnicode.Preamble) ? (Encoding.BigEndianUnicode, 2) : (null, 0);
    }

    /// <summary>サポートするcharsetだけを取得し、宣言なし・不明な名前は未検出として扱います。</summary>
    internal static Encoding GetEncoding(string charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return null;
        }
        try
        {
            return Encoding.GetEncoding(charset.Trim().Trim('"', '\''));
        }
        catch (Exception failure) when (failure is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>取得済みの本文全体から、呼出し元が破棄するHTMLのDOMを構築します。スクリプト実行や副資源の取得は行いません。</summary>
    internal static IHtmlDocument Parse(string text)
        => string.IsNullOrWhiteSpace(text) ? null : new HtmlParser().ParseDocument(text);

    /// <summary>指定した名前のHTML要素をDOMの順に返します。</summary>
    internal static IEnumerable<IElement> FindElements(IParentNode container, string name)
        => container?.QuerySelectorAll(name).OfType<IHtmlElement>() ?? [];

    /// <summary>最初のhref付きbaseだけを最終応答URIから解決し、未指定または不正なら文書URIを返します。</summary>
    internal static Uri GetReferenceBase(IHtmlDocument document, Uri documentUri)
    {
        string href = FindElements(document, "base").Select(element => element.GetAttribute("href"))
            .FirstOrDefault(value => value != null);
        return href != null && Uri.TryCreate(documentUri, href.Trim(), out Uri resolved) ? resolved : documentUri;
    }

    /// <summary>難度表metaが指定する空でない参照をDOMの順に返します。</summary>
    internal static IEnumerable<string> ReadTableHeaderReferences(IHtmlDocument document)
        => FindElements(document, "meta").Where(element =>
            string.Equals(element.GetAttribute("name")?.Trim(), "bmstable", StringComparison.OrdinalIgnoreCase))
            .Select(element => element.GetAttribute("content")).Where(value => !string.IsNullOrWhiteSpace(value));

    private static Encoding FindMetaEncoding(ReadOnlySpan<byte> bytes)
    {
        // 先頭のASCII互換なマークアップから文字コードだけを検出し、参照の探索には復号済みの全文を使います。
        string prefix = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, 4096)]);
        using IHtmlDocument detectionDocument = Parse(prefix);
        foreach (IElement meta in FindElements(detectionDocument, "meta"))
        {
            string charset = meta.GetAttribute("charset");
            if (charset == null && string.Equals(meta.GetAttribute("http-equiv"), "content-type", StringComparison.OrdinalIgnoreCase))
            {
                charset = Regex.Match(meta.GetAttribute("content") ?? string.Empty,
                    """(?:^|;)\s*charset\s*=\s*["']?([^;"'\s]+)""",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups[1].Value;
            }
            if (GetEncoding(charset) is Encoding encoding)
            {
                return encoding;
            }
        }
        return null;
    }
}
