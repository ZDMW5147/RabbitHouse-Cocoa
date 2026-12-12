using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal static class Native
{
    internal const int GwlExStyle = -20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000, WsExTransparent = 0x20;
    internal const int WmAppRestore = 0x8001;
    internal const int WmAppSettings = 0x8002;
    internal const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010;
    internal const int WindowPositionChanging = 0x0046, WindowPositionChanged = 0x0047;
    internal const uint ShowWindowFlag = 0x0040;
    internal static readonly IntPtr TopmostWindow = new(-1);
    private const int SwapMouseButtons = 23, LeftMouseButton = 1, RightMouseButton = 2;
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPosition
    {
        public IntPtr Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint Size, Time; }
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);

    internal static Vec Cursor { get { GetCursorPos(out var p); return new Vec(p.X, p.Y); } }
    internal static bool PrimaryButtonDown =>
        GetAsyncKeyState(GetSystemMetrics(SwapMouseButtons) != 0 ? RightMouseButton : LeftMouseButton) < 0;
    internal static double IdleSeconds
    {
        get
        {
            var info = new LASTINPUTINFO { Size = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Time) / 1000.0 : 0;
        }
    }
    internal static DesktopArea WorkArea(Screen screen)
    { var r = screen.WorkingArea; return new DesktopArea(r.Left, r.Top, r.Width, r.Height); }
    internal static DesktopArea Bounds(Screen screen)
    { var r = screen.Bounds; return new DesktopArea(r.Left, r.Top, r.Width, r.Height); }
    internal static bool IsFullscreen(Screen screen, IntPtr pet)
    {
        var active = GetForegroundWindow();
        if (active == IntPtr.Zero || active == pet) return false;
        GetWindowThreadProcessId(active, out var pid);
        if (pid == Environment.ProcessId) return false;
        if (!GetWindowRect(active, out var r)) return false;
        // Desktop and shell cover the monitor too, but must not suppress the pet.
        var cls = new System.Text.StringBuilder(128);
        GetClassName(active, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        var b = screen.Bounds;
        return Math.Abs(r.Left - b.Left) <= 2 && Math.Abs(r.Top - b.Top) <= 2 &&
            Math.Abs(r.Right - b.Right) <= 2 && Math.Abs(r.Bottom - b.Bottom) <= 2;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder text, int length);
}
