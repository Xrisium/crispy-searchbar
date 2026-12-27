using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.Localization;

namespace CrispySearchbar.ViewModels;

/// <summary>ECDICT exchange 使用斜线分项，例如 0:work/1:i/s:workings。1 标注词性，不是词形。</summary>
public sealed record DictionaryWordForm(string Label, string Word)
{
    public static IReadOnlyList<DictionaryWordForm> Parse(EcdictEntry entry, DictionaryTexts texts)
    {
        if (string.IsNullOrWhiteSpace(entry.Exchange))
            return [];

        var forms = new List<DictionaryWordForm>();
        foreach (var item in entry.Exchange.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !texts.Forms.TryGetValue(parts[0], out var label)
                || parts[1].Length == 0 || parts[1].Equals(entry.Word, StringComparison.OrdinalIgnoreCase))
                continue;
            forms.Add(new DictionaryWordForm(label, parts[1]));
        }
        return forms.Distinct().OrderByDescending(form => form.Label == texts.Forms["0"]).ToArray();
    }
}
