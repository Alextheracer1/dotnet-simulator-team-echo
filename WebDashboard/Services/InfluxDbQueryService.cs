using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WebDashboard.Models;

namespace WebDashboard.Services;

/// <summary>
/// Lightweight HTTP/Flux client for InfluxDB 2.x used by the WebDashboard for health checks
/// and historical run inspection without introducing extra NuGet dependencies.
/// </summary>
public sealed class InfluxDbQueryService
{
    public const string DefaultDevInfluxToken = "energytwin-dev-token-2026";
    private const string VirtualRangeStart = "2000-01-01T00:00:00Z";
    private const string VirtualRangeStop = "2100-01-01T00:00:00Z";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<InfluxDbQueryService> _logger;

    public string BaseUrl { get; }
    public string PublicUrl { get; }
    public string Organization { get; }
    public string Bucket { get; }
    public string Token { get; }

    public InfluxDbQueryService(
        IHttpClientFactory httpClientFactory,
        ILogger<InfluxDbQueryService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;

        BaseUrl = (Environment.GetEnvironmentVariable("INFLUXDB_URL") ?? "http://localhost:8086").Trim().TrimEnd('/');
        Organization = (Environment.GetEnvironmentVariable("INFLUXDB_ORG") ?? "dotnet").Trim();
        Bucket = (Environment.GetEnvironmentVariable("INFLUXDB_BUCKET") ?? "sensordata").Trim();

        var envToken = Environment.GetEnvironmentVariable("INFLUXDB_TOKEN")?.Trim();
        Token = string.IsNullOrWhiteSpace(envToken) ? DefaultDevInfluxToken : envToken;

        var envPublicUrl = Environment.GetEnvironmentVariable("INFLUXDB_PUBLIC_URL")?.Trim();
        if (!string.IsNullOrWhiteSpace(envPublicUrl))
        {
            PublicUrl = envPublicUrl.TrimEnd('/');
        }
        else if (Uri.TryCreate(BaseUrl, UriKind.Absolute, out var parsed) &&
                 parsed.Host.Equals("influxdb", StringComparison.OrdinalIgnoreCase))
        {
            var hostPort = Environment.GetEnvironmentVariable("INFLUXDB_PORT")?.Trim();
            var portPart = int.TryParse(hostPort, out var p) && p is >= 1 and <= 65535 ? p : 8086;
            PublicUrl = $"http://localhost:{portPart}";
        }
        else
        {
            PublicUrl = BaseUrl;
        }
    }

