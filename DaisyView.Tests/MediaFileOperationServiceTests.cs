using System;
using System.IO;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class MediaFileOperationServiceTests
{
    [Fact]
    public void GetUniqueDestinationPath_AppendsNumericSuffixWhenDestinationExists()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "source.jpg");
            var destinationFolder = Path.Combine(root, "destination");
            Directory.CreateDirectory(destinationFolder);
            File.WriteAllText(source, "source");
            File.WriteAllText(Path.Combine(destinationFolder, "source.jpg"), "existing");

            var result = MediaFileOperationService.GetUniqueDestinationPath(
                source,
                destinationFolder);

            Assert.Equal(
                Path.Combine(destinationFolder, "source_1.jpg"),
                result);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void CopyFilesToFolder_CopiesAndReportsSuccess()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "source.jpg");
            var destination = Path.Combine(root, "destination");
            Directory.CreateDirectory(destination);
            File.WriteAllText(source, "source");

            var result = MediaFileOperationService.CopyFilesToFolder(
                new[] { source },
                destination);

            Assert.Equal(1, result.ProcessedCount);
            Assert.Empty(result.Failures);
            Assert.True(File.Exists(Path.Combine(destination, "source.jpg")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void MoveFilesToFolder_MovesAndRemovesSource()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "source.jpg");
            var destination = Path.Combine(root, "destination");
            Directory.CreateDirectory(destination);
            File.WriteAllText(source, "source");

            var result = MediaFileOperationService.MoveFilesToFolder(
                new[] { source },
                destination);

            Assert.Equal(1, result.ProcessedCount);
            Assert.Empty(result.Failures);
            Assert.False(File.Exists(source));
            Assert.True(File.Exists(Path.Combine(destination, "source.jpg")));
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
            "DaisyViewTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
