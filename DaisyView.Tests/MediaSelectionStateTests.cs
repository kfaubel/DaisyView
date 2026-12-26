using System.Collections.Generic;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class MediaSelectionStateTests
{
    [Fact]
    public void Toggle_MarksThenUnmarksImage()
    {
        var image = CreateImage("image.jpg");

        MediaSelectionState.ToggleMarked(image);
        Assert.True(image.IsMarked);

        MediaSelectionState.ToggleMarked(image);
        Assert.False(image.IsMarked);
    }

    [Fact]
    public void SelectAll_MarksEveryImage()
    {
        var images = new[] { CreateImage("one.jpg"), CreateImage("two.jpg") };

        MediaSelectionState.SelectAll(images);

        Assert.All(images, image => Assert.True(image.IsMarked));
    }

    [Fact]
    public void InvertSelection_ReversesEveryMark()
    {
        var one = CreateImage("one.jpg");
        var two = CreateImage("two.jpg");
        one.IsMarked = true;

        MediaSelectionState.InvertSelection(new[] { one, two });

        Assert.False(one.IsMarked);
        Assert.True(two.IsMarked);
    }

    [Fact]
    public void SetActive_ClearsOthersAndSetsRequestedImage()
    {
        var one = CreateImage("one.jpg");
        var two = CreateImage("two.jpg");
        one.IsActive = true;

        var active = MediaSelectionState.SetActive(new[] { one, two }, two);

        Assert.False(one.IsActive);
        Assert.True(two.IsActive);
        Assert.Same(two, active);
    }

    [Fact]
    public void SetActiveUsesFirst_WhenRequestedImageIsNull()
    {
        var one = CreateImage("one.jpg");
        var two = CreateImage("two.jpg");

        var active = MediaSelectionState.SetActiveOrFirst(new[] { one, two });

        Assert.True(one.IsActive);
        Assert.False(two.IsActive);
        Assert.Same(one, active);
    }

    private static ImageFile CreateImage(string fileName)
    {
        return new ImageFile
        {
            FileName = fileName,
            FilePath = "C:\\Images\\" + fileName
        };
    }
}
