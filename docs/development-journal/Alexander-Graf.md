# Entwicklungsjournal – Alexander Graf

<!--
Verpflichtende Tags pro Eintrag:
- Done: Was wurde bearbeitet und welches Ergebnis liegt vor?
- KI: Werkzeug, Modell, Einsatzform und Umgang mit dem Ergebnis; bei keiner KI-Nutzung: keine.
- Artefact: Betroffene Dateien, CSV/Kurve, Screenshot, Dokumentation oder andere Ergebnisse.

Optionale Tags bei Relevanz:
- Comment: Entscheidung, Problem, Erkenntnis oder nächster Schritt.
- Test: Durchgeführter manueller oder automatisierter Test.
-->

## 2026-09-28 – Projektsetup und Basis-Simulator

- **Done:** .NET 10 Konsolenanwendung aufgesetzt. Strukturierung in `Program`, `SimulatorEngine` und `ConsoleUI`. Basis-Loop für die Simulationszeit (beschleunigt, 1-Minuten-Schritte) inklusive Tastatureingabe für Start/Stop/Tempo implementiert.
- **KI:** keine.
- **Artefact:** `Program.cs`, `SimulatorEngine.cs`, `ConsoleUI.cs`.
- **Comment:** Die strikte Trennung von UI (`ConsoleUI`) und Simulations-Loop (`SimulatorEngine`) sorgt für sauberen Code und verhindert Flackern in der Konsole.

## 2026-10-02 – Gerätemodellierung und Ladekurven

- **Done:** Fachklassen `Device` und `ChargingPoint` implementiert. Zur realistischen Simulation wurde die Klasse `EVModel` ergänzt, die nicht-lineare Ladekurven mithilfe linearer Interpolation (SOC zu Ladeleistung) abbildet.
- **KI:** Chat-Assistent Gemini als Coding-Hilfe genutzt, um realistische Akku-Größen und Ladekurven-Stützpunkte (Watt bei bestimmten SOC-Werten) für Modelle wie den Porsche Taycan oder Tesla Model Y zu generieren. Werte dann in C#-Logik überführt.
- **Artefact:** `DeviceSimulation.cs`, `EVModel.cs`.
- **Test:** Manueller Testlauf mit einem Tesla Model Y – die Ladeleistung drosselt erwartungsgemäß ab einem Akkustand (SOC) von über 80% deutlich.

## 2026-10-05 – Load Balancing, Betriebsmodi & Logging

- **Done:** Dynamisches Lastmanagement (Aufteilung der max. 300 kW auf beide Ports) implementiert. Auto-Modus (zufälliges Ankommen/Abfahren von Autos) sowie Fehlersimulation (Störung/Reset) eingebaut. CSV-Logging der Zustände angelegt.
- **KI:** KI (Copilot) genutzt, um einen ersten Vorschlag für das faire Aufteilen der Leistung im Lastmanagement (`ApplyDynamicLoadBalancing`) zu entwerfen. Den Code anschließend an die eigene Logik der `ChargingPoints` angepasst.
- **Artefact:** `logs/simulation.csv`, Anpassungen in `DeviceSimulation.cs` und `SimulatorEngine.cs`, Screenshots der Konsole mit aktiven Ladevorgängen und Fehlerzustand.
- **Comment:** Die Zufallsparameter (10% Chance für Ankunft, 5%-20% Start-SOC) führen zu einem sehr realistischen und abwechslungsreichen Log-Verlauf in der CSV-Datei.

## 2026-10-26 – Modbus-TCP-Server (TeamShared), Modbus-Diagnose-Client & Charger-Integration

- **Done:** Modbus-TCP-Kommunikationsinfrastruktur für das gesamte Team aufgebaut:
  - Gemeinsame Klassenbibliothek `TeamShared` mit Modbus-TCP-Server-Wrapper (`FieldDeviceModbusServer` basierend auf EasyModbus) und zentraler Register-Definition `CommonRegisterMap` (Holding Registers 1–12 nach LB02-Standard: OperatingState, ErrorCode, ActivePower, CumulativeEnergy, VirtualTime, OnOffState, Setpoint, ResetError) implementiert.
  - Interaktives Konsolenwerkzeug `ModbusDiagnoseClient` als Test- und Diagnoseanwendung entwickelt, um Register beliebiger Feldgeräte interaktiv abzufragen (Einzelregister, Header, Rohwerte), Setpoints zu schreiben und Fehler zu quittieren.
  - `Dual-Port-Charger` angebunden: Betreibt Modbus-Server auf Port 1502, mappt laufende Simulationswerte (Leistung, kumulierte Energie, Simulationszeit) in die Standardregister und stellt gerätespezifische Register 13 & 14 (SOC Port 1 & 2) bereit.
- **KI:** Google Gemini als Entwurfshilfe für die Konvertierung von 32-Bit-Gleitkommazahlen (Float) und Zeitstempeln in Modbus-16-Bit-Word-Paare (High/Low Word) sowie die Menüführung des Diagnose-Clients.
- **Artefact:** `TeamShared/TeamSharedModbus.cs`, `TeamShared/README.md`, `ModbusDiagnoseClient/DiagnoseClientProgram.cs`, `ModbusDiagnoseClient/README.md`, `Dual-Port-Charger/SimulatorEngine.cs`, `Dual-Port-Charger/DeviceSimulation.cs`.
- **Test:** Erfolgreicher Testlauf des `ModbusDiagnoseClient` gegen den laufenden `Dual-Port-Charger` auf Port 1502: Korrektes Auslesen des gemeinsamen Registerkopfs, Überprüfung der SOC-Werte und erfolgreiches Setzen eines Leistungslimits via Modbus-Schreibbefehl.
- **Comment:** Durch die Auslagerung in `TeamShared` müssen die anderen Simulatoren (PV, Wind, Batterie) den Modbus-Server nicht neu erfinden, sondern binden die Standardbibliothek direkt ein.

## 2026-10-28 – Spectre.Console UI-Library & Dual-Port-Charger Refactoring

- **Done:** Gemeinsame UI-Bibliothek `TeamConsoleShared` mit Spectre.Console implementiert. Umfasst modulare Komponenten (`StatusBadge`, `GaugeBar`, `MetricItem`, `MetricGrid`, `KeyBindingBar`), ein fluentes Layout-System (`SimulationDashboard`, `SimulationHeader`), Live-Display-Unterstützung (`LiveSimulationView`), Modbus-Diagnosetabellen (`RegisterTable`) und eine interaktive Demo (`DashboardDemo`). `Dual-Port-Charger` wurde als Referenzprojekt auf die neue Spectre.Console-Architektur migriert.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Konzeptionierung nach GrillMe-Rücksprache, Erstellung der UI-Komponenten in `TeamConsoleShared`, Integration in `Dual-Port-Charger` sowie Behebung von Terminal-Sonderzeichen und ANSI-Markup-Formatierung.
- **Artefact:** `TeamConsoleShared/Components/*`, `TeamConsoleShared/Layout/*`, `TeamConsoleShared/Live/*`, `TeamConsoleShared/Diagnostics/*`, `TeamConsoleShared/Demo/*`, `Dual-Port-Charger/ConsoleUI.cs`, `Dual-Port-Charger/Dual-Port-Charger.csproj`.
- **Test:** Kompilierung aller Solution-Projekte via `dotnet build` sowie Testausführung des `Dual-Port-Charger` Simulators mit Überprüfung der gerenderten Panels, Gauges und Tastenleisten.
- **Comment:** Die Trennung in wiederverwendbare Bausteine ermöglicht es auch den anderen Simulatoren (PV, Windkraft, Batterie) sowie dem Diagnose-Client, ohne Duplizierung auf dasselbe moderne Terminal-Dashboard aufzusetzen.

## 2026-11-08 – RabbitMQ-Ökosystem, Dual-Port-Charger Anbindung & Konsolen-Harmonisierung

### TeamRabbitMQShared, ModbusRabbitMqGateway & RabbitMqViewer
- **Done:** Robuste RabbitMQ-Messaging-Architektur für das Gesamtsystem aufgebaut:
  - `TeamRabbitMQShared`: Wiederverwendbare Bibliothek mit resilientem `RabbitMqPublisher` und `RabbitMqConsumer` (automatischer Hintergrund-Reconnect, Topic Exchange `sim.exchange`), DTOs (`DeviceTelemetryMessage`, `DeviceCommandMessage`) sowie `ModbusTelemetryMapper` für die Übersetzung von Modbus-Registern in typisierte Telemetriedaten.
  - `ModbusRabbitMqGateway`: Standalone-Gateway-Dienst (Weg A), der Modbus-TCP-Register von Feldgeräten periodisch ausliest, als Telemetrie über RabbitMQ publiziert und Steuerbefehle (`SetPowerLimit`, `ResetFault`) als Modbus-Schreibbefehle an die Geräte weiterleitet.
  - `RabbitMqViewer`: Interaktive Live-Monitoring-Konsolenapplikation mit Spectre.Console; abonniert `sim.telemetry.#` und visualisiert Sensordaten aller Feldgeräte in Echtzeit.
  - `TeamRabbitMQShared.Tests`: Unit- und Integrationstests für Telemetrie-Mapping, Command-Handling und Routing-Keys.
  - Guidelines & Workflows: Definition der Messaging-Standards in `AGENTS.md` sowie Skills (`skills/rabbitmq-messaging`, `skills/modbus-rabbitmq-gateway`, `skills/rabbitmq-viewer`, `skills/build-and-test`, `skills/run-simulators`).
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Konzeptionierung des fehlertoleranten Verbindungsmanagements mit Resilienzschleife, Definition der standardisierten Routing-Key-Hierarchie sowie Generierung der DTOs, Mappings und Unit-Tests.
- **Artefact:** `TeamRabbitMQShared/Publisher/*`, `TeamRabbitMQShared/Consumer/*`, `TeamRabbitMQShared/Models/*`, `TeamRabbitMQShared/Helpers/ModbusTelemetryMapper.cs`, `TeamRabbitMQShared/README.md`, `ModbusRabbitMqGateway/*`, `RabbitMqViewer/*`, `TeamRabbitMQShared.Tests/*`, `AGENTS.md`, `skills/*`.
- **Test:** Alle 9 Unit- & Integrationstests in `TeamRabbitMQShared.Tests` erfolgreich ausgeführt (`PASSED ✅`); Verifikation im Live-Betrieb mit laufendem RabbitMQ Broker, Gateway und `RabbitMqViewer`.
- **Comment:** Durch die Trennung in `TeamRabbitMQShared` können sowohl Gateways (Weg A) als auch Feldgeräte mit nativer RabbitMQ-Anbindung (Weg B) dieselben standardisierten Schnittstellen nutzen.

