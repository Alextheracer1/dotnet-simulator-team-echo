using Battery.Battery;
using Battery.Simulation;
using TeamConsoleShared;
using TeamShared.Simulation;

namespace Battery
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            SimulationTheme.InitializeConsole();

            var options = new SimulationOptions
            {
                CapacityKWh = BatteryModel.HardwareMaximumCapacityKWh,
                MaximumChargePowerKW = BatteryModel.HardwareMaximumChargePowerKW,
                MaximumDischargePowerKW = BatteryModel.HardwareMaximumDischargePowerKW,
                InitialStateOfChargePercent = 0,
                StartTime = DateTime.Today,
                Duration = SimulationOptions.DefaultDuration,
                CsvPath = SimulationLoggingConfig.ResolveCsvLogPath("battery", "battery-run.csv"),
                ModbusPort = GetPortFromEnvironment("BATTERY_MODBUS_PORT", SimulationOptions.DefaultModbusPort),
                AutoStart = string.Equals(Environment.GetEnvironmentVariable("BATTERY_AUTO_START"), "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase)
            };

            using var cancellationTokenSource = new CancellationTokenSource();
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellationTokenSource.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;

            try
            {
                // The BatterySimulator runs the connection retry loop in the background. This allows its
                // dashboard and local fallback clock to remain active while the master is unavailable.
                var masterHost = SimulationEnvironmentConfig.GetMasterHost();
                var masterPort = SimulationEnvironmentConfig.GetMasterPort();
                await using var simulationMaster = new SimulationMasterClient(masterHost, masterPort);
                await new BatterySimulator(options, simulationMaster).RunAsync(cancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Simulation cancelled.");
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }

        private static int GetPortFromEnvironment(string variableName, int defaultPort)
        {
            var value = Environment.GetEnvironmentVariable(variableName);
            if (string.IsNullOrWhiteSpace(value))
                return defaultPort;

            if (int.TryParse(value, out var port) && port is >= 1 and <= 65535)
                return port;

            throw new InvalidOperationException($"Environment variable {variableName} must contain a TCP port from 1 through 65535.");
        }
    }
}
