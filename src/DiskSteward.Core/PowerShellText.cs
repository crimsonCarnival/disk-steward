namespace DiskSteward.Core;

internal static partial class PowerShellText
{
    /// <summary>
    /// A PowerShell string in which nothing is expanded. PowerShell also ends such a string at the typographic quotes.
    /// Names come from places other programs can edit and end up in an elevated shell, so this has to hold.
    /// </summary>
    public static string Literal(string text) => "'" + Quotes().Replace(text, "$0$0") + "'";

    [System.Text.RegularExpressions.GeneratedRegex(@"['\u2018\u2019\u201A\u201B]")]
    private static partial System.Text.RegularExpressions.Regex Quotes();
}