    public async Task<InfluxHealthInfo> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("InfluxDb");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));

            using var resp = await client.GetAsync($"{BaseUrl}/health", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new InfluxHealthInfo(false, $"HTTP {(int)resp.StatusCode}", string.Empty, Bucket, Organization, PublicUrl);
            }

            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var status = "Healthy";
            var version = string.Empty;
            var isPass = true;

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("status", out var sProp))
                {
                    var rawStatus = sProp.GetString() ?? "pass";
                    isPass = rawStatus.Equals("pass", StringComparison.OrdinalIgnoreCase);
                    status = isPass ? "Healthy" : rawStatus;
                }
                if (root.TryGetProperty("version", out var vProp))
                {
                    version = vProp.GetString() ?? string.Empty;
                }
            }
            catch
            {
                // Non-JSON 200 OK still indicates healthy response
            }

            return new InfluxHealthInfo(isPass, status, version, Bucket, Organization, PublicUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "InfluxDB health check failed.");
            return new InfluxHealthInfo(false, "Offline", string.Empty, Bucket, Organization, PublicUrl);
        }
    }

    public async Task<InfluxRunsResponse> GetRunsAsync(CancellationToken cancellationToken = default)
    {
        var escapedBucket = EscapeFluxString(Bucket);
        var flux = $"""
            base = from(bucket: "{escapedBucket}")
              |> range(start: {VirtualRangeStart}, stop: {VirtualRangeStop})
              |> filter(fn: (r) => r._measurement == "device_telemetry" and r._field == "active_power_w")
              |> group(columns: ["run_id", "device_type", "device_id"])

            base |> count() |> keep(columns: ["run_id", "device_type", "device_id", "_value"]) |> yield(name: "counts")
            base |> first() |> keep(columns: ["run_id", "device_type", "device_id", "_time"]) |> yield(name: "firsts")
            base |> last()  |> keep(columns: ["run_id", "device_type", "device_id", "_time"]) |> yield(name: "lasts")
            """;

        var (ok, csv, error) = await ExecuteFluxQueryAsync(flux, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            return new InfluxRunsResponse(false, error, Bucket, Organization, PublicUrl, []);
        }

        var runs = ParseRunsFromCsv(csv);
        var status = runs.Count == 0
            ? $"Connected to bucket '{Bucket}' — no persisted simulation runs found yet."
            : $"Loaded {runs.Count} simulation run(s) from bucket '{Bucket}'.";

        return new InfluxRunsResponse(true, status, Bucket, Organization, PublicUrl, runs);
    }

    public async Task<InfluxRunDetailResponse> GetRunDetailAsync(
        string runId,
        int maxSeriesPoints = 240,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Any(char.IsControl))
        {
            return new InfluxRunDetailResponse(false, "Invalid run_id.", runId ?? string.Empty, Bucket, 0, null, null, [], []);
        }

        var trimmedRunId = runId.Trim();
        var escapedBucket = EscapeFluxString(Bucket);
        var escapedRunId = EscapeFluxString(trimmedRunId);

        var flux = $"""
            from(bucket: "{escapedBucket}")
              |> range(start: {VirtualRangeStart}, stop: {VirtualRangeStop})
              |> filter(fn: (r) => r._measurement == "device_telemetry")
              |> filter(fn: (r) => r.run_id == "{escapedRunId}")
              |> filter(fn: (r) => r._field == "active_power_w" or r._field == "cumulative_energy_kwh" or r._field == "sequence_number" or r._field == "quality_status")
              |> pivot(rowKey: ["_time"], columnKey: ["_field"], valueColumn: "_value")
              |> keep(columns: ["_time", "device_id", "device_type", "active_power_w", "cumulative_energy_kwh", "sequence_number", "quality_status"])
              |> sort(columns: ["_time"], desc: false)
            """;

        var (ok, csv, error) = await ExecuteFluxQueryAsync(flux, cancellationToken).ConfigureAwait(false);
        if (!ok)
        {
            return new InfluxRunDetailResponse(false, error, trimmedRunId, Bucket, 0, null, null, [], []);
        }

        return ParseRunDetailFromCsv(csv, trimmedRunId, Bucket, maxSeriesPoints);
    }

    private async Task<(bool Ok, string Csv, string Error)> ExecuteFluxQueryAsync(
        string fluxQuery,
        CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("InfluxDb");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                $"{BaseUrl}/api/v2/query?org={Uri.EscapeDataString(Organization)}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Token", Token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/csv"));
            req.Content = new StringContent(fluxQuery, Encoding.UTF8, "application/vnd.flux");

            using var resp = await client.SendAsync(req, cts.Token).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var snippet = body.Length > 240 ? body[..240] + "…" : body;
                return (false, string.Empty, $"InfluxDB query failed (HTTP {(int)resp.StatusCode}): {snippet}".Trim());
            }

            return (true, body, string.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "InfluxDB Flux query failed.");
            return (false, string.Empty, $"InfluxDB unreachable: {ex.Message}");
        }
    }

    public static string EscapeFluxString(string value) =>
        (value ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

    /// <summary>
    /// Parses InfluxDB 2.x annotated CSV responses (including multi-table responses separated by blank lines)
    /// into dictionaries keyed by column header name.
    /// </summary>
    public static List<Dictionary<string, string>> ParseAnnotatedCsv(string csv)
    {
        var rows = new List<Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(csv))
            return rows;

        string[]? currentHeaders = null;
        using var reader = new StringReader(csv);
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                currentHeaders = null;
                continue;
            }

            // Skip Flux CSV annotation rows (#group, #datatype, #default)
            if (line[0] == '#')
                continue;

            var fields = SplitCsvLine(line);
            if (fields.Count == 0)
                continue;

            if (currentHeaders is null)
            {
                currentHeaders = fields.ToArray();
                continue;
            }

            // InfluxDB may repeat the header row when a new schema table starts without a blank line
            if (fields.Count == currentHeaders.Length &&
                fields.Count > 1 &&
                string.Equals(fields[1], "result", StringComparison.Ordinal) &&
                string.Equals(fields[2], "table", StringComparison.Ordinal))
            {
                currentHeaders = fields.ToArray();
                continue;
            }

            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            var limit = Math.Min(currentHeaders.Length, fields.Count);
            for (var i = 0; i < limit; i++)
            {
                var header = currentHeaders[i];
                if (!string.IsNullOrEmpty(header))
                {
                    row[header] = fields[i];
                }
            }

            if (row.Count > 0)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    public static IReadOnlyList<InfluxRunSummary> ParseRunsFromCsv(string csv)
    {
        var rows = ParseAnnotatedCsv(csv);
        var accumulators = new Dictionary<string, RunAccumulator>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            if (!row.TryGetValue("run_id", out var runId) || string.IsNullOrWhiteSpace(runId))
                continue;

            if (!accumulators.TryGetValue(runId, out var acc))
            {
                acc = new RunAccumulator(runId);
                accumulators[runId] = acc;
            }

            if (row.TryGetValue("device_id", out var devId) && !string.IsNullOrWhiteSpace(devId))
                acc.DeviceIds.Add(devId);

            if (row.TryGetValue("device_type", out var devType) && !string.IsNullOrWhiteSpace(devType))
                acc.DeviceTypes.Add(devType.ToLowerInvariant());

            row.TryGetValue("result", out var resultName);

            if (string.Equals(resultName, "counts", StringComparison.OrdinalIgnoreCase))
            {
                if (row.TryGetValue("_value", out var countStr) &&
                    long.TryParse(countStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
                {
                    acc.PointCount += count;
                }
            }
            else if (row.TryGetValue("_time", out var timeStr) &&
                     DateTimeOffset.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ts))
            {
                if (!acc.FirstVirtualTime.HasValue || ts < acc.FirstVirtualTime.Value)
                    acc.FirstVirtualTime = ts;
                if (!acc.LastVirtualTime.HasValue || ts > acc.LastVirtualTime.Value)
                    acc.LastVirtualTime = ts;
            }
        }

        return accumulators.Values
            .OrderByDescending(a => a.LastVirtualTime ?? DateTimeOffset.MinValue)
            .ThenByDescending(a => a.RunId, StringComparer.OrdinalIgnoreCase)
            .Select(a => new InfluxRunSummary(
                RunId: a.RunId,
                PointCount: a.PointCount,
                DeviceCount: a.DeviceIds.Count,
                FirstVirtualTime: a.FirstVirtualTime,
                LastVirtualTime: a.LastVirtualTime,
                DeviceTypes: a.DeviceTypes.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }

    public static InfluxRunDetailResponse ParseRunDetailFromCsv(
        string csv,
        string runId,
        string bucket,
        int maxSeriesPoints = 240)
    {
        var rows = ParseAnnotatedCsv(csv);
        var deviceAccumulators = new Dictionary<string, DeviceRunAccumulator>(StringComparer.OrdinalIgnoreCase);
        var timelineBuckets = new SortedDictionary<DateTimeOffset, TimelinePowerAccumulator>();

        DateTimeOffset? runFirst = null;
        DateTimeOffset? runLast = null;
        long totalPoints = 0;

        foreach (var row in rows)
        {
            if (!row.TryGetValue("_time", out var timeStr) ||
                !DateTimeOffset.TryParse(timeStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ts))
            {
                continue;
            }

            var devId = row.TryGetValue("device_id", out var idVal) && !string.IsNullOrWhiteSpace(idVal)
                ? idVal.Trim()
                : "unknown";
            var devType = row.TryGetValue("device_type", out var typeVal) && !string.IsNullOrWhiteSpace(typeVal)
                ? typeVal.Trim().ToLowerInvariant()
                : "unknown";

            var powerW = TryParseDouble(row, "active_power_w", 0);
            var energyKwh = TryParseDouble(row, "cumulative_energy_kwh", 0);
            var seq = TryParseLong(row, "sequence_number", 0);
            var quality = row.TryGetValue("quality_status", out var qVal) && !string.IsNullOrWhiteSpace(qVal)
                ? qVal.Trim()
                : "GOOD";

            totalPoints++;
            if (!runFirst.HasValue || ts < runFirst.Value) runFirst = ts;
            if (!runLast.HasValue || ts > runLast.Value) runLast = ts;

            var devKey = $"{devType}:{devId}";
            if (!deviceAccumulators.TryGetValue(devKey, out var devAcc))
            {
                devAcc = new DeviceRunAccumulator(devId, devType);
                deviceAccumulators[devKey] = devAcc;
            }

            var powerKw = powerW / 1000.0;
            devAcc.AddSample(ts, powerKw, energyKwh, seq, quality);

            // Aggregate per virtual timestamp for the combined power flow chart
            if (!timelineBuckets.TryGetValue(ts, out var bucketAcc))
            {
                bucketAcc = new TimelinePowerAccumulator();
                timelineBuckets[ts] = bucketAcc;
            }

            bucketAcc.SetDevicePower(devType, devId, powerKw);
        }

        // Build chronological series, carrying forward last known device values across timestamps
        // so that asynchronous device timestamps produce smooth, accurate grid curves.
        var lastKnownPower = new Dictionary<string, (string DeviceType, double PowerKw)>(StringComparer.OrdinalIgnoreCase);
        var fullSeries = new List<PowerHistoryPoint>(timelineBuckets.Count);

        foreach (var (ts, bucketAcc) in timelineBuckets)
        {
            foreach (var (devKey, val) in bucketAcc.DevicePowerKw)
            {
                lastKnownPower[devKey] = val;
            }

            double pvKw = 0, windKw = 0, chargerKw = 0, batteryKw = 0;
            foreach (var (dtype, pKw) in lastKnownPower.Values)
            {
                switch (dtype)
                {
                    case "pv":
                        pvKw += Math.Max(0, pKw);
                        break;
                    case "wind":
                        windKw += Math.Max(0, pKw);
                        break;
                    case "charger":
                        chargerKw += Math.Abs(pKw);
                        break;
                    case "battery":
                        batteryKw += pKw;
                        break;
                }
            }

            var netGridKw = pvKw + windKw - chargerKw - batteryKw;
            fullSeries.Add(new PowerHistoryPoint(
                TimestampUtc: ts,
                VirtualTime: ts,
                PvKw: Math.Round(pvKw, 2),
                WindKw: Math.Round(windKw, 2),
                ChargerKw: Math.Round(chargerKw, 2),
                BatteryKw: Math.Round(batteryKw, 2),
                NetGridKw: Math.Round(netGridKw, 2)));
        }

        var sampledSeries = DownsampleSeries(fullSeries, Math.Clamp(maxSeriesPoints, 20, 1000));

        var devices = deviceAccumulators.Values
            .OrderBy(d => DeviceTypeSortOrder(d.DeviceType))
            .ThenBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(d => d.ToStats())
            .ToList();

        var statusMessage = totalPoints == 0
            ? $"No persisted telemetry points found for run '{runId}'."
            : $"Loaded {totalPoints} point(s) across {devices.Count} device(s) for run '{runId}'.";

        return new InfluxRunDetailResponse(
            Available: true,
            StatusMessage: statusMessage,
            RunId: runId,
            Bucket: bucket,
            TotalPoints: totalPoints,
            FirstVirtualTime: runFirst,
            LastVirtualTime: runLast,
            Devices: devices,
            Series: sampledSeries);
    }

    private static IReadOnlyList<PowerHistoryPoint> DownsampleSeries(List<PowerHistoryPoint> points, int maxPoints)
    {
        if (points.Count <= maxPoints)
            return points;

        var result = new List<PowerHistoryPoint>(maxPoints);
        var step = (double)(points.Count - 1) / (maxPoints - 1);
        for (var i = 0; i < maxPoints; i++)
        {
            var idx = (int)Math.Round(i * step);
            result.Add(points[Math.Clamp(idx, 0, points.Count - 1)]);
        }

        return result;
    }

    private static int DeviceTypeSortOrder(string deviceType) => deviceType switch
    {
        "pv" => 1,
        "wind" => 2,
        "battery" => 3,
        "charger" => 4,
        _ => 50
    };

    private static double TryParseDouble(Dictionary<string, string> row, string key, double fallback) =>
        row.TryGetValue(key, out var raw) &&
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
        double.IsFinite(val)
            ? val
            : fallback;

    private static long TryParseLong(Dictionary<string, string> row, string key, long fallback) =>
        row.TryGetValue(key, out var raw) &&
        long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : fallback;

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == ',')
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else if (c == '"' && current.Length == 0)
                {
                    inQuotes = true;
                }
                else
                {
                    current.Append(c);
                }
            }
        }

        result.Add(current.ToString());
        return result;
    }

    private sealed class RunAccumulator(string runId)
    {
        public string RunId { get; } = runId;
        public long PointCount { get; set; }
        public HashSet<string> DeviceIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DeviceTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public DateTimeOffset? FirstVirtualTime { get; set; }
        public DateTimeOffset? LastVirtualTime { get; set; }
    }

    private sealed class TimelinePowerAccumulator
    {
        public Dictionary<string, (string DeviceType, double PowerKw)> DevicePowerKw { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void SetDevicePower(string deviceType, string deviceId, double powerKw)
        {
            DevicePowerKw[$"{deviceType}:{deviceId}"] = (deviceType, powerKw);
        }
    }

    private sealed class DeviceRunAccumulator(string deviceId, string deviceType)
    {
        public string DeviceId { get; } = deviceId;
        public string DeviceType { get; } = deviceType;

        private long _count;
        private double _sumKw;
        private double _minKw = double.PositiveInfinity;
        private double _maxKw = double.NegativeInfinity;
        private double _latestEnergyKwh;
        private long _lastSeq;
        private string _lastQuality = "GOOD";
        private DateTimeOffset? _firstTime;
        private DateTimeOffset? _lastTime;
        private readonly Dictionary<string, long> _qualityCounts = new(StringComparer.OrdinalIgnoreCase);

        public void AddSample(DateTimeOffset ts, double powerKw, double energyKwh, long seq, string quality)
        {
            _count++;
            _sumKw += powerKw;
            if (powerKw < _minKw) _minKw = powerKw;
            if (powerKw > _maxKw) _maxKw = powerKw;

            if (!_firstTime.HasValue || ts < _firstTime.Value)
                _firstTime = ts;

            if (!_lastTime.HasValue || ts >= _lastTime.Value)
            {
                _lastTime = ts;
                _latestEnergyKwh = energyKwh;
                _lastSeq = seq;
                _lastQuality = quality;
            }

            _qualityCounts[quality] = _qualityCounts.TryGetValue(quality, out var existing) ? existing + 1 : 1;
        }

        public InfluxDeviceRunStats ToStats() => new(
            DeviceId: DeviceId,
            DeviceType: DeviceType,
            PointCount: _count,
            FirstVirtualTime: _firstTime,
            LastVirtualTime: _lastTime,
            AvgPowerKw: _count > 0 ? Math.Round(_sumKw / _count, 2) : 0,
            MinPowerKw: double.IsFinite(_minKw) ? Math.Round(_minKw, 2) : 0,
            MaxPowerKw: double.IsFinite(_maxKw) ? Math.Round(_maxKw, 2) : 0,
            LatestEnergyKwh: Math.Round(_latestEnergyKwh, 2),
            LastSequenceNumber: _lastSeq,
            LastQualityStatus: _lastQuality,
            QualityCounts: new Dictionary<string, long>(_qualityCounts, StringComparer.OrdinalIgnoreCase));
    }
}
