using System;
using System.Threading.Tasks;

namespace TelemetryPersistenceWorker.Tests;

internal static class Program
{
    private static async Task<int> Main()
    {
        Console.WriteLine("=== Running TelemetryPersistenceWorker Unit Tests ===");
        var serviceTests = new TelemetryPersistenceServiceTests();
        var runIdTests = new RunIdResolutionTests();

        try
        {
            await RunAsync("ProcessDeliveryAsync_ValidTelemetry_CallsWriteWithRunId_AndAcksAfterWrite",
                serviceTests.ProcessDeliveryAsync_ValidTelemetry_CallsWriteWithRunId_AndAcksAfterWrite);
            await RunAsync("ProcessDeliveryAsync_InvalidJson_NacksWithoutRequeue_AndDoesNotCrash",
                serviceTests.ProcessDeliveryAsync_InvalidJson_NacksWithoutRequeue_AndDoesNotCrash);
            await RunAsync("ProcessDeliveryAsync_EmptyOrNullJson_NacksWithoutRequeue_AndDoesNotCrash",
                serviceTests.ProcessDeliveryAsync_EmptyOrNullJson_NacksWithoutRequeue_AndDoesNotCrash);
            await RunAsync("ProcessDeliveryAsync_InvalidTelemetryException_NacksWithoutRequeue_AndDoesNotCrash",
                serviceTests.ProcessDeliveryAsync_InvalidTelemetryException_NacksWithoutRequeue_AndDoesNotCrash);
            await RunAsync("ProcessDeliveryAsync_ArgumentException_NacksWithoutRequeue_AndDoesNotCrash",
                serviceTests.ProcessDeliveryAsync_ArgumentException_NacksWithoutRequeue_AndDoesNotCrash);
            await RunAsync("ProcessDeliveryAsync_InfluxDbFailure_NacksWithRequeue_AndAppliesThreeSecondCooldown",
                serviceTests.ProcessDeliveryAsync_InfluxDbFailure_NacksWithRequeue_AndAppliesThreeSecondCooldown);
            await RunAsync("ProcessDeliveryAsync_InfluxDbFailure_CooldownRespectsCancellation",
                serviceTests.ProcessDeliveryAsync_InfluxDbFailure_CooldownRespectsCancellation);
            Run("WorkerOptions_QueueTopology_MatchesOptionBContract",
                serviceTests.WorkerOptions_QueueTopology_MatchesOptionBContract);

            Run("ResolveRunId_CliSpaceSeparated_TakesPrecedenceOverEnvironment",
                runIdTests.ResolveRunId_CliSpaceSeparated_TakesPrecedenceOverEnvironment);
            Run("ResolveRunId_CliEqualsSyntax_ParsesValue",
                runIdTests.ResolveRunId_CliEqualsSyntax_ParsesValue);
            Run("ResolveRunId_EnvironmentVariable_UsedWhenCliNotProvided",
                runIdTests.ResolveRunId_EnvironmentVariable_UsedWhenCliNotProvided);
            Run("ResolveRunId_DefaultFallback_GeneratesUtcTimestampRunId",
                runIdTests.ResolveRunId_DefaultFallback_GeneratesUtcTimestampRunId);
            Run("ResolveRunId_BlankCliAndEnv_FallsBackToUtcTimestamp",
                runIdTests.ResolveRunId_BlankCliAndEnv_FallsBackToUtcTimestamp);
            Run("BuildInfluxDbOptions_ReadsEnvironmentAndAppliesDevTokenFallback",
                runIdTests.BuildInfluxDbOptions_ReadsEnvironmentAndAppliesDevTokenFallback);
            Run("DiContainer_ResolvesPersistenceAndBackgroundWorker",
                runIdTests.DiContainer_ResolvesPersistenceAndBackgroundWorker);

            Console.WriteLine("\nAll 15/15 TelemetryPersistenceWorker Unit Tests Passed Successfully! 🎉");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\nTEST FAILED ❌\n{ex}");
            return 1;
        }
    }

    private static void Run(string name, Action test)
    {
        Console.Write($"[TEST] {name}... ");
        test();
        Console.WriteLine("PASSED ✅");
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        Console.Write($"[TEST] {name}... ");
        await test();
        Console.WriteLine("PASSED ✅");
    }
}

