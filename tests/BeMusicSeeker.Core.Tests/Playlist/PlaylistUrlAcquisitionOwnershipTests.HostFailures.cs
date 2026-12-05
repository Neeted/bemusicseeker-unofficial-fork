using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>同じ実ホストで3件目の障害が起きると後続GETを見送ります。連続回数は本文まで完了した2xxと3xxの転送で切れます。</summary>
    /// <remarks>ヘッダー受信時の多段例外に含まれる接続切断を見落とす誤り、本文の失敗前に成功ヘッダーで回数を戻す誤り、別ホストの成功で回数を戻す誤りを検出します。</remarks>
    [TestMethod]
    [DataRow(200, "body-reset")]
    [DataRow(200, "body-deadline")]
    [DataRow(200, "header-reset")]
    [DataRow(302, "body-reset")]
    public async Task HostAdmission_StopsOnThreeMixedFailuresAfterResetAndResumesNextOperation(int resetStatus, string thirdFailure)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string quota = "https://quota.invalid";
        const string mirror = "https://mirror.invalid";
        string[] firstOperation =
        [
            quota + "/initial-500.zip", quota + "/initial-502.zip", quota + "/reset.zip",
            quota + "/after-504.zip", mirror + "/not-found.zip", quota + "/after-connect.zip",
            quota + "/third-failure.zip", quota + "/skipped.zip", mirror + "/a.zip",
        ];
        var clock = new ManualRequestTimeProvider();
        TaskCompletionSource reading = NewBatchSignal();
        bool expireBody = thirdFailure == "body-deadline";
        async Task ReadBrokenBodyAsync(CancellationToken token)
        {
            if (!expireBody)
            {
                throw new IOException("受信の内部診断", new SocketException((int)SocketError.ConnectionReset));
            }
            TaskCompletionSource cancelled = NewBatchSignal();
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            reading.SetResult();
            await cancelled.Task;
            token.ThrowIfCancellationRequested();
        }

        using var handler = new CollectionHttpHandler((uri, _) => uri.AbsoluteUri switch
        {
            quota + "/initial-500.zip" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            quota + "/initial-502.zip" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
            quota + "/reset.zip" => Task.FromResult(resetStatus switch
            {
                200 => WireResponse("<html></html>", "text/html"),
                302 => WireRedirect(mirror + "/redirect-target.zip", HttpStatusCode.Found),
                _ => throw new AssertFailedException("想定外の戻し応答 " + resetStatus)
            }),
            mirror + "/redirect-target.zip" or mirror + "/not-found.zip" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            quota + "/after-504.zip" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.GatewayTimeout)),
            quota + "/after-connect.zip" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError,
                "接続の内部診断", new SocketException((int)SocketError.ConnectionRefused))),
            quota + "/third-failure.zip" when thirdFailure == "header-reset"
                => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.Unknown, "ヘッダー受信の内部診断",
                    new IOException("ソケット読取りの内部診断", new SocketException((int)SocketError.ConnectionReset)))),
            quota + "/third-failure.zip" => Task.FromResult(HostAdmissionResponse(new CollectionHttpBodyWithSecondRead(ReadBrokenBodyAsync))),
            mirror + "/a.zip" or quota + "/b.zip" => Task.FromResult(WireResponse(uri.AbsolutePath[1].ToString())),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        });
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(1, "Urls"), log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(firstOperation.Select(url => CollectionRow(md5, url)).ToArray());
        try
        {
            if (expireBody)
            {
                await AwaitCollectionSignalAsync(reading.Task, operation, "配布本文の無受信期限");
                clock.Advance(TimeSpan.FromSeconds(20));
            }
            await operation.WaitAsync(TestContext.CancellationToken);
            string[] expected = firstOperation.Where(url => url != quota + "/skipped.zip").ToArray();
            if (resetStatus == 302)
            {
                expected = [.. expected.Take(3), mirror + "/redirect-target.zip", .. expected.Skip(3)];
            }
            CollectionAssert.AreEqual(expected, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
            const string prefix = "playlist_collection candidate_failed source=Urls host=quota.invalid md5=";
            string[] causes =
            [
                "status=500", "status=502", "status=504",
                "exception=HttpRequestException http_error=ConnectionError socket_error=ConnectionRefused",
                thirdFailure switch
                {
                    "body-deadline" => "exception=OperationCanceledException",
                    "header-reset" => "exception=HttpRequestException http_error=Unknown socket_error=ConnectionReset",
                    _ => "exception=CollectionContentReadException socket_error=ConnectionReset"
                },
            ];
            CollectionAssert.AreEqual(causes.Select(cause => prefix + md5 + " " + cause).ToArray(),
                log.Where(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal)).ToArray());
            Assert.AreEqual("playlist_collection paused_host host=quota.invalid",
                log.Single(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0, stoppedHost: "quota.invalid"), dialogs.Messages.Single().MessageBoxText);

            string next = CollectionMd5s[1];
            operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(next, quota + "/b.zip")]);
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual(quota + "/b.zip", handler.Requests.Last().AbsoluteUri);
            Assert.AreEqual(next, install.Applies.Last().Choices.Single().Md5);
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Last().MessageBoxText);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            await operation;
        }
    }

    /// <summary>403・404は連続回数を数えも戻しもせず、500・502・504の間に挟まっても3回目の504で停止します。</summary>
    /// <remarks>404・403で連続回数を0に戻す誤りを検出します。</remarks>
    [TestMethod]
    [DataRow(403)]
    [DataRow(404)]
    public async Task HostAdmission_ClientErrorsNeitherCountNorResetConsecutiveFailures(int clientError)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string md5 = CollectionMd5s[0];
        const string quota = "https://quota.invalid";
        string[] urls = [quota + "/500.zip", quota + "/client-1.zip", quota + "/502.zip", quota + "/client-2.zip",
            quota + "/504.zip", quota + "/skipped.zip", "https://mirror.invalid/a.zip"];
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            quota + "/500.zip" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            quota + "/502.zip" => new HttpResponseMessage(HttpStatusCode.BadGateway),
            quota + "/504.zip" => new HttpResponseMessage(HttpStatusCode.GatewayTimeout),
            quota + "/client-1.zip" or quota + "/client-2.zip" => new HttpResponseMessage((HttpStatusCode)clientError),
            "https://mirror.invalid/a.zip" => WireResponse("a"),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        }));
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => CollectionOptions(1, "Urls"), log.Enqueue, new ManualRequestTimeProvider());
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(urls.Select(url => CollectionRow(md5, url)).ToArray());
        try
        {
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(urls.Where(url => !url.EndsWith("/skipped.zip", StringComparison.Ordinal)).ToArray(),
                handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
            Assert.AreEqual("playlist_collection paused_host host=quota.invalid",
                log.Single(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            await operation;
        }
    }

    /// <summary>同じホストで送信が重なった複数の失敗は合わせて1回、その後に送信を始めた失敗が次の1回となり、連続3回で止まります。</summary>
    /// <remarks>同時の失敗を個別に数えて早く止める誤りと、数えた失敗の後に始めた要求の失敗を数え落とす誤りを検出します。時計は進めません。</remarks>
    [TestMethod]
    public async Task HostAdmission_CountsOverlappingFailuresOnceAndStopsAtThirdConsecutiveFailure()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string a = CollectionMd5s[0], b = CollectionMd5s[1], c = CollectionMd5s[2];
        const string quota = "https://quota.invalid";
        const string other = "https://other.invalid";
        string[] gated = [quota + "/a1.zip", quota + "/b1.zip", quota + "/c1.zip", quota + "/a4.zip", quota + "/a5.zip"];
        Dictionary<string, HostFailureGate> gates = gated.ToDictionary(url => url, _ => new HostFailureGate());
        TaskCompletionSource[] otherSent = new[] { NewBatchSignal(), NewBatchSignal(), NewBatchSignal() };
        TaskCompletionSource releaseBody = NewBatchSignal();
        using var handler = new CollectionHttpHandler(async (uri, token) =>
        {
            if (gates.TryGetValue(uri.AbsoluteUri, out HostFailureGate? gate))
            {
                gate.Sent.TrySetResult();
                return await gate.Response.Task.WaitAsync(token);
            }
            switch (uri.AbsoluteUri)
            {
                case other + "/a.zip": otherSent[0].SetResult(); return WireResponse("a");
                case other + "/b.zip": otherSent[1].SetResult(); return WireResponse("b");
                case other + "/c.zip": otherSent[2].SetResult(); return WireResponse("c");
                default: throw new AssertFailedException("送信すべきでない通信が開始されました " + uri);
            }
        });
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => CollectionOptions(3, "Urls"), log.Enqueue, new ManualRequestTimeProvider());
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync(
        [
            CollectionRow(a, quota + "/a1.zip"), CollectionRow(a, quota + "/a4.zip"), CollectionRow(a, quota + "/a5.zip"),
            CollectionRow(a, quota + "/a6.zip"), CollectionRow(a, other + "/a.zip"),
            CollectionRow(b, quota + "/b1.zip"), CollectionRow(b, other + "/b.zip"),
            CollectionRow(c, quota + "/c1.zip"), CollectionRow(c, other + "/c.zip"),
        ]);
        try
        {
            await AwaitCollectionSignalAsync(Task.WhenAll(gates["https://quota.invalid/a1.zip"].Sent.Task,
                gates["https://quota.invalid/b1.zip"].Sent.Task, gates["https://quota.invalid/c1.zip"].Sent.Task), operation, "同時に送信した3件");
            gates[quota + "/a1.zip"].Response.SetResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            await AwaitCollectionSignalAsync(gates[quota + "/a4.zip"].Sent.Task, operation, "1回と数えたあとの次の送信");
            gates[quota + "/b1.zip"].Response.SetException(new HttpRequestException(HttpRequestError.ConnectionError, "接続の内部診断",
                new SocketException((int)SocketError.ConnectionRefused)));
            gates[quota + "/c1.zip"].Response.SetResult(HostAdmissionResponse(new CollectionHttpBodyWithSecondRead(async _ =>
            {
                await releaseBody.Task;
                throw new IOException("受信の内部診断", new SocketException((int)SocketError.ConnectionReset));
            })));
            releaseBody.SetResult();
            await AwaitCollectionSignalAsync(Task.WhenAll(otherSent[1].Task, otherSent[2].Task), operation, "同時の失敗のあとに別ホストへ進む対象");
            Assert.IsFalse(log.Any(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)),
                "重なった失敗を個別に数えました。");
            gates[quota + "/a4.zip"].Response.SetResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            await AwaitCollectionSignalAsync(gates[quota + "/a5.zip"].Sent.Task, operation, "2回目のあとに始めた送信");
            gates[quota + "/a5.zip"].Response.SetResult(new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsFalse(handler.Requests.Any(uri => uri.AbsolutePath == "/a6.zip"), "停止後に同じホストへ送信しました。");
            Assert.AreEqual("playlist_collection paused_host host=quota.invalid",
                log.Single(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            CollectionAssert.AreEquivalent(new[] { a, b, c },
                install.Applies.SelectMany(batch => batch.Choices).Select(choice => choice.Md5).ToArray());
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            releaseBody.TrySetResult();
            foreach (HostFailureGate gate in gates.Values) { gate.Response.TrySetCanceled(); }
            await operation;
        }
    }

    /// <summary>応答を保留し、テストが指定した結果で解放する送信です。</summary>
    private sealed class HostFailureGate
    {
        internal TaskCompletionSource Sent { get; } = NewBatchSignal();
        internal TaskCompletionSource<HttpResponseMessage> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>取消・終了は仮想時計を進めずに、最初の送信と転送先の送信待ちを解除し、開始済みの本文が実終端に達するまで収集を終えません。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task HostAdmission_CancellationOrShutdownSkipsWaitingGetAndJoinsStartedBody(bool shutdown, bool waitsAfterRedirect)
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string a = CollectionMd5s[0], b = CollectionMd5s[1];
        TaskCompletionSource bodyStarted = NewBatchSignal();
        TaskCompletionSource bodyCanceled = NewBatchSignal();
        TaskCompletionSource bodyReleased = NewBatchSignal();
        TaskCompletionSource terminal = NewBatchSignal();
        async Task HoldBodyAsync(CancellationToken token)
        {
            using CancellationTokenRegistration registration = token.Register(() => bodyCanceled.TrySetResult());
            bodyStarted.SetResult();
            await terminal.Task;
            token.ThrowIfCancellationRequested();
        }

        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            "https://api.bmssearch.net/first.zip" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "https://entry.invalid/waiting.zip" => WireRedirect("https://api.bmssearch.net/waiting.zip", HttpStatusCode.TemporaryRedirect),
            "https://other.invalid/started.zip" => HostAdmissionResponse(new CollectionHttpBodyWithSecondRead(HoldBodyAsync)),
            _ => throw new AssertFailedException("待機中の要求が送信されました " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall { BeforeDispose = () => bodyReleased.TrySetResult() };
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(2, "Urls"), log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://api.bmssearch.net/first.zip"),
            CollectionRow(a, waitsAfterRedirect ? "https://entry.invalid/waiting.zip" : "https://api.bmssearch.net/waiting.zip"),
            CollectionRow(b, "https://other.invalid/started.zip")]);
        try
        {
            Task<TimeSpan> timer = clock.WaitForPacingAsync(TestContext.CancellationToken);
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(Task.WhenAll(timer, bodyStarted.Task), "通信中の本文とホスト待ち", operation);
            if (shutdown) { workspace.RequestPlaylistUrlShutdown(); }
            else { workspace.CancelPlaylistUrlDownload(); }
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(bodyCanceled.Task, "実通信の取消通知", operation);
            Assert.IsFalse(operation.IsCompleted);
            Assert.IsFalse(bodyReleased.Task.IsCompleted);
            terminal.SetResult();
            await operation.WaitAsync(TestContext.CancellationToken);
            Assert.IsTrue(bodyReleased.Task.IsCompleted);
            Assert.AreEqual(0L, clock.GetTimestamp(), "送信間隔の満了を待たずに終端へ進みます。");
            clock.Advance(TimeSpan.FromMilliseconds(600));
            string[] sent = ["https://api.bmssearch.net/first.zip", "https://other.invalid/started.zip"];
            if (waitsAfterRedirect) { sent = [.. sent, "https://entry.invalid/waiting.zip"]; }
            CollectionAssert.AreEquivalent(sent, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
            Assert.AreEqual("playlist_collection candidate_failed source=Urls host=api.bmssearch.net md5=" + a + " status=500",
                log.Single(message => message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal)));
            Assert.IsFalse(log.Any(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            Assert.AreEqual(shutdown ? 0 : 1, dialogs.Messages.Count);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            terminal.TrySetResult();
            await operation;
        }
    }

    private async Task AdvanceHostPacingAsync(HostPacingClock clock, Task operation)
    {
        Task<TimeSpan> timer = clock.WaitForPacingAsync(TestContext.CancellationToken);
        await AwaitCollectionSignalAsync(timer, operation, "次の実GETの送信間隔");
        clock.Advance(await timer);
    }
}
