using CrispySearchbar.Platform;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

public sealed class EmojiTextInputServiceTests
{
    private static readonly ExternalInputTarget Target = new(new(42), 7, new(43));

    private sealed class Platform : IEmojiInputPlatform
    {
        public bool Valid { get; set; } = true;
        public InputForeground Current { get; set; } = InputForeground.Panel;
        public int KeysHeldChecks { get; set; }
        public int ActivationChecks { get; set; }
        public int DeniedActivations { get; set; }
        public int FocusChecks { get; set; }
        public IntPtr Focus { get; set; } = Target.FocusedWindow;
        public bool SendResult { get; set; } = true;
        public List<string> Calls { get; } = [];
        public Action? OnRestore { get; set; }
        public Action? BeforeSend { get; set; }
        public string? Sent { get; private set; }
        public ExternalInputTarget? CaptureTarget() => Target;
        public bool IsValidTarget(ExternalInputTarget target) => Valid;
        public bool AnyInputKeyDown() => KeysHeldChecks-- > 0;
        public void RequestActivation(ExternalInputTarget target)
        {
            Calls.Add("activate");
            if (DeniedActivations-- <= 0)
                Current = InputForeground.None;
        }
        public InputForeground Foreground(ExternalInputTarget? target)
        {
            if (Current == InputForeground.None && ActivationChecks-- == 0)
                Current = InputForeground.Target;
            return Current;
        }
        public IntPtr FocusedWindow(ExternalInputTarget target)
            => FocusChecks-- > 0 ? IntPtr.Zero : Focus;
        public void RestoreFocus(ExternalInputTarget target)
        {
            Assert.Equal(Target, target);
            Calls.Add("focus");
            OnRestore?.Invoke();
        }
        public bool Send(ExternalInputTarget target, string text, Func<bool> ready)
        {
            BeforeSend?.Invoke();
            if (!ready())
                return false;
            Assert.Equal(Target, target);
            Calls.Add("send");
            Sent = text;
            return SendResult;
        }
    }

    [Fact]
    public async Task ReleasedKeysAndDelayedActivationWaitForOriginalFocusBeforeUnicodeInput()
    {
        var platform = new Platform { KeysHeldChecks = 2, ActivationChecks = 2, FocusChecks = 2 };
        var service = new EmojiTextInputService(platform);
        Assert.Equal(Target, service.CaptureTarget());
        const string sequence = "👩🏽‍💻❤️🇨🇳";
        Assert.Equal(EmojiInputResult.Inserted, await service.InsertAsync(Target, sequence, CancellationToken.None));
        Assert.Equal(new[] { "activate", "send" }, platform.Calls);
        Assert.Equal(sequence, platform.Sent);
    }

    [Fact]
    public async Task ApparentlyStuckImeAndMediaKeysDoNotBlockInsertion()
    {
        var stuck = new HashSet<int> { 0x14, 0x15, 0x90, 0x91, 0xAD, 0xB3, 0xE5, 0xE7, 0xFF };
        Assert.False(WindowsEmojiInputPlatform.IsBlockingKeyDown("Enter", stuck.Contains));
        var platform = new Platform { Current = InputForeground.Target };
        Assert.Equal(EmojiInputResult.Inserted, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Equal("send", Assert.Single(platform.Calls));
    }

    [Theory]
    [InlineData("Enter", 0x0d)]
    [InlineData("Space", 0x20)]
    [InlineData("F10", 0x79)]
    [InlineData("XButton2", 0x06)]
    [InlineData(".", 0xbe)]
    [InlineData("D", 0x44)]
    [InlineData(null, 0x01)]
    [InlineData(null, 0x10)]
    [InlineData(null, 0x11)]
    [InlineData(null, 0x12)]
    [InlineData(null, 0x5b)]
    [InlineData(null, 0x5c)]
    public void WaitsForActualTriggerButtonsAndModifiers(string? binding, int key)
        => Assert.True(WindowsEmojiInputPlatform.IsBlockingKeyDown(binding, k => k == key));

    [Fact]
    public async Task RetriesTransientActivationDenialOnlyWhilePanelOwnsForeground()
    {
        var platform = new Platform { DeniedActivations = 1 };
        var result = await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None);
        Assert.Equal(EmojiInputResult.Inserted, result);
        Assert.Equal(new[] { "activate", "activate", "send" }, platform.Calls);
    }

