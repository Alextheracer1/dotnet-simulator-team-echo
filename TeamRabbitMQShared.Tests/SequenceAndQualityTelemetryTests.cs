using System;
using System.Collections.Generic;
using System.Text.Json;
using EasyModbus;
using TeamRabbitMQShared.Helpers;
using TeamRabbitMQShared.Models;
using TeamShared;
using TeamShared.Simulation;
using Xunit;

namespace TeamRabbitMQShared.Tests;

public class SequenceAndQualityTelemetryTests
{
    [Fact]
    public void TelemetryQualityStatus_Format_ProducesAll17CanonicalStates_AndRoundTrips()
    {
        var expectedMappings = new (TelemetryQualityFlags Flags, string Expected)[]
        {
            (TelemetryQualityFlags.None, "GOOD"),
            (TelemetryQualityFlags.Booting, "BOOTING"),
            (TelemetryQualityFlags.Error, "ERR"),
            (TelemetryQualityFlags.Paused, "P"),
            (TelemetryQualityFlags.TimeUncertain, "T_UNCERT"),
            (TelemetryQualityFlags.WeatherUncertain, "W_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.Paused, "ERR_P"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.TimeUncertain, "ERR_T_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.WeatherUncertain, "ERR_W_UNCERT"),
            (TelemetryQualityFlags.Paused | TelemetryQualityFlags.TimeUncertain, "P_T_UNCERT"),
            (TelemetryQualityFlags.Paused | TelemetryQualityFlags.WeatherUncertain, "P_W_UNCERT"),
            (TelemetryQualityFlags.TimeUncertain | TelemetryQualityFlags.WeatherUncertain, "T_W_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.Paused | TelemetryQualityFlags.TimeUncertain, "ERR_P_T_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.Paused | TelemetryQualityFlags.WeatherUncertain, "ERR_P_W_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.TimeUncertain | TelemetryQualityFlags.WeatherUncertain, "ERR_T_W_UNCERT"),
            (TelemetryQualityFlags.Paused | TelemetryQualityFlags.TimeUncertain | TelemetryQualityFlags.WeatherUncertain, "P_T_W_UNCERT"),
            (TelemetryQualityFlags.Error | TelemetryQualityFlags.Paused | TelemetryQualityFlags.TimeUncertain | TelemetryQualityFlags.WeatherUncertain, "ERR_P_T_W_UNCERT")
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (flags, expected) in expectedMappings)
        {
            var formatted = TelemetryQualityStatus.Format(flags | TelemetryQualityFlags.MetadataPresent);
            Assert.Equal(expected, formatted);
            Assert.True(seen.Add(formatted));

            var parsed = TelemetryQualityStatus.Parse(formatted);
            Assert.Equal(flags, parsed);
        }

        Assert.Equal(17, seen.Count);
    }

    [Fact]
    public void DeviceTelemetryMessage_Serialization_PreservesSequenceNumberQualityStatusAndLegacyFields()
    {
        const long sequence = 0x0001_0002_0003_0004L;
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            Timestamp = DateTime.UtcNow,
            VirtualTime = 1752544800,
            OperatingState = 3,
            ErrorCode = 1,
            ActivePowerWatts = 0,
            CumulativeEnergyKwh = 42.5,
            IsOn = false,
            SequenceNumber = sequence,
            QualityStatus = "ERR_W_UNCERT"
        };

        var json = JsonSerializer.Serialize(telemetry);
        Assert.Contains($"\"sequenceNumber\":{sequence}", json);
        Assert.Contains("\"qualityStatus\":\"ERR_W_UNCERT\"", json);
        Assert.Contains("\"operatingState\":3", json);
        Assert.Contains("\"errorCode\":1", json);

        var deserialized = JsonSerializer.Deserialize<DeviceTelemetryMessage>(json);
        Assert.NotNull(deserialized);
        Assert.Equal(sequence, deserialized.SequenceNumber);
        Assert.Equal("ERR_W_UNCERT", deserialized.QualityStatus);
        Assert.Equal(3, deserialized.OperatingState);
        Assert.Equal(1, deserialized.ErrorCode);
    }

