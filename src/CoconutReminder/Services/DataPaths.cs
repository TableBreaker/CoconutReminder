using System.IO;

namespace CoconutReminder.Services;

public sealed class DataPaths
{
    public const string DataDirEnvVar = "COCONUT_REMINDER_DATA_DIR";
    public const string LegacyCoconutDataDirEnvVar = "COCONUT_DATA_DIR";
    public const string LegacyRepoBubblesDataDirEnvVar = "REPO_BUBBLES_DATA_DIR";

    public const string PortEnvVar = "COCONUT_REMINDER_PORT";
    public const string LegacyCoconutPortEnvVar = "COCONUT_PORT";
    public const string LegacyRepoBubblesPortEnvVar = "REPO_BUBBLES_PORT";
    public const int DefaultPort = 17890;

    public const string AppFolderName = "CoconutReminder";
    public static readonly string[] LegacyAppFolderNames = ["Coconut", "RepoBubbles"];
    private static readonly string[] MigratableFileNames = ["tasks.json", "tags.json", "window-state.json", "repos.json"];

    public string DataDirectory { get; }
    public bool IsDefaultDirectory { get; }
    public string TasksFilePath => Path.Combine(DataDirectory, "tasks.json");
    public string TagsFilePath => Path.Combine(DataDirectory, "tags.json");
    public string ReposFilePath => Path.Combine(DataDirectory, "repos.json");
    public string WindowStateFilePath => Path.Combine(DataDirectory, "window-state.json");

    public DataPaths(string? overrideDirectory = null, Func<string, string?>? getEnv = null)
    {
        var envLookup = getEnv ?? Environment.GetEnvironmentVariable;

        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            DataDirectory = Path.GetFullPath(overrideDirectory.Trim());
            IsDefaultDirectory = false;
        }
        else
        {
            var envDir = envLookup(DataDirEnvVar);
            if (string.IsNullOrWhiteSpace(envDir))
            {
                envDir = envLookup(LegacyCoconutDataDirEnvVar);
            }
            if (string.IsNullOrWhiteSpace(envDir))
            {
                envDir = envLookup(LegacyRepoBubblesDataDirEnvVar);
            }

            if (!string.IsNullOrWhiteSpace(envDir))
            {
                DataDirectory = Path.GetFullPath(envDir.Trim());
                IsDefaultDirectory = false;
            }
            else
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                DataDirectory = Path.Combine(localAppData, AppFolderName);
                IsDefaultDirectory = true;
            }
        }
    }

    public void EnsureDirectoryExists()
    {
        Directory.CreateDirectory(DataDirectory);
    }

    /// <summary>
    /// Losslessly migrates tasks.json, tags.json, window-state.json, and repos.json from
    /// legacy directories (%LocalAppData%\Coconut first, then %LocalAppData%\RepoBubbles)
    /// when target files do not yet exist or are empty. Source directories are preserved.
    /// </summary>
    public bool MigrateFromLegacyIfNeeded(string? legacyDirectoryOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(legacyDirectoryOverride))
        {
            return MigrateFromLegacyDirectories([legacyDirectoryOverride]);
        }

        if (!IsDefaultDirectory)
        {
            return false;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = LegacyAppFolderNames.Select(name => Path.Combine(localAppData, name));
        return MigrateFromLegacyDirectories(candidates);
    }

    public bool MigrateFromLegacyDirectories(IEnumerable<string> candidateLegacyDirs)
    {
        bool migratedAny = false;

        foreach (var rawDir in candidateLegacyDirs)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                continue;
            }

            string legacyDir;
            try
            {
                legacyDir = Path.GetFullPath(rawDir.Trim());
            }
            catch
            {
                continue;
            }

            if (string.Equals(legacyDir, DataDirectory, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(legacyDir))
            {
                continue;
            }

            try
            {
                foreach (var fileName in MigratableFileNames)
                {
                    var sourcePath = Path.Combine(legacyDir, fileName);
                    var targetPath = Path.Combine(DataDirectory, fileName);
                    if (CopyFileIfTargetMissingOrEmpty(sourcePath, targetPath))
                    {
                        migratedAny = true;
                    }
                }
            }
            catch
            {
                // Never block startup if legacy migration hits an IO error
            }
        }

        return migratedAny;
    }

    private bool CopyFileIfTargetMissingOrEmpty(string sourcePath, string targetPath)
    {
        if (!File.Exists(sourcePath))
        {
            return false;
        }

        if (File.Exists(targetPath))
        {
            try
            {
                if (new FileInfo(targetPath).Length > 0)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        EnsureDirectoryExists();
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            File.Move(tempPath, targetPath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // ignore cleanup failure
            }
            return false;
        }
    }

    public static int ResolvePort(int? overridePort = null, Func<string, string?>? getEnv = null)
    {
        if (overridePort is >= 0 and <= 65535)
        {
            return overridePort.Value;
        }

        var envLookup = getEnv ?? Environment.GetEnvironmentVariable;

        if (TryParsePort(envLookup(PortEnvVar), out var primaryPort))
        {
            return primaryPort;
        }

        if (TryParsePort(envLookup(LegacyCoconutPortEnvVar), out var coconutPort))
        {
            return coconutPort;
        }

        if (TryParsePort(envLookup(LegacyRepoBubblesPortEnvVar), out var legacyPort))
        {
            return legacyPort;
        }

        return DefaultPort;
    }

    private static bool TryParsePort(string? raw, out int port)
    {
        if (!string.IsNullOrWhiteSpace(raw) &&
            int.TryParse(raw.Trim(), out var parsed) &&
            parsed is >= 1 and <= 65535)
        {
            port = parsed;
            return true;
        }

        port = 0;
        return false;
    }
}
