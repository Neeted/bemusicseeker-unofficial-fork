using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using BeMusicSeeker.Models.Utils;

namespace BeMusicSeeker.ViewModels;

public sealed partial class PlaylistWorkspaceViewModel
{
    /// <summary>指定フォルダ、または全通常フォルダのentry値・版と必要候補を捕捉し、初回入力を作ります。</summary>
    internal PlaylistSourceBuildResult BuildDetailSourceRows(
        BMSTable table, string folderName,
        CancellationToken cancellationToken, ref string cancellationStage)
    {
        IPlaylistDetailDataSource dataSource = Volatile.Read(ref detailDataSource)
            ?? throw new InvalidOperationException("Playlist detail data source is not attached.");
        var timings = new PlaylistSourceBuildTimings();
        if (table == null) { return new([], timings); }
        var stage = Stopwatch.StartNew();
        long TakeStageMs() { long elapsed = stage.ElapsedMilliseconds; stage.Restart(); return elapsed; }
        dataSource.EnsureEntriesLoaded(table, "BuildDetailSourceRows");
        // 本体候補の判定に使う索引は、構築の開始時に配送済みの索引を一度だけ読み、全行で共有する。以後の変化は採用前の照合が追従させる。
        CatalogBaseCandidateIndex baseCandidateIndex = Volatile.Read(ref deliveredBaseCandidateIndex);
        cancellationToken.ThrowIfCancellationRequested();
        PlaylistEntryReadSnapshot entries = table.CaptureEntriesReadSnapshot();
        List<PlaylistEntryChange> selected = [];
        foreach (PlaylistEntryChange entry in entries.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDetailEntryInScope(entry.After, folderName)) { selected.Add(entry); }
        }
        timings.EntriesMs = TakeStageMs();
        cancellationStage = "entry_resolve";
        CatalogReadSnapshot catalog = dataSource.CapturePlaylistReadSnapshot(selected.Select(entry => LookupKey(entry.After)), cancellationToken);
        var targets = new (LibraryChartRef Reference, ChartFile Current)[selected.Count];
        IndexedWork.For(targets.Length, index =>
        {
            LibraryChartRef reference = catalog.ResolvedCandidates.GetValueOrDefault(LookupKey(selected[index].After));
            targets[index] = (reference, catalog.Resolve(reference));
        }, cancellationToken);
        timings.CandidateMs = TakeStageMs();
        // 照会の途中で索引が更新されても後の照合で差を検出できるよう、譜面情報の版は照会より前に読む。
        int chartInfoVersion = dataSource.ChartInfoIndexVersion;
        var references = new ChartListReferenceInput((dataSource as PlaylistDetailDataSource)?.Library);
        references.CaptureInitial(selected.SelectMany((entry, index) =>
        {
            ChartFile current = targets[index].Current;
            ChartDetails detail = current == null ? dataSource.ResolveChartInfo(entry.After.Sha256, entry.After.Md5) : null;
            return ReferenceKeys(entry.After, current, detail?.sha256);
        }), cancellationToken);
        timings.ReferenceMs = TakeStageMs();
        BMSLibrary.ScoreSnapshot scores = dataSource.GetScoreSnapshot();
        int scoreBaseline = scores?.Version ?? dataSource.ScoreSnapshotVersion;
        timings.ScoreMs = TakeStageMs();
        // 投影は捕捉済みの値と、単独で同時に読める現在値だけを使う。各行は自分の位置だけへ書き、並びは項目の順のままにする。
        var projected = new PlaylistDetailSourceRow[selected.Count];
        TimeSpan gcPauseBefore = GC.GetTotalPauseDuration();
        int gcCountBefore = GC.CollectionCount(0);
        IndexedWork.For(projected.Length, index =>
        {
            PlaylistEntryChange entry = selected[index];
            projected[index] = CreateDetailProjection(dataSource, entry.Entry, entry.After, targets[index].Current, entry.AfterOrder ?? 0, scores,
                targets[index].Reference, references, baseCandidateIndex);
        }, cancellationToken);
        List<PlaylistDetailSourceRow> rows = [.. projected];
        timings.ProjectionMs = TakeStageMs();
        timings.ProjectionGcPauseMs = (long)(GC.GetTotalPauseDuration() - gcPauseBefore).TotalMilliseconds;
        timings.ProjectionGcCount = GC.CollectionCount(0) - gcCountBefore;
        return new(rows, timings)
        {
            ReferenceInput = references,
            BaseCandidateIndex = baseCandidateIndex,
            CatalogRevision = catalog.CatalogRevision,
            PlaylistRevision = entries.Revision,
            ScoreSnapshotVersion = scoreBaseline,
            ChartInfoIndexVersion = chartInfoVersion
        };
    }

    private PlaylistDetailSourceRow CreateDetailProjection(IPlaylistDetailDataSource dataSource, BMSTableEntry entry,
        PlaylistEntryValue value, ChartFile current, long order, BMSLibrary.ScoreSnapshot scores, LibraryChartRef reference = null,
        ChartListReferenceInput referenceInput = null, CatalogBaseCandidateIndex baseCandidateIndex = null, PlaylistDetailSourceRow previous = null)
    {
        DetailWorkObserver?.Invoke("playlist_source_projection");
        BeMusicSeeker.Models.ChartDetails detail = current == null ? dataSource.ResolveChartInfo(value.Sha256, value.Md5) : null;
        ChartScoreSnapshot score = ResolveDetailScore(dataSource, value, current, detail, scores);
        PlaylistDetailSourceRow row = dataSource.CreateSourceRow(entry, current, score, detail, reference ?? LibraryChartRef.FromChartFile(current), value, order, referenceInput);
        return AttachBaseCandidateKey(row, previous, baseCandidateIndex);
    }

    /// <summary>
    /// 作成した元行へ、本体候補の比較キーを一度だけ与えます。所持行は比較キーを持ちません。
    /// 同じ項目の未所持の元行から作り直す場合は、前の行の比較キーを引き継ぎ、正規化を繰り返しません。
    /// 判定は <paramref name="baseCandidateIndex"/> に照らして決めます。null（初回構築以外を含む）では未所持行は None で、元集合へ差し替えるときに反映済みの索引で引き直されます。
    /// </summary>
    private PlaylistDetailSourceRow AttachBaseCandidateKey(PlaylistDetailSourceRow row, PlaylistDetailSourceRow previous, CatalogBaseCandidateIndex baseCandidateIndex)
    {
        if (row.IsOwned) { return row; }
        PlaylistEntryValue value = row.EntryValue;
        (string Title, string Artist)? key;
        if (previous is { IsOwned: false } && previous.EntryValue.Title == value.Title && previous.EntryValue.Artist == value.Artist)
        { key = previous.BaseCandidateKey; }
        else
        {
            ReportDetailWork("playlist_base_candidate_key");
            key = InstallEstimationMetadataNormalizer.BuildPairKey(value.Title, value.Artist);
        }
        return row.WithBaseCandidate(key, baseCandidateIndex);
    }

    private static IEnumerable<PlaylistEntryLookupKey> ReferenceKeys(PlaylistEntryValue value, ChartFile current, string detailSha = null)
    {
        if (!string.IsNullOrWhiteSpace(current?.Md5)) { yield return new(PlaylistEntryLookupKeyKind.Md5, current.Md5); }
        if (!string.IsNullOrWhiteSpace(value?.Md5) && !string.Equals(value.Md5, current?.Md5, StringComparison.OrdinalIgnoreCase))
        { yield return new(PlaylistEntryLookupKeyKind.Md5, value.Md5); }
        string effectiveSha = !string.IsNullOrWhiteSpace(current?.Sha256) ? current.Sha256
            : !string.IsNullOrWhiteSpace(value?.Sha256) ? value.Sha256 : detailSha;
        if (!string.IsNullOrWhiteSpace(effectiveSha)) { yield return new(PlaylistEntryLookupKeyKind.Sha256, effectiveSha); }
        if (!string.IsNullOrWhiteSpace(value?.Sha256) && !string.Equals(value.Sha256, effectiveSha, StringComparison.OrdinalIgnoreCase))
        { yield return new(PlaylistEntryLookupKeyKind.Sha256, value.Sha256); }
    }

    private static PlaylistEntryLookupKey LookupKey(PlaylistEntryValue value)
        => value == null || value.IsRemoved ? default : !string.IsNullOrWhiteSpace(value.Md5)
            ? new(PlaylistEntryLookupKeyKind.Md5, value.Md5)
            : new(PlaylistEntryLookupKeyKind.Sha256, value.Sha256);

    private static bool IsDetailEntryInScope(PlaylistEntryValue value, string folder)
        => value != null && !value.IsRemoved && value.Md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER
            && (folder == null || value.Folder == folder);

    /// <summary>未所持詳細の重い読取りをworkerで準備し、現役sourceへの登録済み投影をUIの一処理で消費します。</summary>
    internal bool TryPatchDetailSourceChartInfo(PlaylistBuildRequest request, CancellationToken cancellationToken,
        out int sourceCount, out int dependencyCount, out int patchedCount, out long elapsedMs)
    {
        var watch = Stopwatch.StartNew();
        PlaylistDetailDependencies preparedDependencies;
        List<PlaylistDetailSourceRow> preparedRows;
        int chartInfoVersion = request.Identity.ChartInfoIndexVersion;
        lock (DetailBuildState.SyncRoot)
        {
            lock (DetailViewState.SyncRoot)
            {
                preparedDependencies = EnsureDetailDependencies();
                preparedRows = preparedDependencies.Rows;
                sourceCount = preparedRows.Count;
                dependencyCount = patchedCount = 0;
                if (request.RequestVersion != DetailBuildState.RequestVersion) { elapsedMs = watch.ElapsedMilliseconds; return false; }
                cancellationToken.ThrowIfCancellationRequested();
                if (preparedDependencies.PendingReferenceProjections.Count > 0) { elapsedMs = watch.ElapsedMilliseconds; return false; }
                BMSLibrary.ScoreSnapshot scores = detailDataSource.GetScoreSnapshot();
                var projection = new PlaylistPendingReferenceProjection { ChartInfoVersion = chartInfoVersion };
                // 明示再要求の未所持詳細は既存の依存集合だけを評価し、参照snapshotの準備もworkerに残します。
                foreach (PlaylistDetailSourceRow row in preparedDependencies.EntryChartInfoRows())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    dependencyCount++;
                    BeMusicSeeker.Models.ChartDetails info = detailDataSource.ResolveChartInfo(row.sha256, row.hash);
                    if (AreSameChartInfoIdentity(row.EntryChartInfo, info)) { continue; }
                    ChartScoreSnapshot score = ResolveDetailScore(detailDataSource, row.EntryValue, row.OwnedCurrent, info, scores);
                    PlaylistDetailSourceRow next = row.WithEntryChartInfoAndScore(info, score);
                    projection.Changes.Add((row, next));
                    patchedCount++;
                }
                PrepareReferenceProjection(preparedDependencies, projection);
                cancellationToken.ThrowIfCancellationRequested();
                preparedDependencies.PendingReferenceProjections.Add(preparedDependencies.DetailProjectionKey, projection);
            }
        }
        bool applied = false;
        // 登録後の投影はsourceが所有します。要求の取消でUI配送を捨てず、現役sourceなら既存consumerへ渡します。
        playlistRestoreUiApplyScheduler(() => applied = PreserveDetailSelection(() =>
        {
            bool ready, currentRequest;
            lock (DetailBuildState.SyncRoot)
            {
                lock (DetailViewState.SyncRoot)
                {
                    PlaylistDetailSourceSnapshotState state = DetailViewState.Source;
                    if (!ReferenceEquals(state.Dependencies, preparedDependencies) || !ReferenceEquals(state.Rows, preparedRows)
                        || !state.CurrentIdentity.HasValue) { return false; }
                    ready = state.LastBuiltChartInfoIndexVersion >= chartInfoVersion
                        || ResumePendingDetailProjection(preparedDependencies, DetailViewState.View.Rows as PlaylistDetailVirtualView,
                            DetailViewState.View.CurrentIdentity);
                    if (ready) { UpdateDetailIdentities(); }
                    currentRequest = request.RequestVersion == DetailBuildState.RequestVersion && !cancellationToken.IsCancellationRequested;
                }
            }
            PublishDetailChanges();
            return ready && currentRequest;
        })).GetAwaiter().GetResult();
        elapsedMs = watch.ElapsedMilliseconds;
        cancellationToken.ThrowIfCancellationRequested();
        return applied;
    }

    private static ChartScoreSnapshot ResolveDetailScore(IPlaylistDetailDataSource dataSource, PlaylistEntryValue entry,
        ChartFile current, ChartDetails info, BMSLibrary.ScoreSnapshot scores)
        => PlaylistEntryScoreSnapshotResolver.Resolve(entry, current, info, scores,
            (dataSource as PlaylistDetailDataSource)?.Library.ScoreSnapshotWorkObserver);

    private static bool AreSameChartInfoIdentity(BeMusicSeeker.Models.ChartDetails left, BeMusicSeeker.Models.ChartDetails right)
        => ReferenceEquals(left, right) || left != null && right != null && !string.IsNullOrWhiteSpace(left.sha256)
            && left.parser_version > 0 && right.parser_version > 0
            && StringComparer.OrdinalIgnoreCase.Equals(left.sha256, right.sha256)
            && left.parser_version == right.parser_version && left.updated_at == right.updated_at;
}
