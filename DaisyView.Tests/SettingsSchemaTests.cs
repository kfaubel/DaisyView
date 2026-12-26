using System;
using System.IO;
using DaisyView.Models;
using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class SettingsSchemaTests
{
    [Fact]
    public void LoadSettings_MissingSchemaMigratesToVersionOne()
    {
        var folder = CreateTempDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(folder, "settings.json"),
                "{\"Theme\":\"Dark\",\"FavoriteFolders\":[]}");

            var settings = new SettingsService(folder).GetSettings();

            Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void SaveAndLoad_PreservesSettings()
    {
        var folder = CreateTempDirectory();
        try
        {
            var service = new SettingsService(folder);
            service.UpdateSetting(settings =>
            {
                settings.Theme = "Light";
                settings.TreeViewWidth = 333;
            });

            var reloaded = new SettingsService(folder).GetSettings();

            Assert.Equal("Light", reloaded.Theme);
            Assert.Equal(333, reloaded.TreeViewWidth);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void SaveSettings_RemovesTemporaryFile()
    {
        var folder = CreateTempDirectory();
        try
        {
            var service = new SettingsService(folder);
            service.SaveSettings();

            Assert.True(File.Exists(Path.Combine(folder, "settings.json")));
            Assert.Empty(
                Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "DaisyViewSettingsTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
