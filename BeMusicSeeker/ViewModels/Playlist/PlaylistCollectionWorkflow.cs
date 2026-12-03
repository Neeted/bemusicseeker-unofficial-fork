using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BeMusicSeeker.Models;

namespace BeMusicSeeker.ViewModels;

/// <summary>一つの選択行の本体・差分URLです。同じMD5の行が複数あっても組を保持します。</summary>
internal sealed record PlaylistCollectionRowUrls(Uri Body, Uri Diff);

/// <summary>明示された列のURL、役割、実譜面の照合条件です。依存本体の取得では対象差分のMD5を要求しません。</summary>
internal sealed record PlaylistManualUrlTarget(Uri Url, string Md5, PlaylistPackageCandidateRole Role, bool IsDependency);

/// <summary>実譜面を確認した配布物と、導入の表示に使う配布名です。</summary>
internal sealed record PlaylistManualDownload(PlaylistCollectionArtifact Artifact, string FileName);

/// <summary>明示されたURLの試行結果です。選択済みなら、別の候補は試しません。</summary>
internal sealed record PlaylistManualUrlResult(PlaylistUrlDownloadResultKind Kind, PlaylistManualDownload Download = null, bool UnsupportedScheme = false);

/// <summary>選択順に一意にした譜面と、選択行ごとの取得元です。</summary>
internal sealed record PlaylistCollectionTarget(string Md5, IReadOnlyList<PlaylistCollectionRowUrls> Rows);

/// <summary>収集の確定結果です。保留・未取得と、取消により未処理の譜面を区別します。</summary>
internal sealed record PlaylistCollectionResult(int Total, int AlreadyOwned, int Installed, int Pending,
    int Missing, int Canceled, bool Busy, int AdditionalInstalled = 0, int AdditionalPending = 0);

/// <summary>確定した件数と、処理や回収が完了できなかった原因を、終端で独立して通知します。</summary>
internal sealed record PlaylistCollectionExecution(PlaylistCollectionResult Result, Exception Failure);

