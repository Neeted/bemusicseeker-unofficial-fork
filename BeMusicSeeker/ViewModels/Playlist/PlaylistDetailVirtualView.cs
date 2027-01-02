using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.ViewModels;

internal sealed class PlaylistDetailVirtualView : IList, IChartListViewMetadata, INotifyCollectionChanged, ICustomTableAutomationSource
{
    private ImmutableList<PlaylistDetailSourceRow> sourceRows;
    // 順序木は捕捉した比較キーを保ち、編集中の最新表示投影だけをこちらで置換します。
    // Position は作成時か最後の変更時の表示位置です。ほかの行の変更でずれるため、使う前に木の行と照合します。
    private readonly Dictionary<BMSTableEntry, (PlaylistDetailSourceRow Row, int Position)> entries;
    private readonly List<Action> notifications = [];
    private readonly Action<string> observeWork;
    private PlaylistRequestIdentity? currentIdentity;

    private readonly Dictionary<BMSTableEntry, PlaylistDetailRow> realizedRows = [];
    private readonly Dictionary<BMSTableEntry, (PlaylistDetailSourceRow Before, PlaylistDetailSourceRow After)> deferred = [];
    public event NotifyCollectionChangedEventHandler CollectionChanged;
    /// <summary>一配送の差分を反映する前に、選択識別の捕捉を要求します。</summary>
    public event EventHandler SelectionUpdateStarting;
    /// <summary>差分の公開後に、生存entryで選択を復元します。</summary>
    public event EventHandler SelectionUpdateCompleted;

    /// <summary>一配送の複数変更と公開通知を一組として、反映直前の選択を保持します。</summary>
    internal T PreserveSelection<T>(Func<T> update)
        => CustomTableSelectionUpdate.Run(() => SelectionUpdateStarting?.Invoke(this, EventArgs.Empty),
            update, () => SelectionUpdateCompleted?.Invoke(this, EventArgs.Empty));

    /// <summary>行を実体化せず、表示位置にある生存entryを識別として返します。</summary>
    public object GetSelectionIdentity(int index)
        => index >= 0 && index < Count ? sourceRows[index].Entry : null;

    /// <summary>entry索引が持つ位置を表示順と照合し、ずれていれば順序検索で現在位置を求めます。</summary>
    public int IndexOfSelectionIdentity(object identity)
        => currentIdentity.HasValue ? Locate(identity as BMSTableEntry) : -1;

    /// <summary>同じ表・選択範囲・folder・filter区分の再評価だけへ選択を引き継ぎます。</summary>
    public bool SharesSelectionIdentityScope(ICustomTableSelectionIdentitySource other)
        => other is PlaylistDetailVirtualView view
            && currentIdentity is PlaylistRequestIdentity before && view.currentIdentity is PlaylistRequestIdentity after
            && ReferenceEquals(before.Table, after.Table) && before.SelectionScope == after.SelectionScope
            && string.Equals(before.FolderName, after.FolderName, StringComparison.Ordinal) && before.FilterType == after.FilterType;

