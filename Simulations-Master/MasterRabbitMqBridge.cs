using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Models;
using TeamRabbitMQShared.Publisher;

namespace SimulationsMaster;

/// <summary>
/// Resilient, non-blocking RabbitMQ bridge for remote Simulations-Master control and live status publishing.
/// Subscribes to <c>sim.commands.master.#</c> and publishes status to <c>sim.master.status</c>.
/// </summary>
public sealed class MasterRabbitMqBridge : IAsyncDisposable
{
    public const string MasterDeviceId = "master-1";
    public const string StatusRoutingKey = "sim.master.status";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SimulationEngine _engine;
    private readonly Func<int> _connectedClientCountProvider;
    private readonly int _tcpPort;
    private readonly IRabbitMqPublisher _publisher;
    private readonly IRabbitMqConsumer _consumer;
    private readonly bool _ownsTransport;

    public bool IsConnected => _publisher.IsConnected || _consumer.IsConnected;

    public MasterRabbitMqBridge(
        SimulationEngine engine,
        Func<int> connectedClientCountProvider,
        int tcpPort,
        IRabbitMqPublisher? publisher = null,
        IRabbitMqConsumer? consumer = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _connectedClientCountProvider = connectedClientCountProvider ?? throw new ArgumentNullException(nameof(connectedClientCountProvider));
        _tcpPort = tcpPort;

        if (publisher is not null && consumer is not null)
        {
            _publisher = publisher;
            _consumer = consumer;
            _ownsTransport = false;
        }
        else
        {
            var config = RabbitMqConfiguration.CreateDefault();
            _publisher = publisher ?? new RabbitMqPublisher(config);
            _consumer = consumer ?? new RabbitMqConsumer(config);
            _ownsTransport = true;
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var subscribed = false;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!_publisher.IsConnected)
                {
                    await TryStartAsync(() => _publisher.StartAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                if (!_consumer.IsConnected)
                {
                    await TryStartAsync(() => _consumer.StartAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                if (!subscribed)
                {
                    try
                    {
                        await _consumer.SubscribeCommandsAsync("sim.commands.master.#", HandleCommandAsync, cancellationToken).ConfigureAwait(false);
                        await _consumer.SubscribeCommandsAsync($"sim.commands.*.{MasterDeviceId}", HandleCommandAsync, cancellationToken).ConfigureAwait(false);
                        subscribed = true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Retry on next tick if broker is unavailable
                    }
                }

                if (_publisher.IsConnected)
                {
                    await PublishStatusAsync(cancellationToken).ConfigureAwait(false);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Graceful shutdown
        }
    }

    public bool ApplyCommand(DeviceCommandMessage command)
    {
        if (command is null)
            return false;

        var targetsMaster =
            string.Equals(command.TargetDeviceType, "master", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command.TargetDeviceId, MasterDeviceId, StringComparison.OrdinalIgnoreCase) ||
            (command.TargetDeviceType == "*" && command.TargetDeviceId == "*");

        if (!targetsMaster)
            return false;

        var type = (command.CommandType ?? string.Empty).Trim().ToLowerInvariant();
        switch (type)
        {
            case "start":
                _engine.Start();
                return true;

            case "pause":
                _engine.Pause();
                return true;

            case "resume":
                _engine.Resume();
                return true;

            case "stepup":
            case "increasetimestep":
                AdjustTimeStep(increase: true);
                return true;

            case "stepdown":
            case "decreasetimestep":
                AdjustTimeStep(increase: false);
                return true;

            case "settimestep":
                if (TryParseTimeStep(command.StringPayload, command.Value, out var newStep))
                {
                    _engine.ChangeTimeStep(newStep);
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    private async Task HandleCommandAsync(DeviceCommandMessage command)
    {
        if (ApplyCommand(command) && _publisher.IsConnected)
        {
            try
            {
                await PublishStatusAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Non-critical status push
            }
        }
    }

    private async Task PublishStatusAsync(CancellationToken cancellationToken)
    {
        var snapshot = _engine.GetStatusSnapshot();
        var payload = new
        {
            deviceId = MasterDeviceId,
            isRunning = snapshot.IsRunning,
            virtualTime = snapshot.CurrentVirtualTime,
            startVirtualTime = snapshot.StartVirtualTime,
            timeStepSeconds = snapshot.TimeStep.TotalSeconds,
            timeStepLabel = FormatTimeStep(snapshot.TimeStep),
            connectedClients = _connectedClientCountProvider(),
            tcpPort = _tcpPort,
            availableTimeSteps = _engine.GetAvailableTimeSteps().Select(FormatTimeStep).ToArray(),
            timestamp = DateTime.UtcNow
        };

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        await _publisher.PublishRawAsync(StatusRoutingKey, bytes, "application/json", cancellationToken).ConfigureAwait(false);
    }

    private void AdjustTimeStep(bool increase)
    {
        var steps = _engine.GetAvailableTimeSteps();
        var index = Array.IndexOf(steps, _engine.TimeStep);
        if (index < 0)
        {
            index = Array.IndexOf(steps, _engine.GetNearestTimeStep(_engine.TimeStep));
        }

        if (index < 0)
        {
            _engine.ChangeTimeStep(steps[0]);
            return;
        }

        var nextIndex = increase ? Math.Min(index + 1, steps.Length - 1) : Math.Max(index - 1, 0);
        _engine.ChangeTimeStep(steps[nextIndex]);
    }

    public static bool TryParseTimeStep(string? stringPayload, double numericSeconds, out TimeSpan result)
    {
        result = default;

        if (!string.IsNullOrWhiteSpace(stringPayload))
        {
            var normalized = stringPayload.Trim();
            if (normalized.Length >= 2)
            {
                var unit = char.ToLowerInvariant(normalized[^1]);
                var numberText = normalized[..^1];
                if (unit is 's' or 'm' or 'h' or 'd' &&
                    double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) &&
                    double.IsFinite(amount) && amount > 0)
                {
                    try
                    {
                        var candidate = unit switch
                        {
                            's' => TimeSpan.FromSeconds(amount),
                            'm' => TimeSpan.FromMinutes(amount),
                            'h' => TimeSpan.FromHours(amount),
                            'd' => TimeSpan.FromDays(amount),
                            _ => TimeSpan.Zero
                        };
                        if (candidate > TimeSpan.Zero)
                        {
                            result = candidate;
                            return true;
                        }
                    }
                    catch (OverflowException)
                    {
                        return false;
                    }
                }
            }

            if (TimeSpan.TryParse(normalized, CultureInfo.InvariantCulture, out var parsed) && parsed > TimeSpan.Zero)
            {
                result = parsed;
                return true;
            }
        }

        if (double.IsFinite(numericSeconds) && numericSeconds > 0 && numericSeconds <= TimeSpan.FromDays(365).TotalSeconds)
        {
            result = TimeSpan.FromSeconds(numericSeconds);
            return true;
        }

        return false;
    }

    public static string FormatTimeStep(TimeSpan timeStep)
    {
        if (timeStep == TimeSpan.FromDays(1))
            return "24h";
        if (timeStep.Ticks % TimeSpan.TicksPerDay == 0)
            return $"{timeStep.TotalDays:0.##}d";
        if (timeStep.Ticks % TimeSpan.TicksPerHour == 0)
            return $"{timeStep.TotalHours:0.##}h";
        if (timeStep.Ticks % TimeSpan.TicksPerMinute == 0)
            return $"{timeStep.TotalMinutes:0.##}m";
        if (timeStep.Ticks % TimeSpan.TicksPerSecond == 0)
            return $"{timeStep.TotalSeconds:0.##}s";

        return timeStep.ToString("c", CultureInfo.InvariantCulture);
    }

    private static async Task TryStartAsync(Func<Task> action, CancellationToken cancellationToken)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Broker offline; retry later without blocking
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_ownsTransport)
        {
            await _publisher.DisposeAsync().ConfigureAwait(false);
            await _consumer.DisposeAsync().ConfigureAwait(false);
        }
    }
}
