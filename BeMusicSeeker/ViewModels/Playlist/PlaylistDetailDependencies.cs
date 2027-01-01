using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.ViewModels;

/// <summary>現在の選択範囲だけの entry・lookup・token 依存です。列値の別正本を保持しません。</summary>
internal sealed class PlaylistDetailDependencies
{
    private readonly Action<string> observeWork;
    private bool indexed;
    private readonly Dictionary<BMSTableEntry, int> positions = [];
    private readonly HashSet<BMSTableEntry> entryChartInfoDependencies = [];
    private readonly Dictionary<OwnedChartToken, DependentEntries> tokens = [];
    private readonly Dictionary<PlaylistEntryLookupKey, DependentEntries> lookups = new(CatalogReadSnapshot.LookupKeyComparer);
    private readonly Dictionary<string, DependentEntries> md5s = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DependentEntries> sha256s = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>所属列へ依存の索引を接続します。非表示行も含めます。</summary>
    /// <param name="rows">索引の対象であり、局所更新で書き換える行の一覧。</param>
    /// <param name="observeWork">索引への登録を観測する任意の通知先。</param>
    /// <param name="deferIndex">
    /// true なら、索引を最初に照会・更新するときまで作りません。処理中に変更が届かなければ索引を使わない、並べ替え・絞込み用の複製だけに指定します。
    /// 表示中になる元集合は、UIスレッドでの最初の配送が全行の登録を負わないよう、false のまま先に作ります。
    /// </param>
    internal PlaylistDetailDependencies(List<PlaylistDetailSourceRow> rows, Action<string> observeWork = null, bool deferIndex = false)
    {
        this.observeWork = observeWork;
        Rows = rows;
        if (!deferIndex) { EnsureIndexed(); }
    }

    /// <summary>未作成なら、現在の行から索引を一度だけ作ります。索引の照会と行の変更の前に、詳細の構築状態の排他の下で呼びます。</summary>
    private void EnsureIndexed()
    {
        if (indexed) { return; }
        positions.EnsureCapacity(Rows.Count);
        tokens.EnsureCapacity(Rows.Count);
        lookups.EnsureCapacity(Rows.Count);
        md5s.EnsureCapacity(Rows.Count);
        sha256s.EnsureCapacity(Rows.Count);
        if (Rows.Count >= IndexedWork.ParallelThreshold)
        {
            // 索引は互いに独立しているため、索引ごとに全行を登録する。一つの辞書へ書くスレッドは常に一つに限る。
            IndexedWork.Run(
                () => ForEachRow((row, index) =>
                {
                    observeWork?.Invoke("playlist_dependency_index_entry");
                    observeWork?.Invoke("playlist_dependency_index_write");
                    IndexEntry(row, index);
                }),
                () => ForEachRow((row, _) => IndexToken(row)),
                () => ForEachRow((row, _) => IndexLookup(row)),
                () => ForEachRow((row, _) => AddHashes(md5s, row.hash, row.EntryValue.Md5, row.Entry)),
                () => ForEachRow((row, _) => AddHashes(sha256s, row.sha256, row.EntryValue.Sha256, row.Entry)));
        }
        else
        {
            for (int index = 0; index < Rows.Count; index++)
            {
                observeWork?.Invoke("playlist_dependency_index_entry");
                Index(Rows[index], index);
            }
        }
        // 途中で失敗した索引を完成扱いにしません。再実行は同じ登録を上書きするだけです。
        indexed = true;
    }

    private void ForEachRow(Action<PlaylistDetailSourceRow, int> register)
    {
        for (int index = 0; index < Rows.Count; index++) { register(Rows[index], index); }
    }

    internal List<PlaylistDetailSourceRow> Rows { get; }
    /// <summary>この元集合だけの参照bucketと実適用済み位置です。</summary>
    internal ChartListReferenceInput ReferenceInput;
    /// <summary>
    /// この元集合の行の本体候補の判定が照らした索引（反映済みの索引）への参照です。未構築は null です。
    /// 版の番号や履歴は持たず、画面へ配送済みの索引と参照が異なるときだけ照合します。詳細の構築状態の排他（DetailBuildState.SyncRoot）の下でだけ更新します。
    /// </summary>
    internal CatalogBaseCandidateIndex ReconciledBaseCandidateIndex;
    /// <summary>構築中・採用待ちに受信した、境界を保つ参照確定です。適用後に除去します。</summary>
    internal readonly List<PlaylistReferenceCommitReceipt> ReferenceCommits = [];
    /// <summary>未配送の捕捉位置を待つ一つの元receiptと投影です。索引や履歴の正本にはしません。</summary>
    internal readonly Dictionary<object, PlaylistPendingReferenceProjection> PendingReferenceProjections = [];
    /// <summary>新依存の挿入完了まで先取りしないscore範囲です。</summary>
    internal readonly List<ScoreSnapshotChange> PendingScores = [];
    /// <summary>新依存の挿入後に評価する詳細のMD5対象です。</summary>
    internal readonly HashSet<string> PendingDetailMd5s = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>新依存の挿入後に評価する詳細のSHA-256対象です。</summary>
    internal readonly HashSet<string> PendingDetailSha256s = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>詳細投影の短命保留を他の元receiptから識別します。</summary>
    internal readonly object DetailProjectionKey = new();

