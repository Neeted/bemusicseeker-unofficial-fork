using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.Models.BmsLibraryInternal;
using Ribbit.Net;

namespace BeMusicSeeker.ViewModels;

internal sealed partial class PlaylistCollectionWorkflow
{
    private const string BmsSearchSource = PlaylistExternalPackageLookupService.BmsSearch;

    private readonly Dictionary<string, BmsSearchRequest<PlaylistBmsSearchWork>> bmsSearchWorks = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Title, string Artist), BmsSearchRequest<IReadOnlyList<PlaylistBmsSearchWork>>> bmsSearchQueries = [];

    private sealed record BmsSearchRequest<T>(ConcurrentQueue<Target> Targets, Task<BmsSearchMetadata<T>> Task) where T : class;

    private sealed record BmsSearchMetadata<T>(T Value = null, Rejection Rejection = Rejection.NoCandidate,
        string Host = null, bool CanUseHtml = false, bool NoDemand = false) where T : class;

    private IEnumerable<Task> PrepareLookupOffers(Target target, string source, LookupResult result, bool bodyOnly, Action<Offer[]> receive)
    {
        IEnumerable<Offer> indexed = result.Candidates.Select(candidate =>
            new Offer(candidate.DownloadUri, candidate.Role, PlaylistCollectionDocumentKind.Download, source));
        if (result.Pattern?.WorkId is not { } id)
        {
            receive([.. indexed]);
            yield break;
        }

        BmsSearchMetadata<PlaylistBmsSearchWork> metadata = null;
        foreach (Task work in ReadSharedBmsSearchMetadata(bmsSearchWorks, id, target,
            (maySend, request) => providers.LookupBmsSearchWorkAsync(id, maySend, token, request), value => metadata = value)) { yield return work; }
        if (StopSearching(target)) { yield break; }
        target.RecordRejection(metadata.Rejection);
        if (metadata.Value is { } match)
        {
            PlaylistCollectionPage distribution = match.Distribution;
            if (distribution.HasUnsupportedScheme(target.Md5, PlaylistPackageCandidateRole.Body, role => !bodyOnly || IsBodyCandidate(role)))
            {
                target.RecordRejection(Rejection.UnsupportedScheme);
            }
            // APIの配布URLは、それぞれが取得元の示した開始点です。作品情報の仮想の一段を加えません。
            receive([.. ReadDistributionOffers(distribution, target.Md5, source, guessed: false), .. indexed]);
        }
        else if (metadata.CanUseHtml && !IsBmsSearchStopped(metadata.Host))
        {
            receive([new(PlaylistUrlAcquisitionWorkflow.BuildBmsSearchWorkPageUri(id), PlaylistPackageCandidateRole.Body,
                PlaylistCollectionDocumentKind.Download, source, HtmlFallback: new(id, metadata.Host)), .. indexed]);
        }
        else
        {
            receive([.. indexed]);
        }
    }

    private static IEnumerable<Offer> ReadDistributionOffers(PlaylistCollectionPage distribution, string md5, string source, bool guessed)
    {
        foreach (PlaylistCollectionPageLink link in distribution.GetLinks(md5, PlaylistPackageCandidateRole.Body))
        {
            yield return new Offer(link.Uri, link.Role, link.Kind, source, Guessed: guessed);
        }
        foreach (Uri uri in distribution.RelatedLinks)
        {
            yield return new Offer(uri, PlaylistPackageCandidateRole.Package, PlaylistCollectionDocumentKind.Download,
                source, PlaylistPackageCandidateRole.Body, Guessed: true, WorkRelated: true);
        }
    }

    private IEnumerable<Task> SearchBmsSearchWorks(CandidateSearch search, bool bodyOnly)
    {
        Target target = search.Target;
        if (!options.EnabledCollectionSources.Contains(BmsSearchSource) || StopSearching(target)) { yield break; }
        (string Title, string Artist) acquired = ReadAcquiredMetadata(target);
        (string Title, string Artist, string TitleKey, string ArtistKey)? pair = InstallEstimationMetadataNormalizer.BuildSearchPair(acquired.Title, acquired.Artist)
            ?? InstallEstimationMetadataNormalizer.BuildSearchPair(target.BmsSearchPattern?.Title, target.BmsSearchPattern?.Artist)
            ?? InstallEstimationMetadataNormalizer.BuildSearchPair(target.RawTitle, target.RawArtist);
        if (pair is not { } term) { yield break; }

        string artist = term.Artist;
        string artistKey = term.ArtistKey;
        while (true)
        {
            BmsSearchMetadata<IReadOnlyList<PlaylistBmsSearchWork>> metadata = null;
            foreach (Task work in ReadSharedBmsSearchMetadata(bmsSearchQueries, (term.TitleKey, artistKey), target,
                (maySend, work) => providers.SearchBmsSearchWorksAsync(term.Title, artist, maySend, token, work), result => metadata = result))
            {
                yield return work;
            }
            if (StopSearching(target) || metadata.Value == null) { yield break; }

            Offer[] offers = [.. metadata.Value.Where(work => MatchesSearch(work, term.TitleKey, term.ArtistKey))
                .SelectMany(work => ReadDistributionOffers(work.Distribution, target.Md5, BmsSearchSource, guessed: true))
                .Where(offer => !bodyOnly || IsBodyCandidate(offer.Role))];
            if (offers.Length > 0)
            {
                foreach (Task work in SearchRoots(search, offers, bodyOnly)) { yield return work; }
                yield break;
            }
            if (artistKey.Length == 0) { yield break; }
            artist = artistKey = string.Empty;
        }
    }

    private static bool MatchesSearch(PlaylistBmsSearchWork work, string titleKey, string artistKey)
        => work.SearchKey is { } key && key.Title == titleKey && (artistKey.Length == 0 || key.Artist == artistKey);

    private IEnumerable<Task> ReadSharedBmsSearchMetadata<TKey, T>(Dictionary<TKey, BmsSearchRequest<T>> cache, TKey key, Target target,
        Func<Func<Uri, bool>, WorkAdmission.Work, Task<T>> request, Action<BmsSearchMetadata<T>> receive) where T : class
    {
        while (!StopSearching(target))
        {
            if (!cache.TryGetValue(key, out BmsSearchRequest<T> current))
            {
                var subscribers = new ConcurrentQueue<Target>();
                subscribers.Enqueue(target);
                Task<BmsSearchMetadata<T>> task = StartWork(work => FetchBmsSearchMetadataAsync(request, subscribers, work));
                cache.Add(key, current = new(subscribers, task));
            }
            else if (!current.Task.IsCompleted) { current.Targets.Enqueue(target); }

            yield return current.Task;
            if (StopSearching(target)) { yield break; }
            BmsSearchMetadata<T> metadata = current.Task.GetAwaiter().GetResult();
            if (!metadata.NoDemand)
            {
                receive(metadata);
                yield break;
            }
            // 送信直前に全対象が不要になった応答を、後から参加した有効な対象に確定しません。
            if (cache.TryGetValue(key, out BmsSearchRequest<T> cached) && ReferenceEquals(cached, current)) { cache.Remove(key); }
        }
    }

    private async Task<BmsSearchMetadata<T>> FetchBmsSearchMetadataAsync<T>(Func<Func<Uri, bool>, WorkAdmission.Work, Task<T>> request,
        ConcurrentQueue<Target> subscribers, WorkAdmission.Work work) where T : class
    {
        Target current = null;
        Activity activity = null;
        bool noDemand = false;
        void EndActivity()
        {
            activity?.Dispose();
            activity = null;
        }
        work.PauseActivity = EndActivity;

        bool MaySend(Uri destination)
        {
            try
            {
                current = subscribers.FirstOrDefault(target => target.Stage is Stage.ChartSearch or Stage.ChartReady or Stage.BodySearch
                    && !CollectionInstall.IsOwned(target.Md5));
                if (current == null)
                {
                    noDemand = true;
                    return false;
                }
                activity ??= BeginActivity(PlaylistCollectionStage.Lookup, BmsSearchSource, current.Md5);
                return true;
            }
            catch (Exception failure) { throw new InvalidOperationException("BMS SEARCH could not check send permission.", failure); }
        }

        try
        {
            T value = await request(MaySend, work).ConfigureAwait(false);
            return new(value, work.WasStopped ? Rejection.Unavailable : Rejection.NoCandidate, NoDemand: noDemand);
        }
        catch (OperationCanceledException failure) when (PlaylistUrlAcquisitionWorkflow.IsCollectionTransportCancellation(failure, token))
        {
            return new();
        }
        catch (Exception failure) when (IsCandidateFailure(failure))
        {
            string host = GetHttpHost((failure as AppHttpRequestException)?.ResponseUri) ?? work.LastSentHost
                ?? PlaylistExternalPackageLookupService.GetLookupHost(BmsSearchSource);
            Rejection rejection = RecordCandidateFailure(current?.Md5, BmsSearchSource, host, failure: failure);
            bool temporary = failure is HttpRequestException
            {
                StatusCode: HttpStatusCode.InternalServerError
                    or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout
            }
                or OperationCanceledException { InnerException: TimeoutException }
                || AppHttpClient.IsCollectionConnectionFailure(failure, readingBody: true);
            return new(Rejection: rejection, Host: host, CanUseHtml: temporary && !work.WasStopped && !token.IsCancellationRequested);
        }
        finally { EndActivity(); }
    }

    private bool IsBmsSearchStopped(string host)
        => admission.IsStopped(host) || admission.IsStopped(PlaylistExternalPackageLookupService.GetLookupHost(BmsSearchSource));
}
