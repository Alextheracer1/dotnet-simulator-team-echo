using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using EasyModbus;

namespace TeamShared
{
    /// <summary>
    /// Defines the common register layout required for all field devices according to LB02.
    /// </summary>
    public static class CommonRegisterMap
    {
        public const int OperatingState = 1;      // Int16 (0=Off, 1=Booting, 2=Running, 3=Error)
        public const int ErrorCode = 2;           // Int16 (0=None, >0=Error)
        public const int ActivePower_High = 3;    // Float32 (High Word)
        public const int ActivePower_Low = 4;     // Float32 (Low Word)
        public const int CumulativeEnergy_High = 5;// Float32 (High Word)
        public const int CumulativeEnergy_Low = 6; // Float32 (Low Word)
        public const int VirtualTime_Low = 7;     // Int32 (Low Word)
        public const int VirtualTime_High = 8;    // Int32 (High Word)
        public const int OnOffState = 9;          // Int16 (0=Off, 1=On)
        public const int Setpoint_High = 10;      // Float32 (High Word)
        public const int Setpoint_Low = 11;       // Float32 (Low Word)
        public const int ResetError = 12;         // Int16 (Write 1 to reset)

        // Battery-specific values (32-bit floats, two registers each).
        public const int DeviceSpecificStart = 13;
        public const int BatteryStateOfCharge_High = 13;
        public const int BatteryStateOfCharge_Low = 14;
        public const int BatteryVoltage_High = 15;
        public const int BatteryVoltage_Low = 16;
        public const int BatteryCurrent_High = 17;
        public const int BatteryCurrent_Low = 18;
        public const int BatteryVirtualTime_Tick0 = 19;
        public const int BatteryVirtualTime_Tick1 = 20;
        public const int BatteryVirtualTime_Tick2 = 21;
        public const int BatteryVirtualTime_Tick3 = 22;

        // Additive Charger port power registers (17-20)
        public const int ChargerPort1Power_High = 17;
        public const int ChargerPort1Power_Low = 18;
        public const int ChargerPort2Power_High = 19;
        public const int ChargerPort2Power_Low = 20;

        // Additive Battery extended telemetry registers (23-28)
        public const int BatteryPluggedDevices_High = 23;
        public const int BatteryPluggedDevices_Low = 24;
        public const int BatteryInflowKW_High = 25;
        public const int BatteryInflowKW_Low = 26;
        public const int BatteryOutflowKW_High = 27;
        public const int BatteryOutflowKW_Low = 28;

        // Standardized LB05 Telemetry Metadata Extension Block (Registers 30-34)
        public const int TelemetryMetadataStart = 30;
        public const int SequenceNumber_Word0 = 30; // Int64 bits 0..15
        public const int SequenceNumber_Word1 = 31; // Int64 bits 16..31
        public const int SequenceNumber_Word2 = 32; // Int64 bits 32..47
        public const int SequenceNumber_Word3 = 33; // Int64 bits 48..63
        public const int QualityFlags = 34;         // UInt16 bitmask (TelemetryQualityFlags, Bit 14 = MetadataPresent)
        public const int TotalTelemetryRegisterCount = 34;
    }

    /// <summary>
    /// Shared Modbus Server wrapper for all field devices (PV, Battery, Charger, etc.)
    /// </summary>
    public class FieldDeviceModbusServer
    {
        public const int DefaultFallbackPortStep = 10;
        public const int DefaultMaxFallbackAttempts = 50;

        private readonly ModbusServer _server;
        private readonly object _registerLock = new();

        public int RequestedPort { get; }
        public int BoundPort { get; private set; }
        public byte UnitId { get; }
        public bool UsedFallbackPort => BoundPort != RequestedPort;

        public FieldDeviceModbusServer(int port, byte unitId)
        {
            RequestedPort = port;
            BoundPort = port;
            UnitId = unitId;
            _server = new ModbusServer();
            _server.Port = port;
            _server.UnitIdentifier = unitId;
        }

        /// <summary>
        /// Starts listening on <see cref="RequestedPort"/>. If the port is already in use
        /// (for example by a running Docker container or another local simulator instance),
        /// automatically steps by <paramref name="fallbackStep"/> (default +10) to avoid colliding
        /// with other field devices' reserved LB02 ports (1502–1510).
        /// </summary>
        public void Start(bool allowPortFallback = true, int fallbackStep = DefaultFallbackPortStep, int maxAttempts = DefaultMaxFallbackAttempts)
        {
            if (!allowPortFallback)
            {
                _server.Port = RequestedPort;
                BoundPort = RequestedPort;
                _server.Listen();
                return;
            }

            SocketException? lastException = null;
            var attempts = Math.Max(1, maxAttempts);
            var step = Math.Max(1, fallbackStep);

            for (var i = 0; i < attempts; i++)
            {
                var candidatePort = RequestedPort + (i * step);
                if (candidatePort > 65535)
                {
                    break;
                }

                if (!IsPortAvailable(candidatePort))
                {
                    continue;
                }

                try
                {
                    _server.Port = candidatePort;
                    _server.Listen();
                    BoundPort = candidatePort;
                    return;
                }
                catch (SocketException ex)
                {
                    lastException = ex;
                    try { _server.StopListening(); } catch { }
                }
            }

            throw new IOException(
                $"Konnte Modbus-TCP-Server weder auf Port {RequestedPort} noch auf einem Fallback-Port (+{step}) starten.",
                lastException);
        }

        public void Stop() => _server.StopListening();

