using System.Text.RegularExpressions;

namespace Itachi.Service;

/// <summary>
/// Scrubs obvious secrets (API keys, bearer tokens, card-like numbers) from screen/web text
/// before it is passed to an online model.
/// </summary>
public static partial class Redact
{
    [GeneratedRegex(@"\b(AIza[0-9A-Za-z\-_]{20,}|sk-[0-9A-Za-z\-_]{20,}|ghp_[0-9A-Za-z]{20,}|github_pat_[0-9A-Za-z_]{20,}|xox[baprs]-[0-9A-Za-z\-]{10,})\b")]
    private static partial Regex ApiKeys();

    [GeneratedRegex(@"(?i)(bearer\s+)[A-Za-z0-9\-._~+/]{20,}=*")]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\b(?:\d[ -]?){13,18}\d\b")]
    private static partial Regex CardLike();

    public static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = ApiKeys().Replace(text, "[REDACTED_KEY]");
        text = Bearer().Replace(text, "$1[REDACTED_TOKEN]");
        text = CardLike().Replace(text, m =>
        {
            var digits = m.Value.Count(char.IsAsciiDigit);
            return digits is >= 13 and <= 19 && Luhn(m.Value) ? "[REDACTED_CARD]" : m.Value;
        });
        return text;
    }

    static bool Luhn(string s)
    {
        int sum = 0; bool alt = false;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            if (!char.IsAsciiDigit(s[i])) continue;
            int n = s[i] - '0';
            if (alt && (n *= 2) > 9) n -= 9;
            sum += n; alt = !alt;
        }
        return sum % 10 == 0;
    }
}
