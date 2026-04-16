using System.Text.RegularExpressions;

namespace EmailFinder.Utilities;

public static partial class EmailValidator
{
    private static readonly HashSet<string> DisposableDomains =
    [
        "mailinator.com", "guerrillamail.com", "tempmail.com", "throwaway.email",
        "yopmail.com", "sharklasers.com", "spam4.me", "trashmail.com",
        "fakeinbox.com", "maildrop.cc", "dispostable.com", "mailnull.com",
        "trashmail.me", "discard.email", "tempr.email", "mailexpire.com",
        "tempinbox.com", "throwam.com", "mailnesia.com", "spamgourmet.com"
    ];

    [GeneratedRegex(@"^[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}$")]
    private static partial Regex EmailPattern();

    public static bool IsValidSyntax(string email) =>
        EmailPattern().IsMatch(email);

    public static bool IsDisposable(string domain) =>
        DisposableDomains.Contains(domain.ToLowerInvariant());
}
