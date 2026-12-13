---
name: run-simulators
description: >-
  Guides the orderly execution of the distributed Energy Twin simulation environment, including RabbitMQ, InfluxDB, Simulations-Master, WeatherSimulator, field devices (Dual-Port-Charger, Battery, PV, Wind), Gateway, TelemetryPersistenceWorker, WebDashboard, and Diagnostics.
---

# Run Simulation Ecosystem

This runbook defines the recommended sequence for starting and orchestrating the Energy Twin 2026 simulation components.

## Option A: Full Docker Compose Stack (Recommended)

Starts all **11 core services** (`rabbitmq`, `influxdb`, `simulations-master`, `weather-simulator`, `dual-port-charger`, `battery`, `pv-simulator`, `windturbine-simulator`, `modbus-rabbitmq-gateway`, `telemetry-persistence-worker`, `web-dashboard`):

```bash
# Build optional interactive tool images once (for Web Dashboard Tools tab):
docker compose --profile tools build

# Start all 11 core services:
docker compose up -d --build
```

* **Web Dashboard (Live UI, History & Persistence, Interactive Console):** `http://localhost:8080`
* **InfluxDB UI / API:** `http://localhost:8086` (`org=dotnet`, `bucket=sensordata`)
* **RabbitMQ Management UI:** `http://localhost:15672` (`guest` / `guest`)

## Option B: Local Multi-Terminal Startup Order

### 1. Infrastructure (RabbitMQ & InfluxDB)
```bash
docker compose up -d rabbitmq influxdb
```

### 2. Central Master & Clock Provider
```bash
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Simulations-Master/Simulations-Master.csproj
```
*Port:* `1510` (TCP / Time-Step Barrier)

### 3. Weather Simulator
```bash
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project WeatherSimulator/WeatherSimulator.csproj
```
*Port:* `5005` (HTTP REST & Callback Push)

### 4. Field Devices (Simulators)
Open separate terminal tabs for each simulator:

* **Dual-Port-Charger (Modbus Port `1502`, Unit ID 1):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Dual-Port-Charger/Dual-Port-Charger.csproj
  ```
* **Battery Simulator (Modbus Port `1503`, Unit ID 1):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Battery/Battery.csproj
  ```
* **PV Simulator (Modbus Port `1504`, Weather Callback `6000+`):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project PV_Simulator/PV_Simulator/PV_Simulator.csproj
  ```
* **WindTurbine Simulator (Modbus Port `1505`, Weather Callback `6100+`):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project WindTurbine_Simulator/WindTurbine_Simulator.csproj
  ```

### 5. Gateway, Persistence Worker & Monitoring
* **Modbus-RabbitMQ Gateway** (single telemetry source on `sim.exchange`):
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project ModbusRabbitMqGateway/ModbusRabbitMqGateway.csproj
  ```
* **Telemetry Persistence Worker (LB05, RabbitMQ → InfluxDB):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj -- --run-id run-local-dev
  ```
* **RabbitMQ Live Telemetry Viewer:**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project RabbitMqViewer/RabbitMqViewer.csproj
  ```
* **Modbus Diagnose Client:**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project ModbusDiagnoseClient/ModbusDiagnoseClient.csproj
  ```
* **Web Dashboard (Port `8080`):**
  ```bash
  DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project WebDashboard/WebDashboard.csproj
  ```
