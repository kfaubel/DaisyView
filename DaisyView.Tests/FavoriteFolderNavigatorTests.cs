using System.IO;
using DaisyView.ViewModels;
using Xunit;

namespace DaisyView.Tests;

public class FavoriteFolderNavigatorTests
{
    [Fact]
    public void GetNextFolder_WrapsFromNineToZero()
    {
        var root = CreateTempDirectory();
        try
        {
            var nine = Directory.CreateDirectory(Path.Combine(root, "9")).FullName;
            var zero = Directory.CreateDirectory(Path.Combine(root, "0")).FullName;

            var result = FavoriteFolderNavigator.GetNextFolder(
                root,
                nine);

            Assert.Equal(zero, result);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void GetNextFolder_JumpsToFirstSlotWhenOutsideSlotFolders()
    {
        var root = CreateTempDirectory();
        try
        {
            var one = Directory.CreateDirectory(Path.Combine(root, "1")).FullName;
            Directory.CreateDirectory(Path.Combine(root, "2"));

            var result = FavoriteFolderNavigator.GetNextFolder(
                root,
                Path.Combine(root, "Outside"));

            Assert.Equal(one, result);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void GetNextFolder_ReturnsRootWhenNoSlotsExist()
    {
        var root = CreateTempDirectory();
        try
        {
            var result = FavoriteFolderNavigator.GetNextFolder(
                root,
                null);

            Assert.Equal(root, result);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "DaisyViewFavoriteTests",
            System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
