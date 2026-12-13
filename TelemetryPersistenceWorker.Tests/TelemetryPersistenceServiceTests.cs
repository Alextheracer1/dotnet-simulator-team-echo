using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using TeamInfluxDbShared.Contracts;
using TeamInfluxDbShared.Exceptions;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Models;
using TelemetryPersistenceWorker.Configuration;
using TelemetryPersistenceWorker.Services;
using Xunit;

namespace TelemetryPersistenceWorker.Tests;

public sealed class TelemetryPersistenceServiceTests
{
    private sealed class FakeInfluxDbPersistence : IInfluxDbPersistence
    {
        public List<(DeviceTelemetryMessage Telemetry, string RunId)> WrittenDeliveries { get; } = new();
        public List<string> Events { get; } = new();
        public Exception? ExceptionToThrow { get; set; }
        public Func<DeviceTelemetryMessage, string, CancellationToken, Task>? OnWriteAsync { get; set; }

        public async Task WriteTelemetryAsync(
            DeviceTelemetryMessage telemetry,
            string runId,
            CancellationToken cancellationToken = default)
        {
            Events.Add($"Write:{telemetry.DeviceId}:{runId}");
            if (OnWriteAsync is not null)
            {
                await OnWriteAsync(telemetry, runId, cancellationToken).ConfigureAwait(false);
            }

            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            WrittenDeliveries.Add((telemetry, runId));
        }

        public Task WriteTelemetryBatchAsync(
            IEnumerable<DeviceTelemetryMessage> telemetryBatch,
            string runId,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private sealed class RecordingMessageAcknowledger : IMessageAcknowledger
    {
        public List<ulong> AckedTags { get; } = new();
        public List<(ulong Tag, bool Requeue)> NackedDeliveries { get; } = new();
        public List<string> Events { get; } = new();

        public ValueTask AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default)
        {
            AckedTags.Add(deliveryTag);
            Events.Add($"Ack:{deliveryTag}");
            return ValueTask.CompletedTask;
        }

        public ValueTask NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        {
            NackedDeliveries.Add((deliveryTag, requeue));
            Events.Add($"Nack:{deliveryTag}:{requeue}");
            return ValueTask.CompletedTask;
        }
    }

    private static ReadOnlyMemory<byte> SerializeTelemetry(DeviceTelemetryMessage message)
    {
        var json = JsonSerializer.Serialize(message);
        return Encoding.UTF8.GetBytes(json);
    }