        /// <summary>
        /// Finds the first available TCP port starting at <paramref name="requestedPort"/>,
        /// stepping by <paramref name="step"/> when occupied.
        /// </summary>
        public static int FindAvailablePort(
            int requestedPort,
            int step = DefaultFallbackPortStep,
            int maxAttempts = DefaultMaxFallbackAttempts)
        {
            var attempts = Math.Max(1, maxAttempts);
            var safeStep = Math.Max(1, step);

            for (var i = 0; i < attempts; i++)
            {
                var candidate = requestedPort + (i * safeStep);
                if (candidate > 65535)
                {
                    break;
                }

                if (IsPortAvailable(candidate))
                {
                    return candidate;
                }
            }

            throw new IOException(
                $"Kein freier TCP-Port ab {requestedPort} (Schrittweite +{safeStep}) gefunden.");
        }

        private static bool IsPortAvailable(int port)
        {
            if (port is < 1 or > 65535)
                return false;

            if (!CanBind(IPAddress.Any, port))
                return false;

            if (!CanBind(IPAddress.Loopback, port))
                return false;

            if (Socket.OSSupportsIPv6 && !CanBind(IPAddress.IPv6Loopback, port, ignoreUnsupportedFamily: true))
                return false;

            return true;
        }

        private static bool CanBind(IPAddress address, int port, bool ignoreUnsupportedFamily = false)
        {
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(address, port);
                listener.Start();
                return true;
            }
            catch (SocketException ex) when (ignoreUnsupportedFamily && ex.SocketErrorCode == SocketError.AddressFamilyNotSupported)
            {
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            finally
            {
                try { listener?.Stop(); } catch { }
            }
        }

        /// <summary>
        /// Updates the mandatory common register head.
        /// Call this continuously in your simulator's main loop.
        /// </summary>
        public void UpdateCommonRegisters(short operatingState, short errorCode, float activePower, float cumulativeEnergy, int virtualTime, short onOffState)
        {
            lock (_registerLock)
            {
                _server.holdingRegisters[CommonRegisterMap.OperatingState] = operatingState;
                _server.holdingRegisters[CommonRegisterMap.ErrorCode] = errorCode;

                int[] powerRegs = ModbusClient.ConvertFloatToRegisters(activePower);
                _server.holdingRegisters[CommonRegisterMap.ActivePower_High] = (short)powerRegs[0];
                _server.holdingRegisters[CommonRegisterMap.ActivePower_Low] = (short)powerRegs[1];

                int[] energyRegs = ModbusClient.ConvertFloatToRegisters(cumulativeEnergy);
                _server.holdingRegisters[CommonRegisterMap.CumulativeEnergy_High] = (short)energyRegs[0];
                _server.holdingRegisters[CommonRegisterMap.CumulativeEnergy_Low] = (short)energyRegs[1];

                _server.holdingRegisters[CommonRegisterMap.VirtualTime_Low] = (short)(virtualTime & 0xFFFF);
                _server.holdingRegisters[CommonRegisterMap.VirtualTime_High] = (short)((virtualTime >> 16) & 0xFFFF);

                _server.holdingRegisters[CommonRegisterMap.OnOffState] = onOffState;
            }
        }

        public void UpdateFloatRegisters(int firstRegister, float value)
        {
            int[] registers = ModbusClient.ConvertFloatToRegisters(value);
            lock (_registerLock)
            {
                _server.holdingRegisters[firstRegister] = (short)registers[0];
                _server.holdingRegisters[firstRegister + 1] = (short)registers[1];
            }
        }

        public void UpdateInt64Registers(int firstRegister, long value)
        {
            var bits = unchecked((ulong)value);
            lock (_registerLock)
            {
                for (var index = 0; index < 4; index++)
                    _server.holdingRegisters[firstRegister + index] = (short)((bits >> (index * 16)) & 0xFFFF);
            }
        }

        /// <summary>
        /// Writes the standardized LB05 telemetry metadata extension block (registers 30–34):
        /// 64-bit monotonic sequence number and quality status flags.
        /// </summary>
        public void UpdateTelemetryMetadataRegisters(long sequenceNumber, TelemetryQualityFlags qualityFlags)
        {
            var seqBits = unchecked((ulong)sequenceNumber);
            var encodedFlags = unchecked((short)(qualityFlags | TelemetryQualityFlags.MetadataPresent));
            lock (_registerLock)
            {
                for (var index = 0; index < 4; index++)
                {
                    _server.holdingRegisters[CommonRegisterMap.SequenceNumber_Word0 + index] =
                        (short)((seqBits >> (index * 16)) & 0xFFFF);
                }

                _server.holdingRegisters[CommonRegisterMap.QualityFlags] = encodedFlags;
            }
        }

        /// <summary>
        /// Checks if a client (e.g. Diagnose-Client) has requested an error reset.
        /// </summary>
        public bool CheckAndClearErrorReset()
        {
            lock (_registerLock)
            {
                if (_server.holdingRegisters[CommonRegisterMap.ResetError] == 1)
                {
                    _server.holdingRegisters[CommonRegisterMap.ResetError] = 0;
                    return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Reads the currently configured setpoint written by the client.
        /// </summary>
        public float ReadSetpoint()
        {
            lock (_registerLock)
            {
                int high = _server.holdingRegisters[CommonRegisterMap.Setpoint_High];
                int low = _server.holdingRegisters[CommonRegisterMap.Setpoint_Low];
                return ModbusClient.ConvertRegistersToFloat(new int[] { high, low });
            }
        }

        /// <summary>
        /// Exposes the internal register collection so devices can write their specific values starting at index 13.
        /// </summary>
        public ModbusServer.HoldingRegisters HoldingRegisters => _server.holdingRegisters;
    }
}
