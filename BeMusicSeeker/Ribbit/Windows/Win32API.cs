using System;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Ribbit.Windows;

public static class Win32API
{
    [Serializable]
    public struct POINT(int x, int y)
    {
        public int X = x;

        public int Y = y;

        public POINT(Point pt)
            : this(pt.X, pt.Y)
        {
        }

        public static implicit operator Point(POINT p)
        {
            return new Point(p.X, p.Y);
        }

        public static implicit operator POINT(Point p)
        {
            return new POINT(p.X, p.Y);
        }
    }

    [Serializable]
    public struct RECT(int left, int top, int right, int bottom)
    {
        public int Left = left;

        public int Top = top;

        public int Right = right;

        public int Bottom = bottom;

        public int X
        {
            readonly get
            {
                return Left;
            }
            set
            {
                Right -= Left - value;
                Left = value;
            }
        }

        public int Y
        {
            readonly get
            {
                return Top;
            }
            set
            {
                Bottom -= Top - value;
                Top = value;
            }
        }

        public int Height
        {
            readonly get
            {
                return Bottom - Top;
            }
            set
            {
                Bottom = value + Top;
            }
        }

        public int Width
        {
            readonly get
            {
                return Right - Left;
            }
            set
            {
                Right = value + Left;
            }
        }

        public Point Location
        {
            readonly get
            {
                return new Point(Left, Top);
            }
            set
            {
                X = value.X;
                Y = value.Y;
            }
        }

        public Size Size
        {
            readonly get
            {
                return new Size(Width, Height);
            }
            set
            {
                Width = value.Width;
                Height = value.Height;
            }
        }

        public RECT(Rectangle r)
            : this(r.Left, r.Top, r.Right, r.Bottom)
        {
        }

        public static implicit operator Rectangle(RECT r)
        {
            return new Rectangle(r.Left, r.Top, r.Width, r.Height);
        }

        public static implicit operator RECT(Rectangle r)
        {
            return new RECT(r);
        }

        public static bool operator ==(RECT r1, RECT r2)
        {
            return r1.Equals(r2);
        }

        public static bool operator !=(RECT r1, RECT r2)
        {
            return !r1.Equals(r2);
        }

        public readonly bool Equals(RECT r)
        {
            if (r.Left == Left && r.Top == Top && r.Right == Right)
            {
                return r.Bottom == Bottom;
            }
            return false;
        }

        public override readonly bool Equals(object obj)
        {
            if (obj is RECT)
            {
                return Equals((RECT)obj);
            }
            if (obj is Rectangle)
            {
                return Equals(new RECT((Rectangle)obj));
            }
            return false;
        }

        public override readonly int GetHashCode()
        {
            return ((Rectangle)this/*cast due to .constrained prefix*/).GetHashCode();
        }

        public override readonly string ToString()
        {
            return string.Format(CultureInfo.CurrentCulture, "{{Left={0},Top={1},Right={2},Bottom={3}}}", Left, Top, Right, Bottom);
        }
    }

    [Serializable]
    public struct WINDOWPLACEMENT
    {
        public int Length;

        public int Flags;

        public ShowWindowCommands ShowCmd;

        public POINT MinPosition;

        public POINT MaxPosition;

        public RECT NormalPosition;
    }

    [Flags]
    public enum SetWindowPosFlags : uint
    {
        AsynchronousWindowPosition = 0x4000u,
        DeferErase = 0x2000u,
        DrawFrame = 0x20u,
        FrameChanged = 0x20u,
        HideWindow = 0x80u,
        DoNotActivate = 0x10u,
        DoNotCopyBits = 0x100u,
        IgnoreMove = 2u,
        DoNotChangeOwnerZOrder = 0x200u,
        DoNotRedraw = 8u,
        DoNotReposition = 0x200u,
        DoNotSendChangingEvent = 0x400u,
        IgnoreResize = 1u,
        IgnoreZOrder = 4u,
        ShowWindow = 0x40u
    }

    public enum ShowWindowCommands
    {
        Hide = 0,
        Normal = 1,
        ShowMinimized = 2,
        Maximize = 3,
        ShowMaximized = 3,
        ShowNoActivate = 4,
        Show = 5,
        Minimize = 6,
        ShowMinNoActive = 7,
        ShowNA = 8,
        Restore = 9,
        ShowDefault = 10,
        ForceMinimize = 11
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, SetWindowPosFlags uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPlacement(IntPtr hWnd, [In] ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
}
