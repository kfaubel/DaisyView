using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using DaisyView.Models;

namespace DaisyView.Services;

/// <summary>
/// Checks for application updates from GitHub Releases
/// When updates are found, a dialog prompts the user to update
/// Users can skip updates, which will be checked again on next startup
/// </summary>
public class UpdateCheckService
{
    private readonly LoggingService _loggingService;
    private readonly string _githubOwner;
    private readonly string _githubRepo;
    private const string GitHubApiUrl = "https://api.github.com";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public UpdateCheckService(LoggingService loggingService, string githubOwner = "kfaubel", string githubRepo = "DaisyView")
    {
        _loggingService = loggingService;
        _githubOwner = string.IsNullOrWhiteSpace(githubOwner) ? "kfaubel" : githubOwner;
        _githubRepo = string.IsNullOrWhiteSpace(githubRepo) ? "DaisyView" : githubRepo;
    }

    /// <summary>
    /// Checks for a new release on GitHub
    /// Returns the latest release info if available
    /// </summary>
    public async Task<GitHubRelease?> CheckForUpdatesAsync()
    {
        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("User-Agent", "DaisyView");
            client.Timeout = TimeSpan.FromSeconds(2); // 2 second timeout to avoid blocking startup

            var url = $"{GitHubApiUrl}/repos/{_githubOwner}/{_githubRepo}/releases/latest";
            
            var response = await client.GetAsync(url);
            
            if (!response.IsSuccessStatusCode)
            {
                _loggingService.LogInfo("GitHub API returned status {StatusCode} when checking for updates", response.StatusCode);
                return null;
            }

            var contentStream = await response.Content.ReadAsStreamAsync();
            var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(contentStream, JsonOptions);

            if (release == null)
            {
                _loggingService.LogWarning("GitHub update response could not be deserialized into a release object");
                return null;
            }

            if (string.IsNullOrWhiteSpace(release.TagName))
            {
                _loggingService.LogWarning(
                    "GitHub release response missing tag_name. Name={Name}, HtmlUrl={HtmlUrl}",
                    release.Name ?? "(null)",
                    release.HtmlUrl ?? "(null)");
                return null;
            }

            _loggingService.LogInfo("Found latest release: {TagName}", release.TagName);

            return release;
        }
        catch (TaskCanceledException)
        {
            _loggingService.LogInfo("Update check timed out (network issue or slow connection)");
            return null;
        }
        catch (Exception ex)
        {
            _loggingService.LogWarning("Failed to check for updates: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Compares two version strings using SemVer 2.0.0 precedence (also accepting 2- and 4-part numeric versions).
    /// Returns true if newVersion is greater than currentVersion.
    /// </summary>
    public static bool IsNewerVersion(string currentVersion, string newVersion)
    {
        if (!TryParseSemanticVersion(currentVersion, out var current)
            || !TryParseSemanticVersion(newVersion, out var newer))
        {
            return false;
        }

        return newer.CompareTo(current) > 0;
    }

    private readonly record struct ParsedSemVer(
        int Major,
        int Minor,
        int Patch,
        int Revision,
        string[] PreRelease) : IComparable<ParsedSemVer>
    {
        public int CompareTo(ParsedSemVer other)
        {
            var cmp = Major.CompareTo(other.Major);
            if (cmp != 0) return cmp;
            cmp = Minor.CompareTo(other.Minor);
            if (cmp != 0) return cmp;
            cmp = Patch.CompareTo(other.Patch);
            if (cmp != 0) return cmp;
            cmp = Revision.CompareTo(other.Revision);
            if (cmp != 0) return cmp;

            // A version without pre-release identifiers has higher precedence than one with them.
            var thisHasPre = PreRelease.Length > 0;
            var otherHasPre = other.PreRelease.Length > 0;
            if (!thisHasPre && !otherHasPre) return 0;
            if (!thisHasPre) return 1;
            if (!otherHasPre) return -1;

            var minLen = Math.Min(PreRelease.Length, other.PreRelease.Length);
            for (var i = 0; i < minLen; i++)
            {
                var a = PreRelease[i];
                var b = other.PreRelease[i];
                var aIsNum = long.TryParse(a, out var aNum);
                var bIsNum = long.TryParse(b, out var bNum);

                if (aIsNum && bIsNum)
                {
                    cmp = aNum.CompareTo(bNum);
                    if (cmp != 0) return cmp;
                }
                else if (aIsNum != bIsNum)
                {
                    // Numeric identifiers always have lower precedence than non-numeric identifiers.
                    return aIsNum ? -1 : 1;
                }
                else
                {
                    cmp = string.CompareOrdinal(a, b);
                    if (cmp != 0) return cmp;
                }
            }

            return PreRelease.Length.CompareTo(other.PreRelease.Length);
        }
    }

    private static bool TryParseSemanticVersion(string? versionText, out ParsedSemVer parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(versionText))
            return false;

        var text = versionText.Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            text = text[1..];
        }

        // Ignore build metadata (+...) for version precedence.
        var plusIndex = text.IndexOf('+');
        if (plusIndex >= 0)
        {
            text = text[..plusIndex];
        }

        string[] preRelease = Array.Empty<string>();
        var dashIndex = text.IndexOf('-');
        if (dashIndex >= 0)
        {
            var preText = text[(dashIndex + 1)..];
            text = text[..dashIndex];
            if (string.IsNullOrEmpty(preText))
                return false;

            preRelease = preText.Split('.');
            foreach (var identifier in preRelease)
            {
                if (string.IsNullOrEmpty(identifier))
                    return false;

                foreach (var ch in identifier)
                {
                    if (!((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '-'))
                        return false;
                }
            }
        }

        var parts = text.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        var nums = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i]) || !int.TryParse(parts[i], out var value) || value < 0)
                return false;

            nums[i] = value;
        }

        parsed = new ParsedSemVer(nums[0], nums[1], nums[2], nums[3], preRelease);
        return true;
    }

    /// <summary>
    /// Gets the release page URL for a specific release
    /// </summary>
    public string GetReleasePageUrl(string tagName)
    {
        return $"https://github.com/{_githubOwner}/{_githubRepo}/releases/tag/{tagName}";
    }

    /// <summary>
    /// Gets the preferred direct download URL for a release when possible.
    /// Falls back to the release page URL.
    /// </summary>
    public string GetPreferredDownloadUrl(GitHubRelease release)
    {
        if (release == null)
            throw new ArgumentNullException(nameof(release));

        if (release.Assets.Count > 0)
        {
            // Prefer installer-like assets for one-click update.
            var preferred = release.Assets.FirstOrDefault(asset =>
                !string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl)
                && HasPreferredInstallerExtension(asset.Name));

            if (preferred?.BrowserDownloadUrl != null)
                return preferred.BrowserDownloadUrl;

            var firstUsable = release.Assets.FirstOrDefault(asset => !string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl));
            if (firstUsable?.BrowserDownloadUrl != null)
                return firstUsable.BrowserDownloadUrl;
        }

        if (!string.IsNullOrWhiteSpace(release.HtmlUrl))
            return release.HtmlUrl;

        return GetReleasePageUrl(release.TagName ?? string.Empty);
    }

    private static bool HasPreferredInstallerExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        return fileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".msix", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase);
    }
}
