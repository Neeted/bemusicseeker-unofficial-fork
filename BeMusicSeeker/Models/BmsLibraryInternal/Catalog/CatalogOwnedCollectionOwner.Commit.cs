using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed partial class CatalogOwnedCollectionOwner
{
    /// <summary>導入先推定のmetadata profileをカタログの実依存変更と同時に失効させる排他です。</summary>
    internal object MetadataProfileGate { get; } = new();

    /// <summary>プロフィール共有の診断用累積件数です。カタログ世代の採用判断には使いません。</summary>
    internal long MetadataProfileBuildCount;
    internal long MetadataProfileReuseCount;
    internal long MetadataProfileRecordCount;
    /// <summary>原題・作者・所属に依存する既存のディレクトリ別profileです。</summary>
    internal Dictionary<string, Lazy<InstallEstimationMetadataProfile>> MetadataProfiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    private bool chartInfoInputCoverage;
    private readonly HashSet<OwnedChartToken> pendingChartInfoTokens = [];

    /// <summary>完了済み入力以降の対象だけを捕捉します。全置換・初回はfalseで全体経路を要求します。</summary>
    internal bool TryCapturePendingChartInfoInputs(out IReadOnlyList<ChartFile> values)
    {
        lock (gate)
        {
            var result = new List<ChartFile>(pendingChartInfoTokens.Count);
            if (chartInfoInputCoverage)
            {
                CatalogChartCollectionSnapshot snapshot = CaptureSnapshot();
                foreach (OwnedChartToken token in pendingChartInfoTokens)
                {
                    if (snapshot.TryGetChart(token, out ChartFile chart, out _))
                    {
                        result.Add(chart);
                    }
                }
            }
            values = result.AsReadOnly();
            return chartInfoInputCoverage;
        }
    }
    /// <summary>解析条件変更時だけ完了証拠を無効化し、次回に全体入力を要求します。</summary>
    internal void ResetChartInfoInputCoverage()
    {
        lock (gate) { chartInfoInputCoverage = false; pendingChartInfoTokens.Clear(); }
    }
    /// <summary>全体入力の捕捉と同じ排他内で、既存pending集合を未確認入力の基準にします。失敗後も再捕捉せず未完了だけを取得できます。</summary>
    internal void BeginChartInfoInputCoverage(IEnumerable<ChartFile> values)
    {
        lock (gate)
        {
            chartInfoInputCoverage = true;
            foreach (ChartFile chart in values)
            {
                if (chart?.Token != null) { pendingChartInfoTokens.Add(chart.Token); }
            }
        }
    }
    /// <summary>省略可能な結果を確認・採用した入力だけを完了します。捕捉後の入力変更は消さず、health・Title等の無関係な変更は許容します。</summary>
    internal void CompleteChartInfoInputs(IEnumerable<ChartFile> values, bool full, int? expectedCatalogRevision = null)
    {
        lock (gate)
        {
            if (expectedCatalogRevision.HasValue && expectedCatalogRevision.Value != CatalogRevision)
            {
                return;
            }

            if (full) { chartInfoInputCoverage = true; pendingChartInfoTokens.Clear(); }
            else
            {
                OwnedChartCollectionView view = collection.CreateCollectionView();
                foreach (ChartFile chart in values ?? [])
                {
                    if (chart?.Token != null && view.TryGetChart(chart.Token, out ChartFile current, out _)
                        && current.Kind == chart.Kind && current.Path == chart.Path
                        && string.Equals(current.Md5, chart.Md5, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(current.Sha256, chart.Sha256, StringComparison.OrdinalIgnoreCase)
                        && current.LastWriteTimeUtc == chart.LastWriteTimeUtc)
                    {
                        pendingChartInfoTokens.Remove(chart.Token);
                    }
                }
            }
        }
    }

    /// <summary>確定順の不変結果を登録する既存配送キューです。UI callback は呼びません。</summary>
    internal NormalLibraryRefreshPublisher RefreshPublisher { get; set; }

    /// <summary>操作が writer 内で検証・保存した属性だけを現在値に適用し、版・索引・結果を同時確定します。</summary>
    /// <remarks>
    /// カタログ版は、確定結果を公開処理へ登録した後に公開します。任意のスレッドが観測できる版の確定結果は、登録済みです。
    /// 確定区間の内部（索引の適用、依存の更新、確定結果の構築、登録）が例外で終わった場合は、現在値が変更済みのため版だけを公開し、確定結果は未登録のまま元の例外を呼出し元へ伝えます。
    /// </remarks>
    internal CatalogCommitReceipt Commit(Action<OwnedChartCollectionState> apply, bool isFullReplacement = false)
    {
        using (WriteGate.GetWriterGuard())
        {
            lock (gate)
            {
                int baseRevision = collectionVersion;
                var changes = new Dictionary<OwnedChartToken, CatalogChartChange>();
                var reorderedTokens = new HashSet<OwnedChartToken>();
                var candidateOrderKeyTokens = new HashSet<OwnedChartToken>();
                void Record(ChartFile before, ChartFile after)
                {
                    OwnedChartToken token = after?.Token ?? before?.Token;
                    if (changes.TryGetValue(token, out CatalogChartChange previous))
                    {
                        before = previous.Before;
                    }

                    changes[token] = new(before, after);
                }
                if (collection.CurrentValueChanged != null || collection.CurrentOrderChanged != null
                    || collection.CurrentCandidateOrderKeyChanged != null)
                {
                    throw new InvalidOperationException("Catalog commit cannot be nested.");
                }

                OwnedChartCollectionView beforeView = isFullReplacement ? collection.CreateCollectionView() : null;
                collection.CurrentValueChanged = Record;
                collection.CurrentOrderChanged = token => reorderedTokens.Add(token);
                collection.CurrentCandidateOrderKeyChanged = token => candidateOrderKeyTokens.Add(token);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
                try { apply(collection); }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                }
                finally
                {
                    collection.CurrentValueChanged = null;
                    collection.CurrentOrderChanged = null;
                    collection.CurrentCandidateOrderKeyChanged = null;
                }
                CatalogChartChange[] actual = [.. changes.Values.Where(change => !CatalogChartValueEquality.AreEqual(change.Before, change.After))];
                OwnedChartCollectionView currentView = collection.CreateCollectionView();
                ChartFile[] reorderedCharts = [.. reorderedTokens.Select(token => currentView.TryGetChart(token, out ChartFile chart, out _) ? chart : null)
                    .Where(chart => chart != null)];
                candidateOrderKeyTokens.UnionWith(reorderedTokens);
                ChartFile[] candidateOrderKeyCharts = [.. candidateOrderKeyTokens.Select(token => currentView.TryGetChart(token, out ChartFile chart, out _) ? chart : null)
                    .Where(chart => chart != null)];
                CatalogChartChange[] candidates = [.. actual.Where(change => change.ChangesCandidate)];
                // 明示置換は同値でも捕捉を失効させる。ほかの索引の反映が失敗した場合にも、古い候補を設置させない。
                if (isFullReplacement || candidates.Length > 0 || candidateOrderKeyCharts.Length > 0)
                {
                    lock (lockPlaylistLibraryResolveIndexSnapshot) { playlistResolvePrewarm = null; }
                }
                bool orderChanged = false;
                if (isFullReplacement && actual.Length == 0)
                {
                    OwnedChartCollectionView afterView = collection.CreateCollectionView();
                    orderChanged = !beforeView.BmsCharts.Select(chart => chart.Token).Concat(beforeView.BmsonCharts.Select(chart => chart.Token))
                        .SequenceEqual(afterView.BmsCharts.Select(chart => chart.Token).Concat(afterView.BmsonCharts.Select(chart => chart.Token)));
                }
                if (actual.Length == 0 && reorderedCharts.Length == 0 && !orderChanged)
                {
                    // 途中の故障等で値・位置が変わらなくても、採用済みcaptured pathとwarm候補のキーは揃えます。
                    if (candidateOrderKeyCharts.Length > 0) { ApplyCommitIndexes(candidates, candidateOrderKeyCharts, false, baseRevision); }
                    failure?.Throw();
                    return new(baseRevision, baseRevision, [], false, CaptureSnapshot());
                }
                // 版Rは確定結果を公開処理へ登録した後に公開する。通常一覧の候補は観測した版の確定結果が配送で得られる前提で採用するため、
                // 登録前にRを観測できると、その間に走った候補の採用が範囲不足になる。区間内の処理は明示した版Rで行い、旧版を読む箇所は排他で待たせる。
                // 区間内の処理が例外で終わった場合は現在値が変更済みのため版Rだけを公開し（確定結果は未登録）、元の例外を呼出し元へ伝える。
                int revision = baseRevision + 1;
                CatalogCommitReceipt receipt;
                try
                {
                    // 本体候補の索引は、確定結果の登録より前に、この確定の変更を同じ排他の中で反映する。
                    UpdateBaseCandidateIndex(actual, isFullReplacement);
                    ApplyCommitIndexes(candidates, candidateOrderKeyCharts, isFullReplacement, revision);
                    UpdateSpecializedDependencies(actual, isFullReplacement);
                    receipt = new CatalogCommitReceipt(baseRevision, revision, actual, isFullReplacement, CaptureSnapshot(revision: revision),
                        reorderedCharts.Select(chart => chart.Token));
                    RefreshPublisher?.Register(receipt);
                }
                finally
                {
                    Volatile.Write(ref collectionVersion, revision);
                }
                failure?.Throw();
                return receipt;
            }
        }
    }

    /// <summary>同じtokenの現在値へ操作対象属性を適用します。準備時のfull値で別属性を上書きしません。</summary>
    internal CatalogCommitReceipt CommitCurrentValues(IEnumerable<ChartFile> values, Func<ChartFile, ChartFile, ChartFile> apply)
        => Commit(state =>
        {
            foreach (ChartFile prepared in values ?? [])
            {
                ChartFile current = state.ResolveCurrentChart(LibraryChartRef.FromChartFile(prepared));
                if (current?.Token != null && ReferenceEquals(current.Token, prepared?.Token))
                {
                    state.ApplyCurrentChartValue(apply(current, prepared));
                }
            }
        });

    private void UpdateSpecializedDependencies(IReadOnlyList<CatalogChartChange> changes, bool isFullReplacement)
    {
        CatalogChartChange[] analysisInputs = [.. changes.Where(change => change.ChangesCandidate
            || change.Before.LastWriteTimeUtc != change.After.LastWriteTimeUtc)];
        if (isFullReplacement)
        {
            chartInfoInputCoverage = false;
            pendingChartInfoTokens.Clear();
        }
        else if (analysisInputs.Length > 0)
        {
            foreach (CatalogChartChange change in analysisInputs)
            {
                if (change.Before?.Token != null)
                {
                    pendingChartInfoTokens.Remove(change.Before.Token);
                }

                if (change.After?.Token != null)
                {
                    pendingChartInfoTokens.Add(change.After.Token);
                }
            }
        }
        lock (MetadataProfileGate)
        {
            if (isFullReplacement) { MetadataProfiles.Clear(); return; }
            string[] paths = [.. changes.Where(CatalogMetadataDependency.Affects)
                .SelectMany(change => new[] { change.Before?.Path, change.After?.Path }).Where(path => !string.IsNullOrWhiteSpace(path))];
            foreach (string path in paths)
            {
                if (!CatalogMetadataDependency.TryGetContainingDirectory(path, out string directory))
                {
                    // 物理パスへ正規化できない保存値に対応するprofile keyは作られません。既存の受理範囲を狭めません。
                    continue;
                }
                while (!string.IsNullOrWhiteSpace(directory))
                {
                    MetadataProfiles.Remove(CatalogMetadataDependency.ToFolderKey(directory));
                    string parent = System.IO.Path.GetDirectoryName(directory);
                    if (parent == directory)
                    {
                        break;
                    }

                    directory = parent;
                }
            }
        }
    }

    private void ApplyCommitIndexes(CatalogChartChange[] candidates, IReadOnlyList<ChartFile> candidateOrderKeyCharts, bool isFullReplacement, int revision)
    {
        // 差分走査も集合全体を置換する。既知の主索引には実際に変わったMD5だけをその場で反映する。
        if (installedPrimaryHashLookupInitialized && candidates.Length > 0)
        {
            var md5Deltas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (CatalogChartChange candidate in candidates)
            {
                string before = candidate.Before?.Md5;
                string after = candidate.After?.Md5;
                if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
                {
                    // 別の所持識別への置換は削除と追加の二件になるため、同じ確定内で相殺する。
                    OwnedChartHashIndexRoot.AddDelta(md5Deltas, before, -1);
                    OwnedChartHashIndexRoot.AddDelta(md5Deltas, after, 1);
                }
            }
            foreach ((string md5, int delta) in md5Deltas)
            {
                installedPrimaryHashLookup.ApplyPrimaryHashDelta(md5, delta);
            }
        }
        if (isFullReplacement)
        {
            ClearHashIndexUnsafe();
            InvalidatePlaylistLibraryResolveIndexSnapshot();
            return;
        }
        lock (hashIndexSnapshotGate)
        {
            if (hashIndexRoot != null)
            {
                if (candidates.Length > 0)
                {
                    hashIndexRoot = hashIndexRoot.ApplyDeltas([.. candidates.Select(change => new OwnedChartHashIndexDelta(
                        change.Before?.Md5, change.Before?.Sha256, change.After?.Md5, change.After?.Sha256))], StoreWorkObserver, out bool membershipChanged);
                    if (membershipChanged)
                    {
                        hashIndexSnapshotVersion = Math.Max(1, hashIndexSnapshotVersion + 1);
                    }

                    StoreWorkObserver?.Invoke("owned_hash_delta_apply");
                }
                hashIndexSnapshot = CreateHashIndexVersionedSnapshotUnsafe(hashIndexSnapshot?.BuildElapsedMs ?? 0, revision);
            }
        }
        lock (lockPlaylistLibraryResolveIndexSnapshot)
        {
            if (playlistLibraryResolveIndexSnapshot == null)
            {
                return;
            }

            var removals = new List<PlaylistLibraryResolveChartFact>();
            var additions = new List<PlaylistLibraryResolveChartFact>();
            foreach (CatalogChartChange change in candidates)
            {
                if (change.Before != null)
                {
                    removals.Add(PlaylistLibraryResolveChartFact.ForRemoval(
                    change.Before.Kind, change.Before.Path, change.Before.Md5, change.Before.Sha256));
                }

                if (change.After != null && collection.TryGetCanonicalChartRefForExactPath(change.After.Kind, change.After.Path,
                    out LibraryChartRef reference, out OwnedChartCanonicalOrderKey order))
                {
                    additions.Add(PlaylistLibraryResolveChartFact.FromChart(reference, order));
                }
            }
            HashSet<OwnedChartToken> changedCandidates = [.. candidates.Select(change => change.Token)];
            foreach (ChartFile chart in candidateOrderKeyCharts)
            {
                if (changedCandidates.Contains(chart.Token)) { continue; }
                removals.Add(PlaylistLibraryResolveChartFact.ForRemoval(chart.Kind, chart.Path, chart.Md5, chart.Sha256));
                if (collection.TryGetCanonicalChartRefForExactPath(chart.Kind, chart.Path, out LibraryChartRef reference, out OwnedChartCanonicalOrderKey order))
                {
                    additions.Add(PlaylistLibraryResolveChartFact.FromChart(reference, order));
                }
            }
            if (removals.Count > 0 || additions.Count > 0)
            {
                if (!playlistLibraryResolveIndexSnapshot.TryApplyDelta(removals, additions,
                    PlaylistLibraryResolveIndexStoreWorkObserver, out PlaylistLibraryResolveIndexSnapshot next))
                {
                    throw new InvalidOperationException("Catalog candidate delta is inconsistent with its committed input.");
                }

                playlistLibraryResolveIndexSnapshot = next;
                playlistLibraryResolveIndexSnapshotVersion++;
            }
            playlistLibraryResolveIndexSnapshot = playlistLibraryResolveIndexSnapshot.WithMetadata(
                playlistLibraryResolveIndexSnapshotVersion, playlistLibraryResolveIndexSnapshot.BuildElapsedMs,
                playlistLibraryResolveIndexInvalidationVersion, revision);
        }
    }
}
