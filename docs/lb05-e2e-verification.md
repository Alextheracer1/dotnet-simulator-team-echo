# LB05: End-to-End-Funktionsnachweis, Startreihenfolge & Fehlerfall-Tests

Dieses Dokument beschreibt den vollständigen **LB05 End-to-End-Nachweis** für **Energy Twin 2026 (Team Echo)** entlang der Pipeline:

```
Feldgeräte (Modbus 1502–1505) ──► ModbusRabbitMqGateway ──► RabbitMQ (sim.exchange / sim.telemetry.#)
                                                                 │
                                        ┌────────────────────────┼────────────────────────┐
                                        ▼                        ▼                        ▼
                             q.sim.telemetry.influxdb     ephemere Queue           ephemere Queue
                            (max-len=50, drop-head)     (RabbitMqViewer)          (WebDashboard)
                                        │
                                        ▼
                            TelemetryPersistenceWorker (--run-id lb05-e2e-proof)
                                        │
                                        ▼
                            InfluxDB 2.9.1 (org=dotnet, bucket=sensordata, measurement=device_telemetry)
```

> [!NOTE]
> **Hinweise zur Verifikationsumgebung:**
> - Alle automatisierten Unit- und Integrationstests (**193/193 Tests über 9 Suites**, inkl. `TeamInfluxDbShared.Tests`, `TelemetryPersistenceWorker.Tests` und `WebDashboard.Tests`) sind lokal ausgeführt und bestanden.
> - Die Container-Basispersistenz von `influxdb:2.9.1` (Retention `0`, DBRP `sensordata.autogen`, Neustart-Persistenz) ist in [`docs/tutorial-influxdb.md`](tutorial-influxdb.md#6-verifikationsnachweis) dokumentiert.
> - Alternativ zur manuellen Multi-Terminal-Ausführung unten läuft der Worker auch als Container `telemetry-persistence-worker` im vollständigen Docker-Compose-Stack (`docker compose up -d --build`); gespeicherte Runs lassen sich zusätzlich direkt im `WebDashboard` (`http://localhost:8080`, Tab **History & Persistence**) prüfen.
> - In einer lokalen Docker-Umgebung kann der vollständige Live-Durchlauf mit `run_id = lb05-e2e-proof` anhand der nachfolgenden Schritte 1:1 nachvollzogen und in Abschnitt 8 protokolliert werden.

---

## 1. Voraussetzungen & Umgebungsvariablen

Stellen Sie sicher, dass `.env` im Repository-Root vorhanden ist (Vorlage: [`.env.example`](../.env.example)):

```dotenv
RABBITMQ_DEFAULT_USER=guest
RABBITMQ_DEFAULT_PASS=guest
RABBITMQ_PORT=5672
RABBITMQ_MGMT_PORT=15672

INFLUXDB_PORT=8086
INFLUXDB_ORG=dotnet
INFLUXDB_BUCKET=sensordata
INFLUXDB_RETENTION=0
INFLUXDB_TOKEN=energytwin-dev-token-2026
INFLUXDB_URL=http://localhost:8086

# Single-Telemetry-Source-Regel: Simulatoren publizieren standardmäßig NICHT parallel zu RabbitMQ
SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false
```

---

## 2. Exakte Startreihenfolge (6 Phasen)

### Phase 1: Infrastruktur (`rabbitmq` + `influxdb`) via Docker Compose

```powershell
# PowerShell / Bash im Repository-Root:
docker compose up -d rabbitmq influxdb
docker compose ps
```

Warten, bis beide Container den Status `healthy` zeigen. Optionaler Health-Check:

```powershell
docker exec energy-twin-influxdb influx ping
docker exec energy-twin-rabbitmq rabbitmq-diagnostics -q ping
```

### Phase 2: Zentraler Taktgeber (`Simulations-Master`, TCP `1510`)

```powershell
# Terminal 1 (Windows PowerShell):
dotnet run --project Simulations-Master/Simulations-Master.csproj
```
*(Startet pausiert auf TCP-Port `1510` – noch **nicht** starten, erst wenn alle Feldgeräte verbunden sind.)*

### Phase 3: Realdaten-Wetterdienst (`WeatherSimulator`, HTTP `5005`)

```powershell
# Terminal 2:
dotnet run --project WeatherSimulator/WeatherSimulator.csproj
```

### Phase 4: Verpflichtende Feldgeräte-Simulatoren (Modbus TCP `1502–1505`)

> [!IMPORTANT]
> Durch `SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false` (Standardwert) arbeiten die Feldgeräte im Single-Telemetry-Source-Modus: Sie aktualisieren ihre LB02-Register (`1–12`), typspezifischen Register (`13+`) sowie die LB05-Metadatenregister (`30–34` für `SequenceNumber` und `QualityFlags`) und nehmen weiterhin Remote-Befehle über `sim.commands.#` entgegen, publizieren aber **keine** doppelten Telemetrie-Nachrichten auf `sim.exchange`.

```powershell
# Terminal 3 – Dual-Port-Charger (Modbus 1502):
dotnet run --project Dual-Port-Charger/Dual-Port-Charger.csproj

# Terminal 4 – Battery (Modbus 1503):
dotnet run --project Battery/Battery.csproj

# Terminal 5 – PV_Simulator (Modbus 1504, Callback 6000+):
dotnet run --project PV_Simulator/PV_Simulator/PV_Simulator.csproj

# Terminal 6 – WindTurbine_Simulator (Modbus 1505, Callback 6100+):
dotnet run --project WindTurbine_Simulator/WindTurbine_Simulator.csproj
```

### Phase 5: Gateway, Viewer & Persistence Worker

```powershell
# Terminal 7 – Modbus-RabbitMQ Gateway (einzige Telemetriequelle auf sim.exchange):
dotnet run --project ModbusRabbitMqGateway/ModbusRabbitMqGateway.csproj

# Terminal 8 – RabbitMQ Live-Viewer (eigene ephemere Queue auf sim.telemetry.#):
dotnet run --project RabbitMqViewer/RabbitMqViewer.csproj

# Terminal 9 – TelemetryPersistenceWorker mit expliziter run_id:
dotnet run --project TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj -- --run-id lb05-e2e-proof
```

*(Alternativ via Environment-Variable: `$env:SIMULATION_RUN_ID = "lb05-e2e-proof"; dotnet run --project TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj`)*

#### Queue-Unabhängigkeit prüfen (Option B vs. Viewer/WebDashboard)

```powershell
docker exec energy-twin-rabbitmq rabbitmqctl list_queues name durable auto_delete consumers messages arguments
```

Erwartete Queue-Topologie:
- `q.sim.telemetry.influxdb`: `durable=true`, `auto_delete=false`, `consumers=1`, `arguments=[{"x-max-length",50},{"x-overflow","drop-head"}]`
- `q.sim.exchange.<8-hex>` (je eine separate nicht-durable Queue für `RabbitMqViewer` bzw. `WebDashboard`): empfängt unabhängig alle Nachrichten auf `sim.telemetry.#`.

### Phase 6: Simulation starten

In **Terminal 1 (`Simulations-Master`)** die Taste **`S`** drücken. Mindestens einige Zeitschritte laufen lassen (oder mit `+` z. B. auf `1m` / `15m` stellen), bis alle vier Geräte im `RabbitMqViewer` und im Log des `TelemetryPersistenceWorker` sichtbar sind.

---

## 3. Funktionsnachweis (a) – Daten aller 4 verpflichtenden Gerätesimulatoren in InfluxDB

> [!WARNING]
> Immer über den **virtuellen Zeitbereich** und **`run_id`** filtern – **niemals** relative Echtzeit-Ranges wie `range(start: -15m)` oder `now() - 15m` verwenden, da `VirtualTime` z. B. im Juli 2026 liegt!

### Flux-Abfrage (alle 4 Gerätetypen zählen & letzte Werte anzeigen)

```flux
from(bucket: "sensordata")
  |> range(start: 2020-01-01T00:00:00Z, stop: 2030-01-01T00:00:00Z)
  |> filter(fn: (r) => r._measurement == "device_telemetry")
  |> filter(fn: (r) => r.run_id == "lb05-e2e-proof")
  |> filter(fn: (r) => r._field == "active_power_w")
  |> group(columns: ["device_type", "device_id"])
  |> count()
```

Ausführung über Docker-CLI:

```powershell
docker exec energy-twin-influxdb influx query `
  --org dotnet `
  --token energytwin-dev-token-2026 `
  'from(bucket: "sensordata") |> range(start: 2020-01-01T00:00:00Z, stop: 2030-01-01T00:00:00Z) |> filter(fn: (r) => r._measurement == "device_telemetry" and r.run_id == "lb05-e2e-proof" and r._field == "active_power_w") |> group(columns: ["device_type", "device_id"]) |> count()'
```

### InfluxQL-Abfrage (via DBRP `sensordata.autogen`)

```sql
SELECT COUNT("active_power_w") AS "point_count", LAST("active_power_w") AS "last_power_w", LAST("quality_status") AS "last_quality"
FROM "sensordata"."autogen"."device_telemetry"
WHERE "run_id" = 'lb05-e2e-proof'
  AND time >= '2020-01-01T00:00:00Z'
  AND time <= '2030-01-01T00:00:00Z'
GROUP BY "device_type", "device_id";
```

Ausführung über InfluxDB v1-HTTP-Endpunkt:

```powershell
$headers = @{ Authorization = "Token energytwin-dev-token-2026" }
$q = [uri]::EscapeDataString('SELECT COUNT("active_power_w") AS "point_count", LAST("active_power_w") AS "last_power_w", LAST("quality_status") AS "last_quality" FROM "sensordata"."autogen"."device_telemetry" WHERE "run_id" = ''lb05-e2e-proof'' AND time >= ''2020-01-01T00:00:00Z'' AND time <= ''2030-01-01T00:00:00Z'' GROUP BY "device_type", "device_id"')
Invoke-RestMethod -Uri "http://localhost:8086/query?db=sensordata&rp=autogen&q=$q" -Headers $headers | ConvertTo-Json -Depth 6
```

**Erwartetes Ergebnis:** Je mindestens eine Serie für `charger` (`charger-1`), `battery` (`battery-1`), `pv` (`pv-1`) und `wind` (`wind-1`) mit `point_count > 0`.

---

## 4. Funktionsnachweis (b) – Nachverfolgung einer konkreten Nachricht (RabbitMQ → InfluxDB)

1. Im **`RabbitMqViewer`** (oder im Debug-/Console-Log des Workers) einen konkreten Telemetrie-Eintrag notieren, z. B.:
   - `device_id`: z. B. `pv-1` (oder `charger-1`, `battery-1`, `wind-1`)
   - Leistung im Viewer: z. B. `6.4 kW` (= `6400 W` in InfluxDB)
   - `VirtualTime` / `sequence_number` / `quality_status`
2. Punkt in InfluxDB per **Flux** abfragen:

```flux
from(bucket: "sensordata")
  |> range(start: 2020-01-01T00:00:00Z, stop: 2030-01-01T00:00:00Z)
  |> filter(fn: (r) => r._measurement == "device_telemetry")
  |> filter(fn: (r) => r.run_id == "lb05-e2e-proof")
  |> filter(fn: (r) => r.device_id == "pv-1")
  |> pivot(rowKey: ["_time"], columnKey: ["_field"], valueColumn: "_value")
  |> sort(columns: ["_time"], desc: true)
  |> limit(n: 5)
```

Oder per **InfluxQL** (inkl. Vergleich aller gemeinsamen und typspezifischen Felder):

```sql
SELECT "sequence_number", "quality_status", "active_power_w", "cumulative_energy_kwh", "is_on", "irradiance_wm2", "module_temp_c", "cloud_cover_pct"
FROM "sensordata"."autogen"."device_telemetry"
WHERE "run_id" = 'lb05-e2e-proof'
  AND "device_id" = 'pv-1'
  AND time >= '2020-01-01T00:00:00Z'
  AND time <= '2030-01-01T00:00:00Z'
ORDER BY time DESC
LIMIT 5;
```

### Vergleichsmatrix (RabbitMQ-Payload vs. InfluxDB-Messpunkt)

| Attribut | Quelle RabbitMQ / Viewer | Ziel InfluxDB (`device_telemetry`) | Einheit / Prüfkriterium |
| :--- | :--- | :--- | :--- |
| **`device_id`** | `DeviceId` (z. B. `pv-1`) | Tag `device_id` | Exakter String-Match |
| **`device_type`** | `DeviceType` (`pv`) | Tag `device_type` | Kleingeschrieben |
| **`run_id`** | Worker CLI `--run-id lb05-e2e-proof` | Tag `run_id` | `lb05-e2e-proof` |
| **Zeitstempel** | `VirtualTime` (Unix-Sekunden) | `_time` (`WritePrecision.S`) | UTC-Sekunde identisch zu `VirtualTime` |
| **Wirkleistung** | `ActivePowerWatts` / Viewer `ActivePowerKw * 1000` | Field `active_power_w` | Watt (`W`), exakt `kW * 1000` |
| **Energie** | `CumulativeEnergyKwh` | Field `cumulative_energy_kwh` | Kilowattstunden (`kWh`) |
| **Sequenznummer** | `SequenceNumber` | Field `sequence_number` (`int64`) | Monoton steigend pro Gerät |
| **Qualitätsstatus** | `QualityStatus` | Field `quality_status` (`string`) | z. B. `GOOD`, `P`, `T_UNCERT`, `W_UNCERT`, `ERR` |

---

## 5. Funktionsnachweis (c) – Volume-Persistenz nach Container-Neustart

1. InfluxDB-Container gezielt neu starten:
   ```powershell
   docker compose restart influxdb
   docker compose ps influxdb
   docker exec energy-twin-influxdb influx ping
   ```
2. Dieselbe Flux-/InfluxQL-Abfrage aus Abschnitt 4 erneut ausführen.
3. **Prüfkriterium:** Der zuvor notierte Messpunkt (identisches `_time`, `sequence_number`, `quality_status`, `active_power_w`, `run_id`) ist nach dem Restart unverändert vorhanden, da die Daten in den Named Volumes `energy-twin-influxdb-data` und `energy-twin-influxdb-config` persistiert werden.

---

## 6. Funktionsnachweis (d) – Fehlerfall-Tests

### Fehlerfall (d1): Temporärer InfluxDB-Ausfall & Backpressure-Schutz

1. **InfluxDB im laufenden Betrieb stoppen:**
   ```powershell
   docker compose stop influxdb
   ```
2. **Beobachtung im `TelemetryPersistenceWorker`-Terminal:**
   - Nach den internen Retries (`MaxWriteRetries = 2`, `RetryBackoffMs = 100`) erscheint die Warnung:
     `InfluxDB persistence failed after internal retries ... Nacking with requeue and cooling down for 3s.`
   - Der Worker stürzt **nicht** ab und verbraucht dank 3-Sekunden-Cooldown kaum CPU.
3. **Beobachtung in RabbitMQ (`x-max-length: 50`, `x-overflow: "drop-head"`):**
   ```powershell
   docker exec energy-twin-rabbitmq rabbitmqctl list_queues name messages arguments
   ```
   - `q.sim.telemetry.influxdb` wächst auf maximal **50 Nachrichten** (`messages <= 50`); ältere unbestätigte Nachrichten werden am Queue-Kopf verworfen (`drop-head`), sodass der Broker bei längerem Ausfall geschützt bleibt.
4. **InfluxDB wieder starten:**
   ```powershell
   docker compose start influxdb
   ```
   - Sobald `influxdb` wieder `healthy` ist, bestätigt der Worker gepufferte bzw. neu eintreffende Nachrichten automatisch wieder mit `BasicAck` und schreibt sie in `sensordata`.

### Fehlerfall (d2): Ungültige JSON-Nachricht an `sim.exchange`

1. **Ungültiges JSON direkt auf `sim.exchange` publizieren:**

   *PowerShell:*
   ```powershell
   $pair = "guest:guest"
   $auth = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes($pair))
   $body = @{
       properties = @{ content_type = "application/json" }
       routing_key = "sim.telemetry.pv.invalid-test"
       payload = "{ invalid-json"
       payload_encoding = "string"
   } | ConvertTo-Json
   Invoke-RestMethod -Method Post -Uri "http://localhost:15672/api/exchanges/%2f/sim.exchange/publish" -Headers @{ Authorization = "Basic $auth" } -ContentType "application/json" -Body $body
   ```

   *macOS / Linux (`curl`):*
   ```bash
   curl -u guest:guest -X POST http://localhost:15672/api/exchanges/%2f/sim.exchange/publish \
     -H "Content-Type: application/json" \
     -d '{"properties":{"content_type":"application/json"},"routing_key":"sim.telemetry.pv.invalid-test","payload":"{ invalid-json","payload_encoding":"string"}'
   ```

2. **Erwartete Reaktion im `TelemetryPersistenceWorker`-Log:**
   - `Failed to deserialize telemetry JSON (DeliveryTag=..., RoutingKey=sim.telemetry.pv.invalid-test). Nacking without requeue.`
   - Die Nachricht wird mit `BasicNack(..., requeue: false)` verworfen, erzeugt **keine** Endlosschleife und der Worker verarbeitet alle nachfolgenden gültigen Nachrichten regulär weiter.

---

## 7. Kontrolliertes Beenden (Graceful Shutdown)

Im Terminal des `TelemetryPersistenceWorker` **`Ctrl+C`** drücken (bzw. `SIGTERM` an den Prozess/Container senden):

- Erwartete Log-Ausgaben:
  1. `Shutdown signal received (Ctrl+C / SIGTERM). Cancelling RabbitMQ consumer and draining in-flight message...`
  2. Laufende `WriteTelemetryAsync`-Operation + `BasicAck` wird bis maximal `InFlightDrainTimeout` (`5 s`) sauber abgeschlossen.
  3. `TelemetryPersistenceService stopped cleanly. RunId=lb05-e2e-proof, Acked=..., InvalidNacked=..., FailedRequeued=....`

---

## 8. Verifikationsstatus & Protokollvorlage

### Bereits ausgeführte & bestandene Nachweise

| Nachweis | Umfang | Status | Referenz |
| :--- | :--- | :---: | :--- |
| **InfluxDB Container & Volume-Restart** | `influxdb:2.9.1`, Retention `0`, DBRP `sensordata.autogen`, Write/Restart/Read via Flux & InfluxQL (`run_id=lb05-proof`) | ✅ Verifiziert | [`docs/tutorial-influxdb.md`](tutorial-influxdb.md#6-verifikationsnachweis) |
| **Upstream-Telemetrie (Teil 1)** | `SequenceNumber`, 17 `QualityStatus`-Zustände, Modbus Reg `30–34`, `TelemetryPublishDeduplicator` | ✅ 23/23 Tests | [`TeamRabbitMQShared.Tests`](../TeamRabbitMQShared.Tests/) |
| **InfluxDB Mapper & Persistence (Teil 2 Basis)** | Point-Mapping für alle 4 Gerätetypen, Validierung, Retry-Verhalten | ✅ 10/10 Tests | [`TeamInfluxDbShared.Tests`](../TeamInfluxDbShared.Tests/) |
| **Persistence Worker (Teil 2)** | Ack nach Write, Invalid-JSON/Validation `requeue: false`, DB-Ausfall `requeue: true` + 3s Cooldown, `run_id` CLI/Env/Fallback, DI | ✅ 15/15 Tests | [`TelemetryPersistenceWorker.Tests`](../TelemetryPersistenceWorker.Tests/) |
| **Gesamte Solution (alle 9 Test-Suites)** | Alle 24 Projekte kompiliert (`0` Fehler) & alle Test-Harnesses bestanden | ✅ 189/189 Tests | `dotNET_Programmierung_2026_Aufgabe_02.slnx` |

### Checkliste für den lokalen Live-Durchlauf (`run_id = lb05-e2e-proof`)

| Schritt | Prüfpunkt | Ergebnis (`PASS` / Beobachtung) |
| :---: | :--- | :--- |
| **a** | Alle 4 Geräte (`charger-1`, `battery-1`, `pv-1`, `wind-1`) in InfluxDB mit `run_id = lb05-e2e-proof` | *[Lokal bei Ausführung eintragen]* |
| **b** | Stichprobe RabbitMQ/Viewer ↔ InfluxDB (`device_id`, `active_power_w`, `VirtualTime`, `sequence_number`, `quality_status`) | *[Lokal bei Ausführung eintragen]* |
| **c** | `docker compose restart influxdb` → Stichprobe bleibt unverändert abfragbar | *[Lokal bei Ausführung eintragen]* |
| **d1** | `docker compose stop influxdb` → Nack(`requeue: true`) + 3s Cooldown, Queue `<= 50` (`drop-head`), Recovery nach `start` | *[Lokal bei Ausführung eintragen]* |
| **d2** | Ungültiges JSON an `sim.exchange` → Nack(`requeue: false`), kein Crash, stabiler Weiterbetrieb | *[Lokal bei Ausführung eintragen]* |
| **e** | `Ctrl+C` im Worker → sauberes Drain & Shutdown-Log | *[Lokal bei Ausführung eintragen]* |

