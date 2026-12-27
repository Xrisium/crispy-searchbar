using CrispySearchbar.Core.Dictionary;
using Xunit;

namespace CrispySearchbar.Core.Tests;

public class CompactDictionaryTests
{
    private static EcdictEntry Word(string key) => new(key, null, [key], null);

    [Fact]
    public void DecodedRecordsRetainPageBoundariesOrderAndSource()
    {
        var text = new string('字', 5000);
        var entries = Enumerable.Range(0, 4097).Select(i => new EcdictEntry($"key{i}",
            i % 2 == 0 ? null : "ʒ", [i.ToString(), i == 2047 ? text : "文"], i % 2 == 0 ? "" : "0:key")
            { Source = $"book{i % 3}" }).ToArray();
        var index = EcdictIndex.Build(entries);
        foreach (int i in new[] { 0, 2047, 2048, 2049, 4095, 4096 })
        {
            var item = index.Entries[i];
            Assert.Equal(entries[i].Source, item.Source);
            Assert.Equal(entries[i].Senses, item.Senses);
            Assert.Equal(entries[i].Phonetic, item.Phonetic);
            Assert.Equal(entries[i].Exchange, item.Exchange);
            Assert.Equal(item.Word, index.Search(item.Word)[0].Word);
        }
    }

    [Fact]
    public void SubstringMatchesCrossScanChunksButNeverWordBoundaries()
    {
        var index = EcdictIndex.Build([Word(new string('a', 65535) + "find"), Word("next")]);
        Assert.Single(index.Search("find"));
        Assert.Empty(index.Search("dnext"));
        Assert.Empty(index.Search("find", 12, default, includeSubstrings: false));
    }

    [Fact]
    public void ExactPrefixAndSubstringResultsRetainPriorityAndDuplicates()
    {
        var index = EcdictIndex.Build(new[] { "inkwell", "pink", "INK", "ink", "inker", "mink" }.Select(Word));
        Assert.Equal(new[] { "INK", "ink", "inkwell", "inker", "pink", "mink" },
            index.Search("ink!").Select(entry => entry.Word));
        var chinese = CedictIndex.Build([
            new("結果", "结果", "1", ["a"]), new("水果", "水果", "2", ["b"]),
            new("果", "果", "3", ["c"]), new("果樹", "果树", "4", ["d"])]);
        Assert.Equal(new[] { "果", "果树", "结果", "水果" }, chinese.Search("果").Select(x => x.Simplified));
        Assert.Equal(new[] { "果", "果树" }, chinese.Search("果", 12, default, false).Select(x => x.Simplified));
    }

    [Theory]
    [InlineData("aple")]
    [InlineData("apppe")]
    [InlineData("appel")]
    [InlineData("appple")]
    public void CorrectionsAreExplicitAndBounded(string typo)
    {
        var index = EcdictIndex.Build([Word("apple")]);
        Assert.Equal("apple", Assert.Single(index.Suggest(typo)).Word);
        Assert.Empty(index.Search(typo));
        Assert.Empty(index.Suggest("app"));
        Assert.Empty(index.Suggest("a phrase"));
    }

    [Fact]
    public void CancelledSearchStopsBeforeProducingResults()
    {
        var stop = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => EcdictIndex.Empty.Search("abc", 12, stop));
        Assert.Throws<OperationCanceledException>(() => EcdictIndex.Empty.Suggest("aple", 2, stop));
        Assert.Throws<OperationCanceledException>(() => CedictIndex.Empty.Search("中文", 12, stop));
    }

    [Fact]
    public void SplitPhysicalAndLiteralLineBreaksOnlyInEcdictDefinitions()
    {
        const string csv = "word,translation\nhello,\"a\\r\\nb\\nc\nd\"";
        var row = Assert.Single(DictionaryCsvParser.Parse(new StringReader(csv), "CC", "EC"));
        Assert.Equal(new[] { "a", "b", "c", "d" }, row.Definitions);
        Assert.Equal(row.Definitions, Assert.Single(EcdictParser.ParseText(csv)).Senses);
        const string lines = "果 果 [guo] /fruit/\nword\tone\\ntwo\n樹 树 [shu] /tree/\nword\tthree\n";
        var items = DictionaryLineParser.Parse(new StringReader(lines), "CC", "book");
        Assert.Equal(new[] { "果", "word", "树" }, items.Select(x => x.Headword));
        Assert.Equal(new[] { @"one\ntwo", "three" }, items[1].Definitions);
    }
}
