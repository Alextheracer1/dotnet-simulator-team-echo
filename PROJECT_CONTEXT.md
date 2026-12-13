# Projekt-Kontext: Energy Twin 2026 – Verteiltes Simulationssystem (Team Echo / Team 01)

Dieses Dokument dient als zentrale Wissensbasis, Architekturübersicht, Konventionsdokumentation und Handover-Status für das gesamte Repository und alle beteiligten Simulatoren.

---

## 1. Projektstruktur & Architektur

### 1.1 Projektübersicht & Modulverantwortlichkeiten
Das Gesamtsystem bildet ein verteiltes Digital-Twin-System zur Energiesimulation (.NET 10.0), bei dem Geräte als eigenständige Prozesse laufen. Je nach Aufgabe kommunizieren sie über Master-TCP mit zeilengetrenntem JSON, HTTP, Modbus TCP oder RabbitMQ.

| Modul / Projekt | Typ | Port / Endpunkt | Kurzbeschreibung & Verantwortlichkeit |
| :--- | :--- | :--- | :--- |
| **TeamShared** | Class Library | – | Gemeinsame Modbus-Logik und Register-Definitionen sowie Simulation-Master-Protokoll und `ITimeMasterClient`. |
| **TeamConsoleShared** | Class Library | – | Wiederverwendbare Konsolen-UI-Komponenten (Boxen, Power-Bars, Gauge-Bars, Metric-Grids). |
| **PV_Simulator** | Console App | Master-TCP `1510`, Modbus TCP `1504`, HTTP `6000+` | Digitaler Zwilling einer Photovoltaikanlage; empfängt Wetter-Push, stellt Daten via Modbus TCP bereit. |
| **WindTurbine_Simulator** | Console App | Master-TCP `1510`, Modbus TCP `1505`, HTTP `6100+` | Digitaler Zwilling einer Windkraftanlage mit Wetter-Push, Turbulenzmodell und Modbus-Bereitstellung. |
| **Battery** | Console App | Modbus TCP | Batteriespeicher-Simulator (Lade-/Entladezustand, Kapazität). (*Nazar Burdeinyi*) |
| **Dual-Port-Charger** | Console App | Modbus TCP | Zwei-Port-Ladesäulen-Simulator für Elektrofahrzeuge. (*Alexander Graf*) |
| **ModbusDiagnoseClient** | Console App | Client | Diagnose- und Test-Client zum Lesen/Schreiben von Modbus-Registern der Feldgeräte. (*Alexander Graf*) |
| **Simulations-Master** | Console App | TCP `1510` (Standard) | Implementierter zentraler Taktgeber; verteilt virtuelle Zeitschritte an registrierte Simulatoren und wartet auf deren Bestätigung. |
| **WeatherSimulator** | Web / Minimal API | HTTP `localhost:5005`, Master-TCP `1510` | CSV-basierter Wetterprovider; liefert standort-/zeitbezogene Wetterwerte und Sonnenstand. |
| **ModbusRabbitMqGateway** | Console App | Modbus TCP / RabbitMQ | Brücke für Feldgeräte-Telemetrie und Befehle; nicht Wettertransport. |
| **TeamRabbitMQShared** | Class Library | RabbitMQ | Gemeinsame Publisher-/Consumer-Infrastruktur und Telemetrie-Mapping. |
| **RabbitMqViewer** | Console App | RabbitMQ | Zeigt Live-Telemetrie an. |
| **WebDashboard** | Web App (ASP.NET Core + SignalR) | HTTP/WS `8080`, Docker Socket, InfluxDB `8086` | Zentrales Web-Dashboard für Live-Telemetrie (inkl. LB05 `QualityStatus`/`SequenceNumber`), Energiebilanz, **History & Persistence**-Tab (InfluxDB Flux-Abfragen), Remote-Steuerung (Master & Feldgeräte), Docker-Orchestrierung (11 Core-Dienste + 2 Tools) und 100% offline-fähige interaktive `xterm.js`-Konsole. (*Alexander Graf*) |
| **TeamRabbitMQShared.Tests** | Testprojekt | – | Tests für Messaging, Modbus-Mapping, LB05 `SequenceNumber`/`QualityStatus` & Deduplizierung. |
| **TeamInfluxDbShared** | Class Library | InfluxDB `8086` | LB05-Persistenzvertrag (`IInfluxDbPersistence`), `InfluxDbOptions`, `TelemetryPointMapper` & `InfluxDbPersistenceService`. (*Nazar Burdeinyi*) |
| **TeamInfluxDbShared.Tests** | Testprojekt | – | Unit-Tests für InfluxDB-Point-Mapping, Validierung & Retry-Verhalten. (*Nazar Burdeinyi*) |
| **TelemetryPersistenceWorker** | Console App (`BackgroundService`) | RabbitMQ `5672` / InfluxDB `8086` | Eigenständiger, containerisierter LB05-Persistenz-Worker mit `Host.CreateApplicationBuilder`, DI, `run_id`, manueller Queue `q.sim.telemetry.influxdb` & Graceful Shutdown. (*Nikolas Giesen*; Dockerfile/Compose: *Alexander Graf*) |
| **TelemetryPersistenceWorker.Tests** | Testprojekt | – | Unit-Tests für Ack/Nack, ungültiges JSON, DB-Ausfall + 3s Cooldown, `run_id`-Auflösung & DI. (*Nikolas Giesen*) |
| **WebDashboard.Tests** | Testprojekt | – | Unit-Tests für `TelemetryStore` (inkl. `QualityStatus`/`SequenceNumber` & InfluxDB-Health), `DockerContainerService` (11 Core-Dienste inkl. InfluxDB & Worker, Tool-Create, Image-Matching), `DockerTerminalService` (HTTP-101-Upgrade & Non-TTY-Demuxing) und `InfluxDbQueryService` (Flux-CSV-Parsing). |

