using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TeamRabbitMQShared.Models;

namespace TeamInfluxDbShared.Contracts;

/// <summary>
/// Persistence contract for writing validated Energy Twin telemetry to InfluxDB.
/// </summary>
public interface IInfluxDbPersistence
{
    /// <summary>
    /// Validates, maps, and writes a single telemetry message for the given simulation run.
    /// Throws <see cref="Exceptions.InvalidTelemetryException"/> on invalid payloads and propagates
    /// persistence exceptions after bounded retries so the caller can withhold RabbitMQ Ack.
    /// </summary>
    Task WriteTelemetryAsync(
        DeviceTelemetryMessage telemetry,
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates, maps, and writes a batch of telemetry messages for the given simulation run.
    /// </summary>
    Task WriteTelemetryBatchAsync(
        IEnumerable<DeviceTelemetryMessage> telemetryBatch,
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether the configured InfluxDB instance is reachable and healthy.
    /// </summary>
    Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default);
}
