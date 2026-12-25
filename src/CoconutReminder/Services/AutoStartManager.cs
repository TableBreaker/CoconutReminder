using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class AutoStartManager
{
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "CoconutReminder";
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
        var candidates = legacyValueNames ?? LegacyMigrationService.PreviousNames;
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

    // A Run value name alone is not proof of ownership, especially for "Coconut".
    // Recognize only the executable and switches written by our launchers.
    private static bool IsOwnedCommand(object? value, string appName)
    {
        if (value is not string command)
        {
            return false;
        }

        var match = Regex.Match(command.Trim(),
            """^(?:"(?<exe>[^"]+)"|(?<exe>[^\s"]+))\s+--autostart(?:\s+--port(?:=|\s+)(?<port>[0-9]{1,5}))?$""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var exe = match.Groups["exe"].Value;
        if (!match.Success || !Path.IsPathFullyQualified(exe) ||
            !Path.GetFileName(exe).Equals($"{appName}.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Older registrations may include a port. Migration drops it from the new command.
        return !match.Groups["port"].Success || ushort.TryParse(match.Groups["port"].Value, out _);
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
            if (IsOwnedCommand(key.GetValue(legacyName), legacyName))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsEnabled() => IsOwnedCommand(GetRegisteredCommand(), DefaultValueName);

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

        var command = BuildCommand(resolved);
        if (!IsOwnedCommand(command, DefaultValueName))
        {
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true);
        if (key is null || (key.GetValue(_valueName) is { } current && !IsOwnedCommand(current, DefaultValueName)))
        {
            return;
        }

        key.SetValue(_valueName, command, RegistryValueKind.String);
        RemoveLegacyEntries(key);
    }

    public void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (IsOwnedCommand(key.GetValue(_valueName), DefaultValueName))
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
            if (IsOwnedCommand(writableKey.GetValue(legacyName), legacyName))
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
        }
        else
        {
            Disable();
        }

        bool actual = IsEnabled();
        if (actual == enabled)
        {
            state.AutoStartInitialized = true;
            state.AutoStartUserDisabled = !enabled;
            persistence.SaveWindowState(state);
        }
        return actual;
    }

    public bool EnsureFirstRunAutoStartForReleaseExe(WindowStateData state, PersistenceService persistence, string? exePath = null)
    {
        var resolved = ResolveExecutablePath(exePath);
        if (string.IsNullOrWhiteSpace(resolved) || !IsReleasePackagedExecutable(resolved))
        {
            return IsEnabled();
        }

        // New installs and entries removed outside the app stay off. Only migrate existing registrations.
        var current = GetRegisteredCommand();
        bool enabled = IsOwnedCommand(current, DefaultValueName);
        bool hasLegacy = HasLegacyEntry();
        if (state.AutoStartUserDisabled)
        {
            if (hasLegacy) RemoveLegacyEntries();
            return enabled;
        }
        if (!enabled && !hasLegacy)
        {
            return false;
        }

        if (hasLegacy || !string.Equals(current, BuildCommand(resolved), StringComparison.OrdinalIgnoreCase))
        {
            Enable(resolved);
            enabled = IsEnabled();
        }
        if (enabled && !state.AutoStartInitialized)
        {
            state.AutoStartInitialized = true;
            persistence.SaveWindowState(state);
        }
        return enabled;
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
