using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>
/// 元集合が必要とする参照bucketと反映済み位置を保持します。可変索引を行getterから読みません。
/// 初回に捕捉した値は変更せずに共有し、その後の差分だけを構造共有する辞書へ重ねます。差分の適用は捕捉済みの全キーを複製しません。
/// </summary>
internal sealed class ChartListReferenceInput
{
    private static readonly ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> NoChanges
        = ImmutableDictionary.Create<PlaylistEntryLookupKey, PlaylistReferenceDisplay>(CatalogReadSnapshot.LookupKeyComparer);

    // 初回に捕捉した値。作成後は変更せず、派生した入力と共有する。解放したキーの値も、元集合の入力が替わるまで残る。
    private IReadOnlyDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> captured;
    // 捕捉後の差分。捕捉した値より優先し、null は捕捉した値の消失を表す。
    private readonly ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> changes = NoChanges;
    /// <summary>初回投影の開始前に要求を作り、必要hashの登録後に一回捕捉します。</summary>
    internal ChartListReferenceInput(BMSLibrary library) => Library = library;
    private ChartListReferenceInput(ChartListReferenceInput source, long revision, ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> changes)
    { Library = source.Library; Revision = revision; captured = source.captured; this.changes = changes; }
    /// <summary>参照確定の捕捉元です。libraryなしの独立投影ではnullです。</summary>
    internal BMSLibrary Library { get; }
    /// <summary>この入力の値へ適用済みの参照位置です。最新番号の付替えには使いません。</summary>
    internal long Revision { get; private set; }
    /// <summary>初回捕捉が終わり、行・sort・filterへ公開可能かを返します。</summary>
    internal bool IsCaptured => captured != null;

    /// <summary>初回のhash登録後、表示値を読む前に必要範囲を一回捕捉します。MD5/SHA両方を保持します。</summary>
    internal void CaptureInitial(IEnumerable<PlaylistEntryLookupKey> keys, CancellationToken cancellationToken = default)
    {
        if (IsCaptured) { return; }
        PlaylistReferenceReadSnapshot snapshot = Library?.CapturePlaylistReferenceReadSnapshot(keys, cancellationToken);
        Revision = snapshot?.Revision ?? 0;
        captured = snapshot?.Values ?? NoChanges;
    }

    /// <summary>存在する空MD5 bucketも優先し、消失した場合だけSHAへ進みます。</summary>
    internal PlaylistReferenceDisplay Resolve(string md5, string sha256)
    {
        if (captured == null) { throw new InvalidOperationException("Reference input was read before capture."); }
        if (!string.IsNullOrWhiteSpace(md5) && TryGet(new(PlaylistEntryLookupKeyKind.Md5, md5), out PlaylistReferenceDisplay display)) { return display; }
        return !string.IsNullOrWhiteSpace(sha256) && TryGet(new(PlaylistEntryLookupKeyKind.Sha256, sha256), out display)
            ? display : PlaylistReferenceDisplay.Empty;
    }

    private bool TryGet(PlaylistEntryLookupKey key, out PlaylistReferenceDisplay display)
        => !changes.IsEmpty && changes.TryGetValue(key, out display)
            ? display != null
            : captured.TryGetValue(key, out display);

    /// <summary>一つのキーの値の追加・置換、または null による消失を差分へ重ねます。捕捉した値にないキーの消失は記録しません。</summary>
    private ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> SetValue(
        ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> target, PlaylistEntryLookupKey key, PlaylistReferenceDisplay value)
        => value != null || captured.ContainsKey(key) ? target.SetItem(key, value) : target.Remove(key);

    /// <summary>連続した参照確定のうち元集合に依存するkeyだけを反映します。空差分でも位置を保持します。</summary>
    internal ChartListReferenceInput Apply(PlaylistReferenceCommitReceipt commit, Func<PlaylistEntryLookupKey, bool> includesKey)
    {
        if (commit.Revision <= Revision) { return this; }
        if (commit.BaseRevision > Revision) { throw new InvalidOperationException("Reference input has an undelivered range."); }
        ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> next = changes;
        foreach (KeyValuePair<PlaylistEntryLookupKey, PlaylistReferenceDisplay> pair in commit.Changes)
        {
            if (!includesKey(pair.Key)) { continue; }
            next = SetValue(next, pair.Key, pair.Value);
        }
        return new(this, commit.Revision, next);
    }

    /// <summary>元集合が最後の依存を失ったkeyだけを、照会で存在しない扱いにします。処理済み位置は変えません。捕捉した値にあったkeyは消失を差分に記録し、ほかのkeyは差分から除きます。</summary>
    internal ChartListReferenceInput RemoveDependencies(IEnumerable<PlaylistEntryLookupKey> keys)
    {
        ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> next = changes;
        foreach (PlaylistEntryLookupKey key in keys) { next = SetValue(next, key, null); }
        return ReferenceEquals(next, changes) ? this : new(this, Revision, next);
    }

    /// <summary>ちょうど捕捉位置へ達したときだけ新依存を組み込み、後続差分も同じ入力から適用できるようにします。</summary>
    internal ChartListReferenceInput Include(PlaylistReferenceReadSnapshot snapshot, IEnumerable<PlaylistEntryLookupKey> keys)
    {
        if (snapshot.Revision != Revision) { throw new InvalidOperationException("New reference dependencies do not match the applied boundary."); }
        ImmutableDictionary<PlaylistEntryLookupKey, PlaylistReferenceDisplay> next = changes;
        foreach (PlaylistEntryLookupKey key in keys) { next = SetValue(next, key, snapshot.Values.GetValueOrDefault(key)); }
        return new(this, Revision, next);
    }
}
