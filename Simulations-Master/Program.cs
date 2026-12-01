using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Spectre.Console;
using TeamConsoleShared;
using TeamConsoleShared.Components;
using TeamConsoleShared.Layout;

namespace SimulationsMaster;

public static class Program
{
    private const int DefaultPort = 1510;
    private const string TimeStepEnvironmentVariable = "SIMULATION_MASTER_TIME_STEP";

    public static async Task Main(string[] args)
    {
        SimulationTheme.InitializeConsole();

        var cancellationTokenSource = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellationTokenSource.Cancel();
        };

        var engine = new SimulationEngine(DateTime.UtcNow);
        engine.ChangeTimeStep(GetTimeStepFromEnvironment(TimeStepEnvironmentVariable, TimeSpan.FromSeconds(1)));
        if (GetBoolFromEnvironment("SIMULATION_MASTER_AUTO_START", defaultValue: false))
        {
            engine.Start();
        }
        var port = GetPortFromEnvironment("SIMULATION_MASTER_PORT", DefaultPort);
        var server = new TcpSimulationServer(port, engine);
        await using var rabbitBridge = new MasterRabbitMqBridge(engine, () => server.ConnectedClientCount, port);

        var serverTask = server.StartAsync(cancellationTokenSource.Token);

        // Kurz prüfen, ob der Port bereits belegt ist (z. B. durch den Docker-Container energy-twin-simulations-master),
        // bevor das Live-Dashboard gezeichnet wird.
        await Task.WhenAny(serverTask, Task.Delay(100)).ConfigureAwait(false);
        if (serverTask.IsFaulted)
        {
            var fault = serverTask.Exception?.GetBaseException();
            RenderPortConflictMessage(port, fault?.Message);
            return;
        }

        var rabbitTask = rabbitBridge.RunAsync(cancellationTokenSource.Token);

        var lastRenderTime = Stopwatch.GetTimestamp();

