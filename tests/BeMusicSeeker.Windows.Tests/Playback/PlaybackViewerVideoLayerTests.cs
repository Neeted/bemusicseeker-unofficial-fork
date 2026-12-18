using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.Views;
using Ribbit.BMS;
using Ribbit.Media.Video;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.DXGI;
using D2D = Vortice.Direct2D1;
using D3D = Vortice.Direct3D;
using D3D11 = Vortice.Direct3D11;
using DCommon = Vortice.DCommon;
using Dxgi = Vortice.DXGI;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackViewerVideoLayerTests
{
    /// <summary>
    /// 動画を上層に重ねて拡大した実D3D11画素で、純黒の遮蔽、有色の半透明、完全透明と補間境界を確認する。
    /// 同じ大きさの動画フレームへの切替でも旧フレームの色が残らないことを確認する。
    /// </summary>
    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.5)]
    public void UpperVideoPreservesAlphaBeforeInterpolation(double dpiScale)
    {
        WithWarpDrawing(dpiScale, (scene, render) =>
        {
            var background = BitmapSource.Create(3, 1, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 200, 0, 0, 255, 200, 0, 0, 255, 200, 0, 0, 255 }, 12);
            background.Freeze();
            var baseFrame = new PlaybackBgaFrame(background, TimeSpan.Zero, 0);
            // 青のベースに、不透明な黒・半透明の赤系色・透明な緑を順に重ねます。
            var video = new VideoFrame(3, 1, 12, new byte[] { 0, 0, 0, 255, 20, 60, 240, 128, 0, 255, 0, 0 });
            scene = scene with { ReadBga = _ => new PlaybackBgaFrames(baseFrame, null, new PlaybackBgaFrame(video, TimeSpan.Zero, 0)) };

            BitmapSource first = render(scene);
            AssertPixel(first, 4, red: 0, green: 0, blue: 0);
            AssertPixel(first, 13, red: 120, green: 30, blue: 110);
            AssertPixel(first, 22, red: 0, green: 0, blue: 200);
            // この位置では透明画素の緑は寄与せず、左の乗算済み画素が 4/9 だけ寄与します。
            AssertPixel(first, 18, red: 53, green: 13, blue: 160);

            video = new VideoFrame(3, 1, 12, new byte[] { 30, 220, 50, 255, 0, 0, 0, 0, 0, 0, 0, 0 });
            AssertPixel(render(scene), 4, red: 50, green: 220, blue: 30);
            AssertPixel(render(scene), 4, red: 50, green: 220, blue: 30);
        });
    }

    /// <summary>
    /// 一枚の静止画の転送で E_OUTOFMEMORY を受けてもベースとINFOを描き、同じ発火では転送を一度に留める。
    /// 同じ画像参照を使う再発火、同一時刻へのシーク、表示の再受付で再転送することを確認する。
    /// </summary>
    [TestMethod]
    [DataRow("retrigger")]
    [DataRow("seek")]
    [DataRow("reopen")]
    public void FailedStillLeavesHealthyLayersAndRetriesAtTheNextTrigger(string transition)
    {
        WithWarpDrawing(1, (scene, render) =>
        {
            var red = new UploadImage { Failure = Result.OutOfMemory };
            BitmapSource blue = SolidPixel(0, 0, 255);
            var healthy = new PlaybackBgaFrame(blue, TimeSpan.Zero, 0);
            PlaybackBgaFrame? upper = new PlaybackBgaFrame(red, TimeSpan.Zero, 0);
            PlaybackBgaFrames ReadFrames(PlaybackClockFrame clock) => new(healthy, null, upper);
            scene = scene with { ReadBga = ReadFrames, Info = new(SolidPixel(0, 255, 0), new Rect(22, 0, 5, 9)) };

            BitmapSource first = render(scene);
            AssertPixel(first, 13, 0, 0, 255);
            AssertPixel(first, 24, 0, 255, 0);
            Assert.AreEqual(1, red.Copies);
            red.Failure = null;
            upper = null;
            AssertPixel(render(scene), 13, 0, 0, 255);
            upper = new PlaybackBgaFrame(red, TimeSpan.Zero, 0);
            AssertPixel(render(scene), 13, 0, 0, 255);
            Assert.AreEqual(1, red.Copies);

            switch (transition)
            {
                case "retrigger": upper = new PlaybackBgaFrame(red, TimeSpan.FromSeconds(2), 0); break;
                case "seek": upper = new PlaybackBgaFrame(red, TimeSpan.Zero, 1); break;
                case "reopen": scene = scene with { ReadBga = clock => ReadFrames(clock) }; break;
            }
            AssertPixel(render(scene), 13, 255, 0, 0);
            AssertPixel(render(scene), 13, 255, 0, 0);
            Assert.AreEqual(2, red.Copies);
        });
    }

    /// <summary>動画画素の転送で資源不足が発生すると同じ発火の次のコマでも空を保ち、次の発火で表示を戻す。</summary>
    [TestMethod]
    public void FailedVideoSkipsNewFramesUntilRetrigger()
    {
        WithWarpDrawing(1, (scene, render) =>
        {
            using var unavailable = new UnavailableVideoPixels();
            var video = new VideoFrame(1, 1, 4, unavailable.Pixel);
            var healthy = new PlaybackBgaFrame(SolidPixel(0, 0, 255), TimeSpan.Zero, 0);
            TimeSpan start = TimeSpan.Zero;
            scene = scene with { ReadBga = _ => new(healthy, null, new PlaybackBgaFrame(video, start, 0)) };
            AssertPixel(render(scene), 13, 0, 0, 255);
            Assert.AreEqual(1, unavailable.Reads);

            video = new VideoFrame(1, 1, 4, new byte[] { 0, 0, 255, 255 });
            AssertPixel(render(scene), 13, 0, 0, 255);
            start = TimeSpan.FromSeconds(2);
            AssertPixel(render(scene), 13, 255, 0, 0);
        });
    }

    /// <summary>各デバイス消失HRESULTを実描画の素材転送で受けると層の失敗に変えず、提示側が再生成を選ぶ。</summary>
    [TestMethod]
    public void LayerDeviceLossReachesPresenterRecovery()
    {
        WithWarpDrawing(1, (scene, render) =>
        {
            var image = new UploadImage();
            scene = scene with { ReadBga = _ => new(null, new PlaybackBgaFrame(image, TimeSpan.Zero, 0), null) };
            Result[] losses = [Dxgi.ResultCode.DeviceRemoved, Dxgi.ResultCode.DeviceReset, Dxgi.ResultCode.DeviceHung,
                D2D.ResultCode.RecreateTarget, Dxgi.ResultCode.DriverInternalError];
            foreach (Result loss in losses)
            {
                image.Failure = loss;
                SharpGenException error = Assert.ThrowsExactly<SharpGenException>(() => render(scene));
                Assert.AreEqual(loss, error.ResultCode);
                Assert.AreEqual(PlaybackViewerPresenter.DeviceRecovery.FailureAction.RetryAfterLoss,
                    new PlaybackViewerPresenter.DeviceRecovery().ObserveFailure(error, hasDevice: true));
            }
        });
    }

    /// <summary>アトラスの素材矩形を作れないとき、譜面通知を一度届けて譜面枠を空にし、健全なBGAの描画を続ける。</summary>
    [TestMethod]
    public void ChartAtlasFailureNotifiesOnceAndLeavesBgaVisible()
    {
        WithWarpDrawing(1, (scene, render) =>
        {
            // 正規化を通さずに10億DIPの厚さを渡し、どの描画先の最大寸法も超えるアトラスで準備を失敗させる。
            // 実メモリ不足やデバイスごとの上限値の違いには依存しない。
            PlaybackChartViewerSettings settings = scene.Settings with { Skin = scene.Settings.Skin with { NoteThickness = 1e9 } };
            var healthy = new PlaybackBgaFrame(SolidPixel(0, 0, 255), TimeSpan.Zero, 0);
            var errors = new List<Exception>();
            scene = scene with
            {
                ChartBounds = new Rect(0, 0, 9, 9),
                BgaBounds = new Rect(9, 0, 9, 9),
                Data = new PlaybackChartViewerData(new PlaybackDisplayData(PlaybackLaneMode.Beat7, 120, 120, [], [], [])),
                Placement = new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat7, settings),
                Settings = settings,
                ChartFailed = errors.Add,
                ReadBga = _ => new(healthy, null, null),
            };
            for (int frame = 0; frame < 2; frame++)
            {
                BitmapSource result = render(scene);
                Assert.HasCount(1, errors);
                Assert.IsInstanceOfType<InvalidOperationException>(errors[0]);
                AssertPixel(result, 4, 0, 0, 0);
                AssertPixel(result, 13, 0, 0, 255);
            }
        });
    }

    private static BitmapSource SolidPixel(byte red, byte green, byte blue)
    {
        var pixel = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[] { blue, green, red, 255 }, 4);
        pixel.Freeze();
        return pixel;
    }

    // 動画フレームを作る段階では読み取らず、描画側が転送用の Span を要求した瞬間だけ失敗する。
    private sealed class UnavailableVideoPixels : MemoryManager<byte>
    {
        internal ReadOnlyMemory<byte> Pixel => CreateMemory(4);
        internal int Reads { get; private set; }
        public override Span<byte> GetSpan()
        {
            Reads++;
            throw new SharpGenException(Result.OutOfMemory);
        }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    // 実デバイスをリセットせず、転送元を取り出す同期境界で指定した HRESULT を一つ発生させる。
    private sealed class UploadImage : BitmapSource
    {
        private readonly BitmapSource red = SolidPixel(255, 0, 0);
        internal Result? Failure { get; set; }
        internal int Copies { get; private set; }
        public override int PixelWidth => 1;
        public override int PixelHeight => 1;
        public override PixelFormat Format => PixelFormats.Pbgra32;
        protected override Freezable CreateInstanceCore() => new UploadImage();

        public override void CopyPixels(Int32Rect sourceRect, nint buffer, int bufferSize, int stride)
        {
            Copies++;
            Failure?.CheckError();
            red.CopyPixels(sourceRect, buffer, bufferSize, stride);
        }
    }

    private static void WithWarpDrawing(double dpiScale, Action<PlaybackViewerScene, Func<PlaybackViewerScene, BitmapSource>> observe)
    {
        const int width = 27;
        const int height = 9;
        const Dxgi.Format format = Dxgi.Format.B8G8R8A8_UNorm;
        D3D11.D3D11.D3D11CreateDevice(nint.Zero, D3D.DriverType.Warp, D3D11.DeviceCreationFlags.BgraSupport,
            [D3D.FeatureLevel.Level_11_0], out D3D11.ID3D11Device? device, out D3D11.ID3D11DeviceContext? context).CheckError();
        using (device)
        using (context)
        {
            Assert.IsNotNull(device);
            Assert.IsNotNull(context);
            using IDXGIDevice dxgiDevice = device.QueryInterface<Dxgi.IDXGIDevice>();
            using ID2D1Factory1 factory = D2D.D2D1.D2D1CreateFactory<D2D.ID2D1Factory1>(D2D.FactoryType.SingleThreaded, D2D.DebugLevel.None);
            using D2D.ID2D1Device d2dDevice = factory.CreateDevice(dxgiDevice);
            using D2D.ID2D1DeviceContext contextBase = d2dDevice.CreateDeviceContext(D2D.DeviceContextOptions.None);
            using ID2D1DeviceContext3 target = contextBase.QueryInterface<D2D.ID2D1DeviceContext3>();
            using D3D11.ID3D11Texture2D texture = device.CreateTexture2D(new D3D11.Texture2DDescription
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = format,
                SampleDescription = new Dxgi.SampleDescription(1, 0),
                BindFlags = D3D11.BindFlags.RenderTarget,
            });
            using IDXGISurface surface = texture.QueryInterface<Dxgi.IDXGISurface>();
            var properties = new D2D.BitmapProperties1(new DCommon.PixelFormat(format, DCommon.AlphaMode.Ignore),
                96, 96, D2D.BitmapOptions.Target | D2D.BitmapOptions.CannotDraw);
            using D2D.ID2D1Bitmap1 bitmap = target.CreateBitmapFromDxgiSurface(surface, properties);
            var dpi = new DpiScale(dpiScale, dpiScale);
            var size = new Size(width / dpiScale, height / dpiScale);

            var scene = new PlaybackViewerScene(size, dpi, Rect.Empty, new Rect(size), default, 0, default, default,
                null, null, PlaybackChartViewerSettings.Default, null, string.Empty, string.Empty, null, null);
            using var drawing = new PlaybackViewerSceneDrawing(target);
            target.SetDpi((float)dpi.PixelsPerInchX, (float)dpi.PixelsPerInchY);
            target.Target = bitmap;
            try { observe(scene, Render); }
            finally { target.Target = null; }

            BitmapSource Render(PlaybackViewerScene current)
            {
                target.BeginDraw();
                try { drawing.Draw(current, new PlaybackClockFrame(TimeSpan.Zero)); }
                finally { target.EndDraw().CheckError(); }
                return PlaybackViewerPresenter.ReadBack(device, context, texture, dpi);
            }
        }
    }

    private static void AssertPixel(BitmapSource image, int x, int red, int green, int blue)
    {
        byte[] bgra = new byte[4];
        image.CopyPixels(new Int32Rect(x, 4, 1, 1), bgra, 4, 0);
        const int tolerance = 3;
        Assert.IsTrue(Math.Abs(bgra[2] - red) <= tolerance && Math.Abs(bgra[1] - green) <= tolerance
            && Math.Abs(bgra[0] - blue) <= tolerance,
            $"x={x}: RGB ({red}, {green}, {blue}) のはずが ({bgra[2]}, {bgra[1]}, {bgra[0]}) でした。");
    }
}
