using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TeamInfluxDbShared.Configuration;
using TeamInfluxDbShared.Contracts;
using TeamInfluxDbShared.Services;
using TeamRabbitMQShared.Configuration;
using TelemetryPersistenceWorker.Configuration;
using TelemetryPersistenceWorker.Services;
using Xunit;

namespace TelemetryPersistenceWorker.Tests;

public sealed class RunIdResolutionTests
{
    [Fact]
    public void ResolveRunId_CliSpaceSeparated_TakesPrecedenceOverEnvironment()
    {
        var args = new[] { "--other", "value", "--run-id", "run-cli-space" };
        var (runId, source) = PersistenceWorkerOptions.ResolveRunId(
            args,
            name => name == "SIMULATION_RUN_ID" ? "run-from-env" : null);

        Assert.Equal("run-cli-space", runId);
        Assert.Equal("cli", source);
    }

    [Fact]
    public void ResolveRunId_CliEqualsSyntax_ParsesValue()
    {
        var args = new[] { "--run-id=run-cli-equals" };
        var (runId, source) = PersistenceWorkerOptions.ResolveRunId(
            args,
            name => name == "SIMULATION_RUN_ID" ? "run-from-env" : null);

        Assert.Equal("run-cli-equals", runId);
        Assert.Equal("cli", source);
    }

    [Fact]
    public void ResolveRunId_EnvironmentVariable_UsedWhenCliNotProvided()
    {
        var args = Array.Empty<string>();
        var (runId, source) = PersistenceWorkerOptions.ResolveRunId(
            args,
            name => name == "SIMULATION_RUN_ID" ? "  run-env-2026  " : null);

        Assert.Equal("run-env-2026", runId);
        Assert.Equal("env", source);
    }

    [Fact]
    public void ResolveRunId_DefaultFallback_GeneratesUtcTimestampRunId()
    {
        var fixedUtc = new DateTimeOffset(2026, 12, 13, 21, 5, 9, TimeSpan.Zero);
        var (runId, source) = PersistenceWorkerOptions.ResolveRunId(
            Array.Empty<string>(),
            _ => null,
            () => fixedUtc);

        Assert.Equal("run-20261213-210509Z", runId);
        Assert.Equal("default", source);
    }

    [Fact]
    public void ResolveRunId_BlankCliAndEnv_FallsBackToUtcTimestamp()
    {
        var fixedUtc = new DateTimeOffset(2026, 12, 13, 8, 9, 10, TimeSpan.Zero);
        var args = new[] { "--run-id", "   ", "--run-id=" };
        var (runId, source) = PersistenceWorkerOptions.ResolveRunId(
            args,
            name => name == "SIMULATION_RUN_ID" ? "   " : null,
            () => fixedUtc);

        Assert.Equal("run-20261213-080910Z", runId);
        Assert.Equal("default", source);
    }

    [Fact]
    public void BuildInfluxDbOptions_ReadsEnvironmentAndAppliesDevTokenFallback()
    {
        var env = new Dictionary<string, string?>
        {
            ["INFLUXDB_URL"] = "http://influxdb:8086",
            ["INFLUXDB_ORG"] = "dotnet-team",
            ["INFLUXDB_BUCKET"] = "telemetry-bucket",
            ["INFLUXDB_WRITE_TIMEOUT_MS"] = "3000",
            ["INFLUXDB_MAX_WRITE_RETRIES"] = "1",
            ["INFLUXDB_RETRY_BACKOFF_MS"] = "75",
            ["INFLUXDB_TOKEN"] = ""
        };

        var prevToken = Environment.GetEnvironmentVariable("INFLUXDB_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("INFLUXDB_TOKEN", null);
            var (options, usedFallback) = PersistenceWorkerOptions.BuildInfluxDbOptions(
                configuration: null,
                key => env.TryGetValue(key, out var val) ? val : null);

            Assert.Equal("http://influxdb:8086", options.Url);
            Assert.Equal("dotnet-team", options.Organization);
            Assert.Equal("telemetry-bucket", options.Bucket);
            Assert.Equal(3000, options.WriteTimeoutMs);
            Assert.Equal(1, options.MaxWriteRetries);
            Assert.Equal(75, options.RetryBackoffMs);
            Assert.Equal(PersistenceWorkerOptions.DefaultDevInfluxToken, options.Token);
            Assert.True(usedFallback);
        }
        finally
        {
            Environment.SetEnvironmentVariable("INFLUXDB_TOKEN", prevToken);
        }
    }

    [Fact]
    public void DiContainer_ResolvesPersistenceAndBackgroundWorker()
    {
        var builder = Host.CreateApplicationBuilder();
        var workerOptions = new PersistenceWorkerOptions { RunId = "run-di-test", RunIdSource = "cli" };
        var influxOptions = new InfluxDbOptions
        {
            Url = "http://localhost:8086",
            Token = PersistenceWorkerOptions.DefaultDevInfluxToken,
            Organization = "dotnet",
            Bucket = "sensordata"
        };

        builder.Services.AddSingleton(workerOptions);
        builder.Services.AddSingleton(new RabbitMqConfiguration());
        builder.Services.AddSingleton(influxOptions);
        builder.Services.AddSingleton<IInfluxDbPersistence>(
            sp => new InfluxDbPersistenceService(sp.GetRequiredService<InfluxDbOptions>()));
        builder.Services.AddHostedService<TelemetryPersistenceService>();

        using var host = builder.Build();
        var persistence = host.Services.GetRequiredService<IInfluxDbPersistence>();
        var hostedServices = host.Services.GetServices<IHostedService>();

        Assert.IsType<InfluxDbPersistenceService>(persistence);
        Assert.Contains(hostedServices, s => s is TelemetryPersistenceService);
    }
}

