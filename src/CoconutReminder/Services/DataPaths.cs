using System.IO;

namespace CoconutReminder.Services;

public sealed class DataPaths
{
    public const string DataDirEnvVar = "COCONUT_REMINDER_DATA_DIR";
    public const string LegacyCoconutDataDirEnvVar = "COCONUT_DATA_DIR";
    public const string LegacyRepoBubblesDataDirEnvVar = "REPO_BUBBLES_DATA_DIR";

    public const string AppFolderName = "CoconutReminder";
    public string DataDirectory { get; }
    public bool IsDefaultDirectory { get; }
    public string TasksFilePath => Path.Combine(DataDirectory, "tasks.json");
    public string TagsFilePath => Path.Combine(DataDirectory, "tags.json");
    public string ReposFilePath => Path.Combine(DataDirectory, "repos.json");
    public string WindowStateFilePath => Path.Combine(DataDirectory, "window-state.json");
    public string LogDirectory => Path.Combine(DataDirectory, "logs");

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
}
