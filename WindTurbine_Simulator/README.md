# 🌀 Windkraftanlagen-Simulator (Vestas V90 3.0 MW)

Digitaler Zwilling einer modernen 3,0-MW-Windenergieanlage (Vestas V90 Klasse) mit aerodynamischem Auftriebs-/Leistungsmodell ($P = \frac{1}{2} \rho A c_p v^3$), kubischer Teillastcharakteristik, Nennleistungsbegrenzung, automatischer Pitch- und Rotordrehzahlregelung, Modbus-TCP-Feldbus (Port 1505), nativer RabbitMQ-Telemetrie/Befehlsanbindung, Realdaten-Wetteranbindung (Port 6100) und Master-Zeitsynchronisation (Port 1510).

Entwickelt von **Nikolas Giesen** im Rahmen der Lehrveranstaltung *.NET Programmierung für industrienahe Anwendungen* (Leistungsbeurteilungen LB01–LB04, Team Echo).

---

## 📑 Inhaltsverzeichnis

- [Architektur & Schnittstellen](#-architektur--schnittstellen)
- [Docker-Containerisierung (Aufgabe 04 / Schritt 5)](#-docker-containerisierung-aufgabe-04--schritt-5)
  - [Build-Anleitung](#build-anleitung)
  - [Starten mit Docker Compose (Empfohlen)](#starten-mit-docker-compose-empfohlen)
  - [Starten als Standalone-Container (`docker run`)](#starten-als-standalone-container-docker-run)
  - [Umgebungsvariablen](#umgebungsvariablen)
  - [Status, Logs & Überwachung](#status-logs--überwachung)
  - [Kontrolliertes Beenden](#kontrolliertes-beenden)
- [Bedienung & Betriebsmodi im Container](#-bedienung--betriebsmodi-im-container)
  - [Reproduzierbarer Auto-Modus (Container-Standard)](#reproduzierbarer-auto-modus-container-standard)
  - [Fernsteuerung über RabbitMQ (Commands)](#fernsteuerung-über-rabbitmq-commands)
  - [Fernsteuerung über Modbus TCP](#fernsteuerung-über-modbus-tcp)
  - [Lokale Tastatursteuerung (Außerhalb von Docker)](#lokale-tastatursteuerung-außerhalb-von-docker)
- [Modbus Registerbelegung (LB02 Standard)](#-modbus-registerbelegung-lb02-standard)
- [Physikalisches Berechnungsmodell](#-physikalisches-berechnungsmodell)
- [Automatisierte Tests (xUnit)](#-automatisierte-tests-xunit)

---

## 🏛️ Architektur & Schnittstellen

Der `WindTurbine_Simulator` kommuniziert über alle vier Schichten des verteilten Simulationssystems:

| Schnittstelle | Protokoll / Port | Richtung | Funktion |
| :--- | :--- | :--- | :--- |
| **Modbus TCP Server** | Port `1505` (Unit ID 1) | Eingehend (Server) | Bereitstellung der LB02-Register (1–12) sowie der gerätespezifischen Register (13–18: Windgeschwindigkeit, Rotor-RPM, Pitch-Winkel) für Gateways und Polling-Clients. |
| **Simulations-Master** | TCP `1510` (JSON Lines) | Ausgehend (Client) | Registrierung als `wind-1`, Empfang virtueller Zeitschritte (`TimeStep`), Bestätigung an der Zeitschritt-Barriere via `Acknowledgement` und autonomer lokaler Offline-Fallback bei Verbindungsverlust. |
| **Weather-Simulator** | HTTP REST `5005` & Callback `6100` | Bidirektional | Dynamische Registrierung beim Wetterdienst und Empfang realer stündlicher Salzburger Wetter-Snapshots via Push-Callback. |
| **RabbitMQ Publisher** | AMQP `5672` (`sim.exchange`) | Ausgehend (Publisher) | Publiziert periodisch standardisierte Telemetriedaten auf `sim.telemetry.wind.wind-1`. |
| **RabbitMQ Consumer** | AMQP `5672` (`sim.exchange`) | Eingehend (Consumer) | Abonniert Steuerbefehle auf `sim.commands.wind.#` (`SetPowerLimit`, `TriggerFault`, `ResetFault`). |

---

## 🐳 Docker-Containerisierung (Aufgabe 04 / Schritt 5)

Das Projekt verfügt über ein versioniertes Multi-Stage Dockerfile ([WindTurbine_Simulator/Dockerfile](Dockerfile)) basierend auf offiziellen Microsoft .NET 10 Images:
* **Build-Stage:** `mcr.microsoft.com/dotnet/sdk:10.0` (kompiliert `WindTurbine_Simulator` und die Bibliotheken `TeamShared`, `TeamConsoleShared`, `TeamRabbitMQShared` mit Schicht-Caching über `dotnet restore`).
* **Runtime-Stage:** `mcr.microsoft.com/dotnet/runtime:10.0` (schlankes, gehärtetes Runtime-Basis-Image).

### Build-Anleitung

Da das Projekt abhängige Shared-Bibliotheken nutzt, wird der Build aus dem Hauptverzeichnis des Repositories ausgeführt:

```bash
# Über Docker Compose:
docker compose build windturbine-simulator

# Oder direkt via Docker CLI:
docker build -f WindTurbine_Simulator/Dockerfile -t windturbine-simulator:latest .
```

### Starten mit Docker Compose (Empfohlen)

In der zentralen [docker-compose.yml](../docker-compose.yml) ist der Dienst `windturbine-simulator` vorkonfiguriert und startet automatisch im Verbund mit RabbitMQ und Simulations-Master:

```bash
# Gesamte Simulation inklusive Broker, Master und Windkraftanlage starten:
docker compose up -d

# Nur die Windkraftanlage starten (RabbitMQ & Master starten als Abhängigkeiten mit):
docker compose up -d windturbine-simulator
```

### Starten als Standalone-Container (`docker run`)

```bash
docker run -d \
  --name energy-twin-windturbine \
  -p 1505:1505 \
  -p 6100:6100 \
  -e WIND_AUTO_START=true \
  -e RABBITMQ_HOST=host.docker.internal \
  -e RABBITMQ_PORT=5672 \
  -e SIMULATION_MASTER_HOST=host.docker.internal \
  -e SIMULATION_MASTER_PORT=1510 \
  -e WEATHER_SIMULATOR_URL=http://host.docker.internal:5005 \
  windturbine-simulator:latest
```

### Umgebungsvariablen

| Variable | Standardwert | Beschreibung |
| :--- | :--- | :--- |
| `WIND_AUTO_START` | `true` | Automatischer Start ohne Tastaturabfrage (Container-Headless-Betrieb) |
| `WIND_MODBUS_PORT` | `1505` | TCP-Port des internen Modbus TCP-Servers |
| `WIND_MODBUS_UNIT_ID`| `1` | Modbus Unit-Identifier (Standard: 1) |
| `WIND_WEATHER_PORT` | `6100` | Lokaler Port für HTTP-Wetter-Push-Callbacks |
| `WEATHER_CALLBACK_HOST` | `windturbine-simulator` (Compose) / `127.0.0.1` | Hostname für die Registrierung der Callback-URL beim `WeatherSimulator` |
| `WEATHER_SIMULATOR_URL` | `http://weather-simulator:5005` | Basis-URL des zentralen Wetterdienstes |
| `SIMULATION_MASTER_HOST` | `simulations-master` / `host.docker.internal` | Hostname/IP des zentralen `Simulations-Master` |
| `SIMULATION_MASTER_PORT` | `1510` | TCP-Port des `Simulations-Master` |
| `RABBITMQ_HOST` | `rabbitmq` / `localhost` | Hostname/IP des RabbitMQ-Brokers |
| `RABBITMQ_PORT` | `5672` | AMQP-Port des Brokers |
| `RABBITMQ_USER` | `guest` | Benutzername für RabbitMQ |
| `RABBITMQ_PASS` | `guest` | Passwort für RabbitMQ |
| `SIMULATION_CSV_LOGGING` | `false` | Aktiviert optionales CSV-Logging (`true` schreibt nach `logs/windturbine-simulator/wind-1.csv`) |
| `SIMULATION_LOG_DIR` | *(leer)* | Optionales Basisverzeichnis für CSV-Logs (aktiviert CSV-Logging implizit) |

### Status, Logs & Überwachung

1. **Konsolen-Live-Logs des Containers:**
   ```bash
   docker logs -f energy-twin-windturbine
   ```
2. **Live-Telemetrie im Viewer:**
   Der `RabbitMqViewer` visualisiert die Datenströme der Windenergieanlage live:
   ```bash
   dotnet run --project RabbitMqViewer/RabbitMqViewer.csproj
   ```
3. **Modbus TCP Diagnose:**
   Mit dem `ModbusDiagnoseClient` kann der Modbus-Server des Containers auf Port 1505 live ausgelesen werden:
   ```bash
   dotnet run --project ModbusDiagnoseClient/ModbusDiagnoseClient.csproj
   ```

### Kontrolliertes Beenden

```bash
# Dienst stoppen:
docker compose stop windturbine-simulator

# Container sauber entfernen:
docker compose down
```

---

## 🎮 Bedienung & Betriebsmodi im Container

### Reproduzierbarer Auto-Modus (Container-Standard)
Beim Start im Container erkennt die Anwendung die Umgebung (`WIND_AUTO_START=true` oder `DOTNET_RUNNING_IN_CONTAINER=true`) und wechselt ohne blockierende Tastaturprompts sofort in den **Auto-Modus**:
* Rechnet Zeitschritte synchron mit dem Simulations-Master hoch.
* Bezieht Realdaten-Wetter-Snapshots über den Callback-Empfänger (Port 6100).
* Bei Verbindungsverlust zum Master greift der integrierte autonome **Offline-Fallback** und simuliert die Anlage auf Basis des letzten Zeitschritts autark weiter.

### Fernsteuerung über RabbitMQ (Commands)
Steuerbefehle können asynchron an das Topic `sim.commands.wind.wind-1` (oder `sim.commands.wind.#`) gesendet werden:
* **Leistungsbegrenzung (Curtailment):**
  ```json
  {"commandType": "SetPowerLimit", "value": 1500.0}
  ```
* **Störungs-Simulation:**
  ```json
  {"commandType": "TriggerFault"}
  ```
  *(Setzt Wirkleistung sofort auf 0 kW, Fehlercode 1 und dreht die Rotorblätter auf 90° Fahnenstellung).*
* **Fehler-Reset:**
  ```json
  {"commandType": "ResetFault"}
  ```

### Fernsteuerung über Modbus TCP
Über einen Modbus-Client (z. B. `ModbusDiagnoseClient`) können folgende Register beschrieben werden:
* **Register 10–11 (Setpoint / Float32):** Neuer Leistungssollwert in Watt oder kW.
* **Register 12 (ResetError / Int16):** Schreiben von `1` setzt einen aktiven Fehler zurück.

### Lokale Tastatursteuerung (Außerhalb von Docker)
Beim direkten Start auf dem Host (`dotnet run --project WindTurbine_Simulator/WindTurbine_Simulator.csproj`) steht die interaktive Konsole zur Verfügung (Start/Pause und Schrittweite werden zentral über den `Simulations-Master` gesteuert):
* `F` / `R`: Manuelle Störung auslösen bzw. zurücksetzen.
* `Q` / `Ctrl+C`: Geordnetes Beenden mit Freigabe aller Sockets.

---

## 📋 Modbus Registerbelegung (LB02 Standard)

| Register | Name | Datentyp | Einheit | Beschreibung |
| :---: | :--- | :--- | :--- | :--- |
| **1** | `OperatingState` | Int16 | – | 0=Off, 1=Booting, 2=Running, 3=Error |
| **2** | `ErrorCode` | Int16 | – | 0=None, 1=Störung/Fault |
| **3–4** | `ActivePower` | Float32 | Watt | Aktuelle elektrische Wirkleistung |
| **5–6** | `CumulativeEnergy`| Float32 | kWh | Kumulierte Gesamtenergie |
| **7–8** | `VirtualTime` | Int32 | Unix-Sekunden | Aktuelle Simulationszeit |
| **9** | `OnOffState` | Int16 | – | 1 = Eingeschaltet |
| **10–11**| `Setpoint` | Float32 | Watt / kW | Externe Leistungsvorgabe |
| **12** | `ResetError` | Int16 | – | Schreiben von `1` setzt Fehler zurück |
| **13–14**| `WindSpeed` | Float32 | m/s | Aktuelle Windgeschwindigkeit |
| **15–16**| `RotorRpm` | Float32 | U/min | Rotordrehzahl |
| **17–18**| `PitchAngle` | Float32 | Grad | Anstellwinkel der Rotorblätter |

---

## 🔬 Physikalisches Berechnungsmodell

Die Wirkleistung der Windkraftanlage basiert auf dem Standard-Auftriebsmodell:

$$P_{\text{aero}} = \frac{1}{2} \cdot \rho \cdot A \cdot c_p \cdot v^3$$

* $\rho = 1{,}225\,\text{kg/m}^3$ (Standard-Luftdichte bei 15°C auf Meereshöhe)
* $A = 8.000\,\text{m}^2$ (Rotorfläche einer Vestas V90, Durchmesser $\approx 90\,\text{m}$)
* $c_p = 0{,}42$ (Aerodynamischer Leistungsbeiwert)
* $P_{\text{rated}} = 3.000\,\text{kW}$ (Nennleistung des Synchrongenerators)
* $v_{\text{cut-in}} = 2{,}5\,\text{m/s}$ (Einschaltwindgeschwindigkeit)
* $v_{\text{rated}} \approx 11{,}4\,\text{m/s}$ (Ab hier regelt die Pitch-Steuerung die Leistung auf $3.000\,\text{kW}$ ab)
* $v_{\text{cut-out}} = 25{,}0\,\text{m/s}$ (Sturmabschaltung / Fahnenstellung bei 90°)

---

## 🧪 Automatisierte Tests (xUnit)

Die mathematische und protokollarische Korrektheit wird über die eigene xUnit-Testsuite in `WindTurbine_Simulator.Tests` sichergestellt:

```bash
dotnet run --project WindTurbine_Simulator.Tests/WindTurbine_Simulator.Tests.csproj --no-build -m:1
```
*(Alle 35/35 Tests für Gerätemodell, Grenzwert-Clipping, Energieberechnung und Master-Barriere-Quittierung erfolgreich).*

