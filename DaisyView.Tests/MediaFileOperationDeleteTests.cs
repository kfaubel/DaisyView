using System;
using System.IO;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class MediaFileOperationDeleteTests
{
    [Fact]
    public void DeleteFilesToRecycleBin_IgnoresMissingFiles()
    {
        var missingPath = Path.Combine(
            Path.GetTempPath(),
            "DaisyViewTests",
            Guid.NewGuid().ToString("N"),
            "missing.jpg");

        var result = MediaFileOperationService.DeleteFilesToRecycleBin(
            new[] { missingPath });

        Assert.Equal(0, result.ProcessedCount);
        Assert.Empty(result.Failures);
    }
}
