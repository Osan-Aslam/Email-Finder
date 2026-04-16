namespace EmailFinder.Models;

public class SearchHistoryEntry
{
    public string SearchId { get; set; } = "";
    public string Query { get; set; } = "";
    public string Domain { get; set; } = "";
    public int EmailCount { get; set; }
    public DateTime Timestamp { get; set; }
    public List<string> TopEmails { get; set; } = [];
}

public class HistoryResponse
{
    public List<SearchHistoryEntry> Entries { get; set; } = [];
    public int Total { get; set; }
}