    [Fact]
    public void ModbusTelemetryMapper_FromRegisters_Extracts64BitSequenceNumberAndQualityStatus_PreservingLb02()
    {
        var registers = new int[CommonRegisterMap.TotalTelemetryRegisterCount + 1];
        registers[CommonRegisterMap.OperatingState] = 3; // Error
        registers[CommonRegisterMap.ErrorCode] = 2;

        int[] powerRegs = ModbusClient.ConvertFloatToRegisters(12345.0f);
        registers[CommonRegisterMap.ActivePower_High] = powerRegs[0];
        registers[CommonRegisterMap.ActivePower_Low] = powerRegs[1];

        int[] energyRegs = ModbusClient.ConvertFloatToRegisters(67.5f);
        registers[CommonRegisterMap.CumulativeEnergy_High] = energyRegs[0];
        registers[CommonRegisterMap.CumulativeEnergy_Low] = energyRegs[1];

        int virtualTime = 1752548400;
        registers[CommonRegisterMap.VirtualTime_Low] = (short)(virtualTime & 0xFFFF);
        registers[CommonRegisterMap.VirtualTime_High] = (short)((virtualTime >> 16) & 0xFFFF);
        registers[CommonRegisterMap.OnOffState] = 1;

        // Battery registers (13-18 + additive 23-28)
        int[] socRegs = ModbusClient.ConvertFloatToRegisters(72.5f);
        int[] voltRegs = ModbusClient.ConvertFloatToRegisters(400.0f);
        int[] currRegs = ModbusClient.ConvertFloatToRegisters(30.86f);
        int[] pluggedRegs = ModbusClient.ConvertFloatToRegisters(4.0f);
        int[] inflowRegs = ModbusClient.ConvertFloatToRegisters(2.5f);
        int[] outflowRegs = ModbusClient.ConvertFloatToRegisters(1.25f);
        registers[CommonRegisterMap.BatteryStateOfCharge_High] = socRegs[0];
        registers[CommonRegisterMap.BatteryStateOfCharge_Low] = socRegs[1];
        registers[CommonRegisterMap.BatteryVoltage_High] = voltRegs[0];
        registers[CommonRegisterMap.BatteryVoltage_Low] = voltRegs[1];
        registers[CommonRegisterMap.BatteryCurrent_High] = currRegs[0];
        registers[CommonRegisterMap.BatteryCurrent_Low] = currRegs[1];
        registers[CommonRegisterMap.BatteryPluggedDevices_High] = pluggedRegs[0];
        registers[CommonRegisterMap.BatteryPluggedDevices_Low] = pluggedRegs[1];
        registers[CommonRegisterMap.BatteryInflowKW_High] = inflowRegs[0];
        registers[CommonRegisterMap.BatteryInflowKW_Low] = inflowRegs[1];
        registers[CommonRegisterMap.BatteryOutflowKW_High] = outflowRegs[0];
        registers[CommonRegisterMap.BatteryOutflowKW_Low] = outflowRegs[1];

        // LB05 metadata (registers 30-34)
        const long expectedSequence = 0x1234_ABCD_5678_9EF0L;
        var bits = unchecked((ulong)expectedSequence);
        for (var i = 0; i < 4; i++)
        {
            registers[CommonRegisterMap.SequenceNumber_Word0 + i] = unchecked((short)((bits >> (i * 16)) & 0xFFFF));
        }

        var flags = TelemetryQualityStatus.BuildFlags(
            hasError: true,
            isPaused: true,
            isTimeUncertain: true,
            isWeatherUncertain: true);
        registers[CommonRegisterMap.QualityFlags] = unchecked((short)flags);

        var batteryTelemetry = ModbusTelemetryMapper.FromRegisters("battery-1", "battery", registers, 1503, 1);

        Assert.Equal(3, batteryTelemetry.OperatingState);
        Assert.Equal(2, batteryTelemetry.ErrorCode);
        Assert.Equal(virtualTime, batteryTelemetry.VirtualTime);
        Assert.Equal(expectedSequence, batteryTelemetry.SequenceNumber);
        Assert.Equal("ERR_P_T_W_UNCERT", batteryTelemetry.QualityStatus);
        Assert.Equal(4.0f, (float)batteryTelemetry.GetMetric("BatteryPluggedDevices"), 0.01f);
        Assert.Equal(2.5f, (float)batteryTelemetry.GetMetric("BatteryInflowKW"), 0.01f);
        Assert.Equal(1.25f, (float)batteryTelemetry.GetMetric("BatteryOutflowKW"), 0.01f);

        // Also test P_T_W_UNCERT without error on charger with additive port power registers
        var chargerRegs = new int[CommonRegisterMap.TotalTelemetryRegisterCount + 1];
        chargerRegs[CommonRegisterMap.OperatingState] = 2;
        chargerRegs[CommonRegisterMap.ErrorCode] = 0;
        chargerRegs[CommonRegisterMap.VirtualTime_Low] = (short)(virtualTime & 0xFFFF);
        chargerRegs[CommonRegisterMap.VirtualTime_High] = (short)((virtualTime >> 16) & 0xFFFF);
        chargerRegs[CommonRegisterMap.OnOffState] = 1;
        int[] p1 = ModbusClient.ConvertFloatToRegisters(50000f);
        int[] p2 = ModbusClient.ConvertFloatToRegisters(25000f);
        chargerRegs[CommonRegisterMap.ChargerPort1Power_High] = p1[0];
        chargerRegs[CommonRegisterMap.ChargerPort1Power_Low] = p1[1];
        chargerRegs[CommonRegisterMap.ChargerPort2Power_High] = p2[0];
        chargerRegs[CommonRegisterMap.ChargerPort2Power_Low] = p2[1];
        chargerRegs[CommonRegisterMap.SequenceNumber_Word0] = 99;
        chargerRegs[CommonRegisterMap.QualityFlags] = unchecked((short)TelemetryQualityStatus.BuildFlags(
            hasError: false,
            isPaused: true,
            isTimeUncertain: true,
            isWeatherUncertain: true));

        var chargerTelemetry = ModbusTelemetryMapper.FromRegisters("charger-1", "charger", chargerRegs, 1502, 1);
        Assert.Equal(99, chargerTelemetry.SequenceNumber);
        Assert.Equal("P_T_W_UNCERT", chargerTelemetry.QualityStatus);
        Assert.Equal(50000f, (float)chargerTelemetry.GetMetric("Port1Power"), 0.1f);
        Assert.Equal(25000f, (float)chargerTelemetry.GetMetric("Port2Power"), 0.1f);
    }

