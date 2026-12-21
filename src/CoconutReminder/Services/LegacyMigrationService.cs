using System.IO;

namespace CoconutReminder.Services;

public static class LegacyMigrationService
{
    internal static IReadOnlyList<string> PreviousNames { get; } = ["Coconut", "RepoBubbles"];
    private static readonly string[] Files = ["tasks.json", "tags.json", "window-state.json", "repos.json"];

    public static bool MigrateFromLegacyIfNeeded(this DataPaths paths)
    {
        if (!paths.IsDefaultDirectory) return false;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return paths.MigrateFromLegacyDirectories(PreviousNames.Select(name => Path.Combine(local, name)));
    }

    public static bool MigrateFromLegacyDirectories(this DataPaths paths, IEnumerable<string> candidates)
    {
        bool migrated = false;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate)) continue;
            foreach (var name in Files)
            {
                var source = Path.Combine(candidate, name);
                var target = Path.Combine(paths.DataDirectory, name);
                if (!File.Exists(source) || Path.GetFullPath(source).Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;

                var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
                try
                {
                    if (File.Exists(target) && new FileInfo(target).Length > 0) continue;
                    paths.EnsureDirectoryExists();
                    File.Copy(source, temporary);
                    File.Move(temporary, target, overwrite: true);
                    migrated = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Leave both the original and any existing destination intact.
                    System.Diagnostics.Trace.TraceWarning("Migration skipped for {0}: {1}", name, ex.Message);
                    try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
        return migrated;
    }
}
