using TeamRabbitMQShared.Models;
using WebDashboard.Models;

namespace WebDashboard.Services;

/// <summary>
/// Thread-safe state store that aggregates RabbitMQ telemetry, master status, weather data,
/// Docker container snapshots, rolling power history, and activity events.
/// </summary>
public sealed class TelemetryStore
{
    private const int MaxHistoryPoints = 120;
    private const int MaxActivityEntries = 80;
    private static readonly TimeSpan OnlineThreshold = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan NativePreferenceWindow = TimeSpan.FromSeconds(6);

    private static readonly string[] DefaultAvailableTimeSteps =
        ["1s", "10s", "1m", "15m", "1h", "2h", "12h", "24h", "7d"];

    private static readonly Dictionary<string, CanonicalDeviceDefinition> KnownDevices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pv"] = new("pv", "PV-FH-01", "pv", "PV Simulator", 1504, 1),
        ["wind"] = new("wind", "wind-1", "wind", "Wind Turbine", 1505, 2),
        ["battery"] = new("battery", "battery-1", "battery", "Battery Storage", 1503, 3),
        ["charger"] = new("charger", "charger-1", "charger", "Dual-Port Charger", 1502, 4)
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, DeviceRuntimeState> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<PowerHistoryPoint> _history = new();
    private readonly LinkedList<ActivityLogEntry> _activity = new();

    private bool _rabbitMqConnected;
    private long _rabbitMqMessagesReceived;
    private long _rabbitMqCommandsSent;

    private MasterStatus _master = new(
        IsReachable: false,
        IsRunning: false,
        VirtualTime: null,
        StartVirtualTime: null,
        TimeStepSeconds: 3600,
        TimeStepLabel: "1h",
        ConnectedClients: 0,
        TcpPort: 1510,
        AvailableTimeSteps: DefaultAvailableTimeSteps,
        Source: "none",
        LastUpdatedUtc: null);

    private WeatherStatus _weather = new(
        IsReachable: false,
        Status: "Offline",
        TotalRecords: 0,
        LocationsCount: 0,
        RegisteredClients: [],
        CurrentWeather: null,
        LastUpdatedUtc: null);

    private bool _dockerAvailable;
    private string _dockerStatusMessage = "Connecting to Docker socket...";
    private IReadOnlyList<ContainerInfo> _coreContainers = [];
    private IReadOnlyList<ContainerInfo> _toolContainers = [];

    private InfluxHealthInfo _influxHealth = new(
        IsReachable: false,
        Status: "Offline",
        Version: string.Empty,
        Bucket: "sensordata",
        Organization: "dotnet",
        PublicUrl: "http://localhost:8086");

    public TelemetryStore()
    {
        foreach (var def in KnownDevices.Values)
        {
            _devices[def.Key] = new DeviceRuntimeState(def.Key, def.DefaultDeviceId, def.DeviceType, def.DisplayName, def.DefaultPort, def.Order);
        }
    }

    public static string NormalizeDeviceKey(string? deviceType, string? deviceId)
    {
        var type = (deviceType ?? string.Empty).Trim().ToLowerInvariant();
        if (KnownDevices.ContainsKey(type))
            return type;

        var id = (deviceId ?? string.Empty).Trim().ToLowerInvariant();
        if (id.StartsWith("pv")) return "pv";
        if (id.StartsWith("wind")) return "wind";
        if (id.StartsWith("battery")) return "battery";
        if (id.StartsWith("charger")) return "charger";

        return string.IsNullOrWhiteSpace(id) ? (string.IsNullOrWhiteSpace(type) ? "unknown" : type) : $"{type}:{id}";
    }

    public static bool IsGatewayMessage(DeviceTelemetryMessage message)
    {
        var type = (message.DeviceType ?? string.Empty).Trim().ToLowerInvariant();
        var id = (message.DeviceId ?? string.Empty).Trim();

        return type switch
        {
            "pv" => string.Equals(id, "pv-1", StringComparison.OrdinalIgnoreCase),
            "charger" => !message.DeviceSpecificData.ContainsKey("TargetSOC1") &&
                         !message.DeviceSpecificData.ContainsKey("ActivePower1"),
            "battery" => !message.DeviceSpecificData.ContainsKey("SetpointKW") &&
                         !message.DeviceSpecificData.ContainsKey("ChargeEnergyKwh"),
            _ => false
        };
    }

    public void SetRabbitMqStatus(bool connected, long receivedCount)
    {
        lock (_sync)
        {
            _rabbitMqConnected = connected;
            _rabbitMqMessagesReceived = receivedCount;
        }
    }

    public void IncrementCommandsSent()
    {
        lock (_sync)
        {
            _rabbitMqCommandsSent++;
        }
    }

