using System;

namespace TeamInfluxDbShared.Configuration;

/// <summary>
/// Configuration options for InfluxDB 2.x telemetry persistence.
/// </summary>
public class InfluxDbOptions
{
    public string Url { get; set; } = "http://localhost:8086";
    public string Token { get; set; } = string.Empty;
    public string Organization { get; set; } = "dotnet";
    public string Bucket { get; set; } = "sensordata";

    /// <summary>
    /// Short HTTP client timeout per write attempt in milliseconds.
    /// </summary>
    public int WriteTimeoutMs { get; set; } = 2500;

    /// <summary>
    /// Bounded number of retries after an initial write failure (1-2 recommended).
    /// </summary>
    public int MaxWriteRetries { get; set; } = 2;

    /// <summary>
    /// Delay between write retries in milliseconds (50-150 ms recommended).
    /// </summary>
    public int RetryBackoffMs { get; set; } = 100;

    public static InfluxDbOptions CreateDefault()
    {
        var options = new InfluxDbOptions();

        var url = Environment.GetEnvironmentVariable("INFLUXDB_URL");
        var token = Environment.GetEnvironmentVariable("INFLUXDB_TOKEN");
        var org = Environment.GetEnvironmentVariable("INFLUXDB_ORG");
        var bucket = Environment.GetEnvironmentVariable("INFLUXDB_BUCKET");
        var timeoutStr = Environment.GetEnvironmentVariable("INFLUXDB_WRITE_TIMEOUT_MS");
        var retriesStr = Environment.GetEnvironmentVariable("INFLUXDB_MAX_WRITE_RETRIES");
        var backoffStr = Environment.GetEnvironmentVariable("INFLUXDB_RETRY_BACKOFF_MS");

        if (!string.IsNullOrWhiteSpace(url)) options.Url = url.Trim();
        if (!string.IsNullOrWhiteSpace(token)) options.Token = token.Trim();
        if (!string.IsNullOrWhiteSpace(org)) options.Organization = org.Trim();
        if (!string.IsNullOrWhiteSpace(bucket)) options.Bucket = bucket.Trim();
        if (int.TryParse(timeoutStr, out var timeoutMs) && timeoutMs > 0) options.WriteTimeoutMs = timeoutMs;
        if (int.TryParse(retriesStr, out var maxRetries) && maxRetries >= 0) options.MaxWriteRetries = maxRetries;
        if (int.TryParse(backoffStr, out var backoffMs) && backoffMs >= 0) options.RetryBackoffMs = backoffMs;

        return options;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
            throw new ArgumentException("InfluxDB Url must not be empty.", nameof(Url));
        if (!Uri.TryCreate(Url, UriKind.Absolute, out _))
            throw new ArgumentException($"InfluxDB Url '{Url}' is not a valid absolute URI.", nameof(Url));
        if (string.IsNullOrWhiteSpace(Token))
            throw new ArgumentException("InfluxDB Token must not be empty.", nameof(Token));
        if (string.IsNullOrWhiteSpace(Organization))
            throw new ArgumentException("InfluxDB Organization must not be empty.", nameof(Organization));
        if (string.IsNullOrWhiteSpace(Bucket))
            throw new ArgumentException("InfluxDB Bucket must not be empty.", nameof(Bucket));
        if (WriteTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(WriteTimeoutMs), "WriteTimeoutMs must be positive.");
        if (MaxWriteRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxWriteRetries), "MaxWriteRetries cannot be negative.");
        if (RetryBackoffMs < 0)
            throw new ArgumentOutOfRangeException(nameof(RetryBackoffMs), "RetryBackoffMs cannot be negative.");
    }
}
