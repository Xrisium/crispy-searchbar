namespace CrispySearchbar.Core.Configuration;

/// <summary>快捷键默认值、属性名与操作的一一对应关系。</summary>
public static class ShortcutDefaults
{
    public static string? GetModeKey(ShortcutAction action) => action switch
    {
        ShortcutAction.ShowWebSearch => ModePreferenceDefaults.WebSearch,
        ShortcutAction.ShowWikipedia => ModePreferenceDefaults.Wikipedia,
        ShortcutAction.ShowAskAi => ModePreferenceDefaults.AskAi,
        ShortcutAction.ShowDictionary => ModePreferenceDefaults.Dictionary,
        ShortcutAction.ShowEmoji => ModePreferenceDefaults.Emoji,
        _ => null,
    };

    public static bool IsGlobal(ShortcutAction action)
        => action == ShortcutAction.ToggleVisibility || GetModeKey(action) is not null;

    private static readonly IReadOnlyDictionary<ShortcutAction, string> PropertyNames =
        new Dictionary<ShortcutAction, string>
        {
            [ShortcutAction.ToggleVisibility] = "ToggleVisibilityShortcut",
            [ShortcutAction.ShowEmoji] = "ShowEmojiShortcut",
            [ShortcutAction.ShowWebSearch] = nameof(AppSettings.ShowWebSearchShortcut),
            [ShortcutAction.ShowWikipedia] = nameof(AppSettings.ShowWikipediaShortcut),
            [ShortcutAction.ShowAskAi] = nameof(AppSettings.ShowAskAiShortcut),
            [ShortcutAction.ShowDictionary] = nameof(AppSettings.ShowDictionaryShortcut),
            [ShortcutAction.EmojiVariants] = "EmojiVariantsShortcut",
            [ShortcutAction.CopyEmoji] = "CopyEmojiShortcut",
            [ShortcutAction.CycleMode] = "CycleModeShortcut",

            [ShortcutAction.Execute] = "ExecuteShortcut",
            [ShortcutAction.SelectPrevious] = "SelectPreviousShortcut",
            [ShortcutAction.SelectNext] = "SelectNextShortcut",
        };

    private static readonly IReadOnlyDictionary<ShortcutAction, string> Values =
        new Dictionary<ShortcutAction, string>
        {
            [ShortcutAction.ToggleVisibility] = "Alt+Space",
            [ShortcutAction.ShowEmoji] = "Win+.",
            [ShortcutAction.ShowWebSearch] = string.Empty,
            [ShortcutAction.ShowWikipedia] = string.Empty,
            [ShortcutAction.ShowAskAi] = string.Empty,
            [ShortcutAction.ShowDictionary] = string.Empty,
            [ShortcutAction.EmojiVariants] = "Alt+Down",
            [ShortcutAction.CopyEmoji] = "Ctrl+Shift+C",
            [ShortcutAction.CycleMode] = "Tab",

            [ShortcutAction.Execute] = "Enter",
            [ShortcutAction.SelectPrevious] = "Up",
            [ShortcutAction.SelectNext] = "Down",
        };

    public static string GetPropertyName(ShortcutAction action)
        => PropertyNames[action];

    public static string GetDefaultValue(ShortcutAction action)
        => Values[action];

    public static ShortcutAction? TryGetAction(string propertyName)
    {
        foreach (var pair in PropertyNames)
        {
            if (string.Equals(pair.Value, propertyName, StringComparison.Ordinal))
            {
                return pair.Key;
            }
        }

        return null;
    }

    public static string GetValue(AppSettings settings, ShortcutAction action)
        => action switch
        {
            ShortcutAction.ToggleVisibility => settings.ToggleVisibilityShortcut,
            ShortcutAction.ShowEmoji => settings.ShowEmojiShortcut,
            ShortcutAction.ShowWebSearch => settings.ShowWebSearchShortcut,
            ShortcutAction.ShowWikipedia => settings.ShowWikipediaShortcut,
            ShortcutAction.ShowAskAi => settings.ShowAskAiShortcut,
            ShortcutAction.ShowDictionary => settings.ShowDictionaryShortcut,
            ShortcutAction.EmojiVariants => settings.EmojiVariantsShortcut,
            ShortcutAction.CopyEmoji => settings.CopyEmojiShortcut,
            ShortcutAction.CycleMode => settings.CycleModeShortcut,

            ShortcutAction.Execute => settings.ExecuteShortcut,
            ShortcutAction.SelectPrevious => settings.SelectPreviousShortcut,
            ShortcutAction.SelectNext => settings.SelectNextShortcut,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

    public static void SetValue(AppSettings settings, ShortcutAction action, string value)
    {
        switch (action)
        {
            case ShortcutAction.ShowEmoji: settings.ShowEmojiShortcut = value; break;
            case ShortcutAction.ShowWebSearch: settings.ShowWebSearchShortcut = value; break;
            case ShortcutAction.ShowWikipedia: settings.ShowWikipediaShortcut = value; break;
            case ShortcutAction.ShowAskAi: settings.ShowAskAiShortcut = value; break;
            case ShortcutAction.ShowDictionary: settings.ShowDictionaryShortcut = value; break;
            case ShortcutAction.EmojiVariants: settings.EmojiVariantsShortcut = value; break;
            case ShortcutAction.CopyEmoji: settings.CopyEmojiShortcut = value; break;
            case ShortcutAction.ToggleVisibility:
                settings.ToggleVisibilityShortcut = value;
                break;
            case ShortcutAction.CycleMode:
                settings.CycleModeShortcut = value;
                break;

            case ShortcutAction.Execute:
                settings.ExecuteShortcut = value;
                break;
            case ShortcutAction.SelectPrevious:
                settings.SelectPreviousShortcut = value;
                break;
            case ShortcutAction.SelectNext:
                settings.SelectNextShortcut = value;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }
}
