using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WebDashboard.Models;

namespace WebDashboard.Services;

/// <summary>
/// Manages Energy Twin Docker containers via the Docker Engine HTTP API over the mounted Unix socket.
/// Strictly scoped to the Energy Twin Compose stack with self-protection for the dashboard container.
/// </summary>
public sealed partial class DockerContainerService : IDisposable
{
    public sealed record ServiceCatalogEntry(
        string ServiceName,
        string ExpectedContainerName,
        string DisplayName,
        string Description,
        string RoleGroup,
        string Category, // core | tools
        int Order,
        bool IsDashboardSelf = false);

    public static readonly IReadOnlyList<ServiceCatalogEntry> StackCatalog =
    [
        new("rabbitmq", "energy-twin-rabbitmq", "RabbitMQ Broker", "AMQP message broker & topic exchange (sim.exchange)", "Infrastructure", "core", 1),
        new("simulations-master", "energy-twin-simulations-master", "Simulations-Master", "Central virtual clock & time-step barrier (TCP 1510)", "Infrastructure", "core", 2),
        new("weather-simulator", "energy-twin-weather-simulator", "Weather Simulator", "Salzburg CSV weather & solar position REST/Push API", "Data", "core", 3),
        new("pv-simulator", "energy-twin-pv-simulator", "PV Simulator", "Photovoltaics generator (Modbus 1504, Weather CB 6000)", "Generator", "core", 4),
        new("windturbine-simulator", "energy-twin-windturbine", "Wind Turbine Simulator", "Vestas V90 wind turbine (Modbus 1505, Weather CB 6100)", "Generator", "core", 5),
        new("battery", "energy-twin-battery", "Battery Storage", "Grid battery storage simulator (Modbus 1503)", "Storage", "core", 6),
        new("dual-port-charger", "energy-twin-dual-port-charger", "Dual-Port Charger", "2-port DC fast charging station (Modbus 1502)", "Load", "core", 7),
        new("modbus-rabbitmq-gateway", "energy-twin-modbus-gateway", "Modbus-RabbitMQ Gateway", "Polls Modbus 1502–1505 and bridges commands via AMQP", "Bridge", "core", 8),
        new("web-dashboard", "energy-twin-web-dashboard", "Web Dashboard", "Management UI & live telemetry console (this container)", "Dashboard", "core", 9, IsDashboardSelf: true),
        new("rabbitmq-viewer", "energy-twin-rabbitmq-viewer", "RabbitMQ CLI Viewer", "On-demand Spectre.Console telemetry monitor (profile: tools)", "Tool", "tools", 101),
        new("modbus-diagnose-client", "energy-twin-modbus-diagnose", "Modbus Diagnose Client", "On-demand interactive Modbus register read/write CLI (profile: tools)", "Tool", "tools", 102)
    ];

