namespace EmailFinder.Utilities;

public static class EmailPatternDetector
{
    // Generic local parts that don't reveal the personal naming convention
    private static readonly HashSet<string> GenericLocals = new(StringComparer.OrdinalIgnoreCase)
    {
        "contact", "info", "hello", "hi", "support", "help", "admin",
        "noreply", "no-reply", "team", "sales", "press", "media", "hr",
        "jobs", "careers", "legal", "privacy", "billing", "finance",
        "security", "abuse", "webmaster", "postmaster", "mail", "office",
        "general", "enquiries", "enquiry", "marketing", "pr", "news"
    };

    /// <summary>
    /// Infer the company email naming pattern from a list of email addresses.
    /// Returns a pattern key like "{first}.{last}", or null if undetermined.
    /// </summary>
    public static string? Detect(IEnumerable<string> emails, string domain)
    {
        var votes = new Dictionary<string, int>();

        foreach (var email in emails)
        {
            var at = email.IndexOf('@');
            if (at < 1) continue;

            var local  = email[..at].ToLowerInvariant();
            var suffix = email[(at + 1)..].ToLowerInvariant();

            // Only consider emails on the target domain
            if (!suffix.Equals(domain, StringComparison.OrdinalIgnoreCase)) continue;

            // Skip generic emails — they don't reveal the personal convention
            if (GenericLocals.Contains(local)) continue;
            if (local.Length < 3) continue;

            var pattern = InferPattern(local);
            if (pattern is null) continue;

            votes[pattern] = votes.GetValueOrDefault(pattern) + 1;
        }

        return votes.Count == 0
            ? null
            : votes.OrderByDescending(kv => kv.Value).First().Key;
    }

    /// <summary>
    /// Apply a pattern key to a first/last name pair to produce an email local part.
    /// Returns null if the pattern is unknown.
    /// </summary>
    public static string? ApplyPattern(string pattern, string firstName, string lastName)
    {
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName))
            return null;

        var f = firstName.ToLowerInvariant().Trim();
        var l = lastName.ToLowerInvariant().Trim();

        return pattern switch
        {
            "{first}.{last}"  => $"{f}.{l}",
            "{first}{last}"   => $"{f}{l}",
            "{f}{last}"       => $"{f[0]}{l}",
            "{first}_{last}"  => $"{f}_{l}",
            "{first}"         => f,
            "{last}"          => l,
            "{f}.{last}"      => $"{f[0]}.{l}",
            "{first}{l}"      => $"{f}{l[0]}",
            _                 => null
        };
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private static string? InferPattern(string local)
    {
        if (local.Contains('.'))
        {
            var parts = local.Split('.');
            if (parts.Length == 2)
            {
                // j.smith → {f}.{last},  john.smith → {first}.{last}
                return parts[0].Length == 1 ? "{f}.{last}" : "{first}.{last}";
            }
            return null;
        }

        if (local.Contains('_'))
            return "{first}_{last}";

        // No separator — structural guesses:
        // Single letter start + rest looks like a surname → {f}{last}
        if (local.Length >= 4 && local.Length <= 8 && char.IsLetter(local[0]))
        {
            // jsmith (1 + surname) vs johnsmith (first + surname)
            // Heuristic: if length ≤ 6, likely {f}{last}; longer = {first}{last}
            return local.Length <= 6 ? "{f}{last}" : "{first}{last}";
        }

        // Short single word could be first name only
        if (local.Length >= 3 && local.Length <= 7)
            return "{first}";

        return "{first}{last}";
    }
}
