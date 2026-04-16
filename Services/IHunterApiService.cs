using EmailFinder.Models;

namespace EmailFinder.Services;

public interface IHunterApiService
{
    Task<HunterResult> SearchAsync(string domain, int limit, string? department);
}

public class HunterResult
{
    public List<EmailResult> Emails { get; set; } = [];
    public string? Pattern { get; set; }
    public string? Organization { get; set; }
}