    [Fact]
    public async Task HeldGestureDoesNotTransferFocusOrSend()
    {
        var platform = new Platform { KeysHeldChecks = int.MaxValue };
        var result = await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None);
        Assert.Equal(EmojiInputResult.KeysHeld, result);
        Assert.Empty(platform.Calls);
    }

    [Fact]
    public async Task MissingOrDestroyedTargetDoesNotActivateOrSend()
    {
        var platform = new Platform { Valid = false };
        var service = new EmojiTextInputService(platform);
        Assert.Equal(EmojiInputResult.TargetUnavailable, await service.InsertAsync(null, "👍", CancellationToken.None));
        Assert.Equal(EmojiInputResult.TargetUnavailable, await service.InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Empty(platform.Calls);
    }

    [Fact]
    public async Task FailedFocusRestorationDoesNotReportSuccessfulInput()
    {
        var platform = new Platform { Focus = IntPtr.Zero };
        Assert.Equal(EmojiInputResult.FocusLost, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Equal(new[] { "activate", "focus" }, platform.Calls);
        Assert.Null(platform.Sent);
    }

    [Fact]
    public async Task DelayedFocusRestorationIsRechecked()
    {
        var platform = new Platform { Focus = IntPtr.Zero };
        platform.OnRestore = () => platform.Focus = Target.FocusedWindow;
        Assert.Equal(EmojiInputResult.Inserted, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Equal(new[] { "activate", "focus", "send" }, platform.Calls);
    }

    [Fact]
    public async Task LostForegroundDuringFocusRestorationDoesNotSendToAnotherApp()
    {
        var platform = new Platform { Focus = IntPtr.Zero };
        platform.OnRestore = () => platform.Current = InputForeground.Other;
        var service = new EmojiTextInputService(platform);
        Assert.Equal(EmojiInputResult.FocusLost, await service.InsertAsync(Target, "👍", CancellationToken.None));
        Assert.False(service.CanRestorePanel(Target));
        Assert.Null(platform.Sent);
    }

    [Fact]
    public async Task SwitchingAppsBeforeActivationDoesNotStealFocus()
    {
        var platform = new Platform { Current = InputForeground.Other };
        Assert.Equal(EmojiInputResult.FocusLost, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Empty(platform.Calls);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("window")]
    [InlineData("pid")]
    [InlineData("modifier")]
    public async Task LastMomentChangePreventsSubmission(string change)
    {
        var platform = new Platform();
        platform.BeforeSend = () =>
        {
            switch (change)
            {
                case "focus": platform.Focus = new(44); break;
                case "window": platform.Current = InputForeground.Other; break;
                case "pid": platform.Valid = false; break;
                case "modifier": platform.KeysHeldChecks = 1; break;
            }
        };
        Assert.Equal(EmojiInputResult.Rejected, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Null(platform.Sent);
    }

    [Fact]
    public async Task UnknownOriginalFocusRequiresStableEditorInOriginalWindow()
    {
        var platform = new Platform { FocusChecks = 1 };
        Assert.Equal(EmojiInputResult.Inserted, await new EmojiTextInputService(platform).InsertAsync(
            Target with { FocusedWindow = IntPtr.Zero }, "👍", CancellationToken.None));
        Assert.Equal("👍", platform.Sent);
    }

    [Fact]
    public async Task PartialSubmissionIsNeverRetried()
    {
        var platform = new Platform { SendResult = false };
        Assert.Equal(EmojiInputResult.Rejected, await new EmojiTextInputService(platform).InsertAsync(Target, "👍", CancellationToken.None));
        Assert.Single(platform.Calls, call => call == "send");
    }

    [Fact]
    public async Task CancellationWhileWaitingForReleaseDoesNotActivateOrSend()
    {
        using var cancellation = new CancellationTokenSource();
        var platform = new Platform { KeysHeldChecks = int.MaxValue };
        var insertion = new EmojiTextInputService(platform).InsertAsync(Target, "👍", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => insertion);
        Assert.Empty(platform.Calls);
    }
}
