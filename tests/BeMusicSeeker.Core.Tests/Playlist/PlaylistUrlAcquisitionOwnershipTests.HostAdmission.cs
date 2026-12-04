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
    /// <summary>作品照会の実GETはパターン照会の開始から599msでは進まず、600msで送信されます。</summary>
    [TestMethod]
    public async Task HostAdmission_UsesSixHundredMillisecondsBetweenPatternAndWork()
    {
        using var files = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        var clock = new HostPacingClock();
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
            new RecordingPlaylistUrlDialogService(), () => CollectionOptions(1, "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(md5)]);
        try
        {
            Task<TimeSpan> timer = clock.WaitForPacingAsync(TestContext.CancellationToken);
            await AwaitCollectionSignalAsync(timer, operation, "作品照会の送信間隔");
            Assert.AreEqual(TimeSpan.FromMilliseconds(600), await timer);
            clock.Advance(TimeSpan.FromMilliseconds(599));
            Assert.IsFalse(workSent.Task.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            await AwaitCollectionSignalAsync(workSent.Task, operation, "600ms後の作品照会");
            Assert.AreEqual(TimeSpan.FromMilliseconds(600).Ticks, await workSent.Task);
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
    public async Task HostAdmission_BmsSearchHoldsItsSingleSlotThroughMetadataBody()
    {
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
                Assert.AreEqual(TimeSpan.FromMilliseconds(600).Ticks, clock.GetTimestamp());
                return WireResponse("b");
            }
            Assert.AreEqual("https://other.invalid/c.zip", uri.AbsoluteUri);
            await metadata.Started.Task.WaitAsync(token);
            otherSent.SetResult();
            return WireResponse("c");
        });
        var install = new CollectionInstall();
        PlaylistWorkspaceViewModel workspace = CreateCollectionHttpWorkspace(files.RootDirectory, handler, install,
            new RecordingPlaylistUrlDialogService(), () => CollectionOptions(2, "Urls", "BmsSearch"), timeProvider: clock);
        Task operation = workspace.RunPlaylistExternalPackageLookupAsync([CollectionRow(a),
            CollectionRow(b, "http://API.BMSSEARCH.NET:8080/b.zip"), CollectionRow(c, "https://other.invalid/c.zip")]);
        try
        {
            await ConcurrencyProbe.AssertCompletesWhileHeldAsync(otherSent.Task, "メタ本文の処理中の別ホスト", operation);
            clock.Advance(TimeSpan.FromMilliseconds(600));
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
            dialogs, () => CollectionOptions(4, "Urls", "Lr2Ir"));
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
            () => new PlaylistUrlAcquisitionOptionsSnapshot { ManualImportConcurrency = 4, IdleTimeout = TimeSpan.FromSeconds(20), MaxFileSizeBytes = 4096 },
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
    private sealed class HostPacingClock : TimeProvider
    {
        private readonly ManualRequestTimeProvider clock = new();
        private readonly Channel<TimeSpan> pacingTimers = Channel.CreateUnbounded<TimeSpan>();

        public override long TimestampFrequency => clock.TimestampFrequency;
        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = clock.CreateTimer(callback, state, dueTime, period);
            if (dueTime >= TimeSpan.FromMilliseconds(500) && dueTime <= TimeSpan.FromMilliseconds(600))
            {
                pacingTimers.Writer.TryWrite(dueTime);
            }
            return timer;
        }

        internal void Advance(TimeSpan amount) => clock.Advance(amount);
        internal Task<TimeSpan> WaitForPacingAsync(CancellationToken token) => pacingTimers.Reader.ReadAsync(token).AsTask();
    }
}
