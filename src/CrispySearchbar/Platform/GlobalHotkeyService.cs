using System.Runtime.InteropServices;
using Avalonia.Threading;
using CrispySearchbar.Core.Configuration;

namespace CrispySearchbar.Platform;

/// <summary>全局快捷键抽象，支持启动时注册与运行期原子重注册。</summary>
public interface IGlobalHotkeyService : IDisposable
{
    event Action? Pressed;

    bool IsRegistered { get; }

    ShortcutBinding? CurrentBinding { get; }

    /// <summary>首次注册，失败返回 false（例如组合键已被占用）。</summary>
    bool TryStart(ShortcutBinding binding);

    /// <summary>运行期切换/注销新键位；失败时尽量保持旧键位并返回 false。</summary>
    bool TryApply(ShortcutBinding? binding);
}

/// <summary>创建当前平台可用的全局快捷键服务（非 Windows 时为 no-op）。</summary>
public static class GlobalHotkeyServiceFactory
{
    public static IGlobalHotkeyService Create()
        => OperatingSystem.IsWindows()
            ? new WindowsGlobalHotkeyService()
            : new NoopGlobalHotkeyService();
}

/// <summary>全局热键占用探测：临时注册成功后立即注销，不改变当前服务状态。</summary>
public interface IGlobalHotkeyProbe : IDisposable
{
    bool CanRegister(string canonicalShortcut);
}

public static class GlobalHotkeyProbeFactory
{
    public static IGlobalHotkeyProbe Create()
        => OperatingSystem.IsWindows()
            ? new WindowsGlobalHotkeyProbe()
            : new NoopGlobalHotkeyProbe();
}

