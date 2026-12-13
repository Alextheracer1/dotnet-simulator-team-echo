using System;
using System.Threading;
using System.Threading.Tasks;
using PV_Simulator.ConsoleApp;
using PV_Simulator.Domain;
using PV_Simulator.Modbus;
using TeamRabbitMQShared.Consumer;
using TeamRabbitMQShared.Models;
using TeamRabbitMQShared.Publisher;
using TeamShared;
using TeamShared.Simulation;
using TeamShared.Weather;

namespace PV_Simulator.Simulation;

public sealed class SimulationRunner(ConsoleStatusRenderer renderer)
{
    private WeatherControlSelection _selectedWeatherControl;
    private bool _quitRequested;
    private string? _noticeMessage;
    private DateTime _noticeExpiresAtUtc;
    private long _telemetrySequence;
    private TelemetryQualityFlags _lastPublishedQualityFlags;
    private bool _lastWeatherUncertain;
    private bool _lastIsFaulted;

    private string? CurrentNotice => DateTime.UtcNow <= _noticeExpiresAtUtc ? _noticeMessage : null;

    private void SetNotice(string message, int seconds = 4)
    {
        _noticeMessage = message;
        _noticeExpiresAtUtc = DateTime.UtcNow.AddSeconds(seconds);
    }

