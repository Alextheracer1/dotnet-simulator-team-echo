using System;
using System.Threading.Tasks;

namespace TeamInfluxDbShared.Tests;

internal static class Program
{
    private static async Task<int> Main()
    {
        Console.WriteLine("=== Running TeamInfluxDbShared Unit Tests ===");
        var mapperTests = new TelemetryPointMapperTests();
        var serviceTests = new InfluxDbPersistenceServiceTests();

        try
        {
            Run("MapToPoint_Charger_MapsCommonAndDeviceSpecificFieldsWithUnitsAndTags",
                mapperTests.MapToPoint_Charger_MapsCommonAndDeviceSpecificFieldsWithUnitsAndTags);
            Run("MapToPoint_BatteryMultiInstance_MapsBatteryFieldsAndDistinctDeviceId",
                mapperTests.MapToPoint_BatteryMultiInstance_MapsBatteryFieldsAndDistinctDeviceId);
            Run("MapToPoint_PvSalzburg_MapsPvFields",
                mapperTests.MapToPoint_PvSalzburg_MapsPvFields);
            Run("MapToPoint_Wind_MapsWindFields",
                mapperTests.MapToPoint_Wind_MapsWindFields);
            Run("MapToPoint_InvalidVirtualTime_ThrowsInvalidTelemetryException",
                mapperTests.MapToPoint_InvalidVirtualTime_ThrowsInvalidTelemetryException);
            Run("MapToPoint_MissingDeviceId_ThrowsInvalidTelemetryException",
                mapperTests.MapToPoint_MissingDeviceId_ThrowsInvalidTelemetryException);
            Run("MapToPoint_NonFiniteValues_ThrowsInvalidTelemetryException",
                mapperTests.MapToPoint_NonFiniteValues_ThrowsInvalidTelemetryException);

            await RunAsync("WriteTelemetryAsync_RetriesTransientFailureAndSucceeds",
                serviceTests.WriteTelemetryAsync_RetriesTransientFailureAndSucceeds);
            await RunAsync("WriteTelemetryAsync_PropagatesExceptionAfterBoundedRetries",
                serviceTests.WriteTelemetryAsync_PropagatesExceptionAfterBoundedRetries);
            await RunAsync("WriteTelemetryAsync_InvalidPayload_DoesNotRetryTransport",
                serviceTests.WriteTelemetryAsync_InvalidPayload_DoesNotRetryTransport);

            Console.WriteLine("\nALL 10 TeamInfluxDbShared TESTS PASSED!");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nTEST FAILED: {ex}");
            return 1;
        }
    }

    private static void Run(string name, Action test)
    {
        Console.Write($"[TEST] {name}... ");
        test();
        Console.WriteLine("PASSED");
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        Console.Write($"[TEST] {name}... ");
        await test();
        Console.WriteLine("PASSED");
    }
}
