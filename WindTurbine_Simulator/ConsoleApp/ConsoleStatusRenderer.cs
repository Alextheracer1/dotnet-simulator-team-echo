using System;
using System.Collections.Generic;
using Spectre.Console;
using Spectre.Console.Rendering;
using WindTurbine_Simulator.Configuration;
using WindTurbine_Simulator.Simulation;
using TeamConsoleShared;
using TeamConsoleShared.Components;
using TeamConsoleShared.Layout;

namespace WindTurbine_Simulator.ConsoleApp;

public sealed class ConsoleStatusRenderer
{
    public void Render(
        SimulationSnapshot snapshot,
        SimulationOptions options,
        TimeSpan masterTimeStep,
        int? totalSteps,
        bool rabbitConnected = false,
        long rabbitCount = 0,
        bool masterConnected = true,
        bool weatherPushActive = false,
        bool isMasterRunning = true,
        bool isFaulted = false,
        string? notice = null,
        int? boundModbusPort = null)
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            var fallback = $"[WIND] {snapshot.SimulatedAt:yyyy-MM-dd HH:mm:ss} | Step {snapshot.Step} | Wind {snapshot.WindSpeedMps:F1} m/s | Power {snapshot.ActivePowerKw:F1} kW | Energy {snapshot.CumulativeEnergyKwh:F2} kWh";
            Console.WriteLine(fallback);
            return;
        }

        var effectiveStep = masterTimeStep > TimeSpan.Zero ? masterTimeStep : options.StepInterval;
        var dashboard = new SimulationDashboard()
            .WithHeader(h =>
            {
                h.Title = "🌀 Windenergieanlagen Simulator (Vestas V90)";
                h.Subtitle = "Feldgerät: Onshore-Windkraftanlage";
                h.ModbusPort = boundModbusPort ?? options.ModbusPort;
                h.ModbusUnitId = options.ModbusUnitId;
                h.SimulatedTime = snapshot.SimulatedAt.DateTime;
                h.TickDuration = effectiveStep;
                h.ModeBadgeMarkup = StatusBadge.Mode(true);
                h.StatusBadgeMarkup = isFaulted
                    ? StatusBadge.Fault("STÖRUNG")
                    : !isMasterRunning
                        ? StatusBadge.Paused("PAUSIERT")
                        : (snapshot.ActivePowerKw > 0
                            ? StatusBadge.Running("BETRIEB")
                            : (snapshot.WindSpeedMps < 3.0 ? StatusBadge.Stopped("FLAUTE") : StatusBadge.Stopped("BEREIT")));
                h.AccentColor = SimulationTheme.WindAccent;
            });

        if (isFaulted)
        {
            dashboard.WithAlert("STÖRUNG AKTIV: Windkraftanlage im Fehlerzustand! Taste [R] zum Zurücksetzen.");
        }
        else if (snapshot.WindSpeedMps > 25.0)
        {
            dashboard.WithAlert("STURMABSCHALTUNG: Wind übersteigt Sicherheitsgrenze (> 25 m/s)! Sturmbremse aktiv.");
        }
        else if (!string.IsNullOrWhiteSpace(notice))
        {
            dashboard.WithNotice(notice);
        }
        else if (snapshot.WindSpeedMps < 3.0)
        {
            dashboard.WithNotice("FLAUTE: Windgeschwindigkeit unter Anlaufschwelle (< 3.0 m/s). Keine Netzeinspeisung.");
        }

        var rotorRpm = isFaulted ? 0.0 : snapshot.WindSpeedMps * 1.5;
        var pitchAngle = isFaulted ? 90.0 : (snapshot.ActivePowerKw >= options.RatedPowerKw ? 12.0 : 0.0);
        var barWidth = GaugeBar.AdaptiveBarWidth(twoColumn: true);

        // Section 1: Power & Generation
        var powerMetrics = new List<MetricItem>
        {
            MetricItem.MarkupValue("Turbinenleistung", GaugeBar.Power(snapshot.ActivePowerKw, options.RatedPowerKw, "kW", barWidth), icon: "⚡"),
            MetricItem.Number("Nennleistung (Limit)", options.RatedPowerKw, "kW", "bold cyan", "0.0", "🔌"),
            MetricItem.Number("Gesamtenergie", snapshot.CumulativeEnergyKwh, "kWh", "bold white", "0.000", "📊"),
            MetricItem.Number("Rotor-Drehzahl", rotorRpm, "rpm", "bold green3", "0.0", "🔄"),
            MetricItem.Number("Blade Pitch-Winkel", pitchAngle, "°", "bold white", "0.0", "📐"),
            MetricItem.Number("Windgeschwindigkeit", snapshot.WindSpeedMps, "m/s", "bold deepskyblue1", "0.00", "💨")
        };

        // Section 2: Aerodynamics, Weather & Connectivity
        var stepText = totalSteps.HasValue ? $"{snapshot.Step} / {totalSteps.Value}" : $"#{snapshot.Step}";
        var durationText = options.Duration.HasValue ? $"{options.Duration.Value:hh\\:mm} h" : "Unbegrenzt";

        var aeroMetrics = new List<MetricItem>
        {
            MetricItem.Text("Master-Sync", masterConnected ? "Verbunden (Online)" : "Offline (Fallback aktiv)", masterConnected ? "bold chartreuse3" : "dim grey", "⏱️"),
            MetricItem.Text("Wetter-Sync", weatherPushActive ? "Live-Push (Salzburg)" : "Lokal (Fallback)", weatherPushActive ? "bold chartreuse3" : "dim grey", "🌤️"),
            MetricItem.Text("RabbitMQ Telemetrie", rabbitConnected ? $"Verbunden ({rabbitCount} gesendet)" : "Broker Offline (Fallback aktiv)", rabbitConnected ? "bold chartreuse3" : "dim grey", "🐇"),
            MetricItem.Number("Rotorfläche", options.RotorAreaM2, "m²", "bold white", "0", "⭕"),
            MetricItem.Text("Luftdichte / cp", $"{options.AirDensityKgPerM3:0.000} kg/m³ / {options.PowerCoefficient:0.00}", "bold white", "⚙️"),
            MetricItem.Text("Simulationsschritt", $"{stepText} ({durationText})", "bold white", "⏳")
        };

        dashboard.AddTwoColumns(
            ("Turbinenleistung & Netzeinspeisung", MetricGrid.Create(powerMetrics, 1)),
            ("Meteorologie & Synchronisation", MetricGrid.Create(aeroMetrics, 1))
        );

        dashboard.WithKeyBindings(
            ("F/R", "Fehler/Reset"),
            ("Q", "Beenden"),
            ("Ctrl+C", "Abbrechen")
        );

        dashboard.Render();
    }
}