    private static readonly Dictionary<string, ServiceCatalogEntry> CatalogByService =
        StackCatalog.ToDictionary(e => e.ServiceName, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, ServiceCatalogEntry> CatalogByContainerName =
        StackCatalog.ToDictionary(e => e.ExpectedContainerName, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] OrderedStartupServices =
    [
        "rabbitmq",
        "simulations-master",
        "weather-simulator",
        "pv-simulator",
        "windturbine-simulator",
        "battery",
        "dual-port-charger",
        "modbus-rabbitmq-gateway"
    ];

    private static readonly string[] OrderedStopSimulatorServices =
    [
        "modbus-rabbitmq-gateway",
        "dual-port-charger",
        "battery",
        "pv-simulator",
        "windturbine-simulator",
        "weather-simulator",
        "simulations-master"
    ];

    private readonly string _socketPath;
    private readonly string? _configuredComposeProject;
    private readonly string _selfHostname;
    private readonly HttpClient _httpClient;
    private readonly ILogger<DockerContainerService> _logger;
    private string? _detectedComposeProject;

    public DockerContainerService(ILogger<DockerContainerService> logger)
    {
        _logger = logger;
        _socketPath = ResolveSocketPath();
        _configuredComposeProject = Environment.GetEnvironmentVariable("DOCKER_COMPOSE_PROJECT")?.Trim();
        _selfHostname = Environment.GetEnvironmentVariable("HOSTNAME")?.Trim() ?? string.Empty;

        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost"),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    private static string ResolveSocketPath()
    {
        var envPath = Environment.GetEnvironmentVariable("DOCKER_SOCKET_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
            return envPath.Trim();

        const string defaultSocket = "/var/run/docker.sock";
        if (File.Exists(defaultSocket))
            return defaultSocket;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var macDockerSocket = Path.Combine(home, ".docker", "run", "docker.sock");
            if (File.Exists(macDockerSocket))
                return macDockerSocket;
        }

        return defaultSocket;
    }

    public async Task<(bool Available, string StatusMessage, IReadOnlyList<ContainerInfo> Core, IReadOnlyList<ContainerInfo> Tools)> GetContainersAsync(
        bool includeStats = true,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_socketPath))
        {
            return (false, $"Docker socket not found at '{_socketPath}'. Mount /var/run/docker.sock to enable container control.", BuildOfflineCatalog("core"), BuildOfflineCatalog("tools"));
        }

        try
        {
            using var response = await _httpClient.GetAsync("/containers/json?all=true", cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var msg = $"Docker API returned HTTP {(int)response.StatusCode}.";
                return (false, msg, BuildOfflineCatalog("core"), BuildOfflineCatalog("tools"));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            var rawContainers = new List<RawDockerContainer>();
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                rawContainers.Add(ParseRawContainer(elem));
            }

            // Auto-detect our Compose project name from our own container if running in Docker
            DetectComposeProject(rawContainers);

            var matchedByService = new Dictionary<string, ContainerInfo>(StringComparer.OrdinalIgnoreCase);
            var extraContainers = new List<ContainerInfo>();

            foreach (var raw in rawContainers)
            {
                if (!IsEnergyTwinContainer(raw, _configuredComposeProject ?? _detectedComposeProject))
                    continue;

                var info = MapToContainerInfo(raw, _selfHostname);
                if (!string.IsNullOrWhiteSpace(info.ServiceName) && CatalogByService.ContainsKey(info.ServiceName))
                {
                    // Prefer running container if duplicates exist (e.g., an older stopped one-off tool container)
                    if (!matchedByService.TryGetValue(info.ServiceName, out var existing) ||
                        (existing.State != "running" && info.State == "running"))
                    {
                        matchedByService[info.ServiceName] = info;
                    }
                }
                else
                {
                    extraContainers.Add(info);
                }
            }

            // Enrich running containers with CPU / memory stats in parallel
            if (includeStats)
            {
                var runningKeys = matchedByService
                    .Where(kv => kv.Value.State == "running" && !string.IsNullOrWhiteSpace(kv.Value.Id))
                    .Select(kv => kv.Key)
                    .ToList();

                var statsTasks = runningKeys.Select(async key =>
                {
                    var container = matchedByService[key];
                    var stats = await TryGetContainerStatsAsync(container.Id, cancellationToken).ConfigureAwait(false);
                    return (key, stats);
                });

                var statsResults = await Task.WhenAll(statsTasks).ConfigureAwait(false);
                foreach (var (key, stats) in statsResults)
                {
                    if (stats is not null && matchedByService.TryGetValue(key, out var existing))
                    {
                        matchedByService[key] = existing with
                        {
                            CpuPercent = stats.Value.CpuPercent,
                            MemoryUsageMb = stats.Value.MemoryUsageMb,
                            MemoryLimitMb = stats.Value.MemoryLimitMb
                        };
                    }
                }
            }

            var coreList = new List<ContainerInfo>();
            var toolList = new List<ContainerInfo>();

            foreach (var entry in StackCatalog.OrderBy(e => e.Order))
            {
                var item = matchedByService.TryGetValue(entry.ServiceName, out var found)
                    ? found
                    : CreatePlaceholderContainer(entry);

                if (entry.Category == "tools")
                    toolList.Add(item);
                else
                    coreList.Add(item);
            }

            foreach (var extra in extraContainers)
            {
                if (extra.Category == "tools")
                    toolList.Add(extra);
                else
                    coreList.Add(extra);
            }

            var runningCount = coreList.Count(c => c.State == "running");
            return (true, $"Connected ({runningCount}/{coreList.Count} core running)", coreList, toolList);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Docker Engine socket query failed.");
            return (false, $"Docker socket unreachable: {ex.Message}", BuildOfflineCatalog("core"), BuildOfflineCatalog("tools"));
        }
    }

