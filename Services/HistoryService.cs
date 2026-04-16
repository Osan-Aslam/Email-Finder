using EmailFinder.Models;
using System.Collections.Concurrent;

namespace EmailFinder.Services;

/// <summary>
/// In-memory search history. Survives the lifetime of the process.
/// Capped at 100 entries (oldest evicted when full).
/// </summary>
public class HistoryService : IHistoryService
{
    private const int MaxSize = 100;
    private readonly LinkedList<SearchHistoryEntry> _list = new();
    private readonly ConcurrentDictionary<string, LinkedListNode<SearchHistoryEntry>> _index = new();
    private readonly object _lock = new();

    public void Add(SearchHistoryEntry entry)
    {
        lock (_lock)
        {
            if (_list.Count >= MaxSize && _list.First is not null)
            {
                _index.TryRemove(_list.First.Value.SearchId, out _);
                _list.RemoveFirst();
            }
            var node = _list.AddLast(entry);
            _index[entry.SearchId] = node;
        }
    }

    public HistoryResponse GetAll(int page, int limit)
    {
        lock (_lock)
        {
            // Newest first
            var all   = _list.Reverse().ToList();
            var items = all.Skip((page - 1) * limit).Take(limit).ToList();
            return new HistoryResponse { Entries = items, Total = all.Count };
        }
    }

    public bool Delete(string searchId)
    {
        lock (_lock)
        {
            if (!_index.TryRemove(searchId, out var node)) return false;
            _list.Remove(node);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock) { _list.Clear(); _index.Clear(); }
    }
}
