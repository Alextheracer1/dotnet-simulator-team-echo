using System.IO;
using TeamShared.Simulation;
using Xunit;

namespace TeamRabbitMQShared.Tests;

public class SimulationLoggingConfigTests
{
    [Fact]
    public void ResolveCsvLogPath_DisabledByDefault_ReturnsNull()
    {
        var path = SimulationLoggingConfig.ResolveCsvLogPath("battery", "battery-run.csv", null, null);
        Assert.Null(path);
    }

    [Fact]
    public void ResolveCsvLogPath_EnabledViaFlag_UsesUnifiedLogsDirectory()
    {
        var path = SimulationLoggingConfig.ResolveCsvLogPath("dual-port-charger", "simulation.csv", "true", null);
        Assert.Equal(Path.Combine("logs", "dual-port-charger", "simulation.csv"), path);
    }

    [Fact]
    public void ResolveCsvLogPath_CustomLogDir_EnablesAndUsesCustomBaseDirectory()
    {
        var path = SimulationLoggingConfig.ResolveCsvLogPath("pv-simulator", "pv-1.csv", null, "/tmp/custom-logs");
        Assert.Equal(Path.Combine("/tmp/custom-logs", "pv-simulator", "pv-1.csv"), path);
    }

    [Fact]
    public void ResolveCsvLogPath_ExplicitFalseOverridesCustomLogDir()
    {
        var path = SimulationLoggingConfig.ResolveCsvLogPath("windturbine-simulator", "wind-1.csv", "false", "/tmp/custom-logs");
        Assert.Null(path);
    }
}