    public async Task<ActionResultDto> StartContainerAsync(string idOrName, CancellationToken cancellationToken = default)
    {
        var target = await ResolveManagedContainerAsync(idOrName, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return new ActionResultDto(false, $"Managed container '{idOrName}' was not found.");

        if (target.State == "not_created")
            return new ActionResultDto(false, $"Container '{target.DisplayName}' has not been created yet. Run 'docker compose up -d {target.ServiceName}' (or '--profile tools' for tools).");

        using var resp = await _httpClient.PostAsync($"/containers/{Uri.EscapeDataString(target.Id)}/start", content: null, cancellationToken).ConfigureAwait(false);
        if ((int)resp.StatusCode is 204 or 304)
            return new ActionResultDto(true, $"Started {target.DisplayName} ({target.Name}).");

        var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return new ActionResultDto(false, $"Failed to start {target.DisplayName}: HTTP {(int)resp.StatusCode} {err}".Trim());
    }

    public async Task<ActionResultDto> StopContainerAsync(string idOrName, CancellationToken cancellationToken = default)
    {
        var target = await ResolveManagedContainerAsync(idOrName, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return new ActionResultDto(false, $"Managed container '{idOrName}' was not found.");

        if (target.IsSelf || target.IsProtected)
            return new ActionResultDto(false, $"Cannot stop '{target.DisplayName}' from inside itself.");

        if (target.State == "not_created")
            return new ActionResultDto(false, $"Container '{target.DisplayName}' does not exist yet.");

        using var resp = await _httpClient.PostAsync($"/containers/{Uri.EscapeDataString(target.Id)}/stop?t=5", content: null, cancellationToken).ConfigureAwait(false);
        if ((int)resp.StatusCode is 204 or 304)
            return new ActionResultDto(true, $"Stopped {target.DisplayName} ({target.Name}).");

        var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return new ActionResultDto(false, $"Failed to stop {target.DisplayName}: HTTP {(int)resp.StatusCode} {err}".Trim());
    }

    public async Task<ActionResultDto> RestartContainerAsync(string idOrName, CancellationToken cancellationToken = default)
    {
        var target = await ResolveManagedContainerAsync(idOrName, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return new ActionResultDto(false, $"Managed container '{idOrName}' was not found.");

        if (target.IsSelf || target.IsProtected)
            return new ActionResultDto(false, $"Restarting '{target.DisplayName}' from inside itself is disabled to keep the UI reachable.");

        if (target.State == "not_created")
            return new ActionResultDto(false, $"Container '{target.DisplayName}' does not exist yet.");

        using var resp = await _httpClient.PostAsync($"/containers/{Uri.EscapeDataString(target.Id)}/restart?t=5", content: null, cancellationToken).ConfigureAwait(false);
        if ((int)resp.StatusCode == 204)
            return new ActionResultDto(true, $"Restarted {target.DisplayName} ({target.Name}).");

        var err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return new ActionResultDto(false, $"Failed to restart {target.DisplayName}: HTTP {(int)resp.StatusCode} {err}".Trim());
    }

    public async Task<ActionResultDto> StartAllCoreAsync(CancellationToken cancellationToken = default)
    {
        var (available, status, core, _) = await GetContainersAsync(includeStats: false, cancellationToken).ConfigureAwait(false);
        if (!available)
            return new ActionResultDto(false, status);

        var started = 0;
        var errors = new List<string>();
        var byService = core.ToDictionary(c => c.ServiceName, StringComparer.OrdinalIgnoreCase);

        foreach (var service in OrderedStartupServices)
        {
            if (!byService.TryGetValue(service, out var container) || container.State == "not_created" || container.State == "running")
                continue;

            var result = await StartContainerAsync(container.Id, cancellationToken).ConfigureAwait(false);
            if (result.Success)
                started++;
            else
                errors.Add(result.Message);
        }

        return errors.Count == 0
            ? new ActionResultDto(true, started == 0 ? "All existing core containers are already running." : $"Started {started} core container(s).")
            : new ActionResultDto(false, $"Started {started}, errors: {string.Join("; ", errors)}");
    }

    public async Task<ActionResultDto> StopAllSimulatorsAsync(CancellationToken cancellationToken = default)
    {
        var (available, status, core, _) = await GetContainersAsync(includeStats: false, cancellationToken).ConfigureAwait(false);
        if (!available)
            return new ActionResultDto(false, status);

        var stopped = 0;
        var errors = new List<string>();
        var byService = core.ToDictionary(c => c.ServiceName, StringComparer.OrdinalIgnoreCase);

        foreach (var service in OrderedStopSimulatorServices)
        {
            if (!byService.TryGetValue(service, out var container) || container.State != "running")
                continue;

            var result = await StopContainerAsync(container.Id, cancellationToken).ConfigureAwait(false);
            if (result.Success)
                stopped++;
            else
                errors.Add(result.Message);
        }

        return errors.Count == 0
            ? new ActionResultDto(true, stopped == 0 ? "No simulator containers were running." : $"Stopped {stopped} simulator container(s) (RabbitMQ & Dashboard kept running).")
            : new ActionResultDto(false, $"Stopped {stopped}, errors: {string.Join("; ", errors)}");
    }

    public async Task<ContainerLogsDto?> GetContainerLogsAsync(string idOrName, int tail = 150, CancellationToken cancellationToken = default)
    {
        var target = await ResolveManagedContainerAsync(idOrName, cancellationToken).ConfigureAwait(false);
        if (target is null || target.State == "not_created")
            return null;

        tail = Math.Clamp(tail, 10, 1000);
        using var resp = await _httpClient.GetAsync(
            $"/containers/{Uri.EscapeDataString(target.Id)}/logs?stdout=true&stderr=true&tail={tail}&timestamps=true",
            cancellationToken).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
            return null;

        var rawBytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var demuxed = DemultiplexDockerLogs(rawBytes);
        var cleaned = StripAnsiCodes(demuxed);
        var lines = cleaned
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .TakeLast(tail)
            .ToList();

        return new ContainerLogsDto(
            ContainerId: target.Id,
            ContainerName: target.DisplayName,
            LineCount: lines.Count,
            Lines: lines,
            FetchedAtUtc: DateTimeOffset.UtcNow);
    }

    private async Task<ContainerInfo?> ResolveManagedContainerAsync(string idOrName, CancellationToken cancellationToken)
    {
        var (available, _, core, tools) = await GetContainersAsync(includeStats: false, cancellationToken).ConfigureAwait(false);
        if (!available)
            return null;

        return core.Concat(tools).FirstOrDefault(c =>
            (!string.IsNullOrWhiteSpace(c.Id) && c.Id.Equals(idOrName, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(c.ShortId) && c.ShortId.Equals(idOrName, StringComparison.OrdinalIgnoreCase)) ||
            c.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase) ||
            c.ServiceName.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(double CpuPercent, double MemoryUsageMb, double MemoryLimitMb)?> TryGetContainerStatsAsync(
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));

            using var resp = await _httpClient.GetAsync(
                $"/containers/{Uri.EscapeDataString(containerId)}/stats?stream=false&one-shot=true",
                cts.Token).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
                return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var root = doc.RootElement;

            double cpuPercent = 0;
            if (root.TryGetProperty("cpu_stats", out var cpuStats) &&
                root.TryGetProperty("precpu_stats", out var preCpuStats) &&
                cpuStats.TryGetProperty("cpu_usage", out var cpuUsage) &&
                preCpuStats.TryGetProperty("cpu_usage", out var preCpuUsage) &&
                cpuUsage.TryGetProperty("total_usage", out var totalUsageProp) &&
                preCpuUsage.TryGetProperty("total_usage", out var preTotalUsageProp) &&
                cpuStats.TryGetProperty("system_cpu_usage", out var sysUsageProp) &&
                preCpuStats.TryGetProperty("system_cpu_usage", out var preSysUsageProp))
            {
                var cpuDelta = totalUsageProp.GetDouble() - preTotalUsageProp.GetDouble();
                var sysDelta = sysUsageProp.GetDouble() - preSysUsageProp.GetDouble();
                var onlineCpus = cpuStats.TryGetProperty("online_cpus", out var cpusProp) ? cpusProp.GetDouble() : 1.0;
                if (sysDelta > 0 && cpuDelta >= 0)
                {
                    cpuPercent = Math.Round((cpuDelta / sysDelta) * onlineCpus * 100.0, 2);
                }
            }

            double memUsageMb = 0;
            double memLimitMb = 0;
            if (root.TryGetProperty("memory_stats", out var memStats))
            {
                if (memStats.TryGetProperty("usage", out var usageProp))
                {
                    var usage = usageProp.GetDouble();
                    if (memStats.TryGetProperty("stats", out var detailStats) &&
                        detailStats.TryGetProperty("cache", out var cacheProp))
                    {
                        usage = Math.Max(0, usage - cacheProp.GetDouble());
                    }
                    memUsageMb = Math.Round(usage / (1024.0 * 1024.0), 1);
                }

                if (memStats.TryGetProperty("limit", out var limitProp))
                {
                    memLimitMb = Math.Round(limitProp.GetDouble() / (1024.0 * 1024.0), 1);
                }
            }

            return (cpuPercent, memUsageMb, memLimitMb);
        }
        catch
        {
            return null;
        }
    }

    private void DetectComposeProject(List<RawDockerContainer> rawContainers)
    {
        if (!string.IsNullOrWhiteSpace(_detectedComposeProject))
            return;

        foreach (var raw in rawContainers)
        {
            if (IsSelfContainer(raw, _selfHostname) &&
                raw.Labels.TryGetValue("com.docker.compose.project", out var project) &&
                !string.IsNullOrWhiteSpace(project))
            {
                _detectedComposeProject = project;
                return;
            }
        }

        // Fallback: infer from any known energy-twin container
        foreach (var raw in rawContainers)
        {
            if (raw.Name.StartsWith("energy-twin-", StringComparison.OrdinalIgnoreCase) &&
                raw.Labels.TryGetValue("com.docker.compose.project", out var project) &&
                !string.IsNullOrWhiteSpace(project))
            {
                _detectedComposeProject = project;
                return;
            }
        }
    }

    public static bool IsEnergyTwinContainer(RawDockerContainer container, string? composeProject)
    {
        if (container.Name.StartsWith("energy-twin-", StringComparison.OrdinalIgnoreCase))
            return true;

        if (CatalogByContainerName.ContainsKey(container.Name))
            return true;

        if (!string.IsNullOrWhiteSpace(composeProject) &&
            container.Labels.TryGetValue("com.docker.compose.project", out var labelProject) &&
            string.Equals(labelProject, composeProject, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (container.Labels.TryGetValue("com.docker.compose.service", out var service) &&
            CatalogByService.ContainsKey(service) &&
            container.Labels.TryGetValue("com.docker.compose.project", out var proj) &&
            (proj.Contains("energy", StringComparison.OrdinalIgnoreCase) ||
             proj.Contains("echo", StringComparison.OrdinalIgnoreCase) ||
             proj.Contains("simulator", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static bool IsSelfContainer(RawDockerContainer container, string selfHostname)
    {
        if (!string.IsNullOrWhiteSpace(selfHostname) &&
            (container.Id.StartsWith(selfHostname, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(container.Name, selfHostname, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (container.Labels.TryGetValue("com.docker.compose.service", out var service) &&
            string.Equals(service, "web-dashboard", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(container.Name, "energy-twin-web-dashboard", StringComparison.OrdinalIgnoreCase);
    }

    public static ContainerInfo MapToContainerInfo(RawDockerContainer raw, string selfHostname)
    {
        raw.Labels.TryGetValue("com.docker.compose.service", out var composeService);

        ServiceCatalogEntry? entry = null;
        if (!string.IsNullOrWhiteSpace(composeService))
            CatalogByService.TryGetValue(composeService, out entry);

        if (entry is null)
            CatalogByContainerName.TryGetValue(raw.Name, out entry);

        var isSelf = IsSelfContainer(raw, selfHostname) || (entry?.IsDashboardSelf ?? false);
        var health = ParseHealthFromStatus(raw.Status);

        return new ContainerInfo(
            Id: raw.Id,
            ShortId: raw.Id.Length >= 12 ? raw.Id[..12] : raw.Id,
            Name: raw.Name,
            ServiceName: entry?.ServiceName ?? composeService ?? raw.Name,
            DisplayName: entry?.DisplayName ?? raw.Name,
            Description: entry?.Description ?? raw.Image,
            RoleGroup: entry?.RoleGroup ?? "Service",
            Category: entry?.Category ?? "core",
            IsSelf: isSelf,
            IsProtected: isSelf,
            Image: raw.Image,
            State: raw.State,
            Status: raw.Status,
            Health: health,
            CreatedAtUtc: raw.CreatedUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(raw.CreatedUnix) : null,
            Ports: raw.Ports,
            CpuPercent: null,
            MemoryUsageMb: null,
            MemoryLimitMb: null);
    }

    private static IReadOnlyList<ContainerInfo> BuildOfflineCatalog(string category) =>
        StackCatalog
            .Where(e => e.Category == category)
            .OrderBy(e => e.Order)
            .Select(CreatePlaceholderContainer)
            .ToList();

    private static ContainerInfo CreatePlaceholderContainer(ServiceCatalogEntry entry) =>
        new(
            Id: string.Empty,
            ShortId: "—",
            Name: entry.ExpectedContainerName,
            ServiceName: entry.ServiceName,
            DisplayName: entry.DisplayName,
            Description: entry.Description,
            RoleGroup: entry.RoleGroup,
            Category: entry.Category,
            IsSelf: entry.IsDashboardSelf,
            IsProtected: entry.IsDashboardSelf,
            Image: string.Empty,
            State: "not_created",
            Status: entry.Category == "tools" ? "On-demand (profile: tools)" : "Not created",
            Health: "none",
            CreatedAtUtc: null,
            Ports: [],
            CpuPercent: null,
            MemoryUsageMb: null,
            MemoryLimitMb: null);

    private static string ParseHealthFromStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status)) return "none";
        if (status.Contains("(unhealthy)", StringComparison.OrdinalIgnoreCase)) return "unhealthy";
        if (status.Contains("(healthy)", StringComparison.OrdinalIgnoreCase)) return "healthy";
        if (status.Contains("(health: starting)", StringComparison.OrdinalIgnoreCase)) return "starting";
        return "none";
    }

    private static RawDockerContainer ParseRawContainer(JsonElement elem)
    {
        var id = elem.TryGetProperty("Id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
        var image = elem.TryGetProperty("Image", out var imgProp) ? imgProp.GetString() ?? string.Empty : string.Empty;
        var state = elem.TryGetProperty("State", out var stateProp) ? stateProp.GetString()?.ToLowerInvariant() ?? "unknown" : "unknown";
        var status = elem.TryGetProperty("Status", out var statusProp) ? statusProp.GetString() ?? string.Empty : string.Empty;
        var created = elem.TryGetProperty("Created", out var createdProp) ? createdProp.GetInt64() : 0L;

        var name = string.Empty;
        if (elem.TryGetProperty("Names", out var namesProp) && namesProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in namesProp.EnumerateArray())
            {
                var rawName = n.GetString();
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    name = rawName.TrimStart('/');
                    break;
                }
            }
        }

        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (elem.TryGetProperty("Labels", out var labelsProp) && labelsProp.ValueKind == JsonValueKind.Object)
        {
            foreach (var kv in labelsProp.EnumerateObject())
            {
                if (kv.Value.ValueKind == JsonValueKind.String)
                {
                    labels[kv.Name] = kv.Value.GetString() ?? string.Empty;
                }
            }
        }

        var ports = new List<string>();
        if (elem.TryGetProperty("Ports", out var portsProp) && portsProp.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in portsProp.EnumerateArray())
            {
                var priv = p.TryGetProperty("PrivatePort", out var privProp) ? privProp.GetInt32() : 0;
                var pub = p.TryGetProperty("PublicPort", out var pubProp) ? pubProp.GetInt32() : 0;
                var type = p.TryGetProperty("Type", out var typeProp) ? typeProp.GetString() ?? "tcp" : "tcp";
                if (priv <= 0) continue;

                var label = pub > 0 ? $"{pub}→{priv}/{type}" : $"{priv}/{type}";
                if (seen.Add(label))
                    ports.Add(label);
            }
        }

        return new RawDockerContainer(id, name, image, state, status, created, labels, ports);
    }

    /// <summary>
    /// Decodes Docker's 8-byte multiplexed stdout/stderr stream frames, or falls back to UTF-8 text for TTY containers.
    /// </summary>
    public static string DemultiplexDockerLogs(byte[] rawBytes)
    {
        if (rawBytes.Length == 0)
            return string.Empty;

        // Check if payload starts with a valid Docker multiplexed header:
        // byte[0] in {1 (stdout), 2 (stderr)}, byte[1..3] == 0, byte[4..7] == big-endian payload length
        if (rawBytes.Length >= 8 &&
            rawBytes[0] is 1 or 2 &&
            rawBytes[1] == 0 && rawBytes[2] == 0 && rawBytes[3] == 0)
        {
            var firstLen = BinaryPrimitives.ReadUInt32BigEndian(rawBytes.AsSpan(4, 4));
            if (firstLen <= (uint)(rawBytes.Length - 8))
            {
                var sb = new StringBuilder(rawBytes.Length);
                var offset = 0;
                while (offset + 8 <= rawBytes.Length)
                {
                    var streamType = rawBytes[offset];
                    if (streamType is not (0 or 1 or 2) ||
                        rawBytes[offset + 1] != 0 ||
                        rawBytes[offset + 2] != 0 ||
                        rawBytes[offset + 3] != 0)
                    {
                        break;
                    }

                    var len = (int)BinaryPrimitives.ReadUInt32BigEndian(rawBytes.AsSpan(offset + 4, 4));
                    offset += 8;
                    if (len < 0 || offset + len > rawBytes.Length)
                        break;

                    sb.Append(Encoding.UTF8.GetString(rawBytes, offset, len));
                    offset += len;
                }

                if (sb.Length > 0)
                    return sb.ToString();
            }
        }

        return Encoding.UTF8.GetString(rawBytes);
    }

    public static string StripAnsiCodes(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        return AnsiEscapeRegex().Replace(input, string.Empty);
    }

    [GeneratedRegex(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])", RegexOptions.Compiled)]
    private static partial Regex AnsiEscapeRegex();

    public void Dispose()
    {
        _httpClient.Dispose();
    }

    public sealed record RawDockerContainer(
        string Id,
        string Name,
        string Image,
        string State,
        string Status,
        long CreatedUnix,
        Dictionary<string, string> Labels,
        List<string> Ports);
}
