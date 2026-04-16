using DnsClient;

namespace EmailFinder.Services;

public class DnsLookupService : IDnsLookupService
{
    private readonly ILookupClient _dns = new LookupClient();

    public async Task<bool> HasMxRecordsAsync(string domain)
    {
        try
        {
            var result = await _dns.QueryAsync(domain, QueryType.MX);
            return !result.HasError && result.Answers.MxRecords().Any();
        }
        catch
        {
            return false;
        }
    }
}