        try
        {
            while (!cancellationTokenSource.IsCancellationRequested)
            {
                if (serverTask.IsFaulted)
                    await serverTask.ConfigureAwait(false);

                RenderDashboard(engine, server, port);
                lastRenderTime = Stopwatch.GetTimestamp();

                while (!cancellationTokenSource.IsCancellationRequested)
                {
                    if (!Console.IsInputRedirected && Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(intercept: true);
                        HandleKey(engine, key.Key, cancellationTokenSource);
                        break;
                    }

                    if (SimulationTheme.CheckResize())
                    {
                        break; // Immediate redraw on console resize
                    }

                    if (Stopwatch.GetElapsedTime(lastRenderTime) >= TimeSpan.FromSeconds(1))
                    {
                        break;
                    }

                    await Task.Delay(50, cancellationTokenSource.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown.
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Net.Sockets.SocketException)
        {
            RenderPortConflictMessage(port, exception.Message);
        }
        finally
        {
            cancellationTokenSource.Cancel();
            try
            {
                await server.StopAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Net.Sockets.SocketException)
            {
                AnsiConsole.MarkupLine($"[yellow]Simulation Master shutdown warning:[/] {Markup.Escape(exception.Message)}");
            }

            if (!serverTask.IsFaulted && !serverTask.IsCanceled)
                await serverTask.ConfigureAwait(false);
            if (!rabbitTask.IsFaulted && !rabbitTask.IsCanceled)
                await rabbitTask.ConfigureAwait(false);
            AnsiConsole.MarkupLine("\n[bold yellow]Simulations-Master gestoppt.[/]");
        }
    }

    private static void HandleKey(SimulationEngine engine, ConsoleKey key, CancellationTokenSource cancellationTokenSource)
    {
        switch (key)
        {
            case ConsoleKey.Q:
                cancellationTokenSource.Cancel();
                break;

            case ConsoleKey.P:
                engine.Pause();
                break;

            case ConsoleKey.R:
                engine.Resume();
                break;

            case ConsoleKey.Add:
            case ConsoleKey.OemPlus:
                AdjustTimeStep(engine, increase: true);
                break;

            case ConsoleKey.Subtract:
            case ConsoleKey.OemMinus:
                AdjustTimeStep(engine, increase: false);
                break;

            case ConsoleKey.S:
                engine.Start();
                break;
        }
    }

    private static void AdjustTimeStep(SimulationEngine engine, bool increase)
    {
        var timeSteps = engine.GetAvailableTimeSteps();
        var index = Array.IndexOf(timeSteps, engine.TimeStep);
        if (index < 0)
        {
            var nearest = engine.GetNearestTimeStep(engine.TimeStep);
            index = Array.IndexOf(timeSteps, nearest);
        }

        if (index < 0)
        {
            engine.ChangeTimeStep(timeSteps[0]);
            return;
        }

        var nextIndex = increase ? Math.Min(index + 1, timeSteps.Length - 1) : Math.Max(index - 1, 0);
        engine.ChangeTimeStep(timeSteps[nextIndex]);
    }

    private static void RenderDashboard(SimulationEngine engine, TcpSimulationServer server, int port)
    {
        var snapshot = engine.GetStatusSnapshot();

        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            Console.WriteLine($"[MASTER] Time: {snapshot.CurrentVirtualTime:yyyy-MM-dd HH:mm:ss} | Step: {FormatTimeStep(snapshot.TimeStep)} | Clients: {server.ConnectedClientCount} | Running: {snapshot.IsRunning}");
            return;
        }

        var dashboard = new SimulationDashboard()
            .WithHeader(h =>
            {
                h.Title = "⏱️ Energy Twin: Simulations-Master";
                h.Subtitle = "Zentraler Taktgeber & Zeitsynchronisation";
                h.EndpointLabel = "TCP";
                h.Port = port;
                h.SimulatedTime = snapshot.CurrentVirtualTime;
                h.TickDuration = snapshot.TimeStep;
                h.ModeBadgeMarkup = snapshot.IsRunning ? StatusBadge.Running("BETRIEB") : StatusBadge.Paused("PAUSIERT");
                h.StatusBadgeMarkup = server.ConnectedClientCount > 0
                    ? StatusBadge.Custom($"{server.ConnectedClientCount} CLIENTS", "black", "chartreuse3")
                    : StatusBadge.Stopped("0 CLIENTS");
                h.AccentColor = SimulationTheme.MasterAccent;
            });

        if (!snapshot.IsRunning)
        {
            dashboard.WithNotice("SIMULATION PAUSIERT: Virtueller Takt angehalten. Drücken Sie [S] oder [R] zum Starten/Fortsetzen.");
        }

        var isCompact = !Console.IsOutputRedirected && Console.WindowWidth < 95;
        var timeFormat = isCompact ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss";

        var statusMetrics = new List<MetricItem>
        {
            MetricItem.Text("Virt. Zeit", snapshot.CurrentVirtualTime.ToString(timeFormat), "bold gold1", "🕐"),
            MetricItem.Text("Startzeit", snapshot.StartVirtualTime.ToString(timeFormat), "bold white", "🏁"),
            MetricItem.Text("Schritt", FormatTimeStep(snapshot.TimeStep), "bold cyan", "⏱️"),
            MetricItem.Text("Zustand", snapshot.IsRunning ? "Läuft (Aktiv)" : "Pausiert", snapshot.IsRunning ? "bold green3" : "bold yellow", "⚙️")
        };

        var networkMetrics = new List<MetricItem>
        {
            MetricItem.Number("TCP Port", port, "", "bold cyan", "0", "🔌"),
            MetricItem.Number("Clients", server.ConnectedClientCount, "Knoten", server.ConnectedClientCount > 0 ? "bold green3" : "dim grey", "0", "🔗"),
            MetricItem.Text("Ladder", "1s, 10s, 1m, 1h..7d", "grey74", "📊"),
            MetricItem.Text("Modus", "TCP Text-Streams", "dim grey", "📡")
        };

        dashboard.AddTwoColumns(
            ("Zeitsynchronisation & Taktung", MetricGrid.Create(statusMetrics, 1)),
            ("Netzwerk & Verbundene Clients", MetricGrid.Create(networkMetrics, 1))
        );

        dashboard.WithKeyBindings(
            ("P", "Pause"),
            ("R", "Resume"),
            ("S", "Start"),
            ("+", "Schritt +"),
            ("-", "Schritt -"),
            ("Q", "Beenden")
        );

        dashboard.Render();
    }

    private static void RenderPortConflictMessage(int port, string? detail)
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            Console.Error.WriteLine($"[MASTER] TCP-Port {port} ist bereits belegt ({detail ?? "Port in use"}). Läuft bereits der Docker-Container 'energy-twin-simulations-master'?");
            return;
        }

