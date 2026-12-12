using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Cocoa.Core;
using Microsoft.Win32;

namespace Cocoa.Settings;

/// <summary>
/// Manages native Windows 11 DWM backdrops (Blur/Acrylic/Mica/MicaAlt), Windows 10 accent fallbacks,
/// and Win32 window geometry/DPI helpers.
/// </summary>
internal static class BackdropHost
{
    private const int DwmwaNcRenderingEnabled = 1;
    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmNcrpDisabled = 1;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;

    private const int WcaAccentPolicy = 19;
    private const int AccentDisabled = 0;
    private const int AccentEnableBlurBehind = 3;
    private const int AccentEnableAcrylicBlurBehind = 4;

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpFrameChanged = 0x0020;

    internal const int WmGetMinMaxInfo = 0x0024;
    internal const int WmNcPaint = 0x0085;
    internal const int WmNcActivate = 0x0086;
    internal const int WmWindowPosChanging = 0x0046;
    internal const int WmDpiChanged = 0x02E0;
    internal const int WmSystemCommand = 0x0112;
    internal const int ScMaximize = 0xF030;
    internal const int ScRestore = 0xF120;

    internal readonly record struct BackdropResult(int NativeMaterial, string ControllerName);

    /// <summary>
    /// Applies the requested DWM backdrop material and immersive dark mode to an existing HWND.
    /// </summary>
    internal static BackdropResult ApplyBackdrop(IntPtr hwnd, BackdropPreference preset, bool dark)
    {
        if (hwnd == IntPtr.Zero) return new(0, "None");

        if (SystemParameters.HighContrast)
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            {
                SetDwmAttribute(hwnd, DwmwaUseImmersiveDarkMode, dark ? 1 : 0);
                SetDwmAttribute(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
                SetDwmAttribute(hwnd, DwmwaSystemBackdropType, 1); // DWMSBT_NONE
            }
            else
            {
                SetAccentPolicy(hwnd, AccentDisabled, 0);
            }
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } hcTarget)
                hcTarget.BackgroundColor = SystemColors.WindowColor;
            return new(1, "HighContrast");
        }

        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, in margins);
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.BackgroundColor = Colors.Transparent;

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            SetDwmAttribute(hwnd, DwmwaUseImmersiveDarkMode, dark ? 1 : 0);
            SetDwmAttribute(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
            var (material, controller) = preset switch
            {
                BackdropPreference.Blur => (3, "DwmBlur"),
                BackdropPreference.Acrylic => (3, "DwmAcrylic"),
                BackdropPreference.Mica => (2, "DwmMica"),
                _ => (4, "DwmMicaAlt")
            };
            if (SetDwmAttribute(hwnd, DwmwaSystemBackdropType, material) >= 0)
                return new(material, controller);
            return new(0, "Fallback");
        }

        // Windows 10 fallback via SetWindowCompositionAttribute
        int state = preset == BackdropPreference.Acrylic ? AccentEnableAcrylicBlurBehind : AccentEnableBlurBehind;
        uint abgr = dark ? 0x99181A22u : 0xB8F8F9FCu;
        SetAccentPolicy(hwnd, state, abgr);
        return new(state, preset == BackdropPreference.Acrylic ? "Win10Acrylic" : "Win10Blur");
    }

    internal static void HideNativeCaption(IntPtr hwnd) =>
        SetDwmAttribute(hwnd, DwmwaNcRenderingPolicy, DwmNcrpDisabled);

    internal static bool IsNativeCaptionHidden(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DwmwaNcRenderingEnabled, out int enabled, sizeof(int)) >= 0 && enabled == 0;

    internal static void ClearMaterialForResize(IntPtr hwnd)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            SetDwmAttribute(hwnd, DwmwaSystemBackdropType, 1); // DWMSBT_NONE
        else
            SetAccentPolicy(hwnd, AccentDisabled, 0);
    }

    internal static bool TrySetPopupOutline(IntPtr hwnd, Color color)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;

        int colorRef = color.R | (color.G << 8) | (color.B << 16);
        return SetDwmAttribute(hwnd, DwmwaWindowCornerPreference, DwmwcpRound) >= 0 &&
            SetDwmAttribute(hwnd, DwmwaBorderColor, colorRef) >= 0;
    }

    internal static bool IsSystemDark()
    {
        try
        {
            return (int?)Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) == 0;
        }
        catch
        {
            return false;
        }
    }

    internal static double DpiScale(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return 1.0;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    internal static RectPx GetWorkArea(IntPtr hwnd)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info))
            return info.Work;
        return new RectPx(0, 0, (int)SystemParameters.WorkArea.Width, (int)SystemParameters.WorkArea.Height);
    }

    internal static bool TryGetWindowRect(IntPtr hwnd, out RectPx rect) => GetWindowRect(hwnd, out rect);

    internal static void MoveAndResize(IntPtr hwnd, int x, int y, int widthPx, int heightPx) =>
        SetWindowPos(hwnd, IntPtr.Zero, x, y, widthPx, heightPx, SwpNoZOrder | SwpNoActivate);

    internal static void Resize(IntPtr hwnd, int widthPx, int heightPx) =>
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, widthPx, heightPx, SwpNoZOrder | SwpNoActivate | SwpNoMove);

    internal static void NotifyFrameChanged(IntPtr hwnd) =>
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoZOrder | SwpNoActivate | SwpNoMove | 0x0001 | SwpFrameChanged);

    internal static void KeepPopupNonActivating(IntPtr hwnd)
    {
        int style = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, style | WsExNoActivate);
    }

    internal static bool IsMinimized(IntPtr hwnd) => hwnd != IntPtr.Zero && IsIconic(hwnd);

    private static int SetDwmAttribute(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    private static void SetAccentPolicy(IntPtr hwnd, int accentState, uint gradientColor)
    {
        var accent = new AccentPolicy
        {
            AccentState = accentState,
            AccentFlags = 2,
            GradientColor = gradientColor
        };
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WcaAccentPolicy,
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectPx
    {
        public int Left, Top, Right, Bottom;
        public RectPx(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PointPx
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MinMaxInfo
    {
        public PointPx Reserved;
        public PointPx MaxSize;
        public PointPx MaxPosition;
        public PointPx MinTrackSize;
        public PointPx MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPos
    {
        public IntPtr Hwnd;
        public IntPtr HwndInsertAfter;
        public int X, Y, Cx, Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectPx Monitor;
        public RectPx Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, in Margins margins);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RectPx rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);
}
