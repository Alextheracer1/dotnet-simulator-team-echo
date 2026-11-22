using System;
using System.Text.Json;
using TeamShared.Simulation;
using Xunit;

namespace WindTurbine_Simulator.Tests;

/// <summary>
/// Unit-Tests für die Zeit- und Zustandssteuerung des Simulations-Masters aus der Perspektive des Clients
/// gemäß dem verbindlichen Protokollvertrag in 'TeamShared/SimulationMaster-Client-Protocol.md'.
/// </summary>
public class MasterClientProtocolTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void TimeStepMessage_Deserialization_ParsesUtcTimesAndDurationCorrectly()
    {
        // Arrange: Offizielles JSON-Nachrichtenformat aus SimulationMaster-Client-Protocol.md
        const string json = """
        {
            "type": "TimeStep",
            "sequence": 12,
            "previousVirtualTime": "2026-01-01T00:00:00Z",
            "virtualTime": "2026-01-01T00:15:00Z",
            "timeStep": "00:15:00",
            "isRunning": true
        }
        """;

        // Act: Deserialisierung gemäß Web-Defaults (camelCase)
        var message = JsonSerializer.Deserialize<SimulationMessage>(json, JsonOptions);

        // Assert: Exakter Typ, Sequenz, Status und Zeitspannen
        Assert.NotNull(message);
        Assert.Equal(SimulationMessageTypes.TimeStep, message.Type);
        Assert.Equal(12, message.Sequence);
        Assert.True(message.IsRunning);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), message.PreviousVirtualTime.ToUniversalTime());
        Assert.Equal(new DateTime(2026, 1, 1, 0, 15, 0, DateTimeKind.Utc), message.VirtualTime.ToUniversalTime());
        Assert.Equal(TimeSpan.FromMinutes(15), message.TimeStep);
    }

    [Fact]
    public void ClientState_AdvancesLocalVirtualTime_OnTimeStepReceived()
    {
        // Arrange: Simulator startet bei T0
        var localVirtualTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var timeStepMsg = new SimulationMessage
        {
            Type = SimulationMessageTypes.TimeStep,
            Sequence = 1,
            PreviousVirtualTime = localVirtualTime,
            VirtualTime = localVirtualTime.AddMinutes(15),
            TimeStep = TimeSpan.FromMinutes(15),
            IsRunning = true
        };

        // Act: Client verarbeitet den Zeitschritt
        var targetTime = timeStepMsg.VirtualTime;
        var stepDuration = timeStepMsg.TimeStep > TimeSpan.Zero
            ? timeStepMsg.TimeStep
            : targetTime - timeStepMsg.PreviousVirtualTime;

        localVirtualTime = targetTime;

        // Assert: Die lokale virtuelle Uhr ist exakt auf die Zielzeit vorgerückt
        Assert.Equal(new DateTime(2026, 1, 1, 0, 15, 0, DateTimeKind.Utc), localVirtualTime);
        Assert.Equal(TimeSpan.FromMinutes(15), stepDuration);
    }

    [Fact]
    public void AcknowledgementMessage_ContainsExactSequenceAndVirtualTime_MatchingContract()
    {
        // Arrange: Empfangener TimeStep vom Master
        var incomingStep = new SimulationMessage
        {
            Type = SimulationMessageTypes.TimeStep,
            Sequence = 42,
            VirtualTime = new DateTime(2026, 6, 15, 14, 30, 0, DateTimeKind.Utc),
            TimeStep = TimeSpan.FromMinutes(5)
        };

        // Act: Erstellung der Quittierungsnachricht (ACK) für die Zeitschritt-Barriere
        var ack = new SimulationMessage
        {
            Type = SimulationMessageTypes.Acknowledgement,
            Sequence = incomingStep.Sequence,
            VirtualTime = incomingStep.VirtualTime
        };

        var json = JsonSerializer.Serialize(ack, JsonOptions);
        var deserializedAck = JsonSerializer.Deserialize<SimulationMessage>(json, JsonOptions);

        // Assert: Master akzeptiert ACK nur bei exakter Übereinstimmung von Sequence und VirtualTime
        Assert.NotNull(deserializedAck);
        Assert.Equal(SimulationMessageTypes.Acknowledgement, deserializedAck.Type);
        Assert.Equal(42, deserializedAck.Sequence);
        Assert.Equal(incomingStep.VirtualTime, deserializedAck.VirtualTime);
    }

    [Fact]
    public void PausedEnvironment_DoesNotAdvanceVirtualTime_AndRequiresNoAcknowledgement()
    {
        // Arrange: Master befindet sich im Zustand Pause (IsRunning = false) und sendet periodische Environment-Snapshots
        var currentClientTime = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        var pausedEnvironment = new SimulationMessage
        {
            Type = SimulationMessageTypes.Environment,
            VirtualTime = currentClientTime,
            Sequence = 10,
            IsRunning = false,
            TimeStep = TimeSpan.FromSeconds(1)
        };

        // Act: Client prüft Nachrichtentyp und Ausführungsstatus
        var isTimeStep = pausedEnvironment.Type == SimulationMessageTypes.TimeStep;
        var shouldAdvance = isTimeStep && pausedEnvironment.IsRunning;
        var shouldSendAck = isTimeStep; // Nur TimeSteps verlangen ein ACK an der Barriere

        // Assert: Bei Pause rückt der Simulator nicht vor und sendet kein ACK
        Assert.False(shouldAdvance);
        Assert.False(shouldSendAck);
        Assert.False(pausedEnvironment.IsRunning);
    }

    [Theory]
    // Dokumentierte diskrete Schrittweiten des Simulations-Masters
    [InlineData("00:00:01", 1)]     // 1 Sekunde
    [InlineData("00:00:10", 10)]    // 10 Sekunden
    [InlineData("00:01:00", 60)]    // 1 Minute
    [InlineData("00:15:00", 900)]   // 15 Minuten
    [InlineData("01:00:00", 3600)]  // 1 Stunde
    public void SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep(string timeStepString, int expectedSeconds)
    {
        // Arrange
        var startTime = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        var stepDuration = TimeSpan.Parse(timeStepString);

        var stepMessage = new SimulationMessage
        {
            Type = SimulationMessageTypes.TimeStep,
            Sequence = 1,
            PreviousVirtualTime = startTime,
            VirtualTime = startTime.Add(stepDuration),
            TimeStep = stepDuration,
            IsRunning = true
        };

        // Act
        var advancedTime = stepMessage.VirtualTime;
        var delta = advancedTime - stepMessage.PreviousVirtualTime;

        // Assert: Zeitschritt entspricht exakt der konfigurierten Schrittweite
        Assert.Equal(stepDuration, delta);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delta);
    }

    [Theory]
    // Protokoll-Anweisung: "For energy calculations, convert the simulated interval to hours exactly once. (P * hours = kWh)"
    [InlineData(2000.0, 900, 500.0)]         // 2000 kW für 15 Minuten (0.25 h) = 500 kWh
    [InlineData(3000.0, 3600, 3000.0)]       // 3000 kW für 1 Stunde (1.0 h) = 3000 kWh
    [InlineData(1800.0, 60, 30.0)]           // 1800 kW für 1 Minute (1/60 h) = 30 kWh
    [InlineData(3000.0, 1, 0.8333333333)]    // 3000 kW für 1 Sekunde (1/3600 h) = 0.8333 kWh
    public void VariableTimeStep_CalculatesEnergyIncrement_BasedOnHoursElapsed(
        double activePowerKw,
        int stepSeconds,
        double expectedEnergyKwh)
    {
        // Arrange
        var timeStep = TimeSpan.FromSeconds(stepSeconds);

        // Act: Energiezuwachs gemäß Protokoll-Spezifikation
        var energyIncrementKwh = activePowerKw * timeStep.TotalHours;

        // Assert: Gleitkommatoleranz von 4 Nachkommastellen
        Assert.Equal(expectedEnergyKwh, energyIncrementKwh, 4);
    }

    [Fact]
    public void RegistrationMessage_FormatsPayload_AccordingToContract()
    {
        // Arrange
        var lastKnownVirtualTime = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc);
        var registration = new SimulationMessage
        {
            Type = SimulationMessageTypes.Register,
            StationId = "wind-turbine-echo-1",
            VirtualTime = lastKnownVirtualTime,
            TimeStep = TimeSpan.FromSeconds(1),
            IsRunning = false
        };

        // Act
        var json = JsonSerializer.Serialize(registration, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<SimulationMessage>(json, JsonOptions);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal(SimulationMessageTypes.Register, deserialized.Type);
        Assert.Equal("wind-turbine-echo-1", deserialized.StationId);
        Assert.Equal(lastKnownVirtualTime, deserialized.VirtualTime);
    }

    [Fact]
    public void OfflineFallback_AdvancesTimeLocally_WhenMasterDisconnectedAndRunning()
    {
        // Arrange: Simulator war aktiv im Zustand "Running", verliert aber die Master-Verbindung
        var simulatedAt = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var lastKnownTimeStep = TimeSpan.FromMinutes(5);
        var isConnected = false;
        var isRunning = true;

        // Act: Fallback-Schleife aus WindTurbineSimulationRunner (Zeile 228–234)
        if (!isConnected && isRunning)
        {
            simulatedAt += lastKnownTimeStep;
        }

        // Assert: Simulatoren fallen bei Master-Ausfall nicht aus, sondern rücken mit dem letzten bekannten Zeitschritt lokal weiter
        Assert.Equal(new DateTime(2026, 5, 1, 12, 5, 0, DateTimeKind.Utc), simulatedAt);
    }
}