    public async Task RunAsync(
        SimulationEngine engine,
        Location location,
        PvArray array,
        Inverter inverter,
        SimulationSettings settings,
        CsvSimulationLogger? csvLogger,
        ITimeMasterClient masterClient,
        WeatherCallbackReceiver? weatherReceiver = null,
        PvModbusService? modbusService = null,
        IRabbitMqPublisher? rabbitPublisher = null,
        IRabbitMqConsumer? rabbitConsumer = null,
        CancellationToken cancellationToken = default)
    {
        if (modbusService?.UsedFallbackPort == true)
        {
            SetNotice($"Modbus-Port {modbusService.RequestedPort} belegt (z. B. Docker) — verwende Fallback-Port {modbusService.Port}.", seconds: 15);
        }

        if (rabbitPublisher != null)
        {
            await rabbitPublisher.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        if (rabbitConsumer != null)
        {
            await rabbitConsumer.StartAsync(cancellationToken).ConfigureAwait(false);
            var deviceIdKey = array.DeviceId.Trim().ToLowerInvariant().Replace(' ', '_');
            await rabbitConsumer.SubscribeCommandsAsync("sim.commands.pv.#", cmd => HandleRemoteCommandAsync(cmd, engine), cancellationToken).ConfigureAwait(false);
            await rabbitConsumer.SubscribeCommandsAsync($"sim.commands.*.{deviceIdKey}", cmd => HandleRemoteCommandAsync(cmd, engine), cancellationToken).ConfigureAwait(false);
        }

        await masterClient.ConnectWithRetryAsync(cancellationToken).ConfigureAwait(false);
        var initialEnvironment = await masterClient.RequestEnvironmentAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("Der Simulation Master hat keine Startzeit geliefert.");
        var currentVirtualTime = ToUtcOffset(initialEnvironment.VirtualTime);
        var startVirtualTime = currentVirtualTime;
        var masterTimeStep = initialEnvironment.TimeStep > TimeSpan.Zero
            ? initialEnvironment.TimeStep
            : TimeSpan.FromSeconds(1);
        var isRunning = initialEnvironment.IsRunning;
        var elapsed = TimeSpan.Zero;
        Task<SimulationMessage?>? messageTask = masterClient.WaitForNextMessageAsync(cancellationToken);
        Task? connectionTask = null;

        using var fallbackTimer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var fallbackTick = fallbackTimer.WaitForNextTickAsync(cancellationToken).AsTask();

        void SyncQualityMetadataIfChanged()
        {
            if (modbusService is null)
                return;

            var currentFlags = TelemetryQualityStatus.BuildFlags(
                hasError: _lastIsFaulted,
                isPaused: !isRunning,
                isTimeUncertain: !masterClient.IsConnected,
                isWeatherUncertain: _lastWeatherUncertain);

            if (currentFlags != _lastPublishedQualityFlags)
            {
                var sequenceNumber = Interlocked.Increment(ref _telemetrySequence);
                _lastPublishedQualityFlags = currentFlags;
                modbusService.UpdateQualityMetadata(sequenceNumber, currentFlags);
            }
        }

        async Task AdvanceAndLogAsync(DateTimeOffset targetTime, TimeSpan timeStep, WeatherSnapshotDto? externalWeather = null)
        {
            currentVirtualTime = targetTime;
            elapsed = targetTime - startVirtualTime;
            if (elapsed < TimeSpan.Zero)
                elapsed = TimeSpan.Zero;

            if (modbusService != null)
            {
                var modbusSetpoint = modbusService.ReadPowerLimitSetpoint();
                if (modbusSetpoint < float.MaxValue && modbusSetpoint > 0)
                {
                    var modbusLimitKw = modbusSetpoint > 1000 ? modbusSetpoint / 1000.0 : modbusSetpoint;
                    if (!engine.PowerLimitKw.HasValue || modbusLimitKw < engine.PowerLimitKw.Value)
                    {
                        engine.SetPowerLimitKw(modbusLimitKw);
                    }
                }
            }

            var snapshot = engine.AdvanceTo(targetTime, timeStep, externalWeather);
            var isWeatherUncertain = externalWeather is null || Math.Abs((externalWeather.Timestamp - targetTime).TotalSeconds) > 1.5;
            var isFaulted = snapshot.ManualFaultActive || snapshot.InverterStatus == InverterStatus.Faulted;
            var qualityFlags = TelemetryQualityStatus.BuildFlags(
                hasError: isFaulted,
                isPaused: !isRunning,
                isTimeUncertain: !masterClient.IsConnected,
                isWeatherUncertain: isWeatherUncertain);
            var sequenceNumber = Interlocked.Increment(ref _telemetrySequence);
            _lastWeatherUncertain = isWeatherUncertain;
            _lastIsFaulted = isFaulted;
            _lastPublishedQualityFlags = qualityFlags;

            modbusService?.Update(snapshot, sequenceNumber, qualityFlags);

            if (rabbitPublisher != null)
            {
                var telemetry = new DeviceTelemetryMessage
                {
                    DeviceId = array.DeviceId,
                    DeviceType = "pv",
                    Timestamp = DateTime.UtcNow,
                    VirtualTime = targetTime.ToUnixTimeSeconds(),
                    OperatingState = (short)(isFaulted ? 3 : (snapshot.InverterStatus == InverterStatus.Running ? 2 : 0)),
                    ErrorCode = (short)(isFaulted ? 1 : 0),
                    ActivePowerWatts = snapshot.PowerKilowatts * 1000.0,
                    CumulativeEnergyKwh = snapshot.DailyEnergyKilowattHours,
                    IsOn = snapshot.InverterStatus != InverterStatus.Off,
                    ModbusPort = modbusService?.Port ?? 1504,
                    ModbusUnitId = modbusService?.UnitId ?? 1,
                    SequenceNumber = sequenceNumber,
                    QualityStatus = TelemetryQualityStatus.Format(qualityFlags)
                };
                telemetry.SetMetric("Irradiance", snapshot.IrradianceWattsPerSquareMeter);
                telemetry.SetMetric("Temperature", snapshot.Weather.AmbientTemperatureCelsius);
                telemetry.SetMetric("CloudCover", snapshot.Weather.CloudCoverFraction * 100.0);
                if (engine.PowerLimitKw.HasValue)
                {
                    telemetry.SetMetric("PowerLimitKw", engine.PowerLimitKw.Value);
                }

                await rabbitPublisher.PublishTelemetryAsync(telemetry, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            var speedMultiplier = timeStep.TotalSeconds;
            var totalSteps = settings.Duration.HasValue ? GetTotalSteps(settings.Duration.Value, timeStep) : 0;
            renderer.Render(
                snapshot,
                location,
                array,
                inverter,
                settings.Duration,
                speedMultiplier,
                totalSteps,
                GetSelectedWeatherControlName(),
                timeStep,
                rabbitPublisher?.IsConnected ?? rabbitConsumer?.IsConnected ?? false,
                rabbitPublisher?.PublishedCount ?? 0,
                masterClient.IsConnected,
                externalWeather is not null,
                isRunning,
                modbusService?.Port ?? 1504,
                CurrentNotice);
            if (csvLogger != null)
            {
                await csvLogger.WriteAsync(snapshot, location.Name, cancellationToken);
            }
        }

        while (!_quitRequested && (!settings.Duration.HasValue || elapsed < settings.Duration.Value))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var waitTasks = new List<Task> { fallbackTick };
            if (messageTask is not null)
                waitTasks.Add(messageTask);
            if (connectionTask is not null)
                waitTasks.Add(connectionTask);

            var completed = await Task.WhenAny(waitTasks).ConfigureAwait(false);

            if (connectionTask is not null && completed == connectionTask)
            {
                await connectionTask.ConfigureAwait(false);
                connectionTask = null;
                var environment = await masterClient.RequestEnvironmentAsync(cancellationToken).ConfigureAwait(false);
                if (environment is not null)
                {
                    currentVirtualTime = ToUtcOffset(environment.VirtualTime);
                    masterTimeStep = environment.TimeStep > TimeSpan.Zero ? environment.TimeStep : masterTimeStep;
                    isRunning = environment.IsRunning;
                    elapsed = Max(TimeSpan.Zero, currentVirtualTime - startVirtualTime);
                }
                SyncQualityMetadataIfChanged();
                messageTask = masterClient.WaitForNextMessageAsync(cancellationToken);
                continue;
            }

            ReadRuntimeControls(engine, cancellationToken);

            if (messageTask is not null && completed == messageTask)
            {
                var message = await messageTask.ConfigureAwait(false);
                messageTask = null;

                if (message is null)
                {
                    SyncQualityMetadataIfChanged();
                    if (connectionTask is null)
                        connectionTask = masterClient.ConnectWithRetryAsync(cancellationToken);
                }
                else if (message.Type == SimulationMessageTypes.Environment)
                {
                    currentVirtualTime = ToUtcOffset(message.VirtualTime);
                    masterTimeStep = message.TimeStep > TimeSpan.Zero ? message.TimeStep : masterTimeStep;
                    isRunning = message.IsRunning;
                    elapsed = Max(TimeSpan.Zero, currentVirtualTime - startVirtualTime);
                    SyncQualityMetadataIfChanged();
                    messageTask = masterClient.WaitForNextMessageAsync(cancellationToken);
                }
                else if (message.Type == SimulationMessageTypes.TimeStep)
                {
                    currentVirtualTime = ToUtcOffset(message.VirtualTime);
                    masterTimeStep = message.TimeStep > TimeSpan.Zero ? message.TimeStep : masterTimeStep;
                    isRunning = message.IsRunning;

                    WeatherSnapshotDto? snapshotDto = null;
                    if (weatherReceiver != null)
                    {
                        snapshotDto = await weatherReceiver.WaitForSnapshotAsync(
                            message.VirtualTime,
                            TimeSpan.FromSeconds(3),
                            cancellationToken).ConfigureAwait(false);
                    }

                    await AdvanceAndLogAsync(currentVirtualTime, masterTimeStep, snapshotDto).ConfigureAwait(false);

                    try
                    {
                        await masterClient.SendAcknowledgementAsync(
                            message.Sequence,
                            message.VirtualTime,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException exception)
                    {
                        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
                            Console.Error.WriteLine($"[Simulation Master] ACK fehlgeschlagen: {exception.Message}");
                        SetNotice("Verbindung zum Simulations-Master unterbrochen — versuche Reconnect...");
                        SyncQualityMetadataIfChanged();
                        if (connectionTask is null)
                            connectionTask = masterClient.ConnectWithRetryAsync(cancellationToken);
                    }

                    if (masterClient.IsConnected)
                        messageTask = masterClient.WaitForNextMessageAsync(cancellationToken);
                }
                else
                {
                    messageTask = masterClient.WaitForNextMessageAsync(cancellationToken);
                }
            }

            if (completed == fallbackTick)
            {
                if (!await fallbackTick.ConfigureAwait(false))
                    break;

                if (!masterClient.IsConnected && isRunning)
                    await AdvanceAndLogAsync(currentVirtualTime + masterTimeStep, masterTimeStep, weatherReceiver?.LatestSnapshot).ConfigureAwait(false);

                fallbackTick = fallbackTimer.WaitForNextTickAsync(cancellationToken).AsTask();
            }
        }
    }

    private void ReadRuntimeControls(SimulationEngine engine, CancellationToken cancellationToken)
    {
        while (!Console.IsInputRedirected && Console.KeyAvailable)
        {
            var key = Console.ReadKey(intercept: true).Key;
            if (key == ConsoleKey.P)
            {
                SetNotice("Pause und Fortsetzen werden vom Simulations-Master gesteuert.");
            }
            else if (key == ConsoleKey.Q)
            {
                _quitRequested = true;
            }
            else
            {
                HandleRuntimeKey(key, engine);
            }
        }
    }

    private void HandleRuntimeKey(ConsoleKey key, SimulationEngine engine)
    {
        switch (key)
        {
            case ConsoleKey.C:
                _selectedWeatherControl = WeatherControlSelection.CloudCover;
                SetNotice("Wolkenbedeckung ausgewählt: [+/-] ändert in 10%-Schritten.");
                break;
            case ConsoleKey.T:
                _selectedWeatherControl = WeatherControlSelection.Temperature;
                SetNotice("Temperatur ausgewählt: [+/-] ändert in 2-°C-Schritten.");
                break;
            case ConsoleKey.Add:
            case ConsoleKey.OemPlus:
                if (_selectedWeatherControl == WeatherControlSelection.CloudCover)
                {
                    SetNotice($"Wolkenbedeckung manuell gesetzt: {engine.AdjustCloudCover(1):P0}");
                }
                else if (_selectedWeatherControl == WeatherControlSelection.Temperature)
                {
                    SetNotice($"Temperatur manuell gesetzt: {engine.AdjustTemperature(1):0.0} °C");
                }
                else
                {
                    SetNotice("Schrittweite und Tempo werden vom Simulations-Master gesteuert.");
                }

                break;
            case ConsoleKey.Subtract:
            case ConsoleKey.OemMinus:
                if (_selectedWeatherControl == WeatherControlSelection.CloudCover)
                {
                    SetNotice($"Wolkenbedeckung manuell gesetzt: {engine.AdjustCloudCover(-1):P0}");
                }
                else if (_selectedWeatherControl == WeatherControlSelection.Temperature)
                {
                    SetNotice($"Temperatur manuell gesetzt: {engine.AdjustTemperature(-1):0.0} °C");
                }
                else
                {
                    SetNotice("Schrittweite und Tempo werden vom Simulations-Master gesteuert.");
                }

                break;
            case ConsoleKey.A:
                if (_selectedWeatherControl == WeatherControlSelection.CloudCover)
                {
                    engine.ResetCloudCoverOverride();
                    SetNotice("Wolkenbedeckung folgt wieder der Automatik.");
                    _selectedWeatherControl = WeatherControlSelection.None;
                }
                else if (_selectedWeatherControl == WeatherControlSelection.Temperature)
                {
                    engine.ResetTemperatureOverride();
                    SetNotice("Temperatur folgt wieder der Automatik.");
                    _selectedWeatherControl = WeatherControlSelection.None;
                }

                break;
            case ConsoleKey.R:
                SetNotice($"Manueller Regen {(engine.ToggleManualRain() ? "aktiviert" : "deaktiviert")}.");
                break;
            case ConsoleKey.F:
                SetNotice($"Manuelle Wechselrichterstörung {(engine.ToggleManualFault() ? "aktiviert" : "deaktiviert")}.");
                break;
            case ConsoleKey.S:
                SetNotice($"PV-Module {(engine.ToggleSnowCover() ? "verschneit" : "schneefrei")}.");
                break;
        }
    }

    private static int GetTotalSteps(TimeSpan duration, TimeSpan timeStep) =>
        Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds / timeStep.TotalSeconds));

    private static DateTimeOffset ToUtcOffset(DateTime virtualTime) =>
        new(DateTime.SpecifyKind(virtualTime, DateTimeKind.Utc));

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left >= right ? left : right;

    private string GetSelectedWeatherControlName() => _selectedWeatherControl switch
    {
        WeatherControlSelection.CloudCover => "Wolken",
        WeatherControlSelection.Temperature => "Temperatur",
        _ => "keine ( +/− regeln die Geschwindigkeit)"
    };

    private static Task HandleRemoteCommandAsync(DeviceCommandMessage cmd, SimulationEngine engine)
    {
        if (cmd.CommandType.Equals("SetPowerLimit", StringComparison.OrdinalIgnoreCase) ||
            cmd.CommandType.Equals("Setpoint", StringComparison.OrdinalIgnoreCase))
        {
            if (cmd.Value > 0)
            {
                var limitKw = cmd.Value > 1000 ? cmd.Value / 1000.0 : cmd.Value;
                engine.SetPowerLimitKw(limitKw);
            }
            else
            {
                engine.SetPowerLimitKw(null);
            }
        }
        else if (cmd.CommandType.Equals("ResetFault", StringComparison.OrdinalIgnoreCase))
        {
            engine.ResetFault();
        }
        else if (cmd.CommandType.Equals("TriggerFault", StringComparison.OrdinalIgnoreCase))
        {
            engine.TriggerFault();
        }

        return Task.CompletedTask;
    }

    private enum WeatherControlSelection
    {
        None,
        CloudCover,
        Temperature
    }
}
