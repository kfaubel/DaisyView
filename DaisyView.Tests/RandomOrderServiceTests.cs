using System;
using System.Collections.Generic;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class RandomOrderServiceTests
{
    [Fact]
    public void HaveSameItems_IgnoresOrderAndUsesComparer()
    {
        Assert.True(RandomOrderService.HaveSameItems(
            new List<string> { "A.jpg", "B.jpg" },
            new List<string> { "b.JPG", "a.jpg" },
            StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void CreateShuffledOrder_PreservesEveryItem()
    {
        var original = new List<string> { "one.jpg", "two.jpg", "three.jpg" };

        var shuffled = RandomOrderService.CreateShuffledOrder(original);

        Assert.Equal(original.Count, shuffled.Count);
        Assert.All(original, item => Assert.Contains(item, shuffled));
    }

    [Fact]
    public void ReorderByFileName_AppendsMissingImages()
    {
        var one = CreateImage("one.jpg", "C:\\One\\one.jpg");
        var two = CreateImage("two.jpg", "C:\\Two\\two.jpg");
        var images = new List<ImageFile> { one, two };

        var result = RandomOrderService.ReorderByFileName(
            images,
            new List<string> { "two.jpg" });

        Assert.Collection(
            result,
            image => Assert.Same(two, image),
            image => Assert.Same(one, image));
    }

    [Fact]
    public void ReorderByFilePath_PreservesMissingImages()
    {
        var one = CreateImage("one.jpg", "C:\\One\\one.jpg");
        var two = CreateImage("two.jpg", "C:\\Two\\two.jpg");
        var images = new List<ImageFile> { one, two };

        var result = RandomOrderService.ReorderByFilePath(
            images,
            new List<string> { "C:\\Two\\two.jpg" });

        Assert.Collection(
            result,
            image => Assert.Same(two, image),
            image => Assert.Same(one, image));
    }

    private static ImageFile CreateImage(string fileName, string filePath)
    {
        return new ImageFile
        {
            FileName = fileName,
            FilePath = filePath
        };
    }
}
