namespace EmailFinder.Models;

public class SearchResponse
{
    public string SearchId { get; set; } = Guid.NewGuid().ToString();
    public string Query { get; set; } = "";
    public string Domain { get; set; } = "";
    public DomainInfo DomainInfo { get; set; } = new();
    public List<EmailResult> Emails { get; set; } = [];
    public int TotalFound { get; set; }
    public long SearchDurationMs { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public List<EmailSource> Sources { get; set; } = [];
    public string? Error { get; set; }
}
