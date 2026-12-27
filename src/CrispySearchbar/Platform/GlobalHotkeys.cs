using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;

namespace CrispySearchbar.Platform;

/// <summary>只注册已启用模式的直达键，区分已保存的配置和实际生效的键位。</summary>
internal sealed class GlobalHotkeys(
    Func<ShortcutAction, IGlobalHotkeyService> createService,
    Action<ShortcutAction, ShortcutBinding> onPressed) : IDisposable
{
    private readonly Dictionary<ShortcutAction, IGlobalHotkeyService> _services = [];
    private readonly Dictionary<ShortcutAction, (ShortcutBinding Binding, string Message)> _failures = [];

    public ShortcutBinding? ActiveToggle => _services.GetValueOrDefault(ShortcutAction.ToggleVisibility)?.CurrentBinding;
    public ShortcutAction? FirstFailure => _failures.Count == 0 ? null : _failures.Keys.First();
    public string Warning => _failures.Count == 0 ? "" : _failures.Values.First().Message;

    public bool IsRegistered(string candidate)
        => ShortcutParser.TryParse(candidate, out var key)
            && _services.Values.Any(service => service.CurrentBinding == key);

    public string? GetWarning(ShortcutAction action, string candidate)
        => _failures.TryGetValue(action, out var failure)
            && ShortcutParser.TryParse(candidate, out var key) && key == failure.Binding
                ? failure.Message : null;

    public void Apply(ShortcutCatalog shortcuts, IReadOnlyList<SearchMode> modes, AppStrings strings)
    {
        _failures.Clear();
        var requested = new Dictionary<ShortcutAction, ShortcutBinding>();
        foreach (var action in Enum.GetValues<ShortcutAction>())
        {
            if (!ShortcutDefaults.IsGlobal(action) || !shortcuts.TryGetBinding(action, out var key))
                continue;
            if (ShortcutDefaults.GetModeKey(action) is { } mode && !modes.Any(m => m.Key == mode))
                continue;
            requested[action] = key;
        }

        // 先释放已取消或分配给其他动作的键，允许在一次保存中交换两个键位。
        foreach (var (action, service) in _services.ToArray())
        {
            if (requested.ContainsKey(action) && !(service.CurrentBinding is { } previous
                    && shortcuts.FindAction(previous) is { } owner && owner != action))
                continue;
            service.Dispose();
            _services.Remove(action);
        }

        foreach (var (action, key) in requested)
        {
            if (!_services.TryGetValue(action, out var service))
            {
                service = createService(action);
                service.Pressed += () =>
                {
                    if (service.CurrentBinding is { } active && _services.GetValueOrDefault(action) == service)
                        onPressed(action, active);
                };
                _services.Add(action, service);
            }
            if (!service.TryApply(key))
            {
                var message = service.CurrentBinding is { } active
                    ? string.Format(strings.HotkeyUsingPrevious, key.ToDisplayString(), active.ToDisplayString())
                    : string.Format(strings.HotkeyUnavailable, key.ToDisplayString());
                _failures[action] = (key, message);
            }
        }
    }

    public void Dispose()
    {
        foreach (var service in _services.Values)
            service.Dispose();
        _services.Clear();
        _failures.Clear();
    }
}
