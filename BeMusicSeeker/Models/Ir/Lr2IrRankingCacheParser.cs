using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Ribbit.Util.Extensions;

namespace BeMusicSeeker.Models;

/// <summary>LR2のローカルXMLから、選択したプレイヤーの順位だけを集計します。</summary>
internal static class Lr2IrRankingCacheParser
{
    /// <summary>有効行を数え、本人の最高EXスコアより上の件数から順位を求めます。</summary>
    /// <remarks>本人不在では順位を-1とし、不正な更新日時はファイルの更新時刻で補います。</remarks>
    internal static bool TryParse(string rankingXml, int lr2Id, DateTime cacheLastWriteTime, out Lr2IrRanking ranking)
    {
        ranking = default;
        if (string.IsNullOrEmpty(rankingXml))
        {
            return false;
        }

        var scoreFrequency = new Dictionary<long, int>();
        long? playerBest = null;
        int playersNum = 0;

        void CountRow(int id, int pg, int gr)
        {
            long exScore = 2L * pg + gr;
            scoreFrequency[exScore] = scoreFrequency.GetValueOrDefault(exScore) + 1;
            playersNum++;
            if (id == lr2Id && (!playerBest.HasValue || exScore > playerBest.Value))
            {
                playerBest = exScore;
            }
        }

        int offset = 0;
        while (true)
        {
            int start = rankingXml.IndexOf("<score>", offset, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                break;
            }
            start += "<score>".Length;
            int end = rankingXml.IndexOf("</score>", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                return false;
            }

            ReadOnlySpan<char> block = rankingXml.AsSpan(start, end - start);
            if (TryReadIntTag(block, "<id>", "</id>", out int id)
                && TryReadIntTag(block, "<clear>", "</clear>", out _)
                && TryReadIntTag(block, "<notes>", "</notes>", out _)
                && TryReadIntTag(block, "<combo>", "</combo>", out _)
                && TryReadIntTag(block, "<pg>", "</pg>", out int pg)
                && TryReadIntTag(block, "<gr>", "</gr>", out int gr)
                && TryReadIntTag(block, "<minbp>", "</minbp>", out _))
            {
                CountRow(id, pg, gr);
            }
            offset = end + "</score>".Length;
        }

        if (offset == 0)
        {
            // 属性付きのscoreなど、開始タグが完全一致しないXMLも従来どおり受け付けます。
            XDocument doc;
            try
            {
                doc = XDocument.Parse(rankingXml);
            }
            catch (XmlException)
            {
                return false;
            }
            foreach (XElement score in doc.Descendants("score"))
            {
                if (TryReadIntElement(score, "id", out int id)
                    && TryReadIntElement(score, "clear", out _)
                    && TryReadIntElement(score, "notes", out _)
                    && TryReadIntElement(score, "combo", out _)
                    && TryReadIntElement(score, "pg", out int pg)
                    && TryReadIntElement(score, "gr", out int gr)
                    && TryReadIntElement(score, "minbp", out _))
                {
                    CountRow(id, pg, gr);
                }
            }
        }

        if (playersNum == 0)
        {
            return false;
        }

        int rank = -1;
        if (playerBest is long best)
        {
            rank = 1;
            foreach ((long score, int frequency) in scoreFrequency)
            {
                if (score > best)
                {
                    rank += frequency;
                }
            }
        }

        string tail = rankingXml.TrimEnd('\0').Tail(33, 19);
        DateTime lastUpdate = TryParseLastUpdate(tail, out DateTime parsed) ? parsed : cacheLastWriteTime;
        ranking = new Lr2IrRanking(rank, playersNum, lastUpdate);
        return true;
    }

    /// <summary>LR2の末尾日時をOSのカルチャに依存せず読み取ります。</summary>
    internal static bool TryParseLastUpdate(string text, out DateTime lastUpdate)
    {
        return DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out lastUpdate);
    }

    private static bool TryReadIntTag(ReadOnlySpan<char> block, string open, string close, out int value)
    {
        value = 0;
        int start = block.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return false;
        }
        block = block[(start + open.Length)..];
        int end = block.IndexOf(close, StringComparison.OrdinalIgnoreCase);
        return end >= 0 && TryReadNonNegativeInt(block[..end], out value);
    }

    private static bool TryReadIntElement(XElement parent, string name, out int value)
    {
        return TryReadNonNegativeInt((parent.Element(name)?.Value).AsSpan(), out value);
    }

    private static bool TryReadNonNegativeInt(ReadOnlySpan<char> text, out int value)
    {
        return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
    }
}
