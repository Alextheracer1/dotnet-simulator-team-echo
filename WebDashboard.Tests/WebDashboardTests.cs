using System.Buffers.Binary;
using System.Text;
using TeamRabbitMQShared.Models;
using WebDashboard.Services;
using Xunit;

namespace WebDashboard.Tests;

public sealed class WebDashboardTests
{
    [Fact]
    public void TelemetryStore_DeduplicatesNativeAndGatewayPvMessages_AndPrefersNativeMetrics()
    {
        var store = new TelemetryStore();
        var t0 = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        var nativePv = new DeviceTelemetryMessage
        {
            DeviceId = "PV-FH-01",
            DeviceType = "pv",
            OperatingState = 2,
            ActivePowerWatts = 6400,
            CumulativeEnergyKwh = 18.5,
            ModbusPort = 1504
        };
        nativePv.SetMetric("Irradiance", 820);
        nativePv.SetMetric("Temperature", 21.5);
        nativePv.SetMetric("CloudCover", 15);
        nativePv.SetMetric("PowerLimitKw", 7.0);

        var gatewayPv = new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            OperatingState = 2,
            ActivePowerWatts = 6350,
            CumulativeEnergyKwh = 18.4,
            ModbusPort = 1504
        };
        gatewayPv.SetMetric("Irradiance", 800);

        store.IngestTelemetry(nativePv, t0);
        store.IngestTelemetry(gatewayPv, t0.AddSeconds(1));

        var snapshot = store.BuildSnapshot(t0.AddSeconds(2));
        var pvDevices = snapshot.Devices.Where(d => d.DeviceType == "pv").ToList();

