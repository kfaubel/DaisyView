using System;
using System.Collections.Generic;
using System.Linq;
using DaisyView.Models;

namespace DaisyView.Services;

/// <summary>
/// Provides Fisher-Yates order generation and collection reordering.
/// </summary>
public static class RandomOrderService
{
    public static string GetNormalReloadPath(
        string? currentFolderPath,
        string? activeFolderPath)
    {
        if (!string.IsNullOrWhiteSpace(currentFolderPath))
            return currentFolderPath;

        if (!string.IsNullOrWhiteSpace(activeFolderPath))
            return activeFolderPath;

        return string.Empty;
    }

    public static List<string> CreateShuffledOrder(List<string> orderedValues)
    {
        var shuffled = orderedValues.ToList();
        for (var i = shuffled.Count - 1; i > 0; i--)
        {
            var randomIndex = Random.Shared.Next(i + 1);
            (shuffled[i], shuffled[randomIndex]) =
                (shuffled[randomIndex], shuffled[i]);
        }

        return shuffled;
    }

    public static bool HaveSameItems(
        List<string> first,
        List<string> second,
        StringComparer comparer)
    {
        if (first.Count != second.Count)
            return false;

        var counts = new Dictionary<string, int>(comparer);
        foreach (var value in first)
        {
            counts.TryGetValue(value, out var currentCount);
            counts[value] = currentCount + 1;
        }

        foreach (var value in second)
        {
            if (!counts.TryGetValue(value, out var currentCount)
                || currentCount == 0)
            {
                return false;
            }

            counts[value] = currentCount - 1;
        }

        return counts.Values.All(count => count == 0);
    }

    public static List<ImageFile> ReorderByFileName(
        IEnumerable<ImageFile> images,
        IEnumerable<string> fileNameOrder)
    {
        var source = images.ToList();
        var imageMap = source
            .GroupBy(image => image.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.OrdinalIgnoreCase);
        var reordered = new List<ImageFile>();

        foreach (var fileName in fileNameOrder)
        {
            if (imageMap.TryGetValue(fileName, out var image)
                && !reordered.Contains(image))
            {
                reordered.Add(image);
            }
        }

        foreach (var image in source)
        {
            if (!reordered.Contains(image))
                reordered.Add(image);
        }

        return reordered;
    }

    public static List<ImageFile> ReorderByFilePath(
        IEnumerable<ImageFile> images,
        IEnumerable<string> filePathOrder)
    {
        var source = images.ToList();
        var imageMap = source.ToDictionary(
            image => image.FilePath,
            StringComparer.OrdinalIgnoreCase);
        var reordered = new List<ImageFile>();

        foreach (var filePath in filePathOrder)
        {
            if (imageMap.TryGetValue(filePath, out var image)
                && !reordered.Contains(image))
            {
                reordered.Add(image);
            }
        }

        foreach (var image in source)
        {
            if (!reordered.Contains(image))
                reordered.Add(image);
        }

        return reordered;
    }
}