    /// <summary>捕捉済み参照入力に属するhash依存だけを調べます。</summary>
    internal bool IncludesReferenceKey(PlaylistEntryLookupKey key)
    {
        if (!key.HasValue) { return false; }
        EnsureIndexed();
        return key.Kind == PlaylistEntryLookupKeyKind.Md5 ? md5s.ContainsKey(key.Hash) : sha256s.ContainsKey(key.Hash);
    }

    /// <summary>変更した参照keyに依存する非表示行も含めて集めます。</summary>
    internal void AddReferenceDependents(PlaylistEntryLookupKey key, HashSet<BMSTableEntry> target)
        => AddDetailDependents(key.Kind == PlaylistEntryLookupKeyKind.Md5 ? [key.Hash] : [],
            key.Kind == PlaylistEntryLookupKeyKind.Sha256 ? [key.Hash] : [], target);
    internal bool TryGet(BMSTableEntry entry, out PlaylistDetailSourceRow row)
    {
        EnsureIndexed();
        row = positions.TryGetValue(entry, out int index) ? Rows[index] : null;
        return row != null;
    }

    /// <summary>未所持詳細に依存する行だけを捕捉し、全 source の検査を避けます。</summary>
    internal IEnumerable<PlaylistDetailSourceRow> EntryChartInfoRows()
    {
        EnsureIndexed();
        foreach (BMSTableEntry entry in new List<BMSTableEntry>(entryChartInfoDependencies))
        {
            if (TryGet(entry, out PlaylistDetailSourceRow row)) { yield return row; }
        }
    }

    internal void AddTokenDependents(OwnedChartToken token, HashSet<BMSTableEntry> target)
    {
        if (token == null) { return; }
        EnsureIndexed();
        if (tokens.TryGetValue(token, out DependentEntries entries)) { entries.AddTo(target); }
    }

    internal void AddLookupDependents(PlaylistEntryLookupKey key, HashSet<BMSTableEntry> target)
    {
        if (!key.HasValue) { return; }
        EnsureIndexed();
        if (lookups.TryGetValue(key, out DependentEntries entries)) { entries.AddTo(target); }
    }

    /// <summary>変更した詳細・成績・参照のハッシュに依存する行を集めます。採用の準備は変更がなくても空の集合で呼ぶため、空の照会では索引を作りません。</summary>
    internal void AddDetailDependents(IEnumerable<string> md5Keys, IEnumerable<string> sha256Keys, HashSet<BMSTableEntry> target)
    {
        AddHashDependents(md5s, md5Keys, target);
        AddHashDependents(sha256s, sha256Keys, target);
    }

    private void AddHashDependents(Dictionary<string, DependentEntries> index, IEnumerable<string> keys, HashSet<BMSTableEntry> target)
    {
        foreach (string key in keys ?? [])
        {
            if (string.IsNullOrWhiteSpace(key)) { continue; }
            EnsureIndexed();
            if (index.TryGetValue(key, out DependentEntries entries)) { entries.AddTo(target); }
        }
    }

    /// <summary>変更対象の投影と逆引きだけを置換します。参照入力の解放は共通投影の全変更後に行います。</summary>
    internal void Replace(PlaylistDetailSourceRow row)
    {
        EnsureIndexed();
        if (!positions.TryGetValue(row.Entry, out int index)) { Add(row); return; }
        PlaylistDetailSourceRow previous = Rows[index];
        RemoveDependencies(previous);
        Rows[index] = row;
        Index(row, index);
    }

    internal void Add(PlaylistDetailSourceRow row)
    {
        EnsureIndexed();
        Rows.Add(row);
        Index(row, Rows.Count - 1);
    }

    /// <summary>対象を除去し、格納末尾の一件だけを移して位置辞書を更新します。表示順はEntryOrderが担当し、参照入力の解放は共通投影の全変更後に行います。</summary>
    internal void Remove(BMSTableEntry entry)
    {
        EnsureIndexed();
        if (!positions.Remove(entry, out int index)) { return; }
        PlaylistDetailSourceRow previous = Rows[index];
        RemoveDependencies(previous);
        int last = Rows.Count - 1;
        if (index != last)
        {
            // source の格納位置は表示順ではありません。確定 EntryOrder でのみ表示順を決めます。
            Rows[index] = Rows[last];
            positions[Rows[index].Entry] = index;
            observeWork?.Invoke("playlist_dependency_position_write");
        }
        Rows.RemoveAt(last);
    }

