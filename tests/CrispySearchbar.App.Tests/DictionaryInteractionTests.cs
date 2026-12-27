using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.History;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Dictionary;
using CrispySearchbar.ViewModels;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

public sealed class DictionaryInteractionTests
{
    private static readonly DictionaryLoadResult Index = new(
        CedictIndex.Build([new DictionaryEntry("蘋果", "苹果", "píng guǒ", ["apple"])]), null,
        EcdictIndex.Build([
            new EcdictEntry("apple", null, ["苹果"], "s:apples"),
            new EcdictEntry("applet", null, ["小程序"], null),
            new EcdictEntry("pineapple", null, ["菠萝"], null),
            new EcdictEntry("working", null, ["工作", "运转"], "0:work/1:i/bad/0:work/s:workings"),
            new EcdictEntry("work", null, ["劳动"], null),
        ]), null);

    private static MainWindowViewModel Create(Func<DictionaryQueryDirection, Task<DictionaryLoadResult>>? load = null,
        DictionaryNotebook? notebook = null, string language = "zh-Hans")
    {
        var strings = TranslationCatalog.Default.Resolve(language);
        return new MainWindowViewModel(strings,
            [SearchMode.Dictionary(strings.DictionaryMode),
                SearchMode.WebSearch(strings.WebSearchMode, "https://example.com/?q={0}")],
            _ => Assert.Fail("Offline dictionary should not open a browser."),
            clearQueryOnHide: false, loadDirection: load ?? (_ => Task.FromResult(Index)),
            dictionaryNotebook: notebook);
    }

