using System;
using System.Collections.Generic;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

/// <summary>通常一覧の一行について、表示順の構築と局所更新に使う値を捕捉した不変の組です。</summary>
internal sealed record NormalLibraryOrderEntry(OwnedChartToken Token, ChartListCapturedSortKey Key, string Folder);

/// <summary>
/// 一つの元集合と並べ替え列から捕捉した、基準位置順の不変な行の組です。昇順と降順の一覧で共有します。
/// 各一覧は写しへ差分を適用し、この組を変更しません。元集合の入力が交換された後や、列の値の世代が進んだ後は再利用できません。
/// </summary>
internal sealed class NormalLibraryOrderEntries
{
    private readonly NormalLibraryOrderEntry[] entries;
    private readonly Lazy<Dictionary<OwnedChartToken, NormalLibraryOrderEntry>> unfilteredByToken;

    /// <summary>列のキー・題名・フォルダを、元集合の一巡で一度だけ捕捉します。</summary>
    internal NormalLibraryOrderEntries(NormalLibrarySourceRows source, string columnName)
    {
        Source = source;
        ColumnName = columnName;
        ChartListSourceRow[] rows = source.GetOrderedRows();
        Func<ChartListSourceRow, ChartListCapturedSortKey> captureKey = ChartListOrder.CreateKeyCapture(columnName);
        entries = new NormalLibraryOrderEntry[rows.Length];
        for (int index = 0; index < entries.Length; index++)
        {
            ChartListSourceRow row = rows[index];
            entries[index] = new(row.Token, captureKey(row), row.Folder);
        }
        source.ObserveWork("order_key", entries.Length);
        // 絞込み中の一覧は使わないため、絞込みのない一覧が最初に必要としたときに作ります。
        unfilteredByToken = new(() => CreateTokenIndex(entries));
    }

    /// <summary>捕捉した元集合の入力です。</summary>
    internal NormalLibrarySourceRows Source { get; }

    /// <summary>捕捉した並べ替え列です。</summary>
    internal string ColumnName { get; }

    /// <summary>元集合の行数です。</summary>
    internal int Count => entries.Length;

    /// <summary>基準位置の行を返します。</summary>
    internal NormalLibraryOrderEntry this[int sourceIndex] => entries[sourceIndex];

    /// <summary>一覧が所有して変更できる、表示行の逆引きを作ります。全行を表示する場合は共有分を複製します。</summary>
    internal Dictionary<OwnedChartToken, NormalLibraryOrderEntry> CreateOwnedTokenIndex(NormalLibraryOrderEntry[] visible)
        => visible.Length == entries.Length ? new(unfilteredByToken.Value) : CreateTokenIndex(visible);

    /// <summary>渡された行だけから逆引きを作ります。</summary>
    internal static Dictionary<OwnedChartToken, NormalLibraryOrderEntry> CreateTokenIndex(NormalLibraryOrderEntry[] rows)
    {
        var byToken = new Dictionary<OwnedChartToken, NormalLibraryOrderEntry>(rows.Length);
        foreach (NormalLibraryOrderEntry entry in rows) { byToken.Add(entry.Token, entry); }
        return byToken;
    }
}
