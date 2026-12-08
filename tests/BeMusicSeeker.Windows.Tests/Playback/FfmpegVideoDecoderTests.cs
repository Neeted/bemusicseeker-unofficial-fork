using System.Diagnostics;
using System.IO;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using Ribbit.Media.Video;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class FfmpegVideoDecoderTests
{
    /// <summary>
    /// 各実コンテナ／コーデックで素材の最初の絵をゼロとし、前進・巻戻し・末尾への直接移動で表示中の絵を返すことを確認する。
    /// 先のフレームの採用、復号器に残る最終フレームの欠落、末尾での読取順への依存を検出する。
    /// </summary>
    /// <remarks>
    /// 固定入力は、64x48 の赤・緑・青を各二枚ずつ 25 fps で並べた RGB24 から FFmpeg 7.1 で
    /// YUV420p に符号化したもの。元の RGB を独立した判定値とし、圧縮と色空間変換による差を許容する。
    /// </remarks>
    [TestMethod]
    [DataRow("rgb-mpeg1.mpg")]
    [DataRow("rgb-mpeg2.mpg")]
    [DataRow("rgb-mpeg4.avi")]
    [DataRow("rgb-wmv2.wmv")]
    [DataRow("rgb-h264.mp4")]
    [DataRow("rgb-vp9.webm")]
    public void ReadFrame_SelectsTheDisplayedFrameAcrossSeeksAndEndOfFile(string fixture)
    {
        string path = GetVideoPath(fixture);
        using var decoder = FfmpegVideoDecoder.Open(path, CancellationToken.None);
        AssertColor(decoder.ReadFrame(TimeSpan.Zero, CancellationToken.None), red: 255, green: 0, blue: 0);
        AssertColor(decoder.ReadFrame(TimeSpan.FromMilliseconds(60), CancellationToken.None), red: 255, green: 0, blue: 0);
        AssertColor(decoder.ReadFrame(TimeSpan.FromMilliseconds(140), CancellationToken.None), red: 0, green: 255, blue: 0);
        AssertColor(decoder.ReadFrame(TimeSpan.FromMilliseconds(220), CancellationToken.None), red: 0, green: 0, blue: 255);
        AssertColor(decoder.ReadFrame(TimeSpan.FromMilliseconds(60), CancellationToken.None), red: 255, green: 0, blue: 0);
        AssertColor(decoder.ReadFrame(TimeSpan.FromSeconds(2), CancellationToken.None), red: 0, green: 0, blue: 255);

        using var freshDecoder = FfmpegVideoDecoder.Open(path, CancellationToken.None);
        AssertColor(freshDecoder.ReadFrame(TimeSpan.FromSeconds(2), CancellationToken.None), red: 0, green: 0, blue: 255);
    }

    /// <summary>
    /// 25 fps の MPEG-1/2 を複数の GOP にまたがって直接移動・逆行し、表示順のフレーム番号が合うことを確認する。
    /// MPEG-PS の提示時刻と復号時刻の違いや、映像単体の提示時刻の欠落によるずれを検出する。
    /// </summary>
    /// <remarks>横8区画の黒白に 0 始まりのフレーム番号を下位ビットから埋め込んだ、160フレームの固定入力を使う。</remarks>
    [TestMethod]
    [DataRow("index-mpeg1.mpg")]
    [DataRow("index-mpeg2.mpg")]
    [DataRow("index-mpeg1.m1v")]
    public void ReadFrame_SelectsNumberedMpegFramesAfterLongSeeksAndRewind(string fixture)
    {
        using var decoder = FfmpegVideoDecoder.Open(GetVideoPath(fixture), CancellationToken.None);
        AssertFrameNumber(decoder.ReadFrame(TimeSpan.FromMilliseconds(3180), CancellationToken.None), 79);
        AssertFrameNumber(decoder.ReadFrame(TimeSpan.FromMilliseconds(2820), CancellationToken.None), 70);
        AssertFrameNumber(decoder.ReadFrame(TimeSpan.FromMilliseconds(6359.9), CancellationToken.None), 158);
        AssertFrameNumber(decoder.ReadFrame(TimeSpan.FromSeconds(7), CancellationToken.None), 159);
    }

    /// <summary>表示中の同一フレームへの連続照会は同じ結果を返し、続く読取りや破棄が既に返した画素を書き換えないことを確認する。</summary>
    [TestMethod]
    public void ReadFrame_ReusesTheSameFrameAndKeepsReturnedPixelsValid()
    {
        VideoFrame red;
        VideoFrame green;
        using (var decoder = FfmpegVideoDecoder.Open(GetVideoPath("rgb-h264.mp4"), CancellationToken.None))
        {
            red = decoder.ReadFrame(TimeSpan.Zero, CancellationToken.None);
            Assert.AreSame(red, decoder.ReadFrame(TimeSpan.FromMilliseconds(20), CancellationToken.None));
            green = decoder.ReadFrame(TimeSpan.FromMilliseconds(140), CancellationToken.None);
            AssertColor(red, red: 255, green: 0, blue: 0);
            AssertColor(green, red: 0, green: 255, blue: 0);
        }

        AssertColor(red, red: 255, green: 0, blue: 0);
        AssertColor(green, red: 0, green: 255, blue: 0);
    }

    /// <summary>非ASCIIパスで欠落・共有違反・壊れた内容の失敗を区別し、同じパスで後から復号できることを確認する。</summary>
    [TestMethod]
    public void Open_ReleasesInvalidInputAndCanOpenAReplacementAtTheSamePath()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("映像素材.mp4");
        Assert.ThrowsExactly<FileNotFoundException>(() => FfmpegVideoDecoder.Open(path, CancellationToken.None));

        File.WriteAllText(path, "動画として不正な内容");
        Assert.ThrowsExactly<InvalidDataException>(() => FfmpegVideoDecoder.Open(path, CancellationToken.None));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        File.Copy(GetVideoPath("rgb-h264.mp4"), path, overwrite: true);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsExactly<IOException>(() => FfmpegVideoDecoder.Open(path, CancellationToken.None));
        }
        using var replacement = FfmpegVideoDecoder.Open(path, CancellationToken.None);
        AssertColor(replacement.ReadFrame(TimeSpan.FromMilliseconds(140), CancellationToken.None), red: 0, green: 255, blue: 0);
    }

    /// <summary>読取りに取消を渡すと素材を解放し、旧復号器は終了して、同じファイルを開き直せることを確認する。</summary>
    [TestMethod]
    public void ReadFrame_CancellationClosesTheInputAndAllowsReopen()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = workspace.GetPath("取消後に開き直す動画.webm");
        File.Copy(GetVideoPath("rgb-vp9.webm"), path);
        using var cancellation = new CancellationTokenSource();
        using var decoder = FfmpegVideoDecoder.Open(path, cancellation.Token);
        VideoFrame red = decoder.ReadFrame(TimeSpan.Zero, cancellation.Token);

        cancellation.Cancel();
        OperationCanceledException canceled = Assert.ThrowsExactly<OperationCanceledException>(
            () => decoder.ReadFrame(TimeSpan.FromMilliseconds(140), cancellation.Token));
        Assert.AreEqual(cancellation.Token, canceled.CancellationToken);
        Assert.ThrowsExactly<ObjectDisposedException>(() => decoder.ReadFrame(TimeSpan.Zero, CancellationToken.None));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        using var reopened = FfmpegVideoDecoder.Open(path, CancellationToken.None);
        AssertColor(reopened.ReadFrame(TimeSpan.FromMilliseconds(140), CancellationToken.None), red: 0, green: 255, blue: 0);
        AssertColor(red, red: 255, green: 0, blue: 0);
    }

    /// <summary>映像の復号後に Windows がロードしたモジュールの実パスを調べ、配布された橋渡しと FFmpeg 一式が選ばれることを確認する。</summary>
    [TestMethod]
    public void Open_LoadsTheBridgeAndAllPrivateDependenciesFromApplicationAssets()
    {
        using var decoder = FfmpegVideoDecoder.Open(GetVideoPath("rgb-h264.mp4"), CancellationToken.None);
        AssertColor(decoder.ReadFrame(TimeSpan.Zero, CancellationToken.None), red: 255, green: 0, blue: 0);

        string nativeDirectory = Path.Combine(ApplicationPathPolicy.Current.AssetsDirectory, "libs", "x64");
        using var process = Process.GetCurrentProcess();
        ProcessModule[] modules = process.Modules.Cast<ProcessModule>().ToArray();
        string[] names = ["bms_video.dll", "avformat-63.dll", "avcodec-63.dll", "avutil-61.dll", "swscale-10.dll"];
        foreach (string name in names)
        {
            ProcessModule[] matches = modules.Where(module => string.Equals(module.ModuleName, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            Assert.HasCount(1, matches, name);
            string expectedPath = Path.Combine(nativeDirectory, name);
            Assert.IsTrue(string.Equals(expectedPath, matches[0].FileName, StringComparison.OrdinalIgnoreCase),
                $"Expected {expectedPath}, loaded {matches[0].FileName}.");
        }
    }

    private static string GetVideoPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "video", name);

    private static void AssertColor(VideoFrame frame, int red, int green, int blue)
    {
        const int tolerance = 16;
        Assert.AreEqual(64, frame.Width);
        Assert.AreEqual(48, frame.Height);
        Assert.AreEqual(frame.Width * 4, frame.Stride);
        Assert.AreEqual(frame.Height * frame.Stride, frame.Pixels.Length);
        int centerOffset = (frame.Height / 2 * frame.Stride) + (frame.Width / 2 * 4);
        ReadOnlySpan<byte> bgra = frame.Pixels.Span.Slice(centerOffset, 4);
        Assert.IsTrue(Math.Abs(bgra[0] - blue) <= tolerance && Math.Abs(bgra[1] - green) <= tolerance
            && Math.Abs(bgra[2] - red) <= tolerance && bgra[3] == 255,
            $"Expected BGRA ({blue}, {green}, {red}, 255), found ({bgra[0]}, {bgra[1]}, {bgra[2]}, {bgra[3]}).");
    }

    private static void AssertFrameNumber(VideoFrame frame, int expected)
    {
        Assert.AreEqual(64, frame.Width);
        Assert.AreEqual(32, frame.Height);
        Assert.AreEqual(frame.Width * 4, frame.Stride);
        int frameNumber = 0;
        int row = frame.Height / 2 * frame.Stride;
        for (int bit = 0; bit < 8; bit++)
        {
            int blue = frame.Pixels.Span[row + ((bit * 8 + 4) * 4)];
            if (blue >= 128)
            {
                frameNumber |= 1 << bit;
            }
        }
        Assert.AreEqual(expected, frameNumber);
    }
}
