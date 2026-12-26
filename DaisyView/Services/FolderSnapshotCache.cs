using System;
using System.Collections.Generic;
using DaisyView.Models;

namespace DaisyView.Services;

/// <summary>
/// Stores a bounded, case-insensitive LRU of folder media snapshots.
/// </summary>
public sealed class FolderSnapshotCache
{
    private readonly int _capacity;
    private readonly Dictionary<string, List<ImageFile>> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _lru = new();
    private readonly object _syncRoot = new();

    public FolderSnapshotCache(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
    }

    public bool TryGet(string folderPath, out List<ImageFile> images)
    {
        lock (_syncRoot)
        {
            if (!_entries.TryGetValue(folderPath, out var cachedImages))
            {
                images = new List<ImageFile>();
                return false;
            }

            _lru.Remove(folderPath);
            _lru.AddFirst(folderPath);
            images = cachedImages;
            return true;
        }
    }

    public void Store(string folderPath, List<ImageFile> images)
    {
        lock (_syncRoot)
        {
            _entries[folderPath] = images;
            _lru.Remove(folderPath);
            _lru.AddFirst(folderPath);

            while (_lru.Count > _capacity)
            {
                var evictedFolder = _lru.Last?.Value;
                if (string.IsNullOrWhiteSpace(evictedFolder))
                    break;

                _lru.RemoveLast();
                _entries.Remove(evictedFolder);
            }
        }
    }
}