    private static TelemetryPersistenceService CreateWorker(
        IInfluxDbPersistence persistence,
        string runId = "run-test-01",
        List<TimeSpan>? recordedCooldowns = null,
        Func<TimeSpan, CancellationToken, Task>? delayOverride = null)
    {
        var options = new PersistenceWorkerOptions
        {
            RunId = runId,
            RunIdSource = "cli"
        };
        var rabbitConfig = new RabbitMqConfiguration();

        Func<TimeSpan, CancellationToken, Task> delayFn = delayOverride ?? ((delay, _) =>
        {
            recordedCooldowns?.Add(delay);
            return Task.CompletedTask;
        });

        return new TelemetryPersistenceService(
            persistence,
            options,
            rabbitConfig,
            NullLogger<TelemetryPersistenceService>.Instance,
            delayFn);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_ValidTelemetry_CallsWriteWithRunId_AndAcksAfterWrite()
    {
        var persistence = new FakeInfluxDbPersistence();
        var acknowledger = new RecordingMessageAcknowledger();
        var sharedTimeline = new List<string>();
        persistence.OnWriteAsync = (tel, runId, _) =>
        {
            sharedTimeline.Add($"Write:{tel.DeviceId}:{runId}");
            // Verify Ack has NOT happened before WriteTelemetryAsync finishes
            Assert.Empty(acknowledger.AckedTags);
            return Task.CompletedTask;
        };

        var worker = CreateWorker(persistence, runId: "run-lb05-alpha");
        var message = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752544800,
            SequenceNumber = 12,
            QualityStatus = "GOOD",
            ActivePowerWatts = 6400.5,
            CumulativeEnergyKwh = 18.2,
            IsOn = true
        };
        message.SetMetric("Irradiance", 810.0);

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 7,
            body: SerializeTelemetry(message),
            routingKey: "sim.telemetry.pv.pv-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.Acked, result);
        Assert.Single(persistence.WrittenDeliveries);
        Assert.Equal("run-lb05-alpha", persistence.WrittenDeliveries[0].RunId);
        Assert.Equal("pv-1", persistence.WrittenDeliveries[0].Telemetry.DeviceId);
        Assert.Equal(12, persistence.WrittenDeliveries[0].Telemetry.SequenceNumber);
        Assert.Equal("GOOD", persistence.WrittenDeliveries[0].Telemetry.QualityStatus);

        Assert.Equal(new ulong[] { 7 }, acknowledger.AckedTags);
        Assert.Empty(acknowledger.NackedDeliveries);
        Assert.Equal(1, worker.AckedCount);
        Assert.Equal(0, worker.InvalidNackedCount);
        Assert.Equal(0, worker.FailedRequeuedCount);
        Assert.Equal("Write:pv-1:run-lb05-alpha", sharedTimeline[0]);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_InvalidJson_NacksWithoutRequeue_AndDoesNotCrash()
    {
        var persistence = new FakeInfluxDbPersistence();
        var acknowledger = new RecordingMessageAcknowledger();
        var cooldowns = new List<TimeSpan>();
        var worker = CreateWorker(persistence, recordedCooldowns: cooldowns);

        var corruptBody = Encoding.UTF8.GetBytes("{ this is not valid json");

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 11,
            body: corruptBody,
            routingKey: "sim.telemetry.pv.pv-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.InvalidNacked, result);
        Assert.Empty(persistence.WrittenDeliveries);
        Assert.Empty(acknowledger.AckedTags);
        Assert.Equal(new[] { (11UL, false) }, acknowledger.NackedDeliveries);
        Assert.Empty(cooldowns);
        Assert.Equal(1, worker.InvalidNackedCount);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_EmptyOrNullJson_NacksWithoutRequeue_AndDoesNotCrash()
    {
        var persistence = new FakeInfluxDbPersistence();
        var acknowledger = new RecordingMessageAcknowledger();
        var worker = CreateWorker(persistence);

        var emptyResult = await worker.ProcessDeliveryAsync(
            deliveryTag: 12,
            body: ReadOnlyMemory<byte>.Empty,
            routingKey: "sim.telemetry.battery.battery-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        var nullJsonResult = await worker.ProcessDeliveryAsync(
            deliveryTag: 13,
            body: Encoding.UTF8.GetBytes("null"),
            routingKey: "sim.telemetry.battery.battery-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.InvalidNacked, emptyResult);
        Assert.Equal(MessageProcessResult.InvalidNacked, nullJsonResult);
        Assert.Empty(persistence.WrittenDeliveries);
        Assert.Empty(acknowledger.AckedTags);
        Assert.Equal(new[] { (12UL, false), (13UL, false) }, acknowledger.NackedDeliveries);
        Assert.Equal(2, worker.InvalidNackedCount);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_InvalidTelemetryException_NacksWithoutRequeue_AndDoesNotCrash()
    {
        var persistence = new FakeInfluxDbPersistence
        {
            ExceptionToThrow = new InvalidTelemetryException("VirtualTime must be positive", "telemetry")
        };
        var acknowledger = new RecordingMessageAcknowledger();
        var cooldowns = new List<TimeSpan>();
        var worker = CreateWorker(persistence, recordedCooldowns: cooldowns);

        var invalidMessage = new DeviceTelemetryMessage
        {
            DeviceId = "battery-1",
            DeviceType = "battery",
            VirtualTime = 0
        };

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 21,
            body: SerializeTelemetry(invalidMessage),
            routingKey: "sim.telemetry.battery.battery-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.InvalidNacked, result);
        Assert.Empty(acknowledger.AckedTags);
        Assert.Equal(new[] { (21UL, false) }, acknowledger.NackedDeliveries);
        Assert.Empty(cooldowns);
        Assert.Equal(1, worker.InvalidNackedCount);
        Assert.Equal(0, worker.FailedRequeuedCount);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_ArgumentException_NacksWithoutRequeue_AndDoesNotCrash()
    {
        var persistence = new FakeInfluxDbPersistence
        {
            ExceptionToThrow = new ArgumentException("Invalid runId", "runId")
        };
        var acknowledger = new RecordingMessageAcknowledger();
        var cooldowns = new List<TimeSpan>();
        var worker = CreateWorker(persistence, recordedCooldowns: cooldowns);

        var message = new DeviceTelemetryMessage
        {
            DeviceId = "charger-1",
            DeviceType = "charger",
            VirtualTime = 1752544800
        };

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 22,
            body: SerializeTelemetry(message),
            routingKey: "sim.telemetry.charger.charger-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.InvalidNacked, result);
        Assert.Empty(acknowledger.AckedTags);
        Assert.Equal(new[] { (22UL, false) }, acknowledger.NackedDeliveries);
        Assert.Empty(cooldowns);
        Assert.Equal(1, worker.InvalidNackedCount);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_InfluxDbFailure_NacksWithRequeue_AndAppliesThreeSecondCooldown()
    {
        var persistence = new FakeInfluxDbPersistence
        {
            ExceptionToThrow = new TimeoutException("InfluxDB unreachable after 2 retries")
        };
        var acknowledger = new RecordingMessageAcknowledger();
        var cooldowns = new List<TimeSpan>();
        var worker = CreateWorker(persistence, runId: "run-outage", recordedCooldowns: cooldowns);

        var message = new DeviceTelemetryMessage
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            VirtualTime = 1752548400,
            SequenceNumber = 5,
            QualityStatus = "GOOD",
            ActivePowerWatts = 1500000
        };

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 31,
            body: SerializeTelemetry(message),
            routingKey: "sim.telemetry.wind.wind-1",
            acknowledger: acknowledger,
            stoppingToken: CancellationToken.None);

        Assert.Equal(MessageProcessResult.FailedRequeued, result);
        Assert.Empty(acknowledger.AckedTags);
        Assert.Equal(new[] { (31UL, true) }, acknowledger.NackedDeliveries);
        Assert.Single(cooldowns);
        Assert.Equal(TimeSpan.FromSeconds(3), cooldowns[0]);
        Assert.Equal(1, worker.FailedRequeuedCount);
        Assert.Equal(0, worker.InvalidNackedCount);
    }

    [Fact]
    public async Task ProcessDeliveryAsync_InfluxDbFailure_CooldownRespectsCancellation()
    {
        var persistence = new FakeInfluxDbPersistence
        {
            ExceptionToThrow = new HttpRequestException("Connection refused")
        };
        var acknowledger = new RecordingMessageAcknowledger();
        using var cts = new CancellationTokenSource();

        var cooldownStarted = false;
        var worker = CreateWorker(persistence, delayOverride: async (delay, ct) =>
        {
            cooldownStarted = true;
            cts.Cancel();
            await Task.Delay(delay, ct);
        });

        var message = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752548400
        };

        var result = await worker.ProcessDeliveryAsync(
            deliveryTag: 32,
            body: SerializeTelemetry(message),
            routingKey: "sim.telemetry.pv.pv-1",
            acknowledger: acknowledger,
            stoppingToken: cts.Token);

        Assert.True(cooldownStarted);
        Assert.Equal(MessageProcessResult.FailedRequeued, result);
        Assert.Equal(new[] { (32UL, true) }, acknowledger.NackedDeliveries);
    }

    [Fact]
    public void WorkerOptions_QueueTopology_MatchesOptionBContract()
    {
        var options = new PersistenceWorkerOptions();
        var args = options.BuildQueueArguments();

        Assert.Equal("q.sim.telemetry.influxdb", options.QueueName);
        Assert.Equal("sim.telemetry.#", options.TelemetryTopicPattern);
        Assert.Equal((ushort)1, options.PrefetchCount);
        Assert.Equal(TimeSpan.FromSeconds(3), options.WriteFailureCooldown);
        Assert.Equal(50, args["x-max-length"]);
        Assert.Equal("drop-head", args["x-overflow"]);
    }
}

