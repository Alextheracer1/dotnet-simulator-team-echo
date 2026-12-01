namespace WebDashboard.Models;

public sealed record DashboardSnapshot(
    DateTimeOffset GeneratedAtUtc,
    SystemConnections Connections,
    MasterStatus Master,
    WeatherStatus Weather,
    EnergyBalance EnergyBalance,
    IReadOnlyList<SimulatorDeviceView> Devices,
    IReadOnlyList<PowerHistoryPoint> History,
    IReadOnlyList<ContainerInfo> CoreContainers,
    IReadOnlyList<ContainerInfo> ToolContainers,
    IReadOnlyList<ActivityLogEntry> RecentActivity);

public sealed record SystemConnections(
    bool RabbitMqConnected,
    long RabbitMqMessagesReceived,
    long RabbitMqCommandsSent,
    bool MasterReachable,
    bool WeatherApiReachable,
    bool DockerAvailable,
    string DockerStatusMessage);

public sealed record MasterStatus(
    bool IsReachable,
    bool IsRunning,
    DateTimeOffset? VirtualTime,
    DateTimeOffset? StartVirtualTime,
    double TimeStepSeconds,
    string TimeStepLabel,
    int ConnectedClients,
    int TcpPort,
    IReadOnlyList<string> AvailableTimeSteps,
    string Source,
    DateTimeOffset? LastUpdatedUtc);

public sealed record WeatherStatus(
    bool IsReachable,
    string Status,
    int TotalRecords,
    int LocationsCount,
    IReadOnlyList<WeatherClientInfo> RegisteredClients,
    WeatherReading? CurrentWeather,
    DateTimeOffset? LastUpdatedUtc);

public sealed record WeatherClientInfo(
    string DeviceId,
    string DeviceType,
    string CallbackUrl,
    double Latitude,
    double Longitude);

public sealed record WeatherReading(
    double Latitude,
    double Longitude,
    DateTimeOffset Timestamp,
    double TemperatureC,
    double PrecipitationMm,
    double CloudCoverPercent,
    double WindSpeedMps,
    double Azimuth,
    double Elevation);

public sealed record EnergyBalance(
    double PvPowerKw,
    double WindPowerKw,
    double TotalGenerationKw,
    double ChargerLoadKw,
    double BatteryPowerKw,
    double NetGridBalanceKw,
    double TotalPvEnergyKwh,
    double TotalWindEnergyKwh,
    double TotalChargerEnergyKwh,
    double? BatterySocPercent);

public sealed record SimulatorDeviceView(
    string Key,
    string DeviceId,
    string DeviceType,
    string DisplayName,
    string Connectivity, // Online | Stale | Offline
    short OperatingState,
    string OperatingStateLabel,
    short ErrorCode,
    bool IsOn,
    double ActivePowerKw,
    double ActivePowerWatts,
    double CumulativeEnergyKwh,
    int ModbusPort,
    DateTimeOffset? VirtualTime,
    DateTimeOffset? LastUpdatedUtc,
    long MessageCount,
    IReadOnlyList<string> ActiveSources,
    IReadOnlyDictionary<string, double> Metrics);

public sealed record PowerHistoryPoint(
    DateTimeOffset TimestampUtc,
    DateTimeOffset? VirtualTime,
    double PvKw,
    double WindKw,
    double ChargerKw,
    double BatteryKw,
    double NetGridKw);

public sealed record ContainerInfo(
    string Id,
    string ShortId,
    string Name,
    string ServiceName,
    string DisplayName,
    string Description,
    string RoleGroup, // Infrastructure | Data | Generator | Storage | Load | Bridge | Dashboard | Tool
    string Category,  // core | tools
    bool IsSelf,
    bool IsProtected,
    string Image,
    string State,     // running | exited | restarting | paused | created | not_created
    string Status,
    string Health,    // healthy | unhealthy | starting | none
    DateTimeOffset? CreatedAtUtc,
    IReadOnlyList<string> Ports,
    double? CpuPercent,
    double? MemoryUsageMb,
    double? MemoryLimitMb,
    bool ImageAvailable = true,
    bool HasTty = false);

public sealed record ActivityLogEntry(
    DateTimeOffset TimestampUtc,
    string Category,
    string Severity, // info | success | warning | error
    string Message);

public sealed record CommandRequest(
    string TargetDeviceType,
    string TargetDeviceId,
    string CommandType,
    double Value = 0,
    string? StringPayload = null);

public sealed record MasterCommandRequest(
    string CommandType,
    string? TimeStep = null,
    double? TimeStepSeconds = null);

public sealed record ActionResultDto(
    bool Success,
    string Message);

public sealed record ContainerLogsDto(
    string ContainerId,
    string ContainerName,
    int LineCount,
    IReadOnlyList<string> Lines,
    DateTimeOffset FetchedAtUtc);
