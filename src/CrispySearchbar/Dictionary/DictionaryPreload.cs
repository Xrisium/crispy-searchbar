using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.Localization;

namespace CrispySearchbar.Dictionary;

/// <summary>Owned by the UI thread. Each direction warms in parallel and becomes usable
/// independently. Replacing one file never retains or rebuilds the other index.</summary>
internal sealed class DictionaryPreload
{
    private sealed class Slot : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        public string? Path { get; }
        public Task<DictionaryLoadResult> Pending { get; }

        public Slot(string? path, AppDictionaryResources loader, DictionaryQueryDirection direction)
        {
            Path = path;
            Pending = loader.LoadDirectionAsync(direction, _cancellation.Token);
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
        }
    }
    private Slot? _chinese;
    private Slot? _english;

    public void Apply(AppStrings strings, AppSettings settings, bool enabled)
    {
        if (!enabled)
        {
            _chinese?.Dispose();
            _english?.Dispose();
            _chinese = _english = null;
            return;
        }

        var chinese = Normalize(settings.DictionaryFilePath);
        var english = Normalize(settings.EcdictFilePath);
        var loader = new AppDictionaryResources(strings, chinese, english);
        if (_chinese is null || !string.Equals(_chinese.Path, chinese, StringComparison.OrdinalIgnoreCase))
        {
            _chinese?.Dispose();
            _chinese = new Slot(chinese, loader, DictionaryQueryDirection.ChineseToEnglish);
        }
        if (_english is null || !string.Equals(_english.Path, english, StringComparison.OrdinalIgnoreCase))
        {
            _english?.Dispose();
            _english = new Slot(english, loader, DictionaryQueryDirection.EnglishToChinese);
        }
    }

    public Task<DictionaryLoadResult> Get(DictionaryQueryDirection direction)
        => (direction == DictionaryQueryDirection.ChineseToEnglish ? _chinese : _english)?.Pending
           ?? throw new InvalidOperationException("Dictionary mode is disabled.");

    private static string? Normalize(string? path) => string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
}
