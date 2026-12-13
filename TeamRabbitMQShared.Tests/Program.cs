using System;
using System.Threading.Tasks;

namespace TeamRabbitMQShared.Tests;

class Program
{
    static async Task<int> Main()
    {
        Console.WriteLine("=== Running TeamRabbitMQShared & Weather Integration Tests ===");
        var tests = new TelemetryAndMappingTests();
        var weatherTests = new WeatherIntegrationTests();
        var loggingTests = new SimulationLoggingConfigTests();
        var modbusPortTests = new ModbusPortFallbackTests();
        var sequenceAndQualityTests = new SequenceAndQualityTelemetryTests();

        try
        {
            Console.Write("[TEST] DeviceTelemetryMessage_SerializationAndDeserialization... ");
            tests.DeviceTelemetryMessage_SerializationAndDeserialization_MaintainsDataIntegrity();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] DeviceCommandMessage_FactoryMethods... ");
            tests.DeviceCommandMessage_FactoryMethods_ProduceExpectedProperties();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] RabbitMqConfiguration_RoutingKeyBuilders... ");
            tests.RabbitMqConfiguration_RoutingKeyBuilders_FormatTopicsCorrectly();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusTelemetryMapper_FromRegisters... ");
            tests.ModbusTelemetryMapper_FromRegisters_MapsStandardAndDeviceSpecificRegisters();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusTelemetryMapper_FromRegisters_MapsPvSpecificRegisters... ");
            tests.ModbusTelemetryMapper_FromRegisters_MapsPvSpecificRegisters();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusTelemetryMapper_FromRegisters_MapsWindSpecificRegisters... ");
            tests.ModbusTelemetryMapper_FromRegisters_MapsWindSpecificRegisters();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] WeatherSnapshotDto_SerializationAndDeserialization... ");
            weatherTests.WeatherSnapshotDto_SerializationAndDeserialization_MaintainsData();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] DeviceWeatherRegistration_SerializationAndDeserialization... ");
            weatherTests.DeviceWeatherRegistration_SerializationAndDeserialization_MaintainsData();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] WeatherCallbackReceiver_ReceivesAndMatchesSnapshotAsync... ");
            await weatherTests.WeatherCallbackReceiver_ReceivesAndMatchesSnapshotAsync();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] WeatherCallbackReceiver_ResolveCallbackUrl_SupportsContainerHostname... ");
            weatherTests.WeatherCallbackReceiver_ResolveCallbackUrl_SupportsContainerHostname();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] SimulationLoggingConfig_DisabledByDefault... ");
            loggingTests.ResolveCsvLogPath_DisabledByDefault_ReturnsNull();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] SimulationLoggingConfig_EnabledViaFlag... ");
            loggingTests.ResolveCsvLogPath_EnabledViaFlag_UsesUnifiedLogsDirectory();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] SimulationLoggingConfig_CustomLogDir... ");
            loggingTests.ResolveCsvLogPath_CustomLogDir_EnablesAndUsesCustomBaseDirectory();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] SimulationLoggingConfig_ExplicitFalseOverridesCustomLogDir... ");
            loggingTests.ResolveCsvLogPath_ExplicitFalseOverridesCustomLogDir();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusPortFallback_WhenRequestedPortFree... ");
            modbusPortTests.FindAvailablePort_WhenRequestedPortFree_ReturnsRequestedPort();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusPortFallback_WhenRequestedPortIsOccupied... ");
            modbusPortTests.Start_WhenRequestedPortIsOccupied_FallsBackByTenAndReportsFallback();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] TelemetryQualityStatus_All17CanonicalStates_AndRoundTrips... ");
            sequenceAndQualityTests.TelemetryQualityStatus_Format_ProducesAll17CanonicalStates_AndRoundTrips();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] DeviceTelemetryMessage_SequenceNumberQualityStatusAndLegacyFields... ");
            sequenceAndQualityTests.DeviceTelemetryMessage_Serialization_PreservesSequenceNumberQualityStatusAndLegacyFields();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusTelemetryMapper_Extracts64BitSequenceNumberAndQualityStatus... ");
            sequenceAndQualityTests.ModbusTelemetryMapper_FromRegisters_Extracts64BitSequenceNumberAndQualityStatus_PreservingLb02();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] ModbusTelemetryMapper_LegacyArrayWithoutMetadata_UsesFallbackQualityStatus... ");
            sequenceAndQualityTests.ModbusTelemetryMapper_FromRegisters_LegacyArrayWithoutMetadata_UsesFallbackQualityStatus();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] FieldDeviceModbusServer_UpdateTelemetryMetadataRegisters_RoundTrips... ");
            sequenceAndQualityTests.FieldDeviceModbusServer_UpdateTelemetryMetadataRegisters_RoundTripsThroughMapper();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] TelemetryPublishDeduplicator_SuppressesDuplicatesAndEnforcesMonotonicSequence... ");
            sequenceAndQualityTests.TelemetryPublishDeduplicator_SuppressesDuplicateVirtualTime_AllowsStatusTransition_AndEnforcesMonotonicSequence();
            Console.WriteLine("PASSED ✅");

            Console.Write("[TEST] SimulationEnvironmentConfig_IsDirectRabbitMqTelemetryEnabled_DefaultsFalse... ");
            sequenceAndQualityTests.SimulationEnvironmentConfig_IsDirectRabbitMqTelemetryEnabled_DefaultsFalse();
            Console.WriteLine("PASSED ✅");

            Console.WriteLine("\nAll 23/23 Unit & Integration Tests Passed Successfully! 🎉");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED ❌\n{ex}");
            return 1;
        }
    }
}
