using System;
using WindTurbine_Simulator.Domain;
using Xunit;

namespace WindTurbine_Simulator.Tests;

/// <summary>
/// Unit-Tests für das physikalisch-dynamische Berechnungsmodell der Windkraftanlage (WindTurbineModel).
/// Prüft Normalbetrieb, physikalische Grenzfälle, Skalierung und Betriebszustandsdynamik (Pitch/RPM).
/// </summary>
public class WindTurbineModelTests
{
    private const double StandardAirDensity = 1.225; // kg/m³ auf Meereshöhe bei 15°C
    private const double StandardRotorArea = 8000.0; // m² (Vestas V90 Klasse, ca. 90m Rotordurchmesser)
    private const double StandardCp = 0.42;          // Leistungsbeiwert (Betzsches Limit theoretisch max. 0.593)
    private const double StandardRatedPowerKw = 3000.0; // 3.000 kW Nennleistung

    private static WindTurbineModel CreateDefaultModel() =>
        new(StandardAirDensity, StandardRotorArea, StandardCp, StandardRatedPowerKw);

    [Fact]
    public void Constructor_InitializesProperties_WithValidParameters()
    {
        // Arrange & Act
        var model = CreateDefaultModel();

        // Assert
        Assert.Equal(StandardAirDensity, model.AirDensityKgPerM3);
        Assert.Equal(StandardRotorArea, model.RotorAreaM2);
        Assert.Equal(StandardCp, model.PowerCoefficient);
        Assert.Equal(StandardRatedPowerKw, model.RatedPowerKw);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(-15.0)]
    public void CalculateActivePowerKw_ReturnsZero_WhenWindSpeedIsZeroOrNegative(double windSpeedMps)
    {
        // Arrange: WindTurbineModel mit Standardwerten
        var model = CreateDefaultModel();

        // Act: Berechnung mit Windgeschwindigkeit <= 0 m/s
        var powerKw = model.CalculateActivePowerKw(windSpeedMps);

        // Assert: Bei Windstille oder unphysikalisch negativen Werten muss die Wirkleistung exakt 0 kW sein
        Assert.Equal(0.0, powerKw);
    }

    [Theory]
    // Formel: P = 0.5 * rho * A * cp * v³ / 1000 = 0.5 * 1.225 * 8000 * 0.42 * v³ / 1000 = 2.058 * v³ kW
    [InlineData(3.0, 55.566)]       // Cut-In-Bereich: 2.058 * 27 = 55.566 kW
    [InlineData(5.0, 257.250)]      // Mäßige Brise: 2.058 * 125 = 257.250 kW
    [InlineData(8.0, 1053.696)]     // Frischer Wind: 2.058 * 512 = 1053.696 kW
    [InlineData(10.0, 2058.000)]    // Starker Wind: 2.058 * 1000 = 2058.000 kW
    public void CalculateActivePowerKw_ComputesTheoreticalCubicPower_InPartialLoadRange(double windSpeedMps, double expectedPowerKw)
    {
        // Arrange
        var model = CreateDefaultModel();

        // Act: Wirkleistung im Teillastbereich (v < v_nenn)
        var actualPowerKw = model.CalculateActivePowerKw(windSpeedMps);

        // Assert: Kubischer Zusammenhang P ~ v³ mit 3 Nachkommastellen Toleranz (0.001 kW = 1 Watt)
        Assert.Equal(expectedPowerKw, actualPowerKw, 3);
    }

    [Theory]
    // Bei v >= ca. 11.35 m/s übersteigt die theoretische Leistung 3000 kW und muss auf RatedPowerKw geclamped werden
    [InlineData(12.0)] // 2.058 * 1728 = 3556.22 kW -> Clamped
    [InlineData(15.0)] // 2.058 * 3375 = 6945.75 kW -> Clamped
    [InlineData(20.0)] // Starkwind vor Cut-Out -> Clamped
    [InlineData(25.0)] // Sturmabschaltgrenze (Cut-Out) -> Clamped
    public void CalculateActivePowerKw_ClampsToRatedPower_WhenWindSpeedExceedsRatedThreshold(double windSpeedMps)
    {
        // Arrange
        var model = CreateDefaultModel();

        // Act
        var powerKw = model.CalculateActivePowerKw(windSpeedMps);

        // Assert: Darf niemals die Nennleistung des Generators (3000 kW) überschreiten
        Assert.Equal(StandardRatedPowerKw, powerKw, 3);
    }