/// <summary>並行する作業を表示へ渡す、順序付きのスナップショットです。</summary>
internal sealed record PlaylistCollectionProgress(long Revision, int Completed, IReadOnlyList<PlaylistCollectionActivity> Activities);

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

    private enum Outcome { Unfinished, AlreadyOwned, Installed, Pending, Missing, Canceled }
    private enum Stage { NotStarted, ManualSearch, ChartSearch, ChartReady, BodySearch, BodyReady, Deferred, Done }

    private sealed class Target(PlaylistCollectionTarget input, int index)
    {
        internal int Index => index;
        internal string Md5 => input.Md5;
        internal IReadOnlyList<PlaylistCollectionRowUrls> Rows => input.Rows;
        internal Outcome Outcome { get; set; }
        // 同梱作品の保留が確定した後も、対象自身の探索と導入は続けます。
        internal bool HasConfirmedPending { get; set; }
        internal ChartMatch Chart { get; set; }
        internal PlaylistCollectionArtifact Body { get; set; }
        internal bool BodyRequiresSelectedMd5 { get; set; }
        internal volatile Stage Stage;
        internal HashSet<LookupRequest> ReadLookups { get; } = [];
        internal Dictionary<LookupRequest, Task<IReadOnlyList<PlaylistExternalPackageLookupResult>>> PendingLookups { get; set; }
        internal List<Offer> ObservedBodies { get; } = [];
    }

    private sealed class CandidateSearch(Target target)
    {
        internal Target Target { get; } = target;
        internal PlaylistManualUrlTarget Manual { get; init; }
        internal bool BlockedBySizeLimit { get; set; }
        internal bool UnsupportedScheme { get; set; }
        internal bool Failed { get; set; }
        internal HashSet<string> Path { get; } = new(StringComparer.Ordinal);
    }

    private sealed class PagePath
    {
        internal int Remaining { get; set; } = MaxLinksPerPagePath;
        internal Dictionary<(string Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind), int> Depths { get; } = [];
    }

    private sealed record LookupRequest(string Source, PlaylistCollectionRowUrls Row);

    private sealed record Offer(Uri Uri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind, string Source);

    private sealed record ChartMatch(PlaylistCollectionArtifact Artifact, PlaylistPackageCandidateRole Role, IReadOnlyList<Offer> Bodies, string FileName = null);

    private IPlaylistCollectionInstallSession CollectionInstall => (IPlaylistCollectionInstallSession)install;

    private readonly Dictionary<string, List<Offer>> gingerHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> additionalInstalled = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> additionalPending = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<string, Target> selected;
    private bool busy;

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
                var target = new Target(new PlaylistCollectionTarget(input.Md5, []), index) { Stage = Stage.ManualSearch };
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
            foreach (Task work in SearchGroup(search, offers, [], MaxPageDepth)) { yield return work; }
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

    /// <summary>実行中の取得を合流し、段階ごとに採択した入力だけを導入へ渡します。</summary>
    internal async Task<PlaylistCollectionExecution> RunAsync(IReadOnlyList<PlaylistCollectionTarget> inputs, CancellationToken cancellationToken)
    {
        Target[] targets = inputs.Select((input, index) => new Target(input, index)).ToArray();
        selected = targets.ToDictionary(target => target.Md5, StringComparer.OrdinalIgnoreCase);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        token = stop.Token;
        Exception operationFailure = null;
        try
        {
            await SearchAndApplyAsync(EnumerateChartSearches(targets), options.CollectionConcurrency, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || busy)
        {
            // 開始済み作業の合流と、各Applyが返した確定事実は上記の境界で扱います。
        }
        catch (Exception failure) { operationFailure = failure; }

        if (!stagedFiles.IsEmpty)
        {
            try { await transfer.ReclaimStagedFilesAsync(stagedFiles.Keys.ToArray()).ConfigureAwait(false); }
            catch (Exception cleanupFailure)
            {
                operationFailure = operationFailure == null ? cleanupFailure : new AggregateException(operationFailure, cleanupFailure);
            }
        }

        foreach (Target target in targets)
        {
            if (target.HasConfirmedPending && target.Outcome is (Outcome.Unfinished or Outcome.Missing))
            {
                SetOutcome(target, Outcome.Pending);
            }
            else if (target.Outcome == Outcome.Unfinished)
            {
                SetOutcome(target, cancellationToken.IsCancellationRequested ? Outcome.Canceled : Outcome.Missing);
            }
        }
        PublishProgress(() => completed = targets.Length);
        var result = new PlaylistCollectionResult(targets.Length,
            targets.Count(target => target.Outcome == Outcome.AlreadyOwned),
            targets.Count(target => target.Outcome == Outcome.Installed),
            targets.Count(target => target.Outcome == Outcome.Pending),
            targets.Count(target => target.Outcome == Outcome.Missing),
            targets.Count(target => target.Outcome == Outcome.Canceled),
            busy, additionalInstalled.Count, additionalPending.Count);
        return new PlaylistCollectionExecution(result, operationFailure);
    }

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
                    foreach (Task work in SearchGroup(search, hints.ToArray(), [], MaxPageDepth)) { yield return work; }
                    if (target.Chart != null || StopSearching(target)) { yield break; }
                }
            }
            if (target.ReadLookups.Contains(request)) { continue; }
            Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> lookup = GetLookup(target, request);
            yield return lookup;
            if (StopSearching(target)) { yield break; }
            IReadOnlyList<PlaylistExternalPackageLookupResult> results = ReadLookup(target, request, lookup);
            Offer[] offers = CreateOffers(request.Source, results);
            if (request.Source == "GingerRush") { RememberGingerHints(results, offers); }
            foreach (Task work in SearchGroup(search, offers, [], MaxPageDepth)) { yield return work; }
            if (target.Chart != null || StopSearching(target)) { yield break; }
        }
        if (!StopSearching(target)) { SetOutcome(target, Outcome.Missing); }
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

    private Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> GetLookup(Target target, LookupRequest request)
    {
        target.PendingLookups ??= [];
        if (target.PendingLookups.TryGetValue(request, out Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> lookup))
        {
            return lookup;
        }
        lookup = StartWork(() => LookupAsync(request.Source, target, request.Row));
        target.PendingLookups.Add(request, lookup);
        return lookup;
    }

    private static IReadOnlyList<PlaylistExternalPackageLookupResult> ReadLookup(Target target, LookupRequest request,
        Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> lookup)
    {
        target.PendingLookups.Remove(request);
        target.ReadLookups.Add(request);
        return lookup.GetAwaiter().GetResult();
    }

    private static Offer[] CreateOffers(string source, IReadOnlyList<PlaylistExternalPackageLookupResult> results)
        => [.. results.Select(result => new Offer(result.DownloadUri, result.Role, PlaylistCollectionDocumentKind.Download, source))];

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
        bool requireSelectedMd5 = target.Chart.Role == PlaylistPackageCandidateRole.Package;
        if (target.Chart.Artifact.MatchesBody(target.Chart.Artifact, target.Md5, requireSelectedMd5))
        {
            target.Body = target.Chart.Artifact;
            target.BodyRequiresSelectedMd5 = requireSelectedMd5;
            yield break;
        }

        var search = new CandidateSearch(target);
        foreach (Offer offer in target.Chart.Bodies.Concat(target.ObservedBodies))
        {
            foreach (Task work in SearchOffer(search, offer, [], MaxPageDepth, bodyOnly: true)) { yield return work; }
            if (target.Body != null || StopSearching(target)) { yield break; }
        }

        foreach (LookupRequest request in EnumerateLookups(target))
        {
            if (StopSearching(target)) { yield break; }
            if (target.ReadLookups.Contains(request)) { continue; }
            Task<IReadOnlyList<PlaylistExternalPackageLookupResult>> lookup = GetLookup(target, request);
            yield return lookup;
            if (StopSearching(target)) { yield break; }
            foreach (Offer offer in CreateOffers(request.Source, ReadLookup(target, request, lookup))
                .Where(offer => IsBodyCandidate(offer.Role)))
            {
                foreach (Task work in SearchOffer(search, offer, [], MaxPageDepth, bodyOnly: true)) { yield return work; }
                if (target.Body != null || StopSearching(target)) { yield break; }
            }
        }
    }

    private static bool IsBodyCandidate(PlaylistPackageCandidateRole role)
        => role is PlaylistPackageCandidateRole.Body or PlaylistPackageCandidateRole.Package;

    private IEnumerable<Task> SearchGroup(CandidateSearch search, IReadOnlyList<Offer> offers,
        IReadOnlyList<Offer> inheritedBodies, int pageDepth, PagePath page = null)
    {
        Offer[] bodies = [.. offers.Where(offer => offer.Role == PlaylistPackageCandidateRole.Body)];
        if (search.Manual == null) { search.Target.ObservedBodies.AddRange(bodies); }
        Offer[] related = [.. inheritedBodies, .. bodies];
        IEnumerable<Offer> chartOffers = offers.Where(offer => offer.Role == PlaylistPackageCandidateRole.Diff)
            .Concat(offers.Where(offer => offer.Role != PlaylistPackageCandidateRole.Diff));
        foreach (Offer offer in chartOffers)
        {
            foreach (Task work in SearchOffer(search, offer, related, pageDepth, bodyOnly: false, page)) { yield return work; }
            if (search.Target.Chart != null || StopSearching(search.Target) || page?.Remaining == 0) { yield break; }
        }
    }

    private IEnumerable<Task> SearchOffer(CandidateSearch search, Offer offer, IReadOnlyList<Offer> relatedBodies,
        int pageDepth, bool bodyOnly, PagePath page = null)
    {
        Target target = search.Target;
        if (StopSearching(target) || page?.Remaining == 0) { yield break; }
        Uri uri = PlaylistUrlAcquisitionWorkflow.NormalizeCollectionRequest(offer.Uri);
        if (uri == null || search.Path.Contains(uri.AbsoluteUri)) { yield break; }
        bool isRoot = page == null;
        page ??= new PagePath();
        (string AbsoluteUri, PlaylistPackageCandidateRole Role, PlaylistCollectionDocumentKind Kind) key = (uri.AbsoluteUri, offer.Role, offer.Kind);
        if (page.Depths.TryGetValue(key, out int visitedDepth) && visitedDepth >= pageDepth) { yield break; }
        page.Depths[key] = pageDepth;
        if (!isRoot) { page.Remaining--; }
        search.Path.Add(uri.AbsoluteUri);

        string finalPageKey = null;
        try
        {
            bool document = offer.Kind != PlaylistCollectionDocumentKind.Download;
            Hop hop;
            Payload payload;
            for (bool reopen = false; ; reopen = true)
            {
                Task<Hop> request = GetHop(uri, offer, target, reopen);
                yield return request;
                if (StopSearching(target)) { yield break; }
                hop = request.GetAwaiter().GetResult();
                if (hop == null) { search.Failed = true; yield break; }
                search.UnsupportedScheme |= hop.UnsupportedScheme;
                if (hop.Content == null) { yield break; }
                yield return hop.Content;
                if (StopSearching(target)) { yield break; }
                payload = hop.Content.GetAwaiter().GetResult();
                if (reopen || payload?.ReopenFor != (document || hop.DownloadPage ? BodyUse.Document : BodyUse.Download)) { break; }
            }
            search.BlockedBySizeLimit |= !document && hop.FileName != null
                && (hop.DeclaredFileSizeExceeded || payload?.FileSizeExceeded == true);
            if (!document && hop.FileName != null && payload?.File != null)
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
                if (artifact == null) { search.Failed = true; yield break; }
                if (bodyOnly)
                {
                    bool requireSelectedMd5 = offer.Role == PlaylistPackageCandidateRole.Package;
                    if (artifact.MatchesBody(target.Chart.Artifact, target.Md5, requireSelectedMd5))
                    {
                        target.Body = artifact;
                        target.BodyRequiresSelectedMd5 = requireSelectedMd5;
                    }
                }
                else if (search.Manual is { Md5: null } or { IsDependency: true } ? artifact.Md5s.Count > 0 : artifact.Md5s.Contains(target.Md5))
                {
                    target.Chart = new ChartMatch(artifact, offer.Role, relatedBodies, hop.FileName);
                }
                else { search.Failed = true; }
                yield break;
            }
            if ((!document && !hop.DownloadPage) || payload?.Page == null || pageDepth == 0 || page.Remaining == 0) { yield break; }

            string finalUri = new UriBuilder(hop.ResponseUri) { Fragment = string.Empty }.Uri.AbsoluteUri;
            if (finalUri != uri.AbsoluteUri)
            {
                if (!search.Path.Add(finalUri)) { yield break; }
                finalPageKey = finalUri;
            }
            if (!document && search.Manual is { } manual)
            {
                search.UnsupportedScheme |= payload.Page.Download?.HasOnlyUnsupportedSchemes(manual.Role) == true;
            }
            IReadOnlyList<PlaylistCollectionPageLink> pageLinks = payload.Page.GetLinks(offer.Kind, target.Md5, offer.Role);
            Offer ToOffer(PlaylistCollectionPageLink link) => new(link.Uri, link.Role, link.Kind, offer.Source);
            if (!bodyOnly && search.Manual == null && offer.Role == PlaylistPackageCandidateRole.Diff)
            {
                // 差分探索では本体へ要求を送りません。本体が必要と確定した際の候補だけを保持します。
                Offer[] bodies = [.. pageLinks.Where(link => link.Role == PlaylistPackageCandidateRole.Body).Take(MaxLinksPerPagePath).Select(ToOffer)];
                target.ObservedBodies.AddRange(bodies);
                relatedBodies = [.. relatedBodies, .. bodies];
            }
            IEnumerable<PlaylistCollectionPageLink> eligible = bodyOnly
                ? pageLinks.Where(link => IsBodyCandidate(link.Role))
                : offer.Role == PlaylistPackageCandidateRole.Package ? pageLinks.OrderByDescending(link => link.Role == PlaylistPackageCandidateRole.Diff)
                    : pageLinks.Where(link => link.Role == offer.Role);
            Offer[] links = [.. eligible.Take(page.Remaining).Select(ToOffer)];
            if (bodyOnly)
            {
                foreach (Offer child in links)
                {
                    foreach (Task work in SearchOffer(search, child, [], pageDepth - 1, bodyOnly: true, page)) { yield return work; }
                    if (target.Body != null || StopSearching(target) || page.Remaining == 0) { yield break; }
                }
            }
            else
            {
                foreach (Task work in SearchGroup(search, links, relatedBodies, pageDepth - 1, page)) { yield return work; }
            }
        }
        finally
        {
            search.Path.Remove(uri.AbsoluteUri);
            if (finalPageKey != null) { search.Path.Remove(finalPageKey); }
        }
    }

    private async Task ApplyReadyAsync(Queue<Target> prepared, Stage expected, int limit, Queue<SearchItem> ready,
        IReadOnlyCollection<PlaylistCollectionArtifact> acquired = null)
    {
        var chosen = new List<Target>();
        bool keepUnresolved = expected != Stage.ChartReady;
        while (chosen.Count < limit && prepared.TryDequeue(out Target target))
        {
            if (target.Stage != expected) { continue; }
            if (StopSearching(target)) { target.Stage = Stage.Done; }
            else { chosen.Add(target); }
        }
        if ((chosen.Count == 0 && acquired?.Count is not > 0) || token.IsCancellationRequested) { return; }

        if (!keepUnresolved) { IncludeCompanionCharts(chosen); }
        chosen.Sort((first, second) => first.Index.CompareTo(second.Index));
        PlaylistCollectionInstallChoice[] choices = [.. chosen.Select(target => new PlaylistCollectionInstallChoice(
            target.Md5, target.Chart.Artifact, target.Body, target.BodyRequiresSelectedMd5))];

        using Activity activity = BeginActivity(PlaylistCollectionStage.Install, null, null);
        if (token.IsCancellationRequested) { return; }
        PlaylistCollectionInstallResult result = await CollectionInstall.ApplyAsync(choices, keepUnresolved, token, acquired).ConfigureAwait(false);
        foreach (Target target in chosen)
        {
            if (result.AlreadyOwned.Contains(target.Md5)) { SetOutcome(target, Outcome.AlreadyOwned); }
            else if (result.Owned.Contains(target.Md5) || result.NewlyOwnedPackageMd5s.Contains(target.Md5)) { SetOutcome(target, Outcome.Installed); }
            else
            {
                bool isPending = result.Pending.Contains(target.Md5);
                if (isPending) { SetOutcome(target, Outcome.Pending); }
                if (!isPending && !keepUnresolved && !result.Busy && !result.Failed && !token.IsCancellationRequested)
                {
                    target.Stage = Stage.BodySearch;
                    ready.Enqueue(new SearchItem(target, Stage.BodySearch, FindBody(target).GetEnumerator()));
                    continue;
                }
                else if (!isPending && !token.IsCancellationRequested)
                {
                    SetOutcome(target, Outcome.Missing);
                }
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
        if (acquired != null && !result.Busy && !result.Failed && !token.IsCancellationRequested)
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
        busy = result.Busy;
        if (result.Failed) { throw new InvalidOperationException("Playlist collection install failed."); }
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
                if (StopSearching(target))
                {
                    target.Stage = Stage.Done;
                    if (token.IsCancellationRequested) { return; }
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

    private bool StopSearching(Target target)
    {
        if (token.IsCancellationRequested) { return true; }
        if (selected == null || !CollectionInstall.IsOwned(target.Md5)) { return false; }
        SetOutcome(target, Outcome.AlreadyOwned);
        return true;
    }
}
