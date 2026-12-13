using System;
using System.Collections.Generic;
using TeamRabbitMQShared.Models;
using TeamShared;

namespace TeamRabbitMQShared.Helpers;

/// <summary>
/// Enforces the Single-Telemetry-Source / no-duplicate <c>(device_id, VirtualTime)</c> publish invariant
/// in <c>ModbusRabbitMqGateway</c>. Repeated polls with the same <see cref="DeviceTelemetryMessage.VirtualTime"/>
/// and <see cref="DeviceTelemetryMessage.QualityStatus"/> are suppressed, whereas quality transitions
/// on the same timestamp are allowed once and assigned a strictly monotonic sequence number.
/// </summary>
public sealed class TelemetryPublishDeduplicator
{
    private sealed record PublishedState(long VirtualTime, string QualityStatus, long SequenceNumber);

    private readonly object _sync = new();
    private readonly Dictionary<string, PublishedState> _lastPublishedByDevice = new(StringComparer.OrdinalIgnoreCase);

    public bool TryPrepareForPublish(DeviceTelemetryMessage telemetry, out long assignedSequenceNumber)
    {
        assignedSequenceNumber = 0;

        if (telemetry is null || string.IsNullOrWhiteSpace(telemetry.DeviceId) || telemetry.VirtualTime <= 0)
            return false;

        var normalizedDeviceId = telemetry.DeviceId.Trim();
        var normalizedQuality = string.IsNullOrWhiteSpace(telemetry.QualityStatus)
            ? TelemetryQualityStatus.Good
            : telemetry.QualityStatus.Trim();

        lock (_sync)
        {
            if (_lastPublishedByDevice.TryGetValue(normalizedDeviceId, out var last))
            {
                if (last.VirtualTime == telemetry.VirtualTime &&
                    string.Equals(last.QualityStatus, normalizedQuality, StringComparison.Ordinal))
                {
                    return false;
                }

                assignedSequenceNumber = Math.Max(telemetry.SequenceNumber, last.SequenceNumber + 1);
            }
            else
            {
                assignedSequenceNumber = telemetry.SequenceNumber > 0 ? telemetry.SequenceNumber : 1;
            }

            telemetry.SequenceNumber = assignedSequenceNumber;
            telemetry.QualityStatus = normalizedQuality;
            return true;
        }
    }

    public void MarkPublished(DeviceTelemetryMessage telemetry)
    {
        if (telemetry is null || string.IsNullOrWhiteSpace(telemetry.DeviceId) || telemetry.VirtualTime <= 0)
            return;

        var normalizedDeviceId = telemetry.DeviceId.Trim();
        var normalizedQuality = string.IsNullOrWhiteSpace(telemetry.QualityStatus)
            ? TelemetryQualityStatus.Good
            : telemetry.QualityStatus.Trim();

        lock (_sync)
        {
            _lastPublishedByDevice[normalizedDeviceId] = new PublishedState(
                telemetry.VirtualTime,
                normalizedQuality,
                telemetry.SequenceNumber);
        }
    }
}

