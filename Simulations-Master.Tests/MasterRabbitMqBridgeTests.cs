using System;
using System.Threading;
using System.Threading.Tasks;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Models;
using TeamRabbitMQShared.Publisher;
using Xunit;

namespace SimulationsMaster.Tests;

public sealed class MasterRabbitMqBridgeTests
{
    private sealed class NoOpPublisher : IRabbitMqPublisher
    {
        public bool IsConnected => false;
        public long PublishedCount => 0;
        public event Action<bool>? ConnectionStateChanged { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> PublishTelemetryAsync(DeviceTelemetryMessage telemetry, string? customRoutingKey = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> PublishCommandAsync(DeviceCommandMessage command, string? customRoutingKey = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> PublishRawAsync(string routingKey, byte[] payload, string? contentType = "application/json", CancellationToken cancellationToken = default) => Task.FromResult(false);
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoOpConsumer : IRabbitMqConsumer
    {
        public bool IsConnected => false;
        public long ReceivedCount => 0;
        public event Action<bool>? ConnectionStateChanged { add { } remove { } }
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> SubscribeTelemetryAsync(string topicPattern, Func<DeviceTelemetryMessage, Task> handler, CancellationToken cancellationToken = default) => Task.FromResult("sub");
        public Task<string> SubscribeCommandsAsync(string topicPattern, Func<DeviceCommandMessage, Task> handler, CancellationToken cancellationToken = default) => Task.FromResult("sub");
        public Task<string> SubscribeRawAsync(string topicPattern, Func<string, byte[], Task> handler, CancellationToken cancellationToken = default) => Task.FromResult("sub");
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ApplyCommand_StartPauseResume_UpdatesEngineRunningState()
    {
        var engine = new SimulationEngine(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        var bridge = new MasterRabbitMqBridge(engine, () => 0, 1510, new NoOpPublisher(), new NoOpConsumer());

        Assert.False(engine.IsRunning);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage { TargetDeviceType = "master", TargetDeviceId = "master-1", CommandType = "Start" }));
        Assert.True(engine.IsRunning);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage { TargetDeviceType = "master", TargetDeviceId = "master-1", CommandType = "Pause" }));
        Assert.False(engine.IsRunning);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage { TargetDeviceType = "master", TargetDeviceId = "master-1", CommandType = "Resume" }));
        Assert.True(engine.IsRunning);
    }

    [Fact]
    public void ApplyCommand_SetTimeStep_SupportsStringAndNumericSeconds()
    {
        var engine = new SimulationEngine(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        var bridge = new MasterRabbitMqBridge(engine, () => 2, 1510, new NoOpPublisher(), new NoOpConsumer());

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage
        {
            TargetDeviceType = "master",
            TargetDeviceId = "master-1",
            CommandType = "SetTimeStep",
            StringPayload = "15m"
        }));
        Assert.Equal(TimeSpan.FromMinutes(15), engine.TimeStep);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage
        {
            TargetDeviceType = "master",
            TargetDeviceId = "master-1",
            CommandType = "SetTimeStep",
            Value = 3600
        }));
        Assert.Equal(TimeSpan.FromHours(1), engine.TimeStep);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage
        {
            TargetDeviceType = "master",
            TargetDeviceId = "master-1",
            CommandType = "StepUp"
        }));
        Assert.Equal(TimeSpan.FromHours(2), engine.TimeStep);

        Assert.True(bridge.ApplyCommand(new DeviceCommandMessage
        {
            TargetDeviceType = "master",
            TargetDeviceId = "master-1",
            CommandType = "StepDown"
        }));
        Assert.Equal(TimeSpan.FromHours(1), engine.TimeStep);
    }

    [Fact]
    public void ApplyCommand_IgnoresCommandsTargetedAtOtherDevices()
    {
        var engine = new SimulationEngine(new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));
        var bridge = new MasterRabbitMqBridge(engine, () => 0, 1510, new NoOpPublisher(), new NoOpConsumer());

        Assert.False(bridge.ApplyCommand(new DeviceCommandMessage
        {
            TargetDeviceType = "charger",
            TargetDeviceId = "charger-1",
            CommandType = "Start"
        }));
        Assert.False(engine.IsRunning);
    }
}
