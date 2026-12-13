using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using InfluxDB.Client.Writes;
using TeamInfluxDbShared.Configuration;
using TeamInfluxDbShared.Exceptions;
using TeamInfluxDbShared.Services;
using TeamRabbitMQShared.Models;
using Xunit;

namespace TeamInfluxDbShared.Tests;

public class InfluxDbPersistenceServiceTests
{
    private sealed class StubTransport : IInfluxWriteTransport
    {
        private readonly Func<IReadOnlyList<PointData>, int, Task> _writeHandler;
        public int WriteAttempts { get; private set; }
        public List<IReadOnlyList<PointData>> WrittenBatches { get; } = [];

        public StubTransport(Func<IReadOnlyList<PointData>, int, Task> writeHandler)
        {
            _writeHandler = writeHandler;
        }

        public async Task WritePointsAsync(
            IReadOnlyList<PointData> points,
            string bucket,
            string organization,
            CancellationToken cancellationToken = default)
        {
            WriteAttempts++;
            await _writeHandler(points, WriteAttempts);
            WrittenBatches.Add(points);
        }

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public void Dispose()
        {
        }
    }

    private static InfluxDbOptions CreateTestOptions(int maxRetries = 2, int backoffMs = 50) => new()
    {
        Url = "http://localhost:8086",
        Token = "test-token",
        Organization = "dotnet",
        Bucket = "sensordata",
        WriteTimeoutMs = 1500,
        MaxWriteRetries = maxRetries,
        RetryBackoffMs = backoffMs
    };

    private static DeviceTelemetryMessage CreateValidTelemetry() => new()
    {
        DeviceId = "battery-1",
        DeviceType = "battery",
        VirtualTime = 1752537600,
        SequenceNumber = 1,
        QualityStatus = "GOOD",
        ActivePowerWatts = 2000,
        CumulativeEnergyKwh = 10,
        IsOn = true
    };

    [Fact]
    public async Task WriteTelemetryAsync_RetriesTransientFailureAndSucceeds()
    {
        var transport = new StubTransport((_, attempt) =>
        {
            if (attempt < 3)
                throw new HttpRequestException("Transient connection reset");
            return Task.CompletedTask;
        });

        using var service = new InfluxDbPersistenceService(CreateTestOptions(maxRetries: 2, backoffMs: 50), transport);

        await service.WriteTelemetryAsync(CreateValidTelemetry(), "run-retry-ok");

        Assert.Equal(3, transport.WriteAttempts);
        Assert.Single(transport.WrittenBatches);
    }

    [Fact]
    public async Task WriteTelemetryAsync_PropagatesExceptionAfterBoundedRetries()
    {
        var transport = new StubTransport((_, _) =>
            throw new HttpRequestException("InfluxDB unreachable"));

        using var service = new InfluxDbPersistenceService(CreateTestOptions(maxRetries: 2, backoffMs: 50), transport);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            service.WriteTelemetryAsync(CreateValidTelemetry(), "run-fail"));

        Assert.Equal("InfluxDB unreachable", ex.Message);
        Assert.Equal(3, transport.WriteAttempts);
    }

    [Fact]
    public async Task WriteTelemetryAsync_InvalidPayload_DoesNotRetryTransport()
    {
        var transport = new StubTransport((_, _) => Task.CompletedTask);
        using var service = new InfluxDbPersistenceService(CreateTestOptions(), transport);

        var invalid = CreateValidTelemetry();
        invalid.VirtualTime = -5;

        await Assert.ThrowsAsync<InvalidTelemetryException>(() =>
            service.WriteTelemetryAsync(invalid, "run-invalid"));

        Assert.Equal(0, transport.WriteAttempts);
    }
}