    public void IngestTelemetry(DeviceTelemetryMessage message, DateTimeOffset? nowUtc = null)
    {
        if (message is null)
            return;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var key = NormalizeDeviceKey(message.DeviceType, message.DeviceId);
        var fromGateway = IsGatewayMessage(message);

        lock (_sync)
        {
            if (!_devices.TryGetValue(key, out var state))
            {
                var display = string.IsNullOrWhiteSpace(message.DeviceId) ? key : message.DeviceId;
                state = new DeviceRuntimeState(key, message.DeviceId, message.DeviceType, display, message.ModbusPort, 100);
                _devices[key] = state;
            }

            state.MessageCount++;
            state.LastUpdatedUtc = now;

            if (fromGateway)
            {
                state.LastGatewayUtc = now;
            }
            else
            {
                state.LastNativeUtc = now;
            }

            // If a richer native message arrived very recently, let gateway refresh connectivity
            // without overwriting native-only fields or lower-precision Modbus copies.
            var nativeRecentlyActive = !fromGateway ||
                                       (state.LastNativeUtc.HasValue && (now - state.LastNativeUtc.Value) <= NativePreferenceWindow);

            if (!fromGateway || !state.LastNativeUtc.HasValue || (now - state.LastNativeUtc.Value) > NativePreferenceWindow)
            {
                if (!string.IsNullOrWhiteSpace(message.DeviceId) && (!fromGateway || string.IsNullOrWhiteSpace(state.DeviceId)))
                {
                    state.DeviceId = message.DeviceId;
                }

                state.OperatingState = message.OperatingState;
                state.ErrorCode = message.ErrorCode;
                state.IsOn = message.IsOn;
                state.ActivePowerWatts = message.ActivePowerWatts;
                state.CumulativeEnergyKwh = message.CumulativeEnergyKwh;
                if (message.SequenceNumber > 0)
                    state.SequenceNumber = message.SequenceNumber;
                state.QualityStatus = ResolveQualityStatus(message);
                if (message.ModbusPort > 0)
                    state.ModbusPort = message.ModbusPort;

                if (message.VirtualTime > 0)
                {
                    try
                    {
                        state.VirtualTime = DateTimeOffset.FromUnixTimeSeconds(message.VirtualTime);
                    }
                    catch
                    {
                        // Ignore out-of-range timestamps
                    }
                }

                foreach (var (metricKey, metricValue) in message.DeviceSpecificData)
                {
                    if (double.IsFinite(metricValue))
                    {
                        state.Metrics[metricKey] = metricValue;
                    }
                }

                // Clear PV/Wind PowerLimitKw when native simulator reports limit removed
                if (!fromGateway && !message.DeviceSpecificData.ContainsKey("PowerLimitKw"))
                {
                    state.Metrics.Remove("PowerLimitKw");
                }
            }
            else if (nativeRecentlyActive)
            {
                if (message.SequenceNumber > state.SequenceNumber)
                    state.SequenceNumber = message.SequenceNumber;
                if (string.IsNullOrWhiteSpace(state.QualityStatus) && !string.IsNullOrWhiteSpace(message.QualityStatus))
                    state.QualityStatus = message.QualityStatus.Trim();

                // Keep gateway metrics merged only if missing from native payload
                foreach (var (metricKey, metricValue) in message.DeviceSpecificData)
                {
                    if (double.IsFinite(metricValue) && !state.Metrics.ContainsKey(metricKey))
                    {
                        state.Metrics[metricKey] = metricValue;
                    }
                }
            }
        }
    }

    public static string ResolveQualityStatus(DeviceTelemetryMessage message)
    {
        if (!string.IsNullOrWhiteSpace(message.QualityStatus))
            return message.QualityStatus.Trim();

        if (message.OperatingState == 1)
            return "BOOTING";
        if (message.OperatingState == 3 || message.ErrorCode > 0)
            return "ERR";

        return "GOOD";
    }

    public void UpdateMasterStatus(MasterStatus status)
    {
        lock (_sync)
        {
            _master = status;
        }
    }

    public MasterStatus GetMasterStatus()
    {
        lock (_sync)
        {
            return _master;
        }
    }

    public void UpdateWeatherStatus(WeatherStatus status)
    {
        lock (_sync)
        {
            _weather = status;
        }
    }

    public void UpdateContainers(bool dockerAvailable, string statusMessage, IReadOnlyList<ContainerInfo> core, IReadOnlyList<ContainerInfo> tools)
    {
        lock (_sync)
        {
            _dockerAvailable = dockerAvailable;
            _dockerStatusMessage = statusMessage;
            _coreContainers = core;
            _toolContainers = tools;
        }
    }

    public void UpdateInfluxHealth(InfluxHealthInfo info)
    {
        lock (_sync)
        {
            _influxHealth = info;
        }
    }