    [Fact]
    public void ModbusTelemetryMapper_FromRegisters_LegacyArrayWithoutMetadata_UsesFallbackQualityStatus()
    {
        var goodRegs = new int[25];
        goodRegs[CommonRegisterMap.OperatingState] = 2;
        goodRegs[CommonRegisterMap.ErrorCode] = 0;
        var goodMsg = ModbusTelemetryMapper.FromRegisters("pv-1", "pv", goodRegs, 1504, 1);
        Assert.Equal(0, goodMsg.SequenceNumber);
        Assert.Equal("GOOD", goodMsg.QualityStatus);

        var bootingRegs = new int[25];
        bootingRegs[CommonRegisterMap.OperatingState] = 1;
        var bootingMsg = ModbusTelemetryMapper.FromRegisters("pv-1", "pv", bootingRegs, 1504, 1);
        Assert.Equal(0, bootingMsg.SequenceNumber);
        Assert.Equal("BOOTING", bootingMsg.QualityStatus);

        var errRegs = new int[25];
        errRegs[CommonRegisterMap.OperatingState] = 3;
        errRegs[CommonRegisterMap.ErrorCode] = 1;
        var errMsg = ModbusTelemetryMapper.FromRegisters("pv-1", "pv", errRegs, 1504, 1);
        Assert.Equal(0, errMsg.SequenceNumber);
        Assert.Equal("ERR", errMsg.QualityStatus);
    }

    [Fact]
    public void FieldDeviceModbusServer_UpdateTelemetryMetadataRegisters_RoundTripsThroughMapper()
    {
        var server = new FieldDeviceModbusServer(1599, 1);
        const int virtualTime = 1752552000;
        const long sequence = 42_000_000_007L;
        var flags = TelemetryQualityStatus.BuildFlags(
            hasError: true,
            isPaused: false,
            isTimeUncertain: false,
            isWeatherUncertain: true);

        server.UpdateCommonRegisters(
            operatingState: 3,
            errorCode: 1,
            activePower: 0f,
            cumulativeEnergy: 12.5f,
            virtualTime: virtualTime,
            onOffState: 0);
        server.UpdateTelemetryMetadataRegisters(sequence, flags);

        var snapshot = new int[CommonRegisterMap.TotalTelemetryRegisterCount + 1];
        for (var reg = 1; reg <= CommonRegisterMap.TotalTelemetryRegisterCount; reg++)
        {
            snapshot[reg] = server.HoldingRegisters[reg];
        }

        var mapped = ModbusTelemetryMapper.FromRegisters("pv-1", "pv", snapshot, 1599, 1);
        Assert.Equal(virtualTime, mapped.VirtualTime);
        Assert.Equal(sequence, mapped.SequenceNumber);
        Assert.Equal("ERR_W_UNCERT", mapped.QualityStatus);
        Assert.Equal(3, mapped.OperatingState);
        Assert.Equal(1, mapped.ErrorCode);
    }

