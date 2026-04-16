using EmailFinder.Models;

namespace EmailFinder.Services;

public interface IEmailFinderService
{
    Task<SearchResponse> FindEmailsAsync(SearchRequest request);
}
