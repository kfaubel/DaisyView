using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DaisyView.ViewModels;

/// <summary>
/// Resolves the next folder in the Favorites slot sequence.
/// </summary>
public static class FavoriteFolderNavigator
{
    private static readonly string[] SlotNames =
        { "1", "2", "3", "4", "5", "6", "7", "8", "9", "0" };

    public static string GetNextFolder(
        string favoritesFolderPath,
        string? currentFolderPath)
    {
        var subfolders = SlotNames
            .Select(slot => Path.Combine(favoritesFolderPath, slot))
            .Where(Directory.Exists)
            .ToList();

        if (subfolders.Count == 0)
            return favoritesFolderPath;

        var currentIndex = subfolders.FindIndex(folder =>
            string.Equals(folder, currentFolderPath, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(currentFolderPath)
                && currentFolderPath.StartsWith(
                    folder + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)));

        var nextIndex = currentIndex == -1
            ? 0
            : (currentIndex + 1) % subfolders.Count;

        return subfolders[nextIndex];
    }
}