/// <summary>
/// 在 Avalonia UI 线程建立消息专用窗口，复用已有 Windows 消息循环。
/// 注册、换绑与释放在同一线程完成，不为每个直达键创建消息线程。
/// </summary>
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private const uint WmHotkey = 0x0312;
    private const int HwndMessage = -3;
    private static readonly object RegistrationGate = new();
    private readonly string _windowClassName = "CrispySearchbarHotkeyWindow" + Guid.NewGuid().ToString("N");
    private WndProcDelegate? _wndProc;
    private IntPtr _windowHandle;
    private int _hotkeyId;
    private bool _disposed;

    public event Action? Pressed;
    public bool IsRegistered => CurrentBinding is not null;
    public ShortcutBinding? CurrentBinding { get; private set; }

    public bool TryStart(ShortcutBinding binding) => _windowHandle == IntPtr.Zero && TryApply(binding);

    public bool TryApply(ShortcutBinding? binding)
    {
        if (_disposed || !OperatingSystem.IsWindows())
            return false;
        if (binding == CurrentBinding)
            return true;
        if (binding is null)
        {
            if (!UnregisterHotKey(_windowHandle, _hotkeyId))
                return false;

            CurrentBinding = null;
            return true;
        }

        if (_windowHandle == IntPtr.Zero && !CreateMessageWindow())
            return false;

        // 先注册新键再释放旧键。其他应用占用新键时，旧键从未失效。
        var nextId = _hotkeyId == 1 ? 2 : 1;
        lock (RegistrationGate)
        {
            if (!RegisterHotKey(_windowHandle, nextId,
                    ToWin32Modifiers(binding.Modifiers) | ModNoRepeat, ToVirtualKey(binding.Key)))
                return false;

            if (IsRegistered && !UnregisterHotKey(_windowHandle, _hotkeyId))
            {
                UnregisterHotKey(_windowHandle, nextId);
                return false;
            }
            _hotkeyId = nextId;
            CurrentBinding = binding;
        }
        return true;
    }

    internal static bool CanRegister(ShortcutBinding binding)
    {
        // 后台探测不能短暂占住同一进程正要保存的键位。
        lock (RegistrationGate)
        {
            using var probe = new WindowsGlobalHotkeyService();
            return probe.TryStart(binding);
        }
    }

    private bool CreateMessageWindow()
    {
        _wndProc = WndProc;
        var windowClass = new WndClass
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = _windowClassName,
        };
        if (RegisterClass(ref windowClass) == 0)
            return false;

        _windowHandle = CreateWindowEx(0, _windowClassName, _windowClassName, 0, 0, 0, 0, 0,
            new IntPtr(HwndMessage), IntPtr.Zero, windowClass.hInstance, IntPtr.Zero);
        if (_windowHandle != IntPtr.Zero)
            return true;

        UnregisterClass(_windowClassName, windowClass.hInstance);
        return false;
    }

    private IntPtr WndProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message != WmHotkey)
            return DefWindowProc(hWnd, message, wParam, lParam);

        // 忽略换绑或退出后仍在队列中的旧消息。
        var binding = CurrentBinding;
        if (binding is not null && wParam.ToInt32() == _hotkeyId)
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed && CurrentBinding == binding)
                    Pressed?.Invoke();
            });
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_windowHandle == IntPtr.Zero)
            return;
        if (IsRegistered)
            UnregisterHotKey(_windowHandle, _hotkeyId);
        CurrentBinding = null;
        DestroyWindow(_windowHandle);
        UnregisterClass(_windowClassName, GetModuleHandle(null));
        _windowHandle = IntPtr.Zero;
        GC.KeepAlive(_wndProc);
    }

    private static uint ToWin32Modifiers(ShortcutModifiers modifiers)
    {
        var result = 0u;
        if (modifiers.HasFlag(ShortcutModifiers.Alt))
        {
            result |= ModAlt;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Control))
        {
            result |= ModControl;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Shift))
        {
            result |= ModShift;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Win))
        {
            result |= ModWin;
        }

        return result;
    }

    internal static uint ToVirtualKey(string key)
    {
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
        {
            return char.ToUpperInvariant(key[0]);
        }

        if (key.Length is >= 2 and <= 3
            && key[0] == 'F'
            && int.TryParse(key.AsSpan(1), out var functionNumber)
            && functionNumber is >= 1 and <= 24)
        {
            return (uint)(0x70 + functionNumber - 1);
        }

        return key switch
        {
            "-" => 0xBD,
            "=" => 0xBB,
            "[" => 0xDB,
            "]" => 0xDD,
            "\\" => 0xDC,
            ";" => 0xBA,
            "'" => 0xDE,
            "," => 0xBC,
            "." => 0xBE,
            "/" => 0xBF,
            "`" => 0xC0,
            "XButton1" => 0x05,
            "XButton2" => 0x06,
            "Space" => 0x20,
            "Tab" => 0x09,
            "Esc" => 0x1B,
            "Enter" => 0x0D,
            "Up" => 0x26,
            "Down" => 0x28,
            "Left" => 0x25,
            "Right" => 0x27,
            "Home" => 0x24,
            "End" => 0x23,
            "PageUp" => 0x21,
            "PageDown" => 0x22,
            "Insert" => 0x2D,
            "Delete" => 0x2E,
            "Backspace" => 0x08,
            _ => 0,
        };
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WndClass lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}

/// <summary>Windows 全局热键占用探针。</summary>
public sealed class WindowsGlobalHotkeyProbe : IGlobalHotkeyProbe
{
    public bool CanRegister(string canonicalShortcut)
    {
        if (!ShortcutParser.TryParse(canonicalShortcut, out var binding))
        {
            return false;
        }

        return WindowsGlobalHotkeyService.CanRegister(binding);
    }

    public void Dispose()
    {
    }
}

internal sealed class NoopGlobalHotkeyService : IGlobalHotkeyService
{
    private ShortcutBinding? _binding;

    public event Action? Pressed
    {
        add { }
        remove { }
    }

    public bool IsRegistered => _binding is not null;

    public ShortcutBinding? CurrentBinding => _binding;

    public bool TryStart(ShortcutBinding binding)
    {
        _binding = binding;
        return true;
    }

    public bool TryApply(ShortcutBinding? binding)
    {
        _binding = binding;
        return true;
    }

    public void Dispose()
    {
    }
}

internal sealed class NoopGlobalHotkeyProbe : IGlobalHotkeyProbe
{
    public bool CanRegister(string canonicalShortcut)
        => ShortcutParser.TryParse(canonicalShortcut, out _);

    public void Dispose()
    {
    }
}
