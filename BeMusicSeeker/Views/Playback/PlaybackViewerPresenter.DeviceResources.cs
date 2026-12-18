#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using Ribbit.BMS;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D11;
using D2D = Vortice.Direct2D1;
using D3D = Vortice.Direct3D;
using D3D11 = Vortice.Direct3D11;
using DCommon = Vortice.DCommon;
using Dxgi = Vortice.DXGI;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackViewerPresenter
{
    /// <summary>
    /// 描画を終えた単一サンプルのBGRAテクスチャを読み戻し、物理画素寸法と指定DPIを持つ不透明な凍結画像を返します。
    /// 即時コンテキストを所有する描画スレッドから、画像の取得を要求した場合だけ呼びます。
    /// </summary>
    internal static BitmapSource ReadBack(D3D11.ID3D11Device device, D3D11.ID3D11DeviceContext context,
        D3D11.ID3D11Texture2D texture, DpiScale dpi)
    {
        Texture2DDescription description = texture.Description;
        description.Usage = D3D11.ResourceUsage.Staging;
        description.BindFlags = D3D11.BindFlags.None;
        description.CPUAccessFlags = D3D11.CpuAccessFlags.Read;
        description.MiscFlags = D3D11.ResourceOptionFlags.None;
        using D3D11.ID3D11Texture2D staging = device.CreateTexture2D(description);
        context.CopyResource(staging, texture);
        D3D11.MappedSubresource mapped = context.Map(staging, 0, D3D11.MapMode.Read, D3D11.MapFlags.None);
        try
        {
            int width = checked((int)description.Width);
            int height = checked((int)description.Height);
            int stride = checked((int)mapped.RowPitch);
            var bitmap = BitmapSource.Create(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY,
                PixelFormats.Bgr32, null, mapped.DataPointer, checked(stride * height), stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    private sealed class DeviceResources(D3D11.ID3D11Device device, D3D11.ID3D11DeviceContext context,
        Dxgi.IDXGISwapChain2 swapChain, FrameLatencyHandle latency, WaitHandle changed,
        D2D.ID2D1DeviceContext3 target, PlaybackViewerSceneDrawing drawing, int initialWidth, int initialHeight) : IDisposable
    {
        private const Dxgi.Format BackBufferFormat = Dxgi.Format.B8G8R8A8_UNorm;
        private const Dxgi.SwapChainFlags SwapChainFlags = Dxgi.SwapChainFlags.FrameLatencyWaitableObject;
        private static readonly D3D.FeatureLevel[] featureLevels =
            [D3D.FeatureLevel.Level_11_0, D3D.FeatureLevel.Level_10_1, D3D.FeatureLevel.Level_10_0];

        /// <summary>提示の観測から描画資源を保持せずにデバイスとスワップチェーンの作り直しを識別します。</summary>
        internal object Identity { get; } = new();

        private readonly WaitHandle[] waitSignals = [changed, latency];
        private readonly PlaybackViewerRefreshTiming refreshTiming = new();
        private PlaybackViewerRefreshOutput? refreshOutput;
        private bool outputConfirmed;
        private D3D11.ID3D11Texture2D? backBuffer;
        private D2D.ID2D1Bitmap1? targetBitmap;
        private int pixelWidth = initialWidth;
        private int pixelHeight = initialHeight;
        private DpiScale dpi;

        internal static DeviceResources Create(nint hwnd, WaitHandle changed, int width, int height, D3D.DriverType driver)
        {
            Result result = D3D11.D3D11.D3D11CreateDevice(nint.Zero, driver, D3D11.DeviceCreationFlags.BgraSupport,
                featureLevels, out D3D11.ID3D11Device? device, out D3D11.ID3D11DeviceContext? context);
            result.CheckError();
            if (device is null || context is null)
            {
                context?.Dispose();
                device?.Dispose();
                throw new InvalidOperationException("再生面のDirect3Dデバイスを取得できませんでした。");
            }

            Dxgi.IDXGISwapChain2? swapChain = null;
            FrameLatencyHandle? latency = null;
            D2D.ID2D1DeviceContext3? target = null;
            PlaybackViewerSceneDrawing? drawing = null;
            try
            {
                using Dxgi.IDXGIDevice dxgiDevice = device.QueryInterface<Dxgi.IDXGIDevice>();
                using Dxgi.IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                using Dxgi.IDXGIFactory2 factory = adapter.GetParent<Dxgi.IDXGIFactory2>();
                using (Dxgi.IDXGISwapChain1 initial = factory.CreateSwapChainForHwnd(device, hwnd, new Dxgi.SwapChainDescription1
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    Format = BackBufferFormat,
                    SampleDescription = new Dxgi.SampleDescription(1, 0),
                    BufferUsage = Dxgi.Usage.RenderTargetOutput,
                    BufferCount = 2,
                    Scaling = Dxgi.Scaling.None,
                    SwapEffect = Dxgi.SwapEffect.FlipDiscard,
                    AlphaMode = Dxgi.AlphaMode.Ignore,
                    Flags = SwapChainFlags
                }))
                {
                    swapChain = initial.QueryInterface<Dxgi.IDXGISwapChain2>();
                }

                factory.MakeWindowAssociation(hwnd, Dxgi.WindowAssociationFlags.IgnoreAll).CheckError();
                swapChain.MaximumFrameLatency = 1;
                nint handle = swapChain.FrameLatencyWaitableObject;
                if (handle == nint.Zero)
                {
                    throw new InvalidOperationException("再生面のフレーム待機ハンドルを取得できませんでした。");
                }
                latency = new FrameLatencyHandle(handle);

                using D2D.ID2D1Factory1 d2dFactory = D2D.D2D1.D2D1CreateFactory<D2D.ID2D1Factory1>(D2D.FactoryType.SingleThreaded, D2D.DebugLevel.None);
                using D2D.ID2D1Device d2dDevice = d2dFactory.CreateDevice(dxgiDevice);
                using D2D.ID2D1DeviceContext baseContext = d2dDevice.CreateDeviceContext(D2D.DeviceContextOptions.None);
                target = baseContext.QueryInterface<D2D.ID2D1DeviceContext3>();
                target.UnitMode = D2D.UnitMode.Dips;
                drawing = new PlaybackViewerSceneDrawing(target);
                return new DeviceResources(device, context, swapChain, latency, changed, target, drawing, width, height);
            }
            catch
            {
                drawing?.Dispose();
                target?.Dispose();
                latency?.Dispose();
                swapChain?.Dispose();
                context.ClearState();
                context.Flush();
                context.Dispose();
                device.Dispose();
                throw;
            }
        }

        internal bool WaitForFrame()
        {
            int signaled = WaitHandle.WaitAny(waitSignals, 1000);
            if (signaled == WaitHandle.WaitTimeout)
            {
                ResetRefreshTiming();
                // 消失したデバイスから待機ハンドルの合図を受け取れない場合も再構成します。
                device.DeviceRemovedReason.CheckError();
            }
            return signaled == 1;
        }

        internal void ResetRefreshTiming()
        {
            refreshOutput = null;
            outputConfirmed = false;
            refreshTiming.Reset();
        }

        internal long GetPresentationTimestamp(nint hwnd, out bool predicted)
        {
            PlaybackViewerRefreshOutput? output = GetRefreshOutput(hwnd);
            (uint Refresh, long Timestamp)? sample = null;
            if (output is not null)
            {
                Result result = swapChain.GetFrameStatistics(out Dxgi.FrameStatistics statistics);
                if (result == Result.Ok)
                {
                    sample = (statistics.SyncRefreshCount, statistics.SyncQPCTime);
                }
                else if (result == Dxgi.ResultCode.FrameStatisticsDisjoint)
                {
                    ResetRefreshTiming();
                    output = null;
                }
            }

            long now = Stopwatch.GetTimestamp();
            long timestamp = refreshTiming.SelectTimestamp(output, sample, now);
            predicted = timestamp > now;
            return timestamp;
        }

        private PlaybackViewerRefreshOutput? GetRefreshOutput(nint hwnd)
        {
            const uint MonitorDefaultToNull = 0;
            nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNull);
            if (monitor == nint.Zero || !GetWindowRect(hwnd, out NativeRect bounds))
            {
                ResetRefreshTiming();
                return null;
            }

            var geometry = new PlaybackViewerRefreshOutput(monitor, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
                pixelWidth, pixelHeight, dpi.DpiScaleX, dpi.DpiScaleY);
            if (geometry != refreshOutput)
            {
                refreshOutput = geometry;
                outputConfirmed = IsSingleOutput(geometry);
            }
            return outputConfirmed ? geometry : null;
        }

        private bool IsSingleOutput(PlaybackViewerRefreshOutput geometry)
        {
            Result result = swapChain.GetContainingOutput(out Dxgi.IDXGIOutput? output);
            using (output)
            {
                if (result != Result.Ok || output is null)
                {
                    return false;
                }

                try
                {
                    Dxgi.OutputDescription description = output.Description;
                    RawRect bounds = description.DesktopCoordinates;
                    // 画面外や異なる出力をまたぐ面には、単一のリフレッシュ周期を割り当てません。
                    return description.AttachedToDesktop && description.Monitor == geometry.Monitor
                        && bounds.Left <= geometry.Left && bounds.Top <= geometry.Top
                        && bounds.Right >= geometry.Right && bounds.Bottom >= geometry.Bottom;
                }
                catch (SharpGenException error) when (!IsDeviceLoss(error))
                {
                    return false;
                }
            }
        }

        internal void Resize(int width, int height, DpiScale newDpi)
        {
            if (width != pixelWidth || height != pixelHeight)
            {
                ReleaseBackBuffer();
                context.ClearState();
                context.Flush();
                swapChain.ResizeBuffers(0, (uint)width, (uint)height, BackBufferFormat, SwapChainFlags).CheckError();
                pixelWidth = width;
                pixelHeight = height;
            }
            if (targetBitmap is null)
            {
                backBuffer = swapChain.GetBuffer<D3D11.ID3D11Texture2D>(0);
                using Dxgi.IDXGISurface surface = backBuffer.QueryInterface<Dxgi.IDXGISurface>();
                var properties = new D2D.BitmapProperties1(new DCommon.PixelFormat(BackBufferFormat, DCommon.AlphaMode.Ignore),
                    96, 96, D2D.BitmapOptions.Target | D2D.BitmapOptions.CannotDraw);
                targetBitmap = target.CreateBitmapFromDxgiSurface(surface, properties);
                target.Target = targetBitmap;
            }
            if (dpi.DpiScaleX != newDpi.DpiScaleX || dpi.DpiScaleY != newDpi.DpiScaleY)
            {
                dpi = newDpi;
                target.SetDpi((float)dpi.PixelsPerInchX, (float)dpi.PixelsPerInchY);
            }
        }

        internal long Draw(PlaybackViewerScene scene, PlaybackClockFrame clock)
        {
            long started = Stopwatch.GetTimestamp();
            target.BeginDraw();
            try
            {
                drawing.Draw(scene, clock);
            }
            finally
            {
                target.EndDraw().CheckError();
            }
            return started;
        }

        internal bool Present(out long completed)
        {
            Result result = swapChain.Present(1, Dxgi.PresentFlags.None);
            completed = Stopwatch.GetTimestamp();
            result.CheckError();
            // DXGI_STATUS_OCCLUDEDなどの状態通知は、HRESULTが非負でも提示成功に含めません。
            if (result == Result.Ok)
            {
                return true;
            }
            ResetRefreshTiming();
            return false;
        }

        internal bool TestPresent()
        {
            Result result = swapChain.Present(0, Dxgi.PresentFlags.Test);
            result.CheckError();
            return result == Result.Ok;
        }

        internal BitmapSource ReadBack()
        {
            D3D11.ID3D11Texture2D source = backBuffer ?? throw new InvalidOperationException("再生面の描画バッファーがありません。");
            return PlaybackViewerPresenter.ReadBack(device, context, source, dpi);
        }

        private void ReleaseBackBuffer()
        {
            target.Target = null;
            targetBitmap?.Dispose();
            targetBitmap = null;
            backBuffer?.Dispose();
            backBuffer = null;
        }

        public void Dispose()
        {
            ReleaseBackBuffer();
            drawing.Dispose();
            target.Dispose();
            latency.Dispose();
            swapChain.Dispose();
            // 同じHWNDで再作成できるように、flipのスワップチェーンの遅延破棄を進めます。
            context.ClearState();
            context.Flush();
            context.Dispose();
            device.Dispose();
        }
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    private sealed class FrameLatencyHandle : WaitHandle
    {
        internal FrameLatencyHandle(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }
}
