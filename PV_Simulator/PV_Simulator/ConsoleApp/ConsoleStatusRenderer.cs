using System;
using System.Collections.Generic;
using Spectre.Console;
using Spectre.Console.Rendering;
using PV_Simulator.Domain;
using TeamConsoleShared;
using TeamConsoleShared.Components;
using TeamConsoleShared.Layout;

namespace PV_Simulator.ConsoleApp;

public sealed class ConsoleStatusRenderer
{
    public void Render(
        SimulationSnapshot snapshot,
        Location location,
        PvArray array,
        Inverter inverter,
        TimeSpan? duration,
        double speedMultiplier,
        int totalSteps,
        string selectedWeatherControl,
        TimeSpan masterTimeStep,
        bool rabbitMqConnected = false,
        long rabbitMqPublishedCount = 0,
        bool masterConnected = true,
        bool weatherPushActive = false,
        bool isRunning = true,
        int modbusPort = 1504,
        string? notice = null)
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            var stepsText = duration.HasValue ? $"{snapshot.StepNumber}/{totalSteps}" : $"{snapshot.StepNumber}";
            var fallback = $"[PV] {snapshot.SimulatedAt:yyyy-MM-dd HH:mm:ss} | Step {stepsText} | PV {snapshot.PowerKilowatts:F2} kW | {snapshot.InverterStatus} | Cloud {snapshot.Weather.CloudCoverFraction:P0}";
            Console.WriteLine(fallback);
            return;
        }

        var isFaulted = snapshot.ManualFaultActive || snapshot.InverterStatus == InverterStatus.Faulted;
        var dashboard = new SimulationDashboard()
            .WithHeader(h =>
            {
                h.Title = $"☀️ Photovoltaik Simulator ({array.DeviceId})";
                h.Subtitle = $"Feldgerät: PV-Anlage ({location.Name})";
                h.ModbusPort = modbusPort;
                h.ModbusUnitId = 1;
                h.SimulatedTime = snapshot.SimulatedAt.DateTime;
                h.TickDuration = masterTimeStep;
                h.ModeBadgeMarkup = StatusBadge.Mode(!snapshot.Weather.CloudCoverManuallyOverridden && !snapshot.Weather.TemperatureManuallyOverridden);
                h.StatusBadgeMarkup = isFaulted
                    ? StatusBadge.Fault("STÖRUNG")
                    : !isRunning
                        ? StatusBadge.Paused("PAUSIERT")
                        : (snapshot.InverterStatus == InverterStatus.Running ? StatusBadge.Running("BETRIEB") : StatusBadge.Stopped("BEREIT"));
                h.AccentColor = SimulationTheme.PvAccent;
            });

        if (isFaulted)
        {
            dashboard.WithAlert($"WECHSELRICHTER FEHLER: {snapshot.InverterStatus}! Taste [F] zum Zurücksetzen.");
        }
        else if (!string.IsNullOrWhiteSpace(notice))
        {
            dashboard.WithNotice(notice);
        }
        else if (snapshot.SnowCoverActive)
        {
            dashboard.WithNotice("SCHNEEDECKE AKTIV: Solarmodule sind verschneit! Taste [S] zum Räumen.", "bold black on deepskyblue1");
        }
        else if (snapshot.Weather.ManualRainActive)
        {
            dashboard.WithNotice("MANUELLER REGEN AKTIV: Taste [R] zum Beenden des Niederschlags.", "bold black on dodgerblue2");
        }

        var barWidth = GaugeBar.AdaptiveBarWidth(twoColumn: true);

        // Section 1: PV Generation & Power
        var pvMetrics = new List<MetricItem>
        {
            MetricItem.MarkupValue("PV-Leistung", GaugeBar.Power(snapshot.PowerKilowatts, array.ModuleNominalPowerKilowattsPeak, "kWp", barWidth), icon: "⚡"),
            MetricItem.Number("Tagesenergie", snapshot.DailyEnergyKilowattHours, "kWh", "bold white", "0.000", "📊"),
            MetricItem.Number("Sonneneinstrahlung", snapshot.IrradianceWattsPerSquareMeter, "W/m²", "bold gold1", "0", "☀️"),
            MetricItem.Number("PV-Nennleistung", array.ModuleNominalPowerKilowattsPeak, "kWp", "bold cyan", "0.0", "🔌"),
            MetricItem.Number("Wechselrichter max.", inverter.RatedPowerKilowatts, "kW", "bold cyan", "0.0", "🔋"),
            MetricItem.Text("WR-Status", snapshot.InverterStatus.ToString(), snapshot.InverterStatus == InverterStatus.Running ? "bold green3" : (snapshot.InverterStatus == InverterStatus.Faulted ? "bold red" : "grey74"), "⚙️")
        };

        // Section 2: Environment, Weather & Connectivity
        var weatherMetrics = new List<MetricItem>
        {
            MetricItem.Text("Master-Sync", masterConnected ? "Verbunden (Online)" : "Offline (Fallback aktiv)", masterConnected ? "bold chartreuse3" : "dim grey", "⏱️"),
            MetricItem.Text("Wetter-Sync", weatherPushActive ? "Live-Push (Salzburg)" : "Lokal (Fallback)", weatherPushActive ? "bold chartreuse3" : "dim grey", "🌤️"),
            MetricItem.Text("RabbitMQ Telemetrie", rabbitMqConnected ? $"Verbunden ({rabbitMqPublishedCount} gesendet)" : "Broker Offline (Fallback aktiv)", rabbitMqConnected ? "bold chartreuse3" : "dim grey", "🐇"),
            MetricItem.Text("Bewölkung", $"{snapshot.Weather.CloudCoverFraction:P0} ({(snapshot.Weather.CloudCoverManuallyOverridden ? "manuell" : "auto")})", "bold white", "☁️"),
            MetricItem.Text("Außentemperatur", $"{snapshot.Weather.AmbientTemperatureCelsius:0.0} °C ({(snapshot.Weather.TemperatureManuallyOverridden ? "manuell" : "auto")})", "bold white", "🌡️"),
            MetricItem.Text("Niederschlag / Schnee", $"{snapshot.Weather.Precipitation} / {(snapshot.SnowCoverActive ? "Verschneit" : "Frei")}", snapshot.SnowCoverActive ? "bold cyan" : "bold white", "🌧️"),
            MetricItem.Text("Steuerung / Schritt", $"{selectedWeatherControl} | {(duration.HasValue ? $"{snapshot.StepNumber}/{totalSteps}" : $"#{snapshot.StepNumber}")}", "bold yellow", "⏳")
        };

        dashboard.AddTwoColumns(
            ("Solarenergie & PV-Leistung", MetricGrid.Create(pvMetrics, 1)),
            ("Umwelt, Wetter & Synchronisation", MetricGrid.Create(weatherMetrics, 1))
        );

        dashboard.WithKeyBindings(
            ("C", "Wolken"),
            ("T", "Temperatur"),
            ("+/-", "Wert"),
            ("A", "Automatik"),
            ("R", "Regen"),
            ("S", "Schnee"),
            ("F", "Fehler"),
            ("Q", "Beenden")
        );

        dashboard.Render();
    }
}
