# LB05: InfluxDB 2.9.1 Persistence, Schema & C# Contract

Dieses Dokument beschreibt die **LB05-Persistenzschicht** für **Energy Twin 2026 (Team Echo)**: Docker-Setup, Datenmodell, DBRP-Mapping für InfluxQL, den C#-Persistenzvertrag (`TeamInfluxDbShared`) sowie verifizierte Flux- und InfluxQL-Abfragen.

---

## 1. Docker Compose & Umgebungskonfiguration

Der Service `influxdb` ist in [`docker-compose.yml`](../docker-compose.yml) mit dem gepinnten Image `influxdb:2.9.1` definiert:

- **Container-Name:** `energy-twin-influxdb`
- **Port:** `${INFLUXDB_PORT:-8086}:8086`
- **Persistente Volumes:**
  - `influxdb_data:/var/lib/influxdb2` (TSM-Daten & WAL)
  - `influxdb_config:/etc/influxdb2` (CLI-/Server-Konfiguration)
- **Automatische Initialisierung (`DOCKER_INFLUXDB_INIT_MODE=setup`):**
  - Organization: `dotnet` (`INFLUXDB_ORG`)
  - Bucket: `sensordata` (`INFLUXDB_BUCKET`)
  - Retention: `0` (`INFLUXDB_RETENTION=0`, unbegrenzt)
  - Fixer Dev-Token: `${INFLUXDB_TOKEN:-energytwin-dev-token-2026}`
- **Automatisches DBRP-Mapping:**
  - Das Init-Skript [`docker/influxdb/init-dbrp.sh`](../docker/influxdb/init-dbrp.sh) wird nach `/docker-entrypoint-initdb.d/init-dbrp.sh` gemountet und legt automatisch das v1-DBRP-Mapping `db=sensordata`, `rp=autogen` -> Bucket `sensordata` (`--default`) an. Dadurch funktionieren **InfluxQL**-Abfragen sofort ohne manuelle CLI-Schritte.

### Warum Retention `0` (unbegrenzt) zwingend ist
Die Simulation verwendet `VirtualTime` (Unix-Sekunden), die auf historischen Salzburger Wetterdaten (z. B. 2024/2025) basieren oder im Zeitraffer weit über 7 Tage hinauslaufen kann. Eine kurze Retention-Policy würde zu `beyond retention policy`-Schreibfehlern oder vorzeitigem Datenverlust führen.

---

## 2. InfluxDB-Datenmodell & Schema

- **Organization:** `dotnet`
- **Bucket:** `sensordata` (Retention `0`)
- **DBRP (InfluxQL):** Datenbank `sensordata`, Retention Policy `autogen`
- **Measurement:** `device_telemetry` (einheitliches Measurement für alle Feldgeräte)
- **Zeitstempel & Präzision:**
  - Verwendet `VirtualTime` (Unix-Sekunden) als expliziten UTC-Zeitstempel (`DateTimeOffset.FromUnixTimeSeconds(virtualTime)`) mit **`WritePrecision.S`** (Sekundenpräzision, keine künstlichen Subsekunden-Offsets).
- **Duplikat- & Re-Run-Regel:**
  - Separate Simulationsläufe werden über das Tag `run_id` sauber isoliert.
  - Innerhalb desselben `(measurement="device_telemetry", device_id, device_type, run_id)` und desselben `VirtualTime`-Zeitstempels überschreiben neuere Punkte ältere Punkte deterministisch.

### Tags (Series Key) vs. Fields

