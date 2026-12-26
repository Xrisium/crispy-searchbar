using System.Runtime.InteropServices;

namespace CrispySearchbar.Platform;

public sealed record ExternalInputTarget(IntPtr Window, uint ProcessId, IntPtr FocusedWindow = default,
    uint FocusedProcessId = 0);

public enum EmojiInputResult { Inserted, TargetUnavailable, KeysHeld, FocusLost, Rejected }

public interface IEmojiTextInputService
{
    ExternalInputTarget? CaptureTarget();
    Task<EmojiInputResult> InsertAsync(ExternalInputTarget? target, string text, CancellationToken cancellationToken);
    bool CanRestorePanel(ExternalInputTarget? target);
}

/// <summary>Transfers focus before submitting one Unicode sequence, without using the clipboard.</summary>
public sealed class EmojiTextInputService : IEmojiTextInputService
{
    private readonly IEmojiInputPlatform _platform;

    public EmojiTextInputService() : this(() => "Enter") { }
    internal EmojiTextInputService(Func<string?> executeKey) : this(new WindowsEmojiInputPlatform(executeKey)) { }
    internal EmojiTextInputService(IEmojiInputPlatform platform) => _platform = platform;

    public ExternalInputTarget? CaptureTarget() => _platform.CaptureTarget();

    public bool CanRestorePanel(ExternalInputTarget? target)
        => _platform.Foreground(target) is InputForeground.Panel or InputForeground.Target;

    internal static bool IsShellSurface(string className) => className is "Progman" or "WorkerW"
        or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "#32768";

    public async Task<EmojiInputResult> InsertAsync(ExternalInputTarget? target, string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (target is null || !_platform.IsValidTarget(target))
            return EmojiInputResult.TargetUnavailable;
        if (string.IsNullOrEmpty(text))
            return EmojiInputResult.Rejected;

        // Keep key repeats in the picker. Hiding it first can also forfeit the
        // foreground process's ability to activate the original editor.
        var deadline = Environment.TickCount64 + 1500;
        while (_platform.AnyInputKeyDown())
        {
            if (_platform.Foreground(target) != InputForeground.Panel)
                return EmojiInputResult.FocusLost;
            if (Environment.TickCount64 >= deadline)
                return EmojiInputResult.KeysHeld;
            await Task.Delay(10, cancellationToken);
        }

        var editor = await ActivateEditorAsync(target, cancellationToken);
        if (editor is null)
            return _platform.IsValidTarget(target) ? EmojiInputResult.FocusLost : EmojiInputResult.TargetUnavailable;

        bool Ready() => !cancellationToken.IsCancellationRequested && !_platform.AnyInputKeyDown()
            && _platform.IsValidTarget(editor) && _platform.Foreground(editor) == InputForeground.Target
            && _platform.FocusedWindow(editor) == editor.FocusedWindow;

        // Cross-process messages can block. Recheck on the worker immediately before delivery.
        // Never retry a submission that may already have been consumed, even on timeout.
        var sent = await Task.Run(() => Ready() && _platform.Send(editor, text, Ready), cancellationToken);
        if (!sent)
            return EmojiInputResult.Rejected;
        await Task.Delay(80, cancellationToken);
        return EmojiInputResult.Inserted;
    }

    private async Task<ExternalInputTarget?> ActivateEditorAsync(ExternalInputTarget target, CancellationToken token)
    {
        // SetForegroundWindow, activation and child focus complete independently. Retry
        // activation only while our own panel still has foreground, never after losing it.
        var deadline = Environment.TickCount64 + 800;
        var attempts = 0;
        var nextAttempt = 0L;
        long? activatedAt = null;
        var restored = false;
        var previous = IntPtr.Zero;
        while (Environment.TickCount64 < deadline)
        {
            token.ThrowIfCancellationRequested();
            var foreground = _platform.Foreground(target);
            if (foreground == InputForeground.Other || (activatedAt.HasValue && foreground != InputForeground.Target)
                || !_platform.IsValidTarget(target))
                return null;

            var now = Environment.TickCount64;
            if (foreground == InputForeground.Panel && attempts < 2 && now >= nextAttempt)
            {
                _platform.RequestActivation(target);
                attempts++;
                nextAttempt = now + 150;
            }
            else if (foreground == InputForeground.Target)
            {
                activatedAt ??= now;
                var focus = _platform.FocusedWindow(target);
                if (focus != IntPtr.Zero && (target.FocusedWindow == IntPtr.Zero || focus == target.FocusedWindow))
                {
                    // Require the same editor on two consecutive observations.
                    if (previous == focus)
                        return target with { FocusedWindow = focus };
                    previous = focus;
                }
                else
                {
                    previous = IntPtr.Zero;
                    if (!restored && now - activatedAt.Value >= 120 && target.FocusedWindow != IntPtr.Zero)
                    {
                        restored = true;
                        _platform.RestoreFocus(target);
                    }
                }
            }
            await Task.Delay(12, token);
        }
        return null;
    }

    internal static NativeInput[] CreateUnicodeInputs(string text)
        => text.SelectMany(c => new[] { UnicodeKey(c, false), UnicodeKey(c, true) }).ToArray();

    private static NativeInput UnicodeKey(char c, bool up) => new()
    {
        Type = 1,
        Keyboard = new()
        {
            Scan = c,
            Flags = 0x0004u | (up ? 0x0002u : 0)
        }
    };

    // INPUT is 40 bytes on x64. MOUSEINPUT determines the union's size, even for keyboard input.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct NativeInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public UIntPtr ExtraInfo;
    }
}

internal enum InputForeground { None, Panel, Target, Other }

internal interface IEmojiInputPlatform
{
    ExternalInputTarget? CaptureTarget();
    bool IsValidTarget(ExternalInputTarget target);
    bool AnyInputKeyDown();
    void RequestActivation(ExternalInputTarget target);
    InputForeground Foreground(ExternalInputTarget? target);
    IntPtr FocusedWindow(ExternalInputTarget target);
    void RestoreFocus(ExternalInputTarget target);
    bool Send(ExternalInputTarget target, string text, Func<bool> ready);
}
