using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace BeMusicSeeker.Views;

/// <summary>ウィンドウや画面上の点があるモニターの作業領域と、ウィンドウの実DPI倍率を、Win32から取得します。</summary>
internal static class MonitorGeometry
{
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>ウィンドウに最も近いモニターの作業領域を物理ピクセルで返します。</summary>
    /// <remarks>ウィンドウが複数のモニターにまたがる場合は、重なりの最も大きいモニターを使います。</remarks>
    /// <param name="handle">対象ウィンドウのHWND。</param>
    /// <returns>物理ピクセルの作業領域。原点は左側・上側のモニターでは負になります。</returns>
    /// <exception cref="Win32Exception">モニター情報を取得できない場合。</exception>
    /// <exception cref="InvalidOperationException">作業領域が空の場合。</exception>
    internal static Rect WorkArea(nint handle) => WorkAreaOf(MonitorFromWindow(handle, MonitorDefaultToNearest));

    /// <summary>画面上の点を含むモニター（どれにも含まれなければ最も近いモニター）の作業領域を物理ピクセルで返します。</summary>
    /// <remarks>
    /// ウィンドウが複数のモニターにまたがる場合に、ウィンドウ全体ではなく、その中の特定の部品があるモニターを基準にするために使います。
    /// </remarks>
    /// <param name="devicePoint">物理ピクセルの画面座標。</param>
    /// <returns>物理ピクセルの作業領域。原点は左側・上側のモニターでは負になります。</returns>
    /// <exception cref="Win32Exception">モニター情報を取得できない場合。</exception>
    /// <exception cref="InvalidOperationException">作業領域が空の場合。</exception>
    internal static Rect WorkAreaAt(Point devicePoint)
    {
        var point = new NativePoint { X = checked((int)Math.Floor(devicePoint.X)), Y = checked((int)Math.Floor(devicePoint.Y)) };
        return WorkAreaOf(MonitorFromPoint(point, MonitorDefaultToNearest));
    }

    private static Rect WorkAreaOf(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
        var work = info.Work.ToRect();
        if (work.Width <= 0 || work.Height <= 0) { throw new InvalidOperationException("モニターの作業領域が無効です。"); }
        return work;
    }

    /// <summary>ウィンドウの実DPIを96dpi基準の倍率で返します。</summary>
    /// <param name="handle">対象ウィンドウのHWND。</param>
    /// <exception cref="InvalidOperationException">DPIを取得できない場合。</exception>
    internal static double DpiScale(nint handle)
    {
        uint dpi = GetDpiForWindow(handle);
        if (dpi == 0) { throw new InvalidOperationException("配置対象のDPIを取得できません。"); }
        return dpi / 96d;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        internal int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect Monitor, Work;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint handle, uint flags);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint handle);
}