| Kategorie | Name | Typ | Beschreibung & Begründung |
| :--- | :--- | :--- | :--- |
| **Tag** | `device_id` | `string` | Eindeutige Instanz-ID (z. B. `charger-1`, `battery-1`, `battery-2`, `pv-salzburg`, `wind-1`). |
| **Tag** | `device_type` | `string` | Gerätetyp (`charger`, `battery`, `pv`, `wind`) für typübergreifende Abfragen. |
| **Tag** | `run_id` | `string` | Lauf-ID des Workers zum Trennen einzelner Simulationsläufe. |
| **Field** | `quality_status` | `string` | **Bewusst als Field (nicht als Tag)** gespeichert: verhindert eine 17-fache Series-Fragmentierung (z. B. `GOOD`, `W_UNCERT`, `ERR_P_T_W_UNCERT`, `BOOTING`) in Flux und erlaubt sauberes Überschreiben bei Statuswechsel am selben Zeitstempel. |
| **Field** | `sequence_number` | `int64` | Laufende Sequenznummer der Telemetrienachricht. |
| **Field** | `active_power_w` | `double` | Aktuelle Wirkleistung in **W** (`W`). |
| **Field** | `cumulative_energy_kwh` | `double` | Kumulierte Gesamtenergie in **kWh** (`kWh`). |
| **Field** | `is_on` | `bool` | Schaltzustand des Geräts (`true` / `false`). |

### Gerätespezifische Fields & Einheiten

| `device_type` | InfluxDB Field | Einheit | Quelle in `DeviceSpecificData` |
| :--- | :--- | :--- | :--- |
| `charger` | `soc1_pct` | `%` | `SOC1` |
| `charger` | `soc2_pct` | `%` | `SOC2` |
| `charger` | `port1_power_w` *(optional)* | `W` | `Port1Power` / `Port1PowerWatts` |
| `charger` | `port2_power_w` *(optional)* | `W` | `Port2Power` / `Port2PowerWatts` |
| `battery` | `battery_soc_pct` | `%` | `BatterySOC` / `SOC` |
| `battery` | `battery_voltage_v` | `V` | `BatteryVoltage` / `Voltage` |
| `battery` | `battery_current_a` | `A` | `BatteryCurrent` / `Current` |
| `pv` | `irradiance_wm2` | `W/m²` | `Irradiance` |
| `pv` | `module_temp_c` | `°C` | `Temperature` / `ModuleTemp` |
| `pv` | `cloud_cover_pct` | `%` | `CloudCover` |
| `wind` | `wind_speed_mps` | `m/s` | `WindSpeed` |
| `wind` | `rotor_rpm` | `rpm` | `RotorRpm` |
| `wind` | `pitch_angle_deg` | `°` | `PitchAngle` |

> **Hinweis zu bestehenden Feldern:** `OperatingState` und `ErrorCode` bleiben in `DeviceTelemetryMessage` und allen bestehenden Konsumenten (`WebDashboard`, `RabbitMqViewer`, `ModbusTelemetryMapper`, `TeamRabbitMQShared.Tests`) unverändert erhalten.

---

## 3. C#-Persistenzvertrag (`TeamInfluxDbShared`)

Die Bibliothek [`TeamInfluxDbShared`](../TeamInfluxDbShared/TeamInfluxDbShared.csproj) stellt den DI-fähigen Persistenzvertrag für den Persistence Worker bereit:

- **`InfluxDbOptions`:** Konfiguration via Umgebungsvariablen (`INFLUXDB_URL`, `INFLUXDB_TOKEN`, `INFLUXDB_ORG`, `INFLUXDB_BUCKET`, `INFLUXDB_WRITE_TIMEOUT_MS`, `INFLUXDB_MAX_WRITE_RETRIES`, `INFLUXDB_RETRY_BACKOFF_MS`). Standardwerte: `WriteTimeoutMs = 2500`, `MaxWriteRetries = 2`, `RetryBackoffMs = 100`.
- **`IInfluxDbPersistence`:**
  - `WriteTelemetryAsync(DeviceTelemetryMessage telemetry, string runId, CancellationToken cancellationToken = default)`
  - `WriteTelemetryBatchAsync(IEnumerable<DeviceTelemetryMessage> telemetryBatch, string runId, CancellationToken cancellationToken = default)`
  - `CheckHealthAsync(CancellationToken cancellationToken = default)`
- **`TelemetryPointMapper` & `InvalidTelemetryException`:**
  - Prüft vor dem Schreiben auf gültige `DeviceId`, `DeviceType`, `runId`, `VirtualTime > 0` sowie endliche Zahlenwerte (keine `NaN`/`Infinity`).
  - Bei ungültigen Payloads wird sofort `InvalidTelemetryException` (erbt von `ArgumentException`) geworfen – ohne Retry, sodass der Worker die Nachricht loggen und verwerfen/dead-lettern kann.
