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

    [Fact]
    public void DockerContainerService_FindBestImageForService_ResolvesPreferredAndComposeTags()
    {
        var viewerEntry = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "rabbitmq-viewer");
        var diagnoseEntry = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "modbus-diagnose-client");

        var images = new List<DockerContainerService.RawDockerImage>
        {
            new("sha256:111", ["energy-twin-rabbitmq-viewer:latest"], new Dictionary<string, string>()),
            new("sha256:222", ["dotnet-simulator-team-echo-modbus-diagnose-client:latest"], new Dictionary<string, string>()),
            new("sha256:333", ["postgres:16"], new Dictionary<string, string>())
        };

        Assert.Equal(
            "energy-twin-rabbitmq-viewer:latest",
            DockerContainerService.FindBestImageForService(images, viewerEntry, "dotnet-simulator-team-echo"));

        Assert.Equal(
            "dotnet-simulator-team-echo-modbus-diagnose-client:latest",
            DockerContainerService.FindBestImageForService(images, diagnoseEntry, "dotnet-simulator-team-echo"));

        // Unrelated image list returns null
        var unrelated = new List<DockerContainerService.RawDockerImage>
        {
            new("sha256:333", ["postgres:16"], new Dictionary<string, string>())
        };
        Assert.Null(DockerContainerService.FindBestImageForService(unrelated, viewerEntry, "dotnet-simulator-team-echo"));
    }

    [Fact]
    public void DockerContainerService_BuildToolContainerCreatePayload_SetsTtyEnvLabelsAndNetwork()
    {
        var viewerEntry = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "rabbitmq-viewer");
        var diagnoseEntry = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "modbus-diagnose-client");

        var viewerPayload = DockerContainerService.BuildToolContainerCreatePayload(
            viewerEntry,
            "energy-twin-rabbitmq-viewer:latest",
            composeProject: "dotnet-simulator-team-echo",
            networkName: "dotnet-simulator-team-echo_default",
            rabbitHost: "rabbitmq",
            rabbitPort: "5672",
            rabbitUser: "echo",
            rabbitPass: "secret");

        Assert.Equal("energy-twin-rabbitmq-viewer:latest", viewerPayload["Image"]?.GetValue<string>());
        Assert.True(viewerPayload["Tty"]?.GetValue<bool>());
        Assert.True(viewerPayload["OpenStdin"]?.GetValue<bool>());
        Assert.False(viewerPayload["StdinOnce"]?.GetValue<bool>());

        var viewerEnv = viewerPayload["Env"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("TERM=xterm-256color", viewerEnv);
        Assert.Contains("RABBITMQ_HOST=rabbitmq", viewerEnv);
        Assert.Contains("RABBITMQ_USER=echo", viewerEnv);
        Assert.Contains("RABBITMQ_PASS=secret", viewerEnv);

        Assert.Equal("rabbitmq-viewer", viewerPayload["Labels"]?["com.docker.compose.service"]?.GetValue<string>());
        Assert.Equal("dotnet-simulator-team-echo", viewerPayload["Labels"]?["com.docker.compose.project"]?.GetValue<string>());
        Assert.Equal("dotnet-simulator-team-echo_default", viewerPayload["HostConfig"]?["NetworkMode"]?.GetValue<string>());

        var diagnosePayload = DockerContainerService.BuildToolContainerCreatePayload(
            diagnoseEntry,
            "energy-twin-modbus-diagnose:latest",
            composeProject: "dotnet-simulator-team-echo",
            networkName: "dotnet-simulator-team-echo_default");

        var extraHosts = diagnosePayload["HostConfig"]?["ExtraHosts"]?.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.NotNull(extraHosts);
        Assert.Contains("host.docker.internal:host-gateway", extraHosts!);
    }

    [Fact]
    public void DockerTerminalService_TryParseHttpUpgradeHeader_ExtractsStatusAndPreservesLeftoverPayload()
    {
        var raw = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 UPGRADED\r\n" +
            "Content-Type: application/vnd.docker.raw-stream\r\n" +
            "Connection: Upgrade\r\n" +
            "Upgrade: tcp\r\n" +
            "\r\n" +
            "Ziel-Host [127.0.0.1]: ");

        var ok = DockerTerminalService.TryParseHttpUpgradeHeader(raw, out var endOffset, out var statusCode, out var statusLine);

        Assert.True(ok);
        Assert.Equal(101, statusCode);
        Assert.Equal("HTTP/1.1 101 UPGRADED", statusLine);
        var leftover = Encoding.UTF8.GetString(raw.AsSpan(endOffset));
        Assert.Equal("Ziel-Host [127.0.0.1]: ", leftover);
    }

    [Fact]
    public void DockerTerminalService_DockerStreamDemuxer_HandlesSplitFramesAndNormalizesNewlines()
    {
        var msg1 = Encoding.UTF8.GetBytes("Line 1\n");
        var msg2 = Encoding.UTF8.GetBytes("Line 2\r\nLine 3\n");

        var frame = new byte[8 + msg1.Length + 8 + msg2.Length];
        frame[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4, 4), (uint)msg1.Length);
        msg1.CopyTo(frame, 8);

        var offset = 8 + msg1.Length;
        frame[offset] = 2;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset + 4, 4), (uint)msg2.Length);
        msg2.CopyTo(frame, offset + 8);

        // Feed in small fragmented chunks to simulate socket fragmentation
        var demuxer = new DockerTerminalService.DockerStreamDemuxer();
        using var combined = new MemoryStream();
        for (var i = 0; i < frame.Length; i += 5)
        {
            var len = Math.Min(5, frame.Length - i);
            var outBytes = demuxer.Feed(frame.AsSpan(i, len));
            if (outBytes.Length > 0)
                combined.Write(outBytes);
        }

        var normalized = DockerTerminalService.NormalizeBareNewlinesForTerminal(combined.ToArray());
        Assert.Equal("Line 1\r\nLine 2\r\nLine 3\r\n", Encoding.UTF8.GetString(normalized));
    }

    [Fact]
    public void DockerContainerService_CatalogIncludesInfluxDbAndPersistenceWorker_WithSafeStartupStopOrder()
    {
        var influx = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "influxdb");
        var worker = DockerContainerService.StackCatalog.Single(e => e.ServiceName == "telemetry-persistence-worker");

        Assert.Equal("energy-twin-influxdb", influx.ExpectedContainerName);
        Assert.Equal("core", influx.Category);
        Assert.Equal("Infrastructure", influx.RoleGroup);

        Assert.Equal("energy-twin-persistence-worker", worker.ExpectedContainerName);
        Assert.Equal("core", worker.Category);
        Assert.Equal("Persistence", worker.RoleGroup);

        var startup = DockerContainerService.OrderedStartupServices.ToList();
        Assert.Contains("influxdb", startup);
        Assert.Contains("telemetry-persistence-worker", startup);
        Assert.True(startup.IndexOf("influxdb") < startup.IndexOf("telemetry-persistence-worker"));

        var stopSims = DockerContainerService.OrderedStopSimulatorServices.ToList();
        Assert.Contains("telemetry-persistence-worker", stopSims);
        Assert.DoesNotContain("influxdb", stopSims);
        Assert.DoesNotContain("rabbitmq", stopSims);
    }

    [Fact]
    public void TelemetryStore_TracksSequenceNumberQualityStatusAndInfluxHealth()
    {
        var store = new TelemetryStore();
        var t0 = new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);

        store.UpdateInfluxHealth(new WebDashboard.Models.InfluxHealthInfo(
            IsReachable: true,
            Status: "Healthy",
            Version: "2.9.1",
            Bucket: "sensordata",
            Organization: "dotnet",
            PublicUrl: "http://localhost:8086"));

        store.IngestTelemetry(new DeviceTelemetryMessage
        {
            DeviceId = "pv-1",
            DeviceType = "pv",
            OperatingState = 2,
            ActivePowerWatts = 4500,
            SequenceNumber = 42,
            QualityStatus = "T_UNCERT"
        }, t0);

        store.IngestTelemetry(new DeviceTelemetryMessage
        {
            DeviceId = "battery-1",
            DeviceType = "battery",
            OperatingState = 3,
            ErrorCode = 101,
            ActivePowerWatts = 0,
            SequenceNumber = 7,
            QualityStatus = string.Empty
        }, t0);

        var snap = store.BuildSnapshot(t0.AddSeconds(1));

        Assert.True(snap.Connections.InfluxDbReachable);
        Assert.Equal("Healthy", snap.Connections.InfluxDbStatus);
        Assert.Equal("sensordata", snap.Connections.InfluxDbBucket);
        Assert.Equal("http://localhost:8086", snap.Connections.InfluxDbPublicUrl);

        var pv = snap.Devices.Single(d => d.DeviceType == "pv");
        Assert.Equal(42, pv.SequenceNumber);
        Assert.Equal("T_UNCERT", pv.QualityStatus);

        var battery = snap.Devices.Single(d => d.DeviceType == "battery");
        Assert.Equal(7, battery.SequenceNumber);
        Assert.Equal("ERR", battery.QualityStatus);
    }

    [Fact]
    public void InfluxDbQueryService_ParseRunsFromCsv_AggregatesMultiTableCountsAndVirtualRange()
    {
        const string csv = """
            #group,false,false,true,true,true,false
            #datatype,string,long,string,string,string,long
            #default,counts,,,,,
            ,result,table,device_id,device_type,run_id,_value
            ,counts,0,pv-1,pv,run-older,12
            ,counts,1,battery-1,battery,run-older,8
            ,counts,2,pv-1,pv,lb05-e2e-proof,30
            ,counts,3,wind-1,wind,lb05-e2e-proof,30

            #group,false,false,false,true,true,true
            #datatype,string,long,dateTime:RFC3339,string,string,string
            #default,firsts,,,,,
            ,result,table,_time,device_id,device_type,run_id
            ,firsts,0,2025-07-15T08:00:00Z,pv-1,pv,run-older
            ,firsts,1,2025-07-16T06:00:00Z,pv-1,pv,lb05-e2e-proof

            #group,false,false,false,true,true,true
            #datatype,string,long,dateTime:RFC3339,string,string,string
            #default,lasts,,,,,
            ,result,table,_time,device_id,device_type,run_id
            ,lasts,0,2025-07-15T12:00:00Z,pv-1,pv,run-older
            ,lasts,1,2025-07-16T14:00:00Z,wind-1,wind,lb05-e2e-proof
            """;

        var runs = InfluxDbQueryService.ParseRunsFromCsv(csv);

        Assert.Equal(2, runs.Count);
        Assert.Equal("lb05-e2e-proof", runs[0].RunId);
        Assert.Equal(60, runs[0].PointCount);
        Assert.Equal(2, runs[0].DeviceCount);
        Assert.Equal(new DateTimeOffset(2025, 7, 16, 6, 0, 0, TimeSpan.Zero), runs[0].FirstVirtualTime);
        Assert.Equal(new DateTimeOffset(2025, 7, 16, 14, 0, 0, TimeSpan.Zero), runs[0].LastVirtualTime);
        Assert.Contains("pv", runs[0].DeviceTypes);
        Assert.Contains("wind", runs[0].DeviceTypes);

        Assert.Equal("run-older", runs[1].RunId);
        Assert.Equal(20, runs[1].PointCount);
    }

    [Fact]
    public void InfluxDbQueryService_ParseRunDetailFromCsv_ComputesDeviceStatsAndGridBalanceSeries()
    {
        const string csv = """
            #group,false,false,false,true,true,false,false,false,false
            #datatype,string,long,dateTime:RFC3339,string,string,double,double,string,long
            #default,_result,,,,,,,,
            ,result,table,_time,device_id,device_type,active_power_w,cumulative_energy_kwh,quality_status,sequence_number
            ,,0,2025-07-15T10:00:00Z,pv-1,pv,6000,10.5,GOOD,1
            ,,0,2025-07-15T11:00:00Z,pv-1,pv,8000,18.5,T_UNCERT,2
            ,,1,2025-07-15T10:00:00Z,charger-1,charger,-5000,5.0,GOOD,1
            ,,1,2025-07-15T11:00:00Z,charger-1,charger,-4000,9.0,GOOD,2
            ,,2,2025-07-15T11:00:00Z,battery-1,battery,1000,2.5,GOOD,2
            """;

        var detail = InfluxDbQueryService.ParseRunDetailFromCsv(csv, "lb05-proof", "sensordata");

        Assert.True(detail.Available);
        Assert.Equal(5, detail.TotalPoints);
        Assert.Equal(3, detail.Devices.Count);
        Assert.Equal(2, detail.Series.Count);

        var pv = detail.Devices.Single(d => d.DeviceId == "pv-1");
        Assert.Equal(2, pv.PointCount);
        Assert.Equal(7.0, pv.AvgPowerKw);
        Assert.Equal(6.0, pv.MinPowerKw);
        Assert.Equal(8.0, pv.MaxPowerKw);
        Assert.Equal(18.5, pv.LatestEnergyKwh);
        Assert.Equal(2, pv.LastSequenceNumber);
        Assert.Equal("T_UNCERT", pv.LastQualityStatus);
        Assert.Equal(1, pv.QualityCounts["GOOD"]);
        Assert.Equal(1, pv.QualityCounts["T_UNCERT"]);

        // t0: PV 6 kW - Charger 5 kW = +1 kW
        Assert.Equal(6.0, detail.Series[0].PvKw);
        Assert.Equal(5.0, detail.Series[0].ChargerKw);
        Assert.Equal(1.0, detail.Series[0].NetGridKw);

        // t1: PV 8 kW - Charger 4 kW - Battery 1 kW = +3 kW
        Assert.Equal(8.0, detail.Series[1].PvKw);
        Assert.Equal(4.0, detail.Series[1].ChargerKw);
        Assert.Equal(1.0, detail.Series[1].BatteryKw);
        Assert.Equal(3.0, detail.Series[1].NetGridKw);

        Assert.Equal("run\\\"test\\\\1", InfluxDbQueryService.EscapeFluxString("run\"test\\1"));
    }
}
