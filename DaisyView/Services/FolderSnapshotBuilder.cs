using System;
using System.Collections.Generic;
using System.Linq;
using DaisyView.Models;

namespace DaisyView.Services;

/// <summary>
/// Represents a resolved media snapshot and the state key used for persisted view settings.
/// </summary>
public sealed class FolderSnapshot
{
    public FolderSnapshot(List<ImageFile> images, string viewStateKey)
    {
        Images = images;
        ViewStateKey = viewStateKey;
    }

    public List<ImageFile> Images { get; }
    public string ViewStateKey { get; }
}

/// <summary>
/// Builds folder and merged-folder media snapshots using common path and ordering rules.
/// </summary>
public static class FolderSnapshotBuilder
{
    public static string CreateFolderStateKey(string folderPath)
    {
        return $"folder::{folderPath}";
    }

    public static string CreateMergedStateKey(IEnumerable<string> folderPaths)
    {
        var normalized = folderPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        return "merged::" + string.Join("|", normalized);
    }

    public static FolderSnapshot CreateMergedSnapshot(
        IEnumerable<string> folderPaths,
        IEnumerable<IEnumerable<ImageFile>> folderResults)
    {
        var images = folderResults
            .SelectMany(result => result)
            .GroupBy(image => image.FilePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(image => image.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new FolderSnapshot(
            images,
            CreateMergedStateKey(folderPaths));
    }
}
