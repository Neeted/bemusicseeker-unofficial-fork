using System;
using System.Collections.Generic;
using System.Linq;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>現在の選択範囲だけの entry・lookup・token 依存です。列値の別正本を保持しません。</summary>
internal sealed class PlaylistDetailDependencies
{
    private readonly Action<string> observeWork;
    private readonly Dictionary<BMSTableEntry, int> positions;
    private readonly HashSet<BMSTableEntry> entryChartInfoDependencies = [];
    private readonly Dictionary<OwnedChartToken, HashSet<BMSTableEntry>> tokens = [];
    private readonly Dictionary<PlaylistEntryLookupKey, HashSet<BMSTableEntry>> lookups = new(CatalogReadSnapshot.LookupKeyComparer);
    private readonly Dictionary<string, HashSet<BMSTableEntry>> md5s = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<BMSTableEntry>> sha256s = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>初回構築した所属列と依存を一度接続します。非表示行も含めます。</summary>
    internal PlaylistDetailDependencies(List<PlaylistDetailSourceRow> rows, Action<string> observeWork = null)
    {
        this.observeWork = observeWork;
        Rows = rows;
        positions = new(rows.Count);
        for (int index = 0; index < rows.Count; index++)
        {
            observeWork?.Invoke("playlist_dependency_index_entry");
            Index(rows[index], index);
        }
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
        => key.HasValue && (key.Kind == PlaylistEntryLookupKeyKind.Md5 ? md5s.ContainsKey(key.Hash) : sha256s.ContainsKey(key.Hash));

    /// <summary>変更した参照keyに依存する非表示行も含めて集めます。</summary>
    internal void AddReferenceDependents(PlaylistEntryLookupKey key, HashSet<BMSTableEntry> target)
        => AddDetailDependents(key.Kind == PlaylistEntryLookupKeyKind.Md5 ? [key.Hash] : [],
            key.Kind == PlaylistEntryLookupKeyKind.Sha256 ? [key.Hash] : [], target);
    internal bool TryGet(BMSTableEntry entry, out PlaylistDetailSourceRow row)
    {
        row = positions.TryGetValue(entry, out int index) ? Rows[index] : null;
        return row != null;
    }

    /// <summary>未所持詳細に依存する行だけを捕捉し、全 source の検査を避けます。</summary>
    internal IEnumerable<PlaylistDetailSourceRow> EntryChartInfoRows()
    {
        foreach (BMSTableEntry entry in new List<BMSTableEntry>(entryChartInfoDependencies))
        {
            if (TryGet(entry, out PlaylistDetailSourceRow row)) { yield return row; }
        }
    }

    internal void AddTokenDependents(OwnedChartToken token, HashSet<BMSTableEntry> target)
    {
        if (token != null && tokens.TryGetValue(token, out HashSet<BMSTableEntry> entries)) { target.UnionWith(entries); }
    }

    internal void AddLookupDependents(PlaylistEntryLookupKey key, HashSet<BMSTableEntry> target)
    {
        if (key.HasValue && lookups.TryGetValue(key, out HashSet<BMSTableEntry> entries)) { target.UnionWith(entries); }
    }

    internal void AddDetailDependents(IEnumerable<string> md5Keys, IEnumerable<string> sha256Keys, HashSet<BMSTableEntry> target)
    {
        foreach (string key in md5Keys ?? []) { if (key != null && md5s.TryGetValue(key, out HashSet<BMSTableEntry> entries)) { target.UnionWith(entries); } }
        foreach (string key in sha256Keys ?? []) { if (key != null && sha256s.TryGetValue(key, out HashSet<BMSTableEntry> entries)) { target.UnionWith(entries); } }
    }

    /// <summary>変更対象の投影と逆引きだけを置換します。参照入力の解放は共通投影の全変更後に行います。</summary>
    internal void Replace(PlaylistDetailSourceRow row)
    {
        if (!positions.TryGetValue(row.Entry, out int index)) { Add(row); return; }
        PlaylistDetailSourceRow previous = Rows[index];
        RemoveDependencies(previous);
        Rows[index] = row;
        Index(row, index);
    }

    internal void Add(PlaylistDetailSourceRow row) { Rows.Add(row); Index(row, Rows.Count - 1); }
    /// <summary>対象を除去し、格納末尾の一件だけを移して位置辞書を更新します。表示順はEntryOrderが担当し、参照入力の解放は共通投影の全変更後に行います。</summary>
    internal void Remove(BMSTableEntry entry)
    {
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
        positions[row.Entry] = index;
        if (row.HasEntryChartInfoDependency) { entryChartInfoDependencies.Add(row.Entry); }
        if (row.OwnedCurrent?.Token != null) { Add(tokens, row.OwnedCurrent.Token, row.Entry); }
        if (row.LookupKey.HasValue) { Add(lookups, row.LookupKey, row.Entry); }
        AddHashes(md5s, row.hash, row.EntryValue.Md5, row.Entry);
        AddHashes(sha256s, row.sha256, row.EntryValue.Sha256, row.Entry);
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
    private static void AddHashes(Dictionary<string, HashSet<BMSTableEntry>> index, string chartHash, string entryHash, BMSTableEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(chartHash)) { Add(index, chartHash, entry); }
        if (!string.IsNullOrWhiteSpace(entryHash) && !StringComparer.OrdinalIgnoreCase.Equals(chartHash, entryHash)) { Add(index, entryHash, entry); }
    }

    private static void RemoveHashes(Dictionary<string, HashSet<BMSTableEntry>> index, string chartHash, string entryHash, BMSTableEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(chartHash)) { Remove(index, chartHash, entry); }
        if (!string.IsNullOrWhiteSpace(entryHash) && !StringComparer.OrdinalIgnoreCase.Equals(chartHash, entryHash)) { Remove(index, entryHash, entry); }
    }

    private static void Add<TKey>(Dictionary<TKey, HashSet<BMSTableEntry>> index, TKey key, BMSTableEntry entry)
    {
        if (!index.TryGetValue(key, out HashSet<BMSTableEntry> entries)) { index.Add(key, entries = []); }
        entries.Add(entry);
    }

    private static void Remove<TKey>(Dictionary<TKey, HashSet<BMSTableEntry>> index, TKey key, BMSTableEntry entry)
    {
        if (index.TryGetValue(key, out HashSet<BMSTableEntry> entries) && entries.Remove(entry) && entries.Count == 0) { index.Remove(key); }
    }
}
