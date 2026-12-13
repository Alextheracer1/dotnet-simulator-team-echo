using System;
using EasyModbus;
using TeamShared;
using TeamRabbitMQShared.Models;

namespace TeamRabbitMQShared.Helpers;

/// <summary>
/// Facilitates bidirectional mapping between Modbus registers and RabbitMQ telemetry / command models.
/// </summary>
public static class ModbusTelemetryMapper
{
    /// <summary>
    /// Parses common registers (1-12) plus optional device-specific registers into a DeviceTelemetryMessage.
    /// </summary>
    public static DeviceTelemetryMessage FromRegisters(
        string deviceId,
        string deviceType,
        int[] holdingRegisters,
        int modbusPort = 1502,
        byte modbusUnitId = 1)
    {
        // EasyModbus indices can be 1-based depending on usage; normalize array access
        short GetReg(int address)
        {
            if (address >= 0 && address < holdingRegisters.Length)
                return (short)holdingRegisters[address];
            return 0;
        }

        float GetFloat(int highReg, int lowReg)
        {
            if (highReg < holdingRegisters.Length && lowReg < holdingRegisters.Length)
            {
                return ModbusClient.ConvertRegistersToFloat(new[] { holdingRegisters[highReg], holdingRegisters[lowReg] });
            }
            return 0f;
        }

        short opState = GetReg(CommonRegisterMap.OperatingState);
        short errCode = GetReg(CommonRegisterMap.ErrorCode);
        float activePower = GetFloat(CommonRegisterMap.ActivePower_High, CommonRegisterMap.ActivePower_Low);
        float cumulativeEnergy = GetFloat(CommonRegisterMap.CumulativeEnergy_High, CommonRegisterMap.CumulativeEnergy_Low);
        
        int vtLow = GetReg(CommonRegisterMap.VirtualTime_Low) & 0xFFFF;
        int vtHigh = GetReg(CommonRegisterMap.VirtualTime_High) & 0xFFFF;
        long virtualTime = (uint)((vtHigh << 16) | vtLow);

        short onOff = GetReg(CommonRegisterMap.OnOffState);

        bool hasTelemetryMetadata = holdingRegisters.Length > CommonRegisterMap.QualityFlags &&
            ((ushort)(GetReg(CommonRegisterMap.QualityFlags) & 0xFFFF) & (ushort)TelemetryQualityFlags.MetadataPresent) != 0;

        long sequenceNumber = 0;
        string qualityStatus;
        if (hasTelemetryMetadata)
        {
            ulong seqBits = 0;
            for (var index = 0; index < 4; index++)
            {
                var word = (ulong)(ushort)(GetReg(CommonRegisterMap.SequenceNumber_Word0 + index) & 0xFFFF);
                seqBits |= word << (index * 16);
            }

            sequenceNumber = unchecked((long)seqBits);

            var rawFlags = (TelemetryQualityFlags)(ushort)(GetReg(CommonRegisterMap.QualityFlags) & 0xFFFF);
            if (opState == 3 || errCode > 0)
            {
                rawFlags |= TelemetryQualityFlags.Error;
            }
            else if (opState == 1)
            {
                rawFlags |= TelemetryQualityFlags.Booting;
            }

            qualityStatus = TelemetryQualityStatus.Format(rawFlags);
        }
        else
        {
            qualityStatus = opState == 3 || errCode > 0
                ? TelemetryQualityStatus.Error
                : opState == 1
                    ? TelemetryQualityStatus.Booting
                    : TelemetryQualityStatus.Good;
        }

        var msg = new DeviceTelemetryMessage
        {
            DeviceId = deviceId,
            DeviceType = deviceType,
            Timestamp = DateTime.UtcNow,
            VirtualTime = virtualTime,
            OperatingState = opState,
            ErrorCode = errCode,
            ActivePowerWatts = activePower,
            CumulativeEnergyKwh = cumulativeEnergy,
            IsOn = onOff == 1,
            ModbusPort = modbusPort,
            ModbusUnitId = modbusUnitId,
            SequenceNumber = sequenceNumber,
            QualityStatus = qualityStatus
        };

        // Device specific extraction
        if (deviceType.Equals("charger", StringComparison.OrdinalIgnoreCase))
        {
            if (holdingRegisters.Length > CommonRegisterMap.DeviceSpecificStart + 3)
            {
                float soc1 = GetFloat(CommonRegisterMap.DeviceSpecificStart, CommonRegisterMap.DeviceSpecificStart + 1);
                float soc2 = GetFloat(CommonRegisterMap.DeviceSpecificStart + 2, CommonRegisterMap.DeviceSpecificStart + 3);
                msg.SetMetric("SOC1", soc1);
                msg.SetMetric("SOC2", soc2);
            }

            if (hasTelemetryMetadata && holdingRegisters.Length > CommonRegisterMap.ChargerPort2Power_Low)
            {
                float port1Power = GetFloat(CommonRegisterMap.ChargerPort1Power_High, CommonRegisterMap.ChargerPort1Power_Low);
                float port2Power = GetFloat(CommonRegisterMap.ChargerPort2Power_High, CommonRegisterMap.ChargerPort2Power_Low);
                msg.SetMetric("Port1Power", port1Power);
                msg.SetMetric("Port2Power", port2Power);
            }
        }
        else if (deviceType.Equals("battery", StringComparison.OrdinalIgnoreCase))
        {
            if (holdingRegisters.Length > CommonRegisterMap.BatteryCurrent_Low)
            {
                float soc = GetFloat(CommonRegisterMap.BatteryStateOfCharge_High, CommonRegisterMap.BatteryStateOfCharge_Low);
                float volt = GetFloat(CommonRegisterMap.BatteryVoltage_High, CommonRegisterMap.BatteryVoltage_Low);
                float curr = GetFloat(CommonRegisterMap.BatteryCurrent_High, CommonRegisterMap.BatteryCurrent_Low);
                msg.SetMetric("BatterySOC", soc);
                msg.SetMetric("BatteryVoltage", volt);
                msg.SetMetric("BatteryCurrent", curr);
            }

            if (hasTelemetryMetadata && holdingRegisters.Length > CommonRegisterMap.BatteryOutflowKW_Low)
            {
                float pluggedDevices = GetFloat(CommonRegisterMap.BatteryPluggedDevices_High, CommonRegisterMap.BatteryPluggedDevices_Low);
                float inflowKw = GetFloat(CommonRegisterMap.BatteryInflowKW_High, CommonRegisterMap.BatteryInflowKW_Low);
                float outflowKw = GetFloat(CommonRegisterMap.BatteryOutflowKW_High, CommonRegisterMap.BatteryOutflowKW_Low);
                msg.SetMetric("BatteryPluggedDevices", pluggedDevices);
                msg.SetMetric("BatteryInflowKW", inflowKw);
                msg.SetMetric("BatteryOutflowKW", outflowKw);
            }
        }
        else if (deviceType.Equals("pv", StringComparison.OrdinalIgnoreCase))
        {
            if (holdingRegisters.Length > CommonRegisterMap.DeviceSpecificStart + 5)
            {
                float irradiance = GetFloat(CommonRegisterMap.DeviceSpecificStart, CommonRegisterMap.DeviceSpecificStart + 1);
                float temp = GetFloat(CommonRegisterMap.DeviceSpecificStart + 2, CommonRegisterMap.DeviceSpecificStart + 3);
                float clouds = GetFloat(CommonRegisterMap.DeviceSpecificStart + 4, CommonRegisterMap.DeviceSpecificStart + 5);
                msg.SetMetric("Irradiance", irradiance);
                msg.SetMetric("Temperature", temp);
                msg.SetMetric("CloudCover", clouds);
            }
        }
        else if (deviceType.Equals("wind", StringComparison.OrdinalIgnoreCase))
        {
            if (holdingRegisters.Length > CommonRegisterMap.DeviceSpecificStart + 5)
            {
                float windSpeed = GetFloat(CommonRegisterMap.DeviceSpecificStart, CommonRegisterMap.DeviceSpecificStart + 1);
                float rotorRpm = GetFloat(CommonRegisterMap.DeviceSpecificStart + 2, CommonRegisterMap.DeviceSpecificStart + 3);
                float pitch = GetFloat(CommonRegisterMap.DeviceSpecificStart + 4, CommonRegisterMap.DeviceSpecificStart + 5);
                msg.SetMetric("WindSpeed", windSpeed);
                msg.SetMetric("RotorRpm", rotorRpm);
                msg.SetMetric("PitchAngle", pitch);
            }
        }

        return msg;
    }

    /// <summary>
    /// Writes a received RabbitMQ command to Modbus holding registers (via client).
    /// </summary>
    public static void ApplyCommandToModbusClient(ModbusClient client, DeviceCommandMessage command)
    {
        if (command.CommandType.Equals("SetPowerLimit", StringComparison.OrdinalIgnoreCase) ||
            command.CommandType.Equals("Setpoint", StringComparison.OrdinalIgnoreCase))
        {
            int[] regs = ModbusClient.ConvertFloatToRegisters((float)command.Value);
            // In EasyModbus client, protocol address is 0-based: Setpoint_High (10) corresponds to address 9
            client.WriteMultipleRegisters(CommonRegisterMap.Setpoint_High - 1, regs);
        }
        else if (command.CommandType.Equals("ResetFault", StringComparison.OrdinalIgnoreCase))
        {
            // ResetError (12) corresponds to address 11
            client.WriteSingleRegister(CommonRegisterMap.ResetError - 1, 1);
        }
    }
}