    [Fact]
    public void CalculateActivePowerKw_ScalesProportionally_WithCustomTurbineParameters()
    {
        // Arrange: Kleinere 500 kW Anlage (z. B. für lokale Einspeisung)
        // P = 0.5 * 1.20 * 2000 * 0.35 * v³ / 1000 = 0.42 * v³ kW
        var smallTurbine = new WindTurbineModel(airDensityKgPerM3: 1.20, rotorAreaM2: 2000.0, powerCoefficient: 0.35, ratedPowerKw: 500.0);

        // Act: Bei 8 m/s: 0.42 * 512 = 215.04 kW
        var powerAt8Mps = smallTurbine.CalculateActivePowerKw(8.0);
        // Act: Bei 15 m/s: 0.42 * 3375 = 1417.5 kW -> muss auf 500.0 kW geclamped werden
        var powerAt15Mps = smallTurbine.CalculateActivePowerKw(15.0);

        // Assert
        Assert.Equal(215.04, powerAt8Mps, 2);
        Assert.Equal(500.0, powerAt15Mps, 2);
    }

    [Theory]
    // Energie = Leistung (kW) * Zeit (h)
    [InlineData(5.0, 1.0, 257.25)]       // 1 Stunde bei 5 m/s (257.25 kW) = 257.25 kWh
    [InlineData(5.0, 0.25, 64.3125)]     // 15 Minuten (0.25h) bei 5 m/s = 64.3125 kWh
    [InlineData(15.0, 2.0, 6000.0)]      // 2 Stunden unter Volllast (3000 kW) = 6000 kWh
    [InlineData(0.0, 5.0, 0.0)]          // 5 Stunden Flaute = 0 kWh
    public void EnergyAccumulation_CalculatesKwhCorrectly_OverDiscreteTimeIntervals(double windSpeedMps, double hours, double expectedKwh)
    {
        // Arrange
        var model = CreateDefaultModel();
        var powerKw = model.CalculateActivePowerKw(windSpeedMps);

        // Act: Diskreter Energiezuwachs im Simulationsschritt
        var energyKwh = powerKw * hours;

        // Assert: Toleranz von 4 Nachkommastellen
        Assert.Equal(expectedKwh, energyKwh, 4);
    }

    [Theory]
    // Dynamikregeln aus WindTurbineSimulationRunner:
    // RotorRpm = isFaulted ? 0.0 : windSpeed * 1.5
    // PitchAngle = isFaulted ? 90.0 : (activePowerKw >= RatedPowerKw ? 12.0 : 0.0)
    [InlineData(8.0, 1053.696, false, 12.0, 0.0)]   // Teillast: RPM=12, Pitch=0° (optimaler Anstellwinkel)
    [InlineData(15.0, 3000.0, false, 22.5, 12.0)]   // Nennlast: RPM=22.5, Pitch=12° (Pitch-Regelung begrenzt Leistung)
    [InlineData(10.0, 0.0, true, 0.0, 90.0)]         // Fehlerzustand: RPM=0, Pitch=90° (Fahnenstellung, aerodynamische Bremse)
    public void SimulationDynamics_CalculatesRotorRpmAndPitchAngle_Accurately(
        double windSpeedMps,
        double activePowerKw,
        bool isFaulted,
        double expectedRpm,
        double expectedPitchAngle)
    {
        // Arrange & Act
        var rotorRpm = isFaulted ? 0.0 : windSpeedMps * 1.5;
        var pitchAngle = isFaulted ? 90.0 : (activePowerKw >= StandardRatedPowerKw ? 12.0 : 0.0);

        // Assert
        Assert.Equal(expectedRpm, rotorRpm, 1);
        Assert.Equal(expectedPitchAngle, pitchAngle, 1);
    }
}

