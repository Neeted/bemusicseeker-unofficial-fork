using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.ViewModels;
using static BeMusicSeeker.TestSupport.Components.PlaylistUrlOwnershipTestSupport;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaylistUrlAcquisitionOwnershipTests
{
    /// <summary>同じ実ホストで3件目の障害が起きると後続GETを見送ります。連続回数は通常応答・404・成功した転送で切れます。</summary>
    /// <remarks>ヘッダー受信時の多段例外に含まれる接続切断を見落とす誤り、本文の失敗前に成功ヘッダーで回数を戻す誤り、別ホストの成功で回数を戻す誤りを検出します。</remarks>
    [TestMethod]
    [DataRow(200, "body-reset")]
    [DataRow(200, "body-deadline")]
    [DataRow(200, "header-reset")]
    [DataRow(302, "body-reset")]
    [DataRow(403, "body-reset")]
    [DataRow(404, "body-reset")]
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
                _ => new HttpResponseMessage((HttpStatusCode)resetStatus)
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
            if (resetStatus == 403)
            {
                causes = [.. causes.Take(2), "status=403", .. causes.Skip(2)];
            }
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

    /// <summary>初回の待ち時間は通信期限に入らず、転送先で待つ間の期限は実ホストの失敗に加えません。</summary>
    [TestMethod]
    public async Task HostAdmission_ConnectsAfterAnUnsentRedirectTimesOut()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
        string md5 = CollectionMd5s[0];
        const string api = "https://api.bmssearch.net";
        TaskCompletionSource redirectTimedOut = NewBatchSignal();
        using var handler = new CollectionHttpHandler((uri, _) => Task.FromResult(uri.AbsoluteUri switch
        {
            api + "/first.zip" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            api + "/second.zip" => new HttpResponseMessage(HttpStatusCode.BadGateway),
            "https://entry.invalid/redirect.zip" => WireRedirect(api + "/unsent.zip", HttpStatusCode.TemporaryRedirect),
            api + "/usable.zip" => WireResponse("a"),
            _ => throw new AssertFailedException("送信すべきでない通信が開始されました " + uri)
        }));
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall();
        var dialogs = new RecordingPlaylistUrlDialogService();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => new PlaylistUrlAcquisitionOptionsSnapshot
            {
                CollectionConcurrency = 1,
                EnabledCollectionSources = ["Urls"],
                IdleTimeout = TimeSpan.FromMilliseconds(100),
                MaxFileSizeBytes = 4096,
            }, message =>
            {
                log.Enqueue(message);
                if (message.StartsWith("playlist_collection candidate_failed ", StringComparison.Ordinal)
                    && message.Contains(" exception=TaskCanceledException", StringComparison.Ordinal))
                {
                    redirectTimedOut.TrySetResult();
                }
            }, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5, api + "/first.zip"),
            CollectionRow(md5, api + "/second.zip"), CollectionRow(md5, "https://entry.invalid/redirect.zip"),
            CollectionRow(md5, api + "/usable.zip")]);
        try
        {
            await AdvanceHostPacingAsync(clock, operation);
            Task<TimeSpan> redirectPacing = clock.WaitForPacingAsync(TestContext.CancellationToken);
            await AwaitCollectionSignalAsync(redirectPacing, operation, "転送先の送信待ち");
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await AwaitCollectionSignalAsync(redirectTimedOut.Task, operation, "転送先で未送信のまま通信期限");
            clock.Advance(TimeSpan.FromMilliseconds(500));
            await operation.WaitAsync(TestContext.CancellationToken);
            CollectionAssert.AreEqual(new[] { api + "/first.zip", api + "/second.zip",
                "https://entry.invalid/redirect.zip", api + "/usable.zip" }, handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
            Assert.IsFalse(log.Any(message => message.StartsWith("playlist_collection paused_host ", StringComparison.Ordinal)));
            Assert.AreEqual(md5, install.Applies.Single().Choices.Single().Md5);
            Assert.AreEqual(CollectionSummary(1, 0, 1, 0, 0, 0), dialogs.Messages.Single().MessageBoxText);
        }
        finally
        {
            workspace.RequestPlaylistUrlShutdown();
            await operation;
        }
    }

    /// <summary>取消・終了は仮想時計を進めずに送信待ちを解除し、開始済みの本文が実終端に達するまで収集を終えません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HostAdmission_CancellationOrShutdownSkipsWaitingGetAndJoinsStartedBody(bool shutdown)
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
            "https://other.invalid/started.zip" => HostAdmissionResponse(new CollectionHttpBodyWithSecondRead(HoldBodyAsync)),
            _ => throw new AssertFailedException("待機中の要求が送信されました " + uri)
        }));
        var dialogs = new RecordingPlaylistUrlDialogService();
        var log = new ConcurrentQueue<string>();
        var install = new CollectionInstall { BeforeDispose = () => bodyReleased.TrySetResult() };
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install, dialogs,
            () => CollectionOptions(2, "Urls"), log.Enqueue, clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a, "https://api.bmssearch.net/first.zip"),
            CollectionRow(a, "https://api.bmssearch.net/waiting.zip"), CollectionRow(b, "https://other.invalid/started.zip")]);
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
            CollectionAssert.AreEquivalent(new[] { "https://api.bmssearch.net/first.zip", "https://other.invalid/started.zip" },
                handler.Requests.Select(uri => uri.AbsoluteUri).ToArray());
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
