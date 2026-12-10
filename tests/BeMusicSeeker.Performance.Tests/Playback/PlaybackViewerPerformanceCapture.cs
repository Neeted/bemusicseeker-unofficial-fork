#nullable enable
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Views;

namespace BeMusicSeeker.Tests;

/// <summary>画面外の大型内蔵再生面で実際に提示した画像を、テストでバッファーから取得します。</summary>
internal static class PlaybackViewerPerformanceCapture
{
    /// <summary>再生が先に終わった場合、必要な画像が取得できなかった理由を報告します。</summary>
    internal static BitmapSource Read(PlaybackPanelView view, string phase, CancellationToken token, Task playbackCompletion)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task<BitmapSource> pending = view.CaptureViewerFrameAsync();
            try
            {
                TestUiDispatcherHost.AwaitPresentationOnDispatcher(
                    TestUiDispatcherHost.AwaitNotificationAsync(pending, playbackCompletion, phase).WaitAsync(token), phase);
                BitmapSource image = pending.GetAwaiter().GetResult();
                Assert.IsTrue(image.IsFrozen, $"{phase}の画像が凍結されていません。");
                Assert.IsTrue(image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgra32
                    || image.Format == PixelFormats.Pbgra32, $"{phase}の画素形式 {image.Format} は予期したBGRAの並びと異なります。");
                return image;
            }
            catch (OperationCanceledException) when (pending.IsCanceled && !playbackCompletion.IsCompleted && !token.IsCancellationRequested)
            {
                // 再生情報の更新で取得前のシーンだけが取り消された場合は、次のシーンで取得します。
            }
        }
    }

    /// <summary>表示シーンのDIP矩形から、実バッファー内の整数の物理画素矩形へ換算します。</summary>
    internal static Int32Rect ToPixels(Rect bounds, DpiScale dpi)
    {
        int x = (int)Math.Ceiling(bounds.Left * dpi.DpiScaleX);
        int y = (int)Math.Ceiling(bounds.Top * dpi.DpiScaleY);
        return new Int32Rect(x, y, (int)Math.Floor(bounds.Right * dpi.DpiScaleX) - x,
            (int)Math.Floor(bounds.Bottom * dpi.DpiScaleY) - y);
    }
}
