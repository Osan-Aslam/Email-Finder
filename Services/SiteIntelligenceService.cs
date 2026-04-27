using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using EmailFinder.Models;

namespace EmailFinder.Services;

/// <summary>
/// Single-pass site crawler that replaces both WebScraperService and PersonDiscoveryService.
/// Every page is fetched exactly ONCE per search — no duplicate HTTP requests.
/// Implements both interfaces so the DI registrations stay minimal.
/// </summary>
public class SiteIntelligenceService(IHttpClientFactory httpFactory)
    : IWebScraperService, IPersonDiscoveryService
{
    // In-flight crawl tasks — concurrent callers share the same Task
    private readonly ConcurrentDictionary<string, Task<CrawlResult>> _ongoing = new();

    // ── Interface implementations ─────────────────────────────────────────────

    public async Task<List<EmailResult>> ScrapeAsync(string domain, int limit)
    {
        var result = await GetOrCrawlAsync(domain);
        return result.Emails
            .OrderByDescending(e => e.Confidence)
            .Take(limit)
            .ToList();
    }

    public async Task<List<DiscoveredPerson>> DiscoverAsync(string domain)
    {
        var result = await GetOrCrawlAsync(domain);
        return result.People;
    }

    // ── Shared crawl (fetches each page once) ─────────────────────────────────

    private Task<CrawlResult> GetOrCrawlAsync(string domain)
    {
        // GetOrAdd ensures only ONE CrawlAsync task is created even under concurrent calls.
        // Once complete, we remove it so the next search starts fresh.
        return _ongoing.GetOrAdd(domain, d =>
        {
            var task = CrawlAsync(d);
            // Remove after completion so we don't hold results in memory forever
            task.ContinueWith(_ => { _ongoing.TryRemove(d, out Task<CrawlResult>? _); },
                TaskContinuationOptions.ExecuteSynchronously);
            return task;
        });
    }

    // ── Core crawl logic ──────────────────────────────────────────────────────

    // All pages to check — union of what was previously two separate lists, deduplicated
    private static readonly string[] Pages =
    [
        "/", "/contact", "/contact-us", "/about", "/about-us",
        "/team", "/our-team", "/people", "/leadership", "/staff",
        "/founders", "/company", "/support", "/help", "/privacy"
    ];

    private async Task<CrawlResult> CrawlAsync(string domain)
    {
        var http = httpFactory.CreateClient("scraper");

        // Fetch all pages in parallel — but each page only ONCE
        var fetched = await Task.WhenAll(Pages.Select(p => FetchAsync(http, domain, p)));

        var emails  = new Dictionary<string, EmailEntry>(StringComparer.OrdinalIgnoreCase);
        var people  = new List<DiscoveredPerson>();
        var seenPeople = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (page, html) in fetched)
        {
            if (html is null) continue;

            // ── Extract emails ────────────────────────────────────────────────
            foreach (var (address, isMail) in ExtractEmails(html))
            {
                if (IsNoiseEmail(address, domain)) continue;

                int baseConf = isMail ? 90 : 75;
                bool sameDomain = address.EndsWith($"@{domain}", StringComparison.OrdinalIgnoreCase);
                if (sameDomain) baseConf += 5;

                if (emails.TryGetValue(address, out var existing))
                {
                    // Found on multiple pages — boost confidence, upgrade to mailto if applicable
                    emails[address] = existing with
                    {
                        Confidence = Math.Min(100, existing.Confidence + 5),
                        IsMail = existing.IsMail || isMail
                    };
                }
                else
                {
                    emails[address] = new EmailEntry(address, baseConf, page, isMail);
                }
            }

            // ── Extract people names ──────────────────────────────────────────
            foreach (var person in ExtractPeople(html))
            {
                if (seenPeople.Add(person.FullName))
                    people.Add(person);
            }
        }

        var emailResults = emails.Values
            .Select(e =>
            {
                var local = e.Address.Split('@')[0].ToLowerInvariant();
                return new EmailResult
                {
                    Email           = e.Address,
                    Confidence      = e.Confidence,
                    ConfidenceLevel = e.Confidence >= 80 ? ConfidenceLevel.High
                                    : e.Confidence >= 50 ? ConfidenceLevel.Medium
                                    :                      ConfidenceLevel.Low,
                    Sources         = [EmailSource.WebScrape],
                    FoundOnPage     = e.Page,
                    Department      = InferDepartment(local),
                    IsVerified      = e.Confidence >= 90
                };
            })
            .ToList();

        return new CrawlResult(emailResults, people);
    }

    // ── HTTP fetch (HTTPS → HTTP fallback) ───────────────────────────────────

    private static async Task<(string Page, string? Html)> FetchAsync(
        HttpClient http, string domain, string path)
    {
        foreach (var scheme in new[] { "https", "http" })
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                var response = await http.GetAsync($"{scheme}://{domain}{path}", cts.Token);

                if (!response.IsSuccessStatusCode) continue;
                var ct = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!ct.Contains("html", StringComparison.OrdinalIgnoreCase)) continue;

                return (path, await response.Content.ReadAsStringAsync(cts.Token));
            }
            catch { /* timeout / SSL / DNS */ }
        }
        return (path, null);
    }

    // ── Email extraction ──────────────────────────────────────────────────────

    private static readonly Regex MailtoRegex = new(
        @"mailto:([a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex EmailRegex = new(
        @"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static IEnumerable<(string Address, bool IsMail)> ExtractEmails(string html)
    {
        // Pass 1: mailto links (high confidence)
        foreach (Match m in MailtoRegex.Matches(html))
            yield return (m.Groups[1].Value, true);

        // Pass 2: plain text email pattern
        foreach (Match m in EmailRegex.Matches(html))
            yield return (m.Value, false);
    }

    // Noise: only match at START of local part or as whole domain — no mid-string matches
    private static readonly HashSet<string> NoiseDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "example.com", "example.org", "example.net", "test.com",
        "w3.org", "schema.org", "sentry.io", "cloudflare.com",
        "yourdomain.com", "email.com", "domain.com", "localhost"
    };

    // Subdomains that are used for error tracking / transactional mail, never real people
    private static readonly HashSet<string> NoiseSubdomainPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "errors", "bounce", "bounces", "noreply", "no-reply", "mailer-daemon",
        "mail.noreply", "reply", "notifications", "alert", "alerts", "tracking"
    };

    private static readonly HashSet<string> NoiseLocals = new(StringComparer.OrdinalIgnoreCase)
    {
        "user", "name", "address", "yourname", "username",
        "webmaster", "postmaster"
    };

    // Matches MD5/SHA-style hex hashes used by error-tracking systems (16+ hex chars)
    private static readonly System.Text.RegularExpressions.Regex HexHashLocal =
        new(@"^[0-9a-f]{16,}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static bool IsNoiseEmail(string email, string targetDomain)
    {
        if (email.Length < 6) return true;

        var atIdx = email.IndexOf('@');
        if (atIdx < 2) return true;

        var local  = email[..atIdx];
        var domain = email[(atIdx + 1)..].ToLowerInvariant();

        // Exact-match noise local parts (not contains — avoids blocking "enduser@" etc.)
        if (NoiseLocals.Contains(local)) return true;

        // Exact-match noise domains
        if (NoiseDomains.Contains(domain)) return true;

        // Noise subdomains — e.g. errors.stripe.com, bounce.sendgrid.com
        var dotIdx = domain.IndexOf('.');
        if (dotIdx > 0 && NoiseSubdomainPrefixes.Contains(domain[..dotIdx])) return true;

        // Hash-like local parts — e.g. ac4a4d9902504f64a758052f58b98a67 (error-tracking addresses)
        if (HexHashLocal.IsMatch(local)) return true;

        // File-extension locals
        if (local.EndsWith(".min", StringComparison.OrdinalIgnoreCase) ||
            local.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            local.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            local.EndsWith(".js",  StringComparison.OrdinalIgnoreCase) ||
            local.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
            local.EndsWith(".2x",  StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    // ── People extraction ─────────────────────────────────────────────────────

    private static readonly Regex JsonLdRegex = new(
        @"<script[^>]+type=[""']application/ld\+json[""'][^>]*>([\s\S]*?)</script>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MicrodataBlock = new(
        @"itemtype=[""'][^""']*schema\.org/Person[""'][^>]*>([\s\S]*?)(?=itemtype=|</body>|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ItemPropName = new(
        @"itemprop=[""']name[""'][^>]*>([^<]{2,60})<",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ItemPropTitle = new(
        @"itemprop=[""']jobTitle[""'][^>]*>([^<]{2,80})<",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HeadingRegex = new(
        @"<h[234][^>]*>([^<]{3,60})</h[234]>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] TitleKeywords =
    [
        "ceo", "cto", "coo", "cfo", "vp", "vice president",
        "director", "manager", "engineer", "developer", "designer",
        "founder", "co-founder", "head of", "lead", "architect",
        "analyst", "scientist", "consultant", "advisor", "president",
        "officer", "partner", "principal", "associate", "specialist",
        "product", "marketing", "sales", "operations", "finance"
    ];

    private static readonly HashSet<string> NonNameWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "contact", "learn", "read", "view", "get", "sign",
        "log", "our", "the", "meet", "team", "people", "leadership",
        "company", "culture", "values", "mission", "vision", "story",
        "careers", "jobs", "press", "news", "blog", "product", "features",
        "pricing", "docs", "help", "support", "home", "more", "back",
        "next", "previous", "all", "see", "join", "start", "try", "here"
    };

    private static List<DiscoveredPerson> ExtractPeople(string html)
    {
        var results = new List<DiscoveredPerson>();

        // Strategy 1: JSON-LD
        foreach (Match m in JsonLdRegex.Matches(html))
        {
            try
            {
                using var doc = JsonDocument.Parse(m.Groups[1].Value.Trim());
                WalkJsonForPersons(doc.RootElement, results);
            }
            catch { }
        }

        // Strategy 2: Schema.org microdata
        foreach (Match block in MicrodataBlock.Matches(html))
        {
            var content   = block.Groups[1].Value;
            var nameMatch = ItemPropName.Match(content);
            if (!nameMatch.Success) continue;

            var name  = StripHtml(nameMatch.Groups[1].Value).Trim();
            var title = ItemPropTitle.Match(content) is { Success: true } tm
                ? StripHtml(tm.Groups[1].Value).Trim() : null;

            if (IsLikelyName(name)) results.Add(new DiscoveredPerson(NormName(name), title));
        }

        // Strategy 3: Headings near job title keywords (only if structured data found nothing)
        if (results.Count == 0)
        {
            var lower = html.ToLowerInvariant();
            foreach (Match m in HeadingRegex.Matches(html))
            {
                var text = StripHtml(m.Groups[1].Value).Trim();
                if (!IsLikelyName(text)) continue;

                var pos    = m.Index + m.Length;
                var window = pos + 300 < lower.Length ? lower[pos..(pos + 300)] : lower[pos..];
                if (!TitleKeywords.Any(kw => window.Contains(kw))) continue;

                var titleText = NearbyText(html, pos);
                results.Add(new DiscoveredPerson(NormName(text), titleText));
            }
        }

        return results;
    }

    private static void WalkJsonForPersons(JsonElement el, List<DiscoveredPerson> results)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray()) WalkJsonForPersons(item, results);
            return;
        }
        if (el.ValueKind != JsonValueKind.Object) return;

        if (el.TryGetProperty("@graph", out var graph)) WalkJsonForPersons(graph, results);

        var type = el.TryGetProperty("@type", out var tp) ? tp.ToString() : "";
        if (type.Contains("Person", StringComparison.OrdinalIgnoreCase))
        {
            var name  = el.TryGetProperty("name",     out var n) ? n.GetString() : null;
            var title = el.TryGetProperty("jobTitle", out var t) ? t.GetString() : null;
            if (name is not null && IsLikelyName(name))
                results.Add(new DiscoveredPerson(NormName(name), title));
        }
    }

    private static bool IsLikelyName(string text)
    {
        var words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words.Length > 4) return false;
        foreach (var w in words)
        {
            if (w.Length < 2 || w.Length > 20) return false;
            if (!char.IsUpper(w[0])) return false;
            if (!w.All(c => char.IsLetter(c) || c == '-' || c == '\'')) return false;
        }
        return !words.Any(w => NonNameWords.Contains(w));
    }

    private static string NormName(string s) =>
        string.Join(" ", s.Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpper(w[0]) + w[1..].ToLower()));

    private static string StripHtml(string html) =>
        Regex.Replace(html, "<[^>]+>", "").Trim();

    private static string? NearbyText(string html, int fromPos)
    {
        var snippet = fromPos + 400 < html.Length ? html[fromPos..(fromPos + 400)] : html[fromPos..];
        var m = Regex.Match(snippet, @"<(?:p|span|div)[^>]*>([^<]{5,80})</(?:p|span|div)>",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var text = StripHtml(m.Groups[1].Value).Trim();
        return text.Length < 60 && !text.Contains('.') ? text : null;
    }

    private static string? InferDepartment(string local) => local switch
    {
        var l when l.Contains("contact") || l.Contains("info") ||
                   l.Contains("hello")   || l.Contains("hi") => "General",
        var l when l.Contains("support") || l.Contains("help") ||
                   l.Contains("care")    || l.Contains("service") => "Support",
        var l when l.Contains("sales")   || l.Contains("business") ||
                   l.Contains("partner") => "Sales",
        var l when l.Contains("press")   || l.Contains("media") ||
                   l.Contains("news") => "PR",
        var l when l.Contains("legal")   || l.Contains("privacy") ||
                   l.Contains("gdpr") => "Legal",
        var l when l.Contains("jobs")    || l.Contains("career") ||
                   l.Contains("recruit") || l.Contains("hr") => "HR",
        var l when l.Contains("security") || l.Contains("abuse") => "Security",
        var l when l.Contains("finance") || l.Contains("billing") ||
                   l.Contains("invoice") => "Finance",
        _ => null
    };

    // ── Internal types ────────────────────────────────────────────────────────

    private record EmailEntry(string Address, int Confidence, string Page, bool IsMail);
    private record CrawlResult(List<EmailResult> Emails, List<DiscoveredPerson> People);
}
