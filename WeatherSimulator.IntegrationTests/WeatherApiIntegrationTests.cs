using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using TeamShared.Weather;
using WeatherSimulator.Models;
using Xunit;

namespace WeatherSimulator.IntegrationTests;

/// <summary>
/// Automatisierte xUnit-Integrationstests für die REST-Kommunikationsschnittstelle des WeatherSimulators.
/// Führt echte HTTP-Netzwerkaufrufe über Kestrel (TCP-Loopback) aus und verifiziert fachliche Berechnungen.
/// </summary>
public class WeatherApiIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task HealthEndpoint_ReturnsStatusHealthy_AndRecordCount()
    {
        // Arrange: Echter Kestrel-Server wird auf dynamischem Port gestartet
        await using var server = new WeatherServerFixture();
        await server.StartAsync();

        // Act: Echter HTTP GET Request
        var response = await server.Client.GetAsync("/api/weather/health");

        // Assert: Status 200 OK und fachliche Integrität der geladenen Wetterdatenbank
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("Healthy", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("records").GetInt32() > 8000, "Das Dataset muss mind. 8000 Salzburger Stunden-Wetterdatensätze enthalten.");
        Assert.Equal(1, root.GetProperty("locations").GetInt32());
    }

    [Fact]
    public async Task GetWeather_ReturnsSummerNoonWeather_WithPlausiblePhysicalValues()
    {
        // Arrange: Salzburger Koordinaten am 15. Juni 2026 um 12:00 Uhr UTC (14:00 Uhr MESZ / Sonnenhöchststand)
        await using var server = new WeatherServerFixture();
        await server.StartAsync();

        // Act: Echter API-Call mit Geokoordinaten und Zeitstempel
        var response = await server.Client.GetAsync("/api/weather?lat=47.77&lon=13.09&time=2026-06-15T12:00:00Z");

        // Assert: HTTP 200 und fachlich begründete physikalische Erwartungen
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var weather = await response.Content.ReadFromJsonAsync<WeatherResponse>(JsonOptions);
        Assert.NotNull(weather);

        // 1. Koordinaten der Wetterstation Salzburg (Flughafen/Stadt: 47.77° / 13.09°)
        Assert.Equal(47.8, weather.Latitude, 1);
        Assert.Equal(13.09, weather.Longitude, 2);

        // 2. Sommermittag: Plausible Außentemperatur zwischen 10°C und 38°C
        Assert.InRange(weather.TemperatureC, 10.0, 38.0);

        // 3. Sonnenstand: Im Juni um 12 UTC steht die Sonne in Salzburg hoch (> 45° Elevation) und im Süden (Azimut 160°–220°)
        Assert.True(weather.Elevation > 45.0, $"Sonnenhöhe muss am Sommermittag > 45° sein (Ist: {weather.Elevation}°).");
        Assert.InRange(weather.Azimuth, 160.0, 220.0);

        // 4. Bewölkung und Windgeschwindigkeit im physikalischen Bereich
        Assert.InRange(weather.CloudCoverPercent, 0.0, 100.0);
        Assert.True(weather.WindSpeedMps >= 0.0);
    }

    [Fact]
    public async Task GetWeather_ReturnsNegativeElevation_AtNight()
    {
        // Arrange: Sommermitternacht (00:00 Uhr UTC)
        await using var server = new WeatherServerFixture();
        await server.StartAsync();

        // Act
        var response = await server.Client.GetAsync("/api/weather?lat=47.77&lon=13.09&time=2026-06-15T00:00:00Z");

        // Assert: Bei Nacht steht die Sonne unter dem Horizont (Elevation < 0°)
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var weather = await response.Content.ReadFromJsonAsync<WeatherResponse>(JsonOptions);
        Assert.NotNull(weather);

        Assert.True(weather.Elevation < 0.0, $"Um Mitternacht muss die Sonnen-Elevation negativ sein (unter Horizont, Ist: {weather.Elevation}°).");
        Assert.InRange(weather.Azimuth, 0.0, 360.0);
    }

    [Theory]
    // Validierung fehlerhafter Anfragen
    [InlineData("/api/weather?lat=95.0&lon=13.09&time=2026-06-15T12:00:00Z")]   // Latitude > 90
    [InlineData("/api/weather?lat=-95.0&lon=13.09&time=2026-06-15T12:00:00Z")]  // Latitude < -90
    [InlineData("/api/weather?lat=47.77&lon=190.0&time=2026-06-15T12:00:00Z")]  // Longitude > 180
    [InlineData("/api/weather?lat=47.77&lon=13.09&time=ungueltiges-datum")]     // Ungültige ISO-Zeit
    [InlineData("/api/weather?lat=47.77&lon=13.09")]                             // Fehlender Zeit-Parameter
    public async Task GetWeather_ReturnsBadRequest_OnInvalidCoordinatesOrTime(string requestUri)
    {
        // Arrange
        await using var server = new WeatherServerFixture();
        await server.StartAsync();

        // Act
        var response = await server.Client.GetAsync(requestUri);

        // Assert: API weist fehlerhafte Parameter deterministisch mit HTTP 400 Bad Request ab
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RegisterDevice_AndGetClients_PersistsDeviceRegistration_EndToEnd()
    {
        // Arrange: Start des Servers
        await using var server = new WeatherServerFixture();
        await server.StartAsync();

        var registration = new DeviceWeatherRegistration
        {
            DeviceId = "pv-integration-test-01",
            DeviceType = "pv",
            CallbackUrl = "http://127.0.0.1:6005/api/weather/callback",
            Latitude = 47.77,
            Longitude = 13.09
        };

        // Act 1: POST /api/weather/register (Feldgerät registriert sich für Wetter-Push)
        var registerResponse = await server.Client.PostAsJsonAsync("/api/weather/register", registration);

        // Assert 1: Registrierung erfolgreich bestätigt
        Assert.Equal(HttpStatusCode.OK, registerResponse.StatusCode);

        // Act 2: GET /api/weather/clients (Abruf aller registrierten Feldgeräte)
        var clientsResponse = await server.Client.GetAsync("/api/weather/clients");

        // Assert 2: Das registrierte Feldgerät ist serverseitig in der Registry persistent gespeichert
        Assert.Equal(HttpStatusCode.OK, clientsResponse.StatusCode);
        var clients = await clientsResponse.Content.ReadFromJsonAsync<List<DeviceWeatherRegistration>>(JsonOptions);
        Assert.NotNull(clients);
        Assert.Contains(clients, c => c.DeviceId == "pv-integration-test-01" &&
                                      c.DeviceType == "pv" &&
                                      c.CallbackUrl == "http://127.0.0.1:6005/api/weather/callback");
    }
}
