namespace EmailFinder.Utilities;

public static class DomainParser
{
    private static readonly string[] CommonTlds =
        ["com", "org", "net", "io", "co", "ai", "app", "dev", "so", "xyz"];

    public static (string Domain, bool AssumedFromCompanyName) Parse(string input)
    {
        var trimmed = input.Trim().ToLowerInvariant();

        // Try as URL (handles https://, http://, www.)
        if (!trimmed.StartsWith("http"))
            trimmed = "https://" + trimmed;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var hostname = uri.Host.TrimStart("www.".ToCharArray());
            if (hostname.Contains('.') && hostname.Split('.').Last().Length >= 2)
                return (hostname, false);
        }

        // Plain domain already? (e.g. "stripe.com")
        var plain = input.Trim().ToLowerInvariant()
                         .TrimStart("www.".ToCharArray())
                         .Split('/')[0];

        if (plain.Contains('.') && CommonTlds.Any(t => plain.EndsWith($".{t}")))
            return (plain, false);

        // Company name — assume .com
        var slug = new string(plain.Where(char.IsLetterOrDigit).ToArray());
        return ($"{slug}.com", true);
    }
}
