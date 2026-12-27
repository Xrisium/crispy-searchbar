using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Dictionary;
using CrispySearchbar.Platform;
using CrispySearchbar.ViewModels;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

public sealed class GlobalHotkeyTests
{
    private static readonly AppStrings Strings = TranslationCatalog.Default.Resolve("zh-Hans");

    private sealed class Registration(HashSet<string> taken) : IGlobalHotkeyService
    {
        public event Action? Pressed;
        public bool IsRegistered => CurrentBinding is not null;
        public ShortcutBinding? CurrentBinding { get; private set; }
        public bool TryStart(ShortcutBinding binding) => TryApply(binding);
        public bool TryApply(ShortcutBinding? binding)
        {
            if (CurrentBinding == binding)
                return true;
            if (binding is not null && !taken.Add(binding.ToStorageString()))
                return false;
            if (CurrentBinding is not null)
                taken.Remove(CurrentBinding.ToStorageString());
            CurrentBinding = binding;
            return true;
        }
        public void Fire() => Pressed?.Invoke();
        public void Dispose() => TryApply(null);
    }

    [Fact]
    public void Conflict_ReportsActualBindingAndRecoversAfterResave()
    {
        var taken = new HashSet<string> { "Alt+Space", "Ctrl+Alt+K" };
        using var hotkeys = new GlobalHotkeys(_ => new Registration(taken), (_, _) => { });
        var settings = new AppSettings();
        void Apply() => hotkeys.Apply(ShortcutCatalog.Create(settings), SearchModeCatalog.Create(settings, Strings), Strings);
        Apply();
        Assert.Null(hotkeys.ActiveToggle);
        Assert.Equal(ShortcutAction.ToggleVisibility, hotkeys.FirstFailure);
        Assert.Contains("Alt+Space", hotkeys.Warning);
        taken.Remove("Alt+Space");
        Apply();
        Assert.Empty(hotkeys.Warning);
        settings.ToggleVisibilityShortcut = "Ctrl+Alt+K";
        Apply();
        Assert.True(hotkeys.IsRegistered("Alt+Space"));
        Assert.Equal("Alt+Space", hotkeys.ActiveToggle?.ToDisplayString());
        Assert.Contains("Ctrl+Alt+K", hotkeys.Warning);
        Assert.Contains("Alt+Space", hotkeys.Warning);
        var editor = new SettingsWindowViewModel(settings, Strings, "settings.json", hotkeyWarning: hotkeys.GetWarning);
        var field = editor.Sections.SelectMany(s => s.Fields).OfType<ShortcutSettingFieldViewModel>()
            .Single(f => f.Action == ShortcutAction.ToggleVisibility);
        Assert.Equal(hotkeys.Warning, field.Warning);
        field.ResetToDefault();
        editor.RevalidateShortcuts();
        Assert.False(field.HasWarning);
        taken.Remove("Ctrl+Alt+K");
        Apply();
        Assert.Empty(hotkeys.Warning);
        Assert.Equal("Ctrl+Alt+K", hotkeys.ActiveToggle?.ToDisplayString());
        Assert.False(hotkeys.IsRegistered("Alt+Space"));
    }

    [Fact]
    public void DirectModes_ReleaseDisabledBindingsAndAllowSwaps()
    {
        var taken = new HashSet<string>();
        var registrations = new Dictionary<ShortcutAction, Registration>();
        ShortcutAction? last = null;
        using var hotkeys = new GlobalHotkeys(a => registrations[a] = new Registration(taken), (a, _) => last = a);
        var settings = new AppSettings();
        void Apply() => hotkeys.Apply(ShortcutCatalog.Create(settings), SearchModeCatalog.Create(settings, Strings), Strings);
        Apply();
        Assert.Equal(2, registrations.Count);
        settings.ShowDictionaryShortcut = "Ctrl+Alt+D";
        Apply();
        var old = registrations[ShortcutAction.ShowDictionary];
        old.Fire();
        Assert.Equal(ShortcutAction.ShowDictionary, last);
        settings.ToggleVisibilityShortcut = "Ctrl+Alt+D";
        settings.ShowDictionaryShortcut = "Alt+Space";
        Apply();
        Assert.Empty(hotkeys.Warning);
        Assert.Equal("Ctrl+Alt+D", hotkeys.ActiveToggle?.ToDisplayString());
        settings.ModePreferences.Single(p => p.Key == ModePreferenceDefaults.Dictionary).Enabled = false;
        settings.ShowEmojiShortcut = "";
        Apply();
        Assert.Equal("Ctrl+Alt+D", Assert.Single(taken));
        last = null;
        old.Fire();
        Assert.Null(last);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemporaryEmoji_RestoresModeWithoutStartingHiddenLookup(bool clear)
    {
        var lookups = 0;
        var model = new MainWindowViewModel(Strings, SearchModeCatalog.Create(new(), Strings), _ => { },
            clearQueryOnHide: clear, loadDictionary: () =>
            {
                lookups++;
                return Task.FromResult(DictionaryLoadResult.MissingAll("missing"));
            });
        Assert.True(model.SelectMode(ModePreferenceDefaults.Dictionary));
        model.Query = "apple";
        Assert.True(model.SelectTemporaryEmojiMode());
        model.OnWindowShown();
        Assert.Empty(model.Query);
        model.Query = "smile";
        model.OnWindowHidden();
        Assert.True(model.IsDictionaryMode);
        Assert.Equal(clear ? "" : "apple", model.Query);
        Assert.Equal(0, lookups);
        model.OnWindowShown();
        Assert.Equal(clear ? 0 : 1, lookups);
    }

    [Fact]
    public void ExplicitModeSelection_TakesPrecedenceOverTemporaryEmoji()
    {
        var model = new MainWindowViewModel(Strings, SearchModeCatalog.Create(new(), Strings), _ => { });
        model.OnWindowShown();
        Assert.True(model.SelectTemporaryEmojiMode());
        Assert.True(model.SelectMode(ModePreferenceDefaults.Wikipedia));
        model.OnWindowHidden();
        Assert.Equal(ModePreferenceDefaults.Wikipedia, model.CurrentMode.Key);
        Assert.True(model.SelectMode(ModePreferenceDefaults.Emoji));
        model.OnWindowShown();
        model.OnWindowHidden();
        Assert.True(model.IsEmojiMode);
    }

    [AvaloniaFact]
    public async Task RebindEntry_NavigatesToActionAndCapturesAnAlreadyRegisteredKey()
    {
        TestStyles.Ensure();
        var directory = Directory.CreateTempSubdirectory("crispy-rebind-");
        var window = new SettingsWindow(null, null, configurationDirectory: directory.FullName);
        try
        {
            window.Show();
            var scroll = window.FindControl<ScrollViewer>("PageScrollViewer")!;
            scroll.Transitions = null;
            window.ShowShortcut(ShortcutAction.ShowDictionary);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var button = window.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("shortcutCaptureButton") &&
                b.DataContext is ShortcutSettingFieldViewModel { Action: ShortcutAction.ShowDictionary });
            Assert.InRange(button.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.TryCaptureGlobalShortcut(new(ShortcutModifiers.Alt, "Space")));
            var field = Assert.IsType<ShortcutSettingFieldViewModel>(button.DataContext);
            Assert.Equal("Alt+Space", field.Value);
            Assert.True(field.HasError);
        }
        finally
        {
            window.Close();
            directory.Delete(recursive: true);
        }
    }
}