    private static async Task WaitUntilAsync(Func<bool> ready)
    {
        for (var i = 0; i < 500 && !ready(); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(ready());
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
    }

    [AvaloniaFact]
    public async Task EnterWaitsOnceForRequestedDirectionAndEscRestoresTheSelectedRow()
    {
        TestStyles.Ensure();
        var english = new TaskCompletionSource<DictionaryLoadResult>();
        var requested = new List<DictionaryQueryDirection>();
        var model = Create(direction =>
        {
            requested.Add(direction);
            return direction == DictionaryQueryDirection.ChineseToEnglish ? Task.FromResult(Index) : english.Task;
        });
        var window = new MainWindow { DataContext = model };
        try
        {
            window.ShowFromTray();
            model.Query = "蘋果";
            await WaitUntilAsync(() => model.HasDictionaryCandidates);
            Assert.Equal(DictionaryQueryDirection.ChineseToEnglish, Assert.Single(requested));

            model.Query = "app";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            Assert.False(model.IsDictionaryDetailOpen);
            english.SetResult(Index);
            await WaitUntilAsync(() => model.IsDictionaryDetailOpen);
            Assert.Equal("apple", model.DictionaryDetailTitle);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Assert.True(window.IsVisible);
            Assert.False(model.IsDictionaryDetailOpen);
            Assert.Equal(0, model.DictionarySelectedIndex);
            await WaitUntilAsync(() => model.DictionaryCandidates.Count == 3);
            model.MoveDictionarySelection(1);
            model.OpenSelectedDictionaryEntry();
            Assert.Equal("applet", model.DictionaryDetailTitle);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Assert.Equal(1, model.DictionarySelectedIndex);
            Assert.Equal("app", model.Query);
            Assert.Equal(2, requested.Count);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.AllowClose();
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("hide")]
    [InlineData("mode")]
    [InlineData("reload")]
    public async Task PendingEnterNeverCommitsAnotherSearch(string change)
    {
        var loading = new TaskCompletionSource<DictionaryLoadResult>();
        var model = Create(_ => loading.Task);
        model.OnWindowShown();
        model.Query = "apple";
        model.ExecuteCurrent();
        switch (change)
        {
            case "edit": model.Query = "work"; break;
            case "hide": model.OnWindowHidden(); model.OnWindowShown(); break;
            case "mode": model.CycleMode(); model.CycleMode(); break;
            case "reload": model.ReloadDictionarySource(_ => Task.FromResult(Index)); break;
        }
        loading.SetResult(Index);
        await WaitUntilAsync(() => model.HasDictionaryCandidates);
        Assert.False(model.IsDictionaryDetailOpen);
        Assert.Equal(change == "edit" ? "work" : "apple", model.DictionaryCandidates[0].DetailTitle);
    }

    [AvaloniaTheory]
    [InlineData("en", false, "Base form")]
    [InlineData("zh-Hans", true, "原形")]
    public async Task WordLinksAreExplicitAndDefinitionsCanBeCopied(string language, bool dark, string baseForm)
    {
        TestStyles.Ensure();
        var model = Create(language: language);
        var window = new MainWindow { DataContext = model, Height = 600,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.ShowFromTray();
            model.Query = "aple";
            await WaitUntilAsync(() => model.HasDictionarySuggestions);
            Assert.Equal("aple", model.Query);
            Assert.Contains("apple", model.DictionarySuggestions);
            ClickWord(window, "apple");
            await WaitUntilAsync(() => model.DictionaryDetailTitle == "apple");

            model.Query = "working";
            model.ExecuteCurrent();
            await WaitUntilAsync(() => model.DictionaryDetailTitle == "working");
            Assert.Equal([new DictionaryWordForm(baseForm, "work"),
                new DictionaryWordForm(model.DictionaryTexts.Forms["s"], "workings")], model.DictionaryForms);
            var definition = window.FindControl<SelectableTextBlock>("DictionaryDefinition")!;
            Assert.True(definition.IsEffectivelyVisible);
            definition.SelectionStart = 2;
            definition.SelectionEnd = 4;
            Assert.Equal("工作", definition.SelectedText);
            definition.Copy();
            Assert.Equal("工作", await window.Clipboard!.TryGetTextAsync());
            ClickWord(window, "work");
            await WaitUntilAsync(() => model.DictionaryDetailTitle == "work");
            Assert.Equal("work", model.Query);
        }
        finally
        {
            window.AllowClose();
            window.Close();
        }
    }

    private static void ClickWord(MainWindow window, string word)
    {
        window.UpdateLayout();
        var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && button.Tag as string == word);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task HistoryIsOptInAndClearingHistoryPreservesExplicitFavorites()
    {
        var folder = Directory.CreateTempSubdirectory("crispy-dictionary-");
        var notebook = new DictionaryNotebook(folder.FullName);
        try
        {
            Assert.False(new AppSettings().RememberDictionaryHistory);
            var model = Create(notebook: notebook);
            model.OnWindowShown();
            model.Query = "apple";
            model.ExecuteCurrent();
            await WaitUntilAsync(() => model.IsDictionaryDetailOpen);
            Assert.Empty(notebook.History);
            Assert.Empty(folder.GetFiles());
            model.ToggleDictionaryFavorite();
            model.Query = "";
            Assert.Equal("apple", Assert.Single(model.DictionaryCandidates).HeadwordLine);
            var strings = TranslationCatalog.Default.Resolve("zh-Hans");
            model.ApplyConfiguration(strings, model.Modes, false, rememberDictionaryHistory: true);
            model.Query = "working";
            model.ExecuteCurrent();
            await WaitUntilAsync(() => model.IsDictionaryDetailOpen);
            model.Query = "";
            Assert.True(model.CanClearDictionaryHistory);
            Assert.Equal(["apple", "working"], model.DictionaryCandidates.Select(item => item.HeadwordLine));
            model.ClearDictionaryHistory();
            Assert.False(model.CanClearDictionaryHistory);
            Assert.Equal("apple", Assert.Single(model.DictionaryCandidates).HeadwordLine);
            model.ExecuteCurrent();
            await WaitUntilAsync(() => model.IsDictionaryDetailOpen);
            Assert.Equal("apple", Assert.Single(notebook.History));
            model.ApplyConfiguration(strings, model.Modes, false, rememberDictionaryHistory: false);
            Assert.True(await notebook.PendingWrite);
            var reloaded = new DictionaryNotebook(folder.FullName);
            Assert.Empty(reloaded.History);
            Assert.Equal("apple", Assert.Single(reloaded.Favorites));
        }
        finally
        {
            await notebook.PendingWrite;
            folder.Delete(true);
        }
    }
}