        SimulationTheme.ResetConsole();
        var panel = new Panel(new Markup(
            $"[bold yellow]TCP-Port {port} ist bereits belegt.[/]\n\n" +
            $"[grey74]Wahrscheinlich läuft der Simulations-Master bereits im Docker-Container[/] [bold cyan]energy-twin-simulations-master[/] [grey74]oder in einem anderen Terminal.[/]\n\n" +
            $"[bold white]Optionen:[/]\n" +
            $"  [bold green]1.[/] Bestehenden Master weiterverwenden (alle lokalen Simulatoren verbinden sich automatisch mit [cyan]localhost:{port}[/]).\n" +
            $"  [bold yellow]2.[/] Docker-Master stoppen: [cyan]docker compose stop simulations-master[/]\n" +
            $"  [bold cyan]3.[/] Alternativen Port nutzen: [cyan]SIMULATION_MASTER_PORT={port + 10} dotnet run --project Simulations-Master/Simulations-Master.csproj[/]" +
            (string.IsNullOrWhiteSpace(detail) ? string.Empty : $"\n\n[grey58]Details: {Markup.Escape(detail)}[/]")))
            .Header("[bold red] Simulations-Master – Port-Konflikt [/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(foreground: Color.Yellow))
            .Expand();

        AnsiConsole.Write(panel);
    }

    private static int GetPortFromEnvironment(string variableName, int defaultPort)
    {
        var value = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(value))
            return defaultPort;

        if (int.TryParse(value, out var port) && port is >= 1 and <= 65535)
            return port;

        throw new InvalidOperationException($"Environment variable {variableName} must contain a TCP port from 1 through 65535.");
    }

    private static bool GetBoolFromEnvironment(string variableName, bool defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        if (bool.TryParse(value, out var result))
            return result;

        if (int.TryParse(value, out var intResult))
            return intResult != 0;

        return defaultValue;
    }

    private static TimeSpan GetTimeStepFromEnvironment(string variableName, TimeSpan defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;

        var normalized = value.Trim();
        var unit = char.ToLowerInvariant(normalized[^1]);
        var numberText = normalized[..^1];
        if (unit is 's' or 'm' or 'h' or 'd' &&
            double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) &&
            double.IsFinite(amount) && amount > 0)
        {
            try
            {
                var parsed = unit switch
                {
                    's' => TimeSpan.FromSeconds(amount),
                    'm' => TimeSpan.FromMinutes(amount),
                    'h' => TimeSpan.FromHours(amount),
                    'd' => TimeSpan.FromDays(amount),
                    _ => defaultValue
                };
                if (parsed > TimeSpan.Zero)
                    return parsed;
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException(
                    $"Environment variable {variableName} must specify a duration within the supported TimeSpan range.");
            }
        }

        if (TimeSpan.TryParse(normalized, CultureInfo.InvariantCulture, out var timeStep) && timeStep > TimeSpan.Zero)
            return timeStep;

        throw new InvalidOperationException(
            $"Environment variable {variableName} must be a positive duration such as 15m or 00:15:00.");
    }

    private static string FormatTimeStep(TimeSpan timeStep)
    {
        if (timeStep == TimeSpan.FromDays(1))
            return "24h";
        if (timeStep.Ticks % TimeSpan.TicksPerDay == 0)
            return $"{timeStep.TotalDays:0.##}d";
        if (timeStep.Ticks % TimeSpan.TicksPerHour == 0)
            return $"{timeStep.TotalHours:0.##}h";
        if (timeStep.Ticks % TimeSpan.TicksPerMinute == 0)
            return $"{timeStep.TotalMinutes:0.##}m";
        if (timeStep.Ticks % TimeSpan.TicksPerSecond == 0)
            return $"{timeStep.TotalSeconds:0.##}s";

        return timeStep.ToString("c", CultureInfo.InvariantCulture);
    }
}
