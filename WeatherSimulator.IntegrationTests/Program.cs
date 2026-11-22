using System;
using System.Threading.Tasks;

namespace WeatherSimulator.IntegrationTests;

public static class Program
{
    public static async Task<int> Main()
    {
        Console.WriteLine("=================================================================");
        Console.WriteLine("    WeatherSimulator Integration Test Suite (Team Echo)          ");
        Console.WriteLine("=================================================================");

        var tests = new WeatherApiIntegrationTests();
        int passed = 0;
        int failed = 0;

        async Task RunTestAsync(string testName, Func<Task> testFunc)
        {
            Console.Write($"[TEST] {testName,-66} ... ");
            try
            {
                await testFunc().ConfigureAwait(false);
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

        Console.WriteLine("\n[1] Echte HTTP REST Kommunikation (Kestrel Server & HttpClient):");

        await RunTestAsync("HealthEndpoint_ReturnsStatusHealthy_AndRecordCount",
            () => tests.HealthEndpoint_ReturnsStatusHealthy_AndRecordCount());

        await RunTestAsync("GetWeather_ReturnsSummerNoonWeather_WithPlausiblePhysicalValues",
            () => tests.GetWeather_ReturnsSummerNoonWeather_WithPlausiblePhysicalValues());

        await RunTestAsync("GetWeather_ReturnsNegativeElevation_AtNight",
            () => tests.GetWeather_ReturnsNegativeElevation_AtNight());

        await RunTestAsync("GetWeather_ReturnsBadRequest (Latitude > 90)",
            () => tests.GetWeather_ReturnsBadRequest_OnInvalidCoordinatesOrTime("/api/weather?lat=95.0&lon=13.09&time=2026-06-15T12:00:00Z"));

        await RunTestAsync("GetWeather_ReturnsBadRequest (Longitude > 180)",
            () => tests.GetWeather_ReturnsBadRequest_OnInvalidCoordinatesOrTime("/api/weather?lat=47.77&lon=190.0&time=2026-06-15T12:00:00Z"));

        await RunTestAsync("GetWeather_ReturnsBadRequest (Ungültiges Zeitformat)",
            () => tests.GetWeather_ReturnsBadRequest_OnInvalidCoordinatesOrTime("/api/weather?lat=47.77&lon=13.09&time=ungueltiges-datum"));

        await RunTestAsync("GetWeather_ReturnsBadRequest (Fehlende Zeit)",
            () => tests.GetWeather_ReturnsBadRequest_OnInvalidCoordinatesOrTime("/api/weather?lat=47.77&lon=13.09"));

        await RunTestAsync("RegisterDevice_AndGetClients_PersistsDeviceRegistration_EndToEnd",
            () => tests.RegisterDevice_AndGetClients_PersistsDeviceRegistration_EndToEnd());

        Console.WriteLine("\n=================================================================");
        if (failed == 0)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"  Ergebnis: Alle {passed}/{passed} Integrationstests erfolgreich bestanden! 🎉");
            Console.ResetColor();
            Console.WriteLine("=================================================================");
            return 0;
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"  Ergebnis: {failed} von {passed + failed} Integrationstests FEHLGESCHLAGEN! ❌");
            Console.ResetColor();
            Console.WriteLine("=================================================================");
            return 1;
        }
    }
}
