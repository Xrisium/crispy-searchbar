using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Platform;
using CrispySearchbar.ViewModels;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

public sealed class ModeSwitchInteractionTests
{
    [AvaloniaFact]
    public void ShiftReversesThePressEvenWhenReleasedBeforeTab()
    {
        using var f = new Fixture();
        f.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "");
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        Assert.Equal(ModePreferenceDefaults.AskAi, f.Main.CurrentMode.Key);

        f.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        f.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "");
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "");
        Assert.Equal(ModePreferenceDefaults.WebSearch, f.Main.CurrentMode.Key);
        Assert.True(f.Input.IsFocused);
        Assert.Equal("two words", f.Main.Query);
    }

    [AvaloniaFact]
    public async Task ShiftWithAReboundKeyStillAllowsNavigatingAndCancellingTheWheel()
    {
        using var f = new Fixture(new AppSettings { CycleModeShortcut = "F8" });
        f.Window.KeyPress(Key.F8, RawInputModifiers.Shift, PhysicalKey.F8, "");
        await f.WaitForWheel();
        f.Window.KeyPress(Key.Up, RawInputModifiers.Shift, PhysicalKey.ArrowUp, "");
        Assert.Equal(2, f.Main.ModeWheelSelectedIndex);
        f.Window.KeyPress(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, "");
        f.Window.KeyRelease(Key.F8, RawInputModifiers.Shift, PhysicalKey.F8, "");
        Assert.False(f.Capture.IsActive);
        Assert.Equal(ModePreferenceDefaults.WebSearch, f.Main.CurrentMode.Key);
    }

    [AvaloniaFact]
    public async Task ExplicitShiftBindingTakesPrecedenceAndReopeningDiscardsPendingSwitch()
    {
        using var f = new Fixture(new AppSettings { SelectNextShortcut = "Shift+Tab" });
        await f.Click(f.Button);
        f.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "");
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        Assert.Equal(1, f.Main.ModeWheelSelectedIndex);
        f.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");

        f.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        await f.WaitForWheel();
        f.Capture.Scroll(-120);
        f.Window.ShowFromTray();
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        Assert.False(f.Capture.IsActive);
        Assert.Equal(ModePreferenceDefaults.WebSearch, f.Main.CurrentMode.Key);
    }

    [AvaloniaFact]
    public async Task HoldingModeKeyCommitsOnceOrCancelsAndReleasesWheelCapture()
    {
        using var f = new Fixture();
        f.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        await f.WaitForWheel();
        f.Capture.Scroll(-120);
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "");
        Assert.Equal(ModePreferenceDefaults.Wikipedia, f.Main.CurrentMode.Key);
        Assert.False(f.Capture.IsActive);

        f.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        await f.WaitForWheel();
        f.Capture.Scroll(-120);
        f.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        f.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "");
        Assert.Equal(ModePreferenceDefaults.Wikipedia, f.Main.CurrentMode.Key);
        Assert.False(f.Capture.IsActive);
        Assert.True(f.Window.IsVisible);
    }

    [AvaloniaFact]
    public async Task ModeButtonSupportsKeyboardClickAndDismissalWithoutLosingInput()
    {
        using var f = new Fixture();
        await f.Click(f.Button);
        Assert.True(f.Capture.IsActive);
        f.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, "");
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        Assert.Equal(ModePreferenceDefaults.Wikipedia, f.Main.CurrentMode.Key);
        Assert.False(f.Capture.IsActive);

        await f.Click(f.Button);
        await f.Click(f.Button);
        Assert.False(f.Main.IsModeWheelOpen);
        await f.Click(f.Button);
        await f.Click(f.Input);
        Assert.False(f.Main.IsModeWheelOpen);
        Assert.True(f.Input.IsFocused);

        await f.Click(f.Button);
        var list = f.Window.FindControl<ListBox>("ModeWheelList")!;
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(2));
        await f.Click(row);
        Assert.Equal(ModePreferenceDefaults.AskAi, f.Main.CurrentMode.Key);
        Assert.False(f.Capture.IsActive);
        Assert.True(f.Input.IsFocused);
        Assert.Equal("two words", f.Main.Query);
    }

    [AvaloniaTheory]
    [InlineData(MouseButton.XButton1)]
    [InlineData(MouseButton.XButton2)]
    public async Task MouseSideButtonsSupportBothTapAndHold(MouseButton button)
    {
        using var f = new Fixture(new AppSettings { CycleModeShortcut = button.ToString() });
        var point = f.Center(f.Input);
        f.Window.MouseDown(point, button);
        f.Window.MouseUp(point, button);
        Assert.Equal(ModePreferenceDefaults.Wikipedia, f.Main.CurrentMode.Key);

        f.Window.MouseDown(point, button);
        await f.WaitForWheel();
        f.Capture.Scroll(-120);
        f.Window.MouseUp(point, button);
        Assert.Equal(ModePreferenceDefaults.AskAi, f.Main.CurrentMode.Key);
        Assert.False(f.Capture.IsActive);
    }

    private sealed class WheelCapture : IGlobalMouseWheelService
    {
        public event Action<int>? WheelDelta;
        public bool IsActive { get; private set; }
        public bool TryStart() => IsActive = true;
        public void Stop() => IsActive = false;
        public void Dispose() => Stop();
        public void Scroll(int delta) => WheelDelta?.Invoke(delta);
    }

    private sealed class Fixture : IDisposable
    {
        public MainWindow Window { get; }
        public MainWindowViewModel Main { get; }
        public WheelCapture Capture { get; } = new();
        public Button Button => Window.FindControl<Button>("ModeButton")!;
        public TextBox Input => Window.FindControl<TextBox>("QueryBox")!;

        public Fixture(AppSettings? settings = null)
        {
            TestStyles.Ensure();
            var strings = TranslationCatalog.Default.Resolve("en");
            Main = new MainWindowViewModel(strings,
                [SearchMode.WebSearch(strings.WebSearchMode, "https://example.com"),
                 SearchMode.Wikipedia(strings.WikipediaMode, "https://example.com"),
                 SearchMode.AskAi(strings.AskAiMode, "https://example.com")],
                _ => Assert.Fail("Choosing a mode must not execute it.")) { Query = "two words" };
            // Headless 平台把 Popup 放在窗口内，给鼠标点击留足空间。
            Window = new MainWindow { DataContext = Main, Height = 500 };
            Window.AttachModeWheelCapture(Capture);
            Window.ApplyConfiguration(ShortcutCatalog.Create(settings ?? new AppSettings()), true, ScreenOffset.Default);
            Window.ShowFromTray();
            Window.UpdateLayout();
        }

        public Point Center(Control control)
            => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;

        public async Task Click(Control control)
        {
            var point = Center(control);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            Window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        public async Task WaitForWheel()
        {
            for (var i = 0; i < 200 && !Main.IsModeWheelOpen; i++)
                await Task.Delay(10);
            Assert.True(Main.IsModeWheelOpen);
            Assert.True(Capture.IsActive);
        }

        public void Dispose()
        {
            Window.AllowClose();
            Window.Close();
            Capture.Dispose();
        }
    }
}
