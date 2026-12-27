using System;
using System.IO;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

/// <summary>
/// Unit tests for the ThumbnailService
/// </summary>
public class ThumbnailServiceTests
{
    [Theory]
    [InlineData("small", 150)]
    [InlineData("Small", 150)]
    [InlineData("SMALL", 150)]
    [InlineData("medium", 300)]
    [InlineData("Medium", 300)]
    [InlineData("large", 500)]
    [InlineData("Large", 500)]
    public void GetThumbnailSizePixels_ReturnsCorrectSize(string sizeString, int expectedSize)
    {
        // Act
        var result = ThumbnailService.GetThumbnailSizePixels(sizeString);

        // Assert
        Assert.Equal(expectedSize, result);
    }

    [Fact]
    public void GetThumbnailSizePixels_ReturnsDefaultForUnknownSize()
    {
        // Act
        var result = ThumbnailService.GetThumbnailSizePixels("unknown");

        // Assert
        Assert.Equal(300, result); // Default is medium
    }

    [Fact]
    public void GenerateThumbnailData_DoesNotCachePlaceholder_WhenWebMExtractionReturnsNull()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DaisyViewTests_" + Guid.NewGuid().ToString("N"));
        var cacheDir = Path.Combine(tempRoot, "cache");
        var videoPath = Path.Combine(tempRoot, "clip.webm");
        Directory.CreateDirectory(tempRoot);
        File.WriteAllBytes(videoPath, new byte[] { 1, 2, 3, 4 });

        try
        {
            var settings = new SettingsService(Path.Combine(tempRoot, "settings"));
            var logging = new LoggingService(settings);
            int calls = 0;
            try
            {
                using var service = new ThumbnailService(
                    logging,
                    cacheDir,
                    (_, _) =>
                    {
                        calls++;
                        return null;
                    });

                var imageFile = new ImageFile { FileName = "clip.webm", FilePath = videoPath, IsVideo = true };

                var first = service.GenerateThumbnailData(imageFile);
                var second = service.GenerateThumbnailData(imageFile);

                Assert.NotNull(first);
                Assert.NotNull(second);
                Assert.Equal(2, calls);
                Assert.Empty(Directory.GetFiles(cacheDir, "*.jpg"));
            }
            finally
            {
                logging.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public void GenerateThumbnailData_CachesRealWebMThumbnailBytes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DaisyViewTests_" + Guid.NewGuid().ToString("N"));
        var cacheDir = Path.Combine(tempRoot, "cache");
        var videoPath = Path.Combine(tempRoot, "clip.webm");
        Directory.CreateDirectory(tempRoot);
        File.WriteAllBytes(videoPath, new byte[] { 1, 2, 3, 4 });

        var expectedBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x42, 0x43 };

        try
        {
            var settings = new SettingsService(Path.Combine(tempRoot, "settings"));
            var logging = new LoggingService(settings);
            int calls = 0;
            try
            {
                using var service = new ThumbnailService(
                    logging,
                    cacheDir,
                    (_, _) =>
                    {
                        calls++;
                        return expectedBytes;
                    });

                var imageFile = new ImageFile { FileName = "clip.webm", FilePath = videoPath, IsVideo = true };

                var first = service.GenerateThumbnailData(imageFile);
                var second = service.GenerateThumbnailData(imageFile);

                Assert.Equal(expectedBytes, first);
                Assert.Equal(expectedBytes, second);
                Assert.Equal(1, calls);
                Assert.Single(Directory.GetFiles(cacheDir, "*.jpg"));
            }
            finally
            {
                logging.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, true);
        }
    }
}
