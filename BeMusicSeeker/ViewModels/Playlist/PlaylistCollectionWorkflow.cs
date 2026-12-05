using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;

namespace BeMusicSeeker.ViewModels;

/// <summary>一つの選択行の本体・差分URLです。同じMD5の行が複数あっても組を保持します。</summary>
internal sealed record PlaylistCollectionRowUrls(Uri Body, Uri Diff);

/// <summary>明示された列のURL、役割、実譜面の照合条件と同じ明細の生タイトルです。依存本体の取得では対象差分のMD5を要求しません。</summary>
internal sealed record PlaylistManualUrlTarget(Uri Url, string Md5, PlaylistPackageCandidateRole Role, bool IsDependency, string RawTitle = null);

/// <summary>実譜面を確認した配布物と、導入の表示に使う配布名です。</summary>
internal sealed record PlaylistManualDownload(PlaylistCollectionArtifact Artifact, string FileName);

/// <summary>明示されたURLの試行結果です。選択済みなら、別の候補は試しません。</summary>
internal sealed record PlaylistManualUrlResult(PlaylistUrlDownloadResultKind Kind, PlaylistManualDownload Download = null, bool UnsupportedScheme = false);

/// <summary>選択順に一意にした譜面、行ごとの取得元と、最初の非空タイトルを持つ同一明細の曲名・作者です。</summary>
internal sealed record PlaylistCollectionTarget(string Md5, IReadOnlyList<PlaylistCollectionRowUrls> Rows, string RawTitle = null, string RawArtist = null);

/// <summary>未取得の譜面を、対象ごとに一つの理由へ集計した結果です。</summary>
internal readonly record struct PlaylistCollectionMissingBreakdown(int NoCandidate, int SizeLimit, int Unavailable, int Content, int UnsupportedScheme)
{
    /// <summary>理由を確定した未取得の譜面数です。</summary>
    internal int Total => NoCandidate + SizeLimit + Unavailable + Content + UnsupportedScheme;
}

/// <summary>譜面の確定件数、停止したホスト、導入側が報告する失敗の有無です。</summary>
internal sealed record PlaylistCollectionResult(int Total, int AlreadyOwned, int Installed, int Pending,
    int Canceled, int AdditionalInstalled, int AdditionalPending, PlaylistCollectionMissingBreakdown Missing,
    IReadOnlyList<string> StoppedHosts, bool InstallFailed);

/// <summary>確定した件数と、処理や回収が完了できなかった原因を、終端で独立して通知します。</summary>
internal sealed record PlaylistCollectionExecution(PlaylistCollectionResult Result, Exception Failure);

/// <summary>並行する作業を表示へ渡す、順序付きのスナップショットです。</summary>
internal sealed record PlaylistCollectionProgress(long Revision, int Completed, IReadOnlyList<PlaylistCollectionActivity> Activities, bool IsFinalizing);

