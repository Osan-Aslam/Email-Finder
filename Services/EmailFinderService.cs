using System.Diagnostics;
using EmailFinder.Models;
using EmailFinder.Utilities;

namespace EmailFinder.Services;

public class EmailFinderService(
    IHunterApiService hunter,
    IDnsLookupService dns,
    IWebScraperService scraper,
    IPersonDiscoveryService personDiscovery,
    IHistoryService history,
    IConfiguration config) : IEmailFinderService
{
    private readonly int _maxResults = config.GetValue<int>("EmailFinder:MaxResults", 25);

    public async Task<SearchResponse> FindEmailsAsync(SearchRequest request)
    {
        var sw    = Stopwatch.StartNew();
        var limit = Math.Min(request.Limit, _maxResults);

        var (domain, assumed) = DomainParser.Parse(request.Query);

        // Run all four sources in parallel
        var mxTask      = dns.HasMxRecordsAsync(domain);
        var hunterTask  = hunter.SearchAsync(domain, limit, request.Department);
        var scraperTask = scraper.ScrapeAsync(domain, limit);
        var personTask  = personDiscovery.DiscoverAsync(domain);
        await Task.WhenAll(mxTask, hunterTask, scraperTask, personTask);

        var mxValid    = mxTask.Result;
        var hunterData = hunterTask.Result;
        var webEmails  = scraperTask.Result;
        var people     = personTask.Result;

        var domainInfo = new DomainInfo
        {
            Domain                 = domain,
            CompanyName            = hunterData.Organization,
            PatternDetected        = hunterData.Pattern,
            Disposable             = EmailValidator.IsDisposable(domain),
            MxRecordsValid         = mxValid,
            AssumedFromCompanyName = assumed
        };

        // ── Determine email pattern ───────────────────────────────────────────
        // Priority: Hunter API (verified) > detected from scraped emails > default
        bool patternFromHunter   = hunterData.Pattern is not null;
        bool patternFromScrape   = false;

        var pattern = hunterData.Pattern;

        if (pattern is null && webEmails.Count > 0)
        {
            pattern = EmailPatternDetector.Detect(webEmails.Select(e => e.Email), domain);
            if (pattern is not null) patternFromScrape = true;
        }

        // ── Generate personal emails from discovered people ────────────────────
        var personalEmails = new List<EmailResult>();

        if (people.Count > 0)
        {
            var effectivePattern = pattern ?? "{first}.{last}";
            int confidence = patternFromHunter ? 75
                           : patternFromScrape ? 65
                           :                    50;

            foreach (var person in people)
            {
                var local = EmailPatternDetector.ApplyPattern(
                    effectivePattern, person.FirstName, person.LastName);

                if (local is null) continue;

                var email = $"{local}@{domain}";

                personalEmails.Add(new EmailResult
                {
                    Email           = email,
                    FirstName       = Capitalise(person.FirstName),
                    LastName        = Capitalise(person.LastName),
                    Position        = person.Title,
                    Department      = InferDept(person.Title),
                    Confidence      = confidence,
                    ConfidenceLevel = confidence >= 80 ? ConfidenceLevel.High
                                    : confidence >= 50 ? ConfidenceLevel.Medium
                                    :                    ConfidenceLevel.Low,
                    Sources         = [EmailSource.WebScrape],
                    FoundOnPage     = "/team",
                    IsVerified      = false
                });
            }
        }

        // ── Merge: personal > generic web > Hunter ────────────────────────────
        var merged = Merge([.. personalEmails, .. webEmails, .. hunterData.Emails], limit);

        // Apply MX / disposable scoring only to non-scrape results
        var scored = merged
            .Select(e => e.Sources.Contains(EmailSource.WebScrape) ? e : ScoreOne(e, domainInfo))
            .OrderByDescending(e => e.Confidence)
            .ToList();

        sw.Stop();

        var response = new SearchResponse
        {
            Query            = request.Query,
            Domain           = domain,
            DomainInfo       = domainInfo,
            Emails           = scored,
            TotalFound       = scored.Count,
            SearchDurationMs = sw.ElapsedMilliseconds,
            Sources          = scored.SelectMany(e => e.Sources).Distinct().ToList()
        };

        history.Add(new SearchHistoryEntry
        {
            SearchId   = response.SearchId,
            Query      = response.Query,
            Domain     = response.Domain,
            EmailCount = response.Emails.Count,
            Timestamp  = response.Timestamp,
            TopEmails  = response.Emails.Take(3).Select(e => e.Email).ToList()
        });

        return response;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static List<EmailResult> Merge(List<EmailResult> ordered, int limit)
    {
        var map = new Dictionary<string, EmailResult>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in ordered)
        {
            if (map.TryGetValue(e.Email, out var existing))
            {
                foreach (var src in e.Sources.Where(s => !existing.Sources.Contains(s)))
                    existing.Sources.Add(src);
            }
            else
            {
                map[e.Email] = e;
            }
        }

        return map.Values.Take(limit).ToList();
    }

    private static EmailResult ScoreOne(EmailResult e, DomainInfo info)
    {
        var s = e.Confidence;
        if (info.MxRecordsValid) s += 10; else s = Math.Min(s, 40);
        if (info.Disposable)     s  = Math.Max(0, s - 50);
        if (e.Sources.Count > 1) s += 10;
        if (e.FirstName != null && e.LastName != null) s += 5;

        e.Confidence      = Math.Clamp(s, 0, 100);
        e.ConfidenceLevel = e.Confidence >= 80 ? ConfidenceLevel.High
                          : e.Confidence >= 50 ? ConfidenceLevel.Medium
                          :                      ConfidenceLevel.Low;
        return e;
    }

    private static string? InferDept(string? title)
    {
        if (title is null) return null;
        var t = title.ToLowerInvariant();
        if (t.Contains("engineer") || t.Contains("developer") || t.Contains("architect") || t.Contains("cto")) return "Engineering";
        if (t.Contains("design"))                                                                                return "Design";
        if (t.Contains("market") || t.Contains("growth") || t.Contains("brand"))                               return "Marketing";
        if (t.Contains("sales") || t.Contains("account") || t.Contains("revenue"))                             return "Sales";
        if (t.Contains("product") || t.Contains("pm"))                                                         return "Product";
        if (t.Contains("finance") || t.Contains("cfo") || t.Contains("accounting"))                            return "Finance";
        if (t.Contains("legal") || t.Contains("counsel") || t.Contains("compliance"))                          return "Legal";
        if (t.Contains("hr") || t.Contains("people") || t.Contains("recruit") || t.Contains("talent"))        return "Human Resources";
        if (t.Contains("ceo") || t.Contains("founder") || t.Contains("president") || t.Contains("chief"))     return "Leadership";
        if (t.Contains("data") || t.Contains("analyt") || t.Contains("scientist"))                             return "Analytics";
        return null;
    }

    private static string Capitalise(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
}