    /// <inheritdoc/>
    public CustomTableAutomationItem? GetAutomationItem(int index)
    {
        if (index < 0 || index >= Count) { return null; }
        PlaylistDetailSourceRow row = sourceRows[index];
        return new(row.Entry, "playlist-entry:" + CustomTableAutomationId.Part(
            (currentIdentity?.Table ?? row.Entry.parent)?.playlist_id?.ToString(System.Globalization.CultureInfo.InvariantCulture))
            + ":" + row.EntryOrder.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <inheritdoc/>
    public int IndexOfAutomationIdentity(object identity)
        => Locate(identity as BMSTableEntry);

    /// <inheritdoc/>
    public int FindAutomationItem(string automationId, int startAfterIndex)
    {
        if (startAfterIndex >= Count - 1) { return -1; }
        for (int index = Math.Max(-1, startAfterIndex) + 1; index < Count; index++)
        { if (string.Equals(GetAutomationItem(index)?.AutomationId, automationId, StringComparison.Ordinal)) { return index; } }
        return -1;
    }

    private readonly Dictionary<string, int> folderCounts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>初回・明示条件変更の評価済み順序を取り込み、順序の木・entry索引・フォルダ別件数を同時に作ります。局所更新では変更経路だけを共有します。</summary>
    internal PlaylistDetailVirtualView(
        IReadOnlyList<PlaylistDetailSourceRow> sourceRows,
        Action<string> observeWork = null, PlaylistRequestIdentity? identity = null)
    {
        this.observeWork = observeWork;
        currentIdentity = identity;
        IReadOnlyList<PlaylistDetailSourceRow> ordered = sourceRows ?? [];
        entries = new(ordered.Count);
        // 三つは互いに独立しているため同時に作る。不変木の列挙は配列より遅いため、どれも渡された一覧を読む。
        IndexedWork.Run(
            () => this.sourceRows = ordered.ToImmutableList(),
            () =>
            {
                for (int index = 0; index < ordered.Count; index++)
                {
                    entries.Add(ordered[index].Entry, (ordered[index], index));
                    observeWork?.Invoke("playlist_order_buffer");
                }
            },
            () =>
            {
                for (int index = 0; index < ordered.Count; index++) { ChangeFolderCount(ordered[index], 1); }
            });
    }

    public int Count => sourceRows.Count;

    public int RowCount => Count;

    public int DistinctFolderCount => folderCounts.Count;

    public int RealizedRowCount => realizedRows.Count;

    public bool IsReadOnly => true;

    public bool IsFixedSize => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public object this[int index]
    {
        get => GetOrCreate(index);
        set => throw new NotSupportedException();
    }

    public IEnumerator GetEnumerator()
    {
        for (int index = 0; index < Count; index++)
        {
            yield return GetOrCreate(index);
        }
    }

    public void DisposeRealizedRows()
    {
        foreach (PlaylistDetailRow row in realizedRows.Values)
        {
            if ((object)row is IDisposable disposable) { disposable.Dispose(); }
        }
        realizedRows.Clear();
    }

    /// <summary>対象行の入力と依存する所属・順序だけを更新し、他行の実体化と選択を保ちます。</summary>
    internal void ApplyChange(PlaylistDetailSourceRow before, PlaylistDetailSourceRow after,
        PlaylistRequestIdentity identity, bool deferPosition)
    {
        currentIdentity = identity;
        BMSTableEntry entry = after?.Entry ?? before.Entry;
        bool present = entries.TryGetValue(entry, out (PlaylistDetailSourceRow Row, int Position) placed);
        PlaylistDetailSourceRow ordered = placed.Row;
        realizedRows.TryGetValue(entry, out PlaylistDetailRow realized);
        if (after != null && realized != null)
        {
            realized.ApplySource(after, notify: false);
            notifications.Add(realized.PublishSourceChanged);
        }
        if (deferPosition)
        {
            deferred[entry] = (deferred.TryGetValue(entry, out (PlaylistDetailSourceRow Before, PlaylistDetailSourceRow After) prior) ? prior.Before : before, after);
            return;
        }
        bool matches = after != null && Matches(after, identity);
        bool positionChanged = ordered == null || after == null || !SameSortInput(ordered, after, identity);
        if (present && matches && !positionChanged)
        {
            if (ordered.Folder != after.Folder) { ChangeFolderCount(ordered, -1); ChangeFolderCount(after, 1); }
            // 同値キーのままなので木の経路だけを置換します。
            int position = Locate(entry);
            sourceRows = sourceRows.SetItem(position, after);
            entries[entry] = (after, position);
            observeWork?.Invoke("playlist_order_write");
            return;
        }
        if (!present && !matches) { return; }
        int index = Locate(entry);
        if (present)
        {
            ChangeFolderCount(ordered, -1);
            sourceRows = sourceRows.RemoveAt(index);
            entries.Remove(entry);
            observeWork?.Invoke("playlist_order_write");
        }
        if (!matches)
        {
            realizedRows.Remove(entry);
            QueueCollectionChange(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove,
                realized ?? Materialize(before), index));
            return;
        }
        int low = FindInsertion(after, identity);
        sourceRows = sourceRows.Insert(low, after);
        entries[entry] = (after, low);
        ChangeFolderCount(after, 1);
        observeWork?.Invoke("playlist_order_write");
        if (present)
        {
            if (low != index)
            { QueueCollectionChange(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Move, realized ?? GetOrCreate(low), low, index)); }
        }
        else { QueueCollectionChange(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, GetOrCreate(low), low)); }
    }

    /// <summary>一配送の対象通知だけを、管理状態の確定と lock 解放後に公開します。</summary>
    internal void PublishChanges()
    {
        Action[] pending = notifications.ToArray();
        foreach (Action _ in pending) { observeWork?.Invoke("playlist_notification_buffer"); }
        notifications.Clear();
        foreach (Action notification in pending) { notification(); }
    }

    private void QueueCollectionChange(NotifyCollectionChangedEventArgs args)
        => notifications.Add(() => CollectionChanged?.Invoke(this, args));

    /// <summary>
    /// 表示中の項目の位置を返し、なければ -1 を返します。UI Automation は行集合の交換のたびに取得済みの行の位置を繰り返し照会するため、
    /// 控えた位置を先に照合し、ずれていたときだけ並び順で探します。UI以外のスレッドからも照会するため、見つけた位置は書き戻しません。
    /// </summary>
    private int Locate(BMSTableEntry entry)
    {
        if (entry == null || !entries.TryGetValue(entry, out (PlaylistDetailSourceRow Row, int Position) placed)) { return -1; }
        int index = placed.Position;
        ImmutableList<PlaylistDetailSourceRow> rows = sourceRows;
        if (index < rows.Count && ReferenceEquals(rows[index].Entry, entry)) { return index; }
        // 位置がずれるのは ApplyChange の後だけで、そのとき並びの条件は必ず決まっている。
        index = FindInsertion(placed.Row, currentIdentity.Value);
        if (index >= sourceRows.Count || !ReferenceEquals(sourceRows[index].Entry, entry))
        { throw new InvalidOperationException("The playlist view lost its captured entry order."); }
        return index;
    }

    private int FindInsertion(PlaylistDetailSourceRow row, PlaylistRequestIdentity identity)
    {
        int low = 0, high = sourceRows.Count;
        while (low < high)
        {
            observeWork?.Invoke("playlist_order_access");
            int middle = low + (high - low) / 2;
            observeWork?.Invoke("playlist_order_comparison");
            if (PlaylistDetailSortEngine.Compare(sourceRows[middle], row, identity) < 0) { low = middle + 1; }
            else { high = middle; }
        }
        return low;
    }

    /// <summary>セル編集中に集約した行だけを、編集終了後に再配置します。</summary>
    internal void FlushDeferred(PlaylistRequestIdentity identity)
    {
        (PlaylistDetailSourceRow Before, PlaylistDetailSourceRow After)[] changes = deferred.Values.ToArray();
        deferred.Clear();
        foreach ((PlaylistDetailSourceRow Before, PlaylistDetailSourceRow After) change in changes) { ApplyChange(change.Before, change.After, identity, deferPosition: false); }
    }

    private static bool SameSortInput(PlaylistDetailSourceRow before, PlaylistDetailSourceRow after, PlaylistRequestIdentity identity)
        => PlaylistDetailSortEngine.HaveSameSortInput(before, after, identity);

    /// <summary>差分行が確定済みの所持・検索・共通モード条件に一致するかを返します。</summary>
    internal static bool Matches(PlaylistDetailSourceRow row, PlaylistRequestIdentity identity)
    {
        if (identity.FilterType == PlaylistDetailFilter.PlaylistNotOwnedFilterSelected && row.IsOwned) { return false; }
        if (!string.IsNullOrWhiteSpace(identity.KeywordFilter)
            && !GridKeywordSearchQuery.Parse(identity.KeywordFilter).MatchesPlaylistDetail(row)) { return false; }
        return identity.ModeFilter.Matches(row.mode);
    }

    private void ChangeFolderCount(PlaylistDetailSourceRow row, int delta)
    {
        if (string.IsNullOrWhiteSpace(row.Folder)) { return; }
        string folder = row.Folder;
        folderCounts.TryGetValue(folder, out int count);
        if (count + delta == 0) { folderCounts.Remove(folder); }
        else { folderCounts[folder] = count + delta; }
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
        return IndexOf(value) >= 0;
    }

    public int IndexOf(object value)
    {
        if (value == null)
        {
            return -1;
        }
        if (value is not PlaylistDetailRow row || !realizedRows.TryGetValue(row.Entry, out PlaylistDetailRow realized)
            || !ReferenceEquals(realized, row)) { return -1; }
        return Locate(row.Entry);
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
        for (int offset = 0; offset < Count; offset++)
        {
            array.SetValue(GetOrCreate(offset), index + offset);
        }
    }

    private PlaylistDetailRow GetOrCreate(int index)
    {
        if (index < 0 || index >= sourceRows.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        PlaylistDetailSourceRow sourceRow = sourceRows[index];
        realizedRows.TryGetValue(sourceRow.Entry, out PlaylistDetailRow realized);
        if (realized != null)
        {
            return realized;
        }
        if (sourceRow == null)
        {
            return null;
        }
        realized = Materialize(deferred.TryGetValue(sourceRow.Entry, out (PlaylistDetailSourceRow Before, PlaylistDetailSourceRow After) change) ? change.After ?? sourceRow : sourceRow);
        realizedRows[sourceRow.Entry] = realized;
        return realized;
    }

    private PlaylistDetailRow Materialize(PlaylistDetailSourceRow source)
    {
        observeWork?.Invoke("playlist_detail_materialized");
        return source.CreateViewRow();
    }
}
