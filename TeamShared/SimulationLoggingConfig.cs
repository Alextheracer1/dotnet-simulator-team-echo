using System;
using System.IO;

namespace TeamShared.Simulation;

/// <summary>
/// Centralized, opt-in CSV logging path resolution for all Energy Twin simulators.
/// Disabled by default so simulators do not create stray folders unless explicitly requested
/// via <c>SIMULATION_CSV_LOGGING=true</c> or <c>SIMULATION_LOG_DIR=&lt;path&gt;</c>.
/// </summary>
public static class SimulationLoggingConfig
{
    public const string CsvLoggingEnabledEnvVar = "SIMULATION_CSV_LOGGING";
    public const string LogDirectoryEnvVar = "SIMULATION_LOG_DIR";
    public const string DefaultLogDirectory = "logs";

    /// <summary>
    /// Resolves the unified CSV output path for a simulator, or returns <c>null</c> when CSV logging is disabled.
    /// </summary>
    public static string? ResolveCsvLogPath(string simulatorFolderName, string fileName)
    {
        return ResolveCsvLogPath(
            simulatorFolderName,
            fileName,
            Environment.GetEnvironmentVariable(CsvLoggingEnabledEnvVar),
            Environment.GetEnvironmentVariable(LogDirectoryEnvVar));
    }

    /// <summary>
    /// Testable overload resolving the unified CSV output path from explicit environment values.
    /// </summary>
    public static string? ResolveCsvLogPath(
        string simulatorFolderName,
        string fileName,
        string? csvLoggingEnabledValue,
        string? logDirectoryValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(simulatorFolderName);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var hasExplicitFlag = TryParseBool(csvLoggingEnabledValue, out var explicitEnabled);
        var hasCustomDir = !string.IsNullOrWhiteSpace(logDirectoryValue);

        var isEnabled = hasExplicitFlag
            ? explicitEnabled
            : hasCustomDir;

        if (!isEnabled)
        {
            return null;
        }

        var baseDirectory = hasCustomDir
            ? logDirectoryValue!.Trim()
            : DefaultLogDirectory;

        var safeFolder = SanitizePathSegment(simulatorFolderName);
        var safeFile = SanitizePathSegment(fileName);
        return Path.Combine(baseDirectory, safeFolder, safeFile);
    }

    public static bool IsCsvLoggingEnabled()
    {
        var flag = Environment.GetEnvironmentVariable(CsvLoggingEnabledEnvVar);
        var dir = Environment.GetEnvironmentVariable(LogDirectoryEnvVar);
        return TryParseBool(flag, out var explicitEnabled)
            ? explicitEnabled
            : !string.IsNullOrWhiteSpace(dir);
    }

    private static bool TryParseBool(string? value, out bool parsed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = false;
            return false;
        }

        var trimmed = value.Trim();
        if (bool.TryParse(trimmed, out parsed))
            return true;

        if (trimmed is "1" or "yes" or "YES" or "on" or "ON")
        {
            parsed = true;
            return true;
        }

        if (trimmed is "0" or "no" or "NO" or "off" or "OFF")
        {
            parsed = false;
            return true;
        }

        parsed = false;
        return false;
    }

    private static string SanitizePathSegment(string value)
    {
        var trimmed = value.Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(invalid, '_');
        }

        return trimmed.Replace(' ', '_');
    }
}
