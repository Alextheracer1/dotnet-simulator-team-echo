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
builder.Services.AddHttpClient("InfluxDb");
builder.Services.AddSingleton<TelemetryStore>();
builder.Services.AddSingleton<DockerContainerService>();
builder.Services.AddSingleton<DockerTerminalService>();
builder.Services.AddSingleton<InfluxDbQueryService>();
builder.Services.AddSingleton<SimulationBridgeWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SimulationBridgeWorker>());

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(20)
});

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var path = ctx.File.Name;
        if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            ctx.Context.Response.Headers.Pragma = "no-cache";
            ctx.Context.Response.Headers.Expires = "0";
        }
    }
});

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

// Historical telemetry & persistence endpoints (InfluxDB)
app.MapGet("/api/history/runs", async (InfluxDbQueryService influx, CancellationToken ct) =>
{
    var result = await influx.GetRunsAsync(ct);
    return Results.Ok(result);
});

app.MapGet("/api/history/runs/{runId}", async (
    string runId,
    int? maxPoints,
    InfluxDbQueryService influx,
    CancellationToken ct) =>
{
    var result = await influx.GetRunDetailAsync(runId, maxPoints ?? 240, ct);
    return Results.Ok(result);
});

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

// Tool container activate / deactivate endpoints
app.MapPost("/api/tools/{serviceName}/activate", async (
    string serviceName,
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.ActivateToolContainerAsync(serviceName, ct);
    store.AddActivity("Tools", result.Success ? "success" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/tools/{serviceName}/deactivate", async (
    string serviceName,
    DockerContainerService docker,
    TelemetryStore store,
    SimulationBridgeWorker worker,
    CancellationToken ct) =>
{
    var result = await docker.DeactivateToolContainerAsync(serviceName, ct);
    store.AddActivity("Tools", result.Success ? "warning" : "error", result.Message);
    await worker.RefreshContainersAndBroadcastAsync(ct);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Interactive container terminal WebSocket (Tools & Core containers)
app.Map("/ws/containers/{idOrName}/terminal", async (
    HttpContext context,
    string idOrName,
    DockerTerminalService terminalService) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new ActionResultDto(false, "WebSocket upgrade required."));
        return;
    }

    var mode = context.Request.Query["mode"].FirstOrDefault() ?? "attach";
    var cols = int.TryParse(context.Request.Query["cols"].FirstOrDefault(), out var c) ? c : 120;
    var rows = int.TryParse(context.Request.Query["rows"].FirstOrDefault(), out var r) ? r : 32;

    using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    await terminalService.HandleTerminalWebSocketAsync(
        webSocket,
        idOrName,
        mode,
        cols,
        rows,
        context.RequestAborted);
});

// SignalR Hub
app.MapHub<DashboardHub>("/hubs/dashboard");

// Fallback to SPA entry point
app.MapFallbackToFile("index.html");

app.Run();
