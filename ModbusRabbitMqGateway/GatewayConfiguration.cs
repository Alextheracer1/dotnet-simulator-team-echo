using System;
using System.Collections.Generic;

namespace ModbusRabbitMqGateway;

public class ModbusDeviceEndpoint
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public byte UnitId { get; set; } = 1;
    public int RegisterCount { get; set; } = 24;
}

public class GatewayConfiguration
{
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public List<ModbusDeviceEndpoint> Endpoints { get; set; } = new()
    {
        new ModbusDeviceEndpoint
        {
            DeviceId = "charger-1",
            DeviceType = "charger",
            Host = GetEnvString("CHARGER_MODBUS_HOST", "127.0.0.1"),
            Port = GetEnvPort("CHARGER_MODBUS_PORT", 1502),
            UnitId = 1,
            RegisterCount = 20
        },
        new ModbusDeviceEndpoint
        {
            DeviceId = "battery-1",
            DeviceType = "battery",
            Host = GetEnvString("BATTERY_MODBUS_HOST", "127.0.0.1"),
            Port = GetEnvPort("BATTERY_MODBUS_PORT", 1503),
            UnitId = 1,
            RegisterCount = 24
        },
        new ModbusDeviceEndpoint
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            Host = GetEnvString("PV_MODBUS_HOST", "127.0.0.1"),
            Port = GetEnvPort("PV_MODBUS_PORT", 1504),
            UnitId = 1,
            RegisterCount = 20
        },
        new ModbusDeviceEndpoint
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            Host = GetEnvString("WIND_MODBUS_HOST", "127.0.0.1"),
            Port = GetEnvPort("WIND_MODBUS_PORT", 1505),
            UnitId = 1,
            RegisterCount = 20
        }
    };

    private static string GetEnvString(string name, string defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
    }

    private static int GetEnvPort(string name, int defaultPort)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return int.TryParse(value, out var port) && port is >= 1 and <= 65535 ? port : defaultPort;
    }
}
