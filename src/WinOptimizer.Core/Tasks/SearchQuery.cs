using System.Globalization;
using System.Text.RegularExpressions;

namespace WinOptimizer.Core;

/// <summary>A row that can be searched: its fields as text, and some as numbers.</summary>
public interface ISearchable
{
    /// <summary>Every text a plain word is looked for in.</summary>
    IEnumerable<string?> Texts { get; }
    /// <summary>A named field's text; null when the row has no such field.</summary>
    string? Text(string field);
    /// <summary>A named field's number; null when the row has no such field or the value is unknown.</summary>
    double? Number(string field);
}

/// <summary>
/// Search typed by the user. Words separated by spaces must all match. A word is looked for in every field;
/// <c>field:text</c> looks in one field, <c>field&gt;10</c> (also &lt;, &gt;=, &lt;=, =) compares a number and accepts
/// kb, mb, gb and %; a leading <c>-</c> excludes; "quotes" keep spaces. Case and accents are ignored.
/// </summary>
public sealed partial class SearchQuery
{
    private abstract record Term(bool Negated)
    {
        public abstract bool Test(ISearchable item);
    }

    private sealed record Word(string Value, bool Negated) : Term(Negated)
    {
        public override bool Test(ISearchable item) => item.Texts.Any(t => Contains(t, Value));
    }

    private sealed record Field(string Name, string Value, bool Negated) : Term(Negated)
    {
        // An unknown field is read as a plain word, so "C:\Windows" still finds paths.
        public override bool Test(ISearchable item) => item.Text(Name) is { } text
            ? Contains(text, Value)
            : item.Texts.Any(t => Contains(t, Name + ":" + Value));
    }

    private sealed record Compare(string Name, string Operator, double Value, bool Negated) : Term(Negated)
    {
        public override bool Test(ISearchable item) => item.Number(Name) is { } n && Operator switch
        {
            ">" => n > Value,
            "<" => n < Value,
            ">=" => n >= Value,
            "<=" => n <= Value,
            _ => Math.Abs(n - Value) < 1e-9,
        };
    }

    private readonly IReadOnlyList<Term> _terms;

    private SearchQuery(IReadOnlyList<Term> terms) => _terms = terms;

    public static SearchQuery Empty { get; } = new([]);
    public bool IsEmpty => _terms.Count == 0;
    /// <summary>True when the result can change as numbers change, so a live list must be filtered again.</summary>
    public bool HasNumbers => _terms.Any(t => t is Compare);

    public bool Matches(ISearchable item) => _terms.All(t => t.Test(item) != t.Negated);

    public static SearchQuery Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        var terms = new List<Term>();
        foreach (Match m in Token().Matches(text))
        {
            var raw = m.Groups["q"].Success ? m.Groups["q"].Value : m.Value;
            var negated = !m.Groups["q"].Success && raw.Length > 1 && raw[0] == '-';
            if (negated) raw = raw[1..];
            if (m.Groups["neg"].Success) negated = true;
            if (raw.Length == 0) continue;

            if (Comparison().Match(raw) is { Success: true } c && ParseNumber(c.Groups["value"].Value) is { } number)
                terms.Add(new Compare(c.Groups["field"].Value.ToLowerInvariant(), c.Groups["op"].Value, number, negated));
            else if (raw.IndexOf(':') is var colon and > 0 && colon < raw.Length - 1)
                terms.Add(new Field(raw[..colon].ToLowerInvariant(), raw[(colon + 1)..], negated));
            else
                terms.Add(new Word(raw, negated));
        }
        return new SearchQuery(terms);
    }

    /// <summary>"1.5gb", "500 MB" read as bytes (1024-based, like the sizes shown), "5%" as 5. Comma or point.</summary>
    public static double? ParseNumber(string text)
    {
        var m = NumberWithUnit().Match(text.Trim());
        if (!m.Success || !double.TryParse(m.Groups["n"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            return null;
        return m.Groups["unit"].Value.ToLowerInvariant() switch
        {
            "k" or "kb" => n * 1024,
            "m" or "mb" => n * 1024 * 1024,
            "g" or "gb" => n * 1024 * 1024 * 1024,
            _ => n,
        };
    }

    private static bool Contains(string? text, string value) => text is not null
        && CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, value, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    [GeneratedRegex("""(?<neg>-)?"(?<q>[^"]*)"|\S+""")]
    private static partial Regex Token();

    [GeneratedRegex("^(?<field>[A-Za-z]+)(?<op>>=|<=|>|<|=)(?<value>.+)$")]
    private static partial Regex Comparison();

    [GeneratedRegex(@"^(?<n>\d+(?:[.,]\d+)?)\s*(?<unit>kb|mb|gb|k|m|g|b|%)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberWithUnit();
}
