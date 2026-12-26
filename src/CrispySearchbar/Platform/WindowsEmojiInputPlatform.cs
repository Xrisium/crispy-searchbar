using System.Runtime.InteropServices;
using System.Text;

namespace CrispySearchbar.Platform;

internal sealed class WindowsEmojiInputPlatform(Func<string?> executeKey) : IEmojiInputPlatform
{
    private const uint MenuOrMove = 0x02 | 0x04 | 0x08 | 0x10;

    public ExternalInputTarget? CaptureTarget()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var window = GetForegroundWindow();
        var thread = GetWindowThreadProcessId(window, out var process);
        if (thread == 0 || process == Environment.ProcessId || window == GetDesktopWindow()
            || window == GetShellWindow() || EmojiTextInputService.IsShellSurface(WindowClass(window)))
            return null;

        var info = ThreadInfo(thread);
        var focus = info.Focus;
        if (focus == IntPtr.Zero && info.Caret != IntPtr.Zero)
            focus = info.Caret;
        uint focusProcess = 0;
        if (focus != IntPtr.Zero)
            GetWindowThreadProcessId(focus, out focusProcess);
        var target = new ExternalInputTarget(window, process, focus, focusProcess);
        return GetForegroundWindow() == window && IsValidTarget(target) ? target : null;
    }

    public bool IsValidTarget(ExternalInputTarget target)
    {
        if (!OperatingSystem.IsWindows() || !IsWindowVisible(target.Window) || !IsWindowEnabled(target.Window)
            || GetWindowThreadProcessId(target.Window, out var process) == 0
            || process != target.ProcessId || process == Environment.ProcessId)
            return false;

        // A hosted editor (e.g. WebView2) can belong to a different process from its frame.
        // Only accept that exact descendant and the owner recorded when the picker opened.
        var focus = target.FocusedWindow;
        if (focus == IntPtr.Zero)
            return true;
        return (focus == target.Window || IsChild(target.Window, focus))
            && IsWindowEnabled(focus) && GetWindowThreadProcessId(focus, out var owner) != 0
            && owner != Environment.ProcessId && owner == (target.FocusedProcessId == 0 ? process : target.FocusedProcessId);
    }

    public bool AnyInputKeyDown() => IsBlockingKeyDown(executeKey(), key => GetAsyncKeyState(key) < 0);

    internal static bool IsBlockingKeyDown(string? executeKey, Func<int, bool> down)
    {
        // IME mode, media, lock and unassigned virtual keys can remain set independently
        // of the gesture. Never poll the whole virtual-key table or synthesize key-ups.
        ReadOnlySpan<int> keys = [0x01, 0x02, 0x04, 0x05, 0x06, 0x0D, 0x10, 0x11, 0x12, 0x5B, 0x5C];
        foreach (var key in keys)
            if (down(key))
                return true;
        var trigger = executeKey is null ? 0 : (int)WindowsGlobalHotkeyService.ToVirtualKey(executeKey);
        return trigger != 0 && !keys.Contains(trigger) && down(trigger);
    }

    public void RequestActivation(ExternalInputTarget target)
    {
        if (IsIconic(target.Window))
            ShowWindowAsync(target.Window, 9);
        SetForegroundWindow(target.Window);
    }

    public InputForeground Foreground(ExternalInputTarget? target)
    {
        if (!OperatingSystem.IsWindows())
            return InputForeground.Panel;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero)
            return InputForeground.None;
        GetWindowThreadProcessId(window, out var process);
        if (target is not null && window == target.Window && process == target.ProcessId)
            return InputForeground.Target;
        return process == Environment.ProcessId ? InputForeground.Panel : InputForeground.Other;
    }

    public IntPtr FocusedWindow(ExternalInputTarget target)
    {
        var thread = GetWindowThreadProcessId(target.Window, out _);
        var info = ThreadInfo(thread);
        return info.Active == target.Window && (info.Flags & MenuOrMove) == 0
            && !IsIconic(target.Window) ? info.Focus : IntPtr.Zero;
    }

    public void RestoreFocus(ExternalInputTarget target)
    {
        if (!IsValidTarget(target) || Foreground(target) != InputForeground.Target
            || target.FocusedWindow == target.Window || !IsWindowVisible(target.FocusedWindow))
            return;

        var thread = GetWindowThreadProcessId(target.FocusedWindow, out _);
        if (!WindowsEmojiTextSender.IsResponsive(target.FocusedWindow))
            return;
        var info = ThreadInfo(thread);
        // Never override a different editor, a modal dialog or a menu.
        if (info.Active != target.Window || (info.Flags & MenuOrMove) != 0
            || (info.Focus != IntPtr.Zero && info.Focus != target.Window))
            return;
        var current = GetCurrentThreadId();
        if (!AttachThreadInput(current, thread, true))
            return;
        try
        {
            if (Foreground(target) == InputForeground.Target && IsValidTarget(target))
                SetFocus(target.FocusedWindow);
        }
        finally
        {
            AttachThreadInput(current, thread, false);
        }
    }

    public bool Send(ExternalInputTarget target, string text, Func<bool> ready)
    {
        var window = target.FocusedWindow;
        var className = WindowClass(window);
        if (className is "" or "Button" or "Static" or "ScrollBar" or "SysHeader32" or "ToolbarWindow32")
            return false;
        if (WindowsEmojiTextSender.IsEdit(className, out var plainEdit))
            return WindowsEmojiTextSender.ReplaceSelection(window, text, ready, plainEdit);
        if (className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)
            || className == "Chrome_RenderWidgetHostHWND")
            return WindowsEmojiTextSender.SendCharacters(window, text, ready);

        var inputs = EmojiTextInputService.CreateUnicodeInputs(text);
        return WindowsEmojiTextSender.IsResponsive(window) && ready() && Foreground(target) == InputForeground.Target
            && SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<EmojiTextInputService.NativeInput>()) == inputs.Length;
    }

    private static string WindowClass(IntPtr window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static GuiThreadInfo ThreadInfo(uint thread)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info : default;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, EmojiTextInputService.NativeInput[] inputs, int size);
}
