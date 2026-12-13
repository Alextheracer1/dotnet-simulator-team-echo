// ==============================================================================
// Energy Twin 2026 (LB05) - Flux Example Queries
// ==============================================================================
// IMPORTANT: Always filter by virtual simulation time range (start/stop) and run_id,
// NEVER by wall-clock relative ranges like range(start: -15m), because VirtualTime
// may represent historical Salzburg weather dates or fast-forwarded simulations.
// ==============================================================================

// 1. Query all telemetry for a specific simulation run within a virtual time window
from(bucket: "sensordata")
  |> range(start: 2025-07-15T00:00:00Z, stop: 2025-07-16T00:00:00Z)
  |> filter(fn: (r) => r._measurement == "device_telemetry")
  |> filter(fn: (r) => r.run_id == "run-2026-01")

// 2. Query active power (W) and quality_status for a specific device instance
from(bucket: "sensordata")
  |> range(start: 2025-07-15T00:00:00Z, stop: 2025-07-16T00:00:00Z)
  |> filter(fn: (r) => r._measurement == "device_telemetry")
  |> filter(fn: (r) => r.run_id == "run-2026-01")
  |> filter(fn: (r) => r.device_id == "battery-1")
  |> filter(fn: (r) => r._field == "active_power_w" or r._field == "battery_soc_pct" or r._field == "quality_status")
  |> pivot(rowKey: ["_time"], columnKey: ["_field"], valueColumn: "_value")

// 3. Cross-instance aggregation per device_type (e.g., all PV or Battery instances)
from(bucket: "sensordata")
  |> range(start: 2025-07-15T00:00:00Z, stop: 2025-07-16T00:00:00Z)
  |> filter(fn: (r) => r._measurement == "device_telemetry")
  |> filter(fn: (r) => r.run_id == "run-2026-01")
  |> filter(fn: (r) => r.device_type == "pv")
  |> filter(fn: (r) => r._field == "active_power_w")
  |> group(columns: ["device_id"])
  |> mean()
