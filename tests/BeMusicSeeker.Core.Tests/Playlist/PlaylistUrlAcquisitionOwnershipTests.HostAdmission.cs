using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using Ribbit.Net;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>作品照会の実GETはパターン照会の開始から設定の間隔の1ms前では進まず、間隔ちょうどで送信されます。</summary>
    /// <remarks>
    /// 既定値（600ms）、同時取得数5と間隔1000ms、間隔0を確認します。間隔0では時計を進めずに送信し、BMS SEARCH は同時1のままです。
    /// 間隔の取り違えと、同時取得数の設定がBMS SEARCH の開始間隔を外す誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(null, null)]
    [DataRow(5, 1000)]
    [DataRow(5, 0)]
    public async Task HostAdmission_UsesConfiguredIntervalBetweenPatternAndWork(int? hostConcurrency, int? intervalMilliseconds)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        int interval = intervalMilliseconds ?? 600;
        var clock = new HostPacingClock(TimeSpan.FromMilliseconds(Math.Max(interval, 1)));
        string md5 = CollectionMd5s[0];
        var workSent = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri.AbsolutePath == "/v1/patterns/" + md5)
            {
                return Task.FromResult(WireResponse("""{"bms":{"id":"work"}}""", "application/json"));
            }
            Assert.AreEqual("https://api.bmssearch.net/v1/bmses/work", uri.AbsoluteUri);
            workSent.SetResult(clock.GetTimestamp());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, new CollectionInstall(),
            new RecordingPlaylistUrlDialogService(), () => intervalMilliseconds == null ? CollectionOptions(1, "BmsSearch") : HostOptions(1, hostConcurrency!.Value, interval, "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(md5, string.Empty, null)]);
        try
        {
            if (interval > 0)
            {
                Task<TimeSpan> timer = clock.WaitForPacingAsync(TestContext.CancellationToken);
                await AwaitCollectionSignalAsync(timer, operation, "作品照会の送信間隔");
                Assert.AreEqual(TimeSpan.FromMilliseconds(interval), await timer);
                clock.Advance(TimeSpan.FromMilliseconds(interval - 1));
                Assert.IsFalse(workSent.Task.IsCompleted);
                clock.Advance(TimeSpan.FromMilliseconds(1));
            }
            await AwaitCollectionSignalAsync(workSent.Task, operation, "間隔後の作品照会");
            Assert.AreEqual(TimeSpan.FromMilliseconds(interval).Ticks, await workSent.Task);
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { "/v1/patterns/" + md5, "/v1/bmses/work" },
                handler.Requests.Select(uri => uri.AbsolutePath).ToArray());
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            await operation;
        }
    }

    /// <summary>600msを過ぎてもメタ本文が終わるまで同じ実ホストの配布GETを送らず、別ホストのGETは進めます。</summary>
    [TestMethod]
    [DataRow(null, null)]
    [DataRow(5, 0)]
    public async Task HostAdmission_BmsSearchHoldsItsSingleSlotThroughMetadataBody(int? hostConcurrency, int? intervalMilliseconds)
    {
        int interval = intervalMilliseconds ?? 600;
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var metadata = new HostAdmissionBody("{}");
        var clock = new HostPacingClock();
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        TaskCompletionSource otherSent = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri.AbsoluteUri == "https://api.bmssearch.net/v1/patterns/" + a)
            {
                return HostAdmissionResponse(metadata, "application/json");
            }
            if (uri.AbsoluteUri == "http://api.bmssearch.net:8080/b.zip")
            {
                Assert.IsTrue(metadata.WasDisposed, "メタ応答の解放前に同じ実ホストへ送信しました。");
                Assert.AreEqual(TimeSpan.FromMilliseconds(interval).Ticks, clock.GetTimestamp());
                return WireResponse("b");
            }
            Assert.AreEqual("https://other.invalid/c.zip", uri.AbsoluteUri);
            await metadata.Started.Task.WaitAsync(token);
            otherSent.SetResult();
            return WireResponse("c");
        });
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(),
            () => intervalMilliseconds == null ? CollectionOptions(2, "Urls", "BmsSearch") : HostOptions(2, hostConcurrency!.Value, interval, "Urls", "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([BmsSearchRow(a, string.Empty, null),
            CollectionRow(b, "http://API.BMSSEARCH.NET:8080/b.zip"), CollectionRow(c, "https://other.invalid/c.zip")]);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "メタ本文の処理中の別ホスト", operation);
            if (interval > 0) { clock.Advance(TimeSpan.FromMilliseconds(interval)); }
            Assert.AreEqual(1, handler.Requests.Count(uri => uri.IdnHost == "api.bmssearch.net"));
            metadata.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEquivalent(new[] { b, c },
                install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
            Assert.AreEqual(2, handler.Requests.Count(uri => uri.IdnHost == "api.bmssearch.net"));
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            metadata.Release.TrySetResult();
            await operation;
        }
    }

    /// <summary>設定4で同じホストのメタ1件と配布2件が本文を占有中でも、転送先を待つ4件目は別ホストの通信を妨げません。</summary>
    /// <remarks>ホスト名の大小、ポート、方式を変えても3枠を共有し、設定枠を返した待ち手は解放後に転送先へ進みます。</remarks>
    [TestMethod]
    public async Task HostAdmission_SharesThreeBodySlotsAndLetsAnotherHostRunBeforeRedirect()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var first = new HostAdmissionBody("a");
        using var second = new HostAdmissionBody("b");
        using var metadata = new HostAdmissionBody("""{"chart":{"body_url":"https://chart.invalid/c.zip"}}""");
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3], e = CollectionMd5s[4];
        TaskCompletionSource otherSent = NewBatchSignal();
        TaskCompletionSource redirected = NewBatchSignal();
        var bodiesStarted = Task.WhenAll(first.Started.Task, second.Started.Task, metadata.Started.Task);
        int redirectStarted = 0;
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.IdnHost, uri.AbsolutePath)
            {
                case ("quota.invalid", "/a.zip"):
                    return HostAdmissionResponse(first);
                case ("quota.invalid", "/b.zip"):
                    return HostAdmissionResponse(second);
                case ("lr2ir.com", _):
                    return WireRedirect("https://QUOTA.invalid:9443/meta", HttpStatusCode.TemporaryRedirect);
                case ("quota.invalid", "/meta"):
                    return HostAdmissionResponse(metadata, "application/json");
                case ("entry.invalid", "/d.zip"):
                    await bodiesStarted.WaitAsync(token);
                    Volatile.Write(ref redirectStarted, 1);
                    return WireRedirect("http://quota.invalid:8080/d.zip", HttpStatusCode.Found);
                case ("quota.invalid", "/d.zip"):
                    Assert.IsTrue(first.WasDisposed, "本文処理中の応答をホストの同時数に含めます。");
                    redirected.SetResult();
                    return WireResponse("d");
                case ("other.invalid", "/e.zip"):
                    Assert.AreEqual(1, Volatile.Read(ref redirectStarted), "設定4では転送元を含む4要求の実作業中に5件目を送信しません。");
                    otherSent.SetResult();
                    return WireResponse("e");
                case ("chart.invalid", "/c.zip"):
                    return WireResponse("c");
                default:
                    throw new AssertFailedException("想定外の送信 " + uri);
            }
        });
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            dialogs, () => HostOptions(4, 3, 600, "Urls", "Lr2Ir"));
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://quota.invalid/a.zip"),
            CollectionRow(b, "http://quota.invalid:8080/b.zip"), CollectionRow(c), CollectionRow(d, "http://entry.invalid/d.zip"),
            CollectionRow(e, "https://other.invalid/e.zip")]);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "転送待ち中の独立ホストの実送信", operation);
            Assert.AreEqual(3, handler.Requests.Count(uri => uri.IdnHost == "quota.invalid"));
            first.Release.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(redirected.Task, "解放後の転送先の実送信", operation);
            second.Release.SetResult();
            metadata.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEquivalent(new[] { a, b, c, d, e },
                install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
            Assert.AreEqual(CollectionSummary(5, 0, 5, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            metadata.Release.TrySetResult();
            await operation;
        }
    }

    /// <summary>手動一括の通常入口からも、4件目の同じホストを保留しつつ別ホストを受信し、選択順で一括導入します。</summary>
    [TestMethod]
    public async Task HostAdmission_ManualBatchUsesSameHostLimitThroughTheRealHandler()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var first = new HostAdmissionBody("a");
        using var second = new HostAdmissionBody("b");
        using var third = new HostAdmissionBody("c");
        TaskCompletionSource otherSent = NewBatchSignal();
        TaskCompletionSource fourthSent = NewBatchSignal();
        var bodiesStarted = Task.WhenAll(first.Started.Task, second.Started.Task, third.Started.Task);
        Uri[] urls =
        [
            new("https://quota.invalid/first.zip"),
            new("https://quota.invalid/second.zip"),
            new("https://quota.invalid/third.zip"),
            new("https://entry.invalid/fourth.zip"),
            new("https://other.invalid/fifth.zip"),
        ];
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (uri == urls[0]) { return HostAdmissionResponse(first); }
            if (uri == urls[1]) { return HostAdmissionResponse(second); }
            if (uri == urls[2]) { return HostAdmissionResponse(third); }
            if (uri == urls[3])
            {
                await bodiesStarted.WaitAsync(token);
                return WireRedirect("https://quota.invalid/fourth.zip", HttpStatusCode.Found);
            }
            if (uri == urls[4])
            {
                Assert.IsTrue(bodiesStarted.IsCompletedSuccessfully);
                otherSent.SetResult();
                return WireResponse("e");
            }
            Assert.AreEqual("https://quota.invalid/fourth.zip", uri.AbsoluteUri);
            Assert.IsTrue(third.WasDisposed);
            fourthSent.SetResult();
            return WireResponse("d");
        });
        var client = new AppHttpClient(handler, 30000, TimeProvider.System);
        var prodGateway = new AppPlaylistUrlDownloadGateway(client, client);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, token) => prodGateway.OpenReadAsync(uri, TimeSpan.FromSeconds(20), token), prodGateway);
        var transfer = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        var dialogs = new RecordingPlaylistUrlDialogService();
        var handoffs = new List<string[]>();
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = 4, HostConcurrency = 3, IdleTimeout = TimeSpan.FromSeconds(20), MaxFileSizeBytes = 4096 },
            transfer, browserSink: _ => Assert.Fail("一括取得からブラウザーを開きました。"), dialogService: dialogs,
            ownedInstallSink: request =>
            {
                handoffs.Add(request.Paths.Select(path => Path.GetFileName(path)).ToArray());
                return true;
            },
            manualInstall: _ => new GatedManualInspection(transfer, (_, _) => Task.CompletedTask));
        Task operation = workspace.RunPlaylistUrlBatchAsync(urls, isDiffUrl: false);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "手動一括の別ホストの実送信", operation);
            Assert.AreEqual(3, handler.Requests.Count(uri => uri.IdnHost == "quota.invalid"));
            third.Release.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(fourthSent.Task, "手動一括の解放後の実送信", operation);
            second.Release.SetResult();
            first.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { "first.zip", "second.zip", "third.zip", "fourth.zip", "fifth.zip" }, handoffs.Single());
            Assert.AreEqual(ManualSummary(5, 5), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            third.Release.TrySetResult();
            await operation;
            await workspace.WaitForPlaylistUrlIdleAsync();
        }
    }

    /// <summary>同じ一般ホストへは設定した同時取得数までを送り、超える要求は保留して別ホストは進め、解放後に時計を進めず送信します。</summary>
    /// <remarks>
    /// 同時取得数1・2・5を、全体の並列数より小さく設定して確認します。一般ホストには開始間隔を掛けないため、同時1でも解放後の送信に時計の進行は要りません。
    /// 設定した同時取得数を無視する誤りと、同時1の一般ホストへBMS SEARCH の開始間隔を掛ける誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(5)]
    public async Task HostAdmission_UsesConfiguredHostConcurrencyForGeneralHosts(int hostConcurrency)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string[] md5s = [.. Enumerable.Range(0, hostConcurrency + 2).Select(index => new string("123456789abcdef"[index], 32))];
        HostAdmissionBody[] bodies = [.. Enumerable.Range(0, hostConcurrency + 1).Select(_ => new HostAdmissionBody("x"))];
        TaskCompletionSource otherSent = NewBatchSignal();
        TaskCompletionSource lastSent = NewBatchSignal();
        int quotaSent = 0;
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri.IdnHost == "other.invalid")
            {
                otherSent.SetResult();
                return Task.FromResult(WireResponse("o"));
            }
            int index = int.Parse(Path.GetFileNameWithoutExtension(uri.AbsolutePath));
            if (Interlocked.Increment(ref quotaSent) == hostConcurrency + 1) { lastSent.SetResult(); }
            return Task.FromResult(HostAdmissionResponse(bodies[index]));
        });
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, new CollectionInstall(),
            new RecordingPlaylistUrlDialogService(), () => HostOptions(hostConcurrency + 3, hostConcurrency, 600, "Urls"), timeProvider: clock);
        object[] rows =
        [
            .. Enumerable.Range(0, hostConcurrency + 1).Select(index => CollectionRow(md5s[index], "https://quota.invalid/" + index + ".zip")),
            CollectionRow(md5s[hostConcurrency + 1], "https://other.invalid/o.zip"),
        ];
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(rows);
        HostAdmissionBody? startedBody = null;
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "保留中の別ホストの実送信", operation);
            // 送信の順序は規定しないため、本文の受信を始めた要求のうち一つを解放します。
            var started = bodies.Select(body => body.Started.Task).ToList();
            for (int count = 0; count < hostConcurrency; count++)
            {
                Task first = await Task.WhenAny(started.Append(operation)).WaitAsync(TestContext.CancellationToken);
                Assert.AreNotSame(operation, first, "操作が先に終了しました。");
                started.Remove(first);
                if (count == 0) { startedBody = bodies[Array.FindIndex(bodies, body => ReferenceEquals(body.Started.Task, first))]; }
            }
            Assert.AreEqual(hostConcurrency, handler.Requests.Count(uri => uri.IdnHost == "quota.invalid"), "設定の同時数を超えて送信しました。");
            Assert.IsFalse(lastSent.Task.IsCompleted);
            startedBody!.Release.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(lastSent.Task, "解放後の保留要求の実送信", operation);
            Assert.AreEqual(0, clock.GetTimestamp(), "一般ホストの送信に時計の進行を要しました。");
            foreach (HostAdmissionBody body in bodies) { body.Release.TrySetResult(); }
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            foreach (HostAdmissionBody body in bodies) { body.Release.TrySetResult(); body.Dispose(); }
            await operation;
        }
    }

    /// <summary>手動一括の入口でも、スナップショットの同時取得数2で同じホストの3件目を保留し、解放後に送信します。</summary>
    [TestMethod]
    public async Task HostAdmission_ManualBatchUsesConfiguredHostConcurrency()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        using var first = new HostAdmissionBody("a");
        using var second = new HostAdmissionBody("b");
        TaskCompletionSource thirdSent = NewBatchSignal();
        Uri[] urls = [new("https://quota.invalid/first.zip"), new("https://quota.invalid/second.zip"), new("https://quota.invalid/third.zip")];
        using var handler = new CollectionHttpHandler((uri, _) =>
        {
            if (uri == urls[0]) { return Task.FromResult(HostAdmissionResponse(first)); }
            if (uri == urls[1]) { return Task.FromResult(HostAdmissionResponse(second)); }
            thirdSent.SetResult();
            return Task.FromResult(WireResponse("c"));
        });
        var client = new AppHttpClient(handler, 30000, TimeProvider.System);
        var prodGateway = new AppPlaylistUrlDownloadGateway(client, client);
        var gateway = new CollectionGateway(files.RootDirectory, (uri, token) => prodGateway.OpenReadAsync(uri, TimeSpan.FromSeconds(20), token), prodGateway);
        var transfer = new PlaylistUrlAcquisitionWorkflow(gateway, _ => { });
        PlaylistWorkspaceViewModel workspace = CreateWorkspace(databaseScope, action => action(),
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = 6, HostConcurrency = 2, IdleTimeout = TimeSpan.FromSeconds(20), MaxFileSizeBytes = 4096 },
            transfer, browserSink: _ => Assert.Fail("一括取得からブラウザーを開きました。"), dialogService: new RecordingPlaylistUrlDialogService(),
            ownedInstallSink: _ => true,
            manualInstall: _ => new GatedManualInspection(transfer, (_, _) => Task.CompletedTask));
        Task operation = workspace.RunPlaylistUrlBatchAsync(urls, isDiffUrl: false);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(Task.WhenAll(first.Started.Task, second.Started.Task), "枠内の要求の本文受信", operation);
            Assert.AreEqual(2, handler.Requests.Count(uri => uri.IdnHost == "quota.invalid"));
            Assert.IsFalse(thirdSent.Task.IsCompleted);
            first.Release.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(thirdSent.Task, "手動一括の解放後の実送信", operation);
            second.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            await operation;
            await workspace.WaitForPlaylistUrlIdleAsync();
        }
    }

    private static PlaylistUrlAcquisitionOptionsSnapshot HostOptions(int concurrency, int hostConcurrency, int intervalMilliseconds, params string[] sources)
        => new()
        {
            CollectionConcurrency = concurrency,
            HostConcurrency = hostConcurrency,
            BmsSearchRequestInterval = TimeSpan.FromMilliseconds(intervalMilliseconds),
            EnabledCollectionSources = sources,
            IdleTimeout = TimeSpan.FromSeconds(20),
            MaxFileSizeBytes = 4096
        };

    /// <summary>応答ヘッダーの期限は送信区間にだけ進み、最初の送信の枠待ちと転送先の枠待ちでは期限切れにしません。</summary>
    /// <remarks>
    /// 600msの送信間隔を枠待ちに使い、期限100msより長く待っても送信できることを確認します。直接の送信は100msで、
    /// 転送では転送元の40msを引いた残り60msで期限切れになり、残りの1ms前は継続し、期限内の応答は導入されます。
    /// 枠待ちを期限に数える誤りと、転送元の送信区間を残りの期限から引かない誤りを検出します。
    /// </remarks>
    [TestMethod]
    [DataRow("direct-expire")]
    [DataRow("redirect-expire")]
    [DataRow("redirect-respond")]
    public async Task HostAdmission_HeaderDeadlineRunsOnlyWhileSending(string mode)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string md5 = CollectionMd5s[0];
        const string api = "https://api.bmssearch.net";
        bool redirect = mode != "direct-expire";
        bool expire = mode != "redirect-respond";
        TaskCompletionSource entrySent = NewBatchSignal();
        TaskCompletionSource releaseEntry = NewBatchSignal();
        TaskCompletionSource targetSent = NewBatchSignal();
        TaskCompletionSource respond = NewBatchSignal();
        CancellationToken targetToken = default;
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.AbsoluteUri)
            {
                case api + "/first.zip": return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                case api + "/second.zip": return new HttpResponseMessage(HttpStatusCode.BadGateway);
                case "https://entry.invalid/redirect.zip":
                    entrySent.SetResult();
                    await releaseEntry.Task.WaitAsync(token);
                    return WireRedirect(api + "/third.zip", HttpStatusCode.TemporaryRedirect);
                case api + "/third.zip":
                    targetToken = token;
                    targetSent.SetResult();
                    if (!expire)
                    {
                        await respond.Task.WaitAsync(token);
                        return WireResponse("a");
                    }
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    throw new AssertFailedException("期限切れまで応答しない送信が続きました。");
                default: throw new AssertFailedException("送信すべきでない通信が開始されました " + uri);
            }
        });
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = ["Urls"],
                IdleTimeout = TimeSpan.FromMilliseconds(100),
                MaxFileSizeBytes = 4096,
            }, log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, api + "/first.zip"),
            CollectionRow(md5, api + "/second.zip"),
            CollectionRow(md5, redirect ? "https://entry.invalid/redirect.zip" : api + "/third.zip")]);
        try
        {
            await AdvanceHostPacingAsync(clock, operation);
            if (redirect)
            {
                await AwaitCollectionSignalAsync(entrySent.Task, operation, "転送元の送信");
                clock.Advance(TimeSpan.FromMilliseconds(40));
                releaseEntry.SetResult();
                Task<TimeSpan> pacing = clock.WaitForPacingAsync(TestContext.CancellationToken);
                await AwaitCollectionSignalAsync(pacing, operation, "転送先の送信間隔");
                Assert.AreEqual(TimeSpan.FromMilliseconds(560), await pacing);
                clock.Advance(TimeSpan.FromMilliseconds(560));
            }
            else
            {
                await AdvanceHostPacingAsync(clock, operation);
            }
            await AwaitCollectionSignalAsync(targetSent.Task, operation, "枠を得た送信");
            int deadline = redirect ? 60 : 100;
            clock.Advance(TimeSpan.FromMilliseconds(deadline - 1));
            Assert.IsFalse(targetToken.IsCancellationRequested, "送信区間が期限に達する前に取り消しました。");
            Assert.AreEqual(2, log.Count(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal)),
                "枠待ちや継続中の送信を失敗に数えました。");
            if (expire)
            {
                clock.Advance(TimeSpan.FromMilliseconds(1));
                await operation.WaitAsync(TestContext.CancellationToken);
                Assert.IsTrue(log.Any(message => message.Contains("candidate_failed ", StringComparison.Ordinal)
                    && message.Contains(" exception=TaskCanceledException", StringComparison.Ordinal)));
                Assert.AreEqual("playlist_collection paused_host host=api.bmssearch.net",
                    log.Single(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
                Assert.IsEmpty(install.Applies);
            }
            else
            {
                respond.SetResult();
                await operation.WaitAsync(TestContext.CancellationToken);
                Assert.IsFalse(log.Any(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
                Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
            }
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseEntry.TrySetResult();
            respond.TrySetResult();
            await operation;
        }
    }

    /// <summary>照会の転送先の枠待ちは既定期限に入らず、各送信区間の合計と本文の完了までで期限切れになります。</summary>
    /// <remarks>
    /// 転送元の10秒と転送先の枠待ち40秒のあと、転送先のヘッダーまで5秒、本文の読取り14.999秒（送信区間の合計29.999秒）では継続し、
    /// 合計30秒で期限切れになります。枠待ちを期限に数える誤りと、本文の読取りを期限から外す誤りを検出します。
    /// </remarks>
    [TestMethod]
    public async Task HostAdmission_MetadataDeadlineCountsOnlySendingSegmentsThroughBody()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        using var first = new HostAdmissionBody("a");
        using var second = new HostAdmissionBody("b");
        using var third = new HostAdmissionBody("c");
        using var metadata = new ObservedStallBody();
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3], e = CollectionMd5s[4];
        TaskCompletionSource lr2irSent = NewBatchSignal();
        TaskCompletionSource releaseLr2ir = NewBatchSignal();
        TaskCompletionSource metaSent = NewBatchSignal();
        TaskCompletionSource releaseMeta = NewBatchSignal();
        TaskCompletionSource otherSent = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.IdnHost, uri.AbsolutePath)
            {
                case ("quota.invalid", "/a.zip"): return HostAdmissionResponse(first);
                case ("quota.invalid", "/b.zip"): return HostAdmissionResponse(second);
                case ("quota.invalid", "/c.zip"): return HostAdmissionResponse(third);
                case ("lr2ir.com", _):
                    lr2irSent.SetResult();
                    await releaseLr2ir.Task.WaitAsync(token);
                    return WireRedirect("https://quota.invalid/meta", HttpStatusCode.TemporaryRedirect);
                case ("quota.invalid", "/meta"):
                    metaSent.SetResult();
                    await releaseMeta.Task.WaitAsync(token);
                    return HostAdmissionResponse(metadata, "application/json");
                case ("other.invalid", "/e.zip"):
                    otherSent.SetResult();
                    return WireResponse("e");
                default: throw new AssertFailedException("想定外の送信 " + uri);
            }
        });
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 4,
                HostConcurrency = 3,
                EnabledCollectionSources = ["Urls", "Lr2Ir"],
                IdleTimeout = TimeSpan.FromHours(1),
                MaxFileSizeBytes = 4096,
            }, log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://quota.invalid/a.zip"),
            CollectionRow(b, "https://quota.invalid/b.zip"), CollectionRow(c, "https://quota.invalid/c.zip"), CollectionRow(d),
            CollectionRow(e, "https://other.invalid/e.zip")]);
        try
        {
            await AwaitCollectionSignalAsync(Task.WhenAll(first.Started.Task, second.Started.Task, third.Started.Task, lr2irSent.Task),
                operation, "3枠を占有する本文と転送元の送信");
            clock.Advance(TimeSpan.FromSeconds(10));
            releaseLr2ir.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "転送先の枠待ちの間の別ホスト", operation);
            clock.Advance(TimeSpan.FromSeconds(40));
            Assert.IsFalse(metaSent.Task.IsCompleted, "枠が埋まっている転送先へ送信しました。");
            Assert.IsFalse(log.Any(message => message.Contains("candidate_failed ", StringComparison.Ordinal)), "枠待ちを失敗に数えました。");
            first.Release.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(metaSent.Task, "枠の解放後の転送先の送信", operation);
            clock.Advance(TimeSpan.FromSeconds(5));
            releaseMeta.SetResult();
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(metadata.Started.Task, "メタ本文の読取り開始", operation);
            clock.Advance(TimeSpan.FromMilliseconds(14999));
            Assert.IsFalse(metadata.ReadToken.IsCancellationRequested, "送信区間の合計が期限に達する前に取り消しました。");
            clock.Advance(TimeSpan.FromMilliseconds(1));
            second.Release.SetResult();
            third.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(metadata.ReadToken.IsCancellationRequested);
            Assert.AreEqual("playlist_collection candidate_failed source=Lr2Ir host=quota.invalid md5=" + d + " exception=TaskCanceledException",
                log.Single(message => message.Contains("candidate_failed ", StringComparison.Ordinal)));
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseLr2ir.TrySetResult();
            releaseMeta.TrySetResult();
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            third.Release.TrySetResult();
            await operation;
        }
    }

    /// <summary>枠待ちの間に待っているホストが止まると、時計を進めなくても待ちを終えて送信せず次の候補へ進み、開始済みの本文は続きます。</summary>
    /// <remarks>停止を待ち手へ伝えず期限まで残す誤りと、送信していない待ちを失敗に数える誤りを検出します。</remarks>
    [TestMethod]
    public async Task HostAdmission_StoppedHostEndsWaitingRequestWithoutSendingAndKeepsStartedBodies()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        using var first = new HostAdmissionBody("a");
        using var second = new HostAdmissionBody("b");
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2], d = CollectionMd5s[3], e = CollectionMd5s[4];
        var headerGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource headerSent = NewBatchSignal();
        TaskCompletionSource waitingSent = NewBatchSignal();
        TaskCompletionSource nextSent = NewBatchSignal();
        TaskCompletionSource otherSent = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            switch (uri.IdnHost, uri.AbsolutePath)
            {
                case ("quota.invalid", "/a.zip"): return HostAdmissionResponse(first);
                case ("quota.invalid", "/b.zip"): return HostAdmissionResponse(second);
                case ("quota.invalid", "/c.zip"):
                    headerSent.SetResult();
                    return await headerGate.Task.WaitAsync(token);
                case ("entry.invalid", "/d.zip"):
                    await Task.WhenAll(first.Started.Task, second.Started.Task, headerSent.Task).WaitAsync(token);
                    return WireRedirect("https://quota.invalid/d.zip", HttpStatusCode.TemporaryRedirect);
                case ("quota.invalid", "/d.zip"):
                    waitingSent.SetResult();
                    throw new AssertFailedException("停止したホストへ待っていた要求を送信しました。");
                case ("other.invalid", "/d2.zip"): nextSent.SetResult(); return WireResponse("d");
                case ("other.invalid", "/e.zip"): otherSent.SetResult(); return WireResponse("e");
                default: throw new AssertFailedException("想定外の送信 " + uri);
            }
        });
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => HostOptions(4, 3, 600, "Urls"), log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://quota.invalid/a.zip"),
            CollectionRow(b, "https://quota.invalid/b.zip"), CollectionRow(c, "https://quota.invalid/c.zip"),
            CollectionRow(d, "https://entry.invalid/d.zip"), CollectionRow(d, "https://other.invalid/d2.zip"),
            CollectionRow(e, "https://other.invalid/e.zip")]);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "転送先の枠待ちの間の別ホスト", operation);
            Assert.IsFalse(nextSent.Task.IsCompleted);
            headerGate.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(nextSent.Task, "停止で待ちを終えた要求の次の候補", operation);
            Assert.IsFalse(waitingSent.Task.IsCompleted);
            Assert.IsFalse(operation.IsCompleted, "開始済みの本文の終了を待たずに収集を終えました。");
            first.Release.SetResult();
            second.Release.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(0L, clock.GetTimestamp(), "時計を進めずに待ちを終えます。");
            CollectionAssert.AreEquivalent(new[] { "/a.zip", "/b.zip", "/c.zip" },
                handler.Requests.Where(uri => uri.IdnHost == "quota.invalid").Select(uri => uri.AbsolutePath).ToArray());
            Assert.AreEqual("playlist_collection candidate_failed source=Urls host=quota.invalid md5=" + c + " status=503",
                log.Single(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal)));
            Assert.AreEqual("playlist_collection paused_host host=quota.invalid",
                log.Single(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            CollectionAssert.AreEquivalent(new[] { a, b, d, e },
                install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            headerGate.TrySetCanceled();
            first.Release.TrySetResult();
            second.Release.TrySetResult();
            await operation;
        }
    }

    /// <summary>メタ本文を読み始めてから取消まで止まり、読取りに渡された取消を観測するための本文です。</summary>
    private sealed class ObservedStallBody() : MemoryStream([(byte)'{'], writable: false)
    {
        internal TaskCompletionSource Started { get; } = NewBatchSignal();
        internal CancellationToken ReadToken { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadToken = cancellationToken;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    private static HttpResponseMessage HostAdmissionResponse(Stream body, string mediaType = "application/zip")
    {
        var content = new StreamContent(body);
        content.Headers.ContentType = new(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>ヘッダーを返した後の本文処理を待ち合わせ、応答の解放を検査するための本文です。</summary>
    private sealed class HostAdmissionBody(string body) : MemoryStream(Encoding.UTF8.GetBytes(body), writable: false)
    {
        internal TaskCompletionSource Started { get; } = NewBatchSignal();
        internal TaskCompletionSource Release { get; } = NewBatchSignal();
        internal bool WasDisposed => !CanRead;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>手動時計を進める前に、通信期限より短い送信間隔タイマーの登録を待ち合わせます。</summary>
    private sealed class HostPacingClock(TimeSpan? pacing = null) : TimeProvider
    {
        private readonly TimeSpan upper = pacing ?? TimeSpan.FromMilliseconds(600);
        private readonly TimeSpan lower = (pacing ?? TimeSpan.FromMilliseconds(600)) - TimeSpan.FromMilliseconds(100);

        private readonly ManualRequestTimeProvider clock = new();
        private readonly Channel<TimeSpan> pacingTimers = Channel.CreateUnbounded<TimeSpan>();

        public override long TimestampFrequency => clock.TimestampFrequency;
        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = clock.CreateTimer(callback, state, dueTime, period);
            if (dueTime >= lower && dueTime <= upper)
            {
                pacingTimers.Writer.TryWrite(dueTime);
            }
            return timer;
        }

        internal void Advance(TimeSpan amount) => clock.Advance(amount);
        internal Task<TimeSpan> WaitForPacingAsync(CancellationToken token) => pacingTimers.Reader.ReadAsync(token).AsTask();
    }
}
