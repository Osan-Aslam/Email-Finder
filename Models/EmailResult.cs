namespace EmailFinder.Models;

public enum EmailSource { HunterApi, Pattern, DnsInferred, WebScrape }
public enum ConfidenceLevel { High, Medium, Low }

public class EmailResult
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Email { get; set; } = "";
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Position { get; set; }
    public string? Department { get; set; }
    public int Confidence { get; set; }         // 0–100
    public ConfidenceLevel ConfidenceLevel { get; set; }
    public List<EmailSource> Sources { get; set; } = [];
    public string? LinkedInUrl { get; set; }
    public bool IsVerified { get; set; }
    public string? FoundOnPage { get; set; }   // e.g. "/contact" — only set for WebScrape results

    public string DisplayName =>
        (FirstName is not null && LastName is not null)
            ? $"{FirstName} {LastName}"
            : Email.Split('@')[0];

    public string Initials =>
        (FirstName is not null && LastName is not null)
            ? $"{FirstName[0]}{LastName[0]}".ToUpper()
            : Email[0].ToString().ToUpper();
}
