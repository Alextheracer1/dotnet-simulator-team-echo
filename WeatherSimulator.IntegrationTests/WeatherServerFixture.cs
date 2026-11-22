using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TeamShared.Weather;
using WeatherSimulator.Models;
using WeatherSimulator.Services;

namespace WeatherSimulator.IntegrationTests;

/// <summary>
/// Startet eine echte, lauffähige Kestrel-HTTP-Serverinstanz des WeatherSimulators auf einem dynamischen Port.
/// Stellt eine saubere Ausgangssituation (Test-Isolation) sicher und räumt alle Sockets/Ressourcen via IAsyncDisposable auf.
/// </summary>
public sealed class WeatherServerFixture : IAsyncDisposable
{
    private WebApplication? _app;
    private HttpClient? _client;

    public int Port { get; private set; }
    public string BaseUrl { get; private set; } = string.Empty;
    public HttpClient Client => _client ?? throw new InvalidOperationException("Server wurde noch nicht gestartet.");

    public async Task StartAsync()
    {
        Port = GetFreePort();
        BaseUrl = $"http://127.0.0.1:{Port}";

        var csvPath = ResolveCsvPath();
        if (string.IsNullOrWhiteSpace(csvPath) || !File.Exists(csvPath))
        {
            throw new FileNotFoundException($"Die Wetter-CSV-Datei konnte für den Integrationstest nicht gefunden werden. Pfad: '{csvPath}'");
        }

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders(); // Keine störenden Server-Logs in der Testkonsole
        builder.WebHost.UseUrls(BaseUrl);

        // Reale Services des WeatherSimulators registrieren
        builder.Services.AddHttpClient("WeatherPusher");
        builder.Services.AddSingleton<IWeatherActivityLogger, WeatherActivityLogger>();
        var clientRegistry = new WeatherClientRegistry();
        builder.Services.AddSingleton<IWeatherClientRegistry>(clientRegistry);
        builder.Services.AddSingleton<IWeatherSnapshotPusher, WeatherSnapshotPusher>();
        builder.Services.AddSingleton<ISolarPositionCalculator, SolarPositionCalculator>();
        builder.Services.AddSingleton<IWeatherCsvParser, WeatherCsvParser>();
        builder.Services.AddSingleton<WeatherSimulationClock>();

        // Reale CSV einlesen
        var csvParser = new WeatherCsvParser();
        var dataset = csvParser.Parse(csvPath);
        builder.Services.AddSingleton(dataset);
        builder.Services.AddSingleton<IWeatherService, WeatherService>();

        _app = builder.Build();

        // 1. Root-Info
        _app.MapGet("/", () => Results.Ok(new
        {
            service = "WeatherSimulator - Digital Twin Weather Provider",
            status = "Running",
            locationsCount = dataset.SeriesByLocation.Count,
            totalRecords = dataset.TotalRecords
        }));

        // 2. Health-Check
        _app.MapGet("/api/weather/health", () => Results.Ok(new
        {
            status = "Healthy",
            records = dataset.TotalRecords,
            locations = dataset.SeriesByLocation.Count,
            serverTime = DateTimeOffset.UtcNow
        }));

        // 3. Haupt-Wetterendpunkt
        _app.MapGet("/api/weather", (
            [FromQuery] double? lat,
            [FromQuery] double? lon,
            [FromQuery] string? time,
            IWeatherService weatherService,
            IWeatherActivityLogger activityLogger) =>
        {
            if (!lat.HasValue || !lon.HasValue || string.IsNullOrWhiteSpace(time))
            {
                return Results.BadRequest(new { error = "Fehlende Parameter. Bitte 'lat', 'lon' und 'time' übergeben." });
            }

            if (lat.Value is < -90.0 or > 90.0)
            {
                return Results.BadRequest(new { error = "Ungültige Latitude. Wert muss zwischen -90 und 90 liegen." });
            }

            if (lon.Value is < -180.0 or > 180.0)
            {
                return Results.BadRequest(new { error = "Ungültige Longitude. Wert muss zwischen -180 und 180 liegen." });
            }

            if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime) &&
                !DateTimeOffset.TryParse(time, out parsedTime))
            {
                return Results.BadRequest(new { error = $"Ungültiges Zeitformat '{time}'." });
            }

            var result = weatherService.GetWeather(lat.Value, lon.Value, parsedTime);
            activityLogger.IncrementGetRequests();
            return Results.Ok(result);
        });

        // 4. Registrierung für Feldgeräte
        _app.MapPost("/api/weather/register", (
            DeviceWeatherRegistration registration,
            IWeatherClientRegistry registry,
            IWeatherActivityLogger activityLogger) =>
        {
            if (string.IsNullOrWhiteSpace(registration.DeviceId) || string.IsNullOrWhiteSpace(registration.CallbackUrl))
            {
                return Results.BadRequest(new { error = "DeviceId und CallbackUrl sind Pflichtfelder." });
            }

            registry.Register(registration);
            return Results.Ok(new
            {
                status = "Registered",
                deviceId = registration.DeviceId,
                deviceType = registration.DeviceType,
                callbackUrl = registration.CallbackUrl
            });
        });

        // 5. Registrierte Clients abfragen
        _app.MapGet("/api/weather/clients", (IWeatherClientRegistry registry) => Results.Ok(registry.GetAll()));

        // Server starten
        await _app.StartAsync().ConfigureAwait(false);

        // HTTP Client mit klarem Timeout (5s) und BaseAddress konfigurieren
        _client = new HttpClient
        {
            BaseAddress = new Uri(BaseUrl),
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;

        if (_app != null)
        {
            try
            {
                await _app.StopAsync().ConfigureAwait(false);
                await _app.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignorieren beim Aufräumen
            }
            _app = null;
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? ResolveCsvPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Data", "wetterdaten_salzburg.csv"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "WeatherSimulator", "Data", "wetterdaten_salzburg.csv"),
            Path.Combine(Directory.GetCurrentDirectory(), "WeatherSimulator", "Data", "wetterdaten_salzburg.csv"),
            Path.Combine(Directory.GetCurrentDirectory(), "Data", "wetterdaten_salzburg.csv"),
            "WeatherSimulator/Data/wetterdaten_salzburg.csv"
        };

        foreach (var candidate in candidates)
        {
            try
            {
                var fullPath = Path.GetFullPath(candidate);
                if (File.Exists(fullPath))
                    return fullPath;
            }
            catch { }
        }

        return null;
    }
}

