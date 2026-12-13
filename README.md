# ⚡ Energy Twin 2026 – Verteiltes Simulationssystem (Team Echo / Team 01)

[![.NET 10.0](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat&logo=dotnet)](https://dotnet.microsoft.com/)
[![C# 13/14](https://img.shields.io/badge/C%23-13%2F14-239120?style=flat&logo=csharp)](https://docs.microsoft.com/dotnet/csharp/)
[![RabbitMQ AMQP](https://img.shields.io/badge/RabbitMQ-AMQP%200--9--1-FF6600?style=flat&logo=rabbitmq)](https://www.rabbitmq.com/)
[![Modbus TCP](https://img.shields.io/badge/Modbus-TCP%20(Ports%201502--1505)-00599C?style=flat)](https://modbus.org/)
[![Spectre.Console](https://img.shields.io/badge/UI-Spectre.Console-blue?style=flat)](https://spectreconsole.net/)
[![Build Status](https://img.shields.io/badge/Build-0%20Errors%20%7C%20Passing-brightgreen?style=flat)](dotNET_Programmierung_2026_Aufgabe_02.slnx)
[![Tests Passing](https://img.shields.io/badge/Tests-193%2F193%20Passing-success?style=flat)](TelemetryPersistenceWorker.Tests/)

**Energy Twin 2026** ist ein industrienahes, verteiltes Simulationssystem und ein digitaler Zwilling eines modernen Microgrids mit erneuerbaren Erzeugern, Großspeichern und DC-Ladeinfrastruktur. Entwickelt als verteilte .NET 10 Multi-Prozess-Architektur für die Lehrveranstaltung *.NET Programmierung für industrienahe Anwendungen* (Leistungsbeurteilungen **LB02**, **LB03** & **LB05**).

Das System simuliert physikalische Prozesse in Echtzeit über eine gemeinsame virtuelle Simulationszeit, unterstützt standortgenaue Wetterdaten aus Realdatensätzen, bietet standardisierte Feldbusse (Modbus TCP) sowie skalierbares Event-Messaging (RabbitMQ Topic Pub/Sub) und wird über reaktive Spectre.Console Dashboards visualisiert.

---

## 📑 Inhaltsverzeichnis

- [Systemarchitektur & Kommunikationsschichten](#-systemarchitektur--kommunikationsschichten)
- [Module & Verantwortlichkeiten](#-module--verantwortlichkeiten)
- [Netzwerk-, Port- & Register-Matrix](#-netzwerk--port---register-matrix)
  - [Port-Übersicht](#port-übersicht)
  - [Modbus LB02 Registerbelegung (Holding Register 1–12)](#modbus-lb02-registerbelegung-holding-register-112)
  - [Gerätespezifische Register (13+)](#gerätespezifische-register-13)
  - [RabbitMQ Routing-Key Konventionen](#rabbitmq-routing-key-konventionen)
- [Voraussetzungen & Vorbereitung](#-voraussetzungen--vorbereitung)
- [Schnellstart & Ausführung](#-schnellstart--ausführung)
  - [Option A: Automatisierter Start aller Komponenten (Empfohlen)](#option-a-automatisierter-start-aller-komponenten-empfohlen)
  - [Option B: Manuelle 4-Phasen-Inbetriebnahme](#option-b-manuelle-4-phasen-inbetriebnahme)
- [Tastatursteuerung & Interaktive Hotkeys](#-tastatursteuerung--interaktive-hotkeys)
- [Automatisierte Tests & Qualitätssicherung](#-automatisierte-tests--qualitätssicherung)
- [Projektstruktur & Weiterführende Dokumentation](#-projektstruktur--weiterführende-dokumentation)

---

## 🏛️ Systemarchitektur & Kommunikationsschichten

Das System besteht aus voneinander isolierten, autonomen .NET 10 Prozessen, die über vier orthogonale Protokolle miteinander interagieren:

```
                                ┌────────────────────────┐
                                │   Simulations-Master   │ (Zentraler Taktgeber & Barriere)
                                │       (TCP 1510)       │
                                └───────────┬────────────┘
                                            │ Virtuelle Zeit & Zeitschritte
         ┌──────────────────────────────────┼──────────────────────────────────┐
         ▼                                  ▼                                  ▼
 ┌─────────────────┐             ┌─────────────────────┐             ┌─────────────────────┐
 │ WeatherSimulator│             │   PV_Simulator      │             │WindTurbine_Simulator│
 │   (HTTP 5005)   │───Push─────►│ (Modbus TCP 1504)   │   ┌Push────►│ (Modbus TCP 1505)   │
 └─────────────────┘  (Callbacks)│ (Callback ab 6000)  │   │(Callbacks│(Callback ab 6100)  │
         │                       └──────────┬──────────┘   │         └──────────┬──────────┘
         │                                  │              │                    │
         │         ┌────────────────────────┼──────────────┴────────────────────┘
         │         │                        │
         │         ▼                        ▼
         │   ┌───────────────┐        ┌───────────────┐
         │   │Dual-Port-Charg│        │    Battery    │
         │   │(Modbus 1502)  │        │ (Modbus 1503) │
         │   └───────┬───────┘        └───────┬───────┘
         │           │                        │
         └───────────┼────────────────────────┘
                     ▼ (Modbus Polling)
         ┌─────────────────────────┐
         │  ModbusRabbitMqGateway  │
         └───────────┬─────────────┘
                     ▼ (sim.exchange)
         ┌─────────────────────────┐
         │     RabbitMQ Broker     │ (Port 5672)
         └───────────┬─────────────┘
                     ▼ (sim.telemetry.#)
         ┌─────────────────────────┐
         │     RabbitMqViewer      │ (Echtzeit-Dashboard)
         └─────────────────────────┘
```

### Die 4 Protokoll-Schichten im Detail:

1. **Virtuelle Zeit & Taktung (Master-TCP `1510`):**
   * Der `Simulations-Master` koordiniert die globale Simulationszeit und Schrittweite (`1s` bis `7d`).
   * Simulatoren melden sich mit stabiler Station-ID an (`ITimeMasterClient`), empfangen `TimeStep`-Nachrichten (UTF-8-JSON, zeilengetrennt) und bestätigen mit `Acknowledgement` (**Zeitschritt-Barriere**). Erst nach Eingang aller Bestätigungen schaltet der Master den Zeitschritt weiter.
   * Fällt der Master temporär aus, rechnen die Geräte mit dem letzten Zustand autark weiter und resynchronisieren sich nahtlos beim Wiederverbinden.

2. **Realdaten-Wetterdienst & HTTP-Push (`HTTP 5005` & Callbacks ab `6000` / `6100`):**
   * Der `WeatherSimulator` liest 8.784 Stunden realer Salzburger Wetterdaten (CSV) ein, wählt per Haversine-Formel den nächsten Standort, interpoliert linear zwischen Stützstellen und berechnet astronomische Sonnenstände (Azimut & Elevation).
   * PV und Wind melden sich dynamisch per Callback (`POST /api/weather/register`) an und erhalten pro Zeitschritt Wetter-Snapshots (mit automatischem lokalem Offline-Fallback bei Verbindungsverlust).

3. **Feldbusebene (Modbus TCP Ports `1502–1505`):**
   * Jeder Feldgeräte-Simulator betreibt einen Modbus TCP-Server auf einem unprivilegierten Port (1502–1505) mit standardisiertem **LB02 Holding-Register-Layout (1–12)** (Status, Fehlercode, Wirkleistung in Watt, kumulierte Energie in kWh, Zeitstempel, Sollwerte), gerätespezifischen Registern (13+) sowie dem additiven **LB05-Metadatenblock (30–34)** für `SequenceNumber` und `QualityFlags`.

4. **Messaging, Telemetrie & Persistenz (RabbitMQ `5672` / Exchange `sim.exchange` → InfluxDB `8086`):**
   * **Single-Telemetry-Source-Regel:** Im Standardbetrieb (`SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false`) publiziert ausschließlich das `ModbusRabbitMqGateway` Telemetrie auf `sim.exchange` (mit `TelemetryPublishDeduplicator` zur Unterdrückung von Polling-Duplikaten). Die Feldgeräte behalten ihren nativen Command-Consumer (`sim.commands.#`) und können bei Bedarf per Flag auf direktes Publishing umgestellt werden.
   * `RabbitMqViewer` und `WebDashboard` empfangen auf eigenen ephemeren Queues (`sim.telemetry.#`), während der eigenständige **`TelemetryPersistenceWorker`** über die durable Queue `q.sim.telemetry.influxdb` (`x-max-length: 50`, `x-overflow: "drop-head"`, `prefetch=1`, `autoAck=false`) alle Telemetriepunkte über `IInfluxDbPersistence` in **InfluxDB 2.9.1** (`sensordata`) schreibt.

---

## 👥 Module & Verantwortlichkeiten

Die Systementwicklung wurde im Team partnerschaftlich nach klaren Modulgrenzen aufgeteilt:

| Modul / Projekt | Typ | Port / Endpunkt | Kurzbeschreibung & Kernfunktionen | Hauptverantwortung |
| :--- | :--- | :--- | :--- | :--- |
| **`TeamShared`** | Class Library | – | Gemeinsame Modbus-Wrapper (`FieldDeviceModbusServer`), `CommonRegisterMap` (1–12), Master-Protokoll (`ITimeMasterClient`) und Weather-Push-Infrastruktur (`WeatherCallbackReceiver`). | *Alexander Graf* |
| **`TeamConsoleShared`** | Class Library | – | Wiederverwendbares UI-Framework mit Spectre.Console (`SimulationTheme`, `SimulationDashboard`, `StatusBadge`, `GaugeBar`, `LiveSimulationView`). | *Alexander Graf* |
| **`TeamRabbitMQShared`** | Class Library | – | Robuste Messaging-Infrastruktur mit brokerresilientem `RabbitMqPublisher` & `RabbitMqConsumer`, DTOs (`DeviceTelemetryMessage`, `DeviceCommandMessage`) und `ModbusTelemetryMapper`. | *Alexander Graf* |
| **`Dual-Port-Charger`** | Console App | Modbus `1502`, Master-TCP `1510`, RabbitMQ | 2-Port DC-Schnellladestation (300 kW, Dynamic Load Balancing, realistische Ladekurven für Porsche Taycan, Tesla Model S/Y, VW ID.4, Störungslogik, native RabbitMQ Pub/Sub). | *Alexander Graf* |
| **`ModbusRabbitMqGateway`**| Console App | Modbus Client, RabbitMQ Pub/Sub | Modbus-Polling-Bridge für alle 4 Feldgeräte (Ports 1502–1505) mit kontinuierlicher Übersetzung in JSON-Telemetrie und Befehlsweiterleitung. | *Alexander Graf* |
| **`RabbitMqViewer`** | Console App | RabbitMQ Consumer | Interaktiver Live-Monitor mit Spectre.Console-Dashboard für Leistungs-, Energie- und Statusverläufe aller Simulatoren in Echtzeit. | *Alexander Graf* |
| **`ModbusDiagnoseClient`** | Console App | Modbus TCP Client | Interaktives Diagnose- und Testwerkzeug zum Auslesen beliebiger Modbus-Register, Schreiben von Setpoints und Quittieren von Fehlern. | *Alexander Graf* |
| **`WebDashboard`** | Web App (ASP.NET Core + SignalR) | HTTP/WS `8080`, Docker Socket, InfluxDB `8086` | Container-Orchestrierung (11 Core-Dienste inkl. InfluxDB & Persistence Worker + 2 Tools), Live-Telemetrie & Energiebilanz (inkl. LB05 `QualityStatus`/`SequenceNumber`), Remote-Steuerung, **History & Persistence**-Tab (InfluxDB-Runs & Zeitreihen) sowie 100% offline-fähige `xterm.js`-Konsole. | *Alexander Graf* |
| **`Simulations-Master`** | Console App | TCP `1510`, RabbitMQ | Zentraler Taktgeber & Synchronisations-Engine mit Zeitschritt-Barriere, flexibler Schrittweitensteuerung (`1s` bis `7d`), Tastatur-Steuerung sowie RabbitMQ-Remote-Steuerung (`MasterRabbitMqBridge`). | *Nazar Burdeinyi* |
| **`Battery`** | Console App | Modbus `1503`, Master-TCP `1510`, RabbitMQ | Großbatteriespeicher (10 kWh, 3 kW Laden / 18 kW Entladen, SOC-Tracking, automatisches Tagesprofil mit Solar- und Netzladung, manuelle Laststeuerung). | *Nazar Burdeinyi* |
| **`WeatherSimulator`** | Web Minimal API | HTTP `5005`, Master-TCP `1510` | Realdaten-Wetterdienst (8.784 Stunden Salzburg CSV), Haversine-Distanz, lineare Interpolation, astronomischer Sonnenstand, HTTP REST & Snapshot-Push an PV/Wind. | *Nikolas Giesen* |
| **`PV_Simulator`** | Console App | Modbus `1504`, Master-TCP `1510`, HTTP `6000+`, RabbitMQ | Photovoltaikanlage (Solarstrahlung, Neigung, Azimut, Modul-/Wechselrichtermodell, Schneebedeckung, Wetter-Push-Integration mit lokalem Fallback). | *Nikolas Giesen* |
| **`WindTurbine_Simulator`**| Console App | Modbus `1505`, Master-TCP `1510`, HTTP `6100+`, RabbitMQ | Windkraftanlage (Vestas V90 3 MW, aerodynamisches Modell, Rotordrehzahl, Pitch-Winkel, Turbulenzmodell, Wetter-Push-Integration mit lokalem Fallback). | *Nikolas Giesen* |
| **`TeamRabbitMQShared.Tests`**| Testprojekt | – | 23 automatisierte Unit- und Integrationstests für Telemetrie-Mapping, LB05 `SequenceNumber`/`QualityStatus`, Deduplizierung, Routing-Keys, Logging und Weather-Push. | *Alexander Graf / Nikolas Giesen* |
| **`TeamInfluxDbShared`** | Class Library | – | LB05-Persistenzvertrag (`IInfluxDbPersistence`), `InfluxDbOptions`, `TelemetryPointMapper` & `InfluxDbPersistenceService` (`InfluxDB.Client`). | *Nazar Burdeinyi* |
| **`TeamInfluxDbShared.Tests`**| Testprojekt | – | 10 automatisierte Unit-Tests für InfluxDB-Mapping, Validierung, Retry-Verhalten & Fehlerpropagation. | *Nazar Burdeinyi* |
| **`TelemetryPersistenceWorker`** | Console App (`BackgroundService`) | RabbitMQ `5672`, InfluxDB `8086` | Eigenständiger LB05-Persistenz-Worker mit `Host.CreateApplicationBuilder`, DI, `run_id`-Auflösung, manueller Queue `q.sim.telemetry.influxdb`, Ack/Nack + 3 s Cooldown & Graceful Shutdown. | *Nikolas Giesen* |
| **`TelemetryPersistenceWorker.Tests`** | Testprojekt | – | 15 automatisierte Unit-Tests für Ack/Nack-Strategie, ungültiges JSON, DB-Ausfall + Cooldown, `run_id`-Parsing & DI-Auflösung. | *Nikolas Giesen* |
| **`Battery.Tests`** | Testprojekt | – | 34 automatisierte Tests für Batteriemodell, Hardware-Grenzwerte, AutoScenario & SimulationHistory. | *Nazar Burdeinyi* |
| **`Simulations-Master.Tests`** | Testprojekt | – | 29 automatisierte Tests für virtuelle Uhr, TCP-Server, Zeitschritt-Barriere, E2E-Integration & `MasterRabbitMqBridge`. | *Nazar Burdeinyi* |
| **`WindTurbine_Simulator.Tests`** | Testprojekt | – | 35 automatisierte Tests für Aerodynamikmodell, Pitch/RPM, Energieberechnung & Master-Client-Protokoll. | *Nikolas Giesen* |
| **`WeatherSimulator.IntegrationTests`** | Testprojekt | – | 8 automatisierte HTTP-Integrationstests gegen den echten Kestrel-Wetterserver. | *Nikolas Giesen* |
| **`Dual-Port-Charger.Tests`** | Testprojekt | – | 27 automatisierte Tests für Ladekurven-Interpolation, Port-Physik, Dynamic Load Balancing und Störungsmanagement. | *Alexander Graf* |
| **`WebDashboard.Tests`** | Testprojekt | – | 12 automatisierte Unit-Tests für Telemetrie-Deduplizierung, `QualityStatus`/`SequenceNumber`, Energiebilanz, Docker-Container-Katalog (inkl. InfluxDB & Worker), Tool-Image-Auflösung, WebSocket-Terminal-Demuxing und InfluxDB-Flux-CSV-Parsing (`InfluxDbQueryService`). | *Alexander Graf* |

### 🏆 LB05 Aufgabenverteilung & Teambeiträge (Persistenz & Upstream-Telemetrie)

| Teammitglied | LB05-Schwerpunkt & Beiträge |
| :--- | :--- |
| **Nazar Burdeinyi** | InfluxDB `2.9.1` Docker-Compose-Service & `init-dbrp.sh` (Retention `0`, DBRP `sensordata.autogen`), InfluxDB-Schema-Design, `TeamInfluxDbShared` (`IInfluxDbPersistence`, `InfluxDbOptions`, `TelemetryPointMapper`, `InfluxDbPersistenceService`), `TeamInfluxDbShared.Tests` (10/10), Basis-Doku & Basis-Abfragen (`docs/tutorial-influxdb.md`, `docs/influxdb-queries.*`). |
| **Nikolas Giesen** | **Teil 1 (Upstream-Telemetrie):** `TelemetryQualityStatus` (17 kanonische Zustände), LB02-kompatible Modbus-Metadatenregister `30–34` in allen 4 Feldgeräten & `ModbusTelemetryMapper`, Single-Telemetry-Source-Regel (`SIMULATION_DIRECT_RABBITMQ_TELEMETRY=false` + `TelemetryPublishDeduplicator`), 7 neue Tests in `TeamRabbitMQShared.Tests`.<br>**Teil 2 (Persistence Worker & E2E):** `TelemetryPersistenceWorker` (`Host.CreateApplicationBuilder`, DI, `run_id`, Option-B Queue `q.sim.telemetry.influxdb`, Ack/Nack + 3 s Cooldown, Graceful Shutdown), `TelemetryPersistenceWorker.Tests` (15/15), [`docs/lb05-e2e-verification.md`](docs/lb05-e2e-verification.md) & Vervollständigung der LB05-Dokumentation. |
| **Alexander Graf** | Gemeinsame Basis-Infrastruktur (`TeamShared`, `TeamConsoleShared`, `TeamRabbitMQShared`, `ModbusRabbitMqGateway`, `RabbitMqViewer`), `Dual-Port-Charger`, Containerisierung von `TelemetryPersistenceWorker` ([Dockerfile](TelemetryPersistenceWorker/Dockerfile) & `docker-compose.yml`) sowie vollständige InfluxDB-/LB05-Integration im `WebDashboard` (Core-Orchestrierung aller 11 Dienste, `InfluxDB`-Health, `QualityStatus`/`SequenceNumber`-Badges, `InfluxDbQueryService` & **History & Persistence**-Tab, `WebDashboard.Tests` 12/12). |

### 🐳 Vollständige Docker-Containerisierung (`docker-compose.yml`)

Alle Dienste und Werkzeuge des Energy Twin Systems sind containerisiert und über das zentrale [`docker-compose.yml`](docker-compose.yml) orchestriert:

| Dienst / Compose-Service | Container-Name | Dockerfile / Image | Gemappte Ports | Modus / Start |
| :--- | :--- | :--- | :--- | :--- |
| **`rabbitmq`** | `energy-twin-rabbitmq` | `rabbitmq:3.13-management-alpine` | `5672:5672`, `15672:15672` | Standard (`docker compose up -d`) |
| **`influxdb`** | `energy-twin-influxdb` | `influxdb:2.9.1` | `8086:8086` | Standard (`docker compose up -d`), Retention `0`, automatisches DBRP-Mapping |
| **`simulations-master`** | `energy-twin-simulations-master` | [Simulations-Master/Dockerfile](Simulations-Master/Dockerfile) | `1510:1510` | Standard, `SIMULATION_MASTER_AUTO_START=true`, TTY |
| **`weather-simulator`** | `energy-twin-weather-simulator` | [WeatherSimulator/Dockerfile](WeatherSimulator/Dockerfile) | `5005:5005` | Standard (`aspnet:10.0`), Salzburg-CSV, TTY |
| **`dual-port-charger`** | `energy-twin-dual-port-charger` | [Dual-Port-Charger/Dockerfile](Dual-Port-Charger/Dockerfile) | `1502:1502` | Standard, Auto-Modus, TTY |
| **`battery`** | `energy-twin-battery` | [Battery/Dockerfile](Battery/Dockerfile) | `1503:1503` | Standard, `BATTERY_AUTO_START=true`, TTY |
| **`pv-simulator`** | `energy-twin-pv-simulator` | [PV_Simulator/Dockerfile](PV_Simulator/Dockerfile) | `1504:1504`, `6000:6000` | Standard, `PV_AUTO_START=true` & Weather-Push, TTY |
| **`windturbine-simulator`** | `energy-twin-windturbine` | [WindTurbine_Simulator/Dockerfile](WindTurbine_Simulator/Dockerfile) | `1505:1505`, `6100:6100` | Standard, `WIND_AUTO_START=true` & Weather-Push, TTY |
| **`modbus-rabbitmq-gateway`** | `energy-twin-modbus-gateway` | [ModbusRabbitMqGateway/Dockerfile](ModbusRabbitMqGateway/Dockerfile) | *(internes Polling)* | Standard, pollt alle 4 Feldgeräte-Container, TTY |
| **`telemetry-persistence-worker`** | `energy-twin-persistence-worker` | [TelemetryPersistenceWorker/Dockerfile](TelemetryPersistenceWorker/Dockerfile) | *(AMQP → InfluxDB)* | Standard (`depends_on` RabbitMQ & InfluxDB `healthy`), schreibt in Bucket `sensordata` |
| **`web-dashboard`** | `energy-twin-web-dashboard` | [WebDashboard/Dockerfile](WebDashboard/Dockerfile) | `8080:8080` | Standard, Live-UI, **History & Persistence**-Tab (InfluxDB), Docker-Socket-Steuerung & Web-Konsole |
| **`rabbitmq-viewer`** | `energy-twin-rabbitmq-viewer` | [RabbitMqViewer/Dockerfile](RabbitMqViewer/Dockerfile) (`energy-twin-rabbitmq-viewer:latest`) | *(interaktive TUI)* | Profil `tools` — direkt über Web-Dashboard aktivierbar oder via CLI |
| **`modbus-diagnose-client`** | `energy-twin-modbus-diagnose` | [ModbusDiagnoseClient/Dockerfile](ModbusDiagnoseClient/Dockerfile) (`energy-twin-modbus-diagnose:latest`) | *(interaktive CLI)* | Profil `tools` — direkt über Web-Dashboard aktivierbar oder via CLI |

---

## 🔌 Netzwerk-, Port- & Register-Matrix

### Port-Übersicht

| Port | Protokoll | Komponente | Beschreibung |
| :---: | :---: | :--- | :--- |
| **`8080`** | HTTP / SignalR / WS | `WebDashboard` | Zentrales Web-Dashboard, Live-Energiebilanz, Container-Orchestrierung & Interaktive Konsole (`http://localhost:8080`) |
| **`1510`** | TCP (JSON Lines) | `Simulations-Master` | Globaler Zeittakt, Registrierung von `ITimeMasterClient`, Zeitschritt-Barriere |
| **`5005`** | HTTP REST | `WeatherSimulator` | Wetterdaten-Minimal-API (`GET /api/weather`, `POST /api/weather/register`) |
| **`6000+`**| HTTP POST | `PV_Simulator` | Dynamischer Callback-Port für Wetterdaten-Push |
| **`6100+`**| HTTP POST | `WindTurbine_Simulator`| Dynamischer Callback-Port für Wetterdaten-Push |
| **`1502`** | Modbus TCP | `Dual-Port-Charger` | Schnellladestation (Unit ID 1) |
| **`1503`** | Modbus TCP | `Battery` | Batteriespeicher (Unit ID 1) |
| **`1504`** | Modbus TCP | `PV_Simulator` | PV-Anlage (Unit ID 1) |
| **`1505`** | Modbus TCP | `WindTurbine_Simulator`| Windkraftanlage (Unit ID 1) |
| **`5672`** | AMQP | `RabbitMQ Broker` | Messaging Broker für Telemetrie und Befehle |
| **`15672`**| HTTP Web UI | `RabbitMQ Management` | Web-Verwaltungskonsole (Standard-Login: `guest` / `guest`) |
| **`8086`** | HTTP API / UI | `InfluxDB 2.9.1` | Zeitreihen-Datenbank (`org=dotnet`, `bucket=sensordata`, DBRP `sensordata.autogen`) |

---

### Modbus LB02 Registerbelegung (Holding Register 1–12)

Alle Feldgeräte implementieren im Registerkopf das einheitliche **LB02 Holding-Register-Layout**:

| Register | Name | Datentyp | Einheit / Wertebereich | Beschreibung |
| :---: | :--- | :---: | :--- | :--- |
| **1** | `OperatingState` | Int16 | `0`=Off, `1`=Booting, `2`=Running, `3`=Error | Aktueller Betriebszustand des Simulators |
| **2** | `ErrorCode` | Int16 | `0`=Kein Fehler, `>0`=Fehlercode | Spezifischer Fehlercode |
| **3–4** | `ActivePower` | Float32 | Watt (High Word / Low Word) | Aktuelle Wirkleistung (Erzeugung positiv, Bezug negativ) |
| **5–6** | `CumulativeEnergy`| Float32 | kWh (High Word / Low Word) | Kumulierte Gesamtenergie seit Simulationsbeginn |
| **7–8** | `VirtualTime` | Int32 | Unix-Timestamp (Low Word / High Word) | Aktuelle virtuelle Simulationszeit |
| **9** | `OnOffState` | Int16 | `0`=Off, `1`=On | Hauptschalter des Feldgeräts |
| **10–11**| `Setpoint` | Float32 | High Word / Low Word | Leistungssollwert bzw. maximale Ladeleistung |
| **12** | `ResetError` | Int16 | `1`=Reset ausführen | Schreiben von 1 quittiert den aktuellen Fehlerzustand |

---

### Gerätespezifische Register (13+)

* **Dual-Port Charger (Port 1502):**
  * Reg 13–14: `SOC Port 1` (Float32 in %)
  * Reg 15–16: `Power Port 1` (Float32 in Watt)
  * Reg 17–18: `SOC Port 2` (Float32 in %)
  * Reg 19–20: `Power Port 2` (Float32 in Watt)
* **Battery (Port 1503):**
  * Reg 13–14: `State of Charge` (Float32 in %)
  * Reg 15–16: `Batteriespannung` (Float32 in V)
  * Reg 17–18: `Batteriestrom` (Float32 in A)
* **PV Simulator (Port 1504):**
  * Reg 13–14: `Globalstrahlung` (Float32 in W/m²)
  * Reg 15–16: `Modultemperatur` (Float32 in °C)
  * Reg 17–18: `Bewölkung` (Float32 in %)
* **Wind Turbine (Port 1505):**
  * Reg 13–14: `Windgeschwindigkeit` (Float32 in m/s)
  * Reg 15–16: `Rotordrehzahl` (Float32 in RPM)
  * Reg 17–18: `Pitch-Winkel` (Float32 in Grad)

---

### RabbitMQ Routing-Key Konventionen

* **Exchange:** `sim.exchange` (Typ: `topic`, durable)
* **Telemetrie (Publish):** `sim.telemetry.<deviceType>.<deviceId>`
  * Beispiele: `sim.telemetry.charger.1`, `sim.telemetry.battery.1`, `sim.telemetry.pv.pv-1`, `sim.telemetry.wind.wind-1`
  * Format: `DeviceTelemetryMessage` (JSON mit allgemeinen LB02-Werten und typspezifischem `DeviceSpecificData`-Dictionary)
* **Steuerbefehle (Subscribe):** `sim.commands.<deviceType>.<deviceId>`
  * Beispiele: `sim.commands.charger.1`, `sim.commands.battery.1`, `sim.commands.pv.#`, `sim.commands.wind.#`
  * Unterstützte Befehle: `SetPowerLimit` / `Setpoint`, `ResetFault`, `TriggerFault`, `ToggleCar`

---

## 🛠️ Voraussetzungen & Vorbereitung

### 1. Software-Voraussetzungen
* **[.NET 10.0 SDK](https://dotnet.microsoft.com/)** (oder neuer)
* **[Docker](https://www.docker.com/) & Docker Compose** (für den RabbitMQ-Broker)
* Ein Terminal mit Unterstützung für **UTF-8 & ANSI-Farben** (Windows Terminal, Apple Terminal, iTerm2 oder VS Code Terminal)

### 2. RabbitMQ Broker, InfluxDB, Web Dashboard & Containerisierte Simulatoren starten
Die gesamte Container-Infrastruktur (alle **11 Kerndienste** inklusive InfluxDB, Persistence Worker und Web Dashboard) wird über das zentrale `docker-compose.yml` gestartet:
```bash
# Einmalig die Images für die On-Demand-Werkzeuge bauen (für Aktivierung im Web-Dashboard):
docker compose --profile tools build

# Alle 11 Kerndienste (RabbitMQ, InfluxDB, Master, Wetter, Charger, Battery, PV, Windrad, Gateway, Persistence Worker & Web-Dashboard) starten:
docker compose up -d --build

# Nur Basis-Infrastruktur (RabbitMQ & InfluxDB) starten:
docker compose up -d rabbitmq influxdb

# Optional: Interaktive Werkzeuge direkt im Host-Terminal starten (Profil 'tools'):
docker compose --profile tools run --rm rabbitmq-viewer
docker compose --profile tools run --rm modbus-diagnose-client
```
* **Web Dashboard (Live-UI, History & Persistence, Interaktive Konsole):** `http://localhost:8080`
* **InfluxDB 2.9.1 (UI & HTTP API):** `http://localhost:8086` (`org=dotnet`, `bucket=sensordata`)
* **Broker:** `localhost:5672` | **Management Web-UI:** `http://localhost:15672` (`guest` / `guest`)
* **Simulations-Master:** `localhost:1510` | **WeatherSimulator API:** `http://localhost:5005`
* **Modbus TCP Feldgeräte:** Charger `1502`, Battery `1503`, PV `1504`, Wind `1505`
* **Weather Callbacks:** PV `6000`, Wind `6100`

### 3. Solution kompilieren
Kompilieren Sie alle 24 Projekte der Solution:

```bash
# Unter macOS / Linux (mit IPC-Schutz und festem CLI-Home):
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1

# Unter Windows:
dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1
```

---

## 🚀 Schnellstart & Ausführung

### Option A: Automatisierter Start aller Komponenten (Empfohlen)

Das Repository enthält maßgeschneiderte Startup-Skripte für macOS, Linux und Windows. Diese bieten ein interaktives Auswahlmenü und starten alle 8 Komponenten geordnet in separaten Fenstern oder Terminal-Tabs:

#### 🍏 macOS / 🐧 Linux
```bash
# Ausführungsrechte vergeben (einmalig)
chmod +x start-all.sh scripts/start-all.sh

# Starten (öffnet separate Tabs in Apple Terminal):
./start-all.sh
```

#### 🪟 Windows (PowerShell / Windows Terminal oder CMD)
```powershell
# In PowerShell (nutzt Windows Terminal wt.exe Tabs):
.\start-all.ps1

# Oder per Doppelklick / Eingabeaufforderung:
start-all.bat
```

> [!TIP]
> **Nach dem Start aller Fenster:** Wechseln Sie in das Terminal des **`Simulations-Master`** und drücken Sie die Taste **`S`**, um die Simulation zu starten!

---

### Option B: Manuelle 4-Phasen-Inbetriebnahme

Wenn Sie die Komponenten einzeln in separaten Terminal-Fenstern starten möchten, halten Sie sich an die verbindliche 4-Phasen-Reihenfolge:

```
[Phase 1: Infrastruktur & Takt]  -->  RabbitMQ (Docker) + Simulations-Master (TCP 1510)
                                             │
[Phase 2: Wetterprovider]        -->  WeatherSimulator (HTTP 5005)
                                             │
[Phase 3: Feldgeräte]            -->  Charger (1502), Battery (1503), PV (1504), Wind (1505)
                                             │
[Phase 4: Gateway & Monitoring]  -->  ModbusRabbitMqGateway + RabbitMqViewer
```

#### Phase 1: Infrastruktur & Zeitgeber
```bash
# Terminal 1: Simulations-Master
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Simulations-Master/Simulations-Master.csproj
```
*(Startet pausiert auf TCP-Port 1510)*

#### Phase 2: Wetterdienst
```bash
# Terminal 2: WeatherSimulator
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project WeatherSimulator/WeatherSimulator.csproj
```
*(Verbindet sich mit dem Master und aktiviert die Minimal API auf HTTP-Port 5005)*

#### Phase 3: Feldgeräte
```bash
# Terminal 3: Dual-Port-Charger (Modbus 1502)
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Dual-Port-Charger/Dual-Port-Charger.csproj

# Terminal 4: Battery-Simulator (Modbus 1503)
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project Battery/Battery.csproj

# Terminal 5: PV-Simulator (Modbus 1504)
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project PV_Simulator/PV_Simulator/PV_Simulator.csproj
# (Eingabeaufforderung mit '1' und Enter für Standardwerte bestätigen)

# Terminal 6: WindTurbine-Simulator (Modbus 1505)
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project WindTurbine_Simulator/WindTurbine_Simulator.csproj
# (Eingabeaufforderung mit Enter für Standard-Physik und Port 1505 bestätigen)
```

#### Phase 4: Gateway, Live-Monitoring & Persistenz-Worker
```bash
# Terminal 7: Modbus-RabbitMQ Gateway
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project ModbusRabbitMqGateway/ModbusRabbitMqGateway.csproj

# Terminal 8: RabbitMQ Live-Viewer
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project RabbitMqViewer/RabbitMqViewer.csproj

# Terminal 9: Standalone InfluxDB Persistence Worker (LB05)
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --project TelemetryPersistenceWorker/TelemetryPersistenceWorker.csproj -- --run-id lb05-e2e-proof
```

#### Phase 5: Startschuss!
* Wechseln Sie in **Terminal 1 (`Simulations-Master`)** und drücken Sie **`S`**.
* Alle Simulatoren beginnen synchron zu laufen, pushen Telemetriedaten und der `RabbitMqViewer` zeigt die Live-Leistungskurven an.

---

## 🎮 Tastatursteuerung & Interaktive Hotkeys

Alle Konsolenanwendungen sind mit dem einheitlichen `TeamConsoleShared` Theme gestaltet und lassen sich interaktiv steuern:

| Modul | Hotkeys | Aktion |
| :--- | :--- | :--- |
| **Simulations-Master** | `S` | Simulation starten |
| | `P` | Simulation pausieren |
| | `R` | Simulation fortsetzen (Resume) |
| | `+` / `-` | Schrittweite anpassen (`1s`, `10s`, `1m`, `15m`, `1h`, `2h`, `12h`, `24h`, `7d`) |
| | `Q` | Master beenden |
| **Dual-Port-Charger** | `A` / `M` | Zwischen Automatik- und Manuell-Modus umschalten |
| | `1` / `2` | Auto an Ladepunkt 1 bzw. 2 verbinden / trennen |
| | `↑` / `↓` | Ladeleistung im Manuell-Modus in 5-kW-Schritten anpassen |
| | `F` / `R` | Störung simulieren (`Fault`) / Störung beheben (`Reset`) |
| | `Q` / `X` | Simulator beenden |
| **Battery** | `A` / `M` | Automatisches Tagesprofil / Manuelle Laststeuerung aktivieren |
| | `D` / `C` | Entlade-Verbraucher anstecken / Manuelle Ladevorgabe setzen |
| | `+` / `-` | Lade-/Entladeleistung um 1 kW erhöhen/verringern |
| | `F` / `R` | Batteriespeicher-Fehler simulieren / zurücksetzen |
| | `Q` | Simulator beenden |
| **PV Simulator** | `A` | Wetter-Automatik aktivieren |
| | `F` / `S` / `R`| Wechselrichter-Ausfall / Schnee-Bedeckung / Regen ein- bzw. ausschalten |
| | `C` / `T` | Wolkenbedeckung bzw. Temperatur auswählen (danach mit `+`/`-` justieren) |
| | `Q` / `Ctrl+C` | Simulator beenden |
| **WindTurbine Simulator** | `F` / `R` | Störung simulieren / zurücksetzen |
| | `Q` / `Ctrl+C` | Simulator beenden |
| **ModbusRabbitMqGateway**| `P` | Modbus-Polling pausieren / fortsetzen |
| | `Q` / `X` | Gateway beenden |
| **RabbitMqViewer** | `C` / `R` | Test-Befehl senden / Geräteliste leeren |
| | `Q` / `X` | Viewer beenden |
| **WeatherSimulator** | `R` / `Q` | Dashboard manuell aktualisieren / Dienst beenden |

> [!NOTE]
> **Optionales CSV-Logging (Opt-in):** Alle Feldgeräte-Simulatoren erzeugen im Standardbetrieb keine lokalen Log- oder Datenordner. Um CSV-Protokolle einheitlich nach `logs/<simulator>/<datei>.csv` zu schreiben, setzen Sie `SIMULATION_CSV_LOGGING=true` (oder ein eigenes Basisverzeichnis über `SIMULATION_LOG_DIR=<Pfad>`).

---

## 🧪 Automatisierte Tests & Qualitätssicherung

Das Repository verfügt über 9 dedizierte Test-Suites mit insgesamt **193 automatisierten Tests**:

| Test-Suite | Tests | Schwerpunkt |
| :--- | :---: | :--- |
| **`TelemetryPersistenceWorker.Tests`** | 15/15 ✅ | Ack nach Write, ungültiges JSON & Validierungsfehler (`requeue: false`), DB-Ausfall (`requeue: true` + 3s Cooldown), `run_id` CLI/Env/Fallback & DI |
| **`TeamRabbitMQShared.Tests`** | 23/23 ✅ | Telemetrie-Mapping, LB05 `SequenceNumber`/`QualityStatus` (17 Zustände), Modbus Reg `30–34`, `TelemetryPublishDeduplicator`, Command-DTOs, Routing-Keys, Weather-Push & Port-Fallback |
| **`TeamInfluxDbShared.Tests`** | 10/10 ✅ | InfluxDB-Point-Mapping für alle 4 Gerätetypen, Validierung, Retry-Verhalten & Fehlerpropagation |
| **`Dual-Port-Charger.Tests`** | 27/27 ✅ | Ladekurven-Interpolation, Port-Physik, Dynamic Load Balancing & Störungsmanagement |
| **`Battery.Tests`** | 34/34 ✅ | Batteriemodell, Hardware-Grenzwerte, AutoScenario & SimulationHistory |
| **`WindTurbine_Simulator.Tests`** | 35/35 ✅ | Aerodynamikmodell, Pitch/RPM, Energieberechnung & Master-Client-Protokoll |
| **`Simulations-Master.Tests`** | 29/29 ✅ | Virtuelle Uhr, TCP-Server, Zeitschritt-Barriere, Integration & `MasterRabbitMqBridge` |
| **`WeatherSimulator.IntegrationTests`** | 8/8 ✅ | Echte HTTP-Kestrel-Endpunkte (`/health`, `/api/weather`, `/api/weather/register`) |
| **`WebDashboard.Tests`** | 12/12 ✅ | Telemetrie-Deduplizierung, `QualityStatus`/`SequenceNumber`, Energiebilanz, Docker-Katalog (inkl. InfluxDB & Worker), Tool-Container-Create, Terminal-Stream-Demuxing & InfluxDB-Flux-CSV-Parsing |

```bash
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project TelemetryPersistenceWorker.Tests/TelemetryPersistenceWorker.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project TeamRabbitMQShared.Tests/TeamRabbitMQShared.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project TeamInfluxDbShared.Tests/TeamInfluxDbShared.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project Dual-Port-Charger.Tests/Dual-Port-Charger.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project Battery.Tests/Battery.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project WindTurbine_Simulator.Tests/WindTurbine_Simulator.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project Simulations-Master.Tests/Simulations-Master.Tests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project WeatherSimulator.IntegrationTests/WeatherSimulator.IntegrationTests.csproj
DOTNET_CLI_HOME=/tmp/dotnet_home dotnet run --no-build --project WebDashboard.Tests/WebDashboard.Tests.csproj
```

---

## 📚 Projektstruktur & Weiterführende Dokumentation

```text
.
├── dotNET_Programmierung_2026_Aufgabe_02.slnx  # .NET 10 Solution mit allen 24 Projekten
├── docker-compose.yml                          # Vollständiger Docker-Compose-Stack (11 Core-Dienste + 2 Tools)
├── nuget.config                                # Vorkonfigurierte deterministische Package-Quellen
├── AGENTS.md                                   # Onboarding- & Entwickler-Richtlinien für LLM/Entwickler
├── PROJECT_CONTEXT.md                          # Umfassender Architektur- & Protokoll-Kontext
│
├── start-all.sh / start-all.bat / start-all.ps1 # Schnellstarter im Root
├── scripts/                                    # Automatisierte Start- & Orchestrierungsskripte
│
├── Simulations-Master/                         # Zentraler Zeittaktgeber (TCP 1510, RabbitMQ-Steuerung)
├── WeatherSimulator/                           # Realdaten-Wetterdienst & HTTP-Push (HTTP 5005)
│
├── Dual-Port-Charger/                          # DC-Schnellladestation (Modbus 1502)
├── Dual-Port-Charger.Tests/                    # 27 Unit- & Integrationstests für den Charger
├── Battery/                                    # Großbatteriespeicher (Modbus 1503)
├── PV_Simulator/                               # Photovoltaikanlage (Modbus 1504)
├── WindTurbine_Simulator/                      # Windkraftanlage Vestas V90 (Modbus 1505)
│
├── ModbusRabbitMqGateway/                      # Feldbus-Bridge (Modbus Polling <-> RabbitMQ)
├── RabbitMqViewer/                             # Spectre.Console Live-Monitoring Dashboard
├── ModbusDiagnoseClient/                       # Interaktives Modbus-Inspektions-Tool
├── WebDashboard/                               # ASP.NET Core Web-Dashboard (Port 8080, SignalR, InfluxDB History, Docker & Offline-xterm.js)
├── WebDashboard.Tests/                         # 12 Unit-Tests für WebDashboard, Docker, Terminal-Bridge & InfluxDB-Query-Parsing
│
├── TeamShared/                                 # Gemeinsame Modbus-, QualityStatus- & Master-Protokoll-Bibliothek
├── TeamConsoleShared/                          # Spectre.Console UI-Komponenten & Themes
├── TeamRabbitMQShared/                         # RabbitMQ Publisher, Consumer, DTOs, Mappings & Deduplizierung
├── TeamRabbitMQShared.Tests/                   # 23 Tests für Messaging, LB05-Metadaten, Logging & Wetter
├── TeamInfluxDbShared/                         # LB05 InfluxDB-Persistenzvertrag & TelemetryPointMapper
├── TeamInfluxDbShared.Tests/                   # 10 Unit-Tests für InfluxDB-Mapping & Retries
├── TelemetryPersistenceWorker/                 # Standalone LB05 Persistenz-Worker (RabbitMQ -> InfluxDB)
├── TelemetryPersistenceWorker.Tests/           # 15 Unit-Tests für Ack/Nack, Cooldown, run_id & DI
│
└── docs/                                       # Detaillierte Dokumentation & Tutorials
    ├── README.md                               # Zentrale Dokumentationsübersicht
    ├── tutorial-dotnet-applications.md         # Schritt-für-Schritt Ausführungsanleitung
    ├── tutorial-rabbitmq-docker.md             # RabbitMQ Docker & .env Einrichtungsanleitung
    ├── tutorial-influxdb.md                    # LB05 InfluxDB-Setup, Schema, Worker & Vertrag
    ├── lb05-e2e-verification.md                # LB05 E2E-Funktionsnachweis, Abfragen & Fehlerfall-Tests
    └── development-journal/                    # Studentische Entwicklungsjournale
        ├── Alexander-Graf.md
        ├── Nikolas-Giesen.md
        └── Nazar-Burdeinyi.md
```

### Praxis-Tutorials & Spezifikationen:
* 📖 **[Schritt-für-Schritt Anleitung zur Ausführung](docs/tutorial-dotnet-applications.md)**: Vollständiger Leitfaden zur Multi-Terminal-Ausführung, Fehlerbehebung und Portmatrix.
* 🐳 **[RabbitMQ mit Docker einrichten](docs/tutorial-rabbitmq-docker.md)**: Konfiguration von RabbitMQ über Docker Compose, `.env` und Management-UI.
* 🗄️ **[LB05: InfluxDB 2.9.1 Persistence, Schema, Worker & C# Contract](docs/tutorial-influxdb.md)**: Schema-Design, DBRP-Mapping, `TeamInfluxDbShared`-Vertrag, `TelemetryPersistenceWorker` sowie [Flux-](docs/influxdb-queries.flux) und [InfluxQL-Abfragen](docs/influxdb-queries.influxql).
* ✅ **[LB05: End-to-End-Funktionsnachweis & Fehlerfall-Tests](docs/lb05-e2e-verification.md)**: Startreihenfolge mit `--run-id lb05-e2e-proof`, E2E-Abfragen, Container-Restart-Test, Ausfall-/Invalid-JSON-Tests und Graceful Shutdown.
* 🤖 **[Entwickler- & Agentenrichtlinien (AGENTS.md)](AGENTS.md)**: Architekturstandards, LB02-Holding-Register, Skills und Coding-Vorschriften.
* 📐 **[Master-Client Protokollspezifikation](TeamShared/SimulationMaster-Client-Protocol.md)**: Detaillierte JSON-Nachrichtendefinition für Zeitschritt-Barriere und Synchronisation.

---

*Energy Twin 2026 – Team Echo / Team 01 – FH Salzburg 2026*
