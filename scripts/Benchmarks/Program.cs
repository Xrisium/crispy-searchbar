using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CrispySearchbar;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.Emoji;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Dictionary;
using CrispySearchbar.Emoji;
using CrispySearchbar.ViewModels;

// An independent Release process with the actual window and Skia, but no OS hotkeys,
// user settings, browser launches or user dictionaries. Each run starts empty.
AppBuilder.Configure<App>().UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
var settings = new AppSettings();
var strings = TranslationCatalog.Default.Resolve("zh-Hans");
var modes = SearchModeCatalog.Create(settings, strings);
var dir = Path.Combine(AppContext.BaseDirectory, "empty");
var loader = new AppDictionaryResources(strings, null, null, dir, dir);
long heap = GC.GetTotalMemory(true);
var clock = Stopwatch.StartNew();
#if LEGACY
var chinese = loader.LoadAsync(default);
var english = chinese;
#else
var chinese = loader.LoadDirectionAsync(DictionaryQueryDirection.ChineseToEnglish);
var english = loader.LoadDirectionAsync(DictionaryQueryDirection.EnglishToChinese);
#endif
var cnReady = chinese.ContinueWith(_ => clock.Elapsed.TotalMilliseconds, TaskContinuationOptions.ExecuteSynchronously);
var enReady = english.ContinueWith(_ => clock.Elapsed.TotalMilliseconds, TaskContinuationOptions.ExecuteSynchronously);
var emojiLoad = Task.Run(EmojiResources.LoadIndex);
using var emoji = new EmojiModeViewModel(strings, settings, emojiLoad, new EmojiHistoryStore(dir), new EmojiImageCache());
var vm = new MainWindowViewModel(strings, modes, _ => throw new InvalidOperationException(),
#if LEGACY
    loadDictionary: () => chinese, emoji: emoji);
#else
    loadDirection: direction => direction == DictionaryQueryDirection.ChineseToEnglish ? chinese : english,
    dictionaryNotebook: new CrispySearchbar.Core.History.DictionaryNotebook(dir), emoji: emoji);
#endif
var window = new MainWindow { DataContext = vm };
var input = window.FindControl<TextBox>("QueryBox")!;
var en = english.GetAwaiter().GetResult().EcdictIndex!;
var zh = chinese.GetAwaiter().GetResult().CedictIndex!;
Console.WriteLine($"Ready zh {cnReady.Result:F1}, en {enReady.Result:F1} ms");
Console.WriteLine($"Words {en.Count}/{zh.Count}");
emojiLoad.GetAwaiter().GetResult();
Thread.Sleep(1500);
Memory("idle");

void Show()
{
    window.ShowFromTray();
    Dispatcher.UIThread.RunJobs();
    if (!input.IsFocused) throw new InvalidOperationException("Missing input focus");
}
void Hide()
{
    window.HideToTray();
    Dispatcher.UIThread.RunJobs();
}

Sample("Show to focused", Show, Hide, 100);
Show();
vm.SelectMode("dictionary");
var queries = new[] { "app", "apple", "applejack", "xyznonexistent", "苹果", "中文", "搜索" };
foreach (var q in queries)
{
    if (DictionaryQueryClassifier.ContainsCjk(q))
        Sample(q, () => zh.Search(q), () => { });
    else
        Sample(q, () => en.Search(q), () => { });
}
foreach (var q in new[] { "apple", "applejack", "苹果", "中文" })
{
    Sample("UI first " + q, () => {
        vm.Query = q;
        var timer = Stopwatch.StartNew();
        while (!vm.HasDictionaryCandidates)
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.ElapsedMilliseconds > 3000) throw new TimeoutException(q);
            Thread.Yield();
        }
    }, () => { vm.Query = ""; Dispatcher.UIThread.RunJobs(); }, 40);
}
Hide();
Memory("queried");
#if !LEGACY
Console.WriteLine($"Suggestions for aple: {string.Join(", ", en.Suggest("aple").Select(entry => entry.Word))}");
Sample("Suggest aple", () => en.Suggest("aple"), () => { });
#endif
Console.WriteLine($"Live managed delta {(GC.GetTotalMemory(true) - heap) / 1048576.0:F1} MiB");
GC.KeepAlive(vm);
window.AllowClose();
window.Close();

static void Memory(string name)
{
    using var p = Process.GetCurrentProcess();
    Console.WriteLine($"{name}: private {p.PrivateMemorySize64 / 1048576.0:F1}, working {p.WorkingSet64 / 1048576.0:F1}, peak working {p.PeakWorkingSet64 / 1048576.0:F1} MiB");
}
static void Sample(string name, Action run, Action reset, int count = 60)
{
    for (int i = 0; i < 8; i++) { run(); reset(); }
    var times = new double[count];
    var timer = new Stopwatch();
    for (int i = 0; i < count; i++)
    {
        timer.Restart();
        run();
        times[i] = timer.Elapsed.TotalMilliseconds;
        reset();
    }
    Array.Sort(times);
    Console.WriteLine($"{name}: p50 {times[count / 2 - 1]:F4}, p95 {times[(int)Math.Ceiling(count * 0.95) - 1]:F4} ms");
}
