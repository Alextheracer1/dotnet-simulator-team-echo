using System;
using System.Threading;
using System.Threading.Tasks;
using TeamConsoleShared;
using TeamShared.Simulation;

namespace Dual_Port_Charger
{
    class Program
    {
        static async Task Main(string[] args)
        {
            SimulationTheme.InitializeConsole();

            var timeStep = TimeSpan.FromMinutes(1);
            var logFilePath = SimulationLoggingConfig.ResolveCsvLogPath("dual-port-charger", "simulation.csv");
            var modbusPortText = Environment.GetEnvironmentVariable("CHARGER_MODBUS_PORT");
            var modbusPort = int.TryParse(modbusPortText, out var parsedModbusPort) && parsedModbusPort is >= 1 and <= 65535
                ? parsedModbusPort
                : 1502;

            var masterHost = SimulationEnvironmentConfig.GetMasterHost();
            var masterPort = SimulationEnvironmentConfig.GetMasterPort();
            using var cancellationTokenSource = new CancellationTokenSource();
            ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellationTokenSource.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;

            await using var simulationMaster = new TeamShared.SimulationMasterClient(masterHost, masterPort, "charger-1", "charger");
            var device = new Device();
            var simulator = new SimulatorEngine(device, timeStep, logFilePath, simulationMaster, modbusPort);
            var ui = new ConsoleUI(device, simulator);

            try
            {
                await simulator.StartAsync(ui.Render, cancellationTokenSource.Token);
            }
            finally
            {
                cancellationTokenSource.Cancel();
                Console.CancelKeyPress -= cancelHandler;
            }
        }
    }
}
