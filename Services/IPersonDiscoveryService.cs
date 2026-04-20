namespace EmailFinder.Services;

public record DiscoveredPerson(string FullName, string? Title)
{
    public string FirstName => FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
    public string LastName  => FullName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last().ToLowerInvariant();
}

public interface IPersonDiscoveryService
{
    /// <summary>
    /// Scrape team/people pages of a domain and return discovered employee names + titles.
    /// </summary>
    Task<List<DiscoveredPerson>> DiscoverAsync(string domain);
}
