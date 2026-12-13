using System;
using TeamInfluxDbShared.Exceptions;
using TeamInfluxDbShared.Mapping;
using TeamRabbitMQShared.Models;
using Xunit;

namespace TeamInfluxDbShared.Tests;

public class TelemetryPointMapperTests
{
    [Fact]
    public void MapToPoint_Charger_MapsCommonAndDeviceSpecificFieldsWithUnitsAndTags()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "charger-1",
            DeviceType = "charger",
            VirtualTime = 1752537600,
            SequenceNumber = 42,
            QualityStatus = "GOOD",
            ActivePowerWatts = -150000.5,
            CumulativeEnergyKwh = 123.45,
            IsOn = true
        };
        telemetry.SetMetric("SOC1", 45.5);
        telemetry.SetMetric("SOC2", 80.0);
        telemetry.SetMetric("Port1Power", 75000.0);
        telemetry.SetMetric("Port2Power", 75000.5);

        var point = TelemetryPointMapper.MapToPoint(telemetry, "run-2026-01");
        var line = point.ToLineProtocol();

        Assert.StartsWith("device_telemetry,device_id=charger-1,device_type=charger,run_id=run-2026-01 ", line);
        Assert.Contains("sequence_number=42i", line);
        Assert.Contains("quality_status=\"GOOD\"", line);
        Assert.Contains("active_power_w=-150000.5", line);
        Assert.Contains("cumulative_energy_kwh=123.45", line);
        Assert.Contains("is_on=true", line);
        Assert.Contains("soc1_pct=45.5", line);
        Assert.Contains("soc2_pct=80", line);
        Assert.Contains("port1_power_w=75000", line);
        Assert.Contains("port2_power_w=75000.5", line);
        Assert.EndsWith(" 1752537600", line);
    }

    [Fact]
    public void MapToPoint_BatteryMultiInstance_MapsBatteryFieldsAndDistinctDeviceId()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "battery-2",
            DeviceType = "battery",
            VirtualTime = 1752541200,
            SequenceNumber = 7,
            QualityStatus = "W_UNCERT",
            ActivePowerWatts = 3000.0,
            CumulativeEnergyKwh = 15.25,
            IsOn = true
        };
        telemetry.SetMetric("BatterySOC", 67.8);
        telemetry.SetMetric("BatteryVoltage", 402.5);
        telemetry.SetMetric("BatteryCurrent", 7.45);
        telemetry.SetMetric("BatteryPluggedDevices", 3);
        telemetry.SetMetric("BatteryInflowKW", 12.5);
        telemetry.SetMetric("BatteryOutflowKW", 8.25);

        var line = TelemetryPointMapper.MapToPoint(telemetry, "run-2026-02").ToLineProtocol();

        Assert.StartsWith("device_telemetry,device_id=battery-2,device_type=battery,run_id=run-2026-02 ", line);
        Assert.Contains("quality_status=\"W_UNCERT\"", line);
        Assert.Contains("battery_soc_pct=67.8", line);
        Assert.Contains("battery_voltage_v=402.5", line);
        Assert.Contains("battery_current_a=7.45", line);
        Assert.Contains("battery_plugged_devices_n=3", line);
        Assert.Contains("battery_inflow_kw=12.5", line);
        Assert.Contains("battery_outflow_kw=8.25", line);
        Assert.EndsWith(" 1752541200", line);
    }

    [Fact]
    public void MapToPoint_PvSalzburg_MapsPvFields()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "pv-salzburg",
            DeviceType = "pv",
            VirtualTime = 1752544800,
            SequenceNumber = 100,
            QualityStatus = "GOOD",
            ActivePowerWatts = 7450.2,
            CumulativeEnergyKwh = 88.9,
            IsOn = true
        };
        telemetry.SetMetric("Irradiance", 842.3);
        telemetry.SetMetric("Temperature", 31.5);
        telemetry.SetMetric("CloudCover", 12.0);

        var line = TelemetryPointMapper.MapToPoint(telemetry, "run-pv").ToLineProtocol();

        Assert.StartsWith("device_telemetry,device_id=pv-salzburg,device_type=pv,run_id=run-pv ", line);
        Assert.Contains("irradiance_wm2=842.3", line);
        Assert.Contains("module_temp_c=31.5", line);
        Assert.Contains("cloud_cover_pct=12", line);
        Assert.EndsWith(" 1752544800", line);
    }

    [Fact]
    public void MapToPoint_Wind_MapsWindFields()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            VirtualTime = 1752548400,
            SequenceNumber = 5,
            QualityStatus = "ERR_T_UNCERT",
            ActivePowerWatts = 1850000.0,
            CumulativeEnergyKwh = 4200.5,
            IsOn = false
        };
        telemetry.SetMetric("WindSpeed", 11.2);
        telemetry.SetMetric("RotorRpm", 14.8);
        telemetry.SetMetric("PitchAngle", 3.5);

        var line = TelemetryPointMapper.MapToPoint(telemetry, "run-wind").ToLineProtocol();

        Assert.StartsWith("device_telemetry,device_id=wind-1,device_type=wind,run_id=run-wind ", line);
        Assert.Contains("quality_status=\"ERR_T_UNCERT\"", line);
        Assert.Contains("is_on=false", line);
        Assert.Contains("wind_speed_mps=11.2", line);
        Assert.Contains("rotor_rpm=14.8", line);
        Assert.Contains("pitch_angle_deg=3.5", line);
        Assert.EndsWith(" 1752548400", line);
    }

    [Fact]
    public void MapToPoint_InvalidVirtualTime_ThrowsInvalidTelemetryException()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 0,
            ActivePowerWatts = 100,
            CumulativeEnergyKwh = 1
        };

        Assert.Throws<InvalidTelemetryException>(() => TelemetryPointMapper.MapToPoint(telemetry, "run-1"));
    }

    [Fact]
    public void MapToPoint_MissingDeviceId_ThrowsInvalidTelemetryException()
    {
        var telemetry = new DeviceTelemetryMessage
        {
            DeviceId = "  ",
            DeviceType = "battery",
            VirtualTime = 1752537600,
            ActivePowerWatts = 100,
            CumulativeEnergyKwh = 1
        };

        Assert.Throws<InvalidTelemetryException>(() => TelemetryPointMapper.MapToPoint(telemetry, "run-1"));
    }

    [Fact]
    public void MapToPoint_NonFiniteValues_ThrowsInvalidTelemetryException()
    {
        var nanPower = new DeviceTelemetryMessage
        {
            DeviceId = "battery-1",
            DeviceType = "battery",
            VirtualTime = 1752537600,
            ActivePowerWatts = double.NaN,
            CumulativeEnergyKwh = 1
        };

        Assert.Throws<InvalidTelemetryException>(() => TelemetryPointMapper.MapToPoint(nanPower, "run-1"));

        var infMetric = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            VirtualTime = 1752537600,
            ActivePowerWatts = 500,
            CumulativeEnergyKwh = 1
        };
        infMetric.SetMetric("Irradiance", double.PositiveInfinity);

        Assert.Throws<InvalidTelemetryException>(() => TelemetryPointMapper.MapToPoint(infMetric, "run-1"));
    }
}
