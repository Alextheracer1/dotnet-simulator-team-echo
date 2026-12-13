using System;
using System.Collections.Generic;

namespace TeamShared;

/// <summary>
/// Bitmask flags representing upstream telemetry quality and uncertainty conditions for LB05.
/// Bit 14 (<see cref="MetadataPresent"/>) acts as a positive signed-Int16 marker indicating
/// that Modbus registers 30–34 contain populated LB05 telemetry metadata.
/// </summary>
[Flags]
public enum TelemetryQualityFlags : ushort
{
    None = 0,
    Error = 1 << 0,
    Paused = 1 << 1,
    TimeUncertain = 1 << 2,
    WeatherUncertain = 1 << 3,
    Booting = 1 << 4,
    MetadataPresent = 1 << 14
}

/// <summary>
/// Formats and parses canonical LB05 <c>QualityStatus</c> strings from <see cref="TelemetryQualityFlags"/>.
/// </summary>
public static class TelemetryQualityStatus
{
    public const string Good = "GOOD";
    public const string Booting = "BOOTING";
    public const string Error = "ERR";
    public const string Paused = "P";
    public const string TimeUncertain = "T_UNCERT";
    public const string WeatherUncertain = "W_UNCERT";

    public static TelemetryQualityFlags BuildFlags(
        bool hasError = false,
        bool isPaused = false,
        bool isTimeUncertain = false,
        bool isWeatherUncertain = false,
        bool isBooting = false,
        bool markPresent = true)
    {
        var flags = markPresent ? TelemetryQualityFlags.MetadataPresent : TelemetryQualityFlags.None;

        if (hasError)
            flags |= TelemetryQualityFlags.Error;
        if (isPaused)
            flags |= TelemetryQualityFlags.Paused;
        if (isTimeUncertain)
            flags |= TelemetryQualityFlags.TimeUncertain;
        if (isWeatherUncertain)
            flags |= TelemetryQualityFlags.WeatherUncertain;
        if (isBooting)
            flags |= TelemetryQualityFlags.Booting;

        return flags;
    }

    public static string Format(TelemetryQualityFlags flags)
    {
        var parts = new List<string>(5);

        if ((flags & TelemetryQualityFlags.Error) != 0)
            parts.Add("ERR");
        if ((flags & TelemetryQualityFlags.Paused) != 0)
            parts.Add("P");
        if ((flags & TelemetryQualityFlags.TimeUncertain) != 0)
            parts.Add("T");
        if ((flags & TelemetryQualityFlags.WeatherUncertain) != 0)
            parts.Add("W");
        if ((flags & (TelemetryQualityFlags.TimeUncertain | TelemetryQualityFlags.WeatherUncertain)) != 0)
            parts.Add("UNCERT");

        if (parts.Count == 0)
            return (flags & TelemetryQualityFlags.Booting) != 0 ? Booting : Good;

        return string.Join("_", parts);
    }

    public static string Format(
        bool hasError = false,
        bool isPaused = false,
        bool isTimeUncertain = false,
        bool isWeatherUncertain = false,
        bool isBooting = false)
    {
        return Format(BuildFlags(
            hasError: hasError,
            isPaused: isPaused,
            isTimeUncertain: isTimeUncertain,
            isWeatherUncertain: isWeatherUncertain,
            isBooting: isBooting,
            markPresent: false));
    }

    public static TelemetryQualityFlags Parse(string? qualityStatus)
    {
        if (string.IsNullOrWhiteSpace(qualityStatus))
            return TelemetryQualityFlags.None;

        var normalized = qualityStatus.Trim().ToUpperInvariant();
        if (normalized == Good)
            return TelemetryQualityFlags.None;
        if (normalized == Booting)
            return TelemetryQualityFlags.Booting;

        var flags = TelemetryQualityFlags.None;
        foreach (var token in normalized.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token)
            {
                case "ERR":
                    flags |= TelemetryQualityFlags.Error;
                    break;
                case "P":
                    flags |= TelemetryQualityFlags.Paused;
                    break;
                case "T":
                    flags |= TelemetryQualityFlags.TimeUncertain;
                    break;
                case "W":
                    flags |= TelemetryQualityFlags.WeatherUncertain;
                    break;
                case "BOOTING":
                    flags |= TelemetryQualityFlags.Booting;
                    break;
            }
        }

        return flags;
    }
}

