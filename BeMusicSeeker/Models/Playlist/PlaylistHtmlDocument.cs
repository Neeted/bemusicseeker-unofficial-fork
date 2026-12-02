using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using System.Xml;
using System.Xml.Linq;
using Sgml;

namespace BeMusicSeeker.Models;

/// <summary>取得済みページの復号、HTML構文解析、共通の明示参照を扱います。</summary>
internal static class PlaylistHtmlDocument
{
    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: true);

    /// <summary>HTML宣言に触れず、BOMまたは既定のUTF-8でJSON本文を復号します。</summary>
    internal static string DecodeJson(ReadOnlySpan<byte> bytes)
    {
        (Encoding bomEncoding, int preambleLength) = GetBom(bytes);
        return (bomEncoding ?? Encoding.UTF8).GetString(bytes[preambleLength..]);
    }

    /// <summary>HTMLはBOM・HTTP charset・先頭4096バイト内のHTML宣言・UTF-8の順で復号します。</summary>
    internal static string DecodeHtml(ReadOnlySpan<byte> bytes, string charset)
    {
        (Encoding bomEncoding, int preambleLength) = GetBom(bytes);
        Encoding encoding = bomEncoding ?? GetEncoding(charset)
            ?? FindMetaEncoding(Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, 4096)]))
            ?? Encoding.UTF8;
        return encoding.GetString(bytes[preambleLength..]);
    }

    /// <summary>配布・収集文書を判別します。純JSONではBOMと有効なUTF-8を優先し、UTF-8で読めない本文だけ既存のHTTP charsetを使います。</summary>
    internal static string DecodeDownloadDocument(ReadOnlySpan<byte> bytes, string charset)
    {
        (Encoding bomEncoding, int preambleLength) = GetBom(bytes);
        if (bomEncoding != null)
        {
            return bomEncoding.GetString(bytes[preambleLength..]);
        }

        if (StartsLikeUtf8Json(bytes))
        {
            Encoding declared = GetEncoding(charset);
            // BOMなしのUTF-16/32ではASCII部分にもNULが現れます。宣言どおりの復号結果がJSON候補ならこの既存経路を保ちます。
            if (declared?.CodePage is 1200 or 1201 or 12000 or 12001 && bytes.Contains((byte)0))
            {
                string wideText = declared.GetString(bytes);
                if (StartsLikeJson(wideText))
                {
                    return wideText;
                }
            }
            return (declared == null || Utf8.IsValid(bytes) ? Encoding.UTF8 : declared).GetString(bytes);
        }
        return DecodeHtml(bytes, charset);
    }

    private static bool StartsLikeUtf8Json(ReadOnlySpan<byte> bytes)
    {
        while (Rune.DecodeFromUtf8(bytes, out Rune first, out int size) == OperationStatus.Done)
        {
            if (!Rune.IsWhiteSpace(first))
            {
                return IsJsonStart(first.Value, bytes.Length > 1 ? bytes[1] : -1);
            }
            bytes = bytes[size..];
        }
        return false;
    }

    /// <summary>空白の後にJSONのオブジェクト、配列、またはJson.NETが受理するコメントが始まるかを判定します。</summary>
    internal static bool StartsLikeJson(ReadOnlySpan<char> text)
    {
        text = text.TrimStart();
        return !text.IsEmpty && IsJsonStart(text[0], text.Length > 1 ? text[1] : -1);
    }

    /// <summary>最初の2文字からJSONの構造またはコメントの開始を判定します。2文字目がなければ負値を使います。</summary>
    internal static bool IsJsonStart(int first, int second)
        => first is '{' or '[' || first == '/' && second is '/' or '*';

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

    /// <summary>HTML全体を解析します。構文不正の場合は、先行要素を含めた結果を返しません。</summary>
    internal static XDocument Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        try
        {
            using SgmlReader reader = CreateReader(new StringReader(text));
            return reader.MoveToContent() == XmlNodeType.Element
                ? XDocument.Load(reader, LoadOptions.PreserveWhitespace) : null;
        }
        catch (Exception failure) when (failure is SgmlParseException or XmlException)
        {
            return null;
        }
    }

    /// <summary>大小文字を区別せずにHTMLの要素名を比較します。</summary>
    internal static bool Tag(XElement element, string name)
        => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>大小文字を区別せずにHTML属性を取得します。</summary>
    internal static string Attribute(XElement element, string name)
        => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>HTMLの実要素から指定のタグを掲載順に返し、SGMLがテキスト要素の中に読んだ疑似タグを除きます。</summary>
    internal static IEnumerable<XElement> FindElements(XContainer container, string name)
        => container.Descendants().Where(element => Tag(element, name) && IsPageElement(element));

    /// <summary>対象をHTMLの要素として使えるか判定します。textarea等では子のマークアップが文字列です。</summary>
    internal static bool IsPageElement(XElement element)
        => !element.Ancestors().Any(ancestor => IsRawTextTag(ancestor.Name.LocalName));

    /// <summary>最初のhref付きbaseだけを最終応答URIから解決し、未指定または不正なら文書URIを返します。</summary>
    internal static Uri GetReferenceBase(XDocument document, Uri documentUri)
    {
        string href = document == null ? null : FindElements(document, "base")
            .Select(element => Attribute(element, "href")).FirstOrDefault(value => value != null);
        return href != null && Uri.TryCreate(documentUri, href.Trim(), out Uri resolved) ? resolved : documentUri;
    }

    /// <summary>実際の難度表metaが指定する空でない参照を掲載順に返します。</summary>
    internal static IEnumerable<string> ReadTableHeaderReferences(XDocument document)
        => FindElements(document, "meta").Where(element =>
            string.Equals(Attribute(element, "name")?.Trim(), "bmstable", StringComparison.OrdinalIgnoreCase))
            .Select(element => Attribute(element, "content")).Where(value => !string.IsNullOrWhiteSpace(value));

    private static SgmlReader CreateReader(TextReader input)
    {
        // 内蔵のHTML文法だけで省略タグや断片を読み、DOCTYPEで指定された外部文法を取得しません。
        using var grammar = new SgmlReader { DocType = "HTML" };
        return new SgmlReader { DocType = "HTML", Dtd = grammar.Dtd, InputStream = input, IgnoreDtd = true };
    }

    private static Encoding FindMetaEncoding(string prefix)
    {
        using var input = new PrefixReader(prefix);
        using SgmlReader reader = CreateReader(input);
        int rawTextDepth = int.MaxValue;
        try
        {
            int before = input.Offset;
            while (reader.Read())
            {
                if (reader.Depth <= rawTextDepth)
                {
                    rawTextDepth = int.MaxValue;
                    if (reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement && IsRawTextTag(reader.LocalName))
                    {
                        rawTextDepth = reader.Depth;
                    }
                    else if (reader.NodeType == XmlNodeType.Element
                        && reader.LocalName.Equals("meta", StringComparison.OrdinalIgnoreCase)
                        && HasCompleteMetaStartTag(prefix, before, input.Offset)
                        && ReadMetaEncoding(reader) is Encoding encoding)
                    {
                        return encoding;
                    }
                }
                before = input.Offset;
            }
        }
        catch (Exception failure) when (failure is SgmlParseException or XmlException)
        {
            // 4 KiBの末尾や途中の不正な断片は宣言なしとして、取得済みの全文を別途解析します。
        }
        return null;
    }

    private static Encoding ReadMetaEncoding(SgmlReader reader)
    {
        string charset = null, httpEquiv = null, content = null;
        for (int index = 0; index < reader.AttributeCount; index++)
        {
            reader.MoveToAttribute(index);
            switch (reader.LocalName.ToLowerInvariant())
            {
                case "charset":
                    charset ??= reader.Value;
                    break;
                case "http-equiv":
                    httpEquiv ??= reader.Value;
                    break;
                case "content":
                    content ??= reader.Value;
                    break;
            }
        }
        reader.MoveToElement();
        if (charset == null && string.Equals(httpEquiv, "content-type", StringComparison.OrdinalIgnoreCase))
        {
            charset = Regex.Match(content ?? string.Empty,
                """(?:^|;)\s*charset\s*=\s*["']?([^;"'\s]+)""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups[1].Value;
        }
        return GetEncoding(charset);
    }

    private static bool IsRawTextTag(string name)
        => name.ToLowerInvariant() is "script" or "style" or "title" or "textarea" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext";

    private static bool HasCompleteMetaStartTag(string prefix, int before, int after)
    {
        // SgmlReaderは省略された親を返す前に子の名前まで読み、引用内の > や終端で属性を補完することがあります。
        // 構造上のmetaをReaderで確認した後、その開始タグだけを元の先頭バイト列で検査します。
        const string opener = "<meta";
        int start = prefix.IndexOf(opener, Math.Max(0, before - opener.Length - 1), StringComparison.OrdinalIgnoreCase);
        return start >= 0 && start + opener.Length < after
            && Regex.IsMatch(prefix.AsSpan(start), """\A<meta(?=[\s/>])(?:[^<>"']|"[^"]*"|'[^']*')*>""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private sealed class PrefixReader(string text) : StringReader(text)
    {
        internal int Offset { get; private set; }

        public override int Read()
        {
            int value = base.Read();
            if (value >= 0)
            {
                Offset++;
            }
            return value;
        }
    }
}
