using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BeMusicSeeker.Models;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;
using Ribbit.BMS;

namespace BeMusicSeeker.Tests;

[TestClass]
public sealed class PlaybackChartViewerLayoutTests
{
    /// <summary>
    /// 既定の5鍵の最小幅相当と前後、小数の設定幅、表示倍率と比率の違いで、譜面とBGAの境界を同じ物理画素に揃えます。
    /// 左右を交換しても各枠の幅は変わらず、余白と縮小を含む中央配置を保ちます。
    /// </summary>
    [TestMethod]
    [DataRow(1d, 797d, 22d, false)]
    [DataRow(1d, 798d, 22d, false)]
    [DataRow(1d, 799d, 22d, false)]
    [DataRow(1.25, 806d, 22d, false)]
    [DataRow(1.5, 838d, 22d, false)]
    [DataRow(1.25, 797d, 22.5, true)]
    [DataRow(1.25, 950d, 22.5, true)]
    public void ChartAndBgaShareAnArrangedPixelEdge(double dpi, double width, double keyWidth, bool widescreen)
    {
        TestUiDispatcherHost.Invoke(() =>
        {
            const double height = 321;
            const double tolerance = 0.00001;
            double aspect = widescreen ? 16d / 9 : 1;
            var layout = new PlaybackChartViewerLayout();
            var root = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true, Children = { layout } };
            var surface = new PlaybackChartViewerSurface();
            var chart = new Grid { ClipToBounds = true, Children = { surface } };
            var bga = new Border();
            layout.Children.Add(chart);
            layout.Children.Add(bga);
            VisualTreeHelper.SetRootDpi(root, new DpiScale(dpi, dpi));
            Assert.AreEqual(dpi, VisualTreeHelper.GetDpi(chart).DpiScaleX);
            PlaybackChartViewerSettings settings = PlaybackChartViewerSettings.Default with { Skin = PlaybackViewerSkin.Default with { KeyWidth = keyWidth } };
            surface.SetPresentation(null, settings, new PlaybackChartViewerPlacement(PlaybackLaneMode.Beat5, settings));

            double availablePixels = Math.Round(width * dpi);
            // 兄弟との配分を行う前の、注記欄を含む譜面の自然幅を基準にします。
            surface.Measure(new Size(double.PositiveInfinity, height));
            double naturalChart = surface.DesiredSize.Width * dpi;
            double naturalBga = Math.Round(height * dpi) * aspect;
            double scale = Math.Min(1, availablePixels / (naturalChart + naturalBga));

            (Rect chartPixels, Rect bgaPixels) = Arrange(swap: false);
            CheckPair(chartPixels, bgaPixels, bgaPixels);
            (Rect swappedChart, Rect swappedBga) = Arrange(swap: true);
            CheckPair(swappedBga, swappedChart, swappedBga);
            Assert.AreEqual(chartPixels.Width, swappedChart.Width, tolerance, "交換後の譜面枠幅");
            Assert.AreEqual(bgaPixels.Width, swappedBga.Width, tolerance, "交換後のBGA枠幅");

            bga.Visibility = Visibility.Collapsed;
            (Rect singleChart, _) = Arrange(swap: true);
            Assert.AreEqual(naturalChart, singleChart.Width, 0.5 + tolerance, "BGAなしの譜面枠の自然幅");
            Assert.AreEqual(singleChart.Left, availablePixels - singleChart.Right, 1 + tolerance, "BGAなしの中央配置");

            (Rect Chart, Rect Bga) Arrange(bool swap)
            {
                layout.SetArrangement(aspect, swap);
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                // 親枠の寸法が同じ場合も、並び順や表示切替で無効化された子の再配置を反映します。
                root.UpdateLayout();
                return (PhysicalBounds(chart), PhysicalBounds(bga));
            }

            Rect PhysicalBounds(FrameworkElement frame)
            {
                Rect actual = frame.TransformToVisual(root).TransformBounds(new Rect(frame.RenderSize));
                return new Rect(actual.X * dpi, actual.Y * dpi, actual.Width * dpi, actual.Height * dpi);
            }

            void CheckPair(Rect left, Rect right, Rect bgaBounds)
            {
                Assert.IsTrue(left.Width > 0);
                Assert.IsTrue(right.Width > 0);
                Assert.IsTrue(Math.Min(left.Bottom, right.Bottom) > Math.Max(left.Top, right.Top));
                Assert.AreEqual(left.Right, right.Left, tolerance, "隣り合う枠の間に未描画列や重複を残しません。");
                Assert.AreEqual(Math.Round(right.Left), right.Left, tolerance, "共有辺が整数の物理画素境界にあります。");
                Assert.IsTrue(left.Left >= -tolerance);
                Assert.IsTrue(right.Right <= availablePixels + tolerance);
                Assert.AreEqual(left.Left, availablePixels - right.Right, 1 + tolerance, "二枠全体を中央へ置きます。");
                if (scale < 1) { Assert.AreEqual(availablePixels, right.Right - left.Left, tolerance, "狭幅では余白を残しません。"); }
                Assert.AreEqual(naturalChart * scale, left.Width + right.Width - bgaBounds.Width, 1 + tolerance, "比例縮小後の譜面枠幅");
                Assert.AreEqual(naturalBga * scale, bgaBounds.Width, 1 + tolerance, "比例縮小後のBGA枠幅");
                Assert.AreEqual(bgaBounds.Width / aspect, bgaBounds.Height, 1 + tolerance, "BGAの比率を丸め誤差内で保持します。");
            }
        });
    }
}
