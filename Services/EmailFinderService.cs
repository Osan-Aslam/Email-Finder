using System.Diagnostics;
using EmailFinder.Models;
using EmailFinder.Utilities;

namespace EmailFinder.Services;

public class EmailFinderService(
    IHunterApiService hunter,
    IDnsLookupService dns,
    IWebScraperService scraper,
    IHistoryService history,
    IConfiguration config) : IEmailFinderService
{
    private readonly int _maxResults = config.GetValue<int>("EmailFinder:MaxResults", 25);

    public async Task<SearchResponse> FindEmailsAsync(SearchRequest request)
    {
        var sw    = Stopwatch.StartNew();
        var limit = Math.Min(request.Limit, _maxResults);

        var (domain, assumed) = DomainParser.Parse(request.Query);

        // Run DNS check, Hunter.io, and web scraper all in parallel
        var mxTask      = dns.HasMxRecordsAsync(domain);
        var hunterTask  = hunter.SearchAsync(domain, limit, request.Department);
        var scraperTask = scraper.ScrapeAsync(domain, limit);
        await Task.WhenAll(mxTask, hunterTask, scraperTask);

        var mxValid     = mxTask.Result;
        var hunterData  = hunterTask.Result;
        var webEmails   = scraperTask.Result;

        var domainInfo = new DomainInfo
        {
            Domain                 = domain,
            CompanyName            = hunterData.Organization,
            PatternDetected        = hunterData.Pattern,
            Disposable             = EmailValidator.IsDisposable(domain),
            MxRecordsValid         = mxValid,
            AssumedFromCompanyName = assumed
        };

        // Merge real results only — no fake pattern fallback
        var merged = Merge([.. webEmails, .. hunterData.Emails], limit);

        // WebScrape emails already have their confidence set correctly by the scraper.
        // Only apply the general scoring pass to non-scrape results.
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

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Merge a prioritised list of email results, deduplicating by address.
    /// Earlier entries win; later entries only contribute additional sources.
    /// </summary>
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
        if (e.Sources is [EmailSource.Pattern] && e.FirstName is null) s -= 20;

        e.Confidence      = Math.Clamp(s, 0, 100);
        e.ConfidenceLevel = e.Confidence >= 80 ? ConfidenceLevel.High
                          : e.Confidence >= 50 ? ConfidenceLevel.Medium
                          :                      ConfidenceLevel.Low;
        return e;
    }
}
