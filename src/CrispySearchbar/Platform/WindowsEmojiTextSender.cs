using System.Runtime.InteropServices;

namespace CrispySearchbar.Platform;

/// <summary>Bounded, HWND-addressed delivery for controls with known Unicode message handling.</summary>
internal static class WindowsEmojiTextSender
{
    private const uint WmChar = 0x0102, WmGetTextLength = 0x000E;
    private const uint EmGetSel = 0x00B0, EmReplaceSel = 0x00C2, EmGetLimitText = 0x00D5;
    private const int GwlStyle = -16, EsReadOnly = 0x0800, EsPassword = 0x0020, EsNumber = 0x2000;
    private const uint Flags = 0x01 | 0x02 | 0x20; // BLOCK | ABORTIFHUNG | ERRORONEXIT
    private const uint TimeoutMs = 250;

    internal static bool IsEdit(string name, out bool plainEdit)
    {
        // Windows Forms registers a new class around the native control for each application.
        const string prefix = "WindowsForms10.";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var end = name.IndexOf(".app.", prefix.Length, StringComparison.OrdinalIgnoreCase);
            if (end > prefix.Length)
                name = name[prefix.Length..end];
        }
        plainEdit = name.Equals("Edit", StringComparison.OrdinalIgnoreCase);
        return plainEdit || name.Equals("RichEdit20W", StringComparison.OrdinalIgnoreCase)
            || name.Equals("RichEdit50W", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsResponsive(IntPtr window)
        => SendMessageTimeout(window, 0, 0, 0, Flags, 80, out _) != 0;

    internal static bool ReplaceSelection(IntPtr window, string text, Func<bool> ready, bool plainEdit = true)
    {
        var style = GetWindowLong(window, GwlStyle);
        if (!IsWindowUnicode(window) || (style & (EsReadOnly | EsPassword)) != 0
            || (plainEdit && (style & EsNumber) != 0))
            return false;

        // Fetch positions, never the contents. The packed EM_GETSEL return value truncates
        // positions in large documents, so use the full 32-bit out parameters.
        if (!GetSelection(window, out var start, out var end)
            || SendMessageTimeout(window, EmGetLimitText, 0, 0, Flags, TimeoutMs, out var limit) == 0
            || SendMessageTimeout(window, WmGetTextLength, 0, 0, Flags, TimeoutMs, out var length) == 0
            || (limit > 0 && length - (end - start) + text.Length > limit)
            || !ready())
            return false;

        // EM_REPLACESEL has no documented result. Even a timed-out message can have been
        // processed. Verify the caret once and never follow it with another insertion.
        Replace(window, EmReplaceSel, 1, text, Flags, TimeoutMs, out _);
        return GetSelection(window, out var after, out var anchor)
            && after == anchor && after == start + text.Length;
    }

    private static bool GetSelection(IntPtr window, out int start, out int end)
        => Selection(window, EmGetSel, out start, out end, Flags, TimeoutMs, out _) != 0
            && start >= 0 && end >= start;

    internal static bool SendCharacters(IntPtr window, string text, Func<bool> ready)
    {
        // Chromium/Electron accept UTF-16 WM_CHAR directly. Address the focused HWND,
        // avoiding global VK_PACKET events and layout/IME translation.
        var deadline = Environment.TickCount64 + 800;
        foreach (var unit in text)
        {
            if (Environment.TickCount64 >= deadline || !ready()
                || SendMessageTimeout(window, WmChar, unit, 1, Flags, TimeoutMs, out _) == 0)
                return false;
        }
        return true;
    }

    [DllImport("user32.dll")] private static extern bool IsWindowUnicode(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(IntPtr hwnd, uint message, nint wParam, nint lParam,
        uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint Selection(IntPtr hwnd, uint message, out int start, out int end,
        uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint Replace(IntPtr hwnd, uint message, nint undo, string text,
        uint flags, uint timeout, out nint result);
}