### Dual-Port-Charger – RabbitMQ-Pub/Sub & Simulations-Master-Integration
- **Done:** `Dual-Port-Charger` um direkte RabbitMQ-Anbindung und Master-Zeitsynchronisation erweitert:
  - Asynchroner Telemetrie-Publisher (`RabbitMqPublisher`): Sendet periodisch Zustandsdaten auf `sim.telemetry.charger.1` (Leistung, kumulierte Energie, Status, SOC Port 1 & 2).
  - Remote-Command-Consumer (`RabbitMqConsumer`): Abonniert `sim.commands.charger.#` und verarbeitet asynchron `SetPowerLimit` (dynamische Drosselung), `ResetFault` (Fehlerquittierung) und `ToggleCar` (Fahrzeugsimulation).
  - Anbindung an den zentralen `Simulations-Master` via `SimulationMasterClient` (Port 1510) zur Zeitsynchronisation (`VirtualTime`), Step-Handshake und nahtlosem Fallback bei Verbindungsverlust.
  - Erweiterung des Dashboards (`ConsoleUI`) um Verbindungs- und Telemetriestatus (RabbitMQ-Verbindung & gesendete Nachrichten, Master-Status).
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Integration des asynchronen Publisher- und Consumer-Handlings in die Simulationsschleife und thread-sichere Abstimmung von Modbus-Server, RabbitMQ und Master-Client.
- **Artefact:** `Dual-Port-Charger/SimulatorEngine.cs`, `Dual-Port-Charger/Program.cs`, `Dual-Port-Charger/ConsoleUI.cs`, `Dual-Port-Charger/Dual-Port-Charger.csproj`.
- **Test:** Manueller Funktionstest: Senden von `SetPowerLimit` via RabbitMQ-Kommando – Station passt die Ladeleistung dynamisch an; Test des Master-Syncs und des Fallbacks bei getrennter Master-Verbindung.
- **Comment:** Der Charger bedient gleichzeitig Modbus TCP (Port 1502), RabbitMQ (Pub/Sub) und den Master (Port 1510), bleibt dabei aber bei Ausfällen einzelner Kommunikationskanäle autark und stabil.

### TeamConsoleShared – SimulationTheme & Konsolen-Harmonisierung
- **Done:** Zentrales Theming-System `SimulationTheme` in `TeamConsoleShared` implementiert und auf alle Konsolenapplikationen ausgerollt:
  - Einheitliches Farbschema (Primär-, Sekundär- und Akzentfarben für PV, Wind, Batterie, Charger, Master, Gateway, Diagnose), konsistente Status-Farben, Box-Borders und Unicode-Icons.
  - Harmonisierung aller Konsolenprojekte des Teams (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`, `ModbusDiagnoseClient`, `RabbitMqViewer`, `Simulations-Master`) auf das gemeinsame Theme.
  - Behebung von Spectre.Console Markup-Parsing-Fehlern (Escaping von `[[...]]`) und ANSI-Kompatibilitätsproblemen in verschiedenen Terminalumgebungen.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Entwurf von `SimulationTheme.cs` und Refactoring der Rendering-Klassen über alle Solution-Projekte hinweg.
- **Artefact:** `TeamConsoleShared/SimulationTheme.cs`, `ModbusDiagnoseClient/DiagnoseClientProgram.cs`, `RabbitMqViewer/Program.cs`, `Simulations-Master/Program.cs`, `Battery/ConsoleUi/ConsoleDashboard.cs`, `PV_Simulator/PV_Simulator/ConsoleApp/ConsoleStatusRenderer.cs`, `WindTurbine_Simulator/ConsoleApp/ConsoleStatusRenderer.cs`.
- **Test:** Erfolgreicher Clean-Build der gesamten Solution (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1`) mit 0 Fehlern; Start-Checks der Konsolenanwendungen zur Bestätigung einheitlicher Kopfzeilen, Metriken und Statusanzeigen.
- **Comment:** Alle Simulatoren und Tools treten nun mit einem einheitlichen visuellen Erscheinungsbild auf, was die Bedienung und das Debugging im Team deutlich vereinfacht.

## 2026-11-09 – WeatherSimulator: Integration des einheitlichen Konsolendesigns (TeamConsoleShared)

### WeatherSimulator – Spectre.Console Live-Dashboard & Status-Harmonisierung
- **Done:** Vollständige Integration des einheitlichen Konsolendesigns (`TeamConsoleShared`) in den `WeatherSimulator`:
  - `TeamConsoleShared`: `SimulationTheme.WeatherAccent = Color.SkyBlue1` hinzugefügt und Subtitle-Handling in `SimulationHeader` für Wetter-Provider optimiert.
  - `WeatherConsoleDashboard`: Neues Spectre.Console Live-Dashboard implementiert mit:
    - Standardisiertem `SimulationHeader` (Port 5005, Sim-Zeit, Master-Takt, Status-Badges `[HTTP :5005]` und `[MASTER ONLINE/OFFLINE]`).
    - Responsivem 2-Spalten-Layout (`MetricGrid`): Aktuelle Wetter- & Sonnendaten am Referenzstandort Salzburg (Temperatur, Bewölkungs-`GaugeBar`, Windgeschwindigkeit, Niederschlag, Azimut & Elevation mit Tag/Nacht-Indikator) sowie Dienst-Status & Zeitsynchronisation (Virtuelle Zeit, Master-Sync, CSV-Stützstellen, registrierte Feldgeräte, GET- & Push-Zähler).
    - Status-Tabelle für registrierte Feldgeräte (`pv`, `wind`, Callback-URLs, Geodaten, letzter Push-Status und Zeitabstand).
    - Ereignis- und Aktivitäts-Log-Panel für eingehende Requests, Registrierungen und Push-Benachrichtigungen.
    - Keybinding-Leiste (`Q / X` zum Beenden, `R` für Aktualisierung).
  - Resilientes Verbindungs- und Logging-Management:
    - `WeatherActivityLogger`: Thread-sicherer Service zur Erfassung von Aktivitäten, HTTP-GET-Anfragen und Push-Events.
    - Entkoppelung des Master-Verbindungsaufbaus (`WeatherSimulationMasterWorker` blockiert nicht mehr den WebHost-Start, sondern verbindet sich resilient im Hintergrund mit Reconnect-Schleife und Fallback-Uhr).
    - Unterdrückung von ASP.NET Core Konsolen-Noise (`builder.Logging.ClearProviders()`), um flackerfreies Terminal-Rendering zu garantieren.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Konzeptionierung des Live-Dashboards unter ASP.NET Core Kestrel, Implementierung der UI-Komponenten und thread-sicheren Schnittstellen in `TeamConsoleShared`.