        Assert.Single(pvDevices);
        var pv = pvDevices[0];
        Assert.Equal("PV-FH-01", pv.DeviceId);
        Assert.Equal(6.4, pv.ActivePowerKw);
        Assert.Equal(7.0, pv.Metrics["PowerLimitKw"]);
        Assert.Contains("native", pv.ActiveSources);
        Assert.Contains("gateway", pv.ActiveSources);
    }

    [Fact]
    public void TelemetryStore_ComputesAccurateEnergyBalance()
    {
        var store = new TelemetryStore();
        var t0 = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

        store.IngestTelemetry(new DeviceTelemetryMessage
        {
            DeviceId = "PV-FH-01",
            DeviceType = "pv",
            OperatingState = 2,
            ActivePowerWatts = 8000,
            CumulativeEnergyKwh = 25
        }, t0);

        store.IngestTelemetry(new DeviceTelemetryMessage
        {
            DeviceId = "wind-1",
            DeviceType = "wind",
            OperatingState = 2,
            ActivePowerWatts = 120000,
            CumulativeEnergyKwh = 400
        }, t0);

        store.IngestTelemetry(new DeviceTelemetryMessage
        {
            DeviceId = "charger-1",
            DeviceType = "charger",
            OperatingState = 2,
            ActivePowerWatts = 90000,
            CumulativeEnergyKwh = 150
        }, t0);

        var battery = new DeviceTelemetryMessage
        {
            DeviceId = "battery-1",
            DeviceType = "battery",
            OperatingState = 2,
            ActivePowerWatts = 20000, // +20 kW charging (load)
            CumulativeEnergyKwh = 80
        };
        battery.SetMetric("BatterySOC", 62.5);
        battery.SetMetric("SetpointKW", 20);
        store.IngestTelemetry(battery, t0);

        var snap = store.BuildSnapshot(t0.AddSeconds(1));

        Assert.Equal(8.0, snap.EnergyBalance.PvPowerKw);
        Assert.Equal(120.0, snap.EnergyBalance.WindPowerKw);
        Assert.Equal(128.0, snap.EnergyBalance.TotalGenerationKw);
        Assert.Equal(90.0, snap.EnergyBalance.ChargerLoadKw);
        Assert.Equal(20.0, snap.EnergyBalance.BatteryPowerKw);
        Assert.Equal(18.0, snap.EnergyBalance.NetGridBalanceKw);
        Assert.Equal(62.5, snap.EnergyBalance.BatterySocPercent);
    }

    [Fact]
    public void DockerContainerService_FiltersOnlyEnergyTwinContainers_AndProtectsSelf()
    {
        var energyTwin = new DockerContainerService.RawDockerContainer(
            Id: "abcdef1234567890",
            Name: "energy-twin-battery",
            Image: "battery:latest",
            State: "running",
            Status: "Up 4 minutes",
            CreatedUnix: 1700000000,
            Labels: new Dictionary<string, string>
            {
                ["com.docker.compose.project"] = "dotnet-simulator-team-echo",
                ["com.docker.compose.service"] = "battery"
            },
            Ports: ["1503→1503/tcp"]);

        var unrelated = new DockerContainerService.RawDockerContainer(
            Id: "9999999999999999",
            Name: "my-postgres-db",
            Image: "postgres:16",
            State: "running",
            Status: "Up 2 days",
            CreatedUnix: 1700000000,
            Labels: new Dictionary<string, string>
            {
                ["com.docker.compose.project"] = "other-project",
                ["com.docker.compose.service"] = "db"
            },
            Ports: ["5432→5432/tcp"]);

        var dashboardSelf = new DockerContainerService.RawDockerContainer(
            Id: "1122334455667788",
            Name: "energy-twin-web-dashboard",
            Image: "web-dashboard:latest",
            State: "running",
            Status: "Up 1 minute",
            CreatedUnix: 1700000000,
            Labels: new Dictionary<string, string>
            {
                ["com.docker.compose.project"] = "dotnet-simulator-team-echo",
                ["com.docker.compose.service"] = "web-dashboard"
            },
            Ports: ["8080→8080/tcp"]);

        Assert.True(DockerContainerService.IsEnergyTwinContainer(energyTwin, "dotnet-simulator-team-echo"));
        Assert.False(DockerContainerService.IsEnergyTwinContainer(unrelated, "dotnet-simulator-team-echo"));
        Assert.True(DockerContainerService.IsEnergyTwinContainer(dashboardSelf, "dotnet-simulator-team-echo"));

        var mappedSelf = DockerContainerService.MapToContainerInfo(dashboardSelf, "112233445566");
        Assert.True(mappedSelf.IsSelf);
        Assert.True(mappedSelf.IsProtected);
        Assert.Equal("core", mappedSelf.Category);

        var mappedBattery = DockerContainerService.MapToContainerInfo(energyTwin, "112233445566");
        Assert.False(mappedBattery.IsSelf);
        Assert.False(mappedBattery.IsProtected);
        Assert.Equal("Battery Storage", mappedBattery.DisplayName);
    }

    [Fact]
    public void DockerContainerService_DemultiplexesLogsAndStripsAnsiCodes()
    {
        var line1 = Encoding.UTF8.GetBytes("\x1B[32m[INFO]\x1B[0m Simulator started\n");
        var line2 = Encoding.UTF8.GetBytes("\x1B[31m[ERR]\x1B[0m Broker reconnecting\n");

        var frame = new byte[8 + line1.Length + 8 + line2.Length];
        frame[0] = 1; // stdout
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4, 4), (uint)line1.Length);
        line1.CopyTo(frame, 8);

        var offset = 8 + line1.Length;
        frame[offset] = 2; // stderr
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset + 4, 4), (uint)line2.Length);
        line2.CopyTo(frame, offset + 8);

        var demuxed = DockerContainerService.DemultiplexDockerLogs(frame);
        var clean = DockerContainerService.StripAnsiCodes(demuxed);

        Assert.Equal("[INFO] Simulator started\n[ERR] Broker reconnecting\n", clean);
        Assert.DoesNotContain("\x1B", clean, StringComparison.Ordinal);
    }
}
