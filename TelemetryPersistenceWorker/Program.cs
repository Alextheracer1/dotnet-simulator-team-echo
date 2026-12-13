using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TeamInfluxDbShared.Configuration;
using TeamInfluxDbShared.Contracts;
using TeamInfluxDbShared.Services;
using TeamRabbitMQShared.Configuration;
using TelemetryPersistenceWorker.Configuration;
using TelemetryPersistenceWorker.Services;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff ";
    options.UseUtcTimestamp = true;
});

var (runId, runIdSource) = PersistenceWorkerOptions.ResolveRunId(args);
var workerOptions = new PersistenceWorkerOptions
{
    RunId = runId,
    RunIdSource = runIdSource
};
var rabbitConfig = RabbitMqConfiguration.CreateDefault();
var (influxOptions, usedDevTokenFallback) = PersistenceWorkerOptions.BuildInfluxDbOptions(builder.Configuration);

builder.Services.AddSingleton(workerOptions);
builder.Services.AddSingleton(rabbitConfig);
builder.Services.AddSingleton(influxOptions);
builder.Services.AddSingleton<IInfluxDbPersistence>(
    sp => new InfluxDbPersistenceService(sp.GetRequiredService<InfluxDbOptions>()));
builder.Services.AddHostedService<TelemetryPersistenceService>();
builder.Services.Configure<HostOptions>(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(15);
});

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TelemetryPersistenceWorker");

logger.LogInformation(
    "TelemetryPersistenceWorker configured: RunId={RunId} (source={RunIdSource}), InfluxDB={Url} (Org={Org}, Bucket={Bucket}, Retries={Retries}, TimeoutMs={TimeoutMs}), RabbitMQ={RabbitHost}:{RabbitPort}.",
    workerOptions.RunId,
    workerOptions.RunIdSource,
    influxOptions.Url,
    influxOptions.Organization,
    influxOptions.Bucket,
    influxOptions.MaxWriteRetries,
    influxOptions.WriteTimeoutMs,
    rabbitConfig.HostName,
    rabbitConfig.Port);

if (usedDevTokenFallback)
{
    logger.LogWarning(
        "INFLUXDB_TOKEN was not set; using local dev token fallback '{DefaultToken}'.",
        PersistenceWorkerOptions.DefaultDevInfluxToken);
}

await host.RunAsync();

