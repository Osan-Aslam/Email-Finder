using EmailFinder.Models;

namespace EmailFinder.Services;

public interface IWebScraperService
{
    /// <summary>
    /// Crawl common pages of a domain and return real emails found in the HTML.
    /// </summary>
    Task<List<EmailResult>> ScrapeAsync(string domain, int limit);
}
