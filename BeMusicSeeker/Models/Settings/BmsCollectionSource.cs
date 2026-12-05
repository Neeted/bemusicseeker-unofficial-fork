using System;
using System.Collections.Generic;
using System.Linq;

namespace BeMusicSeeker.Models;

/// <summary>自動収集の収集元一つと、収集に使うかどうかを表します。配列の並びが優先順です。</summary>
/// <param name="Id">収集処理と設定保存で使う収集元の識別子。</param>
/// <param name="IsEnabled">収集時に問い合わせる場合は true。</param>
internal readonly record struct BmsCollectionSource(string Id, bool IsEnabled)
{
    /// <summary>収集元の設定キーがないときだけ使う初期値です。</summary>
    internal const string DefaultSetting = "GingerRush,-Konmai,Urls,BmsSearch,Lr2Ir";

    private static readonly string[] knownIds = ["GingerRush", "Konmai", "Urls", "BmsSearch", "Lr2Ir"];

    /// <summary>認識できる収集元を保存順に読み、指定のない収集元を無効のまま末尾に補います。</summary>
    internal static BmsCollectionSource[] Decode(string setting)
    {
        var sources = new List<BmsCollectionSource>(knownIds.Length);
        foreach (string token in setting.Split(','))
        {
            bool enabled = !token.StartsWith('-');
            string id = enabled ? token : token[1..];
            if (Array.IndexOf(knownIds, id) >= 0 && !sources.Any(source => source.Id == id))
            {
                sources.Add(new BmsCollectionSource(id, enabled));
            }
        }
        foreach (string id in knownIds)
        {
            if (!sources.Any(source => source.Id == id))
            {
                sources.Add(new BmsCollectionSource(id, false));
            }
        }
        return sources.ToArray();
    }

    /// <summary>無効行も含めて現在の優先順を一つの設定キーへ保存します。</summary>
    internal static string Encode(IEnumerable<BmsCollectionSource> sources)
        => string.Join(",", sources.Select(source => source.IsEnabled ? source.Id : "-" + source.Id));

    /// <summary>操作の開始時に有効な収集元だけを優先順に固定します。</summary>
    internal static IReadOnlyList<string> EnabledIds(string setting)
        => Array.AsReadOnly(Decode(setting).Where(source => source.IsEnabled).Select(source => source.Id).ToArray());
}
