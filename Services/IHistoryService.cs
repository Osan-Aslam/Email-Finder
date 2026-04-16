using EmailFinder.Models;

namespace EmailFinder.Services;

public interface IHistoryService
{
    void Add(SearchHistoryEntry entry);
    HistoryResponse GetAll(int page, int limit);
    bool Delete(string searchId);
    void Clear();
}
