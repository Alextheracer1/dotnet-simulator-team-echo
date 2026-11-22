using System;

namespace WindTurbine_Simulator.Tests;

public static class Program
{
    public static int Main()
    {
        Console.WriteLine("=================================================================");
        Console.WriteLine("    WindTurbine Simulator xUnit Test Suite (Team Echo)          ");
        Console.WriteLine("=================================================================");

        var modelTests = new WindTurbineModelTests();
        var protocolTests = new MasterClientProtocolTests();

        int passed = 0;
        int failed = 0;

        void RunTest(string testName, Action testAction)
        {
            Console.Write($"[TEST] {testName,-66} ... ");
            try
            {
                testAction();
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
                Console.WriteLine($"  Fehler: {ex.Message}");
                failed++;
            }
        }

        // --- Kategorie 1: Dynamisches Gerätemodell (WindTurbineModel) ---
        Console.WriteLine("\n[1] Dynamisches Gerätemodell & Kennlinien (WindTurbineModel):");
        RunTest("Constructor_InitializesProperties_WithValidParameters",
            () => modelTests.Constructor_InitializesProperties_WithValidParameters());

        RunTest("CalculateActivePowerKw_ReturnsZero (0.0 m/s)",
            () => modelTests.CalculateActivePowerKw_ReturnsZero_WhenWindSpeedIsZeroOrNegative(0.0));
        RunTest("CalculateActivePowerKw_ReturnsZero (-0.5 m/s)",
            () => modelTests.CalculateActivePowerKw_ReturnsZero_WhenWindSpeedIsZeroOrNegative(-0.5));
        RunTest("CalculateActivePowerKw_ReturnsZero (-15.0 m/s)",
            () => modelTests.CalculateActivePowerKw_ReturnsZero_WhenWindSpeedIsZeroOrNegative(-15.0));

        RunTest("CalculateActivePowerKw_InPartialLoadRange (3.0 m/s => 55.57 kW)",
            () => modelTests.CalculateActivePowerKw_ComputesTheoreticalCubicPower_InPartialLoadRange(3.0, 55.566));
        RunTest("CalculateActivePowerKw_InPartialLoadRange (5.0 m/s => 257.25 kW)",
            () => modelTests.CalculateActivePowerKw_ComputesTheoreticalCubicPower_InPartialLoadRange(5.0, 257.250));
        RunTest("CalculateActivePowerKw_InPartialLoadRange (8.0 m/s => 1053.70 kW)",
            () => modelTests.CalculateActivePowerKw_ComputesTheoreticalCubicPower_InPartialLoadRange(8.0, 1053.696));
        RunTest("CalculateActivePowerKw_InPartialLoadRange (10.0 m/s => 2058.00 kW)",
            () => modelTests.CalculateActivePowerKw_ComputesTheoreticalCubicPower_InPartialLoadRange(10.0, 2058.000));

        RunTest("CalculateActivePowerKw_ClampsToRatedPower (12.0 m/s => 3000 kW)",
            () => modelTests.CalculateActivePowerKw_ClampsToRatedPower_WhenWindSpeedExceedsRatedThreshold(12.0));
        RunTest("CalculateActivePowerKw_ClampsToRatedPower (15.0 m/s => 3000 kW)",
            () => modelTests.CalculateActivePowerKw_ClampsToRatedPower_WhenWindSpeedExceedsRatedThreshold(15.0));
        RunTest("CalculateActivePowerKw_ClampsToRatedPower (20.0 m/s => 3000 kW)",
            () => modelTests.CalculateActivePowerKw_ClampsToRatedPower_WhenWindSpeedExceedsRatedThreshold(20.0));
        RunTest("CalculateActivePowerKw_ClampsToRatedPower (25.0 m/s => 3000 kW)",
            () => modelTests.CalculateActivePowerKw_ClampsToRatedPower_WhenWindSpeedExceedsRatedThreshold(25.0));

        RunTest("CalculateActivePowerKw_ScalesProportionally_WithCustomTurbineParameters",
            () => modelTests.CalculateActivePowerKw_ScalesProportionally_WithCustomTurbineParameters());

        RunTest("EnergyAccumulation_CalculatesKwh (5 m/s, 1h => 257.25 kWh)",
            () => modelTests.EnergyAccumulation_CalculatesKwhCorrectly_OverDiscreteTimeIntervals(5.0, 1.0, 257.25));
        RunTest("EnergyAccumulation_CalculatesKwh (5 m/s, 15m => 64.31 kWh)",
            () => modelTests.EnergyAccumulation_CalculatesKwhCorrectly_OverDiscreteTimeIntervals(5.0, 0.25, 64.3125));
        RunTest("EnergyAccumulation_CalculatesKwh (15 m/s, 2h => 6000.00 kWh)",
            () => modelTests.EnergyAccumulation_CalculatesKwhCorrectly_OverDiscreteTimeIntervals(15.0, 2.0, 6000.0));
        RunTest("EnergyAccumulation_CalculatesKwh (0 m/s, 5h => 0.00 kWh)",
            () => modelTests.EnergyAccumulation_CalculatesKwhCorrectly_OverDiscreteTimeIntervals(0.0, 5.0, 0.0));

        RunTest("SimulationDynamics_CalculatesRotorRpmAndPitchAngle (Normalbetrieb)",
            () => modelTests.SimulationDynamics_CalculatesRotorRpmAndPitchAngle_Accurately(8.0, 1053.696, false, 12.0, 0.0));
        RunTest("SimulationDynamics_CalculatesRotorRpmAndPitchAngle (Nennlast / Pitch)",
            () => modelTests.SimulationDynamics_CalculatesRotorRpmAndPitchAngle_Accurately(15.0, 3000.0, false, 22.5, 12.0));
        RunTest("SimulationDynamics_CalculatesRotorRpmAndPitchAngle (Fehler / Fahnenstellung)",
            () => modelTests.SimulationDynamics_CalculatesRotorRpmAndPitchAngle_Accurately(10.0, 0.0, true, 0.0, 90.0));

        // --- Kategorie 2: Zeit- & Zustandssteuerung des Masters (Client-Perspektive) ---
        Console.WriteLine("\n[2] Zeit- & Zustandssteuerung des Masters (Client-Perspektive & Protokoll):");
        RunTest("TimeStepMessage_Deserialization_ParsesUtcTimesAndDurationCorrectly",
            () => protocolTests.TimeStepMessage_Deserialization_ParsesUtcTimesAndDurationCorrectly());
        RunTest("ClientState_AdvancesLocalVirtualTime_OnTimeStepReceived",
            () => protocolTests.ClientState_AdvancesLocalVirtualTime_OnTimeStepReceived());
        RunTest("AcknowledgementMessage_ContainsExactSequenceAndVirtualTime_MatchingContract",
            () => protocolTests.AcknowledgementMessage_ContainsExactSequenceAndVirtualTime_MatchingContract());
        RunTest("PausedEnvironment_DoesNotAdvanceVirtualTime_AndRequiresNoAcknowledgement",
            () => protocolTests.PausedEnvironment_DoesNotAdvanceVirtualTime_AndRequiresNoAcknowledgement());

        RunTest("SingleStep_AdvancesVirtualTime (1 Sekunde)",
            () => protocolTests.SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep("00:00:01", 1));
        RunTest("SingleStep_AdvancesVirtualTime (10 Sekunden)",
            () => protocolTests.SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep("00:00:10", 10));
        RunTest("SingleStep_AdvancesVirtualTime (1 Minute)",
            () => protocolTests.SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep("00:01:00", 60));
        RunTest("SingleStep_AdvancesVirtualTime (15 Minuten)",
            () => protocolTests.SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep("00:15:00", 900));
        RunTest("SingleStep_AdvancesVirtualTime (1 Stunde)",
            () => protocolTests.SingleStep_AdvancesVirtualTime_ByConfiguredTimeStep("01:00:00", 3600));

        RunTest("VariableTimeStep_CalculatesEnergyIncrement (2000 kW, 15m => 500 kWh)",
            () => protocolTests.VariableTimeStep_CalculatesEnergyIncrement_BasedOnHoursElapsed(2000.0, 900, 500.0));
        RunTest("VariableTimeStep_CalculatesEnergyIncrement (3000 kW, 1h => 3000 kWh)",
            () => protocolTests.VariableTimeStep_CalculatesEnergyIncrement_BasedOnHoursElapsed(3000.0, 3600, 3000.0));
        RunTest("VariableTimeStep_CalculatesEnergyIncrement (1800 kW, 1m => 30 kWh)",
            () => protocolTests.VariableTimeStep_CalculatesEnergyIncrement_BasedOnHoursElapsed(1800.0, 60, 30.0));
        RunTest("VariableTimeStep_CalculatesEnergyIncrement (3000 kW, 1s => 0.8333 kWh)",
            () => protocolTests.VariableTimeStep_CalculatesEnergyIncrement_BasedOnHoursElapsed(3000.0, 1, 0.8333333333));

        RunTest("RegistrationMessage_FormatsPayload_AccordingToContract",
            () => protocolTests.RegistrationMessage_FormatsPayload_AccordingToContract());
        RunTest("OfflineFallback_AdvancesTimeLocally_WhenMasterDisconnectedAndRunning",
            () => protocolTests.OfflineFallback_AdvancesTimeLocally_WhenMasterDisconnectedAndRunning());

        // --- Abschluss & Zusammenfassung ---
        Console.WriteLine("\n=================================================================");
        if (failed == 0)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"  Ergebnis: Alle {passed}/{passed} WindTurbine Tests erfolgreich bestanden! 🎉");
            Console.ResetColor();
            Console.WriteLine("=================================================================");
            return 0;
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"  Ergebnis: {failed} von {passed + failed} Tests FEHLGESCHLAGEN! ❌");
            Console.ResetColor();
            Console.WriteLine("=================================================================");
            return 1;
        }
    }
}

