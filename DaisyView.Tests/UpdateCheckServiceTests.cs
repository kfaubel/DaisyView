using Xunit;
using System.Text.Json;
using DaisyView.Models;
using DaisyView.Services;

namespace DaisyView.Tests;

/// <summary>
/// Unit tests for the UpdateCheckService
/// </summary>
public class UpdateCheckServiceTests
{
    #region Basic Version Comparison Tests

    [Theory]
    [InlineData("1.0.0", "1.0.1", true)]
    [InlineData("1.0.0", "1.1.0", true)]
    [InlineData("1.0.0", "2.0.0", true)]
    [InlineData("1.0.1", "1.0.0", false)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("v1.0.0", "v1.0.1", true)]
    public void IsNewerVersion_ReturnsCorrectComparison(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    #endregion

    #region Invalid Version Handling Tests

    [Theory]
    [InlineData("invalid", "1.0.0")]
    [InlineData("1.0.0", "invalid")]
    [InlineData("", "1.0.0")]
    [InlineData("1.0.0", "")]
    [InlineData("abc", "xyz")]
    public void IsNewerVersion_ReturnsFalse_ForInvalidVersions(string current, string newer)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void IsNewerVersion_HandlesNullVersions()
    {
        // Act & Assert
        Assert.False(UpdateCheckService.IsNewerVersion(null!, "1.0.0"));
        Assert.False(UpdateCheckService.IsNewerVersion("1.0.0", null!));
    }

    #endregion

    #region Version Prefix Handling Tests

    [Theory]
    [InlineData("v1.0.0", "v2.0.0", true)]
    [InlineData("V1.0.0", "V1.0.1", true)]
    [InlineData("v1.0.0", "1.0.1", true)]
    [InlineData("1.0.0", "v1.0.1", true)]
    public void IsNewerVersion_HandlesVersionPrefix(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    #endregion

    #region Multi-Part Version Tests

    [Theory]
    [InlineData("1.2.3", "1.2.4", true)]
    [InlineData("1.2.3", "1.3.0", true)]
    [InlineData("1.2.3", "2.0.0", true)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("2.0.0", "1.9.9", false)]
    public void IsNewerVersion_ComparesAllVersionParts(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0.0.0", "1.0.0.1", true)]
    [InlineData("1.0.0.0", "1.0.0.0", false)]
    public void IsNewerVersion_HandlesFourPartVersions(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    #endregion

    #region Edge Cases

    [Theory]
    [InlineData("0.0.1", "0.0.2", true)]
    [InlineData("0.1.0", "0.2.0", true)]
    [InlineData("10.0.0", "9.9.9", false)]
    [InlineData("1.10.0", "1.9.0", false)]
    public void IsNewerVersion_HandlesEdgeCases(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1.0", "1.1", true)]
    [InlineData("1.0", "2.0", true)]
    public void IsNewerVersion_HandlesTwoPartVersionStrings(string current, string newer, bool expected)
    {
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("1", "2")]
    [InlineData("a", "b")]
    public void IsNewerVersion_ReturnsFalse_ForSinglePartVersions(string current, string newer)
    {
        // Single-part versions are not valid semantic versions
        // Act
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        // Assert - should return false as they're not valid versions
        Assert.False(result);
    }

    [Theory]
    [InlineData("2.0.0-alpha.1", "2.0.0", true)]
    [InlineData("2.0.0", "2.0.0-beta.1", false)]
    [InlineData("2.0.0-alpha.1", "2.0.0-alpha.2", true)]
    [InlineData("2.0.0-alpha.2", "2.0.0-alpha.10", true)]
    [InlineData("2.0.0-alpha.1", "2.0.0-beta.1", true)]
    [InlineData("2.0.0-1", "2.0.0-alpha", true)]
    [InlineData("2.0.0-alpha", "2.0.0-alpha.1", true)]
    [InlineData("2.0.0+build.1", "2.0.0+build.2", false)]
    [InlineData("v2.0.0-rc.1+sha.abc", "v2.0.0", true)]
    [InlineData("2.0.0-", "2.0.1")]
    [InlineData("2.0.0-alpha..1", "2.0.1")]
    public void IsNewerVersion_HandlesSemVerPreReleaseAndBuildMetadata(string current, string newer, bool expected = false)
    {
        var result = UpdateCheckService.IsNewerVersion(current, newer);

        Assert.Equal(expected, result);
    }

    #endregion

    #region GitHub JSON Mapping Tests

    [Fact]
    public void GitHubRelease_DeserializesSnakeCaseFields()
    {
        // Arrange
        const string releaseJson = """
        {
          "tag_name": "v1.5.1",
          "name": "DaisyView 1.5.1",
          "body": "Release notes",
          "html_url": "https://github.com/kfaubel/DaisyView/releases/tag/v1.5.1",
          "prerelease": false,
          "published_at": "2026-12-21T18:00:00Z",
          "assets": [
            {
              "name": "DaisyView-Setup-v1.5.1.exe",
              "browser_download_url": "https://github.com/kfaubel/DaisyView/releases/download/v1.5.1/DaisyView-Setup-v1.5.1.exe",
              "content_type": "application/vnd.microsoft.portable-executable",
              "size": 12345678
            }
          ]
        }
        """;

        // Act
        var release = JsonSerializer.Deserialize<GitHubRelease>(releaseJson);

        // Assert
        Assert.NotNull(release);
        Assert.Equal("v1.5.1", release!.TagName);
        Assert.Equal("DaisyView 1.5.1", release.Name);
        Assert.Equal("https://github.com/kfaubel/DaisyView/releases/tag/v1.5.1", release.HtmlUrl);
        Assert.False(release.Prerelease);
        Assert.Single(release.Assets);
        Assert.Equal("DaisyView-Setup-v1.5.1.exe", release.Assets[0].Name);
        Assert.Contains("/download/v1.5.1/", release.Assets[0].BrowserDownloadUrl);
    }

    #endregion
}
