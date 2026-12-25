using System.IO;
using System.Text;
using System.Text.Json;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class PersistenceService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly DataPaths _paths;
    private readonly bool _strictReads;
    private readonly object _fileLock = new();

    public PersistenceService(DataPaths paths, bool strictReads = false)
    {
        _paths = paths;
        _strictReads = strictReads;
    }

    public DataPaths Paths => _paths;

    public TaskStorageDocument LoadTasks()
    {
        lock (_fileLock)
        {
            if (!File.Exists(_paths.TasksFilePath))
            {
                return new TaskStorageDocument();
            }

            try
            {
                var json = File.ReadAllText(_paths.TasksFilePath, Encoding.UTF8);
                if (!_strictReads && string.IsNullOrWhiteSpace(json))
                {
                    return new TaskStorageDocument();
                }

                var doc = JsonSerializer.Deserialize<TaskStorageDocument>(json, JsonOptions);
                if (_strictReads && (doc?.Active is null || doc.Archived is null))
                    throw new InvalidDataException("Unable to read tasks.json.");
                return doc ?? new TaskStorageDocument();
            }
            catch when (!_strictReads)
            {
                // Preserve corrupted file for diagnostics rather than silently wiping
                TryBackupCorruptedFile(_paths.TasksFilePath);
                return new TaskStorageDocument();
            }
        }
    }

    public void SaveTasks(TaskStorageDocument document)
    {
        document.SavedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(document, JsonOptions);
        WriteAtomicText(_paths.TasksFilePath, json);
    }

    public TagStorageDocument? LoadTagsIfExists()
    {
        lock (_fileLock)
        {
            if (!File.Exists(_paths.TagsFilePath))
            {
                return null;
            }

            try
            {
                var json = File.ReadAllText(_paths.TagsFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new TagStorageDocument();
                }

                var doc = JsonSerializer.Deserialize<TagStorageDocument>(json, JsonOptions);
                return doc ?? new TagStorageDocument();
            }
            catch
            {
                TryBackupCorruptedFile(_paths.TagsFilePath);
                return null;
            }
        }
    }

    public void SaveTags(TagStorageDocument document)
    {
        document.SavedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(document, JsonOptions);
        WriteAtomicText(_paths.TagsFilePath, json);
    }

    public RepoStorageDocument? LoadReposIfExists()
    {
        lock (_fileLock)
        {
            if (!File.Exists(_paths.ReposFilePath))
            {
                return null;
            }

            try
            {
                var json = File.ReadAllText(_paths.ReposFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new RepoStorageDocument();
                }

                var doc = JsonSerializer.Deserialize<RepoStorageDocument>(json, JsonOptions);
                return doc ?? new RepoStorageDocument();
            }
            catch when (!_strictReads)
            {
                TryBackupCorruptedFile(_paths.ReposFilePath);
                return null;
            }
        }
    }

    public void SaveRepos(RepoStorageDocument document)
    {
        document.SavedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(document, JsonOptions);
        WriteAtomicText(_paths.ReposFilePath, json);
    }

    public WindowStateData LoadWindowState()
    {
        lock (_fileLock)
        {
            if (!File.Exists(_paths.WindowStateFilePath))
            {
                return new WindowStateData();
            }

            try
            {
                var json = File.ReadAllText(_paths.WindowStateFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new WindowStateData();
                }

                return JsonSerializer.Deserialize<WindowStateData>(json, JsonOptions) ?? new WindowStateData();
            }
            catch
            {
                TryBackupCorruptedFile(_paths.WindowStateFilePath);
                return new WindowStateData();
            }
        }
    }

    public void SaveWindowState(WindowStateData state)
    {
        var json = JsonSerializer.Serialize(state, JsonOptions);
        WriteAtomicText(_paths.WindowStateFilePath, json);
    }

    public void WriteAtomicText(string targetPath, string content)
    {
        lock (_fileLock)
        {
            _paths.EnsureDirectoryExists();
            var dir = Path.GetDirectoryName(targetPath)!;
            Directory.CreateDirectory(dir);

            var tempPath = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);

            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                const int maxRetries = 4;
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Move(tempPath, targetPath, overwrite: true);
                        break;
                    }
                    catch (IOException) when (attempt < maxRetries)
                    {
                        Thread.Sleep(25 * attempt);
                    }
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore cleanup error */ }
                }
            }
        }
    }

    private static void TryBackupCorruptedFile(string filePath)
    {
        try
        {
            var backup = $"{filePath}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Copy(filePath, backup, overwrite: true);
        }
        catch
        {
            // ignore
        }
    }
}
