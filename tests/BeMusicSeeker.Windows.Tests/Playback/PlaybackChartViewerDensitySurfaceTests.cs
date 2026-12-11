#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Files;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackChartViewerDensitySurfaceTests
{
    private const double Width = 200;
    private const double Height = 32;

    /// <summary>
    /// 曲長を変えずに位置だけを更新しても密度面を再配置・再描画の対象にせず、純赤・幅3 DIPの進行線が新しい位置へ移り、両端でも帯の内側に収まることを確認します。
    /// </summary>
    /// <remarks>
    /// 位置の更新で密度面全体を描き直す実装に戻ると、InvalidateVisual が配置を無効にするため IsArrangeValid が false になります。
    /// 速度線の色と行は Core の速度線テストが分担し、ここでは主BPMの緑が帯に描かれることだけを確認します。
    /// </remarks>
    [TestMethod]
    public void ProgressLineMovesWithoutInvalidatingDensityAndStaysInsideBand()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "density.bms");
        // 0～2秒はBPM 120で打鍵し主BPMとし、2～3秒はBPM 240にします。
        File.WriteAllText(path, "#BPM 120\n#BPM01 240\n#WAV01 beat.wav\n#00011:01010101\n#00108:01\n#00111:01\n");
        var duration = TimeSpan.FromSeconds(4);
        var density = new PlaybackChartViewerDensity(PlaybackChart.Load(path).CreateDisplayData(), CancellationToken.None, duration);

        TestUiDispatcherHost.Invoke(() =>
        {
            var surface = new PlaybackChartViewerDensitySurface { Data = density };
            surface.SetPosition(TimeSpan.FromSeconds(1), duration);
            surface.Measure(new Size(Width, Height));
            surface.Arrange(new Rect(0, 0, Width, Height));
            surface.UpdateLayout();
            DpiScale dpi = VisualTreeHelper.GetDpi(surface);

            surface.SetPosition(TimeSpan.FromSeconds(3), duration);
            Assert.IsTrue(surface.IsMeasureValid && surface.IsArrangeValid, "位置だけの更新で密度面が再配置・再描画の対象になりました。");

            Pixels moved = Capture(surface, dpi);
            Assert.IsTrue(moved.IsRedColumn(150), "新しい位置に上端から下端までの進行線がありません。");
            Assert.IsFalse(moved.IsRed(50, 0), "旧位置に進行線が残っています。");
            Assert.IsTrue(moved.HasLimeInColumn(20), "主BPMの速度線が描かれていません。");

            surface.SetPosition(TimeSpan.Zero, duration);
            Pixels start = Capture(surface, dpi);
            Assert.IsTrue(start.IsRedColumn(0) && start.IsRedColumn(2.5), "曲頭の進行線が帯の左端から幅3 DIPで描かれていません。");
            Assert.IsFalse(start.IsRed(3.5, 0), "曲頭の進行線が幅3 DIPを超えています。");

            surface.SetPosition(duration, duration);
            Pixels end = Capture(surface, dpi);
            Assert.IsTrue(end.IsRedColumn(Width - 0.5) && end.IsRedColumn(Width - 2.5), "曲末の進行線が帯の右端の内側に描かれていません。");
            Assert.IsFalse(end.IsRed(Width - 3.5, 0), "曲末の進行線が幅3 DIPを超えています。");
        });
    }

    private static Pixels Capture(PlaybackChartViewerDensitySurface surface, DpiScale dpi)
    {
        int width = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        uint[] pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return new Pixels(pixels, width, height, dpi);
    }

    private sealed class Pixels(uint[] values, int width, int height, DpiScale dpi)
    {
        private const uint Red = 0xFFFF0000;
        private const uint Lime = 0xFF00FF00;

        // DIPの位置を含む物理画素の列を返します。線の両端の混色を避けるため、呼出し側は線の内側の位置を渡します。
        private int Column(double x) => Math.Min(width - 1, (int)Math.Floor(x * dpi.DpiScaleX));

        internal bool IsRed(double x, int row) => values[row * width + Column(x)] == Red;

        internal bool IsRedColumn(double x) => Enumerable.Range(0, height).All(row => IsRed(x, row));

        internal bool HasLimeInColumn(double x) => Enumerable.Range(0, height).Any(row => values[row * width + Column(x)] == Lime);
    }
}
