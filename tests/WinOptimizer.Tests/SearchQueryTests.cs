using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class SearchQueryTests
{
    private sealed record Row(string Name, string Publisher, double Cpu, double Memory) : ISearchable
    {
        public IEnumerable<string?> Texts => [Name, Publisher, @"C:\Program Files\" + Name];
        public string? Text(string field) => field switch { "name" => Name, "publisher" => Publisher, _ => null };
        public double? Number(string field) => field switch { "cpu" => Cpu, "mem" => Memory, _ => null };
    }

    private static readonly Row Editor = new("Éditeur de texte", "Contoso", 12.5, 300 * 1024 * 1024);
    private static readonly Row Player = new("Player", "Fabrikam", 0.5, 2.0 * 1024 * 1024 * 1024);

    [Theory]
    [InlineData("", true, true)]
    [InlineData("editeur", true, false)] // Accents and case are ignored.
    [InlineData("publisher:fabrikam", false, true)]
    [InlineData("cpu>5", true, false)]
    [InlineData("cpu<=0.5", false, true)]
    [InlineData("mem>1gb", false, true)]
    [InlineData("mem<=300MB", true, false)]
    [InlineData("-contoso", false, true)]
    [InlineData("\"de texte\" contoso", true, false)]
    [InlineData("-\"de texte\"", false, true)]
    [InlineData(@"C:\Program", true, true)] // An unknown field is a plain word.
    [InlineData("player cpu>5", false, false)] // Every word must match.
    [InlineData("nope:x", false, false)]
    public void A_search_matches_words_fields_and_numbers(string query, bool editor, bool player)
    {
        var parsed = SearchQuery.Parse(query);

        Assert.Equal((editor, player), (parsed.Matches(Editor), parsed.Matches(Player)));
    }

    [Theory]
    [InlineData("12", 12.0)]
    [InlineData("1,5gb", 1.5 * 1024 * 1024 * 1024)]
    [InlineData("2 KB", 2048.0)]
    [InlineData("5%", 5.0)]
    [InlineData("lots", null)]
    public void Numbers_accept_units(string text, double? expected) => Assert.Equal(expected, SearchQuery.ParseNumber(text));

    [Fact]
    public void Only_number_comparisons_need_a_live_list_filtered_again()
    {
        Assert.True(SearchQuery.Parse("chrome cpu>1").HasNumbers);
        Assert.False(SearchQuery.Parse("chrome pid:12").HasNumbers);
        Assert.True(SearchQuery.Parse("  ").IsEmpty);
    }
}
