using System;
using System.Collections.Generic;
using System.IO;

namespace DaisyView.Services;

public sealed class MediaFileOperationFailure
{
    public MediaFileOperationFailure(string sourcePath, string message)
    {
        SourcePath = sourcePath;
        Message = message;
    }

    public string SourcePath { get; }
    public string Message { get; }
}

public sealed class MediaFileOperationResult
{
    public MediaFileOperationResult(
        int processedCount,
        IReadOnlyList<MediaFileOperationFailure> failures)
    {
        ProcessedCount = processedCount;
        Failures = failures;
    }

    public int ProcessedCount { get; }
    public IReadOnlyList<MediaFileOperationFailure> Failures { get; }
}

/// <summary>
/// Provides copy and move operations with duplicate destination name handling.
/// </summary>
public static class MediaFileOperationService
{
    public static string GetUniqueDestinationPath(
        string sourcePath,
        string destinationFolder)
    {
        var fileName = Path.GetFileName(sourcePath);
        var destinationPath = Path.Combine(destinationFolder, fileName);

        if (!File.Exists(destinationPath)
            || string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
        {
            return destinationPath;
        }

        var nameWithoutExtension = Path.GetFileNameWithoutExtension(sourcePath);
        var extension = Path.GetExtension(sourcePath);
        var suffix = 1;

        do
        {
            destinationPath = Path.Combine(
                destinationFolder,
                $"{nameWithoutExtension}_{suffix}{extension}");
            suffix++;
        }
        while (File.Exists(destinationPath));

        return destinationPath;
    }

    public static MediaFileOperationResult CopyFilesToFolder(
        IEnumerable<string> sourcePaths,
        string destinationFolder)
    {
        var processedCount = 0;
        var failures = new List<MediaFileOperationFailure>();

        foreach (var sourcePath in sourcePaths)
        {
            try
            {
                if (!File.Exists(sourcePath))
                    continue;

                var destinationPath = GetUniqueDestinationPath(
                    sourcePath,
                    destinationFolder);

                if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                File.Copy(sourcePath, destinationPath, overwrite: true);
                processedCount++;
            }
            catch (Exception ex)
            {
                failures.Add(new MediaFileOperationFailure(sourcePath, ex.Message));
            }
        }

        return new MediaFileOperationResult(processedCount, failures);
    }

    public static MediaFileOperationResult MoveFilesToFolder(
        IEnumerable<string> sourcePaths,
        string destinationFolder)
    {
        var processedCount = 0;
        var failures = new List<MediaFileOperationFailure>();

        foreach (var sourcePath in sourcePaths)
        {
            try
            {
                if (!File.Exists(sourcePath))
                    continue;

                var destinationPath = GetUniqueDestinationPath(
                    sourcePath,
                    destinationFolder);

                if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                File.Move(sourcePath, destinationPath, overwrite: true);
                processedCount++;
            }
            catch (Exception ex)
            {
                failures.Add(new MediaFileOperationFailure(sourcePath, ex.Message));
            }
        }

        return new MediaFileOperationResult(processedCount, failures);
    }

    public static MediaFileOperationResult DeleteFilesToRecycleBin(
        IEnumerable<string> sourcePaths)
    {
        var processedCount = 0;
        var failures = new List<MediaFileOperationFailure>();

        foreach (var sourcePath in sourcePaths)
        {
            try
            {
                if (!File.Exists(sourcePath))
                    continue;

                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    sourcePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                processedCount++;
            }
            catch (Exception ex)
            {
                failures.Add(new MediaFileOperationFailure(sourcePath, ex.Message));
            }
        }

        return new MediaFileOperationResult(processedCount, failures);
    }
}