    [Fact]
    public void TelemetryPublishDeduplicator_SuppressesDuplicateVirtualTime_AllowsStatusTransition_AndEnforcesMonotonicSequence()
    {
        var deduplicator = new TelemetryPublishDeduplicator();

        // Reject VirtualTime <= 0
        var invalid = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 0,
            SequenceNumber = 1,
            QualityStatus = "GOOD"
        };
        Assert.False(deduplicator.TryPrepareForPublish(invalid, out _));

        // First publish for pv-1 at t1
        var pv1 = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752552000,
            SequenceNumber = 5,
            QualityStatus = "GOOD"
        };
        Assert.True(deduplicator.TryPrepareForPublish(pv1, out var seq1));
        Assert.Equal(5, seq1);

        // Failed broker publish must NOT block retry
        Assert.True(deduplicator.TryPrepareForPublish(pv1, out var retrySeq));
        Assert.Equal(5, retrySeq);

        // Once committed, identical (pv-1, t1, GOOD) poll is suppressed
        deduplicator.MarkPublished(pv1);
        var duplicate = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752552000,
            SequenceNumber = 6,
            QualityStatus = "GOOD"
        };
        Assert.False(deduplicator.TryPrepareForPublish(duplicate, out _));

        // QualityStatus transition at same VirtualTime is allowed once with strictly monotonic sequence
        var pausedSameTime = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752552000,
            SequenceNumber = 5, // even if upstream kept 5, deduplicator bumps to 6
            QualityStatus = "P"
        };
        Assert.True(deduplicator.TryPrepareForPublish(pausedSameTime, out var seqPaused));
        Assert.Equal(6, seqPaused);
        deduplicator.MarkPublished(pausedSameTime);

        // Duplicate of paused status at same VirtualTime is suppressed
        Assert.False(deduplicator.TryPrepareForPublish(pausedSameTime, out _));

        // Other device at same VirtualTime is isolated and allowed
        var wind1 = new DeviceTelemetryMessage
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            VirtualTime = 1752552000,
            SequenceNumber = 0, // legacy device with 0 gets monotonic 1
            QualityStatus = string.Empty
        };
        Assert.True(deduplicator.TryPrepareForPublish(wind1, out var windSeq1));
        Assert.Equal(1, windSeq1);
        Assert.Equal("GOOD", wind1.QualityStatus);
        deduplicator.MarkPublished(wind1);

        // Next VirtualTime for wind-1 with legacy SequenceNumber=0 gets monotonic 2
        var wind2 = new DeviceTelemetryMessage
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            VirtualTime = 1752555600,
            SequenceNumber = 0,
            QualityStatus = "T_W_UNCERT"
        };
        Assert.True(deduplicator.TryPrepareForPublish(wind2, out var windSeq2));
        Assert.Equal(2, windSeq2);
        Assert.Equal("T_W_UNCERT", wind2.QualityStatus);
    }

    [Fact]
    public void SimulationEnvironmentConfig_IsDirectRabbitMqTelemetryEnabled_DefaultsFalse()
    {
        var previous = Environment.GetEnvironmentVariable("SIMULATION_DIRECT_RABBITMQ_TELEMETRY");
        try
        {
            Environment.SetEnvironmentVariable("SIMULATION_DIRECT_RABBITMQ_TELEMETRY", null);
            Assert.False(SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled());

            Assert.False(SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled("false"));
            Assert.True(SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled("true"));
            Assert.True(SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled("1"));

            Environment.SetEnvironmentVariable("SIMULATION_DIRECT_RABBITMQ_TELEMETRY", "true");
            Assert.True(SimulationEnvironmentConfig.IsDirectRabbitMqTelemetryEnabled());
        }
        finally
        {
            Environment.SetEnvironmentVariable("SIMULATION_DIRECT_RABBITMQ_TELEMETRY", previous);
        }
    }
}

