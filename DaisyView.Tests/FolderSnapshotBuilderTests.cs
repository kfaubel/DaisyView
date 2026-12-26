using System;
using System.Collections.Generic;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class FolderSnapshotBuilderTests
{
    [Fact]
    public void CreateFolderStateKey_UsesNormalizedFolderPrefix()
    {
        Assert.Equal(
            @"folder::C:\Photos",
            FolderSnapshotBuilder.CreateFolderStateKey(@"C:\Photos"));
    }

    [Fact]
    public void CreateMergedStateKey_SortsDistinctPathsIgnoringCase()
    {
        var key = FolderSnapshotBuilder.CreateMergedStateKey(
            new[] { @"C:\Zoo", @"C:\Alpha", @"c:\zoo" });

        Assert.Equal(@"merged::C:\Alpha|C:\Zoo", key);
    }

    [Fact]
    public void CreateMergedSnapshot_DeduplicatesAndSortsByDisplayName()
    {
        var first = new List<ImageFile>
        {
            CreateImage(@"C:\One\zeta.jpg", "Zeta.jpg"),
            CreateImage(@"C:\One\duplicate.jpg", "Duplicate.jpg")
        };
        var second = new List<ImageFile>
        {
            CreateImage(@"C:\Two\alpha.jpg", "alpha.jpg"),
            CreateImage(@"C:\ONE\DUPLICATE.jpg", "Duplicate.jpg")
        };

        var snapshot = FolderSnapshotBuilder.CreateMergedSnapshot(
            new[] { @"C:\One", @"C:\Two" },
            new[] { first, second });

        Assert.Equal(3, snapshot.Images.Count);
        Assert.Equal("alpha.jpg", snapshot.Images[0].FileName);
        Assert.Equal("Duplicate.jpg", snapshot.Images[1].FileName);
        Assert.Equal("Zeta.jpg", snapshot.Images[2].FileName);
        Assert.Equal(@"merged::C:\One|C:\Two", snapshot.ViewStateKey);
    }

    private static ImageFile CreateImage(string path, string fileName)
    {
        return new ImageFile
        {
            FileName = fileName,
            FilePath = path
        };
    }
}
