using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Models;
using TeamRabbitMQShared.Publisher;
using TeamShared.Simulation;
using WebDashboard.Hubs;
using WebDashboard.Models;

namespace WebDashboard.Services;

/// <summary>
/// Background orchestrator connecting RabbitMQ telemetry/commands, Simulations-Master status,
/// WeatherSimulator REST API, Docker Engine stats, and live SignalR broadcasts.
/// </summary>
public sealed class SimulationBridgeWorker : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] DefaultSteps = ["1s", "10s", "1m", "15m", "1h", "2h", "12h", "24h", "7d"];

    private readonly TelemetryStore _store;
    private readonly DockerContainerService _docker;
    private readonly InfluxDbQueryService _influx;
    private readonly IHubContext<DashboardHub> _hubContext;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SimulationBridgeWorker> _logger;

    private readonly RabbitMqConfiguration _rabbitConfig;
    private readonly RabbitMqConsumer _consumer;
    private readonly RabbitMqPublisher _publisher;

    private readonly string _masterHost;
    private readonly int _masterPort;
    private readonly string _weatherBaseUrl;

    private DateTimeOffset _lastRabbitMasterStatusUtc = DateTimeOffset.MinValue;
    private bool _wasRabbitConnected;
    private bool? _wasInfluxReachable;

    public SimulationBridgeWorker(
        TelemetryStore store,
        DockerContainerService docker,
        InfluxDbQueryService influx,
        IHubContext<DashboardHub> hubContext,
        IHttpClientFactory httpClientFactory,
        ILogger<SimulationBridgeWorker> logger)
    {
        _store = store;
        _docker = docker;
        _influx = influx;
        _hubContext = hubContext;
        _httpClientFactory = httpClientFactory;
        _logger = logger;

        _rabbitConfig = RabbitMqConfiguration.CreateDefault();
        _consumer = new RabbitMqConsumer(_rabbitConfig);
        _publisher = new RabbitMqPublisher(_rabbitConfig);

        _masterHost = SimulationEnvironmentConfig.GetMasterHost();
        _masterPort = SimulationEnvironmentConfig.GetMasterPort();
        _weatherBaseUrl = (Environment.GetEnvironmentVariable("WEATHER_SIMULATOR_URL") ?? "http://localhost:5005").TrimEnd('/');
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _store.AddActivity("System", "info", "Web Dashboard backend started.");

        var rabbitTask = RunRabbitLoopAsync(stoppingToken);
        var infraTask = RunInfrastructurePollLoopAsync(stoppingToken);
        var broadcastTask = RunBroadcastLoopAsync(stoppingToken);

        await Task.WhenAll(rabbitTask, infraTask, broadcastTask).ConfigureAwait(false);
    }

    public async Task<ActionResultDto> SendDeviceCommandAsync(CommandRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CommandType))
            return new ActionResultDto(false, "CommandType is required.");

        var cmd = new DeviceCommandMessage
        {
            TargetDeviceType = string.IsNullOrWhiteSpace(request.TargetDeviceType) ? "*" : request.TargetDeviceType.Trim().ToLowerInvariant(),
            TargetDeviceId = string.IsNullOrWhiteSpace(request.TargetDeviceId) ? "*" : request.TargetDeviceId.Trim(),
            CommandType = request.CommandType.Trim(),
            Value = request.Value,
            StringPayload = request.StringPayload,
            Timestamp = DateTime.UtcNow
        };

        var routingKey = _rabbitConfig.BuildCommandRoutingKey(cmd.TargetDeviceType, cmd.TargetDeviceId);
        var ok = await _publisher.PublishCommandAsync(cmd, routingKey, cancellationToken).ConfigureAwait(false);
        if (ok)
        {
            _store.IncrementCommandsSent();
            var detail = !string.IsNullOrWhiteSpace(cmd.StringPayload)
                ? $"{cmd.CommandType} ({cmd.StringPayload})"
                : $"{cmd.CommandType} (value: {cmd.Value:0.##})";
            _store.AddActivity("Command", "success", $"Sent {detail} → {cmd.TargetDeviceType}/{cmd.TargetDeviceId}");
            await BroadcastNowAsync(cancellationToken).ConfigureAwait(false);
            return new ActionResultDto(true, $"Command '{cmd.CommandType}' published to {routingKey}.");
        }

        _store.AddActivity("Command", "error", $"Failed to send {cmd.CommandType} → {cmd.TargetDeviceType}/{cmd.TargetDeviceId} (RabbitMQ offline).");
        return new ActionResultDto(false, "RabbitMQ broker is currently disconnected.");
    }

    public async Task<ActionResultDto> SendMasterCommandAsync(MasterCommandRequest request, CancellationToken cancellationToken = default)
    {
        var cmd = new CommandRequest(
            TargetDeviceType: "master",
            TargetDeviceId: "master-1",
            CommandType: request.CommandType,
            Value: request.TimeStepSeconds ?? 0,
            StringPayload: request.TimeStep);

        return await SendDeviceCommandAsync(cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshContainersAndBroadcastAsync(CancellationToken cancellationToken = default)
    {
        var (available, status, core, tools) = await _docker.GetContainersAsync(includeStats: false, cancellationToken).ConfigureAwait(false);
        _store.UpdateContainers(available, status, core, tools);
        await BroadcastNowAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task BroadcastNowAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var snapshot = _store.BuildSnapshot();
            await _hubContext.Clients.All.SendAsync("SnapshotUpdated", snapshot, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SignalR broadcast failed.");
        }
    }

    private async Task RunRabbitLoopAsync(CancellationToken stoppingToken)
    {
        var subscriptionsRegistered = false;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!_consumer.IsConnected)
                {
                    try { await _consumer.StartAsync(stoppingToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch { }
                }

                if (!_publisher.IsConnected)
                {
                    try { await _publisher.StartAsync(stoppingToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch { }
                }

                if (!subscriptionsRegistered)
                {
                    try
                    {
                        await _consumer.SubscribeTelemetryAsync("sim.telemetry.#", telemetry =>
                        {
                            _store.IngestTelemetry(telemetry);
                            return Task.CompletedTask;
                        }, stoppingToken).ConfigureAwait(false);

                        await _consumer.SubscribeRawAsync("sim.master.status", (_, body) =>
                        {
                            HandleMasterStatusPayload(body);
                            return Task.CompletedTask;
                        }, stoppingToken).ConfigureAwait(false);

                        subscriptionsRegistered = true;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Retry on next loop
                    }
                }

                var isConnected = _consumer.IsConnected || _publisher.IsConnected;
                _store.SetRabbitMqStatus(isConnected, _consumer.ReceivedCount);

                if (isConnected != _wasRabbitConnected)
                {
                    _wasRabbitConnected = isConnected;
                    _store.AddActivity(
                        "RabbitMQ",
                        isConnected ? "success" : "warning",
                        isConnected
                            ? $"Connected to RabbitMQ broker ({_rabbitConfig.HostName}:{_rabbitConfig.Port})."
                            : "Disconnected from RabbitMQ broker. Automatic reconnect active.");
                }

                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void HandleMasterStatusPayload(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var isRunning = root.TryGetProperty("isRunning", out var runProp) && runProp.GetBoolean();
            DateTimeOffset? virtualTime = root.TryGetProperty("virtualTime", out var vtProp) && vtProp.TryGetDateTimeOffset(out var vt) ? vt : null;
            DateTimeOffset? startTime = root.TryGetProperty("startVirtualTime", out var stProp) && stProp.TryGetDateTimeOffset(out var st) ? st : null;
            var stepSeconds = root.TryGetProperty("timeStepSeconds", out var tsProp) ? tsProp.GetDouble() : 3600;
            var stepLabel = root.TryGetProperty("timeStepLabel", out var lblProp) ? lblProp.GetString() ?? FormatTimeStep(TimeSpan.FromSeconds(stepSeconds)) : FormatTimeStep(TimeSpan.FromSeconds(stepSeconds));
            var clients = root.TryGetProperty("connectedClients", out var clProp) ? clProp.GetInt32() : 0;
            var tcpPort = root.TryGetProperty("tcpPort", out var portProp) ? portProp.GetInt32() : _masterPort;

            var steps = DefaultSteps;
            if (root.TryGetProperty("availableTimeSteps", out var availProp) && availProp.ValueKind == JsonValueKind.Array)
            {
                var parsed = availProp.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Cast<string>().ToArray();
                if (parsed.Length > 0)
                    steps = parsed;
            }

            var now = DateTimeOffset.UtcNow;
            _lastRabbitMasterStatusUtc = now;

            _store.UpdateMasterStatus(new MasterStatus(
                IsReachable: true,
                IsRunning: isRunning,
                VirtualTime: virtualTime,
                StartVirtualTime: startTime,
                TimeStepSeconds: stepSeconds,
                TimeStepLabel: stepLabel,
                ConnectedClients: clients,
                TcpPort: tcpPort,
                AvailableTimeSteps: steps,
                Source: "rabbitmq",
                LastUpdatedUtc: now));
        }
        catch
        {
            // Ignore malformed status messages
        }
    }

    private async Task RunInfrastructurePollLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            var tick = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                var includeStats = tick % 2 == 0; // Collect CPU/RAM stats every ~4 seconds
                tick++;

                var dockerTask = PollDockerAsync(includeStats, stoppingToken);
                var weatherTask = PollWeatherAsync(stoppingToken);
                var masterTask = PollMasterTcpFallbackAsync(stoppingToken);
                var influxTask = PollInfluxDbAsync(stoppingToken);

                await Task.WhenAll(dockerTask, weatherTask, masterTask, influxTask).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task PollDockerAsync(bool includeStats, CancellationToken cancellationToken)
    {
        try
        {
            var (available, status, core, tools) = await _docker.GetContainersAsync(includeStats, cancellationToken).ConfigureAwait(false);
            _store.UpdateContainers(available, status, core, tools);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Docker poll failed.");
        }
    }

    private async Task PollInfluxDbAsync(CancellationToken cancellationToken)
    {
        try
        {
            var health = await _influx.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
            _store.UpdateInfluxHealth(health);

            if (_wasInfluxReachable != health.IsReachable)
            {
                _wasInfluxReachable = health.IsReachable;
                _store.AddActivity(
                    "InfluxDB",
                    health.IsReachable ? "success" : "warning",
                    health.IsReachable
                        ? $"Connected to InfluxDB ({health.Bucket} @ {health.Organization}{(string.IsNullOrWhiteSpace(health.Version) ? "" : $", v{health.Version}")})."
                        : "InfluxDB is unreachable.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "InfluxDB poll failed.");
        }
    }

    private async Task PollWeatherAsync(CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("WeatherApi");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));

            using var healthResp = await client.GetAsync($"{_weatherBaseUrl}/api/weather/health", cts.Token).ConfigureAwait(false);
            if (!healthResp.IsSuccessStatusCode)
            {
                MarkWeatherOffline();
                return;
            }

            var healthJson = await healthResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var healthDoc = JsonDocument.Parse(healthJson);
            var hRoot = healthDoc.RootElement;
            var status = hRoot.TryGetProperty("status", out var sProp) ? sProp.GetString() ?? "Healthy" : "Healthy";
            var records = hRoot.TryGetProperty("records", out var rProp) ? rProp.GetInt32() : 0;
            var locations = hRoot.TryGetProperty("locations", out var lProp) ? lProp.GetInt32() : 0;

            var clients = new List<WeatherClientInfo>();
            try
            {
                using var clientsResp = await client.GetAsync($"{_weatherBaseUrl}/api/weather/clients", cts.Token).ConfigureAwait(false);
                if (clientsResp.IsSuccessStatusCode)
                {
                    var clientsJson = await clientsResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    var parsed = JsonSerializer.Deserialize<List<WeatherClientInfo>>(clientsJson, JsonOptions);
                    if (parsed is not null)
                        clients = parsed;
                }
            }
            catch { }

            WeatherReading? reading = null;
            try
            {
                var queryTime = _store.GetLatestVirtualTime() ?? DateTimeOffset.UtcNow;
                var timeParam = Uri.EscapeDataString(queryTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                using var wResp = await client.GetAsync($"{_weatherBaseUrl}/api/weather?lat=47.77&lon=13.09&time={timeParam}", cts.Token).ConfigureAwait(false);
                if (wResp.IsSuccessStatusCode)
                {
                    var wJson = await wResp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    reading = JsonSerializer.Deserialize<WeatherReading>(wJson, JsonOptions);
                }
            }
            catch { }

            _store.UpdateWeatherStatus(new WeatherStatus(
                IsReachable: true,
                Status: status,
                TotalRecords: records,
                LocationsCount: locations,
                RegisteredClients: clients,
                CurrentWeather: reading,
                LastUpdatedUtc: DateTimeOffset.UtcNow));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            MarkWeatherOffline();
        }
    }

    private void MarkWeatherOffline()
    {
        _store.UpdateWeatherStatus(new WeatherStatus(
            IsReachable: false,
            Status: "Offline",
            TotalRecords: 0,
            LocationsCount: 0,
            RegisteredClients: [],
            CurrentWeather: null,
            LastUpdatedUtc: DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Lightweight fallback probe: connects to Simulations-Master TCP port, reads the initial
    /// Environment greeting without sending Register (so it never joins or blocks the barrier), and closes.
    /// </summary>
    private async Task PollMasterTcpFallbackAsync(CancellationToken cancellationToken)
    {
        if ((DateTimeOffset.UtcNow - _lastRabbitMasterStatusUtc) <= TimeSpan.FromSeconds(4))
            return;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(_masterHost, _masterPort, cts.Token).ConfigureAwait(false);
            using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
                return;

            var msg = JsonSerializer.Deserialize<SimulationMessage>(line, JsonOptions);
            if (msg is null || msg.Type != SimulationMessageTypes.Environment)
                return;

            var existing = _store.GetMasterStatus();
            var step = msg.TimeStep > TimeSpan.Zero ? msg.TimeStep : TimeSpan.FromSeconds(1);

            _store.UpdateMasterStatus(existing with
            {
                IsReachable = true,
                IsRunning = msg.IsRunning,
                VirtualTime = new DateTimeOffset(DateTime.SpecifyKind(msg.VirtualTime, DateTimeKind.Utc)),
                TimeStepSeconds = step.TotalSeconds,
                TimeStepLabel = FormatTimeStep(step),
                TcpPort = _masterPort,
                Source = "tcp-probe",
                LastUpdatedUtc = DateTimeOffset.UtcNow
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            // Master offline; TelemetryStore will age out reachability automatically
        }
    }

    private async Task RunBroadcastLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                _store.RecordHistorySample();
                await BroadcastNowAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await _consumer.DisposeAsync().ConfigureAwait(false);
        await _publisher.DisposeAsync().ConfigureAwait(false);
    }

    private static string FormatTimeStep(TimeSpan timeStep)
    {
        if (timeStep == TimeSpan.FromDays(1)) return "24h";
        if (timeStep.Ticks % TimeSpan.TicksPerDay == 0) return $"{timeStep.TotalDays:0.##}d";
        if (timeStep.Ticks % TimeSpan.TicksPerHour == 0) return $"{timeStep.TotalHours:0.##}h";
        if (timeStep.Ticks % TimeSpan.TicksPerMinute == 0) return $"{timeStep.TotalMinutes:0.##}m";
        if (timeStep.Ticks % TimeSpan.TicksPerSecond == 0) return $"{timeStep.TotalSeconds:0.##}s";
        return timeStep.ToString("c", CultureInfo.InvariantCulture);
    }
}