- **Artefact:** `TeamConsoleShared/SimulationTheme.cs`, `TeamConsoleShared/Layout/SimulationHeader.cs`, `WeatherSimulator/WeatherSimulator.csproj`, `WeatherSimulator/ConsoleUi/WeatherConsoleDashboard.cs`, `WeatherSimulator/Services/WeatherActivityLogger.cs`, `WeatherSimulator/Services/WeatherClientRegistry.cs`, `WeatherSimulator/Services/WeatherSnapshotPusher.cs`, `WeatherSimulator/Services/WeatherSimulationClock.cs`, `WeatherSimulator/Services/WeatherSimulationMasterWorker.cs`, `WeatherSimulator/Services/WeatherSimulationMasterClient.cs`, `WeatherSimulator/Program.cs`, `AGENTS.md`.
- **Test:** Vollständiger Build der Solution (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1`) mit 0 Fehlern; Start des `WeatherSimulator` im Terminal, Überprüfung des Live-Renderings, der Responsive-Boxen und des sauberen Shutdowns bei `Q`/`Ctrl+C`.
- **Comment:** Durch die Entkoppelung des Master-Verbindungsaufbaus vom HTTP-Start startet der WeatherSimulator nun verzögerungsfrei auch dann, wenn der Simulations-Master noch nicht läuft, und blendet transparent den aktuellen Verbindungsstatus ein.

### WeatherSimulator – Behebung von Flackern, Textsprüngen & doppelten Elementen
- **Done:** Terminal-Flicker und vertikales Scrollen im `WeatherSimulator` vollständig behoben:
  - Layout-Höhe auf feste 14–17 Zeilen optimiert: Die Metrikwerte in den beiden Spalten wurden kompaktiert (keine mehrzeiligen Umbrüche mehr bei Zeitanzeigen oder Koordinaten), die Alert-Meldung gekürzt und die Detailtabelle dynamisch an die Terminalhöhe gekoppelt (`WindowHeight >= 32`). Dadurch bleibt der Frame immer deutlich unter der Standardterminalhöhe von 24 Zeilen.
  - Flackerfreies In-Place-Rendering: Das periodische `Console.Clear()` auf jedem Sekundentakt wurde durch eine intelligente Zustandserkennung (`layoutKey`) ersetzt. Ein vollständiger Puffer-Clear wird nur noch exakt einmal bei strukturellen Layout-Änderungen (Start, Fenster-Resize, Wechsel des Master-Alert-Status) ausgeführt. Während der normalen Simulationsticks wird der Frame flackerfrei per `Console.SetCursorPosition(0, 0)` in-place überschrieben.
  - Render-Loop harmonisiert: Die Aktualisierungsfrequenz läuft im 1-Sekunden-Takt mit 50 ms Tastenabfrage und Resize-Erkennung (analog zu `Simulations-Master`).
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Diagnose des Buffer-Overflows und Umbruchverhaltens in Spectre.Console, Implementierung der differenziellen Puffer-Clear-Logik zur Beseitigung von Sekundärflackern.
- **Artefact:** `TeamConsoleShared/SimulationTheme.cs`, `TeamConsoleShared/Layout/SimulationDashboard.cs`, `TeamConsoleShared/Layout/SimulationHeader.cs`, `WeatherSimulator/ConsoleUi/WeatherConsoleDashboard.cs`, `WeatherSimulator/Program.cs`.
- **Test:** Kompilierung und Verifikation des Dashboards; der Render-Frame bleibt stabil bei 17 Zeilen ohne Zeilenüberlauf, ohne vertikales Springen und ohne Sekundärflackern.
- **Comment:** Ein ständiges `Console.Clear()` auf jedem Frame führt zu sichtbarem Flackern, da das Terminal für Millisekunden schwarz wird. Durch die Entkoppelung (Clear nur bei struktureller Höhenänderung, sonst sauberes In-Place-Overwrite) vereint die Lösung absolute Artefaktfreiheit mit flüssiger, ruhiger Terminaldarstellung.

### KI-Agenten Onboarding- & Skill-Dokumentation (docs/ai-agent-onboarding.md)
- **Done:** Umfassenden Onboarding- und Schnellstart-Leitfaden für neue autonome KI-Agenten und Entwickler-LLMs konzipiert und implementiert (`docs/ai-agent-onboarding.md`):
  - Kompakte Gesamtsystem- und Architekturübersicht des Digital-Twin-Systems Energy Twin 2026 (PV, Windkraft, Großbatterie, Dual-Port-Charger, Simulations-Master, WeatherSimulator, Gateway, Viewer).
  - Spezifikation der vier Kommunikationsschichten (TCP-Masterzeit & Zeitschritt-Barriere via `ITimeMasterClient`, HTTP-Wetterpush & dynamische Callbacks, Modbus-TCP-Registerlayout nach LB02, RabbitMQ-Pub/Sub-Messaging über `sim.exchange`).
  - Vollständige Modul-, Port- und Routing-Key-Matrix aller beteiligten Applikationen.
  - Detaillierte Dokumentation und Handlungsanweisungen aller 6 projektspezifischen Agent-Skills (`build-and-test`, `development-journal`, `run-simulators`, `modbus-rabbitmq-gateway`, `rabbitmq-messaging`, `rabbitmq-viewer`).
  - Verbindliche Ausführungsregeln für macOS/Sandbox (`DOTNET_CLI_HOME=/tmp/dotnet_home`, `-m:1`) und strukturierte Checkliste für anstehende Entwicklungsaufgaben.
  - Verlinkung und Einbindung in die zentrale Dokumentationsübersicht `docs/README.md`.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Strukturierte Synthese der Architektur- und Skill-Vorgaben aus `PROJECT_CONTEXT.md`, `AGENTS.md` und `.agents/skills/*` in ein einheitliches, handlungsorientiertes Handbuch.
- **Artefact:** `docs/ai-agent-onboarding.md`, `docs/README.md`.
- **Test:** Kompilierung aller Solution-Projekte via `DOTNET_CLI_HOME=/tmp/dotnet_home /usr/local/share/dotnet/dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1` erfolgreich verifiziert (0 Fehler).
- **Comment:** Neue Agenten oder Subagents erhalten durch das Dokument sofort den nötigen Kontext, um ohne zeitaufwendiges Suchen oder Fehlannahmen zielgerichtet Builds, Simulatoren, Gateways und Journaleinträge nach Projektstandard zu bedienen.

### Konsolidierung der Agenten-Richtlinien & Onboarding-Dokumentation (AGENTS.md)
- **Done:** Zusammenführung der bisherigen `AGENTS.md` und des Onboarding-Handbuchs `docs/ai-agent-onboarding.md` zu einer zentralen, allumfassenden Referenzdatei `AGENTS.md` im Root-Verzeichnis des Projekts:
  - Vollständige Architektur- und Protokollübersicht (TCP-Master-Barriere, HTTP-Wetter-Push, Modbus-TCP nach LB02, RabbitMQ pub/sub).
  - Umfassende Modul-, Port- und Routing-Key-Matrix aller 13 Projekte/Module.
  - Exaktes LB02 Holding-Registerlayout (1–12) inklusive Datentypen, High/Low-Word-Aufteilung und gerätespezifischen Registern (13+).
  - Detaillierte RabbitMQ-Messaging-Konventionen (Topic-Exchange `sim.exchange`, DTOs `DeviceTelemetryMessage` & `DeviceCommandMessage`, Resilienzregeln).
  - Vollständiges Agent-Skill-Handbuch (`.agents/skills/`) mit Ausführungsbefehlen und Journal-Pflicht-Tags.
  - Entfernung der redundanten Zwischendatei `docs/ai-agent-onboarding.md` und Aktualisierung der Dokumentationsübersicht `docs/README.md`.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Redundanzfreie Synthese beider Leitfäden in eine konsistente Dokumentenstruktur im Root-Verzeichnis.
- **Artefact:** `AGENTS.md`, `docs/README.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Prüfung der Markdown-Links und Verifikation von Konsistenz und Formatierung der zusammengeführten Datei.
- **Comment:** Durch die Konsolidierung im Root-Verzeichnis (`AGENTS.md`) finden sowohl Entwickler als auch autonome KI-Agenten alle relevanten Standards, Ports, Protokolle und Skills an einem einzigen, standardisierten Einstiegspunkt.

### Interaktives Projekt-Auswahlmenü für Startup-Skripte (start-all)
- **Done:** Startup-Skripte für macOS/Linux (`scripts/start-all.sh`, `start-all.sh`) und Windows (`scripts/start-all.ps1`, `scripts/start-all.bat`, `start-all.ps1`) um ein interaktives Terminal-Auswahlmenü (TUI) erweitert:
  - Navigation und Steuerung: Auswahlzeiger bewegt sich mit den Pfeiltasten (↑/↓ sowie Vim-Keys k/j), Projekte werden mit der Leertaste an- oder abgewählt (`[X]` / `[ ]`).
  - Schnellfunktionen: 'a' / 'A' schaltet alle Komponenten gleichzeitig an/ab, Zifferntasten (1–9) erlauben die direkte Umschaltung eines Moduls.
  - Start & Abbruch: Drücken von `Enter` oder `S` startet in geordneter Reihenfolge ausschließlich die ausgewählten Projekte; `Q` bricht den Vorgang sauber ab.
  - Vollständige Projektliste: Alle 9 lauffähigen Projekte der Solution sind aufgeführt (die 8 Kernsimulationsdienste sind standardmäßig vorausgewählt, der interaktive `ModbusDiagnoseClient` kann optional zugeschaltet werden).
  - Flackerfreie Terminal-Darstellung: In-Place-Redraw via ANSI-Cursorsteuerung (vollständig abwärtskompatibel zu macOS Bash 3.2 ohne externe Abhängigkeiten) mit automatischer Cursor-Wiederherstellung bei Exit/Ctrl+C.
  - CLI-Unterstützung: Flags `--all` / `-y` sowie nicht-interaktive Shells (Pipes/CI) starten direkt ohne Menüabfrage.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Konzeptionierung des portablen TUI-State-Handlings unter Bash 3.2 (macOS) und PowerShell (Windows), PTY-Simulationstests für Tastenabfragen (Escape-Sequenzen für Pfeiltasten, Leertaste, Enter) und fehlerfreie Terminal-Synchronisation.
- **Artefact:** `scripts/start-all.sh`, `scripts/start-all.ps1`, `scripts/start-all.bat`, `start-all.sh`, `start-all.ps1`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** PTY-basierte Integrationstests für Pfeiltasten-Navigation, Checkbox-Toggle per Leertaste, Direktwahl und Start-/Abbruch-Verhalten unter macOS; Syntaxvalidierung mit `bash -n` und Parameterüberprüfung mit `--help`.
- **Comment:** Entwickler können nun für gezielte Tests (z. B. isoliertes Debugging von Master + Charger oder PV + WeatherSimulator) genau die gewünschten Subsysteme hochfahren, ohne manuell Befehle in mehreren Konsolentabs ausführen zu müssen.

## 2026-11-09 – xUnit Test-Suite für Dual-Port-Charger
- **Done:** Vollständige, automatisierte xUnit-Testsuite (`Dual-Port-Charger.Tests`) für den DC-Schnellladestation-Simulator konzipiert und implementiert:
  - Neues Testprojekt `Dual-Port-Charger.Tests` mit Referenz auf `Dual-Port-Charger` aufgesetzt und in die Gesamtsolution `dotNET_Programmierung_2026_Aufgabe_02.slnx` integriert.
  - Testsuite in 3 fokussierte Testklassen aufgeteilt (insgesamt 27 automatisierte Tests mit 100% Methodenabdeckung der Simulationsklassen):
    1. `EVModelTests` (7 Tests): Mathematische Interpolation (`EVModel.Interpolate`), Begrenzungen an Stützpunkten, Zufallsmodell-Generierung sowie fahrzeugspezifische Ladekurven für alle 4 Katalogfahrzeuge (Tesla Model S mit 142 kW Peak, Tesla Model Y mit Stufenabregelung, Porsche Taycan mit 800V-Flachplateau bei 270 kW und VW ID.4 Pro mit 135 kW Peak).
    2. `ChargingPointTests` (9 Tests): Ladephysik und Akkustandssimulation (`CalculatePhysics`, exakte Wh-zu-SOC-Umrechnung, SOC-Deckelung bei 100%), dynamische Statusermittlung (`Status` für "Frei", "Ladevorgang", "Beendet", "Störung"), Verbindungszustände (`ToggleConnection`, `Disconnect`) sowie Störungsabschaltung und Fehler-Reset (`TriggerFault`, `ResetFault`).
    3. `DeviceLoadBalancingTests` (11 Tests): Dynamisches Lastmanagement der Ladesäule (`ApplyDynamicLoadBalancing`, faire 50/50-Aufteilung der 300 kW Stationsleistung bei Überlast, Überschussvergabe an bedürftigere Ladepunkte), manuelle Leistungsregelung inklusive Clamping (`AdjustManualPower`), Einzel-Port-Umschaltung (`ToggleCar`), Modus-Reset (`EnforceManualModeCars`), externe Leistungsbegrenzung via `SetPowerLimit` (Modbus/RabbitMQ) und fehlerfreie Aggregation der Gesamtwirkleistung und -energie.
  - Implementierung eines strukturierten Konsolen-Testrunners (`Program.cs`) mit farbiger Konsolenausgabe analog zu `TeamRabbitMQShared.Tests` für blitzschnelle, isolierte Ausführung ohne vstest-IPC-Timeouts unter macOS.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Didaktische Erklärung von xUnit-Grundlagen und dem AAA-Prinzip (Arrange-Act-Assert) für den Nutzer, iterative Erstellung aller Testklassen und lückenlose Validierung sämtlicher Methoden und Randfälle.
- **Artefact:** `Dual-Port-Charger.Tests/Dual-Port-Charger.Tests.csproj`, `Dual-Port-Charger.Tests/EVModelTests.cs`, `Dual-Port-Charger.Tests/ChargingPointTests.cs`, `Dual-Port-Charger.Tests/DeviceLoadBalancingTests.cs`, `Dual-Port-Charger.Tests/Program.cs`, `dotNET_Programmierung_2026_Aufgabe_02.slnx`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Kompilierung via `dotnet build Dual-Port-Charger.Tests/Dual-Port-Charger.Tests.csproj -m:1` (0 Fehler) und erfolgreiche Testausführung aller 27/27 Tests mit `dotnet run --project Dual-Port-Charger.Tests/Dual-Port-Charger.Tests.csproj --no-build` (100% grün).
- **Comment:** Durch die Testsuite ist die gesamte Business- und Simulationslogik der Schnellladestation (Fair-Share-Algorithmus, Ladekurven-Interpolation, Clamping und Fehlerbehandlung) lückenlos regressionsgesichert.

### Überarbeitung & Aktualisierung der zentralen Dokumentation (README.md)
- **Done:** Die zentrale `README.md` im Stammverzeichnis des Repositories vollständig auf den aktuellen Projekt- und Implementierungsstand aktualisiert:
  - Aktualisierung der Architekturübersicht: Ergänzung des 4-Schichten-Modells (Master-TCP 1510 mit Zeitschritt-Barriere, HTTP-Wetterdienst 5005 mit Callback-Push ab 6000/6100, Modbus TCP Feldbusse 1502–1505 nach LB02, RabbitMQ Topic Pub/Sub über `sim.exchange`).
  - Vollständige Erfassung aller 14 Solution-Projekte und Modulverantwortlichkeiten im Team (Charger, Battery, PV, WindTurbine, Simulations-Master, WeatherSimulator, Gateway, Viewer, Diagnose-Client, Shared-Bibliotheken und beiden Test-Suites).
  - Umfassende Netzwerk-, Port- und Register-Matrix: LB02 Holding-Register 1–12 (Datentypen, Einheiten, High/Low-Word), gerätespezifische Register 13+ für alle 4 Feldgeräte sowie RabbitMQ-Routing-Keys.
  - Dokumentation der automatisierten Multi-Terminal-Startup-Skripte (`start-all.sh`, `start-all.ps1`, `start-all.bat`) mit interaktiver TUI-Projektauswahl sowie der manuellen 4-Phasen-Inbetriebnahme.
  - Übersicht der interaktiven Hotkeys für alle Konsolenmodule und Integration der beiden Test-Suites (`Dual-Port-Charger.Tests` mit 27 Tests, `TeamRabbitMQShared.Tests` mit 9 Tests).
  - Bereinigung veralteter Pfadangaben und Verlinkung aller vertiefenden Tutorials und Spezifikationen in `docs/`.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Strukturierte Konsolidierung aller Systemdokumente (`PROJECT_CONTEXT.md`, `AGENTS.md`, `docs/*`) in eine professionelle, leserfreundliche GitHub-Startseite.
- **Artefact:** `README.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Prüfung aller relativen Markdown-Links und Pfade, Verifikation des Solution-Builds (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1 --no-restore` mit 0 Fehlern) und Ausführung der Testrunner.
- **Comment:** Die überarbeitete Root-`README.md` bietet nun sowohl Lehrenden als auch Entwicklern einen optimalen, sofort verständlichen Einstiegspunkt mit allen notwendigen Startbefehlen, Architekturdiagrammen und Spezifikationen.

## 2026-11-21 – Docker-Containerisierung Dual-Port-Charger (Aufgabe 04 / Schritt 5)

### Multi-Stage Dockerfile & Docker-Compose Integration
- **Done:** Vollständige Containerisierung des `Dual-Port-Charger` Simulators gemäß den Anforderungen aus Aufgabe 04 (Schritt 5):
  - `.dockerignore`: Im Root-Verzeichnis erstellt zum Ausschluss von `.git`, `.vs`, `bin/`, `obj/`, temporären Build-Artefakten und Logs für schlanke, schnelle Docker-Build-Kontexte.
  - `Dual-Port-Charger/Dockerfile`: Versioniertes Multi-Stage Dockerfile implementiert:
    - Build-Stage: `mcr.microsoft.com/dotnet/sdk:10.0` zur Kompilierung von `Dual-Port-Charger` und den abhängigen Shared-Bibliotheken (`TeamShared`, `TeamConsoleShared`, `TeamRabbitMQShared`) mit Schicht-Caching (`dotnet restore`).
    - Runtime-Stage: `mcr.microsoft.com/dotnet/runtime:10.0` als minimales Basis-Image, Arbeitsverzeichnis `/app`, Exponierung des Modbus-TCP-Ports 1502 und Standard-Umgebungsvariablen (`SIMULATION_MASTER_HOST`, `SIMULATION_MASTER_PORT`, `RABBITMQ_HOST`, `RABBITMQ_PORT`).
  - `docker-compose.yml`: Erweitert um den Dienst `dual-port-charger`:
    - Port-Mapping `1502:1502` für Modbus-TCP.
    - Automatischer Start nach erfolgreichem Healthcheck des RabbitMQ-Brokers (`condition: service_healthy`).
    - Volume-Mount `./logs/charger:/app/logs` zur Persistierung der `simulation.csv` auf dem Host.
    - `extra_hosts` mit `host.docker.internal:host-gateway` für plattformübergreifende Erreichbarkeit des auf dem Host laufenden `Simulations-Master` (Port 1510).
  - Dokumentation nachgeführt:
    - `Dual-Port-Charger/README.md`: Vollständig überarbeitet mit Build-, Start- und Bedienungsanleitung (Docker Compose & `docker run`), Umgebungsvariablen, Logging-Pfade und Schnittstellenübersicht.
    - `README.md`: Team-Zuordnungstabelle gemäß Schritt 5 um den containerisierten `Dual-Port-Charger` ergänzt sowie die Schnellstart-Anweisungen erweitert.
- **KI:** Google Gemini 3.8 Flash (High) via Antigravity Assistant. Vorab-Besprechung des technischen Konzepts mit dem Entwickler, Konzeption des Multi-Stage Dockerfiles mit Layer-Caching für Multi-Projekt-Solutions, Einbindung in Docker Compose mit `extra_hosts` und Verifikation der Netzwerkports.
- **Artefact:** `.dockerignore`, `Dual-Port-Charger/Dockerfile`, `docker-compose.yml`, `Dual-Port-Charger/README.md`, `README.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** 
  - Docker-Build erfolgreich abgeschlossen (`docker compose build dual-port-charger` in 23.2s).
  - Integrationstest via `docker compose up -d`: Container `energy-twin-dual-port-charger` startete fehlerfrei und verband sich erfolgreich mit RabbitMQ (Telemetrie publiziert auf `sim.telemetry.charger.1`).
  - Port-Check: Modbus-TCP-Port 1502 auf `127.0.0.1` erfolgreich erreichbar (`Connection to 127.0.0.1 port 1502 succeeded`).
  - Volume-Prüfung: CSV-Logdatei `logs/charger/simulation.csv` wird pro Tick auf dem Host fortgeschrieben.
  - Regressionstest der Solution: Clean Build mit 0 Fehlern und erfolgreiche Ausführung aller 27/27 Tests in `Dual-Port-Charger.Tests`.
- **Comment:** Durch die Entkopplung über Umgebungsvariablen und `extra_hosts` kann der Container nahtlos sowohl im reinen Docker-Netzwerk (mit RabbitMQ) als auch im hybriden Modus (mit auf dem Host laufendem Simulations-Master) betrieben werden, ohne Codeänderungen vornehmen zu müssen.

## 2026-11-28 – Opt-in CSV-Logging, Repository-Bereinigung & Vereinheitlichung der Console UI

### Opt-in CSV-Logging & Bereinigung verstreuter Laufzeitordner
- **Done:** Vereinheitlichung des CSV-Datei-Loggings und Bereinigung unstrukturierter Laufzeitordner über das gesamte Repository (`refactor/unified-logging-and-console-ui`):
  - Neue zentrale Konfigurationsklasse `SimulationLoggingConfig` in `TeamShared`: CSV-Logging ist standardmäßig deaktiviert (`null`), sodass kein Simulator beim Start automatisch Ordner anlegt. Per Opt-in über `SIMULATION_CSV_LOGGING=true` (Standardbasis `logs/`) oder `SIMULATION_LOG_DIR=<Pfad>` schreiben alle Feldgeräte einheitlich nach `<Basis>/<simulator>/<datei>.csv` (explizites `SIMULATION_CSV_LOGGING=false` hat Vorrang).
  - Alle 4 Feldgeräte (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`) auf `SimulationLoggingConfig` umgestellt; fest verdrahtete Pfade (`data/battery-run.csv`, `logs/simulation.csv`) entfernt.
  - Eingecheckte Laufzeitartefakte (`Library/`, `data/`, `exports/`) aus dem Repository entfernt und `/data/`, `/exports/`, `/Library/` in `.gitignore` ergänzt.
  - `docker-compose.yml` sowie die Dockerfiles von `Dual-Port-Charger` und `WindTurbine_Simulator` bereinigt (automatische `./logs/*`-Bind-Mounts und `mkdir -p /app/logs` entfernt, `SIMULATION_CSV_LOGGING=${SIMULATION_CSV_LOGGING:-false}` durchgereicht).
  - 4 neue Unit-Tests in `TeamRabbitMQShared.Tests/SimulationLoggingConfigTests.cs` ergänzt.
- **KI:** Google Gemini via Antigravity Assistant. Analyse aller Datei- und Schreibpfade im Repository, Entwurf von `SimulationLoggingConfig`, Umsetzung über alle Feldgeräte und Docker-Konfigurationen nach vorheriger Abstimmung des Plans; kritische Prüfung durch Build, Unit-Tests und `git status`-Verifikation.
- **Artefact:** `TeamShared/SimulationLoggingConfig.cs`, `TeamRabbitMQShared.Tests/SimulationLoggingConfigTests.cs`, `TeamRabbitMQShared.Tests/Program.cs`, `Dual-Port-Charger/Program.cs`, `Dual-Port-Charger/SimulatorEngine.cs`, `Dual-Port-Charger/Dockerfile`, `Battery/Program.cs`, `Battery/Simulation/SimulationOptions.cs`, `Battery/Simulation/BatterySimulator.cs`, `PV_Simulator/PV_Simulator/Program.cs`, `WindTurbine_Simulator/Program.cs`, `WindTurbine_Simulator/Dockerfile`, `docker-compose.yml`, `.gitignore`.
- **Test:** Vollständiger Solution-Build (`0 Fehler`) sowie alle 13/13 Tests in `TeamRabbitMQShared.Tests` (`PASSED`) inklusive aller 4 neuen `SimulationLoggingConfig`-Tests; Verifikation, dass keine `logs/`-, `data/`-, `exports/`- oder `Library/`-Ordner erzeugt werden.
- **Comment:** Durch den Opt-in-Ansatz bleibt das Arbeitsverzeichnis im Normalbetrieb und in Docker sauber, während bei Bedarf per Umgebungsvariable weiterhin konsistente CSV-Logs pro Simulator erzeugt werden können.

### Vereinheitlichung der Spectre.Console Dashboards (TeamConsoleShared & alle 8 Live-Apps)
- **Done:** Visuelle und technische Harmonisierung sämtlicher Live-Konsolenapplikationen auf eine einheitliche `SimulationDashboard`-Architektur (unter Beibehaltung der interaktiven Start-Prompts in `PV_Simulator` und `WindTurbine_Simulator`):
  - `TeamConsoleShared`:
    - `SimulationTheme`: `_needsFullClear`-Flag und `MarkScreenDirty()` ergänzt, sodass der Übergang von Start-Bannern/Prompts zum ersten Dashboard-Frame immer sauber gelöscht wird, ohne nachfolgende Ticks flackern zu lassen.
    - `SimulationHeader`: Um `Port`/`EndpointLabel` (`TCP`, `HTTP`, `AMQP`) und `TickDuration` erweitert, wodurch das Tempo überall einheitlich als `1 Tick = <Dauer>` über `SimulationTimeFormatter` dargestellt wird.
    - `SimulationDashboard`: `WithNotice(...)` für nicht-kritische Status-/Tastenrückmeldungen getrennt von roten `WithAlert(...)`-Fehlermeldungen ergänzt.
    - `GaugeBar`: `AdaptiveBarWidth(bool twoColumn)` hinzugefügt, damit Balken in 2-Spalten-Layouts terminalbreitenabhängig skalieren und nicht mehr umbrechen.
  - Feldgeräte (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`): Einheitliche Header, Status-Badges (`BETRIEB`/`PAUSIERT`/`STÖRUNG`/`BEREIT`), adaptive `GaugeBar`-Breiten, konsistente `Master-Sync`-/`Wetter-Sync`-/`RabbitMQ`-Zeilen, `Q`-Beenden-Support sowie Ersatz aller rohen `Console.WriteLine`-Tastenausgaben durch Dashboard-Notices (inklusive Behebung der UTF-8-Mojibake-Texte in `PV_Simulator` und Absicherung der `stderr`-Reconnect-Logs bei interaktiver TUI).
  - Infrastruktur & Monitoring (`Simulations-Master`, `WeatherSimulator`, `ModbusRabbitMqGateway`, `RabbitMqViewer`): `ModbusRabbitMqGateway` und `RabbitMqViewer` vollständig von manuellem `Grid`-Aufbau auf `SimulationDashboard` migriert; `Simulations-Master` und `WeatherSimulator` auf einheitliche `EndpointLabel`-/`TickDuration`-Header und `WithNotice` harmonisiert.
- **KI:** Google Gemini via Antigravity Assistant. Systematischer UI-Vergleich aller Konsolenprojekte, Diagnose des First-Frame-Clear-Bugs in `SimulationTheme` sowie Refactoring aller 8 Live-Dashboards und `TeamConsoleShared` nach Abstimmung mit dem Entwickler.
- **Artefact:** `TeamConsoleShared/SimulationTheme.cs`, `TeamConsoleShared/Layout/SimulationHeader.cs`, `TeamConsoleShared/Layout/SimulationDashboard.cs`, `TeamConsoleShared/Components/GaugeBar.cs`, `Dual-Port-Charger/ConsoleUI.cs`, `Dual-Port-Charger/SimulatorEngine.cs`, `Battery/ConsoleUi/ConsoleDashboard.cs`, `PV_Simulator/PV_Simulator/ConsoleApp/ConsoleStatusRenderer.cs`, `PV_Simulator/PV_Simulator/Simulation/SimulationRunner.cs`, `PV_Simulator/PV_Simulator/Simulation/PvSimulationMasterClient.cs`, `WindTurbine_Simulator/ConsoleApp/ConsoleStatusRenderer.cs`, `WindTurbine_Simulator/Simulation/WindTurbineSimulationRunner.cs`, `WindTurbine_Simulator/Simulation/WindSimulationMasterClient.cs`, `Simulations-Master/Program.cs`, `WeatherSimulator/ConsoleUi/WeatherConsoleDashboard.cs`, `ModbusRabbitMqGateway/Program.cs`, `RabbitMqViewer/Program.cs`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Clean-Build aller 18 Projekte in `dotNET_Programmierung_2026_Aufgabe_02.slnx` (`0 Fehler`) und erfolgreiche Ausführung sämtlicher 6 Test-Suites mit insgesamt 143/143 bestandenen Tests (`TeamRabbitMQShared.Tests` 13/13, `Dual-Port-Charger.Tests` 27/27, `Battery.Tests` 34/34, `WindTurbine_Simulator.Tests` 35/35, `Simulations-Master.Tests` 26/26, `WeatherSimulator.IntegrationTests` 8/8).
- **Comment:** Alle Live-Anwendungen teilen nun denselben Rendering-Lebenszyklus, einheitliche Tempo-/Status-Konventionen und artefaktfreie Tastenrückmeldungen, behalten dabei aber ihre fachspezifischen Layouts (z. B. 2 Ladepunkt-Karten im Charger oder Live-Tabellen in Gateway und Viewer).

### Behebung von Port-Konflikten bei laufenden Docker-Containern (Modbus-Fallback & Startup-Skripte)
- **Done:** Startfehler durch belegte Host-Ports bei gleichzeitig laufenden Docker-Containern (`energy-twin-simulations-master`, `energy-twin-dual-port-charger`, `energy-twin-windturbine`) umfassend behoben:
  - `TeamShared/TeamSharedModbus.cs`: Automatischer Port-Fallback in `FieldDeviceModbusServer.Start()` mit Schrittweite `+10` (`1502 → 1512`, `1503 → 1513`, `1504 → 1514`, `1505 → 1515`), sodass Ausweichports niemals die reservierten Standardports (`1502–1510`) anderer Feldgeräte belegen. Neue Properties `RequestedPort`, `BoundPort`, `UsedFallbackPort` sowie `FindAvailablePort(...)`.
  - Alle 4 Feldgeräte (`Dual-Port-Charger`, `Battery`, `PV_Simulator`, `WindTurbine_Simulator`) verwenden nun dynamisch den tatsächlichen `BoundPort` im Dashboard-Header, in der RabbitMQ-Telemetrie und zeigen bei aktivem Fallback eine klare Hinweis-Bannermeldung (`WithNotice`). `Dual-Port-Charger` unterstützt zudem optional `CHARGER_MODBUS_PORT`.
  - `Simulations-Master/Program.cs`: Saubere Erkennung von Port-Konflikten auf Port `1510` bereits vor dem Dashboard-Start mit verständlicher Spectre.Console-Hilfemeldung (Hinweis auf laufenden Docker-Container, Stop-Befehl oder alternativen Port).
  - `scripts/start-all.sh` & `scripts/start-all.ps1`: Automatische Erkennung laufender Docker-Container via `docker ps`; bereits containerisierte Dienste werden im Auswahlmenü automatisch abgewählt und mit `- läuft in Docker` markiert.
  - 2 neue Unit-Tests in `TeamRabbitMQShared.Tests/ModbusPortFallbackTests.cs` ergänzt.
- **KI:** Google Gemini via Antigravity Assistant. Analyse aller Port-Bindings über Docker Compose, `TeamShared`, Feldgeräte und Startup-Skripte; Entwurf der `+10`-Fallback-Strategie und vollständige Umsetzung nach Freigabe.
- **Artefact:** `TeamShared/TeamSharedModbus.cs`, `Dual-Port-Charger/Program.cs`, `Dual-Port-Charger/SimulatorEngine.cs`, `Dual-Port-Charger/ConsoleUI.cs`, `Battery/Simulation/BatteryModbusService.cs`, `Battery/Simulation/BatterySimulator.cs`, `Battery/ConsoleUi/ConsoleDashboard.cs`, `PV_Simulator/PV_Simulator/Modbus/PvModbusService.cs`, `PV_Simulator/PV_Simulator/Program.cs`, `PV_Simulator/PV_Simulator/Simulation/SimulationRunner.cs`, `WindTurbine_Simulator/Modbus/WindTurbineModbusService.cs`, `WindTurbine_Simulator/Program.cs`, `WindTurbine_Simulator/Simulation/WindTurbineSimulationRunner.cs`, `WindTurbine_Simulator/ConsoleApp/ConsoleStatusRenderer.cs`, `Simulations-Master/Program.cs`, `scripts/start-all.sh`, `scripts/start-all.ps1`, `TeamRabbitMQShared.Tests/ModbusPortFallbackTests.cs`, `TeamRabbitMQShared.Tests/Program.cs`, `README.md`, `PROJECT_CONTEXT.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** `bash -n scripts/start-all.sh` erfolgreich; Clean-Build der Solution (`0 Fehler`); `TeamRabbitMQShared.Tests` (`15/15 PASSED` inkl. beider neuer Modbus-Port-Fallback-Tests), `Dual-Port-Charger.Tests` (`27/27`), `Battery.Tests` (`34/34`), `WindTurbine_Simulator.Tests` (`35/35`).
- **Comment:** Durch die Kombination aus Docker-Container-Erkennung in den Startup-Skripten und automatischem `+10`-Modbus-Port-Fallback in `FieldDeviceModbusServer` lassen sich lokale Simulatoren nun konfliktfrei parallel zu laufenden Docker-Containern starten.

### Vollständige Docker-Containerisierung der übrigen Programme (`docker-compose.yml`)
- **Done:** Alle noch fehlenden ausführbaren Anwendungen des Energy Twin Systems containerisiert und container-tauglich gemacht:
  - Neue Multi-Stage .NET 10 Dockerfiles erstellt für `WeatherSimulator` (`aspnet:10.0`, HTTP `5005`), `Battery` (Modbus `1503`), `PV_Simulator` (Modbus `1504`, Weather-Callback `6000`), `ModbusRabbitMqGateway` sowie die beiden On-Demand-Werkzeuge `RabbitMqViewer` und `ModbusDiagnoseClient`.
  - Container-Networking & Headless-Betrieb umgesetzt:
    - `TeamShared/Weather/WeatherCallbackReceiver.cs`: Konfigurierbarer `WEATHER_CALLBACK_HOST` (z. B. `pv-simulator` / `windturbine-simulator`) und direkter `IPAddress.Any`-Bind über `TcpListener` im Container-Betrieb.
    - `PV_Simulator/PV_Simulator/ConsoleApp/ConsoleInput.cs`: Headless-Auto-Start über `PV_AUTO_START=true` / `DOTNET_RUNNING_IN_CONTAINER=true` mit konfigurierbaren Env-Vars (`PV_NOMINAL_POWER_KWP`, `PV_INVERTER_POWER_KW`, `PV_DEVICE_ID`), ohne lokale interaktive Prompts zu verändern.
    - `Battery`: Optionaler Auto-Modus beim Start über `BATTERY_AUTO_START=true` / `DOTNET_RUNNING_IN_CONTAINER=true`.
    - `ModbusRabbitMqGateway/GatewayConfiguration.cs`: Konfigurierbare Ziel-Hosts/Ports über `CHARGER_MODBUS_HOST`, `BATTERY_MODBUS_HOST`, `PV_MODBUS_HOST`, `WIND_MODBUS_HOST` (Fallback lokal: `127.0.0.1`).
  - `docker-compose.yml` um alle 4 neuen Backend-Dienste (`weather-simulator`, `battery`, `pv-simulator`, `modbus-rabbitmq-gateway`) sowie `rabbitmq-viewer` und `modbus-diagnose-client` unter `profiles: ["tools"]` erweitert; `windturbine-simulator` auf `http://weather-simulator:5005` umgestellt.
  - `scripts/start-all.sh` und `scripts/start-all.ps1` um Docker-Container-Erkennung für alle 7 Backend-Container erweitert.
  - Neuer Unit-Test `WeatherCallbackReceiver_ResolveCallbackUrl_SupportsContainerHostname` in `TeamRabbitMQShared.Tests/WeatherIntegrationTests.cs`; Dokumentation (`README.md`, `PROJECT_CONTEXT.md`, `Battery/README.md`, `PV_Simulator/README.md`, `WindTurbine_Simulator/README.md`) aktualisiert.
- **KI:** Google Gemini via Antigravity Assistant. Analyse der Container-Networking-Anforderungen (Callback-Hostnamen, Headless-Prompts, Kestrel-Bindung, Gateway-Hosts), Erstellung aller 6 Dockerfiles, Orchestrierung in `docker-compose.yml` sowie Test- und Dokumentationsabgleich.
- **Artefact:** `WeatherSimulator/Dockerfile`, `Battery/Dockerfile`, `PV_Simulator/Dockerfile`, `ModbusRabbitMqGateway/Dockerfile`, `RabbitMqViewer/Dockerfile`, `ModbusDiagnoseClient/Dockerfile`, `WindTurbine_Simulator/Dockerfile`, `docker-compose.yml`, `TeamShared/Weather/WeatherCallbackReceiver.cs`, `PV_Simulator/PV_Simulator/ConsoleApp/ConsoleInput.cs`, `Battery/Simulation/SimulationOptions.cs`, `Battery/Program.cs`, `Battery/Simulation/BatterySimulator.cs`, `ModbusRabbitMqGateway/GatewayConfiguration.cs`, `scripts/start-all.sh`, `scripts/start-all.ps1`, `TeamRabbitMQShared.Tests/WeatherIntegrationTests.cs`, `TeamRabbitMQShared.Tests/Program.cs`, `README.md`, `PROJECT_CONTEXT.md`, `Battery/README.md`, `PV_Simulator/README.md`, `WindTurbine_Simulator/README.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Clean-Build aller 18 Projekte (`0 Fehler`), `TeamRabbitMQShared.Tests` (`16/16 PASSED`), `Battery.Tests` (`34/34 PASSED`), `bash -n scripts/start-all.sh` sowie Syntaxprüfung der `docker-compose.yml`.
- **Comment:** Mit `docker compose up -d --build` lässt sich nun das komplette verteilte Energy-Twin-System inklusive Wetterdienst, aller vier Feldgeräte und Gateway reproduzierbar starten, während `RabbitMqViewer` und `ModbusDiagnoseClient` gezielt über `docker compose --profile tools run --rm <service>` interaktiv gestartet werden können.

## 2026-11-29 – Containerisiertes Web Dashboard, Docker-Container-Management & Master-RabbitMQ-Steuerung

### Web Dashboard (`WebDashboard`) & Docker-Orchestrierung (`feature/web-dashboard`)
- **Done:** Neue ASP.NET Core .NET 10 Web-Applikation (`WebDashboard`) als eigenständiger Docker-Container auf Branch `feature/web-dashboard` entwickelt, um sämtliche Energy-Twin-Container zu verwalten und Echtzeit-Telemetrie aller Simulatoren im Browser darzustellen:
  - **Docker-Container-Management (`WebDashboard/Services/DockerContainerService.cs`):** Direkte Anbindung an die Docker Engine HTTP API über `/var/run/docker.sock` (`SocketsHttpHandler` + `UnixDomainSocketEndPoint`, ohne zusätzliche NuGet-Pakete). Strikte Filterung auf Energy-Twin-Container mit Selbstschutz für `web-dashboard`, getrennte Ansichten für die **8 Core-Services** (+ Dashboard) und einen eigenen **Tools-Tab** (`rabbitmq-viewer`, `modbus-diagnose-client`), Einzelaktionen (`Start`, `Stop`, `Restart`), Sammelaktionen (`Start All Core`, `Stop Simulators`), Live-CPU/RAM-Metriken sowie ein durchsuchbarer **Log-Viewer** inkl. Docker-Stream-Demultiplexing und ANSI-Bereinigung.
  - **Echtzeit-Telemetrie, Energiebilanz & SignalR (`WebDashboard/Services/TelemetryStore.cs`, `SimulationBridgeWorker.cs`, `Hubs/DashboardHub.cs`, `Models/DashboardModels.cs`, `Program.cs`):**
    - Resiliente asynchrone RabbitMQ-Anbindung für Telemetrie (`sim.telemetry.#`), Master-Status (`sim.master.status`) und Remote-Steuerbefehle (`sim.commands.*`).
    - Automatische Deduplizierung nativer und Gateway-Telemetrieströme (u. a. Zusammenführung von `PV-FH-01` und `pv-1` unter Bevorzugung nativer Detailmetriken).
    - Berechnung der Live-Energiebilanz (PV + Wind Erzeugung, Charger-Last, Batteriefluss, Net Grid Balance) inkl. rollendem 120-Sekunden-Verlaufspuffer.
    - Periodisches REST-Polling des `WeatherSimulator` (`/api/weather/health`, `/api/weather/clients`, `/api/weather`) sowie nicht-blockierende TCP-Fallback-Abfrage auf `simulations-master:1510`.
    - Echtzeit-Push an Browser-Clients via SignalR Hub (`/hubs/dashboard`) plus REST-API (`/api/health`, `/api/snapshot`, `/api/commands/*`, `/api/containers/*`).
  - **Responsives Live-Frontend (`WebDashboard/wwwroot/index.html`, `styles.css`, `app.js`):** Zero-CDN Dark-Mode-UI mit nativem SignalR-WebSocket-Client, High-DPI Canvas-Echtzeit-Leistungsdiagramm, Aktivitätsprotokoll, Detailkarten und Remote-Steuerung für alle Simulatoren (`PV`, `Wind`, `Battery`, `Dual-Port-Charger`, `Weather`, `Simulations-Master`) sowie Container- und Tools-Verwaltung.
  - **Docker-, Solution- & Test-Integration:** Multi-Stage `WebDashboard/Dockerfile`, neuer Dienst `web-dashboard` (Port `8080`, `/var/run/docker.sock`-Mount) in `docker-compose.yml`, `WEB_DASHBOARD_PORT=8080` in `.env.example`, Aufnahme von `WebDashboard` und `WebDashboard.Tests` in `dotNET_Programmierung_2026_Aufgabe_02.slnx` sowie 4 neue Unit-Tests in `WebDashboard.Tests/WebDashboardTests.cs`.
- **KI:** Google Gemini via Antigravity Assistant. Analyse der bestehenden Container-Architektur, Abstimmung des Umsetzungskonzepts, Implementierung von Backend, Frontend, Dockerfile und Unit-Tests sowie End-to-End-Verifikation im laufenden Docker-Compose-Stack.
- **Artefact:** `WebDashboard/WebDashboard.csproj`, `WebDashboard/Dockerfile`, `WebDashboard/Program.cs`, `WebDashboard/Hubs/DashboardHub.cs`, `WebDashboard/Models/DashboardModels.cs`, `WebDashboard/Services/DockerContainerService.cs`, `WebDashboard/Services/TelemetryStore.cs`, `WebDashboard/Services/SimulationBridgeWorker.cs`, `WebDashboard/wwwroot/index.html`, `WebDashboard/wwwroot/styles.css`, `WebDashboard/wwwroot/app.js`, `WebDashboard.Tests/WebDashboard.Tests.csproj`, `WebDashboard.Tests/WebDashboardTests.cs`, `WebDashboard.Tests/Program.cs`, `docker-compose.yml`, `.env.example`, `dotNET_Programmierung_2026_Aufgabe_02.slnx`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Clean-Build aller 20 Projekte (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1`, 0 Fehler); `WebDashboard.Tests` (`4/4 PASSED`); `TeamRabbitMQShared.Tests` (`16/16 PASSED`); Live-End-to-End-Test via `docker compose up -d --build` (alle 9 Core-Container aktiv, `/api/health` und `/api/snapshot` liefern Live-Daten aller 4 Feldgeräte, Wetterdienst und Master; Stop/Start von `modbus-rabbitmq-gateway` über das Dashboard, Selbstschutz von `web-dashboard` und Log-Abruf verifiziert).
- **Comment:** Durch den Verzicht auf externe JS-CDNs und zusätzliche Docker-Client-NuGet-Pakete baut das `WebDashboard`-Image in wenigen Sekunden und funktioniert vollständig offline innerhalb des Docker-Compose-Stacks unter `http://localhost:8080`.

### Simulations-Master – Remote-Steuerung & Status-Publishing via RabbitMQ
- **Done:** `Simulations-Master` um eine nicht-blockierende RabbitMQ-Bridge (`MasterRabbitMqBridge`) erweitert, damit die zentrale Simulationsuhr direkt vom Web Dashboard aus gesteuert und überwacht werden kann:
  - Abonniert `sim.commands.master.#` sowie `sim.commands.*.master-1` und verarbeitet `Start`, `Pause`, `Resume`, `SetTimeStep` (String-Presets wie `15m`/`1h` oder Sekunden), `StepUp` und `StepDown`.
  - Publiziert sekündlich den aktuellen Master-Zustand (`isRunning`, `virtualTime`, `startVirtualTime`, `timeStepLabel`, `connectedClients`, `availableTimeSteps`) auf `sim.master.status`, ohne die Feldgeräte-Tabelle im `RabbitMqViewer` (`sim.telemetry.#`) zu beeinflussen.
  - `Simulations-Master/Simulations-Master.csproj`, `Simulations-Master/Dockerfile` und `docker-compose.yml` um die `TeamRabbitMQShared`-Referenz bzw. RabbitMQ-Umgebungsvariablen ergänzt; 3 neue Unit-Tests in `Simulations-Master.Tests/MasterRabbitMqBridgeTests.cs` hinzugefügt.
- **KI:** Google Gemini via Antigravity Assistant. Entwurf und Implementierung der asynchronen, verbindungsresilienten `MasterRabbitMqBridge` sowie der dazugehörigen Unit-Tests.
- **Artefact:** `Simulations-Master/MasterRabbitMqBridge.cs`, `Simulations-Master/Program.cs`, `Simulations-Master/Simulations-Master.csproj`, `Simulations-Master/Dockerfile`, `Simulations-Master.Tests/MasterRabbitMqBridgeTests.cs`, `Simulations-Master.Tests/Program.cs`, `docker-compose.yml`.
- **Test:** `Simulations-Master.Tests` (`29/29 PASSED`, inkl. der 3 neuen `MasterRabbitMqBridge`-Tests); Live-Verifikation via `POST /api/commands/master` (`Pause`, `SetTimeStep: 15m`, `Resume`, Rückstellung auf `1h`) gegen den laufenden Container `energy-twin-simulations-master`.
- **Comment:** Die RabbitMQ-Bridge läuft vollständig entkoppelt von der TCP-Zeitschritt-Barriere auf Port `1510` — fällt der Broker aus, taktet der Simulations-Master unverändert weiter und verbindet sich automatisch neu.

## 2026-12-01 – Web Dashboard: Tools-Tab, Container-Aktivierung & Interaktive Browser-Konsole

### Interaktive Terminal-Konsole (Tools & Core Container), Tool-Container-Verwaltung & Doku-Update
- **Done:** Den **Tools-Tab** im `WebDashboard` vollständig ausgebaut, eine 100% offline-fähige interaktive Browser-Konsole für **Tools-** und **Core-Container** implementiert sowie die zentrale Projektdokumentation aktualisiert:
  - **Tool-Container Aktivieren & Deaktivieren (`WebDashboard/Services/DockerContainerService.cs`, `Program.cs`):**
    - Neue REST-Endpunkte `POST /api/tools/{serviceName}/activate` und `POST /api/tools/{serviceName}/deactivate`.
    - Automatische Erkennung lokal gebauter Images (`GET /images/json`) und Compose-Netzwerke; noch nicht erstellte Tool-Container (`rabbitmq-viewer`, `modbus-diagnose-client`) werden per Docker Engine API (`POST /containers/create` + `start`) mit `Tty: true`, `OpenStdin: true`, `TERM=xterm-256color`, Compose-Labels und Umgebungsvariablen angelegt und gestartet. Beim Deaktivieren wird der Container sauber gestoppt (Logs bleiben erhalten, Reaktivierung erfolgt sofort).
  - **WebSocket-Terminal-Bridge (`WebDashboard/Services/DockerTerminalService.cs`, `Program.cs`):**
    - Neuer WebSocket-Endpunkt `GET /ws/containers/{idOrName}/terminal?mode=attach|exec&cols=&rows=` über `/var/run/docker.sock` (HTTP/1.1 `101 Upgrade: tcp` Hijacking).
    - Unterstützt **App Console (`attach`)** inkl. PTY-Resize (`/containers/{id}/resize`) für Spectre.Console-TUIs sowie inkrementelles 8-Byte-Stream-Demultiplexing für Non-TTY-Container und zusätzlich **Shell (`exec` `/bin/sh`)** für Container-Diagnose. Strikt auf Energy-Twin-Container begrenzt.
  - **100% Offline-fähiges Frontend & Cache-Schutz (`WebDashboard/wwwroot/vendor/xterm/*`, `index.html`, `styles.css`, `app.js`, `Program.cs`):**
    - `xterm.js` (5.5.0) + `addon-fit` (0.10.0) lokal unter `wwwroot/vendor/xterm/` gebündelt (kein CDN, vollständig offline im Docker-Image nutzbar).
    - Eingebettete **Interactive Console** im Tools-Tab mit Container-Auswahl (Tools & Core), Modus-Umschalter (`App Console` / `Shell (/bin/sh)`), Fullscreen-Modus, `^C`/Clear-Buttons, kontextbezogener Quick-Action-Leiste (Viewer-Hotkeys `C`/`R`/`Q`, Modbus-Docker-Hostnamen & Ports, Master-Hotkeys) sowie **Console**-Modal auf allen laufenden Core-Containern.
    - `Cache-Control: no-cache, no-store, must-revalidate` für `.html`/`.js`/`.css` in `StaticFileOptions` sowie Cache-Busting (`?v=2`) ergänzt, damit Browser nach einem Docker-Rebuild niemals veraltete Dashboard-Assets aus dem Cache laden.
  - **Docker Compose & Dokumentation (`docker-compose.yml`, `README.md`, `PROJECT_CONTEXT.md`, `AGENTS.md`, `docs/README.md`):**
    - `stdin_open: true`, `tty: true` und `TERM=xterm-256color` für alle interaktiven .NET-Core-Simulatoren sowie explizite Image-Tags für `rabbitmq-viewer` und `modbus-diagnose-client` ergänzt.
    - Zentrale Markdown-Dokumentation (`README.md`, `PROJECT_CONTEXT.md`, `AGENTS.md`, `docs/README.md`) auf 20 Projekte, 157 automatisierte Tests, das `WebDashboard` (Port `8080`) und den interaktiven Tools-/Console-Workflow aktualisiert.
- **KI:** Google Gemini (Antigravity Assistant). Vorab-Abstimmung des Architekturplans (Deactivate = Stop, 100% Offline-Bundling, Erweiterung auf Core-Container), Implementierung der Docker-Attach/Exec-WebSocket-Bridge, Einbindung der lokalen `xterm.js`-Assets, Diagnose des Browser-Caching-Verhaltens im Docker-Betrieb sowie Aktualisierung der Unit-Tests und Markdown-Dokumentation.
- **Artefact:** `WebDashboard/Services/DockerTerminalService.cs`, `WebDashboard/Services/DockerContainerService.cs`, `WebDashboard/Models/DashboardModels.cs`, `WebDashboard/Program.cs`, `WebDashboard/wwwroot/index.html`, `WebDashboard/wwwroot/styles.css`, `WebDashboard/wwwroot/app.js`, `WebDashboard/wwwroot/vendor/xterm/xterm.js`, `WebDashboard/wwwroot/vendor/xterm/xterm.css`, `WebDashboard/wwwroot/vendor/xterm/addon-fit.js`, `docker-compose.yml`, `WebDashboard.Tests/WebDashboardTests.cs`, `WebDashboard.Tests/Program.cs`, `README.md`, `PROJECT_CONTEXT.md`, `AGENTS.md`, `docs/README.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:** Clean-Build der gesamten Solution (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx --no-restore -m:1`, 0 Warnungen, 0 Fehler), `WebDashboard.Tests` (`8/8 PASSED`, inkl. 4 neuer Tests für Image-Auflösung, Tool-Container-Create-Payload, HTTP-101-Upgrade-Parsing und Non-TTY-Stream-Demuxing), JavaScript-Syntaxprüfung (`app.js` und `xterm`-Vendor-Dateien via JavaScriptCore) sowie Live-Verifikation im Docker-Compose-Stack (`docker compose --profile tools build` & `docker compose up -d --build`) im Browser unter `http://localhost:8080`.
- **Comment:** Für erstmalig gestartete Umgebungen werden die beiden Tools-Images einmalig mit `docker compose --profile tools build` gebaut; danach lassen sich `RabbitMqViewer` und `ModbusDiagnoseClient` direkt über das Web Dashboard aktivieren, deaktivieren und interaktiv im Browser bedienen. Durch explizite `no-cache`-Header auf statischen Web-Assets werden UI-Updates nach einem Container-Rebuild sofort wirksam.

## 2026-12-13 – Integration von InfluxDB & TelemetryPersistenceWorker in Docker Compose und Web Dashboard (LB05)

### Containerisierung Persistence Worker, Core-Orchestrierung & History-Tab im Web Dashboard
- **Done:** Die LB05-Persistenzschicht (`influxdb` und `TelemetryPersistenceWorker`) vollständig mit `docker-compose.yml` und dem `WebDashboard` verknüpft, ohne die bestehende Logik oder Tests in `TeamInfluxDbShared` und `TelemetryPersistenceWorker` zu verändern:
  - **Containerisierung & Docker Compose (`TelemetryPersistenceWorker/Dockerfile`, `docker-compose.yml`):**
    - Multi-Stage .NET 10 `Dockerfile` für `TelemetryPersistenceWorker` (`sdk:10.0` / `runtime:10.0`, `nuget.config`, Layer-Caching) erstellt.
    - Neuen Core-Service `telemetry-persistence-worker` (`energy-twin-persistence-worker`) in `docker-compose.yml` ergänzt (`depends_on` auf `rabbitmq` und `influxdb` jeweils `service_healthy`, optionale `SIMULATION_RUN_ID` mit leerem Default für automatische UTC-Run-ID pro Start).
    - `web-dashboard` um `INFLUXDB_URL=http://influxdb:8086`, `INFLUXDB_ORG`, `INFLUXDB_BUCKET`, `INFLUXDB_TOKEN` und `INFLUXDB_PUBLIC_URL=http://localhost:8086` erweitert.
  - **Core-Container-Orchestrierung (`WebDashboard/Services/DockerContainerService.cs`):**
    - `influxdb` (`Infrastructure`) und `telemetry-persistence-worker` (`Persistence`) in den Core-Katalog (`StackCatalog`, nun 11 Core-Container) aufgenommen.
    - Startreihenfolge (`OrderedStartupServices`) startet `rabbitmq` und `influxdb` zuerst; *Stop Simulators* (`OrderedStopSimulatorServices`) stoppt Worker, Gateway und Simulatoren, lässt jedoch `rabbitmq`, `influxdb` und `web-dashboard` als Basis-Infrastruktur laufen.
  - **Live-Health, LB05-Qualitätsstatus & History-Backend (`WebDashboard/Services/InfluxDbQueryService.cs`, `TelemetryStore.cs`, `SimulationBridgeWorker.cs`, `Models/DashboardModels.cs`, `Program.cs`):**
    - Neuer leichtgewichtiger `InfluxDbQueryService` direkt über `HttpClient` (`/health` und Flux `/api/v2/query` ohne neue NuGet-Abhängigkeiten) inkl. Multi-Table-Annotated-CSV-Parser, Flux-String-Escaping, virtueller Zeitfenster-Abfrage (`2000–2100 UTC`) und Ausdünnung großer Zeitreihen.
    - Neue REST-Endpunkte `GET /api/history/runs` und `GET /api/history/runs/{runId}` sowie periodischer InfluxDB-Health-Check im `SimulationBridgeWorker`.
    - `TelemetryStore` und `SimulatorDeviceView` um `SequenceNumber` und `QualityStatus` (inkl. Legacy-Fallback) erweitert.
  - **Frontend-Erweiterung (`WebDashboard/wwwroot/index.html`, `app.js`, `styles.css`):**
    - Neue `InfluxDB`-Status-Pill in der Topbar sowie Quick-Links (`Open UI ↗`) zur InfluxDB-Oberfläche (`:8086`) an der `influxdb`-Container-Card, im History-Tab und im Tools-Tab.
    - Farbcodierte `QualityStatus`-Badges (`GOOD`, `BOOTING`, `ERR`, `T_UNCERT`, …) und `Seq #…` auf den Simulator-Cards.
    - Neuer Tab **History & Persistence** mit `run_id`-Dropdown, 4 Run-KPIs, gemeinsamem High-DPI Canvas-Chart (`renderPowerChart`) für historische Zeitreihen und tabellarischer Geräte-Zusammenfassung (Punkte, Avg/Min/Max kW, Energie, letzte Sequenz, Quality-Verteilung, virtueller Zeitraum).
    - `influxdb`-Shell-Shortcuts (`influx ping`, `influx bucket list`) in der interaktiven Konsole ergänzt und Asset-Cache-Buster auf `?v=3` angehoben.
  - **Automatisierte Tests (`WebDashboard.Tests/WebDashboardTests.cs`, `Program.cs`):**
    - 4 neue Unit-Tests für Container-Katalog/Start-Stop-Reihenfolge, `QualityStatus`/`SequenceNumber`/InfluxDB-Health im `TelemetryStore`, Multi-Table-Flux-CSV-Parsing (`ParseRunsFromCsv`) sowie Run-Detail-Statistiken & Netzbilanz (`ParseRunDetailFromCsv`).
- **KI:** Google Gemini 4 Neon (High) via Antigravity Assistant. Vorab-Abstimmung des 4-teiligen Integrationsplans mit dem Entwickler, Entwurf des `InfluxDbQueryService` inkl. Flux-CSV-Parser gegen das LB05-Schema (`TelemetryPointMapper`), Umsetzung von Dockerfile, Compose, Backend, Frontend und Unit-Tests; Verifikation über Build, Tests, JS-Syntaxcheck und `docker compose config`.
- **Artefact:** `TelemetryPersistenceWorker/Dockerfile`, `docker-compose.yml`, `WebDashboard/Services/InfluxDbQueryService.cs`, `WebDashboard/Services/DockerContainerService.cs`, `WebDashboard/Services/TelemetryStore.cs`, `WebDashboard/Services/SimulationBridgeWorker.cs`, `WebDashboard/Models/DashboardModels.cs`, `WebDashboard/Program.cs`, `WebDashboard/wwwroot/index.html`, `WebDashboard/wwwroot/app.js`, `WebDashboard/wwwroot/styles.css`, `WebDashboard.Tests/WebDashboardTests.cs`, `WebDashboard.Tests/Program.cs`, `README.md`, `PROJECT_CONTEXT.md`, `AGENTS.md`, `docs/README.md`, `docs/tutorial-influxdb.md`, `docs/lb05-e2e-verification.md`, `.agents/skills/run-simulators/SKILL.md`, `skills/run-simulators/SKILL.md`, `docs/development-journal/Alexander-Graf.md`.
- **Test:**
  - Vollständiger Solution-Build (`dotnet build dotNET_Programmierung_2026_Aufgabe_02.slnx -m:1 --no-restore`): 0 Fehler, 0 Warnungen.
  - `WebDashboard.Tests`: 12/12 PASSED (inkl. aller 4 neuen InfluxDB-/Worker-/LB05-Tests).
  - Regressionstests: `TeamInfluxDbShared.Tests` (10/10), `TelemetryPersistenceWorker.Tests` (15/15), `TeamRabbitMQShared.Tests` (23/23), `Battery.Tests` (34/34), `Dual-Port-Charger.Tests` (27/27), `WindTurbine_Simulator.Tests` (35/35) alle PASSED.
  - JavaScript-Syntaxprüfung (`WebDashboard/wwwroot/app.js` via JavaScriptCore): `JS SYNTAX OK`.
  - Docker-Compose-Validierung (`docker compose config -q`): Exit-Code 0.
- **Comment:** Durch die Verwendung reiner HTTP-/Flux-Aufrufe benötigt `WebDashboard` kein zusätzliches InfluxDB-Client-NuGet-Paket und bleibt schlank sowie offline-buildbar. Mit `docker compose up -d --build` startet nun der gesamte LB05-Stack inklusive `influxdb`, `telemetry-persistence-worker` und `web-dashboard` geschlossen aus einem Befehl.

### Neuer Agent-Skill `sync-markdown-docs` zur konsistenten Pflege der Projekt-Dokumentation
- **Done:** Eigenen wiederverwendbaren Agent-Skill `sync-markdown-docs` unter `.agents/skills/sync-markdown-docs/SKILL.md` (inkl. Spiegel unter `skills/sync-markdown-docs/SKILL.md`) erstellt und in `AGENTS.md` (Abschnitt 7) eingetragen. Der Skill definiert einen klaren 4-Schritt-Workflow zum gezielten Prüfen und Aktualisieren aller Projekt-`.md`-Dateien (ohne `docs/development-journal/`) anhand der Source-of-Truth-Dateien (`.slnx`, `docker-compose.yml`, `.env.example`, `DockerContainerService`, Test-Suites und Skill-Spiegel).
- **KI:** Google Gemini 4 Neon (High) via Antigravity Assistant. Strukturierung der Prüf-Checkliste, Abgrenzung zum `development-journal`-Skill und Synchronisierung mit `AGENTS.md`.
- **Artefact:** `.agents/skills/sync-markdown-docs/SKILL.md`, `skills/sync-markdown-docs/SKILL.md`, `AGENTS.md`, `docs/development-journal/Alexander-Graf.md`.
- **Comment:** Künftige Dokumentations-Updates nach Features oder Pulls lassen sich damit gezielt über den Skill anstoßen, sodass Projekt-, Container-, Port- und Testzahlen über alle `.md`-Dateien hinweg konsistent bleiben.
