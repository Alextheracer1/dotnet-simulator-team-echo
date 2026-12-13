# 📚 Dokumentation: Energy Twin 2026 (Team Echo)

Willkommen in der zentralen Dokumentation des verteilten Digital-Twin-Simulationssystems **Energy Twin 2026**.

---

## 📖 Schritt-für-Schritt Tutorials

Hier finden Sie praxisorientierte Anleitungen zur Einrichtung und Bedienung des Systems:

1. **[Tutorial: RabbitMQ mit Docker und .env-Datei einrichten](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/tutorial-rabbitmq-docker.md)**
   * Konfiguration von RabbitMQ über Docker Compose und [`.env`](file:///Users/alex/Github/dotnet-simulator-team-echo/.env.example).
   * Verwalten des Containers (`docker compose up -d`, `ps`, `logs`, `down`).
   * Zugriff und Bedienung des RabbitMQ Management Web-UI (Port 15672).
   * Anbindung der .NET-Simulatoren und Troubleshooting.

2. **[Tutorial: Simulations-Master mit Docker & Compose einrichten](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/tutorial-simulations-master-docker.md)**
   * Multi-Stage Containerisierung von `Simulations-Master` auf .NET 10.
   * Netzwerkeinbindung über Docker Bridge (`energy-twin-network`) und Port-Forwarding (1510).
   * Automatische Taktsteuerung im Headless-Modus (`SIMULATION_MASTER_AUTO_START`).
   * Anbindung von containerisierten und lokalen Simulatoren.

3. **[Tutorial: Ausführen der .NET Applikationen](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/tutorial-dotnet-applications.md)**
   * Architektur- und Komponentenübersicht (Master, Wetter, Feldgeräte, Gateway, Viewer).
   * Verbindliche 4-Phasen-Startreihenfolge.
   * Exakte Befehle und Tastatursteuerung für jedes Modul.
   * Automatisiertes Multi-Terminal-Startskript für Windows ([`scripts/start-all.bat`](file:///Users/alex/Github/dotnet-simulator-team-echo/scripts/start-all.bat), [`scripts/start-all.ps1`](file:///Users/alex/Github/dotnet-simulator-team-echo/scripts/start-all.ps1)) und macOS/Linux ([`scripts/start-all.sh`](file:///Users/alex/Github/dotnet-simulator-team-echo/scripts/start-all.sh)).
   * Port-, Register- und Troubleshooting-Matrix.

---

## 🏛️ Architektur & Entwickler-Richtlinien

* **[Web Dashboard (`WebDashboard`, Port 8080)](file:///Users/alex/Github/dotnet-simulator-team-echo/WebDashboard/Program.cs):** Containerisiertes ASP.NET Core Echtzeit-Dashboard (`http://localhost:8080`) für Live-Energiebilanz (inkl. LB05 `QualityStatus`/`SequenceNumber`), **History & Persistence**-Tab (InfluxDB-Runs & historische Zeitreihen), Remote-Steuerung aller Simulatoren, Orchestrierung aller 11 Core-Container (inkl. `influxdb` & `telemetry-persistence-worker`), Aktivieren/Deaktivieren der Tools-Container (`rabbitmq-viewer`, `modbus-diagnose-client`) sowie eingebettete, offline-fähige `xterm.js`-Konsole.
* **[LB05: InfluxDB 2.9.1 Persistence, Schema, Worker & C# Contract](tutorial-influxdb.md):** Docker-Setup (`influxdb:2.9.1`), automatisches DBRP-Mapping (`sensordata.autogen`), Tags/Fields-Schema, Einheiten-Matrix, `TeamInfluxDbShared`-Vertrag, `TelemetryPersistenceWorker` sowie verifizierte [Flux-Abfragen](influxdb-queries.flux) und [InfluxQL-Abfragen](influxdb-queries.influxql).
* **[LB05: End-to-End-Funktionsnachweis, Startreihenfolge & Fehlerfall-Tests](lb05-e2e-verification.md):** Verbindliche 6-Phasen-Startreihenfolge, Live-Abfragen für `run_id = lb05-e2e-proof`, Restart-Persistenz-Prüfung, Fehlerfall-Tests (InfluxDB-Ausfall & ungültiges JSON) sowie Graceful Shutdown.
* **[Agent Guidelines, Standards & Onboarding (AGENTS.md)](file:///Users/alex/Github/dotnet-simulator-team-echo/AGENTS.md):** Zentraler Leitfaden für Entwickler und autonome KI-Agenten mit Architekturüberblick, Modbus-Registerbelegung, RabbitMQ-Konventionen, Build-Vorschriften und Skill-Handbuch.
* **[Projekt-Kontext & Gesamtdokumentation](file:///Users/alex/Github/dotnet-simulator-team-echo/PROJECT_CONTEXT.md):** Umfassende Spezifikation der Netzwerkprotokolle (TCP-Master, Modbus LB02-Register, HTTP Weather-Push, RabbitMQ Pub/Sub, Docker-Orchestrierung & Web Dashboard).

---

## 📝 Entwicklungsjournale

Die individuellen Journale der Teammitglieder befinden sich im Unterordner [`docs/development-journal/`](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/development-journal/):
* [`Alexander-Graf.md`](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/development-journal/Alexander-Graf.md)
* [`Nikolas-Giesen.md`](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/development-journal/Nikolas-Giesen.md)
* [`Nazar-Burdeinyi.md`](file:///Users/alex/Github/dotnet-simulator-team-echo/docs/development-journal/Nazar-Burdeinyi.md)
