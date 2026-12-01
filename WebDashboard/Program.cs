using WebDashboard.Hubs;
using WebDashboard.Models;
using WebDashboard.Services;

var builder = WebApplication.CreateBuilder(args);

var configuredUrls = builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
if (string.IsNullOrWhiteSpace(configuredUrls))
{
    var port = int.TryParse(Environment.GetEnvironmentVariable("WEB_DASHBOARD_PORT"), out var p) && p is >= 1 and <= 65535
        ? p
        : 8080;
    builder.WebHost.UseUrls($"http://localhost:{port}");
}

builder.Services.AddSignalR();
builder.Services.AddHttpClient("WeatherApi");
builder.Services.AddSingleton<TelemetryStore>();
builder.Services.AddSingleton<DockerContainerService>();
builder.Services.AddSingleton<SimulationBridgeWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SimulationBridgeWorker>());

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// Health endpoint
app.MapGet("/api/health", (TelemetryStore store) =>
{
    var snap = store.BuildSnapshot();
    return Results.Ok(new
    {
        status = "Healthy",
        service = "Energy Twin Web Dashboard",
        generatedAtUtc = snap.GeneratedAtUtc,
        connections = snap.Connections
    });
});

// Full dashboard snapshot
app.MapGet("/api/snapshot", (TelemetryStore store) => Results.Ok(store.BuildSnapshot()));

// Send command to field device via RabbitMQ
app.MapPost("/api/commands/device", async (
    CommandRequest request,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await worker.SendDeviceCommandAsync(request, ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Send command to Simulations-Master via RabbitMQ (Start, Pause, Resume, SetTimeStep, StepUp, StepDown)
app.MapPost("/api/commands/master", async (
    MasterCommandRequest request,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await worker.SendMasterCommandAsync(request, ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Docker container endpoints
app.MapGet("/api/containers", async (DockerContainerService docker, CancellationToken ct) =>
{
    var (available, status, core, tools) = await docker.GetContainersAsync(includeStats: true, ct);
    return Results.Ok(new { available, status, core, tools });
});

app.MapPost("/api/containers/{idOrName}/start", async (
    string idOrName,
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.StartContainerAsync(idOrName, ct);
    store.AddActivity("Docker", result.Success ? "success" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/containers/{idOrName}/stop", async (
    string idOrName,
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.StopContainerAsync(idOrName, ct);
    store.AddActivity("Docker", result.Success ? "warning" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/containers/{idOrName}/restart", async (
    string idOrName,
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.RestartContainerAsync(idOrName, ct);
    store.AddActivity("Docker", result.Success ? "info" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/containers/bulk/start-core", async (
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.StartAllCoreAsync(ct);
    store.AddActivity("Docker", result.Success ? "success" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/containers/bulk/stop-simulators", async (
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.StopAllSimulatorsAsync(ct);
    store.AddActivity("Docker", result.Success ? "warning" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapGet("/api/containers/{idOrName}/logs", async (
    string idOrName,
    int? tail,
    DockerContainerService docker,
    CancellationToken ct) =>
{
    var logs = await docker.GetContainerLogsAsync(idOrName, tail ?? 150, ct);
    return logs is not null
        ? Results.Ok(logs)
        : Results.NotFound(new ActionResultDto(false, $"Logs unavailable for container '{idOrName}'."));
});

// SignalR Hub
app.MapHub<DashboardHub>("/hubs/dashboard");

// Fallback to SPA entry point
app.MapFallbackToFile("index.html");

app.Run();
