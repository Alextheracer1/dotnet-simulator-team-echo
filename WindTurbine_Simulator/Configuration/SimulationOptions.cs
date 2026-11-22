namespace WindTurbine_Simulator.Configuration;

public sealed class SimulationOptions
{
    public string DeviceId { get; init; } = "wind-1";
    public DateTimeOffset StartTime { get; init; } = DateTimeOffset.Now;
    public TimeSpan StepInterval { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan? Duration { get; init; } = null;
    public double SpeedMultiplier { get; init; } = 60;
    public double MinimumWindSpeedMps { get; init; } = 2.5;
    public double MaximumWindSpeedMps { get; init; } = 18.0;
    public double AirDensityKgPerM3 { get; init; } = 1.225;
    public double RotorAreaM2 { get; init; } = 8000.0;
    public double PowerCoefficient { get; init; } = 0.42;
    public double RatedPowerKw { get; init; } = 3000.0;
    public int ModbusPort { get; init; } = 1505; // Eigener Port für das Windrad (1505)
    public byte ModbusUnitId { get; init; } = 1;
    public double Latitude { get; init; } = 47.77;
    public double Longitude { get; init; } = 13.09;
}
