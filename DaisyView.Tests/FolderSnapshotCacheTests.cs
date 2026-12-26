using System.Collections.Generic;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class FolderSnapshotCacheTests
{
    [Fact]
    public void Store_EvictsLeastRecentlyUsedFolderAtCapacity()
    {
        var cache = new FolderSnapshotCache(2);

        cache.Store("C:\\One", CreateImages("one.jpg"));
        cache.Store("C:\\Two", CreateImages("two.jpg"));
        cache.Store("C:\\Three", CreateImages("three.jpg"));

        Assert.False(cache.TryGet("C:\\One", out _));
        Assert.True(cache.TryGet("C:\\Two", out var two));
        Assert.True(cache.TryGet("C:\\Three", out var three));
        Assert.Equal("two.jpg", two[0].FileName);
        Assert.Equal("three.jpg", three[0].FileName);
    }

    [Fact]
    public void TryGet_MovesFolderToMostRecentlyUsed()
    {
        var cache = new FolderSnapshotCache(2);
        cache.Store("C:\\One", CreateImages("one.jpg"));
        cache.Store("C:\\Two", CreateImages("two.jpg"));

        Assert.True(cache.TryGet("C:\\One", out _));
        cache.Store("C:\\Three", CreateImages("three.jpg"));

        Assert.True(cache.TryGet("C:\\One", out _));
        Assert.False(cache.TryGet("C:\\Two", out _));
    }

    [Fact]
    public void TryGet_ReturnsFalseForUnknownFolder()
    {
        var cache = new FolderSnapshotCache(10);

        Assert.False(cache.TryGet("C:\\Missing", out var images));
        Assert.Empty(images);
    }

    private static List<ImageFile> CreateImages(params string[] fileNames)
    {
        var images = new List<ImageFile>();
        foreach (var fileName in fileNames)
        {
            images.Add(new ImageFile
            {
                FileName = fileName,
                FilePath = "C:\\Images\\" + fileName
            });
        }

        return images;
    }
}
