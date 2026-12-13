using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InfluxDB.Client.Writes;
using TeamInfluxDbShared.Configuration;
using TeamInfluxDbShared.Contracts;
using TeamInfluxDbShared.Exceptions;
using TeamInfluxDbShared.Mapping;
using TeamRabbitMQShared.Models;

namespace TeamInfluxDbShared.Services;

/// <summary>
/// Resilient InfluxDB persistence service with bounded retries and explicit failure propagation.
/// </summary>
public sealed class InfluxDbPersistenceService : IInfluxDbPersistence, IDisposable
{
    private readonly InfluxDbOptions _options;
    private readonly IInfluxWriteTransport _transport;
    private readonly bool _ownsTransport;

    public InfluxDbPersistenceService(InfluxDbOptions options)
        : this(options, new InfluxDbWriteTransport(options), ownsTransport: true)
    {
    }

    public InfluxDbPersistenceService(
        InfluxDbOptions options,
        IInfluxWriteTransport transport,
        bool ownsTransport = false)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _ownsTransport = ownsTransport;
    }

    public async Task WriteTelemetryAsync(
        DeviceTelemetryMessage telemetry,
        string runId,
        CancellationToken cancellationToken = default)
    {
        var point = TelemetryPointMapper.MapToPoint(telemetry, runId);
        await WriteWithRetryAsync([point], cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteTelemetryBatchAsync(
        IEnumerable<DeviceTelemetryMessage> telemetryBatch,
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(telemetryBatch);

        var points = new List<PointData>();
        foreach (var item in telemetryBatch)
        {
            points.Add(TelemetryPointMapper.MapToPoint(item, runId));
        }

        if (points.Count == 0)
            return;

        await WriteWithRetryAsync(points, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _transport.PingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private async Task WriteWithRetryAsync(
        IReadOnlyList<PointData> points,
        CancellationToken cancellationToken)
    {
        var maxAttempts = 1 + _options.MaxWriteRetries;
        Exception? lastException = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await _transport.WritePointsAsync(points, _options.Bucket, _options.Organization, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidTelemetryException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
                if (attempt < maxAttempts && _options.RetryBackoffMs > 0)
                {
                    await Task.Delay(_options.RetryBackoffMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        throw lastException!;
    }

    public void Dispose()
    {
        if (_ownsTransport)
        {
            _transport.Dispose();
        }
    }
}
