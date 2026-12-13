using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using TeamInfluxDbShared.Configuration;

namespace TelemetryPersistenceWorker.Configuration;

/// <summary>
/// Runtime configuration for the standalone <c>TelemetryPersistenceWorker</c> host.
/// </summary>
public sealed class PersistenceWorkerOptions
{
    public const string DefaultQueueName = "q.sim.telemetry.influxdb";
    public const string DefaultTelemetryTopicPattern = "sim.telemetry.#";
    public const int DefaultQueueMaxLength = 50;
    public const string DefaultQueueOverflowBehavior = "drop-head";
    public const ushort DefaultPrefetchCount = 1;
    public const string DefaultDevInfluxToken = "energytwin-dev-token-2026";

    public string RunId { get; set; } = string.Empty;
    public string RunIdSource { get; set; } = "default";
    public string QueueName { get; set; } = DefaultQueueName;
    public string TelemetryTopicPattern { get; set; } = DefaultTelemetryTopicPattern;
    public int QueueMaxLength { get; set; } = DefaultQueueMaxLength;
    public string QueueOverflowBehavior { get; set; } = DefaultQueueOverflowBehavior;
    public ushort PrefetchCount { get; set; } = DefaultPrefetchCount;
    public TimeSpan WriteFailureCooldown { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan BrokerReconnectDelay { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan InFlightDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public IDictionary<string, object?> BuildQueueArguments()
    {
        return new Dictionary<string, object?>
        {
            ["x-max-length"] = QueueMaxLength,
            ["x-overflow"] = QueueOverflowBehavior
        };
    }

    public static (string RunId, string Source) ResolveRunId(
        string[] args,
        Func<string, string?>? getEnvironmentVariable = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        if (args is { Length: > 0 })
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrWhiteSpace(arg))
                    continue;

                if (arg.Equals("--run-id", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        var candidate = args[i + 1];
                        if (!string.IsNullOrWhiteSpace(candidate) && !candidate.StartsWith("--", StringComparison.Ordinal))
                        {
                            return (candidate.Trim(), "cli");
                        }
                    }
                }
                else if (arg.StartsWith("--run-id=", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = arg["--run-id=".Length..];
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        return (candidate.Trim(), "cli");
                    }
                }
            }
        }

        var readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var envRunId = readEnv("SIMULATION_RUN_ID");
        if (!string.IsNullOrWhiteSpace(envRunId))
        {
            return (envRunId.Trim(), "env");
        }

        var utcNow = (utcNowProvider ?? (() => DateTimeOffset.UtcNow))();
        return ($"run-{utcNow:yyyyMMdd-HHmmss}Z", "default");
    }

    public static (InfluxDbOptions Options, bool UsedDevTokenFallback) BuildInfluxDbOptions(
        IConfiguration? configuration = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        var options = InfluxDbOptions.CreateDefault();

        if (getEnvironmentVariable is not null)
        {
            var envUrl = getEnvironmentVariable("INFLUXDB_URL");
            var envToken = getEnvironmentVariable("INFLUXDB_TOKEN");
            var envOrg = getEnvironmentVariable("INFLUXDB_ORG");
            var envBucket = getEnvironmentVariable("INFLUXDB_BUCKET");
            var envTimeout = getEnvironmentVariable("INFLUXDB_WRITE_TIMEOUT_MS");
            var envRetries = getEnvironmentVariable("INFLUXDB_MAX_WRITE_RETRIES");
            var envBackoff = getEnvironmentVariable("INFLUXDB_RETRY_BACKOFF_MS");

            if (!string.IsNullOrWhiteSpace(envUrl)) options.Url = envUrl.Trim();
            if (!string.IsNullOrWhiteSpace(envToken)) options.Token = envToken.Trim();
            if (!string.IsNullOrWhiteSpace(envOrg)) options.Organization = envOrg.Trim();
            if (!string.IsNullOrWhiteSpace(envBucket)) options.Bucket = envBucket.Trim();
            if (int.TryParse(envTimeout, out var timeoutMs) && timeoutMs > 0) options.WriteTimeoutMs = timeoutMs;
            if (int.TryParse(envRetries, out var maxRetries) && maxRetries >= 0) options.MaxWriteRetries = maxRetries;
            if (int.TryParse(envBackoff, out var backoffMs) && backoffMs >= 0) options.RetryBackoffMs = backoffMs;
        }

        if (configuration is not null)
        {
            var cfgUrl = configuration["InfluxDb:Url"];
            var cfgToken = configuration["InfluxDb:Token"];
            var cfgOrg = configuration["InfluxDb:Organization"];
            var cfgBucket = configuration["InfluxDb:Bucket"];
            var cfgTimeout = configuration["InfluxDb:WriteTimeoutMs"];
            var cfgRetries = configuration["InfluxDb:MaxWriteRetries"];
            var cfgBackoff = configuration["InfluxDb:RetryBackoffMs"];

            if (!string.IsNullOrWhiteSpace(cfgUrl)) options.Url = cfgUrl.Trim();
            if (!string.IsNullOrWhiteSpace(cfgToken)) options.Token = cfgToken.Trim();
            if (!string.IsNullOrWhiteSpace(cfgOrg)) options.Organization = cfgOrg.Trim();
            if (!string.IsNullOrWhiteSpace(cfgBucket)) options.Bucket = cfgBucket.Trim();
            if (int.TryParse(cfgTimeout, out var timeoutMs) && timeoutMs > 0) options.WriteTimeoutMs = timeoutMs;
            if (int.TryParse(cfgRetries, out var maxRetries) && maxRetries >= 0) options.MaxWriteRetries = maxRetries;
            if (int.TryParse(cfgBackoff, out var backoffMs) && backoffMs >= 0) options.RetryBackoffMs = backoffMs;
        }

        var usedDevTokenFallback = false;
        if (string.IsNullOrWhiteSpace(options.Token))
        {
            options.Token = DefaultDevInfluxToken;
            usedDevTokenFallback = true;
        }

        options.Validate();
        return (options, usedDevTokenFallback);
    }
}

