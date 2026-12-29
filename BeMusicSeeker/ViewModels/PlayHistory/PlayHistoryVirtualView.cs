using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.ViewModels;

/// <summary>選択を引き継ぐ履歴記録の値です。同じ履歴IDが別の記録を指すようになった場合を、時刻と元ハッシュで区別します。</summary>
internal readonly record struct PlayHistoryRowIdentity(
    PlayHistoryProvider Provider, string SourcePath, long HistoryId, long PlayedAtUnix, string RawHash)
{
    /// <summary>表示行が持つ取得元と記録の値から作ります。</summary>
    internal static PlayHistoryRowIdentity From(PlayHistoryRow row)
        => new(row.Provider, row.SourcePath, row.HistoryId, row.PlayedAtUnix, row.RawHash);
}

/// <summary>採用した履歴行の表示順と、選択・UI Automationの識別を一つの不変viewで提供します。</summary>
internal sealed class PlayHistoryVirtualView : IList, IChartListViewMetadata, ICustomTableAutomationSource
{
    private IReadOnlyList<PlayHistoryRow> rows;

    private readonly int distinctFolderCount;
    private readonly PlayHistoryPeriodRequest period;
    private readonly long viewActivation;
    private Dictionary<PlayHistoryRowIdentity, int> selectionIndexes;
    private Dictionary<object, int> automationIndexes;

    /// <summary>表示行と、選択を持ち越せる範囲である期間・表示の有効化番号を捕捉します。期間がなければ他の一覧へ選択を持ち越しません。</summary>
    internal PlayHistoryVirtualView(IReadOnlyList<PlayHistoryRow> rows, int distinctFolderCount = -1,
        PlayHistoryPeriodRequest period = null, long viewActivation = 0L)
    {
        this.rows = rows ?? [];
        this.distinctFolderCount = distinctFolderCount;
        this.period = period;
        this.viewActivation = viewActivation;
    }

    // 不変viewなので、選択更新通知は差分ではなく既存のview交換終端が担います。
    public event EventHandler SelectionUpdateStarting { add { } remove { } }
    public event EventHandler SelectionUpdateCompleted { add { } remove { } }

    /// <summary>同じ譜面の別プレイを区別し、再取得で記録のobjectが替わっても一致する値を返します。</summary>
    public object GetSelectionIdentity(int index) => index >= 0 && index < rows.Count
        ? PlayHistoryRowIdentity.From(rows[index]) : null;

    /// <summary>残っている同じプレイだけを復元し、消失した行を旧添字へ移しません。</summary>
    public int IndexOfSelectionIdentity(object identity)
    {
        if (identity is not PlayHistoryRowIdentity key) { return -1; }
        if (selectionIndexes == null)
        {
            // 全選択の復元でも全件走査を選択行ごとに繰り返さず、view寿命内で索引を一度だけ作ります。
            selectionIndexes = new Dictionary<PlayHistoryRowIdentity, int>(rows.Count);
            for (int index = 0; index < rows.Count; index++)
            { selectionIndexes.TryAdd(PlayHistoryRowIdentity.From(rows[index]), index); }
        }
        return selectionIndexes.TryGetValue(key, out int position) ? position : -1;
    }

    /// <summary>取得組・表示対象・検索によらず、履歴を離れていない間の同じ期間だけを選択識別の文脈として共有します。</summary>
    public bool SharesSelectionIdentityScope(ICustomTableSelectionIdentitySource other)
        => period != null && other is PlayHistoryVirtualView after
            && viewActivation == after.viewActivation
            && PlayHistoryWorkflowOwner.IsSamePeriod(period, after.period);

    /// <inheritdoc/>
    public CustomTableAutomationItem? GetAutomationItem(int index)
    {
        if (index < 0 || index >= Count) { return null; }
        PlayHistoryRow row = rows[index];
        object identity = row.RawIdentity;
        return identity == null ? null : new(identity, "history:" + row.Provider + ":"
            + CustomTableAutomationId.Part(row.SourcePath) + ":" + row.SourceKey);
    }

    /// <summary>取得時の記録参照で照合します。再取得した同じ値の記録へ、旧い対象の寿命を引き継ぎません。</summary>
    public int IndexOfAutomationIdentity(object identity)
    {
        if (identity == null) { return -1; }
        if (automationIndexes == null)
        {
            automationIndexes = new Dictionary<object, int>(rows.Count, ReferenceEqualityComparer.Instance);
            for (int index = 0; index < rows.Count; index++)
            { automationIndexes.TryAdd(rows[index].RawIdentity, index); }
        }
        return automationIndexes.TryGetValue(identity, out int position) ? position : -1;
    }

    /// <inheritdoc/>
    public int FindAutomationItem(string automationId, int startAfterIndex)
    {
        if (startAfterIndex >= Count - 1) { return -1; }
        for (int index = Math.Max(-1, startAfterIndex) + 1; index < Count; index++)
        { if (string.Equals(GetAutomationItem(index)?.AutomationId, automationId, StringComparison.Ordinal)) { return index; } }
        return -1;
    }

    public int Count => rows.Count;

    public int RowCount => Count;

    public int DistinctFolderCount => distinctFolderCount;

    public int RealizedRowCount => Count;

    public bool IsReadOnly => true;

    public bool IsFixedSize => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public object this[int index]
    {
        get
        {
            if (index < 0 || index >= rows.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            return rows[index];
        }
        set => throw new NotSupportedException();
    }

    public IEnumerator GetEnumerator()
    {
        return rows.GetEnumerator();
    }

    /// <summary>退役したviewの行・索引を解放します。このviewを再表示には使いません。</summary>
    public void DisposeRealizedRows()
    {
        rows = [];
        selectionIndexes = null;
        automationIndexes = null;
    }

    public int Add(object value)
    {
        throw new NotSupportedException();
    }

    public void Clear()
    {
        throw new NotSupportedException();
    }

    public bool Contains(object value)
    {
        return rows.Contains(value);
    }

    public int IndexOf(object value)
    {
        if (value is not PlayHistoryRow row)
        {
            return -1;
        }
        for (int index = 0; index < rows.Count; index++)
        {
            if (ReferenceEquals(rows[index], row))
            {
                return index;
            }
        }
        return -1;
    }

    public void Insert(int index, object value)
    {
        throw new NotSupportedException();
    }

    public void Remove(object value)
    {
        throw new NotSupportedException();
    }

    public void RemoveAt(int index)
    {
        throw new NotSupportedException();
    }

    public void CopyTo(Array array, int index)
    {
        if (array == null)
        {
            throw new ArgumentNullException(nameof(array));
        }
        for (int offset = 0; offset < rows.Count; offset++)
        {
            array.SetValue(rows[offset], index + offset);
        }
    }
}
