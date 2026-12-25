using System.Diagnostics;
using BeMusicSeeker.Models.Utils;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;

namespace BeMusicSeeker.Tests;

/// <summary>Everythingの接続先の選択と、並列検索の失敗・終端を、実時間で待たない接続で確かめます。</summary>
[TestClass]
public sealed class EverythingSessionTests
{
    private const string LegacyName = "Everything IPC";

    private const string AlphaLegacyName = "Everything IPC (1.5a)";

    private static readonly string sessionName = "Everything IPC Session " + Process.GetCurrentProcess().SessionId;

    private static readonly string alphaSessionName = sessionName + " (1.5a)";

    private static readonly string[] candidateNames = [sessionName, LegacyName, alphaSessionName, AlphaLegacyName];

    /// <summary>
    /// 保証：存在する名前のうち、無名のインスタンスを1.5aより、現在のセッション付きを従来名より先に選び、選んだ接続先の応答を返す。
    /// 各名前は異なる応答を返すため、別の索引を採用する誤りも検出する。
    /// </summary>
    [TestMethod]
    [DataRow(0b1111, 0)]
    [DataRow(0b1110, 1)]
    [DataRow(0b1100, 2)]
    [DataRow(0b1000, 3)]
    [DataRow(0b0001, 0)]
    public void Selection_FollowsCandidateOrder(int existing, int expected)
    {
        var transport = new ScriptedEverythingTransport(name => (existing & (1 << Array.IndexOf(candidateNames, name))) != 0
            ? Respond(@"C:\" + Array.IndexOf(candidateNames, name) + ".wav")
            : null);

        CollectionAssert.AreEqual(new[] { @"C:\" + expected + ".wav" }, Search(transport.CreateClient().CreateSession()));
        CollectionAssert.AreEqual(candidateNames[..(expected + 1)], transport.OpenedNames.ToArray());
    }

    /// <summary>保証：開けない理由が不在以外なら、他の候補が存在しても別の索引へ進まずに失敗とする。</summary>
    [TestMethod]
    [DataRow("denied")]
    [DataRow("disconnected")]
    public void Selection_DoesNotAdvanceAfterFailureOtherThanAbsence(string failure)
    {
        var transport = new ScriptedEverythingTransport(name => name != sessionName
            ? Respond(@"C:\other.wav")
            : failure == "denied"
                ? throw new EverythingQueryException("everything_pipe_open_failed:5")
                : new ScriptedEverythingStream(_ => []));

        Assert.ThrowsExactly<EverythingQueryException>(() => Search(transport.CreateClient().CreateSession()));

        CollectionAssert.AreEqual(new[] { sessionName }, transport.OpenedNames.ToArray());
    }

    /// <summary>保証：どの名前も存在しなければ20周で失敗し、100msの待機は周回の間の19回だけにする。途中で現れれば接続する。</summary>
    [TestMethod]
    [DataRow(int.MaxValue, 20)]
    [DataRow(3, 3)]
    public void Selection_RetriesOnlyWhileEveryCandidateIsAbsent(int appearsInRound, int expectedRounds)
    {
        int legacyAttempts = 0;
        var transport = new ScriptedEverythingTransport(name => name == LegacyName && ++legacyAttempts == appearsInRound ? Respond(@"C:\a.wav") : null);
        EverythingSession session = transport.CreateClient().CreateSession();

        if (appearsInRound == int.MaxValue)
        {
            Assert.ThrowsExactly<EverythingQueryException>(() => Search(session));
        }
        else
        {
            Assert.AreEqual(1, Search(session).Length);
        }

        Assert.AreEqual(expectedRounds, legacyAttempts);
        CollectionAssert.AreEqual(Enumerable.Repeat(TimeSpan.FromMilliseconds(100), expectedRounds - 1).ToArray(), transport.Delays);
    }

    /// <summary>保証：使用中の待機は一つの接続要求で通算30秒までとし、再試行のたびに期限を延ばさず、別の名前へも進まない。</summary>
    [TestMethod]
    public void BusyPipe_FailsAtSingleOverallDeadline()
    {
        var transport = new ScriptedEverythingTransport(_ => Respond(@"C:\a.wav")) { IsBusy = _ => true };

        Assert.ThrowsExactly<EverythingQueryException>(() => Search(transport.CreateClient().CreateSession()));

        Assert.AreEqual(TimeSpan.FromSeconds(30), transport.Elapsed);
        CollectionAssert.AreEqual(new[] { sessionName }, transport.OpenedNames.Distinct().ToArray());
        Assert.AreEqual(0, transport.Delays.Count);
    }

    /// <summary>保証：使用中の接続口が期限内に空けば、その名前へ接続する。</summary>
    [TestMethod]
    public void BusyPipe_ConnectsWhenInstanceBecomesAvailable()
    {
        int attempts = 0;
        var transport = new ScriptedEverythingTransport(_ => Respond(@"C:\a.wav")) { IsBusy = _ => ++attempts < 3 };

        Assert.AreEqual(1, Search(transport.CreateClient().CreateSession()).Length);

        CollectionAssert.AreEqual(new[] { sessionName, sessionName, sessionName }, transport.OpenedNames.ToArray());
    }

    /// <summary>
    /// 保証：並列の検索と後続の照会は最初に選んだ名前だけを使う。優先順位の高い名前が後から現れても切り替えず、
    /// 選んだ名前が消えたら失敗とする。次のセッションは選び直す。
    /// </summary>
    [TestMethod]
    public void Session_KeepsFirstSelectionUntilItEnds()
    {
        HashSet<string> existing = [LegacyName];
        var transport = new ScriptedEverythingTransport(name => existing.Contains(name) ? Respond(@"C:\" + name.Length + ".wav") : null);
        EverythingClient client = transport.CreateClient();
        EverythingSession session = client.CreateSession();

        session.Execute(Query(), Query(), Query());
        existing.Add(sessionName);
        CollectionAssert.AreEqual(new[] { @"C:\" + LegacyName.Length + ".wav" }, Search(session));
        CollectionAssert.AreEqual(new[] { sessionName, LegacyName, LegacyName, LegacyName, LegacyName }, transport.OpenedNames.ToArray());

        existing.Remove(LegacyName);
        Assert.ThrowsExactly<EverythingQueryException>(() => Search(session));
        Assert.AreEqual(LegacyName, transport.OpenedNames[^1]);
        CollectionAssert.AreEqual(new[] { @"C:\" + sessionName.Length + ".wav" }, Search(client.CreateSession()));
    }

    /// <summary>
    /// 保証：一つの検索が失敗したら受信中の他の検索へ取消を届け、その受信が終わってから全接続を一度だけ破棄し、最初の失敗を返す。
    /// 取消を原因として返す誤りと、受信中の接続を破棄する誤りを検出する。
    /// </summary>
    [TestMethod]
    public void ParallelFailure_CancelsAndDrainsOtherQueriesBeforeDisposing()
    {
        var blocked = new GatedStream(new TaskCompletionSource().Task, []);
        // もう一方の検索が受信で止まった後に失敗させる。その検索が受信の前に失敗した場合は、届いた取消で待機を終える。
        var failing = new GatedStream(blocked.ReadStarted.Task, EverythingResponseBuilder.Frame(500u, []));
        var streams = new Queue<Stream>([blocked, failing]);
        var transport = new ScriptedEverythingTransport(_ =>
        {
            lock (streams)
            {
                return streams.Dequeue();
            }
        });

        EverythingQueryException failure = Assert.ThrowsExactly<EverythingQueryException>(
            () => transport.CreateClient().CreateSession().Execute(Query(), Query()));

        Assert.AreEqual("everything_response_code:500", failure.Reason);
        Assert.IsTrue(blocked.ReadCanceled);
        Assert.IsFalse(blocked.DisposedWhileReading);
        Assert.AreEqual(1, blocked.DisposeCount);
        Assert.AreEqual(1, failing.DisposeCount);
    }

    /// <summary>
    /// 保証：並列の検索の失敗が重なったら、発生順によらず、問い合わせの失敗ではない例外を元のスタック付きで伝える。
    /// なければ最初の問い合わせの失敗を伝える。どの場合も全検索の終了後に、全接続を一度だけ破棄する。
    /// 検出する誤り：内部の不具合を先の通信失敗で隠すこと、このセッションに由来しない取消を後続の取消とみなすこと、
    /// 最後の失敗や検索の並び順で原因を選ぶこと。
    /// </summary>
    /// <remarks>後に失敗する検索は、先の失敗による取消を受け取ってから失敗します。並び順では先に置きます。</remarks>
    [TestMethod]
    [DataRow("query", "internal", false)]
    [DataRow("query", "unrelated-cancellation", false)]
    [DataRow("internal", "query", true)]
    [DataRow("query", "query", true)]
    public void ParallelFailures_PreferNonQueryFailureOverQueryFailure(string earlierKind, string laterKind, bool expectsEarlier)
    {
        Exception earlier = CreateFailure(earlierKind, "earlier");
        Exception later = CreateFailure(laterKind, "later");
        var streams = new System.Collections.Concurrent.ConcurrentDictionary<string, ScriptedEverythingStream>();
        var transport = new ScriptedEverythingTransport(_ =>
        {
            ScriptedEverythingStream? stream = null;
            stream = new ScriptedEverythingStream(query =>
            {
                streams[query] = stream!;
                return EverythingResponseBuilder.ForFiles(false, @"C:\a.wav");
            });
            return stream;
        });
        var laterEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool earlierFailed = false;
        bool earlierFailedBeforeCancellation = false;

        Exception actual = Assert.Throws<Exception>(() => transport.CreateClient().CreateSession().Execute(
            new EverythingQuery("later", folders: false, includeLastWriteTime: false, _ =>
            {
                laterEntered.SetResult();
                streams["later"].RequestCancellationToken.WaitHandle.WaitOne();
                earlierFailedBeforeCancellation = Volatile.Read(ref earlierFailed);
                ThrowFromRow(later);
            }),
            new EverythingQuery("earlier", folders: false, includeLastWriteTime: false, _ =>
            {
                // もう一方が行を受け取る前に失敗した場合は、共有の取消で待機を終える。
                laterEntered.Task.Wait(streams["earlier"].RequestCancellationToken);
                Volatile.Write(ref earlierFailed, true);
                ThrowFromRow(earlier);
            })));

        Assert.IsTrue(earlierFailedBeforeCancellation);
        Assert.AreSame(expectsEarlier ? earlier : later, actual);
        StringAssert.Contains(actual.StackTrace, nameof(ThrowFromRow));
        Assert.AreEqual(2, streams.Count);
        Assert.IsTrue(streams.Values.All(stream => stream.DisposeCount == 1));
    }

    /// <summary>
    /// 保証：検索の失敗ではない例外は、代替の走査を選ばせる失敗へ変換せずにそのまま伝える。
    /// 実在するルートでは管理側の列挙が成功するため、代替へ進む誤りは例外の消失として検出する。
    /// </summary>
    [TestMethod]
    [DataRow(typeof(OperationCanceledException))]
    [DataRow(typeof(OutOfMemoryException))]
    [DataRow(typeof(InvalidOperationException))]
    public void NonQueryFailures_PropagateUnchanged(Type exceptionType)
    {
        var expected = (Exception)Activator.CreateInstance(exceptionType)!;
        var transport = new ScriptedEverythingTransport(_ => new ScriptedEverythingStream(_ => throw expected));
        EverythingClient client = transport.CreateClient();
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string root = workspace.RootDirectory;
        (string Label, Action Run)[] entrances =
        [
            ("グループ列挙", () => RootFileEnumerationService.EnumerateFilesWithFallback([root], [new RootFileEnumerationGroup("g", [".wav"])], client)),
            ("固定走査", () => new EverythingFileScanner(client).Scan([root], ChartDirectoryScanBuilder.ChartExtensions)),
            ("重複探索", () => WavOggCollisionFinder.Find([root], client))
        ];

        foreach ((string label, Action run) in entrances)
        {
            Assert.AreSame(expected, Assert.Throws<Exception>(run, label), label);
        }
    }

    private static Exception CreateFailure(string kind, string name) => kind switch
    {
        "query" => new EverythingQueryException("everything_test_" + name),
        "internal" => new InvalidOperationException(name),
        _ => new OperationCanceledException(new CancellationToken(canceled: true))
    };

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowFromRow(Exception failure) => throw failure;

    private static EverythingQuery Query() => new("q", folders: false, includeLastWriteTime: false, static _ => { });

    private static ScriptedEverythingStream Respond(string path) => new(_ => EverythingResponseBuilder.ForFiles(false, path));

    private static string[] Search(EverythingSession session)
    {
        List<string> paths = [];
        session.Execute(new EverythingQuery("q", folders: false, includeLastWriteTime: false, row => paths.Add(EverythingText.DecodeToString(row.Path))));
        return [.. paths];
    }

    /// <summary>指定したTaskが完了するまで応答を返さない接続です。応答を待つ受信は取消で終わります。</summary>
    /// <param name="gate">応答を許すTask。完了しないTaskを渡すと、受信は取消されるまで終わりません。</param>
    /// <param name="response">応答の全バイト列。</param>
    private sealed class GatedStream(Task gate, byte[] response) : Stream
    {
        private volatile bool reading;

        private int position;

        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool ReadCanceled { get; private set; }

        internal bool DisposedWhileReading { get; private set; }

        internal int DisposeCount { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            reading = true;
            ReadStarted.TrySetResult();
            try
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                int length = Math.Min(buffer.Length, response.Length - position);
                response.AsMemory(position, length).CopyTo(buffer);
                position += length;
                return length;
            }
            catch (OperationCanceledException)
            {
                ReadCanceled = true;
                throw;
            }
            finally
            {
                reading = false;
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            DisposedWhileReading |= reading;
            DisposeCount++;
            base.Dispose(disposing);
        }
    }
}
