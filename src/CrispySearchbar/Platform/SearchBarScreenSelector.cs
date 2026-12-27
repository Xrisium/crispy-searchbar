using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using CrispySearchbar.Core.Configuration;

namespace CrispySearchbar.Platform;

/// <summary>仅在呼出时采样一次。定位失败或平台不支持时，保留默认主屏行为。</summary>
internal static class SearchBarScreenSelector
{
    public static Screen? Resolve(Screens screens, SearchBarScreen preference)
    {
        if (preference == SearchBarScreen.Primary || !OperatingSystem.IsWindows() || screens.ScreenCount < 2)
        {
            return screens.Primary;
        }

        if (preference == SearchBarScreen.MousePointer && GetCursorPos(out var point))
        {
            return screens.ScreenFromPoint(new PixelPoint(point.X, point.Y)) ?? screens.Primary;
        }

        if (preference == SearchBarScreen.ForegroundWindow)
        {
            var window = GetForegroundWindow();
            if (window != IntPtr.Zero && !IsIconic(window) && GetWindowRect(window, out var rect)
                && rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                var bounds = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                return screens.ScreenFromBounds(bounds) ?? screens.Primary;
            }
        }

        return screens.Primary;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);
}
