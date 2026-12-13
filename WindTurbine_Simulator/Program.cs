using System.Globalization;
using Spectre.Console;
using TeamConsoleShared;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Publisher;
using TeamShared.Simulation;
using TeamShared.Weather;
using WindTurbine_Simulator.Configuration;
using WindTurbine_Simulator.ConsoleApp;
using WindTurbine_Simulator.Domain;
using WindTurbine_Simulator.Modbus;
using WindTurbine_Simulator.Simulation;

SimulationTheme.InitializeConsole();

var ui = new ConsoleUi();
SimulationOptions options = ui.ReadOptions();

var model = new WindTurbineModel(
    options.AirDensityKgPerM3,
    options.RotorAreaM2,
    options.PowerCoefficient,
    options.RatedPowerKw);

using var modbusServer = new WindTurbineModbusService(options.ModbusPort, options.ModbusUnitId);
modbusServer.Start();
if (modbusServer.UsedFallbackPort)
{
    AnsiConsole.MarkupLine($"[bold yellow][[Modbus]][/] Port [bold]{modbusServer.RequestedPort}[/] belegt (z. B. Docker) — lauscht auf Fallback-Port [bold cyan]{modbusServer.Port}[/] (Unit ID: [bold cyan]{modbusServer.UnitId}[/])");
}
else
{
    AnsiConsole.MarkupLine($"[grey62][[Modbus]][/] Server lauscht auf Port [bold cyan]{modbusServer.Port}[/] (Unit ID: [bold cyan]{modbusServer.UnitId}[/])");
}

var rabbitConfig = RabbitMqConfiguration.CreateDefault();
var directTelemetryEnabled = SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled();
await using var rabbitPublisher = directTelemetryEnabled ? new RabbitMqPublisher(rabbitConfig) : null;
await using var rabbitConsumer = new RabbitMqConsumer(rabbitConfig);
AnsiConsole.MarkupLine($"[grey62][[RabbitMQ]][/] Initialisiere Broker-Anbindung auf [bold cyan]{rabbitConfig.HostName}:{rabbitConfig.Port}[/]...");

var runner = new WindTurbineSimulationRunner(model, options, modbusServer, rabbitPublisher, rabbitConsumer);
var statusRenderer = new ConsoleStatusRenderer();
using var cancellationTokenSource = new CancellationTokenSource();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellationTokenSource.Cancel();
};

var masterHost = SimulationEnvironmentConfig.GetMasterHost();
await using var masterClient = new WindSimulationMasterClient(
    masterHost,
    SimulationEnvironmentConfig.GetMasterPort(),
    $"{Environment.MachineName}-WindTurbine");

var csvPath = SimulationLoggingConfig.ResolveCsvLogPath("windturbine-simulator", $"wind-{options.DeviceId}.csv");
await using var csvLogger = csvPath is not null ? new CsvSimulationLogger(csvPath) : null;
ui.PrintStart(options, csvLogger?.FilePath);

var weatherUrl = Environment.GetEnvironmentVariable("WEATHER_SIMULATOR_URL") ?? "http://localhost:5005";
var latitude = double.TryParse(Environment.GetEnvironmentVariable("WIND_LATITUDE"), CultureInfo.InvariantCulture, out var parsedLat) ? parsedLat : options.Latitude;
var longitude = double.TryParse(Environment.GetEnvironmentVariable("WIND_LONGITUDE"), CultureInfo.InvariantCulture, out var parsedLon) ? parsedLon : options.Longitude;

await using var weatherReceiver = await WeatherCallbackReceiver.StartAsync(6100, "wind", cancellationTokenSource.Token);
AnsiConsole.MarkupLine($"[grey62][[Wetter]][/] Callback-Empfänger lauscht auf Port [bold cyan]{weatherReceiver.BoundPort}[/]");
weatherReceiver.StartAutoRegistration(weatherUrl, $"{Environment.MachineName}-WindTurbine", "wind", latitude, longitude);

int? totalSteps = options.Duration.HasValue
    ? (int)Math.Ceiling(options.Duration.Value.TotalSeconds / options.StepInterval.TotalSeconds)
    : null;

try
{
    await masterClient.ConnectWithRetryAsync(cancellationTokenSource.Token);
    SimulationTheme.MarkScreenDirty();
    await foreach (var snapshot in runner.RunAsync(masterClient, weatherReceiver, cancellationTokenSource.Token))
    {
        if (csvLogger is not null)
        {
            await csvLogger.WriteAsync(snapshot, cancellationTokenSource.Token);
        }

        statusRenderer.Render(
            snapshot,
            options,
            runner.CurrentMasterTimeStep,
            totalSteps,
            runner.RabbitMqConnected,
            runner.RabbitMqPublishedCount,
            masterClient.IsConnected,
            runner.WeatherPushActive,
            runner.IsMasterRunning,
            runner.IsFaulted,
            runner.NoticeMessage,
            modbusServer.Port);
    }

    ui.PrintCompleted();
}
catch (OperationCanceledException)
{
    AnsiConsole.MarkupLine("[bold yellow]Simulation wurde abgebrochen.[/]");
}
finally
{
    modbusServer.Stop();
}