    /// <summary>全変更適用後、変更前の影響行に由来するkeyのうち最後の依存を失ったものだけを解放します。同じ投影内の移動で一時的に依存がなくなっても入力を失わず、旧不変入力を保ちます。</summary>
    internal void PruneReferenceInput(IEnumerable<PlaylistDetailSourceRow> previousRows)
    {
        IEnumerable<PlaylistEntryLookupKey> keys = previousRows.Where(previous => previous != null)
            .SelectMany(previous => new PlaylistEntryLookupKey[]
            {
                new(PlaylistEntryLookupKeyKind.Md5, previous.hash), new(PlaylistEntryLookupKeyKind.Md5, previous.EntryValue.Md5),
                new(PlaylistEntryLookupKeyKind.Sha256, previous.sha256), new(PlaylistEntryLookupKeyKind.Sha256, previous.EntryValue.Sha256)
            });
        ReferenceInput = ReferenceInput?.RemoveDependencies(keys.Where(key => key.HasValue && !IncludesReferenceKey(key)));
    }

    private void Index(PlaylistDetailSourceRow row, int index)
    {
        observeWork?.Invoke("playlist_dependency_index_write");
        IndexEntry(row, index);
        IndexToken(row);
        IndexLookup(row);
        AddHashes(md5s, row.hash, row.EntryValue.Md5, row.Entry);
        AddHashes(sha256s, row.sha256, row.EntryValue.Sha256, row.Entry);
    }

    private void IndexEntry(PlaylistDetailSourceRow row, int index)
    {
        positions[row.Entry] = index;
        if (row.HasEntryChartInfoDependency) { entryChartInfoDependencies.Add(row.Entry); }
    }

    private void IndexToken(PlaylistDetailSourceRow row)
    {
        if (row.OwnedCurrent?.Token != null) { Add(tokens, row.OwnedCurrent.Token, row.Entry); }
    }

    private void IndexLookup(PlaylistDetailSourceRow row)
    {
        if (row.LookupKey.HasValue) { Add(lookups, row.LookupKey, row.Entry); }
    }

    private void RemoveDependencies(PlaylistDetailSourceRow row)
    {
        entryChartInfoDependencies.Remove(row.Entry);
        if (row.OwnedCurrent?.Token != null) { Remove(tokens, row.OwnedCurrent.Token, row.Entry); }
        if (row.LookupKey.HasValue) { Remove(lookups, row.LookupKey, row.Entry); }
        RemoveHashes(md5s, row.hash, row.EntryValue.Md5, row.Entry);
        RemoveHashes(sha256s, row.sha256, row.EntryValue.Sha256, row.Entry);
    }

    /// <summary>譜面側とentry側のハッシュを登録します。所持行では通常同じ値なので、索引と同じ比較で等しければ一度だけ登録します。</summary>
    private static void AddHashes(Dictionary<string, DependentEntries> index, string chartHash, string entryHash, BMSTableEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(chartHash)) { Add(index, chartHash, entry); }
        if (!string.IsNullOrWhiteSpace(entryHash) && !StringComparer.OrdinalIgnoreCase.Equals(chartHash, entryHash)) { Add(index, entryHash, entry); }
    }

    private static void RemoveHashes(Dictionary<string, DependentEntries> index, string chartHash, string entryHash, BMSTableEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(chartHash)) { Remove(index, chartHash, entry); }
        if (!string.IsNullOrWhiteSpace(entryHash) && !StringComparer.OrdinalIgnoreCase.Equals(chartHash, entryHash)) { Remove(index, entryHash, entry); }
    }

    private static void Add<TKey>(Dictionary<TKey, DependentEntries> index, TKey key, BMSTableEntry entry)
    {
        CollectionsMarshal.GetValueRefOrAddDefault(index, key, out _).Add(entry);
    }

    private static void Remove<TKey>(Dictionary<TKey, DependentEntries> index, TKey key, BMSTableEntry entry)
    {
        ref DependentEntries entries = ref CollectionsMarshal.GetValueRefOrNullRef(index, key);
        if (!Unsafe.IsNullRef(ref entries) && entries.Remove(entry)) { index.Remove(key); }
    }

    /// <summary>
    /// 一つのキーに依存する行です。ほとんどのキーは一行だけに対応するため、一行なら直接持ち、二行目から集合を作ります。
    /// 値型なので、変更は索引の中の要素への参照を通して行います。
    /// </summary>
    private struct DependentEntries
    {
        private BMSTableEntry single;
        private HashSet<BMSTableEntry> many;

        /// <summary>行を加えます。同じ行の再登録は一件のままです。</summary>
        internal void Add(BMSTableEntry entry)
        {
            if (many != null) { many.Add(entry); }
            else if (single == null || ReferenceEquals(single, entry)) { single = entry; }
            else { many = [single, entry]; single = null; }
        }

        /// <summary>行を除き、依存する行がなくなったかを返します。登録のない行では何も変えません。</summary>
        internal bool Remove(BMSTableEntry entry)
        {
            if (many != null) { return many.Remove(entry) && many.Count == 0; }
            if (!ReferenceEquals(single, entry)) { return false; }
            single = null;
            return true;
        }

        /// <summary>依存する行を集計先へ加えます。</summary>
        internal readonly void AddTo(HashSet<BMSTableEntry> target)
        {
            if (many != null) { target.UnionWith(many); }
            else if (single != null) { target.Add(single); }
        }
    }
}