    public void AddActivity(string category, string severity, string message)
    {
        lock (_sync)
        {
            _activity.AddFirst(new ActivityLogEntry(DateTimeOffset.UtcNow, category, severity, message));
            while (_activity.Count > MaxActivityEntries)
            {
                _activity.RemoveLast();
            }
        }
    }

    public void RecordHistorySample(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_sync)
        {
            var balance = ComputeEnergyBalanceLocked(now);
            var virtualTime = ResolveCurrentVirtualTimeLocked();

            _history.Enqueue(new PowerHistoryPoint(
                TimestampUtc: now,
                VirtualTime: virtualTime,
                PvKw: Math.Round(balance.PvPowerKw, 2),
                WindKw: Math.Round(balance.WindPowerKw, 2),
                ChargerKw: Math.Round(balance.ChargerLoadKw, 2),
                BatteryKw: Math.Round(balance.BatteryPowerKw, 2),
                NetGridKw: Math.Round(balance.NetGridBalanceKw, 2)));

            while (_history.Count > MaxHistoryPoints)
            {
                _history.Dequeue();
            }
        }
    }

    public DateTimeOffset? GetLatestVirtualTime()
    {
        lock (_sync)
        {
            return ResolveCurrentVirtualTimeLocked();
        }
    }

    public DashboardSnapshot BuildSnapshot(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_sync)
        {
            var deviceViews = _devices.Values
                .OrderBy(d => d.Order)
                .ThenBy(d => d.Key, StringComparer.OrdinalIgnoreCase)
                .Select(d => d.ToView(now))
                .ToList();

            var balance = ComputeEnergyBalanceLocked(now);

            var masterReachable = _master.IsReachable &&
                                  _master.LastUpdatedUtc.HasValue &&
                                  (now - _master.LastUpdatedUtc.Value) <= TimeSpan.FromSeconds(15);

            var effectiveMaster = masterReachable == _master.IsReachable
                ? _master
                : _master with { IsReachable = false };

            var connections = new SystemConnections(
                RabbitMqConnected: _rabbitMqConnected,
                RabbitMqMessagesReceived: _rabbitMqMessagesReceived,
                RabbitMqCommandsSent: _rabbitMqCommandsSent,
                MasterReachable: masterReachable,
                WeatherApiReachable: _weather.IsReachable,
                DockerAvailable: _dockerAvailable,
                DockerStatusMessage: _dockerStatusMessage,
                InfluxDbReachable: _influxHealth.IsReachable,
                InfluxDbStatus: _influxHealth.Status,
                InfluxDbBucket: _influxHealth.Bucket,
                InfluxDbOrg: _influxHealth.Organization,
                InfluxDbPublicUrl: _influxHealth.PublicUrl);

            return new DashboardSnapshot(
                GeneratedAtUtc: now,
                Connections: connections,
                Master: effectiveMaster,
                Weather: _weather,
                EnergyBalance: balance,
                Devices: deviceViews,
                History: _history.ToList(),
                CoreContainers: _coreContainers,
                ToolContainers: _toolContainers,
                RecentActivity: _activity.ToList());
        }
    }

    private DateTimeOffset? ResolveCurrentVirtualTimeLocked()
    {
        if (_master.IsReachable && _master.VirtualTime.HasValue)
            return _master.VirtualTime;

        return _devices.Values
            .Where(d => d.VirtualTime.HasValue)
            .OrderByDescending(d => d.LastUpdatedUtc)
            .Select(d => d.VirtualTime)
            .FirstOrDefault();
    }

    private EnergyBalance ComputeEnergyBalanceLocked(DateTimeOffset now)
    {
        double pvKw = 0, windKw = 0, chargerKw = 0, batteryKw = 0;
        double pvEnergy = 0, windEnergy = 0, chargerEnergy = 0;
        double? batterySoc = null;

        if (_devices.TryGetValue("pv", out var pv))
        {
            pvEnergy = pv.CumulativeEnergyKwh;
            if (pv.IsFresh(now) && pv.OperatingState != 3)
                pvKw = Math.Max(0, pv.ActivePowerWatts / 1000.0);
        }

        if (_devices.TryGetValue("wind", out var wind))
        {
            windEnergy = wind.CumulativeEnergyKwh;
            if (wind.IsFresh(now) && wind.OperatingState != 3)
                windKw = Math.Max(0, wind.ActivePowerWatts / 1000.0);
        }

        if (_devices.TryGetValue("charger", out var charger))
        {
            chargerEnergy = charger.CumulativeEnergyKwh;
            if (charger.IsFresh(now) && charger.OperatingState != 3)
                chargerKw = Math.Abs(charger.ActivePowerWatts / 1000.0);
        }

        if (_devices.TryGetValue("battery", out var battery))
        {
            if (battery.Metrics.TryGetValue("BatterySOC", out var soc))
                batterySoc = soc;

            if (battery.IsFresh(now) && battery.OperatingState != 3)
                batteryKw = battery.ActivePowerWatts / 1000.0; // + = charging (load), - = discharging (supply)
        }

        var totalGeneration = pvKw + windKw;
        var netGrid = totalGeneration - chargerKw - batteryKw;

        return new EnergyBalance(
            PvPowerKw: Math.Round(pvKw, 2),
            WindPowerKw: Math.Round(windKw, 2),
            TotalGenerationKw: Math.Round(totalGeneration, 2),
            ChargerLoadKw: Math.Round(chargerKw, 2),
            BatteryPowerKw: Math.Round(batteryKw, 2),
            NetGridBalanceKw: Math.Round(netGrid, 2),
            TotalPvEnergyKwh: Math.Round(pvEnergy, 2),
            TotalWindEnergyKwh: Math.Round(windEnergy, 2),
            TotalChargerEnergyKwh: Math.Round(chargerEnergy, 2),
            BatterySocPercent: batterySoc.HasValue ? Math.Round(batterySoc.Value, 1) : null);
    }

    private sealed record CanonicalDeviceDefinition(
        string Key,
        string DefaultDeviceId,
        string DeviceType,
        string DisplayName,
        int DefaultPort,
        int Order);

    private sealed class DeviceRuntimeState
    {
        public string Key { get; }
        public string DeviceId { get; set; }
        public string DeviceType { get; }
        public string DisplayName { get; }
        public int Order { get; }

        public short OperatingState { get; set; }
        public short ErrorCode { get; set; }
        public bool IsOn { get; set; }
        public double ActivePowerWatts { get; set; }
        public double CumulativeEnergyKwh { get; set; }
        public long SequenceNumber { get; set; }
        public string QualityStatus { get; set; } = string.Empty;
        public int ModbusPort { get; set; }
        public DateTimeOffset? VirtualTime { get; set; }
        public DateTimeOffset? LastUpdatedUtc { get; set; }
        public DateTimeOffset? LastNativeUtc { get; set; }
        public DateTimeOffset? LastGatewayUtc { get; set; }
        public long MessageCount { get; set; }
        public Dictionary<string, double> Metrics { get; } = new(StringComparer.OrdinalIgnoreCase);

        public DeviceRuntimeState(string key, string deviceId, string deviceType, string displayName, int modbusPort, int order)
        {
            Key = key;
            DeviceId = deviceId;
            DeviceType = deviceType;
            DisplayName = displayName;
            ModbusPort = modbusPort;
            Order = order;
        }

        public bool IsFresh(DateTimeOffset now) =>
            LastUpdatedUtc.HasValue && (now - LastUpdatedUtc.Value) <= OnlineThreshold;

        public SimulatorDeviceView ToView(DateTimeOffset now)
        {
            var connectivity = !LastUpdatedUtc.HasValue
                ? "Offline"
                : (now - LastUpdatedUtc.Value) <= OnlineThreshold
                    ? "Online"
                    : (now - LastUpdatedUtc.Value) <= StaleThreshold
                        ? "Stale"
                        : "Offline";

            var sources = new List<string>(2);
            if (LastNativeUtc.HasValue && (now - LastNativeUtc.Value) <= StaleThreshold)
                sources.Add("native");
            if (LastGatewayUtc.HasValue && (now - LastGatewayUtc.Value) <= StaleThreshold)
                sources.Add("gateway");

            var opLabel = OperatingState switch
            {
                0 => "Off / Idle",
                1 => "Booting",
                2 => "Running",
                3 => "Fault",
                _ => "Unknown"
            };

            return new SimulatorDeviceView(
                Key: Key,
                DeviceId: DeviceId,
                DeviceType: DeviceType,
                DisplayName: DisplayName,
                Connectivity: connectivity,
                OperatingState: OperatingState,
                OperatingStateLabel: opLabel,
                ErrorCode: ErrorCode,
                IsOn: IsOn,
                ActivePowerKw: Math.Round(ActivePowerWatts / 1000.0, 2),
                ActivePowerWatts: Math.Round(ActivePowerWatts, 1),
                CumulativeEnergyKwh: Math.Round(CumulativeEnergyKwh, 2),
                ModbusPort: ModbusPort,
                VirtualTime: VirtualTime,
                LastUpdatedUtc: LastUpdatedUtc,
                MessageCount: MessageCount,
                ActiveSources: sources,
                Metrics: new Dictionary<string, double>(Metrics, StringComparer.OrdinalIgnoreCase),
                SequenceNumber: SequenceNumber,
                QualityStatus: QualityStatus);
        }
    }
}
