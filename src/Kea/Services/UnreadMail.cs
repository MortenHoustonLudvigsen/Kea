using System.Text.RegularExpressions;

namespace Kea.Services;

public static class UnreadMail
{
    private static readonly Regex CountPattern = new(@"\((\d+)\)", RegexOptions.CultureInvariant);

    public static int? FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var match = CountPattern.Match(title);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var count))
        {
            return 0;
        }

        return Math.Max(0, count);
    }
}