- **`InfluxDbPersistenceService`:**
  - Führt bei transienten Transportfehlern bis zu `MaxWriteRetries` (`2`) schnelle Wiederholungen mit `RetryBackoffMs` (`100 ms`) durch.
  - **Kein unbegrenztes In-Memory-Buffering und kein Verschlucken von Fehlern:** Bleibt InfluxDB nicht erreichbar, wird die Exception nach den begrenzten Retries an den Persistence Worker propagiert, damit dieser die RabbitMQ-Nachricht **nicht** per Ack bestätigt.

### 3b. Upstream-Telemetrie (LB05 Teil 1)
- **`SequenceNumber` & `QualityStatus`:** `DeviceTelemetryMessage` trägt pro Gerät eine monoton steigende 64-Bit-`SequenceNumber` (`long`) sowie den kanonischen `QualityStatus` (`GOOD`, `BOOTING`, `ERR`, `P`, `T_UNCERT`, `W_UNCERT` sowie alle Kombinationen bis `ERR_P_T_W_UNCERT`, implementiert in [`TeamShared/TelemetryQualityStatus.cs`](../TeamShared/TelemetryQualityStatus.cs)).
- **LB02-kompatible Modbus-Übertragung:** Die LB02-Holding-Register `1–12` bleiben unverändert. Alle 4 Feldgeräte (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`) schreiben `SequenceNumber` (Register `30–33`) und `QualityFlags` (Register `34`, inkl. `MetadataPresent`-Bit 14) über `FieldDeviceModbusServer.UpdateTelemetryMetadataRegisters`; `ModbusTelemetryMapper.FromRegisters` dekodiert diese Metadaten im Gateway.
- **Single-Telemetry-Source-Regel:** Über `SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false` (Standard) publiziert ausschließlich das `ModbusRabbitMqGateway` Telemetrie auf `sim.exchange`. Der `TelemetryPublishDeduplicator` verhindert doppelte Publishes für identisches `(DeviceId, VirtualTime, QualityStatus)` und stellt strikt monotone `SequenceNumber`-Werte sicher.

### 3c. Standalone Persistence Worker (`TelemetryPersistenceWorker`, LB05 Teil 2)
- **Hosting, DI & Containerisierung:** Eigenständige .NET 10 Konsolenanwendung ([`TelemetryPersistenceWorker`](../TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj)) mit `Host.CreateApplicationBuilder`, DI-Registrierung von `InfluxDbOptions` und `IInfluxDbPersistence` (`InfluxDbPersistenceService`) sowie Konstruktor-Injektion in den `BackgroundService` `TelemetryPersistenceService`. Zusätzlich containerisiert über [`TelemetryPersistenceWorker/Dockerfile`](../TelemetryPersistenceWorker/Dockerfile) als Core-Service `telemetry-persistence-worker` (`energy-twin-persistence-worker`) in `docker-compose.yml`.
- **Broker- & Queue-Konfiguration (Option B):** Unabhängig vom `RabbitMqConsumer` (und ohne Beeinflussung von `RabbitMqViewer` / `WebDashboard`) deklariert der Worker die durable Queue `q.sim.telemetry.influxdb` auf `sim.exchange` (`sim.telemetry.#`) mit:
  - `x-max-length`: `50`
  - `x-overflow`: `"drop-head"`
  - `BasicQos(prefetchSize: 0, prefetchCount: 1, global: false)` und `autoAck: false`
- **`run_id`-Auflösung beim Start:** Priorität `--run-id <value>` / `--run-id=<value>` (CLI) → `SIMULATION_RUN_ID` (Environment) → UTC-Zeitstempel-Fallback (`run-yyyyMMdd-HHmmssZ`).
- **Fehlerbehandlung (Ack/Nack):**
  - Erfolgreicher `WriteTelemetryAsync` → `BasicAck` erst nach Abschluss.
  - Ungültiges JSON oder Validierungsfehler (`InvalidTelemetryException`, `ArgumentException`) → strukturiertes Error-Log + `BasicNack(..., requeue: false)` (kein Crash, keine Endlosschleife).
  - InfluxDB-Schreibfehler nach internen Retries → Warnung + `BasicNack(..., requeue: true)` + **3 Sekunden Cooldown**, bevor die nächste Nachricht verarbeitet wird.
- **Kontrolliertes Beenden (Graceful Shutdown):** Bei `Ctrl+C` oder `SIGTERM` wird der RabbitMQ-Consumer abgemeldet (`BasicCancelAsync`), eine laufende Persistierung bis zu 5 s (`InFlightDrainTimeout`) sauber abgeschlossen, danach werden Channel und Connection ordentlich geschlossen.

---

## 4. Empfohlene Startreihenfolge (mit Persistence Worker)

1. **Infrastruktur:** `docker compose up -d rabbitmq influxdb` (warten bis beide `healthy` sind)
2. **Taktgeber:** `Simulations-Master` (Port `1510`)
3. **Wetterdienst:** `WeatherSimulator` (Port `5005`)
4. **Feldgeräte:** `Dual-Port-Charger` (`1502`), `Battery` (`1503`), `PV_Simulator` (`1504`), `WindTurbine_Simulator` (`1505`)
5. **Bridge, Viewer & Persistence Worker:**
   - `ModbusRabbitMqGateway`
   - `RabbitMqViewer` (optional, eigene ephemere Queue)
   - `dotnet run --project TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj -- --run-id lb05-e2e-proof`
6. **Simulation starten:** Taste `S` im `Simulations-Master`.

**Alternative (Vollständiger Docker-Stack + Web Dashboard):**
Mit `docker compose up -d --build` starten alle **11 Core-Dienste** inklusive `influxdb`, `telemetry-persistence-worker` und `web-dashboard` vollautomatisch. Im **Web Dashboard** (`http://localhost:8080`) lassen sich sowohl die Container verwalten als auch gespeicherte `run_id`-Läufe und Zeitreihen direkt im Tab **History & Persistence** auswerten.

Eine vollständige Schritt-für-Schritt-Anleitung inklusive Live-Nachweisabfragen, Container-Neustart-Test und Fehlerfall-Tests (InfluxDB-Stopp & korruptes JSON) finden Sie in [`docs/lb05-e2e-verification.md`](lb05-e2e-verification.md).

---

## 5. Beispielabfragen (Flux & InfluxQL)

Verifizierte Beispielabfragen (mit Filterung auf `run_id`, `device_id`, `device_type` und **virtuellen Zeitbereich** statt `-15m` Echtzeit):
- **Flux:** [`docs/influxdb-queries.flux`](influxdb-queries.flux)
- **InfluxQL:** [`docs/influxdb-queries.influxql`](influxdb-queries.influxql)

## 6. Verifikationsnachweis

Die lokale Verifikation wurde mit `influxdb:2.9.1` am 2026-12-13 durchgeführt:

1. `docker compose up -d influxdb` startete `energy-twin-influxdb` als `healthy`.
2. Die Initialisierung meldete Organization `dotnet` und Bucket `sensordata` mit unendlicher Retention.
3. Das V1-Mapping wurde als `sensordata -> sensordata/autogen`, `default=true` aufgelöst.
4. Ein Battery-Proof-Point für `run_id=lb05-proof`, `device_id=battery-2`, `device_type=battery` und `VirtualTime=1752537600` wurde über Sekundenpräzision geschrieben.
5. Nach `docker compose restart influxdb` war der Container erneut `healthy`; derselbe Punkt wurde danach erfolgreich sowohl über Flux als auch über InfluxQL gelesen.
6. Die InfluxQL-Proof-Abfrage lieferte unter anderem `time=1752537600`, `active_power_w=3000` und `battery_soc_pct=67.8`.

Die Named Volumes `influxdb_data` und `influxdb_config` bleiben bei einem Compose-Neustart erhalten und tragen damit die Retention- und DBRP-Konfiguration sowie die geschriebenen Daten.
