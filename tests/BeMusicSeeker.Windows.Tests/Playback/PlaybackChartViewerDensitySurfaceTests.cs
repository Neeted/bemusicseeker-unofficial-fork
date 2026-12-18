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
    /// SPのある同じ譜面・曲長で描画方式を変えると速度線が更新されますが、位置だけを変えても進行線の移動で棒と速度線を描き直しません。
    /// </summary>
    /// <remarks>実描画の画素で速度線の更新漏れを、再配置の無効化で位置更新による余分な描き直しを検出します。速度線の全色と行はCoreで分担します。</remarks>
    [TestMethod]
    public void ProgressLineMovesWithoutInvalidatingDensity()
    {
        using var workspace = TestWorkspace.Create(TestRunDirectory.RootDirectory);
        string path = Path.Combine(workspace.RootDirectory, "density.bms");
        // 0～2秒は主BPMの120、2～3秒はBPM 240。2.5秒からSPが-1、OpenLR2風ではSPを無視します。
        File.WriteAllText(path, "#BPM 120\n#BPM01 240\n#WAV01 beat.wav\n#00011:01010101\n#00108:01\n#00111:01\n"
            + "#SPEED01 -1\n#SPEED02 1\n#001SP:0201\n");
        var duration = TimeSpan.FromSeconds(4);
        var density = new PlaybackChartViewerDensity(PlaybackChart.Load(path).CreateDisplayData(), CancellationToken.None, duration);

        TestUiDispatcherHost.Invoke(() =>
        {
            var surface = new PlaybackChartViewerDensitySurface { Data = density };
            surface.SetPosition(TimeSpan.FromSeconds(1), duration);
            surface.Measure(new Size(Width, Height));
            surface.Arrange(new Rect(0, 0, Width, Height));
            surface.UpdateLayout();
            Pixels original = Capture(surface);
            Assert.IsTrue(original.HasColor(20, Colors.Lime), "主BPMの速度線が描かれていません。");
            Assert.IsTrue(original.HasColor(135, Colors.Magenta), "標準の負のSPを反映した速度線がありません。");

            surface.DrawStyle = PlaybackChartViewerDrawStyle.OpenLr2;
            surface.Measure(new Size(Width, Height));
            surface.Arrange(new Rect(0, 0, Width, Height));
            Pixels restyled = Capture(surface);
            Assert.AreSame(density, surface.Data);
            Assert.IsFalse(restyled.HasColor(135, Colors.Magenta), "同じ索引でも方式変更後は旧速度線を残しません。");
            Assert.IsTrue(restyled.HasColor(135, Colors.Red), "SPを無視した最高速度の線がありません。");

            surface.DrawStyle = PlaybackChartViewerDrawStyle.OpenLr2;
            surface.SetPosition(TimeSpan.FromSeconds(3), duration);
            Assert.IsTrue(surface.IsMeasureValid && surface.IsArrangeValid, "位置だけの更新で密度面が再配置・再描画の対象になりました。");

            Pixels moved = Capture(surface);
            Assert.IsTrue(moved.IsRedColumn(150), "新しい位置に上端から下端までの進行線がありません。");
            Assert.IsFalse(moved.IsRed(50, 0), "旧位置に進行線が残っています。");
            Assert.IsTrue(moved.HasColor(135, Colors.Red), "シークで速度線が失われました。");
        });
    }

    /// <summary>配置済み密度面を実際のDPIで描き、進行線と速度線を画素で観測します。</summary>
    internal static Pixels Capture(PlaybackChartViewerDensitySurface surface)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(surface);
        int width = (int)Math.Ceiling(surface.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(surface.ActualHeight * dpi.DpiScaleY);
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // 実パネルに接続中でも、親の中の配置位置ではなく密度面の左上を画像の原点にします。
        var drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(surface), null, new Rect(surface.RenderSize));
        }
        bitmap.Render(drawing);
        uint[] pixels = new uint[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return new Pixels(pixels, width, height, dpi);
    }

    /// <summary>密度面の読み戻し画素です。観測列は物理画素ではなくDIPで指定します。</summary>
    internal sealed class Pixels(uint[] values, int width, int height, DpiScale dpi)
    {
        private const uint Red = 0xFFFF0000;


        // DIPの位置を含む物理画素の列を返します。線の両端の混色を避けるため、呼出し側は線の内側の位置を渡します。
        private int Column(double x) => Math.Min(width - 1, (int)Math.Floor(x * dpi.DpiScaleX));

        internal bool IsRed(double x, int row) => values[row * width + Column(x)] == Red;

        internal bool IsRedColumn(double x) => Enumerable.Range(0, height).All(row => IsRed(x, row));

        /// <summary>画素検証の失敗時に、指定列で観測した色を返します。</summary>
        internal string ColorsInColumn(double x) =>
            string.Join(", ", Enumerable.Range(0, height).Select(row => values[row * width + Column(x)]).Distinct().Select(color => $"#{color:X8}"));

        /// <summary>進行線から離れた指定列で、指定色の速度線を観測します。</summary>
        internal bool HasColor(double x, Color color)
        {
            uint argb = 0xff000000u | (uint)color.R << 16 | (uint)color.G << 8 | color.B;
            int column = Column(x);
            return Enumerable.Range(0, height).Any(row => values[row * width + column] == argb);
        }
    }
}
