using System.Net;
using System.Net.Sockets;
using TeamShared;
using Xunit;

namespace TeamRabbitMQShared.Tests;

public class ModbusPortFallbackTests
{
    private static int GetFreeBasePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        // Ensure room for +10/+20 fallback ports below 65535
        return port > 65000 ? 45000 : port;
    }

    [Fact]
    public void Start_WhenRequestedPortIsOccupied_FallsBackByTenAndReportsFallback()
    {
        var basePort = GetFreeBasePort();
        using var blocker = new TcpListener(IPAddress.Loopback, basePort);
        blocker.Start();

        var modbus = new FieldDeviceModbusServer(basePort, 1);
        try
        {
            modbus.Start();

            Assert.Equal(basePort, modbus.RequestedPort);
            Assert.True(modbus.UsedFallbackPort);
            Assert.NotEqual(basePort, modbus.BoundPort);
            Assert.Equal(0, (modbus.BoundPort - basePort) % FieldDeviceModbusServer.DefaultFallbackPortStep);
            Assert.True(modbus.BoundPort >= basePort + FieldDeviceModbusServer.DefaultFallbackPortStep);
        }
        finally
        {
            try { modbus.Stop(); } catch { }
            blocker.Stop();
        }
    }

    [Fact]
    public void FindAvailablePort_WhenRequestedPortFree_ReturnsRequestedPort()
    {
        var basePort = GetFreeBasePort();
        var resolved = FieldDeviceModbusServer.FindAvailablePort(basePort);
        Assert.Equal(basePort, resolved);
    }
}
