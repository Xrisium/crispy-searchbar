using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Dictionary;
using Xunit;

namespace CrispySearchbar.Ui.Tests;

public class DictionaryPreloadTests
{
    [Fact]
    public async Task DisableDropsBothTasksAndPathChangeOnlyRebuildsAffectedDirection()
    {
        var dir = Directory.CreateTempSubdirectory("crispy-preload-");
        var preload = new DictionaryPreload();
        var strings = TranslationCatalog.Default.Resolve("zh-Hans");
        var zh = DictionaryQueryDirection.ChineseToEnglish;
        var en = DictionaryQueryDirection.EnglishToChinese;
        try
        {
            var settings = new AppSettings
            {
                DictionaryFilePath = Path.Combine(dir.FullName, "zh.txt"),
                EcdictFilePath = Path.Combine(dir.FullName, "en.txt"),
            };
            File.WriteAllText(settings.DictionaryFilePath, "苹果\tapple");
            File.WriteAllText(settings.EcdictFilePath, "apple\t苹果");
            preload.Apply(strings, settings, false);
            Assert.Throws<InvalidOperationException>(() => { _ = preload.Get(en); });
            preload.Apply(strings, settings, true);
            var firstChinese = preload.Get(zh);
            var firstEnglish = preload.Get(en);
            Assert.Null((await firstChinese).EcdictIndex);
            Assert.Null((await firstEnglish).CedictIndex);
            Assert.Equal("苹果", (await firstChinese).CedictIndex!.Search("苹果")[0].Simplified);
            preload.Apply(strings, settings, true);
            Assert.Same(firstChinese, preload.Get(zh));
            Assert.Same(firstEnglish, preload.Get(en));
            settings.EcdictFilePath = Path.Combine(dir.FullName, "missing.txt");
            preload.Apply(strings, settings, true);
            Assert.Same(firstChinese, preload.Get(zh));
            Assert.NotSame(firstEnglish, preload.Get(en));
            Assert.Null((await preload.Get(en)).EcdictIndex);
            preload.Apply(strings, settings, false);
            Assert.Throws<InvalidOperationException>(() => { _ = preload.Get(zh); });
            Assert.Throws<InvalidOperationException>(() => { _ = preload.Get(en); });
            preload.Apply(strings, settings, true);
            Assert.NotSame(firstChinese, preload.Get(zh));
            await Task.WhenAll(preload.Get(en), preload.Get(zh));
        }
        finally
        {
            preload.Apply(strings, new AppSettings(), false);
            dir.Delete(recursive: true);
        }
    }
}
