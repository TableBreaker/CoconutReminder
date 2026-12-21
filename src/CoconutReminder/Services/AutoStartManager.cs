using System.IO;
using Microsoft.Win32;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class AutoStartManager
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "CoconutReminder";
    public static readonly string[] DefaultLegacyValueNames = ["Coconut", "RepoBubbles"];
    public const string AutoStartArg = "--autostart";

    private readonly string _runKeyPath;
    private readonly string _valueName;
    private readonly string[] _legacyValueNames;

    public AutoStartManager(
        string runKeyPath = DefaultRunKeyPath,
        string valueName = DefaultValueName,
        IEnumerable<string>? legacyValueNames = null)
    {
        _runKeyPath = runKeyPath;
        _valueName = valueName;
        var candidates = legacyValueNames ?? DefaultLegacyValueNames;
        _legacyValueNames = candidates
            .Where(name => !string.IsNullOrWhiteSpace(name) &&
                           !string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string? GetRegisteredCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
        return key?.GetValue(_valueName) as string;
    }

    public bool HasLegacyEntry()
    {
        if (_legacyValueNames.Length == 0)
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
        if (key is null)
        {
            return false;
        }

        foreach (var legacyName in _legacyValueNames)
        {
            if (key.GetValue(legacyName) is string s && !string.IsNullOrWhiteSpace(s))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsEnabled()
    {
        var cmd = GetRegisteredCommand();
        return !string.IsNullOrWhiteSpace(cmd);
    }

    public string BuildCommand(string exePath)
    {
        var fullPath = Path.GetFullPath(exePath.Trim().Trim('"'));
        return $"\"{fullPath}\" {AutoStartArg}";
    }

    public void Enable(string? exePath = null)
    {
        var resolved = ResolveExecutablePath(exePath);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        key.SetValue(_valueName, BuildCommand(resolved), RegistryValueKind.String);
        RemoveLegacyEntries(key);
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (key.GetValue(_valueName) is not null)
        {
            key.DeleteValue(_valueName, throwOnMissingValue: false);
        }

        RemoveLegacyEntries(key);
    }

    public void RemoveLegacyEntries()
    {
        if (_legacyValueNames.Length == 0)
        {
            return;
        }

        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
        if (key is not null)
        {
            RemoveLegacyEntries(key);
        }
    }

    private void RemoveLegacyEntries(RegistryKey writableKey)
    {
        foreach (var legacyName in _legacyValueNames)
        {
            if (writableKey.GetValue(legacyName) is not null)
            {
                writableKey.DeleteValue(legacyName, throwOnMissingValue: false);
            }
        }
    }

    public bool SetEnabled(bool enabled, WindowStateData state, PersistenceService persistence, string? exePath = null)
    {
        if (enabled)
        {
            Enable(exePath);
            state.AutoStartInitialized = true;
            state.AutoStartUserDisabled = false;
        }
        else
        {
            Disable();
            state.AutoStartInitialized = true;
            state.AutoStartUserDisabled = true;
        }

        persistence.SaveWindowState(state);
        return IsEnabled();
    }

    public bool EnsureFirstRunAutoStartForReleaseExe(WindowStateData state, PersistenceService persistence, string? exePath = null)
    {
        var resolved = ResolveExecutablePath(exePath);
        if (string.IsNullOrWhiteSpace(resolved) || !IsReleasePackagedExecutable(resolved))
        {
            return IsEnabled();
        }

        // First run of packaged release EXE when user hasn't explicitly disabled auto-start
        if (!state.AutoStartInitialized && !state.AutoStartUserDisabled)
        {
            Enable(resolved);
            state.AutoStartInitialized = true;
            persistence.SaveWindowState(state);
        }
        else if (!state.AutoStartUserDisabled && (IsEnabled() || HasLegacyEntry()))
        {
            // Keep registered path fresh if upgraded from Coconut / RepoBubbles or moved to a newer publish path
            var current = GetRegisteredCommand();
            var expected = BuildCommand(resolved);
            if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase) || HasLegacyEntry())
            {
                Enable(resolved);
            }
        }
        else if (state.AutoStartUserDisabled && HasLegacyEntry())
        {
            RemoveLegacyEntries();
        }

        return IsEnabled();
    }

    public static string? ResolveExecutablePath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath.Trim());
        }

        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return Path.GetFullPath(path);
    }

    public static bool IsReleasePackagedExecutable(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        var fileName = Path.GetFileName(exePath);
        if (!fileName.Equals("CoconutReminder.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Avoid registering Debug build artifacts or test host runs as boot auto-start
        var normalized = exePath.Replace('/', '\\');
        if (normalized.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}
