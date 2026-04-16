namespace EmailFinder.Services;

public interface IDnsLookupService
{
    Task<bool> HasMxRecordsAsync(string domain);
}
