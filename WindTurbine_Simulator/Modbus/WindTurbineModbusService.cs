using EasyModbus;
using TeamShared;
using WindTurbine_Simulator.Simulation;

namespace WindTurbine_Simulator.Modbus;

public static class WindTurbineRegisterMap
{
    // Gerätespezifische Register ab Index 13 (CommonRegisterMap.DeviceSpecificStart)
    public const int WindSpeed_High = 13;   // Float32 (High Word) in m/s
    public const int WindSpeed_Low = 14;    // Float32 (Low Word)
    public const int RotorRpm_High = 15;    // Float32 (High Word) in U/min
    public const int RotorRpm_Low = 16;     // Float32 (Low Word)
    public const int PitchAngle_High = 17;  // Float32 (High Word) in Grad
    public const int PitchAngle_Low = 18;   // Float32 (Low Word)
}

public sealed class WindTurbineModbusService : IDisposable
{
    private readonly FieldDeviceModbusServer _server;
    private short _operatingState = 2; // 2 = Running
    private short _errorCode = 0;

    public int RequestedPort => _server.RequestedPort;
    public int Port => _server.BoundPort;
    public byte UnitId => _server.UnitId;
    public bool UsedFallbackPort => _server.UsedFallbackPort;

    public WindTurbineModbusService(int port, byte unitId)
    {
        _server = new FieldDeviceModbusServer(port, unitId);
    }

    public void Start() => _server.Start();
    public void Stop() => _server.Stop();

    public bool CheckAndClearErrorReset() => _server.CheckAndClearErrorReset();

    public float ReadPowerLimitSetpoint()
    {
        // Liest den vom Diagnose-Client geschriebenen Leistungssollwert
        var setpoint = _server.ReadSetpoint();
        return setpoint <= 0 ? float.MaxValue : setpoint;
    }

    public void Update(
        SimulationSnapshot snapshot,
        double rotorRpm,
        double pitchAngle,
        bool isFaulted = false,
        long sequenceNumber = 0,
        TelemetryQualityFlags qualityFlags = TelemetryQualityFlags.MetadataPresent)
    {
        if (_server.CheckAndClearErrorReset())
        {
            _errorCode = 0;
            _operatingState = 2;
        }

        if (isFaulted)
        {
            _operatingState = 3;
            _errorCode = 1;
        }
        else
        {
            _operatingState = snapshot.ActivePowerKw > 0 || snapshot.WindSpeedMps >= 3.0 ? (short)2 : (short)0;
            _errorCode = 0;
        }

        // Virtuelle Zeit als Unix-Timestamp (Sekunden) für Int32
        var virtualTimeSeconds = unchecked((int)snapshot.SimulatedAt.ToUnixTimeSeconds());

        // Gemeinsamen Registerkopf aktualisieren (Leistung in Watt)
        _server.UpdateCommonRegisters(
            operatingState: _operatingState,
            errorCode: _errorCode,
            activePower: (float)(snapshot.ActivePowerKw * 1000.0),
            cumulativeEnergy: (float)snapshot.CumulativeEnergyKwh,
            virtualTime: virtualTimeSeconds,
            onOffState: isFaulted ? (short)0 : (short)1);

        // Gerätespezifische Register aktualisieren
        _server.UpdateFloatRegisters(WindTurbineRegisterMap.WindSpeed_High, (float)snapshot.WindSpeedMps);
        _server.UpdateFloatRegisters(WindTurbineRegisterMap.RotorRpm_High, (float)rotorRpm);
        _server.UpdateFloatRegisters(WindTurbineRegisterMap.PitchAngle_High, (float)pitchAngle);

        var effectiveFlags = qualityFlags | TelemetryQualityFlags.MetadataPresent;
        if (_operatingState == 3 || _errorCode > 0)
        {
            effectiveFlags |= TelemetryQualityFlags.Error;
        }
        else
        {
            effectiveFlags &= ~TelemetryQualityFlags.Error;
        }

        _server.UpdateTelemetryMetadataRegisters(sequenceNumber, effectiveFlags);
    }

    public void UpdateQualityMetadata(long sequenceNumber, TelemetryQualityFlags qualityFlags)
    {
        _server.UpdateTelemetryMetadataRegisters(sequenceNumber, qualityFlags);
    }

    public void Dispose()
    {
        try { _server.Stop(); } catch { }
    }
}