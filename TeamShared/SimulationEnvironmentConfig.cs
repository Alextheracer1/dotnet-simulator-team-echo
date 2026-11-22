namespace TeamShared.Simulation;

/// <summary>
/// Liest Verbindungsparameter für den Simulations-Master aus Umgebungsvariablen oder übergebenen Konfigurationswerten.
/// Zentralisiert die Konfigurationslogik, die zuvor in jedem Simulator dupliziert war
/// (PV_Simulator, WindTurbine_Simulator, WeatherSimulator).
/// </summary>
public static class SimulationEnvironmentConfig
{
    /// <summary>
    /// Liest den TCP-Port des Simulations-Masters. Priorität: optionaler Konfigurationswert, dann
    /// Umgebungsvariable <c>SIMULATION_MASTER_PORT</c>, Fallback: <c>1510</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Wenn der Wert gesetzt ist, aber kein gültiger TCP-Port (1–65535) ist.
    /// </exception>
    public static int GetMasterPort(string? configuredPort = null)
    {
        var value = !string.IsNullOrWhiteSpace(configuredPort)
            ? configuredPort
            : Environment.GetEnvironmentVariable("SIMULATION_MASTER_PORT");

        if (string.IsNullOrWhiteSpace(value))
            return 1510;

        if (int.TryParse(value, out var port) && port is >= 1 and <= 65535)
            return port;

        throw new InvalidOperationException(
            "SIMULATION_MASTER_PORT muss einen TCP-Port von 1 bis 65535 enthalten.");
    }

    /// <summary>
    /// Liest den Hostnamen / die IP des Simulations-Masters. Priorität: optionaler Konfigurationswert, dann
    /// Umgebungsvariable <c>SIMULATION_MASTER_HOST</c>, Fallback: <c>"127.0.0.1"</c>.
    /// </summary>
    public static string GetMasterHost(string? configuredHost = null)
        => !string.IsNullOrWhiteSpace(configuredHost)
            ? configuredHost
            : Environment.GetEnvironmentVariable("SIMULATION_MASTER_HOST") ?? "127.0.0.1";
}