/// <summary>URLの取得と実照合を共有し、手動取込みまたは自動収集を一回実行します。</summary>
internal sealed partial class PlaylistCollectionWorkflow(
    PlaylistUrlAcquisitionWorkflow transfer,
    PlaylistExternalPackageLookupService providers,
    IPlaylistUrlInputInspection install,
    PlaylistUrlAcquisitionOptionsSnapshot options,
    Action<PlaylistCollectionProgress> reportProgress)
{
    private const int MaxPageDepth = 4;
    private const int MaxLinksPerPagePath = 64;

    private bool installFailed;

    // 値が大きい理由を優先します。候補なしは他の理由が記録されなかった場合に使います。
    private enum Rejection { NoCandidate, UnsupportedScheme, Content, Unavailable, SizeLimit }
    private enum Outcome { Unfinished, AlreadyOwned, Installed, Pending, Missing, Canceled }
    private enum Stage { NotStarted, ManualSearch, ChartSearch, ChartReady, BodySearch, BodyReady, Deferred, Done }

    private sealed class Target(PlaylistCollectionTarget input, int index)
    {
        internal int Index => index;
        internal string Md5 => input.Md5;
        internal string RawTitle => input.RawTitle;
        internal string RawArtist => input.RawArtist;
        internal PlaylistBmsSearchPattern BmsSearchPattern { get; set; }
        internal IReadOnlyList<PlaylistCollectionRowUrls> Rows => input.Rows;
        internal Outcome Outcome { get; set; }
        internal Rejection Rejection { get; private set; }

        internal void RecordRejection(Rejection reason)
        {
            if (reason > Rejection) { Rejection = reason; }
        }
        // 同梱作品の保留が確定した後も、対象自身の探索と導入は続けます。
        internal bool HasConfirmedPending { get; set; }
        internal ChartMatch Chart { get; set; }
        internal PlaylistCollectionArtifact Body { get; set; }
        internal bool BodyRequiresSelectedMd5 { get; set; }
        internal volatile Stage Stage;
        internal HashSet<LookupRequest> ReadLookups { get; } = [];
        internal Dictionary<LookupRequest, Task<LookupResult>> PendingLookups { get; set; }
        internal List<Offer> ObservedBodyStarts { get; } = [];
        internal List<(PlaylistGeneralDistributionLinks Links, string Source)> ObservedGeneralBodyPages { get; } = [];
        internal Dictionary<string, PlaylistCollectionPages> RedirectedDifferencePages { get; } = new(StringComparer.Ordinal);
        internal bool ObservedUnsupportedBody { get; set; }
        internal bool ObservedUnsupportedDifference { get; set; }
    }

    private sealed class CandidateSearch(Target target)
    {
        internal Target Target { get; } = target;
        internal PlaylistManualUrlTarget Manual { get; init; }
        internal bool AllowsGeneralLinks => Manual == null || !Manual.IsDependency
            && Manual.Md5 != BMSTableEntry.DUMMY_MD5_FOR_EMPTY_FOLDER && PlaylistCollectionJson.IsChartMd5(Manual.Md5);

        private string titleKey;

        internal string GetTitleKey(bool bodyOnly) => titleKey ??= PlaylistGeneralDistributionLinks.GetTitleKey(
            bodyOnly ? ReadAcquiredMetadata(Target).Title ?? Target.RawTitle : Target.RawTitle);
        internal bool BlockedBySizeLimit { get; set; }
        internal bool UnsupportedScheme { get; set; }
        internal bool Failed { get; set; }
        internal HashSet<string> Path { get; } = new(StringComparer.Ordinal);
        internal Dictionary<(string Uri, string WorkId), PagePath> RootPaths { get; } = [];
    }

    private sealed class PagePath
    {
        internal int Remaining { get; set; } = MaxLinksPerPagePath;
        internal Dictionary<(string Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind, PlaylistPackageCandidateRole? InferredFrom, bool Guessed), int> Depths { get; } = [];
    }

    private sealed record DeferredOffers(IEnumerable<Offer> Offers, PagePath Page, int PageDepth, string[] Ancestors);

    private sealed record LookupRequest(string Source, PlaylistCollectionRowUrls Row);

    private sealed record BmsSearchHtmlFallback(string WorkId, string FailedHost);

    // 一般アンカーや作品の関連リンクを選んだときの用途は、子ページのリンク絞込みと不一致の分類まで引き継ぎます。
    // Guessedは収集元が示していない候補(一般ページのアンカー、BMS SEARCHの関連リンク、およびそこからたどった先)で、
    // 採否を取得した実物だけで決めます。失敗は結果の分類に数えません。Driveの一覧に載る書庫は、一覧が明示なら明示の候補です。
    private sealed record Offer(Uri Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind, string Source,
        PlaylistPackageCandidateRole? InferredFrom = null, bool Guessed = false, BmsSearchHtmlFallback HtmlFallback = null,
        bool WorkRelated = false);

    private sealed record ChartMatch(PlaylistCollectionArtifact Artifact, PlaylistPackageCandidateRole Role, IReadOnlyList<Offer> BodyStarts, string FileName = null);

    private IPlaylistCollectionInstallSession CollectionInstall => (IPlaylistCollectionInstallSession)install;

    private readonly Dictionary<string, List<Offer>> gingerHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> additionalInstalled = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> additionalPending = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, Target> selected;

    /// <summary>指定URLと同じ役割の候補を探索し、全実作業の終了後に選択順の結果を返します。取消までに確定しなかった要求の結果はnullです。</summary>
    internal async Task<IReadOnlyList<PlaylistManualUrlResult>> RunManualAsync(
        IReadOnlyList<PlaylistManualUrlTarget> inputs, CancellationToken cancellationToken)
    {
        var results = new PlaylistManualUrlResult[inputs.Count];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        token = stop.Token;
        try
        {
            await SearchAndApplyAsync(EnumerateSearches(), options.ManualImportConcurrency, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 取消を伝えた実作業の終了を待った後、既に確定した結果を返します。
        }
        return results;

        IEnumerable<SearchItem> EnumerateSearches()
        {
            for (int index = 0; index < inputs.Count; index++)
            {
                PlaylistManualUrlTarget input = inputs[index];
                var target = new Target(new PlaylistCollectionTarget(input.Md5, [], input.RawTitle), index) { Stage = Stage.ManualSearch };
                yield return new SearchItem(target, Stage.ManualSearch, FindManual(target, input, results).GetEnumerator());
            }
        }
    }

    private IEnumerable<Task> FindManual(Target target, PlaylistManualUrlTarget input, PlaylistManualUrlResult[] results)
    {
        var search = new CandidateSearch(target) { Manual = input };
        if (PlaylistUrlAcquisitionWorkflow.IsHttpOrHttpsUri(input.Url))
        {
            Offer[] offers = [new(input.Url, input.Role, PlaylistCollectionDocumentKind.Download, "Urls")];
            foreach (Task work in SearchRoots(search, offers, bodyOnly: false)) { yield return work; }
        }
        else { search.UnsupportedScheme = true; }

        if (target.Chart is ChartMatch match)
        {
            results[target.Index] = new(PlaylistUrlDownloadResultKind.Downloaded, new(match.Artifact, match.FileName));
        }
        else
        {
            if (token.IsCancellationRequested) { yield break; }
            PlaylistUrlDownloadResultKind kind = search.BlockedBySizeLimit ? PlaylistUrlDownloadResultKind.BlockedBySizeLimit
                : search.Failed || search.UnsupportedScheme ? PlaylistUrlDownloadResultKind.Failed
                : PlaylistUrlDownloadResultKind.BrowserFallback;
            results[target.Index] = new(kind, UnsupportedScheme: kind != PlaylistUrlDownloadResultKind.BlockedBySizeLimit && search.UnsupportedScheme);
        }
        PublishProgress(() => completed++);
    }

    /// <summary>手動取得で使った原本のうち、検査セッションへ移していない原本を回収します。</summary>
    internal Task ReclaimManualStagingAsync() => transfer.ReclaimStagedFilesAsync(stagedFiles.Keys.ToArray());

    /// <summary>探索を合流し、通常終了と利用者取消のどちらでも取得済みの入力を最終受付へ渡します。</summary>
    /// <param name="inputs">選択順の収集対象。</param>
    /// <param name="searchCancellation">利用者取消または終了要求で探索と先行適用を止めます。</param>
    /// <param name="shutdownCancellation">保存済み入力の検査と最終受付を止める終了要求。</param>
    internal async Task<PlaylistCollectionExecution> RunAsync(IReadOnlyList<PlaylistCollectionTarget> inputs,
        CancellationToken searchCancellation, CancellationToken shutdownCancellation)
    {
        Target[] targets = inputs.Select((input, index) => new Target(input, index)).ToArray();
        selected = targets.ToDictionary(target => target.Md5, StringComparer.OrdinalIgnoreCase);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(searchCancellation);
        token = stop.Token;
        // 受付前の終了取消と、受理済みの検査・導入が返す実故障を同じ例外tokenで扱わないようにします。
        using var shutdownStop = CancellationTokenSource.CreateLinkedTokenSource(shutdownCancellation);
        shutdownToken = shutdownStop.Token;
        Exception operationFailure = null;
        bool completedProcessing = false;
        try
        {
            try
            {
                await SearchAndApplyAsync(EnumerateChartSearches(targets), options.CollectionConcurrency, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException failure) when (searchCancellation.IsCancellationRequested && IsCancellation(failure, token))
            {
                // 探索で送った取消は、開始済み作業の合流後にだけ最終受付へ進めます。
            }
            if (!installFailed)
            {
                shutdownToken.ThrowIfCancellationRequested();
                await FinalizeAcquiredAsync(targets).ConfigureAwait(false);
                completedProcessing = !installFailed;
            }
        }
        catch (OperationCanceledException failure) when (IsCancellation(failure, shutdownToken)) { }
        catch (Exception failure) { operationFailure = failure; }

        if (!stagedFiles.IsEmpty)
        {
            try { await transfer.ReclaimStagedFilesAsync(stagedFiles.Keys.ToArray()).ConfigureAwait(false); }
            catch (Exception cleanupFailure)
            {
                operationFailure = operationFailure == null ? cleanupFailure : new AggregateException(operationFailure, cleanupFailure);
            }
        }

        int[] missing = new int[(int)Rejection.SizeLimit + 1];
        foreach (Target target in targets)
        {
            if (target.HasConfirmedPending && target.Outcome is (Outcome.Unfinished or Outcome.Missing))
            {
                SetOutcome(target, Outcome.Pending);
            }
            else if (target.Outcome == Outcome.Unfinished && completedProcessing)
            {
                SetOutcome(target, searchCancellation.IsCancellationRequested ? Outcome.Canceled : Outcome.Missing);
            }
            if (target.Outcome == Outcome.Missing)
            {
                // 後続の同梱譜面で解決することもあるため、差分だけの未対応は最終結果で判定します。
                if (target.Chart == null && target.ObservedUnsupportedDifference) { target.RecordRejection(Rejection.UnsupportedScheme); }
                missing[(int)target.Rejection]++;
            }
        }
        PublishProgress(() => completed = targets.Length);
        var result = new PlaylistCollectionResult(targets.Length,
            targets.Count(target => target.Outcome == Outcome.AlreadyOwned),
            targets.Count(target => target.Outcome == Outcome.Installed),
            targets.Count(target => target.Outcome == Outcome.Pending),
            targets.Count(target => target.Outcome == Outcome.Canceled),
            additionalInstalled.Count, additionalPending.Count,
            new(missing[(int)Rejection.NoCandidate], missing[(int)Rejection.SizeLimit], missing[(int)Rejection.Unavailable],
                missing[(int)Rejection.Content], missing[(int)Rejection.UnsupportedScheme]),
            admission.StoppedHosts, installFailed);
        return new PlaylistCollectionExecution(result, operationFailure);
    }

    private static bool IsCancellation(OperationCanceledException failure, CancellationToken expected) =>
        expected.IsCancellationRequested && failure.CancellationToken == expected && failure.InnerException == null;

    private IEnumerable<Task> FindChart(Target target)
    {
        var search = new CandidateSearch(target);
        bool searchedGingerHints = false;
        foreach (LookupRequest request in EnumerateLookups(target))
        {
            if (StopSearching(target)) { yield break; }
            if (request.Source == "GingerRush" && !searchedGingerHints)
            {
                searchedGingerHints = true;
                if (gingerHints.TryGetValue(target.Md5, out List<Offer> hints))
                {
                    foreach (Task work in SearchRoots(search, hints.ToArray(), bodyOnly: false, deferAdditional: false)) { yield return work; }
                    if (target.Chart != null || StopSearching(target)) { yield break; }
                }
            }
            if (target.ReadLookups.Contains(request)) { continue; }
            Task<LookupResult> lookup = GetLookup(target, request);
            yield return lookup;
            if (StopSearching(target)) { yield break; }
            LookupResult result = lookup.GetAwaiter().GetResult();
            Offer[] offers = null;
            foreach (Task work in PrepareLookupOffers(target, request.Source, result, bodyOnly: false, value => offers = value)) { yield return work; }
            if (StopSearching(target)) { yield break; }
            CompleteLookup(target, request, result);
            if (request.Source == "GingerRush") { RememberGingerHints(result.Candidates, offers); }
            foreach (Task work in SearchRoots(search, offers, bodyOnly: false)) { yield return work; }
            if (target.Chart != null || StopSearching(target)) { yield break; }
        }
        foreach (Task work in SearchBmsSearchWorks(search, bodyOnly: false)) { yield return work; }
        if (!SearchFinished(target, bodyOnly: false)) { SetOutcome(target, Outcome.Missing); }
    }

    private IEnumerable<LookupRequest> EnumerateLookups(Target target)
    {
        foreach (string source in options.EnabledCollectionSources)
        {
            if (source == "Urls")
            {
                foreach (PlaylistCollectionRowUrls row in target.Rows) { yield return new LookupRequest(source, row); }
            }
            else
            {
                yield return new LookupRequest(source, new PlaylistCollectionRowUrls(null, null));
            }
        }
    }

    private Task<LookupResult> GetLookup(Target target, LookupRequest request)
    {
        target.PendingLookups ??= [];
        if (target.PendingLookups.TryGetValue(request, out Task<LookupResult> lookup))
        {
            return lookup;
        }
        lookup = StartWork(work => LookupAsync(request.Source, target, request.Row, work));
        target.PendingLookups.Add(request, lookup);
        return lookup;
    }

    private static void CompleteLookup(Target target, LookupRequest request, LookupResult result)
    {
        // 作品情報の待機中に同梱譜面が見つかっても、本体探索は取得済みの譜面応答から続けられます。
        target.PendingLookups.Remove(request);
        target.ReadLookups.Add(request);
        target.RecordRejection(result.Rejection);
        if (result.Pattern != null) { target.BmsSearchPattern = result.Pattern; }
    }

    private void RememberGingerHints(IReadOnlyList<PlaylistExternalPackageLookupResult> results, IReadOnlyList<Offer> offers)
    {
        for (int i = 0; i < results.Count; i++)
        {
            foreach (string md5 in results[i].IncludedMd5s)
            {
                if (!selected.ContainsKey(md5)) { continue; }
                if (!gingerHints.TryGetValue(md5, out List<Offer> matches))
                {
                    gingerHints.Add(md5, matches = []);
                }
                if (!matches.Contains(offers[i])) { matches.Add(offers[i]); }
            }
        }
    }

    private IEnumerable<Task> FindBody(Target target)
    {
        if (StopSearching(target)) { yield break; }
        bool requireSelectedMd5 = RequiresSelectedMd5ForBody(target.Chart.Role);
        if (target.Chart.Artifact.MatchesBody(target.Chart.Artifact, target.Md5, requireSelectedMd5))
        {
            target.Body = target.Chart.Artifact;
            target.BodyRequiresSelectedMd5 = requireSelectedMd5;
            yield break;
        }

        var search = new CandidateSearch(target);
        if (target.ObservedUnsupportedBody) { target.RecordRejection(Rejection.UnsupportedScheme); }
        IEnumerable<Offer> inferred = target.ObservedGeneralBodyPages.Distinct().SelectMany(page =>
            page.Links.GetLinks(search.GetTitleKey(bodyOnly: true), PlaylistPackageCandidateRole.Body, IsBodyCandidate, token).Select(link =>
                new Offer(link.Uri, link.Role, link.Kind, page.Source, PlaylistPackageCandidateRole.Body, Guessed: true)));
        Offer[] known = [.. target.Chart.BodyStarts.Concat(target.ObservedBodyStarts).Concat(inferred).Distinct()];
        foreach (Task work in SearchRoots(search, known, bodyOnly: true, deferAdditional: false)) { yield return work; }
        if (target.Body != null || StopSearching(target)) { yield break; }

        foreach (LookupRequest request in EnumerateLookups(target))
        {
            if (StopSearching(target)) { yield break; }
            if (target.ReadLookups.Contains(request)) { continue; }
            Task<LookupResult> lookup = GetLookup(target, request);
            yield return lookup;
            if (StopSearching(target)) { yield break; }
            LookupResult result = lookup.GetAwaiter().GetResult();
            Offer[] offers = null;
            foreach (Task work in PrepareLookupOffers(target, request.Source, result, bodyOnly: true, value => offers = value)) { yield return work; }
            if (StopSearching(target)) { yield break; }
            CompleteLookup(target, request, result);
            foreach (Task work in SearchRoots(search, offers, bodyOnly: true)) { yield return work; }
            if (target.Body != null || StopSearching(target)) { yield break; }
        }
        foreach (Task work in SearchBmsSearchWorks(search, bodyOnly: true)) { yield return work; }
    }

    private static (string Title, string Artist) ReadAcquiredMetadata(Target target)
    {
        if (target.Chart == null) { return default; }
        foreach (ChartPackage package in target.Chart.Artifact.FindChartCopies(target.Md5).Distinct())
        {
            foreach (PackageChartEntry entry in package.ChartEntries)
            {
                if (!string.Equals(entry.Chart.Md5, target.Md5, StringComparison.OrdinalIgnoreCase)) { continue; }
                (string Title, string Artist, string Path) metadata = PackageInstallEstimationSnapshotBuilder.ProjectMetadataRecord(entry.Chart);
                if (!string.IsNullOrWhiteSpace(metadata.Title)) { return (metadata.Title, metadata.Artist); }
            }
        }
        return default;
    }

    private static bool RequiresSelectedMd5ForBody(PlaylistPackageCandidateRole role)
        => role is PlaylistPackageCandidateRole.Package or PlaylistPackageCandidateRole.Additional;

    private static bool IsBodyCandidate(PlaylistPackageCandidateRole role) => role != PlaylistPackageCandidateRole.Diff;

    private static int CandidatePriority(Offer offer) => offer.WorkRelated ? 2 : offer.Role switch
    {
        PlaylistPackageCandidateRole.Diff => 0,
        PlaylistPackageCandidateRole.Additional => 3,
        _ => 1
    };

    private IEnumerable<Task> SearchRoots(CandidateSearch search, IReadOnlyList<Offer> roots, bool bodyOnly, bool deferAdditional = true)
    {
        Offer[] relatedBodies = [];
        if (!bodyOnly && search.Manual == null)
        {
            relatedBodies = [.. roots.Where(offer => IsBodyCandidate(offer.Role))];
            search.Target.ObservedBodyStarts.AddRange(relatedBodies);
        }
        // 既知の本体開始点とGingerのヒントは照会単位を持たず、従来どおり根ごとに最後までたどります。
        List<DeferredOffers> deferred = deferAdditional ? [] : null;
        IEnumerable<Offer> first = roots.Where(offer => deferred == null || offer.Role != PlaylistPackageCandidateRole.Additional)
            .OrderBy(CandidatePriority);
        foreach (Task work in SearchRootOffers(first, deferred)) { yield return work; }
        if (deferred == null || SearchFinished(search.Target, bodyOnly)) { yield break; }

        foreach (DeferredOffers group in deferred)
        {
            // 元の枝が解かれた後も、要求URIと転送後URIの両方を祖先として循環を判定します。
            search.Path.UnionWith(group.Ancestors);
            try
            {
                foreach (Offer offer in group.Offers)
                {
                    foreach (Task work in SearchOffer(search, offer, relatedBodies, group.PageDepth, bodyOnly, group.Page, deferred: null))
                    {
                        yield return work;
                    }
                    if (SearchFinished(search.Target, bodyOnly)) { yield break; }
                    if (group.Page.Remaining == 0) { break; }
                }
            }
            finally { search.Path.Clear(); }
        }

        IEnumerable<Offer> additional = roots.Where(offer => offer.Role == PlaylistPackageCandidateRole.Additional);
        foreach (Task work in SearchRootOffers(additional, null)) { yield return work; }

        IEnumerable<Task> SearchRootOffers(IEnumerable<Offer> offers, List<DeferredOffers> deferredOffers)
        {
            foreach (Offer offer in offers)
            {
                PagePath page;
                if (bodyOnly)
                {
                    if (!IsBodyCandidate(offer.Role)) { continue; }
                    page = new PagePath();
                }
                else
                {
                    string root = PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(offer.Uri)?.AbsoluteUri;
                    if (root == null) { continue; }
                    // APIから切り替えた作品ページには、直接指定された同じURIと異なる照合条件があります。
                    (string root, string WorkId) pathKey = (root, offer.HtmlFallback?.WorkId);
                    if (!search.RootPaths.TryGetValue(pathKey, out page)) { search.RootPaths.Add(pathKey, page = new PagePath()); }
                }
                foreach (Task work in SearchOffer(search, offer, relatedBodies, MaxPageDepth, bodyOnly, page, deferredOffers)) { yield return work; }
                if (SearchFinished(search.Target, bodyOnly)) { yield break; }
            }
        }
    }

    private bool SearchFinished(Target target, bool bodyOnly)
        => (bodyOnly ? target.Body != null : target.Chart != null) || StopSearching(target);

    private IEnumerable<Task> SearchOffer(CandidateSearch search, Offer offer, IReadOnlyList<Offer> relatedBodies,
        int pageDepth, bool bodyOnly, PagePath page, List<DeferredOffers> deferred)
    {
        Target target = search.Target;
        if (StopSearching(target) || (pageDepth < MaxPageDepth && page.Remaining == 0)) { yield break; }
        Uri uri = PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(offer.Uri);
        if (uri == null || search.Path.Contains(uri.AbsoluteUri)) { yield break; }
        bool driveFolderRequest = PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(uri);
        if (driveFolderRequest && (!search.AllowsGeneralLinks || offer.Kind != PlaylistCollectionDocumentKind.Download)) { yield break; }
        // 推測した候補と、Driveの一覧の取得は、失敗しても結果の分類に数えず、候補なしとして扱います。
        // 共有した要求の結果は対象ごとの由来で読むため、同じURLでも明示した対象だけが失敗を数えます。
        bool counted = !offer.Guessed && !driveFolderRequest;
        (string AbsoluteUri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind, PlaylistPackageCandidateRole? InferredFrom, bool Guessed) key =
            (uri.AbsoluteUri, offer.Role, offer.Kind, offer.InferredFrom, offer.Guessed);
        if (page.Depths.TryGetValue(key, out int visitedDepth) && visitedDepth >= pageDepth) { yield break; }
        page.Depths[key] = pageDepth;
        if (pageDepth < MaxPageDepth) { page.Remaining--; }
        search.Path.Add(uri.AbsoluteUri);

        try
        {
            string fallbackWorkId = offer.HtmlFallback?.WorkId;
            string fallbackFailedHost = offer.HtmlFallback?.FailedHost;
            if (fallbackWorkId != null && IsBmsSearchStopped(fallbackFailedHost))
            {
                target.RecordRejection(Rejection.Unavailable);
                yield break;
            }
            bool document = offer.Kind != PlaylistCollectionDocumentKind.Download;
            // 候補URIへの要求には固有の応答と保存名があります。転送された差分ページの再利用は、直接の要求がないときに限ります。
            if (bodyOnly && !requests.ContainsKey((uri.AbsoluteUri, false))
                && target.RedirectedDifferencePages.TryGetValue(uri.AbsoluteUri, out PlaylistCollectionPages read)
                && read.GetPage(offer.Kind) != null)
            {
                foreach (Task work in SearchPage(uri, read)) { yield return work; }
                yield break;
            }
            Hop hop;
            Payload payload;
            for (bool reopen = false; ; reopen = true)
            {
                do
                {
                    Task<Hop> request = GetHop(uri, offer, target, reopen, fallbackFailedHost);
                    yield return request;
                    if (StopSearching(target)) { yield break; }
                    hop = request.GetAwaiter().GetResult();
                    // API停止で切替だけを見送った結果は、同じURIを明示取得する対象には共有しません。
                }
                while (fallbackFailedHost == null && hop?.BmsSearchFallbackSuppressed == true);
                if (hop == null)
                {
                    // 手動取込みでは、応答なしを従来の取得失敗として数えます。
                    if (counted) { search.Failed = true; }
                    yield break;
                }
                if (counted)
                {
                    // 共有する要求結果は転送拒否を保持し、明示された文書の読取りでは照会失敗として数えます。
                    target.RecordRejection(document && hop.Rejection == Rejection.UnsupportedScheme ? Rejection.Unavailable : hop.Rejection);
                    search.UnsupportedScheme |= hop.Rejection == Rejection.UnsupportedScheme;
                    search.Failed |= hop.Rejection == Rejection.Unavailable;
                }
                if (hop.Content == null) { yield break; }
                yield return hop.Content;
                if (StopSearching(target)) { yield break; }
                payload = hop.Content.GetAwaiter().GetResult();
                if (fallbackWorkId != null || reopen || payload?.ReopenFor != (document || hop.DownloadPage ? BodyUse.Document : BodyUse.Download)) { break; }
            }
            if (fallbackWorkId != null && (!PlaylistUrlAcquisitionWorkflow.IsBmsSearchWorkPage(hop.ResponseUri, fallbackWorkId)
                || payload?.Page?.Download?.IsLegacyBmsSearchPage == true
                    && PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(hop.ResponseUri) != uri)) { yield break; }
            if (counted && !document && hop.FileName != null && (hop.DeclaredFileSizeExceeded || payload?.FileSizeExceeded == true))
            {
                search.BlockedBySizeLimit = true;
                target.RecordRejection(Rejection.SizeLimit);
            }
            if (counted && payload?.TransportFailed == true)
            {
                search.Failed = true;
                target.RecordRejection(Rejection.Unavailable);
            }
            if (fallbackWorkId == null && !document && hop.FileName != null && payload?.File != null)
            {
                string nameKey = GetInspectionKey(hop);
                while (payload.Inspections?.ContainsKey(nameKey) != true && payload.LastInspection is { IsCompleted: false } pending)
                {
                    yield return pending;
                    if (StopSearching(target)) { yield break; }
                }
                Task<PlaylistCollectionArtifact> inspection = GetInspection(payload, hop, offer.Source);
                yield return inspection;
                if (StopSearching(target)) { yield break; }
                PlaylistCollectionArtifact artifact = inspection.GetAwaiter().GetResult();
                if (artifact == null)
                {
                    if (counted)
                    {
                        search.Failed = true;
                        target.RecordRejection(Rejection.Content);
                    }
                    yield break;
                }
                if (bodyOnly)
                {
                    bool requireSelectedMd5 = RequiresSelectedMd5ForBody(offer.Role);
                    if (artifact.MatchesBody(target.Chart.Artifact, target.Md5, requireSelectedMd5))
                    {
                        target.Body = artifact;
                        target.BodyRequiresSelectedMd5 = requireSelectedMd5;
                    }
                    else if (counted) { target.RecordRejection(Rejection.Content); }
                }
                else if (search.Manual is { Md5: null } or { IsDependency: true } ? artifact.Md5s.Count > 0 : artifact.Md5s.Contains(target.Md5))
                {
                    target.Chart = new ChartMatch(artifact, offer.Role, relatedBodies, hop.FileName);
                }
                else if (counted)
                {
                    // Driveの一覧に載る書庫は、実MD5の不一致だけなら手動取込みでは要ブラウザーとします。明示された配布物は取得・検査の失敗と同じに数えます。
                    search.Failed |= offer.InferredFrom == null;
                    target.RecordRejection(Rejection.Content);
                }
                yield break;
            }
            if ((!document && !hop.DownloadPage) || payload?.Page == null) { yield break; }
            bool useAsDownloadPage = hop.DownloadPage && payload.File == null && !payload.FileSizeExceeded;
            foreach (Task work in SearchPage(hop.ResponseUri, payload.Page, useAsDownloadPage)) { yield return work; }
        }
        finally { search.Path.Remove(uri.AbsoluteUri); }

        IEnumerable<Task> SearchPage(Uri responseUri, PlaylistCollectionPages pages, bool useAsDownloadPage = false)
        {
            bool driveFolderPage = PlaylistUrlAcquisitionWorkflow.IsGoogleDriveEmbeddedFolderPageUri(responseUri);
            bool observeDifference = !bodyOnly && search.Manual == null && offer.Role == PlaylistPackageCandidateRole.Diff;
            if (pageDepth == 0 && !observeDifference) { yield break; }

            string finalUri = new UriBuilder(responseUri) { Fragment = string.Empty }.Uri.AbsoluteUri;
            bool redirected = finalUri != uri.AbsoluteUri;
            PlaylistCollectionPage download = pages.Download?.ForDownloadRequest(uri, responseUri);
            PlaylistCollectionPage inferredPage = offer.Kind == PlaylistCollectionDocumentKind.Download && search.AllowsGeneralLinks ? download : null;
            PlaylistGeneralDistributionLinks general = inferredPage?.GeneralDistributionLinks;
            IReadOnlyList<Uri> related = inferredPage?.RelatedLinks ?? [];
            IReadOnlyList<PlaylistCollectionPageLink> pageLinks = null;
            if (observeDifference)
            {
                // 差分の経路が深さの上限で終わるときも、解析できた本体候補は独立した開始点になります。
                if (redirected)
                {
                    // 同じ転送先でも入口によってHTMLと表などの応答が異なるため、用途ごとに最初の解析結果を保持します。
                    PlaylistCollectionPages previous = target.RedirectedDifferencePages.GetValueOrDefault(finalUri);
                    target.RedirectedDifferencePages[finalUri] = new(
                        previous?.Download ?? (useAsDownloadPage ? download : null),
                        previous?.TableHeader ?? pages.TableHeader,
                        previous?.TableData ?? pages.TableData,
                        previous?.VenueManifest ?? pages.VenueManifest);
                }
                pageLinks = pages.GetLinks(offer.Kind, target.Md5, offer.Role);
                target.ObservedUnsupportedBody |= !offer.Guessed && pages.HasUnsupportedScheme(offer.Kind, target.Md5, offer.Role, IsBodyCandidate);
                foreach (Offer start in PageOffers(pageLinks.Where(link => IsBodyCandidate(link.Role)),
                    offer.InferredFrom, PlaylistPackageCandidateRole.Body).Take(MaxLinksPerPagePath))
                {
                    target.ObservedBodyStarts.Add(start);
                }
                // 差分を指すDrive一覧の子は差分の役割を継ぎ、本体の独立した根拠にはならない。
                if (general != null && !driveFolderPage) { target.ObservedGeneralBodyPages.Add((general, offer.Source)); }
            }
            if (redirected && !search.Path.Add(finalUri)) { yield break; }
            try
            {
                if (pageDepth == 0 || page.Remaining == 0) { yield break; }
                bool EligibleRole(PlaylistPackageCandidateRole role) => bodyOnly ? IsBodyCandidate(role)
                    : offer.HtmlFallback != null
                        || RequiresSelectedMd5ForBody(offer.Role) || role == offer.Role || role == PlaylistPackageCandidateRole.Additional;
                PlaylistPackageCandidateRole intendedRole = bodyOnly ? PlaylistPackageCandidateRole.Body
                    : RequiresSelectedMd5ForBody(offer.Role) ? offer.InferredFrom ?? offer.Role : offer.Role;
                bool EligibleGeneralRole(PlaylistPackageCandidateRole role) => role == PlaylistPackageCandidateRole.Package
                    || RequiresSelectedMd5ForBody(intendedRole) || role == intendedRole || role == PlaylistPackageCandidateRole.Additional;
                Func<PlaylistPackageCandidateRole, bool> declaredFilter = offer.InferredFrom == null ? null : EligibleGeneralRole;
                if (offer.Guessed)
                {
                    // 推測したリンクからたどった先の未対応方式は、結果の分類に数えません。
                }
                else if (search.Manual == null)
                {
                    Func<PlaylistPackageCandidateRole, bool> eligible = declaredFilter ?? EligibleRole;
                    if (pages.HasUnsupportedScheme(offer.Kind, target.Md5, offer.Role, eligible))
                    {
                        if (!bodyOnly && !pages.HasUnsupportedScheme(offer.Kind, target.Md5, offer.Role, role => IsBodyCandidate(role) && eligible(role)))
                        {
                            target.ObservedUnsupportedDifference = true;
                        }
                        else { target.RecordRejection(Rejection.UnsupportedScheme); }
                    }
                }
                else if (offer.Kind == PlaylistCollectionDocumentKind.Download)
                {
                    search.UnsupportedScheme |= pages.Download?.HasOnlyUnsupportedSchemes(intendedRole) == true;
                }
                if (pageLinks == null || declaredFilter != null)
                {
                    pageLinks = pages.GetLinks(offer.Kind, target.Md5, offer.Role, declaredFilter);
                }
                foreach (Task work in SearchChildren(PageOffers(pageLinks.Where(link => EligibleRole(link.Role)),
                    offer.InferredFrom.HasValue ? intendedRole : null, intendedRole), deferred)) { yield return work; }
                if (SearchFinished(target, bodyOnly) || page.Remaining == 0 || general == null) { yield break; }
                IReadOnlyList<PlaylistCollectionPageLink> inferred = general.GetLinks(search.GetTitleKey(bodyOnly),
                    offer.Role, driveFolderPage ? EligibleRole : EligibleGeneralRole, token);
                foreach (Task work in SearchChildren(inferred.OrderBy(link => link.Role == PlaylistPackageCandidateRole.Additional)
                    .Select(link => new Offer(link.Uri, link.Role, link.Kind, offer.Source, intendedRole, Guessed: offer.Guessed || !driveFolderPage)),
                    deferred)) { yield return work; }
            }
            finally
            {
                if (redirected) { search.Path.Remove(finalUri); }
            }

            IEnumerable<Offer> PageOffers(IEnumerable<PlaylistCollectionPageLink> links,
                PlaylistPackageCandidateRole? explicitInference, PlaylistPackageCandidateRole relatedInference)
                => links.Select(link => new Offer(link.Uri, link.Role, link.Kind, offer.Source, explicitInference, offer.Guessed))
                    .Concat(related.Select(uri => new Offer(uri, PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download,
                        offer.Source, relatedInference, Guessed: true)))
                    .OrderBy(CandidatePriority);
        }

        IEnumerable<Task> SearchChildren(IEnumerable<Offer> children, List<DeferredOffers> deferredOffers)
        {
            List<Offer> additional = null;
            foreach (Offer child in children)
            {
                if (deferredOffers != null && child.Role == PlaylistPackageCandidateRole.Additional)
                {
                    (additional ??= []).Add(child);
                    continue;
                }
                foreach (Task work in SearchOffer(search, child, relatedBodies, pageDepth - 1, bodyOnly, page, deferredOffers)) { yield return work; }
                if (SearchFinished(target, bodyOnly) || page.Remaining == 0) { yield break; }
            }
            if (additional != null)
            {
                // 候補をまだ数えず、再開する枝が元の枠と残り段数を引き継ぎます。
                deferredOffers.Add(new DeferredOffers(additional, page, pageDepth - 1, [.. search.Path]));
            }
        }
    }

    private async Task ApplyReadyAsync(Queue<Target> prepared, Stage expected, int limit, Queue<SearchItem> ready)
    {
        var chosen = new List<Target>();
        bool keepUnresolved = expected != Stage.ChartReady;
        while (chosen.Count < limit && !token.IsCancellationRequested && prepared.TryDequeue(out Target target))
        {
            if (target.Stage != expected) { continue; }
            if (MarkAlreadyOwned(target)) { target.Stage = Stage.Done; }
            else { chosen.Add(target); }
        }
        if (chosen.Count == 0 || token.IsCancellationRequested) { return; }

        if (!keepUnresolved) { IncludeCompanionCharts(chosen); }
        chosen.Sort((first, second) => first.Index.CompareTo(second.Index));
        using Activity activity = BeginActivity(PlaylistCollectionStage.Install, null, null);
        await ApplyAsync(chosen, keepUnresolved, token, ready).ConfigureAwait(false);
        if (keepUnresolved && !installFailed && !token.IsCancellationRequested)
        {
            foreach (Target target in chosen.Where(target => target.Stage == Stage.BodyReady)) { prepared.Enqueue(target); }
        }
    }

    private async Task FinalizeAcquiredAsync(Target[] targets)
    {
        using Activity activity = BeginActivity(PlaylistCollectionStage.Install, null, null, finalizing: true);
        IReadOnlyCollection<PlaylistCollectionArtifact> acquired = await InspectAcquiredPackagesAsync().ConfigureAwait(false);
        var chosen = new List<Target>();
        foreach (Target target in targets)
        {
            shutdownToken.ThrowIfCancellationRequested();
            if (target.Stage != Stage.Done && target.Chart != null && !MarkAlreadyOwned(target)) { chosen.Add(target); }
        }
        await ApplyAsync(chosen, keepUnresolved: true, shutdownToken, acquired: acquired).ConfigureAwait(false);
    }

    private async Task ApplyAsync(List<Target> chosen, bool keepUnresolved, CancellationToken applyToken, Queue<SearchItem> ready = null,
        IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null)
    {
        if ((chosen.Count == 0 && acquired?.Count is not > 0) || applyToken.IsCancellationRequested) { return; }
        PlaylistCollectionInstallChoice[] choices = [.. chosen.Select(target => new PlaylistCollectionInstallChoice(
            target.Md5, target.Chart.Artifact, target.Body, target.BodyRequiresSelectedMd5))];
        PlaylistCollectionInstallResult result = await CollectionInstall.ApplyAsync(choices, keepUnresolved, applyToken, acquired).ConfigureAwait(false);
        installFailed = result.Failure != null;
        foreach (Target target in chosen)
        {
            if (result.AlreadyOwned.Contains(target.Md5)) { SetOutcome(target, Outcome.AlreadyOwned); }
            else if (result.Owned.Contains(target.Md5) || result.NewlyOwnedPackageMd5s.Contains(target.Md5)) { SetOutcome(target, Outcome.Installed); }
            else
            {
                bool isPending = result.Pending.Contains(target.Md5);
                if (isPending) { SetOutcome(target, Outcome.Pending); }
                else if (applyToken.IsCancellationRequested || result.Failure != null || result.DeferredBodyMd5s.Contains(target.Md5)) { continue; }
                else if (!keepUnresolved)
                {
                    target.Stage = Stage.BodySearch;
                    ready.Enqueue(new SearchItem(target, Stage.BodySearch, FindBody(target).GetEnumerator()));
                    continue;
                }
                else { SetOutcome(target, Outcome.Missing); }
            }
            target.Stage = Stage.Done;
        }
        // 採用した本体の実導入で、Applyの明示入力に無い選択譜面も所持が確定することがあります。
        foreach (string md5 in result.NewlyOwnedPackageMd5s)
        {
            if (!selected.TryGetValue(md5, out Target target))
            {
                additionalInstalled.Add(md5);
                additionalPending.Remove(md5);
            }
            else if (target.Outcome is not (Outcome.AlreadyOwned or Outcome.Installed))
            {
                target.Stage = Stage.Done;
                SetOutcome(target, Outcome.Installed);
            }
        }
        if (acquired != null && result.Failure == null && !applyToken.IsCancellationRequested)
        {
            additionalPending.Clear();
        }
        foreach (string md5 in result.PendingPackageMd5s)
        {
            if (!selected.TryGetValue(md5, out Target target))
            {
                if (!additionalInstalled.Contains(md5)) { additionalPending.Add(md5); }
            }
            else
            {
                target.HasConfirmedPending = true;
            }
        }
    }

    private void IncludeCompanionCharts(List<Target> chosen)
    {
        // 実体ごとの譜面集合を一度だけ参照し、索引から現在の選択に含まれる譜面を拾います。
        var batch = new HashSet<Target>(chosen);
        var inspected = new HashSet<PlaylistCollectionArtifact>();
        int originallyPrepared = chosen.Count;
        for (int index = 0; index < originallyPrepared; index++)
        {
            PlaylistCollectionArtifact artifact = chosen[index].Chart.Artifact;
            if (!inspected.Add(artifact)) { continue; }
            foreach (string md5 in artifact.Md5s)
            {
                if (!selected.TryGetValue(md5, out Target target) || batch.Contains(target)
                    || (target.Stage is Stage.BodySearch or Stage.BodyReady)
                    || (target.Stage == Stage.Done && target.Outcome != Outcome.Missing))
                {
                    continue;
                }
                if (token.IsCancellationRequested) { return; }
                if (MarkAlreadyOwned(target))
                {
                    target.Stage = Stage.Done;
                    continue;
                }
                // 所持が未確定の間も、対象自身の探索で新しい要求を開始しないよう予約します。
                target.Stage = Stage.ChartReady;
                target.Chart = new ChartMatch(artifact, chosen[index].Chart.Role, []);
                SetOutcome(target, Outcome.Unfinished);
                batch.Add(target);
                chosen.Add(target);
            }
        }
    }

    private bool StopSearching(Target target) => token.IsCancellationRequested || MarkAlreadyOwned(target);

    private bool MarkAlreadyOwned(Target target)
    {
        if (selected == null || !CollectionInstall.IsOwned(target.Md5)) { return false; }
        SetOutcome(target, Outcome.AlreadyOwned);
        return true;
    }
}
