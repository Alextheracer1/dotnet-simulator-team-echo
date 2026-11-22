# 🐳 Tutorial: Simulations-Master mit Docker & Compose einrichten

Dieses Tutorial beschreibt Schritt für Schritt, wie der zentrale Taktgeber **Simulations-Master** des verteilten Systems **Energy Twin 2026** containerisiert, über ein gemeinsames Docker-Bridge-Netzwerk eingebunden und von Simulatoren auf dem Host oder in Containern angesprochen wird.

---

## 1. Architektur & Netzwerkeinbindung

Der `Simulations-Master` fungiert als zentraler Koordinator für die virtuelle Zeit und die Zeitschritt-Barriere (`TimeStep`-Barriere) über ein zeilenbasiertes JSON-Protokoll auf TCP-Port `1510`.

```
                      ┌──────────────────────────────────────────────┐
                      │              Docker Host / LAN               │
                      │                                              │
                      │   ┌──────────────────────────────────────┐   │
                      │   │  Bridge-Netzwerk: energy-twin-network │   │
                      │   │                                      │   │
                      │   │   ┌──────────────────────────────┐   │   │
                      │   │   │  Simulations-Master (1510)   │   │   │
                      │   │   │  (Container: simulations-    │   │   │
                      │   │   │   master)                    │   │   │
                      │   │   └──────────────▲───────────────┘   │   │
                      │   │                  │ (simulations-     │   │
                      │   │                  │  master:1510)     │   │
                      │   │   ┌──────────────┴───────────────┐   │   │
                      │   │   │  Containerisierte Simulatoren│   │   │
                      │   │   │  (z.B. Weather, Battery)     │   │   │
                      │   │   └──────────────────────────────┘   │   │
                      │   └──────────────────▲───────────────────┘   │
                      │                      │                       │
                      │              Port-Mapping: 1510:1510         │
                      │                      │                       │
                      │   ┌──────────────────▼───────────────────┐   │
                      │   │  Lokale Simulatoren auf Host / LAN   │   │
                      │   │  (Dual-Port-Charger, Battery, PV,    │   │
                      │   │   127.0.0.1:1510 oder Host-IP:1510)  │   │
                      │   └──────────────────────────────────────┘   │
                      └──────────────────────────────────────────────┘
```

### Netzwerk-Modi im Überblick:
* **Container-zu-Container:** Andere Services im gleichen Docker-Netzwerk (`energy-twin-network`) verbinden sich direkt über den DNS-Namen `simulations-master:1510`.
* **Host-zu-Container:** Lokale .NET-Simulatoren auf dem Entwicklerrechner verbinden sich über `127.0.0.1:1510` (oder `localhost:1510`).
* **Team-zu-Team (LAN):** Andere Teammitglieder im selben lokalen Netzwerk können die Simulation einbinden, indem sie sich mit `<Host-IP>:1510` verbinden.

---

## 2. Dockerfile-Struktur (Multi-Stage Build)

Das [Simulations-Master/Dockerfile](file:///C:/Users/nazar/VSComunity_Repository/NET/RabbitMQ3/Simulations-Master/Dockerfile) nutzt ein schlankes Multi-Stage-Verfahren basierend auf den offiziellen Microsoft .NET 10 Images:

1. **Build-Stage (`mcr.microsoft.com/dotnet/sdk:10.0`):**
   * Kopieren der `.csproj`-Dateien und `nuget.config`.
   * Unabhängiges `dotnet restore` zur optimalen Ausnutzung des Docker-Layer-Cachings.
   * Kompilierung und Veröffentlichung als Release-Artefakt (`/app/publish`).
2. **Runtime-Stage (`mcr.microsoft.com/dotnet/runtime:10.0`):**
   * Minimales Runtime-Image ohne SDK-Overhead.
   * Standardmäßig aktivierter Auto-Start (`SIMULATION_MASTER_AUTO_START=true`), damit der virtuelle Takt auch im Headless-Modus sofort anläuft.
   * Freigabe von Port `1510` (`EXPOSE 1510`).

---

## 3. Konfiguration über Umgebungsvariablen

In [.env.example](file:///C:/Users/nazar/VSComunity_Repository/NET/RabbitMQ3/.env.example) sind die Konfigurationsparameter definiert:

| Variable | Standardwert | Beschreibung |
| :--- | :--- | :--- |
| `SIMULATION_MASTER_PORT` | `1510` | TCP-Port, auf dem der Master lauscht. |
| `SIMULATION_MASTER_TIME_STEP` | `1s` | Schrittweite der Simulationsuhr (z. B. `1s`, `10s`, `1m`, `15m`, `1h`, `24h`). |
| `SIMULATION_MASTER_AUTO_START` | `true` | Startet den Zeittakt automatisch bei Container-Start (`true` / `false`). |

---

## 4. Ausführung & Verwaltung

### 4.1 Starten mit Docker Compose (Empfohlen)

Starten des Simulations-Masters zusammen mit RabbitMQ im Hintergrund:

```bash
docker compose up -d
```

Nur den Simulations-Master starten oder neu bauen:

```bash
docker compose up -d --build simulations-master
```

### 4.2 Manuelles Bauen und Starten mit Docker CLI

Alternativ kann das Image direkt gebaut und als Einzelcontainer gestartet werden:

```bash
# Image bauen (vom Projekt-Root aus):
docker build -t energy-twin-simulations-master -f Simulations-Master/Dockerfile .

# Container im Hintergrund ausführen:
docker run -d \
  --name energy-twin-simulations-master \
  -p 1510:1510 \
  -e SIMULATION_MASTER_AUTO_START=true \
  -e SIMULATION_MASTER_TIME_STEP=1s \
  energy-twin-simulations-master
```

### 4.3 Container-Logs überwachen

Da im Container keine interaktive Tastatursteuerung verfügbar ist, gibt der Simulations-Master bei umgeleitetem Output strukturierte Konsolenlogs aus:

```bash
docker compose logs -f simulations-master
```

*Beispielausgabe:*
```text
[MASTER] Time: 2026-11-20 22:15:00 | Step: 1s | Clients: 2 | Running: True
[MASTER] Time: 2026-11-20 22:15:01 | Step: 1s | Clients: 2 | Running: True
```

### 4.4 Stoppen des Containers

```bash
docker compose stop simulations-master
# oder Gesamtsystem beenden:
docker compose down
```

---

## 5. Simulatoren mit dem Master verbinden

### Ausführung auf dem Host (lokales Terminal)
```bash
# Vor dem Start der Simulatoren prüfen:
export SIMULATION_MASTER_HOST=127.0.0.1
export SIMULATION_MASTER_PORT=1510

# Battery-Simulator starten:
dotnet run --project Battery/Battery.csproj
```

### Ausführung in einem anderen Docker-Container
Wird ein Feldgerät (z. B. Battery oder Dual-Port-Charger) ebenfalls containerisiert und in das Netzwerk `energy-twin-network` eingebunden, lautet die Konfiguration:
```yaml
environment:
  SIMULATION_MASTER_HOST: simulations-master
  SIMULATION_MASTER_PORT: 1510
networks:
  - energy-twin-net
```
