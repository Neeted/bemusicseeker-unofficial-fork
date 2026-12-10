using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Components;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Processes;
using Ribbit.BMS;
using Ribbit.Media.Video;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackBgaSessionTests
{
    // RGBA の左から不透明な純黒、不透明な #010101、 (100, 150, 200, 128) の三画素です。
    private const string AlphaImage = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAABCAYAAAAb4BS0AAAAFUlEQVR4nGNgYGD4z8jI+D9l2okGABN2BETg2cKRAAAAAElFTkSuQmCC";

    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// 静止画を実ファイルから読み込み、BMSの中・上層でだけ純黒を抜き、近似色と既存アルファを保持することを確認する。
    /// bmson・ベース・動画への黒抜きの波及、および表示中の静止画ファイルハンドルの残留を検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BlackKeyAppliesOnlyToBmsOverlayImages(bool bmson)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string image = WriteAlphaImage(workspace);
        if (!bmson)
        {
            CopyVideo(workspace, "index-mpeg1.m1v");
        }
        string chartPath = workspace.GetPath(bmson ? "alpha.bmson" : "alpha.bms");
        File.WriteAllText(chartPath, bmson
            ? """
                {"info":{"init_bpm":120},"sound_channels":[{"name":"tone.wav","notes":[{"x":1,"y":960}]}],
                 "bga":{"bga_header":[{"id":1,"name":"alpha.png"}],
                        "bga_events":[{"y":0,"id":1}],"layer_events":[{"y":0,"id":1}]}}
                """
            : """
                #BPM 120
                #WAV01 tone.wav
                #BMP01 alpha.png
                #BMP02 index-mpeg1.m1v
                #00004:01
                #00007:01
                #0000A:01
                #00107:02
                #0010A:02
                #00311:01
                """);
        PlaybackBgaSession session = CreateSession(chartPath);
        try
        {
            ProcessDeadline deadline = DisplayDeadline();
            PlaybackBgaFrames frames = await WaitForFramesAsync(session, TimeSpan.Zero, 0, deadline,
                frame => frame.Base is not null && frame.Layer is not null && (bmson || frame.Upper is not null));

            AssertAlphaPixels(frames.Base?.Image, 255);
            AssertAlphaPixels(frames.Layer?.Image, bmson ? (byte)255 : (byte)0);
            if (bmson)
            {
                Assert.IsNull(frames.Upper);
            }
            else
            {
                AssertAlphaPixels(frames.Upper?.Image, 0);
            }

            using FileStream exclusive = File.Open(image, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (!bmson)
            {
                // 番号付き MPEG の先頭フレームは全ビットが 0 のため、帯はすべて不透明な純黒です。
                await WaitForFramesAsync(session, TimeSpan.FromSeconds(2), 0, deadline,
                    frame => HasColor(frame.Layer, Colors.Black, height: 32, tolerance: 0)
                        && HasColor(frame.Upper, Colors.Black, height: 32, tolerance: 0));
            }
        }
        finally
        {
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// 2秒の発火からRGB動画を素材時刻で進め、4秒の同素材再発火、末尾への直接シーク、巻戻しで表示される絵を確認する。
    /// 曲内時刻の誤用、素材名だけによる発火の同一視、旧フレームの残留を検出する。
    /// </summary>
    [TestMethod]
    public async Task MovieUsesEventTimeAndRestartsOnRetriggerAndRewind()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        CopyVideo(workspace);
        string chartPath = workspace.GetPath("events.bms");
        File.WriteAllText(chartPath, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 rgb-h264.mp4
            #00104:01
            #00204:01
            #00311:01
            """);
        PlaybackBgaSession session = CreateSession(chartPath);
        try
        {
            ProcessDeadline deadline = DisplayDeadline();
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(TimeSpan.Zero, 0));
            PlaybackBgaFrames firstRed = await WaitForColorAsync(session, 2060, 0, Colors.Red, deadline);
            Assert.AreSame(firstRed.Base?.Video, session.Update(TimeSpan.FromMilliseconds(2060), 0).Base?.Video);
            await WaitForColorAsync(session, 2140, 0, Colors.Lime, deadline);
            await WaitForColorAsync(session, 2220, 0, Colors.Blue, deadline);

            PlaybackBgaFrames retriggered = await WaitForColorAsync(session, 4060, 0, Colors.Red, deadline);
            Assert.AreNotSame(firstRed.Base?.Video, retriggered.Base?.Video,
                "同じ動画の再発火では、転送済みの旧フレームと区別できる参照を返します。");
            Assert.IsTrue(HasColor(firstRed.Base, Colors.Red), "旧復号器の破棄後も、公開済みの画素を使用できます。");
            await WaitForColorAsync(session, 3000, 1, Colors.Blue, deadline);
            await WaitForColorAsync(session, 2060, 2, Colors.Red, deadline);
        }
        finally
        {
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// 読取り中に同じイベントをシークするか、同じ動画が再発火したとき、取得済みの旧フレームが公開されないことを確認する。
    /// 次の実フレームを取得中に閉じ、取消だけで回収を完了したり、読取りの解放を呼出元で同期的に待つ誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(140, 1L)]
    [DataRow(2140, 0L)]
    public async Task SupersededFrameIsDiscardedAndCloseWaitsForCurrentRead(int nextPositionMs, long nextRevision)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string video = CopyVideo(workspace);
        string chartPath = workspace.GetPath("in-flight.bms");
        File.WriteAllText(chartPath, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 rgb-h264.mp4
            #00004:01
            #00104:01
            #00211:01
            """);
        var firstPosition = TimeSpan.FromMilliseconds(60);
        var nextPosition = TimeSpan.FromMilliseconds(nextPositionMs);
        var firstRead = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextRead = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseNext = new ManualResetEventSlim();

        VideoFrame ReadVideoFrame(FfmpegVideoDecoder decoder, TimeSpan mediaTime, CancellationToken token)
        {
            (TaskCompletionSource<CancellationToken>? arrival, ManualResetEventSlim? release) = mediaTime == firstPosition ? (firstRead, releaseFirst) : (nextRead, releaseNext);
            VideoFrame frame;
            try { frame = decoder.ReadFrame(mediaTime, token); }
            catch (Exception failure)
            {
                arrival.TrySetException(failure);
                throw;
            }
            arrival.TrySetResult(token);
            // 取消直前に取得できた実フレームをワーカーへ返し、公開可否の判定を通す。
            release.Wait(TestContext.CancellationToken);
            return frame;
        }

        var session = new PlaybackBgaSession(PlaybackChart.Load(chartPath).CreateBgaTimeline(),
            new PlaybackBgaResources(chartPath), ReadVideoFrame);
        try
        {
            ProcessDeadline deadline = DisplayDeadline();
            session.Update(firstPosition, 0);
            CancellationToken oldToken = await firstRead.Task.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            await WhileFrameHeldAsync(releaseFirst, () =>
            {
                Assert.IsNull(session.Update(nextPosition, nextRevision).Base);
                Assert.IsTrue(oldToken.IsCancellationRequested);
            });

            CancellationToken nextToken = await nextRead.Task.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            Task? close = null;
            await WhileFrameHeldAsync(releaseNext, () =>
            {
                Assert.IsNull(session.Update(nextPosition, nextRevision).Base, "旧フレームを新しい位置に公開しました。");
                Assert.IsFalse(nextToken.IsCancellationRequested);
                close = session.CloseAsync();
                Assert.IsTrue(nextToken.IsCancellationRequested);
                Assert.IsFalse(close.IsCompleted, "フレームの読取り中に回収を完了しました。");
                Assert.ThrowsExactly<IOException>(() => File.Open(video, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
            });
            Assert.IsNotNull(close);
            await close;
            using FileStream exclusive = File.Open(video, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            releaseFirst.Set();
            releaseNext.Set();
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// 壊れた素材で中間レイヤーが空になっても、ベース動画と上層は表示され、後続の中間レイヤーを表示できることを確認する。
    /// 次のフレーム要求を挟んで停止し、呼出し側が復号した動画を排他的に開けることを確認する。
    /// </summary>
    [TestMethod]
    public async Task BrokenLayerLeavesOtherLayersUsableAndCloseReleasesVideo()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string video = CopyVideo(workspace);
        WriteAlphaImage(workspace);
        File.WriteAllText(workspace.GetPath("broken.mp4"), "映像のない不正な入力");
        string chartPath = workspace.GetPath("broken-layer.bms");
        File.WriteAllText(chartPath, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 rgb-h264.mp4
            #BMP02 alpha.png
            #BMP03 broken.mp4
            #00004:01
            #00007:02
            #0000A:02
            #00104:01
            #00107:03
            #00204:01
            #00207:02
            #00311:01
            """);
        PlaybackBgaSession session = CreateSession(chartPath);
        try
        {
            ProcessDeadline deadline = DisplayDeadline();
            await WaitForFramesAsync(session, TimeSpan.FromMilliseconds(140), 0, deadline,
                frame => HasColor(frame.Base, Colors.Lime) && frame.Layer is not null && frame.Upper is not null);
            await WaitForFramesAsync(session, TimeSpan.FromMilliseconds(2220), 0, deadline,
                frame => HasColor(frame.Base, Colors.Blue) && frame.Layer is null && frame.Upper is not null);

            await WaitForFramesAsync(session, TimeSpan.FromMilliseconds(4060), 0, deadline,
                frame => HasColor(frame.Base, Colors.Red) && frame.Layer is not null && frame.Upper is not null);
            session.Update(TimeSpan.FromMilliseconds(4140), 0);
            Task close = session.CloseAsync();
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(TimeSpan.FromMilliseconds(4140), 0));
            await close;

            using FileStream exclusive = File.Open(video, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// 次の静止画を発火前に解決し、その途中でも現在の動画が進むことを確認する。
    /// 発火後は準備が終わるまで直前の動画や静止画とその発火を保ち、再発火した準備済み画像へ初回の更新で切り替える。
    /// </summary>
    [TestMethod]
    public async Task StillImagesPreloadDuringVideoAndRetriggerFromCache()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = CreateTemporaryChart(workspace, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 rgb-h264.mp4
            #BMP02 alpha.png
            #BMP03 another.png
            #00004:01
            #00104:02
            #00204:03
            #00304:02
            #00511:01
            """);
        CopyVideo(workspace);
        WriteAlphaImage(workspace);
        File.WriteAllBytes(workspace.GetPath("another.png"), Convert.FromBase64String(AlphaImage));
        using var firstStill = new ImageLookupGate();
        using var nextStill = new ImageLookupGate();
        PlaybackBgaSession session = CreateTemporarySession(workspace, chartPath, path =>
        {
            switch (Path.GetFileName(path))
            {
                case "alpha.png": firstStill.Hold(TestContext.CancellationToken); break;
                case "another.png": nextStill.Hold(TestContext.CancellationToken); break;
            }

            return path;
        });

        ProcessDeadline deadline = DisplayDeadline();
        await WithImageLookupsAsync(session, deadline, async () =>
        {
            session.Update(TimeSpan.FromMilliseconds(60), 0);
            await firstStill.Arrived.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            PlaybackBgaFrames firstVideo = await WaitForColorAsync(session, 60, 0, Colors.Red, deadline);
            PlaybackBgaFrames laterVideo = await WaitForColorAsync(session, 140, 0, Colors.Lime, deadline);
            Assert.AreEqual(firstVideo.Base?.Trigger, laterVideo.Base?.Trigger);
            var firstEvent = TimeSpan.FromSeconds(2);
            PlaybackBgaFrame? heldVideo = session.Update(firstEvent, 0).Base;
            Assert.AreSame(laterVideo.Base?.Video, heldVideo?.Video);
            Assert.AreEqual(laterVideo.Base?.Trigger, heldVideo?.Trigger);
            firstStill.Release();

            PlaybackBgaFrames firstImage = await WaitForFramesAsync(session, firstEvent, 0, deadline,
                frames => frames.Base?.Image is not null);
            await nextStill.Arrived.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            var nextEvent = TimeSpan.FromSeconds(4);
            PlaybackBgaFrame? heldImage = session.Update(nextEvent, 0).Base;
            Assert.AreSame(firstImage.Base?.Image, heldImage?.Image);
            Assert.AreEqual(firstImage.Base?.Trigger, heldImage?.Trigger);
            nextStill.Release();

            await WaitForFramesAsync(session, nextEvent, 0, deadline,
                frames => frames.Base?.Image is { } image && !ReferenceEquals(firstImage.Base?.Image, image));
            PlaybackBgaFrame? repeated = session.Update(TimeSpan.FromSeconds(6), 0).Base;
            Assert.AreSame(firstImage.Base?.Image, repeated?.Image);
            Assert.AreNotEqual(firstImage.Base?.Trigger, repeated?.Trigger);
        }, firstStill, nextStill);
    }

    /// <summary>
    /// 中層で未定義のIDが発火した更新と、欠落または破損した静止画の発火で、中層だけを消去する。
    /// 失敗した素材が読み取れるようになった後の発火で復帰し、失敗を曲内で保存し続ける誤りを検出する。
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClearAndFailedStillLeaveOtherLayersAndLaterImageUsable(bool broken)
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        WriteAlphaImage(workspace);
        string failed = workspace.GetPath("failed.png");
        if (broken)
        {
            File.WriteAllText(failed, "画像のない不正な入力");
        }

        string chartPath = workspace.GetPath("failed-still.bms");
        File.WriteAllText(chartPath, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 alpha.png
            #BMP02 failed.png
            #00004:01
            #00007:01
            #0000A:01
            #00107:99
            #00207:01
            #00307:02
            #00407:01
            #00507:02
            #00611:01
            """);
        PlaybackBgaSession session = CreateSession(chartPath);
        try
        {
            ProcessDeadline deadline = DisplayDeadline();
            PlaybackBgaFrames initial = await WaitForFramesAsync(session, TimeSpan.Zero, 0, deadline,
                frames => frames.Base is not null && frames.Layer is not null && frames.Upper is not null);
            PlaybackBgaFrames emptyLayer = initial with { Layer = null };
            Assert.AreEqual(emptyLayer, session.Update(TimeSpan.FromSeconds(2), 0));
            PlaybackBgaFrames repeated = session.Update(TimeSpan.FromSeconds(4), 0);
            Assert.AreEqual(initial with { Layer = repeated.Layer }, repeated);
            Assert.AreSame(initial.Layer?.Image, repeated.Layer?.Image);
            PlaybackBgaFrames failedLayer = await WaitForFramesAsync(session, TimeSpan.FromSeconds(6), 0, deadline,
                frames => frames.Layer is null);
            Assert.AreEqual(emptyLayer, failedLayer);

            File.WriteAllBytes(failed, Convert.FromBase64String(AlphaImage));
            PlaybackBgaFrames recovered = await WaitForFramesAsync(session, TimeSpan.FromSeconds(10), 0, deadline,
                frames => frames.Layer is not null);
            Assert.AreEqual(initial with { Layer = recovered.Layer }, recovered);
        }
        finally
        {
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// キャッシュに収まらない表示済みの静止画へシークし、移動先の最初の更新で同じ画像を表示することを確認する。
    /// 同じ発火内でシーク世代を更新し、キャッシュ外の準備済み画像まで捨てて空の表示を返す誤りを検出する。
    /// </summary>
    [TestMethod]
    public async Task SeekReusesPreparedStillLargerThanImageCache()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        // 圧縮できる単色PNGを用意し、復号後の4096 × 2049 × 4バイトで32 MiBの上限を超えます。
        const int width = 4096;
        const int height = 2049;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Gray8, null, new byte[width * height], width)));
        using (FileStream image = File.Create(workspace.GetPath("large.png")))
        {
            encoder.Save(image);
        }

        string chartPath = workspace.GetPath("large-still.bms");
        File.WriteAllText(chartPath, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 large.png
            #00004:01
            #00104:01
            #00211:01
            """);
        PlaybackBgaSession session = CreateSession(chartPath);
        try
        {
            PlaybackBgaFrames initial = await WaitForFramesAsync(session, TimeSpan.Zero, 0, DisplayDeadline(),
                frames => frames.Base is not null);

            PlaybackBgaFrame? seek = session.Update(TimeSpan.FromSeconds(1), 1).Base;
            Assert.AreSame(initial.Base?.Image, seek?.Image);
            Assert.AreNotEqual(initial.Base?.Trigger, seek?.Trigger);
            Assert.AreSame(initial.Base?.Image, session.Update(TimeSpan.FromSeconds(2), 2).Base?.Image);
        }
        finally
        {
            await session.CloseAsync();
        }
    }

    /// <summary>
    /// 静止画の解決中にシークすると旧表示を消し、旧位置の処理結果を現在の表示や同素材の再選択に使わない。
    /// 移動先の解決中に閉じても呼出元を止めず、解決の終了まで回収を完了しないことを確認する。
    /// </summary>
    [TestMethod]
    public async Task SeekDiscardsPendingStillAndCloseWaitsForLookup()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string chartPath = CreateTemporaryChart(workspace, """
            #BPM 120
            #WAV01 tone.wav
            #BMP01 alpha.png
            #BMP02 old.png
            #BMP03 destination.png
            #00004:01
            #00104:02
            #00204:03
            #00311:01
            """);
        WriteAlphaImage(workspace);
        File.WriteAllBytes(workspace.GetPath("old.png"), Convert.FromBase64String(AlphaImage));
        File.WriteAllBytes(workspace.GetPath("destination.png"), Convert.FromBase64String(AlphaImage));

        using var oldImage = new ImageLookupGate();
        using var destination = new ImageLookupGate();
        PlaybackBgaSession session = CreateTemporarySession(workspace, chartPath, path =>
        {
            switch (Path.GetFileName(path))
            {
                case "old.png": oldImage.Hold(TestContext.CancellationToken); break;
                case "destination.png": destination.Hold(TestContext.CancellationToken); break;
            }
            return path;
        });

        ProcessDeadline deadline = DisplayDeadline();
        await WithImageLookupsAsync(session, deadline, async () =>
        {
            await WaitForFramesAsync(session, TimeSpan.Zero, 0, deadline, frames => frames.Base is not null);
            await oldImage.Arrived.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            var destinationTime = TimeSpan.FromSeconds(4);
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(destinationTime, 1));
            oldImage.Release();

            await destination.Arrived.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(destinationTime, 1));
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(TimeSpan.FromSeconds(2), 2));
            Task close = session.CloseAsync();
            Assert.IsFalse(close.IsCompleted, "静止画の解決中に回収を完了しました。");
            Assert.AreEqual(PlaybackBgaFrames.Empty, session.Update(destinationTime, 2));
            destination.Release();
            await close;
        }, oldImage, destination);
    }

    private static string CreateTemporaryChart(TestWorkspace workspace, string chart)
    {
        string chartPath = workspace.GetPath("installed/chart.bms");
        Directory.CreateDirectory(workspace.GetPath("installed"));
        File.WriteAllText(chartPath, chart);
        return chartPath;
    }

    private static PlaybackBgaSession CreateTemporarySession(TestWorkspace workspace, string chartPath, Func<string, string?> findOwnedPath) =>
        new(PlaybackChart.Load(chartPath).CreateBgaTimeline(),
            new PlaybackBgaResources(chartPath, workspace.RootDirectory, workspace.GetPath("installed"), findOwnedPath));

    private async Task WithImageLookupsAsync(PlaybackBgaSession session, ProcessDeadline deadline, Func<Task> observe,
        params ImageLookupGate[] lookups)
    {
        Task probe = ConcurrencyProbe.StartDedicatedAsync(observe);
        try
        {
            await probe.WaitAsync(deadline.Remaining, TestContext.CancellationToken);
        }
        finally
        {
            foreach (ImageLookupGate lookup in lookups)
            {
                lookup.Release();
            }

            try { await probe; }
            finally { await session.CloseAsync(); }
        }
    }

    private sealed class ImageLookupGate : IDisposable
    {
        private readonly TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new();

        public Task Arrived => arrived.Task;

        public void Hold(CancellationToken token)
        {
            arrived.TrySetResult();
            release.Wait(token);
        }

        public void Release() => release.Set();

        public void Dispose() => release.Dispose();
    }

    private static PlaybackBgaSession CreateSession(string chartPath) =>
        new(PlaybackChart.Load(chartPath).CreateBgaTimeline(), new PlaybackBgaResources(chartPath));

    private static string WriteAlphaImage(TestWorkspace workspace)
    {
        string path = workspace.GetPath("alpha.png");
        File.WriteAllBytes(path, Convert.FromBase64String(AlphaImage));
        return path;
    }

    private static string CopyVideo(TestWorkspace workspace, string name = "rgb-h264.mp4")
    {
        string path = workspace.GetPath(name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "video", name), path);
        return path;
    }

    private static ProcessDeadline DisplayDeadline() => ProcessDeadline.FromSuiteEnvironment(TimeSpan.FromSeconds(15));

    private static async Task WhileFrameHeldAsync(ManualResetEventSlim release, Action observe)
    {
        Task probe = ConcurrencyProbe.StartDedicated(observe);
        try { ConcurrencyProbe.AssertCompletesWhileHeld(probe, "動画の読取り中に表示要求と閉鎖要求が戻ること"); }
        finally
        {
            release.Set();
            await probe;
        }
    }

    private Task<PlaybackBgaFrames> WaitForColorAsync(PlaybackBgaSession session, int milliseconds,
        long revision, Color color, ProcessDeadline deadline) =>
        WaitForFramesAsync(session, TimeSpan.FromMilliseconds(milliseconds), revision, deadline, frame => HasColor(frame.Base, color));

    private async Task<PlaybackBgaFrames> WaitForFramesAsync(PlaybackBgaSession session, TimeSpan position,
        long revision, ProcessDeadline deadline, Func<PlaybackBgaFrames, bool> condition)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        cancellation.CancelAfter(deadline.Remaining);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        while (true)
        {
            PlaybackBgaFrames frames = session.Update(position, revision);
            if (condition(frames))
            {
                return frames;
            }

            try
            {
                await timer.WaitForNextTickAsync(cancellation.Token);
            }
            catch (OperationCanceledException) when (!TestContext.CancellationToken.IsCancellationRequested)
            {
                Assert.Fail($"曲内 {position}、シーク世代 {revision} の BGA が期待した表示に到達しませんでした。");
            }
        }
    }

    private static void AssertAlphaPixels(BitmapSource? image, byte blackAlpha)
    {
        Assert.IsNotNull(image);
        Assert.IsTrue(image.IsFrozen);
        Assert.AreEqual(PixelFormats.Bgra32, image.Format);
        Assert.AreEqual(3, image.PixelWidth);
        Assert.AreEqual(1, image.PixelHeight);
        byte[] pixels = new byte[12];
        image.CopyPixels(pixels, pixels.Length, 0);
        byte[] expected = [0, 0, 0, blackAlpha, 1, 1, 1, 255, 200, 150, 100, 128];
        CollectionAssert.AreEqual(expected, pixels);
    }

    private static bool HasColor(PlaybackBgaFrame? frame, Color color, int height = 48, int tolerance = 16)
    {
        if (frame?.Video is not { Width: 64 } video || video.Height != height)
        {
            return false;
        }

        ReadOnlySpan<byte> bgra = video.Pixels.Span.Slice(video.Stride * (height / 2) + 32 * 4, 4);
        return Math.Abs(bgra[0] - color.B) <= tolerance && Math.Abs(bgra[1] - color.G) <= tolerance
            && Math.Abs(bgra[2] - color.R) <= tolerance && bgra[3] == 255;
    }
}
