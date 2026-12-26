using System;
using System.Collections.Generic;

namespace DaisyView.ViewModels;

/// <summary>
/// Stores a bounded, session-local stack of previously visited folder paths.
/// </summary>
public sealed class NavigationHistory
{
    private readonly int _capacity;
    private readonly List<string> _paths;

    public NavigationHistory(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
        _paths = new List<string>(capacity);
    }

    public void Add(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        _paths.Add(folderPath);
        if (_paths.Count > _capacity)
            _paths.RemoveAt(0);
    }

    public bool TryPop(out string? folderPath)
    {
        if (_paths.Count == 0)
        {
            folderPath = null;
            return false;
        }

        folderPath = _paths[^1];
        _paths.RemoveAt(_paths.Count - 1);
        return true;
    }
}
