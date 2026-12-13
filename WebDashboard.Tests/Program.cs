namespace WebDashboard.Tests;

public static class Program
{
    public static int Main()
    {
        Console.WriteLine("=================================================================");
        Console.WriteLine("          WebDashboard Unit Test Suite (Team Echo)               ");
        Console.WriteLine("=================================================================");

        var tests = new WebDashboardTests();
        var passed = 0;
        var failed = 0;

        void Run(string name, Action action)
        {
            Console.Write($"[TEST] {name,-62} ... ");
            try
            {
                action();
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("PASSED ✅");
                Console.ResetColor();
                passed++;
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("FAILED ❌");
                Console.ResetColor();
                Console.WriteLine($"  Error: {ex.Message}");
                failed++;
            }
        }

        Run("DeduplicatesNativeAndGatewayPvMessages_AndPrefersNativeMetrics",
            tests.TelemetryStore_DeduplicatesNativeAndGatewayPvMessages_AndPrefersNativeMetrics);
        Run("ComputesAccurateEnergyBalance",
            tests.TelemetryStore_ComputesAccurateEnergyBalance);
        Run("FiltersOnlyEnergyTwinContainers_AndProtectsSelf",
            tests.DockerContainerService_FiltersOnlyEnergyTwinContainers_AndProtectsSelf);
        Run("DemultiplexesLogsAndStripsAnsiCodes",
            tests.DockerContainerService_DemultiplexesLogsAndStripsAnsiCodes);
        Run("FindBestImageForService_ResolvesPreferredAndComposeTags",
            tests.DockerContainerService_FindBestImageForService_ResolvesPreferredAndComposeTags);
        Run("BuildToolContainerCreatePayload_SetsTtyEnvLabelsAndNetwork",
            tests.DockerContainerService_BuildToolContainerCreatePayload_SetsTtyEnvLabelsAndNetwork);
        Run("TryParseHttpUpgradeHeader_ExtractsStatusAndPreservesLeftover",
            tests.DockerTerminalService_TryParseHttpUpgradeHeader_ExtractsStatusAndPreservesLeftoverPayload);
        Run("DockerStreamDemuxer_HandlesSplitFramesAndNormalizesNewlines",
            tests.DockerTerminalService_DockerStreamDemuxer_HandlesSplitFramesAndNormalizesNewlines);
        Run("CatalogIncludesInfluxDbAndPersistenceWorker_SafeStartStopOrder",
            tests.DockerContainerService_CatalogIncludesInfluxDbAndPersistenceWorker_WithSafeStartupStopOrder);
        Run("TelemetryStore_TracksSequenceNumberQualityStatusAndInfluxHealth",
            tests.TelemetryStore_TracksSequenceNumberQualityStatusAndInfluxHealth);
        Run("InfluxDbQueryService_ParseRunsFromCsv_MultiTableAggregation",
            tests.InfluxDbQueryService_ParseRunsFromCsv_AggregatesMultiTableCountsAndVirtualRange);
        Run("InfluxDbQueryService_ParseRunDetailFromCsv_StatsAndGridSeries",
            tests.InfluxDbQueryService_ParseRunDetailFromCsv_ComputesDeviceStatsAndGridBalanceSeries);

        Console.WriteLine("=================================================================");
        Console.WriteLine($"Result: {passed}/{passed + failed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }
}
