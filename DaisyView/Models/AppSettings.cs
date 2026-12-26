using System;
using System.Collections.Generic;
using DaisyView.Constants;

namespace DaisyView.Models;

/// <summary>
/// Represents application settings that persist between sessions.
/// Settings are stored in JSON format in AppData\Local\DaisyView
/// </summary>
public class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Settings schema version for migration and forward compatibility.
    /// </summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// The theme to use: "Light", "Dark", or "System"
    /// </summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>
    /// The last active folder path
    /// </summary>
    public string? LastActiveFolderPath { get; set; }

    /// <summary>
    /// Logging level: "Trace", "Information", "Warning", "Error"
    /// </summary>
    public string LoggingLevel { get; set; } = "Trace";

    /// <summary>
    /// List of favorite folder paths
    /// </summary>
    public List<string> FavoriteFolders { get; set; } = new();

    /// <summary>
    /// Thumbnail width preset: "Small" (150), "Medium" (300), "Large" (500)
    /// </summary>
    public string ThumbnailSize { get; set; } = AppConstants.ThumbnailSizes.Medium;

    /// <summary>
    /// Thumbnail aspect ratio: "16:9", "4:3", or "1:1"
    /// </summary>
    public string ThumbnailAspectRatio { get; set; } = AppConstants.ThumbnailAspectRatios.Widescreen16x9;

    /// <summary>
    /// Stores random sort order for each folder (key: folder path, value: list of file names in random order)
    /// </summary>
    public Dictionary<string, List<string>> RandomOrderCache { get; set; } = new();

    /// <summary>
    /// Tracks which folders have random sorting enabled
    /// </summary>
    public List<string> RandomEnabledFolders { get; set; } = new();

    /// <summary>
    /// Tracks the last active image file name for each visited folder (key: folder path, value: file name)
    /// </summary>
    public Dictionary<string, string> LastActiveImagePerFolder { get; set; } = new();

    /// <summary>
    /// Maximum video cache size in bytes (default: 20 GB)
    /// </summary>
    public long VideoCacheMaxSizeBytes { get; set; } = AppConstants.Timing.DefaultCacheMaxSizeBytes;

    /// <summary>
    /// Maximum age of cache files in hours (default: 30 days = 720 hours)
    /// </summary>
    public long VideoCacheMaxAgeHours { get; set; } = AppConstants.Timing.DefaultCacheMaxAgeHours;

    /// <summary>
    /// Last window width in pixels
    /// </summary>
    public double WindowWidth { get; set; } = AppConstants.WindowDefaults.Width;

    /// <summary>
    /// Last window height in pixels
    /// </summary>
    public double WindowHeight { get; set; } = AppConstants.WindowDefaults.Height;

    /// <summary>
    /// Last window left position (X coordinate)
    /// </summary>
    public double WindowLeft { get; set; } = 0;

    /// <summary>
    /// Last window top position (Y coordinate)
    /// </summary>
    public double WindowTop { get; set; } = 0;

    /// <summary>
    /// Window state: Normal, Maximized, or Minimized
    /// </summary>
    public string WindowState { get; set; } = AppConstants.WindowDefaults.State;

    /// <summary>
    /// Width of the tree view panel in pixels
    /// </summary>
    public double TreeViewWidth { get; set; } = 250;

    /// <summary>
    /// GitHub owner used for update checks.
    /// </summary>
    public string UpdateGitHubOwner { get; set; } = "kfaubel";

    /// <summary>
    /// GitHub repository name used for update checks.
    /// </summary>
    public string UpdateGitHubRepo { get; set; } = "DaisyView";
}
