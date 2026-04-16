using System.Text.RegularExpressions;
using EmailFinder.Models;

namespace EmailFinder.Services;

public class WebScraperService(IHttpClientFactory httpFactory) : IWebScraperService
{
    // Pages to check on every domain (fetched in parallel)
    private static readonly string[] Paths =
    [
        "/", "/contact", "/contact-us", "/about", "/about-us",
        "/team", "/support", "/help", "/privacy"
    ];

    // Matches standard email addresses in HTML text
    private static readonly Regex EmailRegex = new(
        @"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Extracts the email from a mailto: href attribute
    private static readonly Regex MailtoRegex = new(
        @"mailto:([a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Domains / substrings that indicate a false-positive, not a real contact email
    private static readonly string[] NoisePatterns =
    [
        "@example.", "@test.", "@domain.", "@localhost",
        "sentry.io", "w3.org", "schema.org", "cloudflare",
        "yourdomain", "email.com", "yourname", "company.com",
        "user@", "name@", "address@"
    ];

    public async Task<List<EmailResult>> ScrapeAsync(string domain, int limit)
    {
        var http = httpFactory.CreateClient("scraper");

        // Track: email → (confidence, first page found, is mailto)
        var found = new Dictionary<string, (int Confidence, string Page, bool IsMail)>(
            StringComparer.OrdinalIgnoreCase);

        // Fetch all pages in parallel
        var tasks = Paths.Select(path => FetchPageEmailsAsync(http, domain, path));
        var pageResults = await Task.WhenAll(tasks);

        foreach (var (page, emails) in pageResults)
        {
            foreach (var (email, isMail) in emails)
            {
                if (IsNoise(email)) continue;

                int baseConf = isMail ? 90 : 75;

                if (found.TryGetValue(email, out var existing))
                {
                    // Found on another page — boost confidence, keep first page
                    found[email] = (Math.Min(100, existing.Confidence + 5), existing.Page, existing.IsMail || isMail);
                }
                else
                {
                    // Bonus if the email belongs to the same domain
                    bool sameDomain = email.EndsWith($"@{domain}", StringComparison.OrdinalIgnoreCase);
                    found[email] = (sameDomain ? baseConf + 5 : baseConf, page, isMail);
                }
            }
        }

        return found
            .Take(limit)
            .OrderByDescending(kv => kv.Value.Confidence)
            .Select(kv =>
            {
                var (email, (conf, page, _)) = kv;
                var local = email.Split('@')[0].ToLowerInvariant();
                return new EmailResult
                {
                    Email           = email,
                    Confidence      = conf,
                    ConfidenceLevel = conf >= 80 ? ConfidenceLevel.High
                                    : conf >= 50 ? ConfidenceLevel.Medium
                                    :              ConfidenceLevel.Low,
                    Sources         = [EmailSource.WebScrape],
                    FoundOnPage     = page,
                    Department      = InferDepartment(local),
                    IsVerified      = conf >= 90
                };
            })
            .ToList();
    }

    // ── Page fetch ────────────────────────────────────────────────────────────

    private static async Task<(string Page, List<(string Email, bool IsMail)> Emails)>
        FetchPageEmailsAsync(HttpClient http, string domain, string path)
    {
        var emails = new List<(string, bool)>();

        // Try HTTPS first, fall back to HTTP
        foreach (var scheme in new[] { "https", "http" })
        {
            try
            {
                var url = $"{scheme}://{domain}{path}";
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var response = await http.GetAsync(url, cts.Token);

                if (!response.IsSuccessStatusCode) continue;

                var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!contentType.Contains("html", StringComparison.OrdinalIgnoreCase)) continue;

                var html = await response.Content.ReadAsStringAsync(cts.Token);

                // Pass 1: mailto: links (high confidence)
                foreach (Match m in MailtoRegex.Matches(html))
                    emails.Add((m.Groups[1].Value, true));

                // Pass 2: any email pattern in text
                foreach (Match m in EmailRegex.Matches(html))
                    emails.Add((m.Value, false));

                break; // success — don't try HTTP fallback
            }
            catch
            {
                // timeout, SSL error, DNS failure — try next scheme or give up
            }
        }

        return (path, emails);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool IsNoise(string email)
    {
        if (email.Length < 6) return true;

        var local = email.Split('@')[0];
        if (local.Length < 2) return true;

        // Filter file-like locals: image.2x, something.min, etc.
        if (local.EndsWith(".min") || local.EndsWith(".2x") ||
            local.EndsWith(".png") || local.EndsWith(".jpg") ||
            local.EndsWith(".js")  || local.EndsWith(".css")) return true;

        foreach (var noise in NoisePatterns)
            if (email.Contains(noise, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    private static string? InferDepartment(string local) => local switch
    {
        var l when l.Contains("contact") || l.Contains("info") ||
                   l.Contains("hello")   || l.Contains("hi") ||
                   l.Contains("general") => "General",

        var l when l.Contains("support") || l.Contains("help") ||
                   l.Contains("care")    || l.Contains("service") => "Support",

        var l when l.Contains("sales")   || l.Contains("business") ||
                   l.Contains("partner") => "Sales",

        var l when l.Contains("press")   || l.Contains("media") ||
                   l.Contains("pr")      || l.Contains("news") => "PR",

        var l when l.Contains("legal")   || l.Contains("privacy") ||
                   l.Contains("gdpr")    || l.Contains("dpo") => "Legal",

        var l when l.Contains("jobs")    || l.Contains("career") ||
                   l.Contains("recruit") || l.Contains("hr") => "HR",

        var l when l.Contains("security") || l.Contains("abuse") ||
                   l.Contains("report")   => "Security",

        var l when l.Contains("finance") || l.Contains("billing") ||
                   l.Contains("invoice") || l.Contains("accounts") => "Finance",

        _ => null
    };
}
