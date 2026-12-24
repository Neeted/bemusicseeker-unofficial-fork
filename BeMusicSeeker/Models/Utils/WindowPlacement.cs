using System;
using System.Runtime.InteropServices;
using Ribbit.Windows;

namespace BeMusicSeeker.Models.Utils;

/// <summary>ウィンドウの配置を、Win32の構造体から切り離して保持します。</summary>
public sealed class WindowPlacement
{
    internal WindowPlacement(
        int flags,
        int showCommand,
        int minX,
        int minY,
        int maxX,
        int maxY,
        int left,
        int top,
        int right,
        int bottom)
    {
        Flags = flags;
        ShowCommand = showCommand;
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public int Flags { get; }
    public int ShowCommand { get; }
    public int MinX { get; }
    public int MinY { get; }
    public int MaxX { get; }
    public int MaxY { get; }
    public int Left { get; }
    public int Top { get; }
    public int Right { get; }
    public int Bottom { get; }
}

/// <summary>保存形式であるWin32の配置と <see cref="WindowPlacement"/> を相互に変換します。</summary>
internal static class Win32WindowPlacementAdapter
{
    internal static WindowPlacement FromNative(Win32API.WINDOWPLACEMENT placement)
    {
        return new WindowPlacement(
            placement.Flags,
            (int)placement.ShowCmd,
            placement.MinPosition.X,
            placement.MinPosition.Y,
            placement.MaxPosition.X,
            placement.MaxPosition.Y,
            placement.NormalPosition.Left,
            placement.NormalPosition.Top,
            placement.NormalPosition.Right,
            placement.NormalPosition.Bottom);
    }

    internal static Win32API.WINDOWPLACEMENT ToNative(WindowPlacement placement)
    {
        if (placement == null)
        {
            throw new ArgumentNullException(nameof(placement));
        }
        return new Win32API.WINDOWPLACEMENT
        {
            Length = Marshal.SizeOf(typeof(Win32API.WINDOWPLACEMENT)),
            Flags = placement.Flags,
            ShowCmd = (Win32API.ShowWindowCommands)placement.ShowCommand,
            MinPosition = new Win32API.POINT(placement.MinX, placement.MinY),
            MaxPosition = new Win32API.POINT(placement.MaxX, placement.MaxY),
            NormalPosition = new Win32API.RECT(placement.Left, placement.Top, placement.Right, placement.Bottom)
        };
    }
}
