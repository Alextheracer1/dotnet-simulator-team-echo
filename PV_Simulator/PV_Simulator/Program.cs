using System;
using System.IO;
using System.Linq;
using PV_Simulator.ConsoleApp;
using PV_Simulator.Domain;
using PV_Simulator.Modbus;
using PV_Simulator.Simulation;
using Spectre.Console;
using TeamConsoleShared;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Publisher;
using TeamShared.Simulation;
using TeamShared.Weather;

SimulationTheme.InitializeConsole();

var input = new ConsoleInput();

try
{
    AnsiConsole.Write(
        new Panel(new Markup("[bold gold1]☀️ PV-Digitalzwilling & Solarsimulator[/]\n[grey62]Digitaler Zwilling zur Erzeugung von Solarstrom[/]"))
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: SimulationTheme.PvAccent))
            .Expand());

    var configuration = input.ReadConfiguration();
    var location = configuration.Location;
    var array = configuration.Array;
    var inverter = configuration.Inverter;
    var settings = configuration.Settings;
    var weatherSettings = configuration.WeatherSettings;
    var masterHost = SimulationEnvironmentConfig.GetMasterHost();
    var masterPort = SimulationEnvironmentConfig.GetMasterPort();
    await using var masterClient = new PvSimulationMasterClient(
        masterHost,
        masterPort,
        $"{Environment.MachineName}-PV-{array.DeviceId}");
    await masterClient.ConnectWithRetryAsync();
    var masterEnvironment = await masterClient.RequestEnvironmentAsync()
        ?? throw new IOException("Der Simulation Master hat keine Startzeit geliefert.");
    settings = new SimulationSettings(
        new DateTimeOffset(DateTime.SpecifyKind(masterEnvironment.VirtualTime, DateTimeKind.Utc)),
        settings.TimeStep,
        settings.SpeedMultiplier,
        settings.Duration);
    using var deviceIdLease = new DeviceIdLease(array.DeviceId);
    var engine = new SimulationEngine(location, array, inverter, settings, weatherSettings);
    var renderer = new ConsoleStatusRenderer();
    var runner = new SimulationRunner(renderer);
    var weatherUrl = Environment.GetEnvironmentVariable("WEATHER_SIMULATOR_URL") ?? "http://localhost:5005";
    await using var weatherReceiver = await WeatherCallbackReceiver.StartAsync(6000, "pv");
    AnsiConsole.MarkupLine($"[grey62][[Wetter]][/] Callback-Empfänger lauscht auf Port [bold cyan]{weatherReceiver.BoundPort}[/]");
    weatherReceiver.StartAutoRegistration(weatherUrl, array.DeviceId, "pv", location.Latitude, location.Longitude);

    var modbusPort = GetModbusPort();
    using var modbusServer = new PvModbusService(modbusPort, 1);
    modbusServer.Start();
    if (modbusServer.UsedFallbackPort)
    {
        AnsiConsole.MarkupLine($"[bold yellow][[Modbus]][/] Port [bold]{modbusServer.RequestedPort}[/] belegt (z. B. Docker) — lauscht auf Fallback-Port [bold cyan]{modbusServer.Port}[/] (Unit ID: [bold cyan]1[/])");
    }
    else
    {
        AnsiConsole.MarkupLine($"[grey62][[Modbus]][/] Server lauscht auf Port [bold cyan]{modbusServer.Port}[/] (Unit ID: [bold cyan]1[/])");
    }

    var rabbitConfig = RabbitMqConfiguration.CreateDefault();
    var directTelemetryEnabled = SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled();
    await using var rabbitPublisher = directTelemetryEnabled ? new RabbitMqPublisher(rabbitConfig) : null;
    await using var rabbitConsumer = new RabbitMqConsumer(rabbitConfig);
    AnsiConsole.MarkupLine($"[grey62][[RabbitMQ]][/] Initialisiere Broker-Anbindung auf [bold cyan]{rabbitConfig.HostName}:{rabbitConfig.Port}[/]...");

    var csvPath = SimulationLoggingConfig.ResolveCsvLogPath("pv-simulator", $"pv-{array.DeviceId}.csv");
    await using var csvLogger = csvPath is not null ? new CsvSimulationLogger(csvPath, array, inverter) : null;
    AnsiConsole.MarkupLine(csvLogger is not null
        ? $"[grey62]CSV-Protokoll:[/] [bold cyan]{Markup.Escape(csvLogger.FilePath)}[/]"
        : "[grey62]CSV-Protokoll:[/] [dim grey]Deaktiviert (Opt-in via SIMULATION_CSV_LOGGING=true)[/]");

    using var cancellationTokenSource = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellationTokenSource.Cancel();
    };

    SimulationTheme.MarkScreenDirty();
    await runner.RunAsync(engine, location, array, inverter, settings, csvLogger, masterClient, weatherReceiver, modbusServer, rabbitPublisher, rabbitConsumer, cancellationTokenSource.Token);
    AnsiConsole.MarkupLine("\n[bold green]Simulation abgeschlossen.[/]");
}
catch (OperationCanceledException)
{
    AnsiConsole.MarkupLine("\n[bold yellow]Simulation wurde abgebrochen.[/]");
}
catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
{
    AnsiConsole.MarkupLine($"[bold red]Simulation konnte nicht gestartet werden:[/] {Markup.Escape(exception.Message)}");
}

static int GetModbusPort()
{
    var value = Environment.GetEnvironmentVariable("PV_MODBUS_PORT");
    if (string.IsNullOrWhiteSpace(value))
        return 1504;

    if (int.TryParse(value, out var port) && port is >= 1024 and <= 65535)
        return port;

    throw new InvalidOperationException("PV_MODBUS_PORT muss einen TCP-Port von 1024 bis 65535 enthalten.");
}


