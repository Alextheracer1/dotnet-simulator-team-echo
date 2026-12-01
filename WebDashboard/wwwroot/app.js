(() => {
  "use strict";

  const RECORD_SEP = "\u001e";

  const state = {
    snapshot: null,
    activeTab: "overview",
    wsConnected: false,
    visibleSeries: { pv: true, wind: true, charger: true, battery: true, net: true },
    hoverIndex: null,
    busyContainers: new Set(),
    logModal: {
      open: false,
      containerId: null,
      containerName: "",
      rawLines: [],
      timerId: null
    }
  };

  // --- Utilities ---
  const $ = (id) => document.getElementById(id);

  function escapeHtml(str) {
    return String(str ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;");
  }

  function fmtNum(val, decimals = 2) {
    if (val === null || val === undefined || Number.isNaN(Number(val))) return "—";
    return Number(val).toFixed(decimals);
  }

  function fmtIsoTime(iso, showDate = true) {
    if (!iso) return "—";
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "—";
    const pad = (n) => String(n).padStart(2, "0");
    const datePart = `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;
    const timePart = `${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}:${pad(d.getUTCSeconds())}`;
    return showDate ? `${datePart} ${timePart} UTC` : `${timePart}`;
  }

  function fmtLocalTime(iso) {
    if (!iso) return "—";
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "—";
    return d.toLocaleTimeString([], { hour12: false });
  }

  function normalizePercent(val) {
    if (val === null || val === undefined || Number.isNaN(Number(val))) return 0;
    const n = Number(val);
    return n <= 1.01 ? n * 100 : n;
  }

  function showToast(message, isSuccess = true) {
    const stack = $("toastStack");
    const el = document.createElement("div");
    el.className = `toast ${isSuccess ? "toast-ok" : "toast-err"}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => el.remove(), 4200);
  }

  async function apiPost(url, body = null) {
    try {
      const opts = { method: "POST", headers: {} };
      if (body !== null) {
        opts.headers["Content-Type"] = "application/json";
        opts.body = JSON.stringify(body);
      }
      const res = await fetch(url, opts);
      let data = null;
      try { data = await res.json(); } catch {}
      const msg = data?.message || (res.ok ? "Action completed." : `Request failed (HTTP ${res.status})`);
      showToast(msg, res.ok && (data?.success !== false));
      return { ok: res.ok, data };
    } catch (err) {
      showToast(`Network error: ${err.message}`, false);
      return { ok: false, data: null };
    }
  }

  // --- SignalR Native WebSocket Client (Zero CDN Dependencies) ---
  let ws = null;
  let reconnectTimer = null;
  let fallbackPollTimer = null;

  function connectSignalR() {
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) return;

    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const url = `${proto}//${location.host}/hubs/dashboard`;

    try {
      ws = new WebSocket(url);
    } catch {
      scheduleReconnect();
      return;
    }

    ws.onopen = () => {
      ws.send(JSON.stringify({ protocol: "json", version: 1 }) + RECORD_SEP);
    };

    ws.onmessage = (evt) => {
      const frames = String(evt.data).split(RECORD_SEP).filter(Boolean);
      for (const frame of frames) {
        let msg;
        try { msg = JSON.parse(frame); } catch { continue; }

        if (Object.keys(msg).length === 0) {
          // Handshake complete
          state.wsConnected = true;
          updateConnectionPills();
          ws.send(JSON.stringify({ type: 1, target: "RequestSnapshot", arguments: [] }) + RECORD_SEP);
          continue;
        }

        if (msg.type === 6) {
          // SignalR Ping -> reply Pong
          if (ws.readyState === WebSocket.OPEN) {
            ws.send(JSON.stringify({ type: 6 }) + RECORD_SEP);
          }
          continue;
        }

        if (msg.type === 1 && msg.target === "SnapshotUpdated" && Array.isArray(msg.arguments) && msg.arguments[0]) {
          applySnapshot(msg.arguments[0]);
        }
      }
    };

    ws.onclose = () => {
      state.wsConnected = false;
      updateConnectionPills();
      scheduleReconnect();
    };

    ws.onerror = () => {
      try { ws.close(); } catch {}
    };
  }

  function scheduleReconnect() {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(() => {
      reconnectTimer = null;
      connectSignalR();
    }, 2500);
  }

  async function fetchSnapshotFallback() {
    if (state.wsConnected) return;
    try {
      const res = await fetch("/api/snapshot");
      if (res.ok) {
        const snap = await res.json();
        applySnapshot(snap);
      }
    } catch {}
  }

  // --- Navigation ---
  function switchTab(tabName) {
    state.activeTab = tabName;
    document.querySelectorAll(".nav-tab").forEach((btn) => {
      const active = btn.dataset.tab === tabName;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-selected", String(active));
    });
    document.querySelectorAll(".tab-panel").forEach((panel) => {
      panel.classList.toggle("active", panel.id === `tab-${tabName}`);
    });
    if (tabName === "overview") {
      requestAnimationFrame(drawChart);
    }
  }

  // --- Snapshot Rendering ---
  function applySnapshot(snap) {
    state.snapshot = snap;
    renderHeader(snap);
    updateConnectionPills();
    renderOverview(snap);
    renderSimulatorsTab(snap);
    renderContainersTabs(snap);
  }

  function setPill(elId, ok, warn = false) {
    const el = $(elId);
    if (!el) return;
    el.className = `pill ${ok ? "pill-ok" : warn ? "pill-warn" : "pill-err"}`;
  }

  function updateConnectionPills() {
    const conn = state.snapshot?.connections;
    setPill("pillSignalR", state.wsConnected, !state.wsConnected && !!state.snapshot);
    if (!conn) return;
    setPill("pillRabbit", conn.rabbitMqConnected);
    setPill("pillMaster", conn.masterReachable);
    setPill("pillWeather", conn.weatherApiReachable);
    setPill("pillDocker", conn.dockerAvailable);
  }

  function renderHeader(snap) {
    const m = snap.master;
    $("hdrVirtualTime").textContent = m?.virtualTime ? fmtIsoTime(m.virtualTime, true) : "Waiting for Master…";
    $("hdrTimeStep").textContent = m?.timeStepLabel || "—";

    const toggleBtn = $("hdrMasterToggle");
    const toggleLbl = $("hdrMasterToggleLabel");
    if (m?.isRunning) {
      toggleBtn.className = "btn btn-sm btn-warning";
      toggleLbl.textContent = "⏸ Pause";
      toggleBtn.dataset.nextCmd = "Pause";
    } else {
      toggleBtn.className = "btn btn-sm btn-success";
      toggleLbl.textContent = "▶ Resume";
      toggleBtn.dataset.nextCmd = "Resume";
    }

    const coreRunning = (snap.coreContainers || []).filter((c) => c.state === "running").length;
    const coreTotal = (snap.coreContainers || []).length;
    $("badgeCoreCount").textContent = `${coreRunning}/${coreTotal}`;

    const toolsRunning = (snap.toolContainers || []).filter((c) => c.state === "running").length;
    const toolsTotal = (snap.toolContainers || []).length;
    $("badgeToolsCount").textContent = `${toolsRunning}/${toolsTotal}`;
  }

  function renderOverview(snap) {
    const b = snap.energyBalance;
    $("kpiTotalGen").innerHTML = `${fmtNum(b.totalGenerationKw)} <span class="unit">kW</span>`;
    $("kpiGenBreakdown").textContent = `PV ${fmtNum(b.pvPowerKw)} kW · Wind ${fmtNum(b.windPowerKw)} kW`;

    $("kpiChargerLoad").innerHTML = `${fmtNum(b.chargerLoadKw)} <span class="unit">kW</span>`;
    $("kpiChargerSub").textContent = `Cumulative ${fmtNum(b.totalChargerEnergyKwh)} kWh`;

    const batMode = b.batteryPowerKw > 0.05 ? "Charging" : b.batteryPowerKw < -0.05 ? "Discharging" : "Idle";
    $("kpiBatteryMode").textContent = batMode;
    $("kpiBatteryPower").innerHTML = `${b.batteryPowerKw > 0 ? "+" : ""}${fmtNum(b.batteryPowerKw)} <span class="unit">kW</span>`;
    $("kpiBatterySoc").textContent = b.batterySocPercent !== null && b.batterySocPercent !== undefined
      ? `SOC ${fmtNum(b.batterySocPercent, 1)}%`
      : "SOC —";

    const netTag = b.netGridBalanceKw > 0.5 ? "Surplus (Export)" : b.netGridBalanceKw < -0.5 ? "Deficit (Import)" : "Balanced";
    $("kpiNetTag").textContent = netTag;
    $("kpiNetGrid").innerHTML = `${b.netGridBalanceKw > 0 ? "+" : ""}${fmtNum(b.netGridBalanceKw)} <span class="unit">kW</span>`;
    $("kpiNetGrid").style.color = b.netGridBalanceKw >= 0 ? "#86efac" : "#fca5a5";
    $("kpiNetSub").textContent = `Gen ${fmtNum(b.totalGenerationKw)} − Load ${fmtNum(b.chargerLoadKw)} − Bat ${fmtNum(b.batteryPowerKw)}`;

    $("msgCounterSubtitle").textContent =
      `${snap.connections.rabbitMqMessagesReceived.toLocaleString()} telemetry msgs · ${snap.connections.rabbitMqCommandsSent} commands sent`;

    // Activity list
    const actList = $("activityList");
    const acts = snap.recentActivity || [];
    if (acts.length === 0) {
      actList.innerHTML = `<div class="empty-hint">Waiting for system events…</div>`;
    } else {
      actList.innerHTML = acts.slice(0, 25).map((a) => `
        <div class="activity-item sev-${escapeHtml(a.severity)}">
          <span class="activity-time">${fmtLocalTime(a.timestampUtc)}</span>
          <span class="activity-cat">${escapeHtml(a.category)}</span>
          <span class="activity-msg">${escapeHtml(a.message)}</span>
        </div>
      `).join("");
    }

    // Compact live simulator cards
    const grid = $("overviewDevicesGrid");
    grid.innerHTML = (snap.devices || []).map((d) => renderOverviewDeviceCard(d)).join("");

    // Compact core containers
    const cGrid = $("overviewContainersGrid");
    cGrid.innerHTML = (snap.coreContainers || []).map((c) => {
      const badge = containerStateBadge(c.state, c.health);
      return `
        <div class="mini-container-card">
          <div class="mini-container-meta">
            <div class="mini-container-name">${escapeHtml(c.displayName)}</div>
            <div class="mini-container-sub">${escapeHtml(c.status || c.state)}</div>
          </div>
          <div style="display:flex;align-items:center;gap:0.4rem;">
            ${badge}
            ${c.state !== "not_created" ? `<button class="btn btn-xs btn-ghost" data-logs-id="${escapeHtml(c.id || c.serviceName)}" data-logs-name="${escapeHtml(c.displayName)}">Logs</button>` : ""}
          </div>
        </div>
      `;
    }).join("");

    if (state.activeTab === "overview") {
      drawChart();
    }
  }

  function renderOverviewDeviceCard(d) {
    const icon = deviceIcon(d.deviceType);
    const badge = deviceBadge(d);
    const m = d.metrics || {};

    let extraHtml = "";
    if (d.deviceType === "pv") {
      extraHtml = `
        <div class="kv-list">
          <div class="kv-item"><div class="kv-k">Irradiance</div><div class="kv-v">${fmtNum(m.Irradiance, 0)} W/m²</div></div>
          <div class="kv-item"><div class="kv-k">Daily Energy</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Cloud Cover</div><div class="kv-v">${fmtNum(m.CloudCover, 0)}%</div></div>
          <div class="kv-item"><div class="kv-k">Temp</div><div class="kv-v">${fmtNum(m.Temperature, 1)} °C</div></div>
        </div>`;
    } else if (d.deviceType === "wind") {
      extraHtml = `
        <div class="kv-list">
          <div class="kv-item"><div class="kv-k">Wind Speed</div><div class="kv-v">${fmtNum(m.WindSpeed, 1)} m/s</div></div>
          <div class="kv-item"><div class="kv-k">Rotor</div><div class="kv-v">${fmtNum(m.RotorRpm, 1)} RPM</div></div>
          <div class="kv-item"><div class="kv-k">Pitch</div><div class="kv-v">${fmtNum(m.PitchAngle, 1)}°</div></div>
          <div class="kv-item"><div class="kv-k">Energy</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh, 1)} kWh</div></div>
        </div>`;
    } else if (d.deviceType === "battery") {
      const soc = Number(m.BatterySOC ?? 0);
      const barClass = soc < 20 ? "bar-fill-red" : soc < 45 ? "bar-fill-amber" : "bar-fill-green";
      extraHtml = `
        <div class="bar-group">
          <div class="bar-label-row"><span>State of Charge</span><strong>${fmtNum(soc, 1)}%</strong></div>
          <div class="bar-track"><div class="bar-fill ${barClass}" style="width:${Math.max(0, Math.min(100, soc))}%"></div></div>
        </div>
        <div class="kv-list">
          <div class="kv-item"><div class="kv-k">Voltage / Curr</div><div class="kv-v">${fmtNum(m.BatteryVoltage, 0)} V · ${fmtNum(m.BatteryCurrent, 0)} A</div></div>
          <div class="kv-item"><div class="kv-k">Setpoint</div><div class="kv-v">${m.SetpointKW !== undefined ? fmtNum(m.SetpointKW, 1) + " kW" : "Auto"}</div></div>
        </div>`;
    } else if (d.deviceType === "charger") {
      const soc1 = normalizePercent(m.SOC1);
      const soc2 = normalizePercent(m.SOC2);
      const p1 = m.ActivePower1 !== undefined ? fmtNum(m.ActivePower1 / 1000, 1) + " kW" : "—";
      const p2 = m.ActivePower2 !== undefined ? fmtNum(m.ActivePower2 / 1000, 1) + " kW" : "—";
      extraHtml = `
        <div class="bar-group">
          <div class="bar-label-row"><span>Port 1 (${p1})</span><strong>${fmtNum(soc1, 0)}%</strong></div>
          <div class="bar-track"><div class="bar-fill bar-fill-blue" style="width:${Math.max(0, Math.min(100, soc1))}%"></div></div>
        </div>
        <div class="bar-group">
          <div class="bar-label-row"><span>Port 2 (${p2})</span><strong>${fmtNum(soc2, 0)}%</strong></div>
          <div class="bar-track"><div class="bar-fill bar-fill-blue" style="width:${Math.max(0, Math.min(100, soc2))}%"></div></div>
        </div>`;
    }

    return `
      <div class="device-mini-card">
        <div class="device-mini-top">
          <div class="device-title">${icon} ${escapeHtml(d.displayName)}</div>
          ${badge}
        </div>
        <div class="device-power-big">${fmtNum(d.activePowerKw)} <span class="unit" style="font-size:0.85rem;color:var(--text-muted)">kW</span></div>
        ${extraHtml}
      </div>
    `;
  }

  // --- Simulators & Controls Tab ---
  function renderSimulatorsTab(snap) {
    // Master panel
    const m = snap.master;
    const mBadge = $("masterStateBadge");
    if (!m.isReachable) {
      mBadge.className = "status-badge badge-err";
      mBadge.textContent = "Offline";
    } else if (m.isRunning) {
      mBadge.className = "status-badge badge-ok";
      mBadge.textContent = "Running";
    } else {
      mBadge.className = "status-badge badge-warn";
      mBadge.textContent = "Paused";
    }

    $("masterMetrics").innerHTML = `
      <div class="kv-item"><div class="kv-k">Virtual Time</div><div class="kv-v">${m.virtualTime ? fmtIsoTime(m.virtualTime, true) : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">Time Step</div><div class="kv-v">${escapeHtml(m.timeStepLabel)}</div></div>
      <div class="kv-item"><div class="kv-k">TCP Clients</div><div class="kv-v">${m.connectedClients}</div></div>
      <div class="kv-item"><div class="kv-k">Status Source</div><div class="kv-v">${escapeHtml(m.source)}</div></div>
    `;

    const steps = m.availableTimeSteps || ["1s", "10s", "1m", "15m", "1h", "2h", "12h", "24h", "7d"];
    $("masterStepPills").innerHTML = steps.map((s) => `
      <button class="step-pill ${s === m.timeStepLabel ? "active" : ""}" data-master-step="${escapeHtml(s)}">${escapeHtml(s)}</button>
    `).join("");

    // Weather panel
    const w = snap.weather;
    const wBadge = $("weatherStateBadge");
    wBadge.className = `status-badge ${w.isReachable ? "badge-ok" : "badge-err"}`;
    wBadge.textContent = w.isReachable ? w.status : "Offline";

    const cw = w.currentWeather;
    $("weatherMetrics").innerHTML = `
      <div class="kv-item"><div class="kv-k">Temperature</div><div class="kv-v">${cw ? fmtNum(cw.temperatureC, 1) + " °C" : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">Wind Speed</div><div class="kv-v">${cw ? fmtNum(cw.windSpeedMps, 1) + " m/s" : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">Cloud Cover</div><div class="kv-v">${cw ? fmtNum(cw.cloudCoverPercent, 0) + "%" : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">Solar Elev / Az</div><div class="kv-v">${cw ? fmtNum(cw.elevation, 1) + "° / " + fmtNum(cw.azimuth, 0) + "°" : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">Precipitation</div><div class="kv-v">${cw ? fmtNum(cw.precipitationMm, 2) + " mm" : "—"}</div></div>
      <div class="kv-item"><div class="kv-k">CSV Records</div><div class="kv-v">${w.totalRecords ? w.totalRecords.toLocaleString() : "—"}</div></div>
    `;

    const clients = w.registeredClients || [];
    $("weatherClientsList").innerHTML = clients.length === 0
      ? `<span class="empty-hint">No field devices registered yet</span>`
      : clients.map((cl) => `<span class="chip">${escapeHtml(cl.deviceId)} (${escapeHtml(cl.deviceType)})</span>`).join("");

    // Field device control cards (preserve user input values while typing!)
    const activeEl = document.activeElement;
    const activeInputId = activeEl && activeEl.tagName === "INPUT" ? activeEl.id : null;
    const savedValues = {};
    document.querySelectorAll("#simulatorControlGrid input").forEach((inp) => {
      if (inp.id) savedValues[inp.id] = inp.value;
    });

    const simGrid = $("simulatorControlGrid");
    simGrid.innerHTML = (snap.devices || []).map((d) => renderSimulatorControlCard(d)).join("");

    for (const [id, val] of Object.entries(savedValues)) {
      const inp = $(id);
      if (inp) inp.value = val;
    }
    if (activeInputId && $(activeInputId)) {
      $(activeInputId).focus();
    }
  }

  function renderSimulatorControlCard(d) {
    const icon = deviceIcon(d.deviceType);
    const badge = deviceBadge(d);
    const m = d.metrics || {};
    const sources = (d.activeSources || []).length > 0 ? d.activeSources.join(" + ") : "none";

    let metricsHtml = "";
    let controlsHtml = "";

    if (d.deviceType === "pv") {
      const limitStr = m.PowerLimitKw !== undefined ? `${fmtNum(m.PowerLimitKw, 1)} kW` : "Unlimited";
      metricsHtml = `
        <div class="metric-row-3">
          <div class="kv-item"><div class="kv-k">Active Power</div><div class="kv-v">${fmtNum(d.activePowerKw)} kW</div></div>
          <div class="kv-item"><div class="kv-k">Daily Energy</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Power Limit</div><div class="kv-v">${limitStr}</div></div>
          <div class="kv-item"><div class="kv-k">Irradiance</div><div class="kv-v">${fmtNum(m.Irradiance, 0)} W/m²</div></div>
          <div class="kv-item"><div class="kv-k">Ambient Temp</div><div class="kv-v">${fmtNum(m.Temperature, 1)} °C</div></div>
          <div class="kv-item"><div class="kv-k">Cloud Cover</div><div class="kv-v">${fmtNum(m.CloudCover, 0)}%</div></div>
        </div>`;
      controlsHtml = `
        <div class="control-row">
          <input id="inpPvLimit" type="number" step="0.5" min="0" max="50" value="5" class="input input-sm input-num" placeholder="kW" />
          <button class="btn btn-sm btn-primary" data-dev-action="pv-limit" data-dev-id="${escapeHtml(d.deviceId)}">Set Limit (kW)</button>
          <button class="btn btn-sm btn-ghost" data-dev-action="pv-clear" data-dev-id="${escapeHtml(d.deviceId)}">Clear Limit</button>
        </div>
        <div class="btn-group">
          <button class="btn btn-sm btn-danger" data-cmd-type="TriggerFault" data-target-type="pv" data-target-id="${escapeHtml(d.deviceId)}">Trigger Fault</button>
          <button class="btn btn-sm btn-success" data-cmd-type="ResetFault" data-target-type="pv" data-target-id="${escapeHtml(d.deviceId)}">Reset Fault</button>
        </div>`;
    } else if (d.deviceType === "wind") {
      const limitStr = m.PowerLimitKw !== undefined ? `${fmtNum(m.PowerLimitKw, 1)} kW` : "Unlimited";
      metricsHtml = `
        <div class="metric-row-3">
          <div class="kv-item"><div class="kv-k">Active Power</div><div class="kv-v">${fmtNum(d.activePowerKw)} kW</div></div>
          <div class="kv-item"><div class="kv-k">Cumulative</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh, 1)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Power Limit</div><div class="kv-v">${limitStr}</div></div>
          <div class="kv-item"><div class="kv-k">Wind Speed</div><div class="kv-v">${fmtNum(m.WindSpeed, 2)} m/s</div></div>
          <div class="kv-item"><div class="kv-k">Rotor RPM</div><div class="kv-v">${fmtNum(m.RotorRpm, 1)} RPM</div></div>
          <div class="kv-item"><div class="kv-k">Pitch Angle</div><div class="kv-v">${fmtNum(m.PitchAngle, 1)}°</div></div>
        </div>`;
      controlsHtml = `
        <div class="control-row">
          <input id="inpWindLimit" type="number" step="50" min="0" max="3000" value="1500" class="input input-sm input-num" placeholder="kW" />
          <button class="btn btn-sm btn-primary" data-dev-action="wind-limit" data-dev-id="${escapeHtml(d.deviceId)}">Set Limit (kW)</button>
          <button class="btn btn-sm btn-ghost" data-dev-action="wind-clear" data-dev-id="${escapeHtml(d.deviceId)}">Clear Limit</button>
        </div>
        <div class="btn-group">
          <button class="btn btn-sm btn-danger" data-cmd-type="TriggerFault" data-target-type="wind" data-target-id="${escapeHtml(d.deviceId)}">Trigger Fault</button>
          <button class="btn btn-sm btn-success" data-cmd-type="ResetFault" data-target-type="wind" data-target-id="${escapeHtml(d.deviceId)}">Reset Fault</button>
        </div>`;
    } else if (d.deviceType === "battery") {
      const soc = Number(m.BatterySOC ?? 0);
      const barClass = soc < 20 ? "bar-fill-red" : soc < 45 ? "bar-fill-amber" : "bar-fill-green";
      metricsHtml = `
        <div class="bar-group" style="margin-bottom:0.75rem;">
          <div class="bar-label-row"><span>Battery State of Charge</span><strong>${fmtNum(soc, 1)}%</strong></div>
          <div class="bar-track"><div class="bar-fill ${barClass}" style="width:${Math.max(0, Math.min(100, soc))}%"></div></div>
        </div>
        <div class="metric-row-3">
          <div class="kv-item"><div class="kv-k">Active Power</div><div class="kv-v">${d.activePowerKw > 0 ? "+" : ""}${fmtNum(d.activePowerKw)} kW</div></div>
          <div class="kv-item"><div class="kv-k">Setpoint</div><div class="kv-v">${m.SetpointKW !== undefined ? fmtNum(m.SetpointKW, 1) + " kW" : "—"}</div></div>
          <div class="kv-item"><div class="kv-k">Voltage / Curr</div><div class="kv-v">${fmtNum(m.BatteryVoltage, 0)} V / ${fmtNum(m.BatteryCurrent, 1)} A</div></div>
          <div class="kv-item"><div class="kv-k">Charged</div><div class="kv-v">${fmtNum(m.ChargeEnergyKwh, 1)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Discharged</div><div class="kv-v">${fmtNum(m.DischargeEnergyKwh, 1)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Total Energy</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh, 1)} kWh</div></div>
        </div>`;
      controlsHtml = `
        <div class="control-row">
          <input id="inpBatterySetpoint" type="number" step="5" min="-200" max="200" value="25" class="input input-sm input-num" placeholder="kW" />
          <button class="btn btn-sm btn-primary" data-dev-action="battery-setpoint" data-dev-id="${escapeHtml(d.deviceId)}">Set Power (kW)</button>
          <button class="btn btn-sm btn-ghost" data-cmd-type="SetMode" data-target-type="battery" data-target-id="${escapeHtml(d.deviceId)}" data-cmd-str="auto">Auto Mode</button>
          <button class="btn btn-sm btn-ghost" data-cmd-type="SetMode" data-target-type="battery" data-target-id="${escapeHtml(d.deviceId)}" data-cmd-str="manual">Manual Mode</button>
        </div>
        <div class="btn-group">
          <button class="btn btn-sm btn-danger" data-cmd-type="TriggerFault" data-target-type="battery" data-target-id="${escapeHtml(d.deviceId)}">Trigger Fault</button>
          <button class="btn btn-sm btn-success" data-cmd-type="ResetFault" data-target-type="battery" data-target-id="${escapeHtml(d.deviceId)}">Reset Fault</button>
        </div>`;
    } else if (d.deviceType === "charger") {
      const soc1 = normalizePercent(m.SOC1);
      const tgt1 = m.TargetSOC1 !== undefined ? normalizePercent(m.TargetSOC1) : null;
      const soc2 = normalizePercent(m.SOC2);
      const tgt2 = m.TargetSOC2 !== undefined ? normalizePercent(m.TargetSOC2) : null;
      const p1Kw = m.ActivePower1 !== undefined ? fmtNum(m.ActivePower1 / 1000, 1) + " kW" : "—";
      const p2Kw = m.ActivePower2 !== undefined ? fmtNum(m.ActivePower2 / 1000, 1) + " kW" : "—";

      metricsHtml = `
        <div class="metric-row-3">
          <div class="kv-item"><div class="kv-k">Total Power</div><div class="kv-v">${fmtNum(d.activePowerKw)} kW</div></div>
          <div class="kv-item"><div class="kv-k">Cumulative</div><div class="kv-v">${fmtNum(d.cumulativeEnergyKwh)} kWh</div></div>
          <div class="kv-item"><div class="kv-k">Modbus Port</div><div class="kv-v">${d.modbusPort}</div></div>
        </div>
        <div class="bar-group" style="margin-bottom:0.55rem;">
          <div class="bar-label-row"><span>Port 1 · ${p1Kw}</span><strong>${fmtNum(soc1, 0)}%${tgt1 !== null ? " → " + fmtNum(tgt1, 0) + "%" : ""}</strong></div>
          <div class="bar-track"><div class="bar-fill bar-fill-blue" style="width:${Math.max(0, Math.min(100, soc1))}%"></div></div>
        </div>
        <div class="bar-group" style="margin-bottom:0.75rem;">
          <div class="bar-label-row"><span>Port 2 · ${p2Kw}</span><strong>${fmtNum(soc2, 0)}%${tgt2 !== null ? " → " + fmtNum(tgt2, 0) + "%" : ""}</strong></div>
          <div class="bar-track"><div class="bar-fill bar-fill-blue" style="width:${Math.max(0, Math.min(100, soc2))}%"></div></div>
        </div>`;
      controlsHtml = `
        <div class="control-row">
          <input id="inpChargerLimit" type="number" step="10" min="10" max="600" value="150" class="input input-sm input-num" placeholder="kW" />
          <button class="btn btn-sm btn-primary" data-dev-action="charger-limit" data-dev-id="${escapeHtml(d.deviceId)}">Set Limit (kW)</button>
          <button class="btn btn-sm btn-warning" data-cmd-type="ToggleCar" data-target-type="charger" data-target-id="${escapeHtml(d.deviceId)}" data-cmd-val="1">Toggle Car P1</button>
          <button class="btn btn-sm btn-warning" data-cmd-type="ToggleCar" data-target-type="charger" data-target-id="${escapeHtml(d.deviceId)}" data-cmd-val="2">Toggle Car P2</button>
        </div>
        <div class="btn-group">
          <button class="btn btn-sm btn-danger" data-cmd-type="TriggerFault" data-target-type="charger" data-target-id="${escapeHtml(d.deviceId)}">Trigger Fault</button>
          <button class="btn btn-sm btn-success" data-cmd-type="ResetFault" data-target-type="charger" data-target-id="${escapeHtml(d.deviceId)}">Reset Fault</button>
        </div>`;
    }

    return `
      <div class="panel">
        <div class="panel-header">
          <div>
            <h3 class="panel-title">${icon} ${escapeHtml(d.displayName)}</h3>
            <p class="panel-subtitle">ID: <code>${escapeHtml(d.deviceId)}</code> · Modbus :${d.modbusPort} · Source: ${escapeHtml(sources)} · ${d.messageCount} msgs</p>
          </div>
          ${badge}
        </div>
        ${metricsHtml}
        <div class="control-block">
          <div class="control-label">Remote Control (RabbitMQ)</div>
          ${controlsHtml}
        </div>
      </div>
    `;
  }

  // --- Containers & Tools Tabs ---
  function renderContainersTabs(snap) {
    $("dockerBannerStatus").textContent = snap.connections.dockerStatusMessage || "Docker status unknown";
    $("coreContainersGrid").innerHTML = (snap.coreContainers || []).map(renderContainerCard).join("");
    $("toolContainersGrid").innerHTML = (snap.toolContainers || []).map(renderContainerCard).join("");
  }

  function renderContainerCard(c) {
    const targetId = c.id || c.serviceName;
    const isBusy = state.busyContainers.has(targetId);
    const isRunning = c.state === "running";
    const isNotCreated = c.state === "not_created";
    const portsText = (c.ports && c.ports.length > 0) ? c.ports.join(", ") : "Internal only";
    const cpuText = c.cpuPercent !== null && c.cpuPercent !== undefined ? `${fmtNum(c.cpuPercent, 1)}%` : "—";
    const memText = c.memoryUsageMb !== null && c.memoryUsageMb !== undefined ? `${fmtNum(c.memoryUsageMb, 0)} MB` : "—";

    const badge = containerStateBadge(c.state, c.health);
    const selfNote = c.isProtected ? `<span class="status-badge badge-info">Protected (Self)</span>` : "";

    return `
      <div class="container-card">
        <div class="container-card-top">
          <div>
            <div class="container-name">${escapeHtml(c.displayName)}</div>
            <div class="container-sub">${escapeHtml(c.name)} · <span class="role-tag">${escapeHtml(c.roleGroup)}</span></div>
          </div>
          ${badge}
        </div>
        <div class="container-desc">${escapeHtml(c.description)}</div>
        <div class="container-meta-grid">
          <div class="kv-item"><div class="kv-k">Status</div><div class="kv-v">${escapeHtml(c.status || c.state)}</div></div>
          <div class="kv-item"><div class="kv-k">Ports</div><div class="kv-v">${escapeHtml(portsText)}</div></div>
          <div class="kv-item"><div class="kv-k">CPU</div><div class="kv-v">${cpuText}</div></div>
          <div class="kv-item"><div class="kv-k">Memory</div><div class="kv-v">${memText}</div></div>
        </div>
        <div class="container-actions">
          ${selfNote}
          ${!c.isProtected && !isNotCreated ? `
            <button class="btn btn-sm btn-success" data-container-act="start" data-container-id="${escapeHtml(targetId)}" ${isRunning || isBusy ? "disabled" : ""}>▶ Start</button>
            <button class="btn btn-sm btn-danger" data-container-act="stop" data-container-id="${escapeHtml(targetId)}" ${!isRunning || isBusy ? "disabled" : ""}>⏹ Stop</button>
            <button class="btn btn-sm btn-warning" data-container-act="restart" data-container-id="${escapeHtml(targetId)}" ${isBusy ? "disabled" : ""}>↻ Restart</button>
          ` : ""}
          ${!isNotCreated ? `
            <button class="btn btn-sm btn-ghost" data-logs-id="${escapeHtml(targetId)}" data-logs-name="${escapeHtml(c.displayName)}">📄 Logs</button>
          ` : `<span class="empty-hint">Not created via Compose yet</span>`}
        </div>
      </div>
    `;
  }

  function containerStateBadge(stateStr, health) {
    if (stateStr === "running") {
      if (health === "unhealthy") return `<span class="status-badge badge-err">Unhealthy</span>`;
      if (health === "healthy") return `<span class="status-badge badge-ok">Healthy</span>`;
      return `<span class="status-badge badge-ok">Running</span>`;
    }
    if (stateStr === "restarting") return `<span class="status-badge badge-warn">Restarting</span>`;
    if (stateStr === "exited") return `<span class="status-badge badge-err">Stopped</span>`;
    if (stateStr === "not_created") return `<span class="status-badge badge-muted">Not Created</span>`;
    return `<span class="status-badge badge-muted">${escapeHtml(stateStr || "Unknown")}</span>`;
  }

  function deviceBadge(d) {
    if (d.connectivity === "Offline") return `<span class="status-badge badge-muted">Offline</span>`;
    if (d.operatingState === 3) return `<span class="status-badge badge-err">Fault</span>`;
    if (d.connectivity === "Stale") return `<span class="status-badge badge-warn">Stale</span>`;
    if (d.operatingState === 2) return `<span class="status-badge badge-ok">Running</span>`;
    return `<span class="status-badge badge-info">${escapeHtml(d.operatingStateLabel)}</span>`;
  }

  function deviceIcon(type) {
    switch ((type || "").toLowerCase()) {
      case "pv": return "☀️";
      case "wind": return "💨";
      case "battery": return "🔋";
      case "charger": return "🔌";
      default: return "⚙️";
    }
  }

  // --- High-DPI Real-Time Canvas Chart ---
  const SERIES_META = [
    { key: "pv", prop: "pvKw", label: "PV", color: "#facc15" },
    { key: "wind", prop: "windKw", label: "Wind", color: "#38bdf8" },
    { key: "charger", prop: "chargerKw", label: "Charger", color: "#fb923c" },
    { key: "battery", prop: "batteryKw", label: "Battery", color: "#a78bfa" },
    { key: "net", prop: "netGridKw", label: "Net Grid", color: "#22c55e" }
  ];

  function drawChart() {
    const canvas = $("powerChart");
    if (!canvas) return;
    const rect = canvas.parentElement.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;

    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.floor(rect.width * dpr);
    canvas.height = Math.floor(rect.height * dpr);

    const ctx = canvas.getContext("2d");
    ctx.scale(dpr, dpr);

    const W = rect.width;
    const H = rect.height;
    const pad = { top: 14, right: 16, bottom: 26, left: 54 };
    const plotW = W - pad.left - pad.right;
    const plotH = H - pad.top - pad.bottom;

    ctx.clearRect(0, 0, W, H);

    const history = state.snapshot?.history || [];
    if (history.length < 2) {
      ctx.fillStyle = "#617491";
      ctx.font = "13px -apple-system, sans-serif";
      ctx.textAlign = "center";
      ctx.fillText("Collecting live power samples…", W / 2, H / 2);
      return;
    }

    const activeSeries = SERIES_META.filter((s) => state.visibleSeries[s.key]);
    let minVal = 0;
    let maxVal = 10;
    for (const pt of history) {
      for (const s of activeSeries) {
        const v = Number(pt[s.prop] ?? 0);
        if (v < minVal) minVal = v;
        if (v > maxVal) maxVal = v;
      }
    }
    const range = Math.max(10, maxVal - minVal);
    minVal = minVal < 0 ? minVal - range * 0.1 : 0;
    maxVal = maxVal + range * 0.12;

    const xFor = (i) => pad.left + (i / (history.length - 1)) * plotW;
    const yFor = (v) => pad.top + ((maxVal - v) / (maxVal - minVal)) * plotH;

    // Grid lines & Y-axis labels
    const ticks = 5;
    ctx.strokeStyle = "rgba(36, 51, 75, 0.7)";
    ctx.lineWidth = 1;
    ctx.fillStyle = "#8ea1bd";
    ctx.font = "11px ui-monospace, monospace";
    ctx.textAlign = "right";

    for (let t = 0; t <= ticks; t++) {
      const val = minVal + ((maxVal - minVal) * t) / ticks;
      const y = yFor(val);
      ctx.beginPath();
      ctx.moveTo(pad.left, y);
      ctx.lineTo(W - pad.right, y);
      ctx.stroke();
      ctx.fillText(`${val.toFixed(0)}`, pad.left - 8, y + 4);
    }

    // Zero baseline if negative values exist
    if (minVal < 0 && maxVal > 0) {
      const y0 = yFor(0);
      ctx.strokeStyle = "rgba(148, 163, 184, 0.55)";
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      ctx.moveTo(pad.left, y0);
      ctx.lineTo(W - pad.right, y0);
      ctx.stroke();
      ctx.setLineDash([]);
    }

    // X-axis time labels
    ctx.fillStyle = "#617491";
    ctx.textAlign = "center";
    const xLabelCount = Math.min(5, history.length);
    for (let k = 0; k < xLabelCount; k++) {
      const idx = Math.round((k / (xLabelCount - 1)) * (history.length - 1));
      const pt = history[idx];
      const lbl = pt.virtualTime ? fmtIsoTime(pt.virtualTime, false) : fmtLocalTime(pt.timestampUtc);
      ctx.fillText(lbl, xFor(idx), H - 7);
    }

    // Series lines
    for (const s of activeSeries) {
      ctx.beginPath();
      ctx.strokeStyle = s.color;
      ctx.lineWidth = s.key === "net" ? 2.4 : 1.9;
      history.forEach((pt, idx) => {
        const x = xFor(idx);
        const y = yFor(Number(pt[s.prop] ?? 0));
        if (idx === 0) ctx.moveTo(x, y);
        else ctx.lineTo(x, y);
      });
      ctx.stroke();
    }

    // Hover crosshair
    if (state.hoverIndex !== null && state.hoverIndex >= 0 && state.hoverIndex < history.length) {
      const idx = state.hoverIndex;
      const hx = xFor(idx);
      ctx.strokeStyle = "rgba(226, 232, 240, 0.35)";
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(hx, pad.top);
      ctx.lineTo(hx, pad.top + plotH);
      ctx.stroke();

      for (const s of activeSeries) {
        const y = yFor(Number(history[idx][s.prop] ?? 0));
        ctx.fillStyle = s.color;
        ctx.beginPath();
        ctx.arc(hx, y, 3.6, 0, Math.PI * 2);
        ctx.fill();
      }
    }
  }

  function setupChartHover() {
    const canvas = $("powerChart");
    const tooltip = $("chartTooltip");
    canvas.addEventListener("mousemove", (evt) => {
      const history = state.snapshot?.history || [];
      if (history.length < 2) return;
      const rect = canvas.getBoundingClientRect();
      const padLeft = 54, padRight = 16;
      const plotW = rect.width - padLeft - padRight;
      const relX = evt.clientX - rect.left - padLeft;
      const ratio = Math.max(0, Math.min(1, relX / plotW));
      const idx = Math.round(ratio * (history.length - 1));
      state.hoverIndex = idx;
      drawChart();

      const pt = history[idx];
      const timeLabel = pt.virtualTime ? fmtIsoTime(pt.virtualTime, true) : fmtLocalTime(pt.timestampUtc);
      tooltip.innerHTML = `
        <div style="font-weight:700;margin-bottom:0.25rem;color:#fde047;">${escapeHtml(timeLabel)}</div>
        ${SERIES_META.filter((s) => state.visibleSeries[s.key]).map((s) => `
          <div class="chart-tooltip-row">
            <span style="color:${s.color};">${s.label}</span>
            <strong>${fmtNum(pt[s.prop])} kW</strong>
          </div>
        `).join("")}
      `;
      tooltip.classList.remove("hidden");
      const leftPos = Math.min(rect.width - 185, Math.max(12, evt.clientX - rect.left + 14));
      tooltip.style.left = `${leftPos}px`;
      tooltip.style.top = `12px`;
    });

    canvas.addEventListener("mouseleave", () => {
      state.hoverIndex = null;
      tooltip.classList.add("hidden");
      drawChart();
    });
  }

  // --- Log Viewer Modal ---
  async function openLogsModal(containerId, containerName) {
    state.logModal.open = true;
    state.logModal.containerId = containerId;
    state.logModal.containerName = containerName;
    $("logsModalTitle").textContent = `Logs · ${containerName}`;
    $("logsModalSubtitle").textContent = "Fetching logs…";
    $("logsOutput").textContent = "Loading…";
    $("logsModal").classList.remove("hidden");
    await fetchLogsNow();
    resetLogsAutoTimer();
  }

  function closeLogsModal() {
    state.logModal.open = false;
    state.logModal.containerId = null;
    if (state.logModal.timerId) {
      clearInterval(state.logModal.timerId);
      state.logModal.timerId = null;
    }
    $("logsModal").classList.add("hidden");
  }

  function resetLogsAutoTimer() {
    if (state.logModal.timerId) {
      clearInterval(state.logModal.timerId);
      state.logModal.timerId = null;
    }
    if (state.logModal.open && $("logsAutoRefresh").checked) {
      state.logModal.timerId = setInterval(fetchLogsNow, 3000);
    }
  }

  async function fetchLogsNow() {
    if (!state.logModal.open || !state.logModal.containerId) return;
    const tail = $("logsTailSelect").value || "200";
    try {
      const res = await fetch(`/api/containers/${encodeURIComponent(state.logModal.containerId)}/logs?tail=${tail}`);
      if (!res.ok) {
        $("logsModalSubtitle").textContent = `Unavailable (HTTP ${res.status})`;
        $("logsOutput").textContent = "Unable to retrieve logs for this container.";
        return;
      }
      const data = await res.json();
      state.logModal.rawLines = data.lines || [];
      $("logsModalSubtitle").textContent = `${data.lineCount} lines · updated ${fmtLocalTime(data.fetchedAtUtc)}`;
      renderFilteredLogs();
    } catch (err) {
      $("logsModalSubtitle").textContent = `Error: ${err.message}`;
    }
  }

  function renderFilteredLogs() {
    const q = ($("logsFilterInput").value || "").trim().toLowerCase();
    const lines = q
      ? state.logModal.rawLines.filter((l) => l.toLowerCase().includes(q))
      : state.logModal.rawLines;
    const out = $("logsOutput");
    const wasAtBottom = out.scrollTop + out.clientHeight >= out.scrollHeight - 40;
    out.textContent = lines.length > 0 ? lines.join("\n") : "(No matching log lines)";
    if (wasAtBottom) out.scrollTop = out.scrollHeight;
  }

  // --- Event Listeners ---
  function bindEvents() {
    // Tabs
    document.querySelectorAll(".nav-tab").forEach((btn) => {
      btn.addEventListener("click", () => switchTab(btn.dataset.tab));
    });

    // Legend toggles
    document.querySelectorAll("#chartLegend .legend-item").forEach((btn) => {
      btn.addEventListener("click", () => {
        const s = btn.dataset.series;
        state.visibleSeries[s] = !state.visibleSeries[s];
        btn.classList.toggle("active", state.visibleSeries[s]);
        drawChart();
      });
    });

    // Header Play/Pause
    $("hdrMasterToggle").addEventListener("click", async (evt) => {
      const cmd = evt.currentTarget.dataset.nextCmd || "Pause";
      await apiPost("/api/commands/master", { commandType: cmd });
    });

    // Bulk container buttons
    const startAll = async () => apiPost("/api/containers/bulk/start-core");
    const stopSims = async () => apiPost("/api/containers/bulk/stop-simulators");
    $("ovBtnStartAll").addEventListener("click", startAll);
    $("btnStartAllCore").addEventListener("click", startAll);
    $("ovBtnStopSims").addEventListener("click", stopSims);
    $("btnStopAllSims").addEventListener("click", stopSims);
    $("btnRefreshContainers").addEventListener("click", async () => {
      const res = await fetch("/api/snapshot");
      if (res.ok) applySnapshot(await res.json());
      showToast("Container status refreshed.", true);
    });

    // Modal controls
    $("logsCloseBtn").addEventListener("click", closeLogsModal);
    $("logsRefreshBtn").addEventListener("click", fetchLogsNow);
    $("logsTailSelect").addEventListener("change", fetchLogsNow);
    $("logsAutoRefresh").addEventListener("change", resetLogsAutoTimer);
    $("logsFilterInput").addEventListener("input", renderFilteredLogs);
    $("logsModal").addEventListener("click", (e) => {
      if (e.target === $("logsModal")) closeLogsModal();
    });
    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape" && state.logModal.open) closeLogsModal();
    });

    // Delegated clicks across dynamic cards
    document.body.addEventListener("click", async (evt) => {
      const btn = evt.target.closest("button");
      if (!btn) return;

      // Jump tab
      if (btn.dataset.jumpTab) {
        switchTab(btn.dataset.jumpTab);
        return;
      }

      // Copy CLI command
      if (btn.dataset.copy) {
        try {
          await navigator.clipboard.writeText(btn.dataset.copy);
          showToast("Command copied to clipboard.", true);
        } catch {
          showToast("Clipboard unavailable — copy manually.", false);
        }
        return;
      }

      // Open logs modal
      if (btn.dataset.logsId) {
        openLogsModal(btn.dataset.logsId, btn.dataset.logsName || btn.dataset.logsId);
        return;
      }

      // Master commands
      if (btn.dataset.masterCmd) {
        await apiPost("/api/commands/master", { commandType: btn.dataset.masterCmd });
        return;
      }
      if (btn.dataset.masterStep) {
        await apiPost("/api/commands/master", { commandType: "SetTimeStep", timeStep: btn.dataset.masterStep });
        return;
      }

      // Container Start/Stop/Restart
      if (btn.dataset.containerAct && btn.dataset.containerId) {
        const id = btn.dataset.containerId;
        const act = btn.dataset.containerAct;
        state.busyContainers.add(id);
        if (state.snapshot) renderContainersTabs(state.snapshot);
        try {
          await apiPost(`/api/containers/${encodeURIComponent(id)}/${act}`);
        } finally {
          state.busyContainers.delete(id);
          if (state.snapshot) renderContainersTabs(state.snapshot);
        }
        return;
      }

      // Direct device commands
      if (btn.dataset.cmdType) {
        await apiPost("/api/commands/device", {
          targetDeviceType: btn.dataset.targetType,
          targetDeviceId: btn.dataset.targetId,
          commandType: btn.dataset.cmdType,
          value: btn.dataset.cmdVal ? Number(btn.dataset.cmdVal) : 0,
          stringPayload: btn.dataset.cmdStr || null
        });
        return;
      }

      // Parameterized device actions
      const devAct = btn.dataset.devAction;
      if (devAct) {
        const devId = btn.dataset.devId;
        if (devAct === "pv-limit") {
          const kw = Number($("inpPvLimit")?.value ?? 0);
          const payload = kw > 1 ? kw * 1000 : kw;
          await apiPost("/api/commands/device", { targetDeviceType: "pv", targetDeviceId: devId, commandType: "SetPowerLimit", value: payload });
        } else if (devAct === "pv-clear") {
          await apiPost("/api/commands/device", { targetDeviceType: "pv", targetDeviceId: devId, commandType: "SetPowerLimit", value: 0 });
        } else if (devAct === "wind-limit") {
          const kw = Number($("inpWindLimit")?.value ?? 0);
          const payload = kw > 1 ? kw * 1000 : kw;
          await apiPost("/api/commands/device", { targetDeviceType: "wind", targetDeviceId: devId, commandType: "SetPowerLimit", value: payload });
        } else if (devAct === "wind-clear") {
          await apiPost("/api/commands/device", { targetDeviceType: "wind", targetDeviceId: devId, commandType: "SetPowerLimit", value: 0 });
        } else if (devAct === "battery-setpoint") {
          const kw = Number($("inpBatterySetpoint")?.value ?? 0);
          await apiPost("/api/commands/device", { targetDeviceType: "battery", targetDeviceId: devId, commandType: "Setpoint", value: kw * 1000 });
        } else if (devAct === "charger-limit") {
          const kw = Number($("inpChargerLimit")?.value ?? 0);
          await apiPost("/api/commands/device", { targetDeviceType: "charger", targetDeviceId: devId, commandType: "SetPowerLimit", value: kw * 1000 });
        }
      }
    });

    window.addEventListener("resize", () => {
      if (state.activeTab === "overview") drawChart();
    });
  }

  // --- Boot ---
  bindEvents();
  setupChartHover();
  fetchSnapshotFallback();
  connectSignalR();
  fallbackPollTimer = setInterval(fetchSnapshotFallback, 2500);
})();
