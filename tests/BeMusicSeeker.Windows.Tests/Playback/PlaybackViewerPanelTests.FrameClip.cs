using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BeMusicSeeker.TestSupport.Wpf;
using BeMusicSeeker.Views;
using Microsoft.Win32.SafeHandles;

namespace BeMusicSeeker.Tests;

public sealed partial class PlaybackViewerPanelTests
{
    /// <summary>全面の子HWNDの寸法を保ち、WPFが丸めた四辺の枠だけを切って直内側を残します。</summary>
    [TestMethod]
    public void NativeViewerClipsAtTheArrangedInsideOfTheWindowFrame()
    {
        TestUiDispatcherHost.RunWindowTest(scope =>
        {
            using var host = new PlaybackViewerHwndHost();
            var inner = new Border();
            var frame = new Border { Name = "windowChromeFrame", BorderBrush = Brushes.White, Child = inner };
            var content = new Grid { Children = { frame, host } };
            var window = new Window
            {
                Width = 320,
                Height = 230,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                UseLayoutRounding = true,
                Content = content,
            };
            NameScope.SetNameScope(window, new NameScope());
            window.RegisterName(frame.Name, frame);
            Assert.AreSame(frame, window.FindName("windowChromeFrame"));
            scope.ShowAndWaitForContentRendered(window);

            DpiScale dpi = VisualTreeHelper.GetDpi(frame);
            // 実行時のDPIで各辺が1.5物理画素になるようにし、WPFに実際の厚さを丸めさせます。
            frame.BorderThickness = new Thickness(1.5 / dpi.DpiScaleX, 1.5 / dpi.DpiScaleY, 1.5 / dpi.DpiScaleX, 1.5 / dpi.DpiScaleY);
            // 枠が表示された状態で子HWNDの配置を更新します。
            window.Width += 32;
            window.Height += 24;
            TestUiDispatcherHost.ProcessQueuedPresentation();

            Assert.IsTrue(frame.IsVisible && inner.IsVisible && host.IsVisible);
            Assert.AreNotEqual(nint.Zero, host.Handle);
            Assert.IsTrue(GetClipWindowRect(host.Handle, out ClipNativeRect hwnd));
            Point frameStart = frame.PointToScreen(new Point());
            Point frameEnd = frame.PointToScreen(new Point(frame.ActualWidth, frame.ActualHeight));
            Assert.AreEqual((frameStart.X, frameStart.Y, frameEnd.X, frameEnd.Y),
                ((double)hwnd.Left, (double)hwnd.Top, (double)hwnd.Right, (double)hwnd.Bottom),
                "クリップを設定しても子HWNDは枠を含む全面を占めます。");

            // Borderの実子を絶対座標で読み、クリップ側と独立してWPFの内辺を測ります。
            Point innerStart = inner.PointToScreen(new Point());
            Point innerEnd = inner.PointToScreen(new Point(inner.ActualWidth, inner.ActualHeight));
            Assert.AreEqual((2d, 2d, 2d, 2d), (innerStart.X - frameStart.X, innerStart.Y - frameStart.Y,
                frameEnd.X - innerEnd.X, frameEnd.Y - innerEnd.Y), "WPFの丸めで四辺の厚さが2物理画素になります。");

            using ClipRegion region = CreateRectRgn(0, 0, 0, 0);
            Assert.IsFalse(region.IsInvalid);
            const int simpleRegion = 2;
            Assert.AreEqual(simpleRegion, GetWindowRgn(host.Handle, region));
            Assert.AreEqual(simpleRegion, GetRgnBox(region, out ClipNativeRect bounds));
            Assert.AreEqual((innerStart.X - hwnd.Left, innerStart.Y - hwnd.Top,
                    innerEnd.X - hwnd.Left, innerEnd.Y - hwnd.Top),
                ((double)bounds.Left, (double)bounds.Top, (double)bounds.Right, (double)bounds.Bottom),
                "子HWNDの矩形領域には四辺の直内側が含まれ、外枠には掛かりません。");
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClipNativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    private sealed class ClipRegion() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => DeleteObject(handle);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClipWindowRect(nint hwnd, out ClipNativeRect bounds);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint hwnd, ClipRegion region);

    [DllImport("gdi32.dll")]
    private static extern ClipRegion CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int GetRgnBox(ClipRegion region, out ClipNativeRect bounds);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);
}