### 1.2 Interaktions- & Kommunikationsmuster
- **Modbus TCP:** Alle Feldgeräte (`Dual-Port-Charger` auf Port 1502, `Battery` auf 1503, `PV_Simulator` auf 1504, `WindTurbine_Simulator` auf 1505) stellen ihre Messwerte/Betriebszustände über Modbus TCP gemäß LB02-Registerstandard (Holding Register 1–12) sowie gerätespezifischen Registern (13+) bereit.
- **Simulation Master:** Der Master verteilt die gemeinsame virtuelle Zeit über TCP und zeilengetrennte JSON-Nachrichten. PV, Wind, WeatherSimulator und Battery registrieren jeweils eigene Clients auf Basis des Vertrags in `TeamShared`; registrierte Clients nehmen an der Zeitschritt-Barriere teil. Der Master berechnet oder verteilt selbst keine Wetterwerte.
- **REST Minimal API (WeatherProvider) & Push:** `WeatherSimulator` stellt standortgenaue Wetterdaten über HTTP Minimal API (Port 5005) und pro Zeitschritt per HTTP POST Push an registrierte Feldgeräte (`PV_Simulator` Port 6000+, `WindTurbine_Simulator` Port 6100+) bereit. Beide Simulatoren verfügen über einen robusten Offline-Fallback auf interne Modelle.
- **RabbitMQ (Native Anbindung & Gateway):** Alle 4 Feldgeräte (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`) verfügen über eine native Publisher-/Consumer-Anbindung direkt an RabbitMQ (`sim.exchange`, Topic-Routing `sim.telemetry.<deviceType>.<id>` und `sim.commands.<deviceType>.<id>`). Parallel steht weiterhin das `ModbusRabbitMqGateway` zur Verfügung, um reine Modbus-Feldgeräte abzufragen. Der `RabbitMqViewer` abonniert `sim.telemetry.#` und visualisiert alle Simulatoren im einheitlichen Dashboard.
- **Offline-Zeitverhalten:** Wenn der Master nach erfolgreicher Synchronisierung ausfällt, rechnen PV, Wind und WeatherSimulator mit dem zuletzt bekannten Masterstatus und Zeitschritt weiter. Nach Wiederverbindung springen sie auf die aktuelle Masterzeit; ausgefallene Schritte werden nicht nachträglich abgespielt.

### 1.3 Zentrale Einstiegspunkte
- Solution: `dotNET_Programmierung_2026_Aufgabe_02.slnx`
- Registrierung und Shared Libs: `TeamShared/TeamSharedModbus.cs`, `TeamConsoleShared/`
- Master-Start und Taktgeber: `Simulations-Master/Program.cs`, `Simulations-Master/SimulationEngine.cs`, `Simulations-Master/TcpSimulationServer.cs`
- Master-Protokoll und Client-Vertrag: `TeamShared/SimulationProtocol.cs`, `TeamShared/SimulationMaster-Client-Protocol.md`
- Wetter-Datengrundlage: `WeatherSimulator/Data/wetterdaten_salzburg.csv`

### 1.4 WeatherSimulator – Aufbau und Verhalten
- `WeatherSimulator/Program.cs`: Minimal-API-Start, Singleton-Registrierung, CSV-Laden und Routen `GET /`, `GET /api/weather/health` sowie `GET /api/weather?lat={lat}&lon={lon}&time={timestamp}`.
- `WeatherSimulator/Services/WeatherSimulationMasterWorker.cs`: blockiert den ersten HTTP-Start bis eine gültige virtuelle Zeit vom Master empfangen wurde; nach späterem Master-Ausfall bleibt der HTTP-Dienst verfügbar und die Verbindung wird erneut aufgebaut.
- `WeatherSimulator/Services/WeatherCsvParser.cs`: erkennt Komma oder Semikolon, liest die benötigten Spalten `Latitude`, `Longitude`, `Timestamp`, `TemperatureC`, `PrecipitationMm`, `CloudCoverPercent` und `WindSpeedMps`; Zeit und Zahlen werden invariant eingelesen. Fehlerhafte Zeilen werden übersprungen; bei fehlenden Pflichtspalten oder ohne gültige Datensätze schlägt das Laden fehl.
- `WeatherSimulator/Services/WeatherService.cs`: wählt per Haversine den nächstgelegenen Standort, bildet das Datum auf das Referenzjahr ab, begrenzt es auf die Datenreihe und interpoliert die vier Wetterwerte linear. Sonnenstand wird für die originale Anfragezeit und Koordinaten berechnet.
- `WeatherSimulator/Services/SolarPositionCalculator.cs`: berechnet Sonnenazimut und -elevation.
- `WeatherSimulator/Models/`: enthält Wetterdatensatz, Standort-Zeitreihe, CSV-Datensatz, Antwortmodell und Sonnenstand.
- CSV-Bestand bei Analyse: 8.784 Stundenwerte, ein Standort (47.77, 13.09), Zeitraum 2024-01-01 bis 2024-12-31. Die Standortauswahl ist implementiert, kann mit nur einem Standort aber nicht räumlich zwischen Standorten unterscheiden.
- Konfiguration: `WeatherSimulator/appsettings.json` setzt Standardport 5005 und `Data/wetterdaten_salzburg.csv`; `WeatherSimulator/WeatherSimulator.csproj` kopiert die CSV ins Ausgabeverzeichnis.

### 1.5 Simulations-Master – virtuelle Zeit und Client-Kommunikation
- **Einstiegspunkte:** `Simulations-Master/Program.cs` startet `SimulationEngine` und `TcpSimulationServer`. Die virtuelle Startzeit ist standardmäßig `DateTime.UtcNow`; die Simulation startet pausiert.
- **Konfiguration:** TCP-Port über `SIMULATION_MASTER_PORT` (Standard `1510`); anfänglicher Simulationsschritt über `SIMULATION_MASTER_TIME_STEP` (Standard `1s`). Die Konsole steuert Start (`S`), Pause (`P`), Fortsetzen (`R`), Schrittweite (`+`/`-`) und Beenden (`Q`). Verfügbare Schrittweiten: `1s`, `10s`, `1m`, `15m`, `1h`, `2h`, `12h`, `24h`, `7d`.
- **Vertrag:** `TeamShared/SimulationProtocol.cs` definiert `SimulationMessage`, `SimulationEnvironment`, Nachrichtentypen und `ITimeMasterClient`. Die Verbindung ist dauerhaftes TCP; Nachrichten sind UTF-8-JSON, eine Nachricht pro Zeile, JSON-Felder in camelCase. Das Protokoll ist in `TeamShared/SimulationMaster-Client-Protocol.md` beschrieben.
- **Verbindungsablauf:** Der Master sendet beim Verbindungsaufbau eine `Environment`-Nachricht. Der Client kann `EnvironmentRequest` senden und registriert sich mit `Register` und stabiler `StationId`. Nicht registrierte Verbindungen erhalten keine `TimeStep`-Nachrichten und nehmen nicht an der Barriere teil.
- **Zeitschritt-Barriere:** Während die Simulation läuft, sendet der Master ungefähr einmal pro realer Sekunde `TimeStep` mit `Sequence`, `PreviousVirtualTime`, Ziel-`VirtualTime` und `TimeStep`. Der Simulator verarbeitet genau diesen virtuellen Zeitraum und sendet danach `Acknowledgement` mit derselben Sequence und Zielzeit. Erst wenn alle registrierten Clients bestätigt haben, committet der Master den nächsten Zeitpunkt. Clients ohne ACK innerhalb von fünf Sekunden werden getrennt. Bei Pause werden periodisch `Environment`-Snapshots gesendet; sie sind informativ und erfordern keinen ACK.
- **State-Nachrichten:** Ein Client darf `State` mit Leistungs-/Gerätestatus melden. Der aktuelle `TcpSimulationServer` akzeptiert diese Nachricht, verwendet sie aber nicht zur Zeitsteuerung oder für weitere Berechnungen.
- **Vorhandene Clients:** `Battery/Simulation/SimulationMasterClient.cs`, `PV_Simulator/PV_Simulator/Simulation/PvSimulationMasterClient.cs`, `WindTurbine_Simulator/Simulation/WindSimulationMasterClient.cs` und `WeatherSimulator/Services/WeatherSimulationMasterClient.cs` implementieren jeweils `ITimeMasterClient`. Der Vertrag liegt in `TeamShared/SimulationProtocol.cs`; die konkreten TCP-Clients sind nicht als eine gemeinsame Implementierung in `TeamShared` zentralisiert.
- **Integrationsstatus:** PV und Wind verwenden Master-Zeitschritte, bekommen darüber aber nur die virtuelle Zeit und keinen Wetter-Snapshot. Wind berechnet und aktualisiert seine lokale Simulation vor dem ACK und setzt bei Verbindungsverlust mit letztem laufendem Zustand/Zeitschritt fort; beim Reconnect übernimmt es die aktuelle Masterzeit. PV sendet derzeit das ACK vor `AdvanceAndLogAsync` und damit vor dem lokalen Simulationsschritt (siehe Prüfhinweis in Abschnitt 3.1). Der Weather-Worker setzt seine virtuelle Uhr aus Master-Nachrichten; beim ersten Start wird der HTTP-Host erst nach einer gültigen virtuellen Zeit freigegeben. Bei späterem Ausfall bleibt der HTTP-Dienst verfügbar und die Wetteruhr läuft mit dem letzten laufenden Zustand und Zeitschritt weiter. Wetterdaten werden noch nicht an PV oder Wind übertragen.

---

## 2. Getroffene Konventionen & Vereinbarungen

### 2.1 Technologie-Stack
- **Laufzeitumgebung & SDK:** .NET 10.0 (`net10.0`). Eine konkrete C#-Sprachversion ist in `WeatherSimulator.csproj` nicht explizit festgelegt.
- **SDK-Typen:**
  - Simulatoren / Shared: `Microsoft.NET.Sdk`
  - WeatherSimulator: `Microsoft.NET.Sdk.Web` (Minimal API)
- **Projekt-Settings:** `<ImplicitUsings>enable</ImplicitUsings>`, `<Nullable>enable</Nullable>`.
- **Externe Bibliotheken:**
  - Modbus: `EasyModbusTCP.NETCore` (v1.0.0)
  - HTTP Server: ASP.NET Core Minimal APIs (integriert in .NET 10)
  - Konsolen-UI: `Spectre.Console` (v0.57.2)
  - RabbitMQ: `RabbitMQ.Client` (v7.0.0)
  - Tests: `xunit` (v2.9.3; Visual-Studio-Testadapter/`Microsoft.NET.Test.Sdk` ist im Testprojekt nicht referenziert)
- **Master-Port-Dokumentation:** Der Code, das Master-Protokolldokument und `.agents/skills/run-simulators/SKILL.md` verwenden einheitlich den Standardport `1510`.

### 2.2 Spezifikationen für den WeatherSimulator (aus Grill-Me Abstimmung)
1. **JSON-Response-Schema:**
   - Flache, saubere Struktur im JSON-Response:
   ```json
   {
     "latitude": 47.77,
     "longitude": 13.09,
     "timestamp": "2026-10-29T12:00:00Z",
     "temperatureC": 7.5,
     "precipitationMm": 0.0,
     "cloudCoverPercent": 10.0,
     "windSpeedMps": 1.31,
     "azimuth": 178.4,
     "elevation": 24.1
   }
   ```
2. **Multi-Location & Distanzermittlung:**
   - Auswahl des nächstgelegenen Datenpunkt-Standorts aus der CSV über die geodätische **Haversine-Formel** (Großkreisdistanz).
3. **Zeit-Auflösung & Interpolation:**
   - **Lineare Interpolation** der Wetterparameter zwischen den beiden Stundenstützstellen der CSV für die exakt angefragte Minute/Sekunde.
   - **Abbildung auf das Referenzjahr:** Die Implementierung setzt das angefragte Kalenderdatum in das Daten-Referenzjahr um (kein Modulo über den Tag des Jahres); ein 29. Februar wird bei einem Nicht-Schaltjahr auf den 28. Februar gesetzt. Anschließend wird auf den Zeitbereich der Datenreihe begrenzt.
4. **Sonnenstandsberechnung (Astronomie):**
   - Berechnung zur Laufzeit für den *exakten* angefragten Zeitstempel und die Koordinaten (`lat`, `lon`).
   - Konvention:
     - **Azimut:** 0° = Nord, 90° = Ost, 180° = Süd, 270° = West (im Intervall $[0^\circ, 360^\circ)$).
     - **Elevation:** 0° am Horizont, 90° im Zenit (negative Werte bei Nacht/unterhalb Horizont).
5. **Netzwerk & Ports:**
   - HTTP Server läuft auf Port `5005` (`http://localhost:5005`).
6. **Dateipfade:**
   - Die CSV-Daten liegen unter `WeatherSimulator/Data/wetterdaten_salzburg.csv` und werden beim Build in das Ausgabeverzeichnis kopiert.
7. **Konsolenausgabe:**
   - Vorerst schlichte und übersichtliche Terminal-Ausgabe (Startup-Infos, Port, geladene Datenpunkte, schlanke Request-Logs); spätere Migration auf Spectre.Console vorbereitet.

### 2.3 Vereinbarungen zur Master-Zeit und Wetterdaten-Integration
- **Implementiert:** Der `WeatherSimulator` pusht Wetterdaten pro Simulationszeitschritt via HTTP POST an registrierte Feldgeräte (`PV_Simulator` und `WindTurbine_Simulator`).
- **Callback-Empfänger:** `WeatherCallbackReceiver` (in `TeamShared.Weather`) startet dynamisch ab Port `6000` (PV) bzw. `6100` (Wind) mit automatischer Suche nach freien Ports.
- **Auto-Registrierung:** Beim Start meldet jedes Feldgerät über `POST /api/weather/register` seine `DeviceId`, den `DeviceType`, die Callback-URL sowie die Koordinaten an den `WeatherSimulator` (`WeatherClientRegistry`).
- **Synchronisation & ACK-Reihenfolge:** Bei jedem Master-`TimeStep` pusht `WeatherSimulationMasterWorker` via `WeatherSnapshotPusher` den Wetter-Snapshot für die Ziel-`VirtualTime` an alle angemeldeten Empfänger und sendet anschließend sein ACK. PV und Wind warten auf den Snapshot für diese Zielzeit, berechnen ihren Zustand (PV: Einstrahlung & Leistung, Wind: Windgeschwindigkeit als Basis plus Rauschen) und senden erst danach ihr Master-ACK.
- **Offline-Fallback:** Sollte der Wetter-Push ausbleiben (z. B. Timeout nach 3s), nutzen PV und Wind ihr lokales Fallback-Modell (`WeatherEngine` bzw. Sinus-Windkurve) weiter.

### 2.4 LB05-Anforderungen: Upstream-Telemetrie & Standalone Persistence Worker
- **Upstream-Qualität & Sequenznummer (Teil 1):**
  - `DeviceTelemetryMessage` überträgt pro Gerät eine monoton steigende 64-Bit-`SequenceNumber` und den kanonischen `QualityStatus` (`GOOD`, `BOOTING`, `ERR`, `P`, `T_UNCERT`, `W_UNCERT` sowie alle dokumentierten Kombinationen bis `ERR_P_T_W_UNCERT`, definiert in `TeamShared/TelemetryQualityStatus.cs`).
  - Die LB02-Holding-Register `1–12` bleiben unberührt; Register `30–34` bilden den additiven LB05-Metadatenblock (`SequenceNumber_Word0..3`, `QualityFlags` mit `MetadataPresent`-Bit).
  - **Single-Telemetry-Source-Regel:** Über `SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false` (Standard) publizieren Feldgeräte nicht parallel direkt an RabbitMQ. Das `ModbusRabbitMqGateway` fungiert als einzige Telemetriequelle und dedupliziert über `TelemetryPublishDeduplicator` identische `(DeviceId, VirtualTime, QualityStatus)`-Polls.
- **Standalone Persistence Worker (Teil 2):**
  - `TelemetryPersistenceWorker` nutzt `Microsoft.Extensions.Hosting` (`Host.CreateApplicationBuilder`), registriert `InfluxDbOptions` und `IInfluxDbPersistence` (`InfluxDbPersistenceService`) im DI-Container und injiziert sie in den `BackgroundService` `TelemetryPersistenceService`.
  - **`run_id`-Konfiguration:** CLI `--run-id <value>` / `--run-id=<value>`, Fallback auf Environment-Variable `SIMULATION_RUN_ID`, sonst UTC-Zeitstempel `run-yyyyMMdd-HHmmssZ`.
  - **Dedizierter RabbitMQ-Consumer (Option B):** Eigener Consumer auf der durablen Queue `q.sim.telemetry.influxdb` (Exchange `sim.exchange`, Topic `sim.telemetry.#`, `x-max-length: 50`, `x-overflow: "drop-head"`, `BasicQos(0, 1, false)`, `autoAck: false`), sodass `RabbitMqViewer` und `WebDashboard` unabhängig auf ihren eigenen Queues weiterempfangen.
  - **Fehlerbehandlung & Graceful Shutdown:** `BasicAck` erst nach erfolgreichem `WriteTelemetryAsync`; ungültiges JSON oder Validierungsfehler (`InvalidTelemetryException`/`ArgumentException`) werden mit `BasicNack(requeue: false)` verworfen; DB-Schreibfehler nach internen Retries führen zu `BasicNack(requeue: true)` + 3 s Cooldown. Bei `Ctrl+C`/`SIGTERM` werden Consumer sauber abgemeldet, laufende Nachrichten innerhalb des Drain-Timeouts abgeschlossen und Channel/Connection geordnet geschlossen.

---

## 3. Handover- & Fortsetzungsstrategie

### 3.1 Aktueller Stand (Status Quo)
- `Simulations-Master` ist implementiert: TCP-Server mit JSON-Zeilenprotokoll, virtueller Uhr, Start/Pause/Fortsetzen, konfigurierbarer Schrittweite und ACK-Barriere für registrierte Clients.
- Der gemeinsame Vertrag `ITimeMasterClient` liegt in `TeamShared/SimulationProtocol.cs`.
- **Wetterdaten-Push:** Vollständig implementiert und getestet:
  - `TeamShared/Weather/`: `DeviceWeatherRegistration`, `WeatherSnapshotDto`, `WeatherCallbackReceiver`
  - `WeatherSimulator/`: `WeatherClientRegistry`, `WeatherSnapshotPusher`, Endpunkt `POST /api/weather/register` und `GET /api/weather/clients`
  - `PV_Simulator/`: Dynamischer Callback-Empfänger ab Port 6000, ACK-Reihenfolge korrigiert (erst rechnen, dann ACK), Nutzung von realem Sonnenstand und Bewölkung mit lokalem Fallback.
  - `WindTurbine_Simulator/`: Dynamischer Callback-Empfänger ab Port 6100, konfigurierbare Koordinaten (Salzburg-Default: 47.77, 13.09), Windberechnung mit realer Windgeschwindigkeit plus Turbulenzrauschen mit lokalem Fallback.
- **PV Modbus-TCP-Server (Port 1504):**
  - Implementiert via `PvModbusService` mit LB02-Holding-Registern 1–12 (OperatingState, ErrorCode, ActivePower in Watt, CumulativeEnergy in kWh, VirtualTime Unix-Timestamp, OnOffState) sowie Registern 13–18 für PV-Metriken (Irradiance, Temperature, CloudCover).
- **RabbitMQ Telemetrie-Pipeline (Native Anbindung & Gateway-Polling):**
  - Alle 4 Feldgeräte (Charger `charger-1`, Battery `battery-1`, PV `pv-1`, Wind `wind-1`) publizieren native Telemetriedaten (`DeviceTelemetryMessage`) und verarbeiten Fernsteuerbefehle (`SetPowerLimit`, `ResetFault`, `TriggerFault`).
  - `ModbusRabbitMqGateway`: Weiterhin voll funktionsfähig als Ausweich-Bridge für alle 4 Feldgeräte (Charger `1502`, Battery `1503`, PV `1504`, Wind `1505`).
  - `ModbusTelemetryMapper`: Vollständige Extraktion der allgemeinen Register (1–12) sowie feldspezifischer Werte für PV (Einstrahlung, Temperatur, Bewölkung) und Wind (Windgeschwindigkeit, Rotor-RPM, Pitch-Winkel).
  - `RabbitMqViewer`: Visualisiert Live-Telemetrie aller Simulatoren (Charger, Battery, PV mit 100 kW Skala, Wind mit 3000 kW Skala).
- **Opt-in CSV-Logging & Vereinheitlichte Console UI:**
  - `TeamShared/SimulationLoggingConfig.cs`: Zentrales Opt-in CSV-Logging (`SIMULATION_CSV_LOGGING=true` → `logs/<simulator>/<datei>.csv`, oder Basisverzeichnis via `SIMULATION_LOG_DIR`). Standardmäßig deaktiviert, damit keine unerwünschten `logs/`- oder `data/`-Ordner entstehen.
  - `TeamConsoleShared`: Alle 8 Live-Konsolenapplikationen nutzen nun einheitlich `SimulationDashboard`, `SimulationHeader` (`TickDuration` im Format `1 Tick = <Dauer>`), `WithNotice(...)` für Tastenrückmeldungen ohne rohe `Console.WriteLine`-Ausgaben, `GaugeBar.AdaptiveBarWidth(...)` sowie sauberes First-Frame-Clearing via `SimulationTheme.MarkScreenDirty()`.
- **Docker-Vollcontainerisierung (`docker-compose.yml`):** Alle **11 Kerndienste** (`rabbitmq`, `influxdb`, `simulations-master`, `weather-simulator`, `dual-port-charger`, `battery`, `pv-simulator`, `windturbine-simulator`, `modbus-rabbitmq-gateway`, `telemetry-persistence-worker`, `web-dashboard`) sowie die beiden interaktiven Werkzeuge (`rabbitmq-viewer`, `modbus-diagnose-client` unter `profiles: ["tools"]`) sind containerisiert (Multi-Stage .NET 10 Dockerfiles, Headless-Auto-Start, TTY-Support, Container-DNS-Konfiguration und `influxdb:2.9.1` mit Retention `0` & automatischem DBRP-Mapping).
- **Web Dashboard, InfluxDB-History & Interaktive Container-Konsole (`WebDashboard`, Port `8080`):**
  - ASP.NET Core .NET 10 Web-Applikation mit SignalR Live-Hub (`/hubs/dashboard`), RabbitMQ-Telemetrie-Deduplizierung, LB05 `QualityStatus`/`SequenceNumber`-Anzeige, Remote-Steuerung aller Feldgeräte sowie des `Simulations-Master` (`MasterRabbitMqBridge` via `sim.master.status` & `sim.commands.master.#`).
  - **InfluxDB-Integration (`InfluxDbQueryService`):** Leichtgewichtiger HTTP-/Flux-Client ohne Zusatzpakete für periodischen `/health`-Check (Topbar-Pill `InfluxDB` + Quick-Links auf `:8086`), `GET /api/history/runs`, `GET /api/history/runs/{runId}` sowie den Tab **History & Persistence** (Auswahl gespeicherter `run_id`s, historischer Canvas-Leistungs-Chart und Geräte-Zusammenfassung mit Quality-Verteilung).
  - Direkte Docker-Engine-Integration über `/var/run/docker.sock` (`DockerContainerService`) zur Verwaltung aller 11 Core-Container (inkl. `influxdb` & `telemetry-persistence-worker`, mit Schutz der Basis-Infrastruktur bei *Stop Simulators* und Selbstschutz für `web-dashboard`) sowie On-Demand-Tool-Containern (`POST /api/tools/{service}/activate` & `/deactivate`).
  - Interaktive Browser-Konsole (`DockerTerminalService` + lokal gebündeltes `xterm.js` & `addon-fit` unter `wwwroot/vendor/xterm/` — 100% offline im Docker-Image): WebSocket-Bridge (`/ws/containers/{idOrName}/terminal?mode=attach|exec`) für Tools- und Core-Container mit **App Console (`attach`)** (PTY-Resize + Non-TTY-Demultiplexing) und **Shell (`exec` `/bin/sh`)**.
- **Tests & Build:** Vollständiger Solution-Build (`dotNET_Programmierung_2026_Aufgabe_02.slnx`, 24 Projekte) baut mit 0 Fehlern. Alle 9 Test-Suites bestehen vollständig (193/193 Tests: `TelemetryPersistenceWorker.Tests` 15/15, `TeamRabbitMQShared.Tests` 23/23, `TeamInfluxDbShared.Tests` 10/10, `Dual-Port-Charger.Tests` 27/27, `Battery.Tests` 34/34, `WindTurbine_Simulator.Tests` 35/35, `Simulations-Master.Tests` 29/29, `WeatherSimulator.IntegrationTests` 8/8, `WebDashboard.Tests` 12/12).

### 3.2 Wartung & Ausblick
- Simulatoren und Gateway sind betriebsbereit und können nun mit der geordneten Startreihenfolge ausgeführt werden.
- Alle Feldgeräte erfüllen die LB02-Spezifikation und integrieren sich nahtlos in die RabbitMQ- und Master-Architektur.
