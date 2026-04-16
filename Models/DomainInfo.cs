namespace EmailFinder.Models;

public class DomainInfo
{
    public string Domain { get; set; } = "";
    public string? CompanyName { get; set; }
    public string? PatternDetected { get; set; }
    public bool Disposable { get; set; }
    public bool MxRecordsValid { get; set; }
    public bool AssumedFromCompanyName { get; set; }
}
