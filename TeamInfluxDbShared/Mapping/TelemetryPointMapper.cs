using System;
using System.Collections.Generic;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;
using TeamInfluxDbShared.Exceptions;
using TeamRabbitMQShared.Models;

namespace TeamInfluxDbShared.Mapping;

/// <summary>
/// Validates <see cref="DeviceTelemetryMessage"/> payloads and maps them to InfluxDB <see cref="PointData"/>
/// according to the Energy Twin LB05 schema.
/// </summary>
public static class TelemetryPointMapper
{
    public const string MeasurementName = "device_telemetry";

    private sealed record MetricMapping(string FieldName, params string[] CandidateKeys);

    private static readonly IReadOnlyDictionary<string, MetricMapping[]> DeviceMetricMappings =
        new Dictionary<string, MetricMapping[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["charger"] =
            [
                new MetricMapping("soc1_pct", "SOC1"),
                new MetricMapping("soc2_pct", "SOC2"),
                new MetricMapping("port1_power_w", "Port1Power", "Port1PowerWatts"),
                new MetricMapping("port2_power_w", "Port2Power", "Port2PowerWatts")
            ],
            ["battery"] =
            [
                new MetricMapping("battery_soc_pct", "BatterySOC", "SOC"),
                new MetricMapping("battery_voltage_v", "BatteryVoltage", "Voltage"),
                new MetricMapping("battery_current_a", "BatteryCurrent", "Current"),
                new MetricMapping("battery_plugged_devices_n", "BatteryPluggedDevices", "PluggedDevices", "PluggedDevicesCount"),
                new MetricMapping("battery_inflow_kw", "BatteryInflowKW", "InflowKW", "InflowPowerKW", "InflowPower"),
                new MetricMapping("battery_outflow_kw", "BatteryOutflowKW", "OutflowKW", "OutflowPowerKW", "OutflowPower")
            ],
            ["pv"] =
            [
                new MetricMapping("irradiance_wm2", "Irradiance"),
                new MetricMapping("module_temp_c", "Temperature", "ModuleTemp"),
                new MetricMapping("cloud_cover_pct", "CloudCover")
            ],
            ["wind"] =
            [
                new MetricMapping("wind_speed_mps", "WindSpeed"),
                new MetricMapping("rotor_rpm", "RotorRpm"),
                new MetricMapping("pitch_angle_deg", "PitchAngle")
            ]
        };

    public static PointData MapToPoint(DeviceTelemetryMessage telemetry, string runId)
    {
        Validate(telemetry, runId);

        var normalizedDeviceId = telemetry.DeviceId.Trim();
        var normalizedDeviceType = telemetry.DeviceType.Trim().ToLowerInvariant();
        var normalizedRunId = runId.Trim();
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(telemetry.VirtualTime);
        var qualityStatus = ResolveQualityStatus(telemetry);

        var point = PointData
            .Measurement(MeasurementName)
            .Tag("device_id", normalizedDeviceId)
            .Tag("device_type", normalizedDeviceType)
            .Tag("run_id", normalizedRunId)
            .Timestamp(timestamp, WritePrecision.S)
            .Field("sequence_number", telemetry.SequenceNumber)
            .Field("quality_status", qualityStatus)
            .Field("active_power_w", telemetry.ActivePowerWatts)
            .Field("cumulative_energy_kwh", telemetry.CumulativeEnergyKwh)
            .Field("is_on", telemetry.IsOn);

        if (telemetry.DeviceSpecificData is not null &&
            DeviceMetricMappings.TryGetValue(normalizedDeviceType, out var mappings))
        {
            foreach (var mapping in mappings)
            {
                if (TryGetMetric(telemetry.DeviceSpecificData, mapping.CandidateKeys, out var value))
                {
                    if (!double.IsFinite(value))
                    {
                        throw new InvalidTelemetryException(
                            $"Metric '{mapping.FieldName}' for device '{normalizedDeviceId}' must be a finite number (was {value}).",
                            nameof(telemetry));
                    }

                    point = point.Field(mapping.FieldName, value);
                }
            }
        }

        return point;
    }

    public static void Validate(DeviceTelemetryMessage telemetry, string runId)
    {
        if (telemetry is null)
            throw new InvalidTelemetryException("Telemetry message must not be null.", nameof(telemetry));
        if (string.IsNullOrWhiteSpace(runId))
            throw new InvalidTelemetryException("run_id must not be null or empty.", nameof(runId));
        if (string.IsNullOrWhiteSpace(telemetry.DeviceId))
            throw new InvalidTelemetryException("DeviceId must not be null or empty.", nameof(telemetry));
        if (string.IsNullOrWhiteSpace(telemetry.DeviceType))
            throw new InvalidTelemetryException("DeviceType must not be null or empty.", nameof(telemetry));
        if (telemetry.VirtualTime <= 0)
            throw new InvalidTelemetryException(
                $"VirtualTime must be a positive Unix timestamp in seconds (was {telemetry.VirtualTime}).",
                nameof(telemetry));
        if (!double.IsFinite(telemetry.ActivePowerWatts))
            throw new InvalidTelemetryException(
                $"ActivePowerWatts must be finite (was {telemetry.ActivePowerWatts}).",
                nameof(telemetry));
        if (!double.IsFinite(telemetry.CumulativeEnergyKwh))
            throw new InvalidTelemetryException(
                $"CumulativeEnergyKwh must be finite (was {telemetry.CumulativeEnergyKwh}).",
                nameof(telemetry));

        if (telemetry.DeviceSpecificData is not null)
        {
            foreach (var kvp in telemetry.DeviceSpecificData)
            {
                if (!double.IsFinite(kvp.Value))
                {
                    throw new InvalidTelemetryException(
                        $"DeviceSpecificData['{kvp.Key}'] must be finite (was {kvp.Value}).",
                        nameof(telemetry));
                }
            }
        }
    }

    public static string ResolveQualityStatus(DeviceTelemetryMessage telemetry)
    {
        if (!string.IsNullOrWhiteSpace(telemetry.QualityStatus))
            return telemetry.QualityStatus.Trim();

        if (telemetry.OperatingState == 1)
            return "BOOTING";
        if (telemetry.OperatingState == 3 || telemetry.ErrorCode > 0)
            return "ERR";

        return "GOOD";
    }

    private static bool TryGetMetric(
        IReadOnlyDictionary<string, double> metrics,
        string[] candidateKeys,
        out double value)
    {
        foreach (var candidate in candidateKeys)
        {
            if (metrics.TryGetValue(candidate, out value))
                return true;

            foreach (var kvp in metrics)
            {
                if (string.Equals(kvp.Key, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    value = kvp.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
