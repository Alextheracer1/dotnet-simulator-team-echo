(() => {
  "use strict";

  const RECORD_SEP = "\u001e";

  const state = {
    snapshot: null,
    activeTab: "overview",
    wsConnected: false,
    visibleSeries: { pv: true, wind: true, charger: true, battery: true, net: true },
    hover: null,
    busyContainers: new Set(),
    logModal: {
      open: false,
      containerId: null,
      containerName: "",
      rawLines: [],
      timerId: null
    },
    toolsConsole: {
      selectedService: "rabbitmq-viewer",
      mode: "attach",
      expanded: false
    },
    consoleModal: {
      open: false,
      serviceName: null,
      containerId: null,
      displayName: "",
      mode: "attach"
    },
    history: {
      runs: [],
      selectedRunId: null,
      detail: null,
      loading: false,
      loadedOnce: false,
      visibleSeries: { pv: true, wind: true, charger: true, battery: true, net: true },
      hover: null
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
    } else if (tabName === "history") {
      if (!state.history.loadedOnce) {
        loadHistoryRuns();
      } else {
        requestAnimationFrame(drawHistoryChart);
      }
    } else if (tabName === "tools") {
      requestAnimationFrame(() => toolsTerminal.fit());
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
    setPill("pillInflux", conn.influxDbReachable);
    setPill("pillMaster", conn.masterReachable);
    setPill("pillWeather", conn.weatherApiReachable);
    setPill("pillDocker", conn.dockerAvailable);

    const influxUrl = conn.influxDbPublicUrl || "http://localhost:8086";
    const histLink = $("historyInfluxUiLink");
    if (histLink) histLink.href = influxUrl;
    const toolsLink = $("toolsInfluxLink");
    if (toolsLink) toolsLink.href = influxUrl;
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
            ${c.state === "running" ? `<button class="btn btn-xs btn-primary" data-modal-console-id="${escapeHtml(c.id || c.serviceName)}" data-modal-console-service="${escapeHtml(c.serviceName)}" data-modal-console-name="${escapeHtml(c.displayName)}">Console</button>` : ""}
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

    const qBadge = d.qualityStatus ? qualityBadge(d.qualityStatus) : "";
    const seqText = d.sequenceNumber > 0 ? `<span class="seq-tag">Seq #${d.sequenceNumber}</span>` : "";

    return `
      <div class="device-mini-card">
        <div class="device-mini-top">
          <div class="device-title">${icon} ${escapeHtml(d.displayName)}</div>
          <div class="badge-group">${qBadge}${badge}</div>
        </div>
        <div class="device-power-big" style="display:flex;align-items:baseline;justify-content:space-between;gap:0.5rem;">
          <span>${fmtNum(d.activePowerKw)} <span class="unit" style="font-size:0.85rem;color:var(--text-muted)">kW</span></span>
          ${seqText}
        </div>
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

    const qBadge = d.qualityStatus ? qualityBadge(d.qualityStatus) : "";
    const seqPart = d.sequenceNumber > 0 ? ` · Seq #${d.sequenceNumber}` : "";

    return `
      <div class="panel">
        <div class="panel-header">
          <div>
            <h3 class="panel-title">${icon} ${escapeHtml(d.displayName)}</h3>
            <p class="panel-subtitle">ID: <code>${escapeHtml(d.deviceId)}</code> · Modbus :${d.modbusPort} · Source: ${escapeHtml(sources)} · ${d.messageCount} msgs${seqPart}</p>
          </div>
          <div class="badge-group">${qBadge}${badge}</div>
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
    $("toolContainersGrid").innerHTML = (snap.toolContainers || []).map(renderToolContainerCard).join("");
    syncToolsConsoleSelectors(snap);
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
    const influxUiUrl = state.snapshot?.connections?.influxDbPublicUrl || "http://localhost:8086";
    const externalUiLink = c.serviceName === "influxdb" && isRunning
      ? `<a class="btn btn-sm btn-ghost" href="${escapeHtml(influxUiUrl)}" target="_blank" rel="noopener noreferrer">↗ Open UI</a>`
      : "";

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
          ${isRunning ? `
            <button class="btn btn-sm btn-primary" data-modal-console-id="${escapeHtml(targetId)}" data-modal-console-service="${escapeHtml(c.serviceName)}" data-modal-console-name="${escapeHtml(c.displayName)}">💻 Console</button>
          ` : ""}
          ${externalUiLink}
          ${!isNotCreated ? `
            <button class="btn btn-sm btn-ghost" data-logs-id="${escapeHtml(targetId)}" data-logs-name="${escapeHtml(c.displayName)}">📄 Logs</button>
          ` : `<span class="empty-hint">Not created via Compose yet</span>`}
        </div>
      </div>
    `;
  }

  function renderToolContainerCard(c) {
    const targetId = c.id || c.serviceName;
    const isBusy = state.busyContainers.has(c.serviceName) || state.busyContainers.has(targetId);
    const isRunning = c.state === "running";
    const isNotCreated = c.state === "not_created";
    const imageReady = c.imageAvailable !== false;
    const cpuText = c.cpuPercent !== null && c.cpuPercent !== undefined ? `${fmtNum(c.cpuPercent, 1)}%` : "—";
    const memText = c.memoryUsageMb !== null && c.memoryUsageMb !== undefined ? `${fmtNum(c.memoryUsageMb, 0)} MB` : "—";

    let badge;
    if (isRunning) {
      badge = `<span class="status-badge badge-ok">Active</span>`;
    } else if (isNotCreated && !imageReady) {
      badge = `<span class="status-badge badge-warn">Image Not Built</span>`;
    } else if (isNotCreated) {
      badge = `<span class="status-badge badge-muted">Inactive</span>`;
    } else {
      badge = `<span class="status-badge badge-muted">Stopped</span>`;
    }

    const dockerReady = state.snapshot?.connections?.dockerAvailable !== false;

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
          <div class="kv-item"><div class="kv-k">Image</div><div class="kv-v">${escapeHtml(c.image || (imageReady ? "Ready" : "Not built"))}</div></div>
          <div class="kv-item"><div class="kv-k">CPU</div><div class="kv-v">${cpuText}</div></div>
          <div class="kv-item"><div class="kv-k">Memory</div><div class="kv-v">${memText}</div></div>
        </div>
        <div class="container-actions">
          ${isRunning ? `
            <button class="btn btn-sm btn-danger" data-tool-act="deactivate" data-tool-service="${escapeHtml(c.serviceName)}" ${isBusy || !dockerReady ? "disabled" : ""}>⏹ Deactivate</button>
            <button class="btn btn-sm btn-primary" data-tools-open-console="${escapeHtml(c.serviceName)}" ${isBusy ? "disabled" : ""}>💻 Open Console</button>
            <button class="btn btn-sm btn-warning" data-container-act="restart" data-container-id="${escapeHtml(targetId)}" ${isBusy ? "disabled" : ""}>↻ Restart</button>
            <button class="btn btn-sm btn-ghost" data-logs-id="${escapeHtml(targetId)}" data-logs-name="${escapeHtml(c.displayName)}">📄 Logs</button>
          ` : `
            <button class="btn btn-sm btn-success" data-tool-act="activate" data-tool-service="${escapeHtml(c.serviceName)}" ${isBusy || !dockerReady ? "disabled" : ""}>▶ Activate</button>
            <button class="btn btn-sm btn-primary" data-tool-act="activate-connect" data-tool-service="${escapeHtml(c.serviceName)}" ${isBusy || !dockerReady ? "disabled" : ""}>💻 Activate &amp; Console</button>
            ${!isNotCreated ? `<button class="btn btn-sm btn-ghost" data-logs-id="${escapeHtml(targetId)}" data-logs-name="${escapeHtml(c.displayName)}">📄 Logs</button>` : ""}
          `}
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

  function qualityBadge(qualityStatus) {
    const q = String(qualityStatus || "").trim();
    if (!q) return "";
    let cls = "badge-warn";
    if (q === "GOOD") cls = "badge-ok";
    else if (q === "BOOTING") cls = "badge-info";
    else if (q.includes("ERR")) cls = "badge-err";
    return `<span class="status-badge quality-badge ${cls}" title="LB05 Quality Status">${escapeHtml(q)}</span>`;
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

  function resolveHoverIndex(history, hoverState) {
    if (!hoverState || !history || history.length < 2) return null;
    const ratio = Math.max(0, Math.min(1, hoverState.ratio));
    return Math.round(ratio * (history.length - 1));
  }

  function updateChartTooltip(canvasId, tooltipId, history, visibleSeries, hoverState) {
    const canvas = $(canvasId);
    const tooltip = $(tooltipId);
    if (!canvas || !tooltip) return;

    const idx = resolveHoverIndex(history, hoverState);
    if (idx === null) {
      tooltip.classList.add("hidden");
      return;
    }

    const pt = history[idx];
    const timeLabel = pt.virtualTime ? fmtIsoTime(pt.virtualTime, true) : fmtLocalTime(pt.timestampUtc);
    tooltip.innerHTML = `
      <div style="font-weight:700;margin-bottom:0.25rem;color:#fde047;">${escapeHtml(timeLabel)}</div>
      ${SERIES_META.filter((s) => visibleSeries[s.key]).map((s) => `
        <div class="chart-tooltip-row">
          <span style="color:${s.color};">${s.label}</span>
          <strong>${fmtNum(pt[s.prop])} kW</strong>
        </div>
      `).join("")}
    `;
    tooltip.classList.remove("hidden");

    const rect = canvas.getBoundingClientRect();
    if (rect.width > 0) {
      const leftPos = Math.min(rect.width - 185, Math.max(12, hoverState.pointerX + 14));
      tooltip.style.left = `${leftPos}px`;
      tooltip.style.top = `12px`;
    }
  }

  function drawChart() {
    const history = state.snapshot?.history || [];
    const hoverIndex = resolveHoverIndex(history, state.hover);
    renderPowerChart(
      "powerChart",
      history,
      state.visibleSeries,
      hoverIndex,
      "Collecting live power samples…"
    );
    updateChartTooltip("powerChart", "chartTooltip", history, state.visibleSeries, state.hover);
  }

  function drawHistoryChart() {
    const history = state.history.detail?.series || [];
    const hoverIndex = resolveHoverIndex(history, state.history.hover);
    renderPowerChart(
      "historyPowerChart",
      history,
      state.history.visibleSeries,
      hoverIndex,
      state.history.loading
        ? "Querying InfluxDB…"
        : "No persisted time-series samples for the selected run."
    );
    updateChartTooltip("historyPowerChart", "historyChartTooltip", history, state.history.visibleSeries, state.history.hover);
  }

  function fmtAxisTime(pt, multiDay) {
    const iso = pt.virtualTime || pt.timestampUtc;
    if (!iso) return "—";
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "—";
    const pad = (n) => String(n).padStart(2, "0");
    if (multiDay) {
      return `${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}`;
    }
    return pt.virtualTime ? fmtIsoTime(pt.virtualTime, false) : fmtLocalTime(pt.timestampUtc);
  }

  function renderPowerChart(canvasId, history, visibleSeries, hoverIndex, emptyMessage) {
    const canvas = $(canvasId);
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

    if (!history || history.length < 2) {
      ctx.fillStyle = "#617491";
      ctx.font = "13px -apple-system, sans-serif";
      ctx.textAlign = "center";
      ctx.fillText(emptyMessage, W / 2, H / 2);
      return;
    }

    const activeSeries = SERIES_META.filter((s) => visibleSeries[s.key]);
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

    // Determine whether timeline spans multiple calendar days
    const firstIso = history[0]?.virtualTime || history[0]?.timestampUtc;
    const lastIso = history[history.length - 1]?.virtualTime || history[history.length - 1]?.timestampUtc;
    const multiDay = Boolean(
      firstIso && lastIso &&
      Math.abs(new Date(lastIso).getTime() - new Date(firstIso).getTime()) >= 20 * 3600 * 1000
    );

    // X-axis time labels
    ctx.fillStyle = "#617491";
    ctx.textAlign = "center";
    const xLabelCount = Math.min(5, history.length);
    for (let k = 0; k < xLabelCount; k++) {
      const idx = Math.round((k / (xLabelCount - 1)) * (history.length - 1));
      const pt = history[idx];
      ctx.fillText(fmtAxisTime(pt, multiDay), xFor(idx), H - 7);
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
    if (hoverIndex !== null && hoverIndex >= 0 && hoverIndex < history.length) {
      const idx = hoverIndex;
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

  function attachChartHover(canvasId, setHover, redraw) {
    const canvas = $(canvasId);
    if (!canvas) return;

    canvas.addEventListener("mousemove", (evt) => {
      const rect = canvas.getBoundingClientRect();
      const padLeft = 54, padRight = 16;
      const plotW = rect.width - padLeft - padRight;
      if (plotW <= 0) return;
      const pointerX = evt.clientX - rect.left;
      const relX = pointerX - padLeft;
      const ratio = Math.max(0, Math.min(1, relX / plotW));
      setHover({ ratio, pointerX });
      redraw();
    });

    canvas.addEventListener("mouseleave", () => {
      setHover(null);
      redraw();
    });
  }

  function setupChartHover() {
    attachChartHover(
      "powerChart",
      (hover) => { state.hover = hover; },
      drawChart
    );
    attachChartHover(
      "historyPowerChart",
      (hover) => { state.history.hover = hover; },
      drawHistoryChart
    );
  }

  // --- History & Persistence (InfluxDB) ---
  async function loadHistoryRuns(showNotify = false) {
    state.history.loading = true;
    state.history.loadedOnce = true;
    const banner = $("historyBannerStatus");
    if (banner) banner.textContent = "Querying InfluxDB for persisted simulation runs…";

    try {
      const res = await fetch("/api/history/runs");
      const data = await res.json();

      if ($("histKpiBucket") && data.bucket) {
        $("histKpiBucket").textContent = data.bucket;
      }
      if ($("historyInfluxUiLink") && data.publicUrl) {
        $("historyInfluxUiLink").href = data.publicUrl;
      }

      if (!res.ok || !data.available) {
        state.history.runs = [];
        state.history.detail = null;
        if (banner) banner.textContent = data.statusMessage || "InfluxDB unavailable.";
        if ($("badgeRunsCount")) $("badgeRunsCount").textContent = "0";
        renderHistoryRunSelector();
        renderHistoryDetail();
        if (showNotify) showToast(data.statusMessage || "Failed to load InfluxDB runs.", false);
        return;
      }

      state.history.runs = data.runs || [];
      if (banner) banner.textContent = data.statusMessage;
      if ($("badgeRunsCount")) $("badgeRunsCount").textContent = String(state.history.runs.length);

      // Keep previous selection if still available; otherwise pick the most recent run
      const stillExists = state.history.selectedRunId &&
        state.history.runs.some((r) => r.runId === state.history.selectedRunId);
      if (!stillExists) {
        state.history.selectedRunId = state.history.runs[0]?.runId || null;
      }

      renderHistoryRunSelector();

      if (state.history.selectedRunId) {
        await loadHistoryRunDetail(state.history.selectedRunId);
      } else {
        state.history.detail = null;
        renderHistoryDetail();
      }

      if (showNotify) showToast(`Loaded ${state.history.runs.length} run(s) from InfluxDB.`, true);
    } catch (err) {
      if (banner) banner.textContent = `Error querying InfluxDB: ${err.message}`;
      if (showNotify) showToast(`History refresh failed: ${err.message}`, false);
    } finally {
      state.history.loading = false;
      if (state.activeTab === "history") {
        requestAnimationFrame(drawHistoryChart);
      }
    }
  }

  function renderHistoryRunSelector() {
    const select = $("historyRunSelect");
    if (!select) return;
    const runs = state.history.runs || [];
    if (runs.length === 0) {
      select.innerHTML = `<option value="">No persisted runs found</option>`;
      select.disabled = true;
      return;
    }

    select.disabled = false;
    select.innerHTML = runs.map((r) => {
      const label = `${r.runId} (${r.pointCount.toLocaleString()} pts · ${r.deviceCount} dev)`;
      const selected = r.runId === state.history.selectedRunId ? "selected" : "";
      return `<option value="${escapeHtml(r.runId)}" ${selected}>${escapeHtml(label)}</option>`;
    }).join("");
  }

  async function loadHistoryRunDetail(runId) {
    if (!runId) {
      state.history.detail = null;
      renderHistoryDetail();
      return;
    }

    state.history.selectedRunId = runId;
    state.history.loading = true;
    state.history.hover = null;
    if ($("historyChartSubtitle")) {
      $("historyChartSubtitle").textContent = `Loading run '${runId}' from InfluxDB…`;
    }

    try {
      const res = await fetch(`/api/history/runs/${encodeURIComponent(runId)}?maxPoints=240`);
      const data = await res.json();
      state.history.detail = data;
      renderHistoryDetail();
    } catch (err) {
      state.history.detail = {
        available: false,
        statusMessage: `Failed to load run '${runId}': ${err.message}`,
        runId,
        totalPoints: 0,
        devices: [],
        series: []
      };
      renderHistoryDetail();
    } finally {
      state.history.loading = false;
      if (state.activeTab === "history") {
        requestAnimationFrame(drawHistoryChart);
      }
    }
  }

  function renderHistoryDetail() {
    const detail = state.history.detail;
    const summaryEl = $("historyDeviceSummary");

    if (!detail || !detail.available) {
      $("histKpiPoints").textContent = "—";
      $("histKpiRunId").textContent = detail?.statusMessage || "No run selected";
      $("histKpiDevices").textContent = "—";
      $("histKpiDeviceTypes").textContent = "—";
      $("histKpiStart").textContent = "—";
      $("histKpiEnd").textContent = "—";
      $("historyChartSubtitle").textContent = detail?.statusMessage || "Select a persisted simulation run to inspect its power timeline.";
      if (summaryEl) {
        summaryEl.innerHTML = `<div class="empty-hint">${escapeHtml(detail?.statusMessage || "No persisted run loaded yet.")}</div>`;
      }
      drawHistoryChart();
      return;
    }

    const devices = detail.devices || [];
    const deviceTypes = [...new Set(devices.map((d) => d.deviceType))].join(", ") || "—";

    $("histKpiPoints").textContent = Number(detail.totalPoints || 0).toLocaleString();
    $("histKpiRunId").textContent = `run_id: ${detail.runId}`;
    $("histKpiDevices").textContent = String(devices.length);
    $("histKpiDeviceTypes").textContent = deviceTypes;
    $("histKpiStart").textContent = detail.firstVirtualTime ? fmtIsoTime(detail.firstVirtualTime, true) : "—";
    $("histKpiEnd").textContent = detail.lastVirtualTime ? fmtIsoTime(detail.lastVirtualTime, true) : "—";
    $("historyChartSubtitle").textContent =
      `Run '${detail.runId}' · ${(detail.series || []).length} timeline points plotted from ${Number(detail.totalPoints || 0).toLocaleString()} persisted records`;

    if (summaryEl) {
      if (devices.length === 0) {
        summaryEl.innerHTML = `<div class="empty-hint">No device telemetry records found for this run.</div>`;
      } else {
        summaryEl.innerHTML = `
          <div class="history-table-wrap">
            <table class="history-table">
              <thead>
                <tr>
                  <th>Device</th>
                  <th>Points</th>
                  <th>Avg / Min / Max (kW)</th>
                  <th>Latest Energy</th>
                  <th>Last Seq</th>
                  <th>Quality Distribution</th>
                  <th>Virtual Time Span (UTC)</th>
                </tr>
              </thead>
              <tbody>
                ${devices.map((d) => {
                  const qDist = Object.entries(d.qualityCounts || {})
                    .sort((a, b) => b[1] - a[1])
                    .map(([q, cnt]) => `${qualityBadge(q)} <span class="seq-tag">×${cnt}</span>`)
                    .join(" ");
                  const span = d.firstVirtualTime && d.lastVirtualTime
                    ? `${fmtIsoTime(d.firstVirtualTime, true)} → ${fmtIsoTime(d.lastVirtualTime, true)}`
                    : "—";
                  return `
                    <tr>
                      <td>
                        <strong>${deviceIcon(d.deviceType)} ${escapeHtml(d.deviceId)}</strong>
                        <div class="container-sub">${escapeHtml(d.deviceType)}</div>
                      </td>
                      <td class="history-mono">${Number(d.pointCount).toLocaleString()}</td>
                      <td class="history-mono">${fmtNum(d.avgPowerKw)} / ${fmtNum(d.minPowerKw)} / ${fmtNum(d.maxPowerKw)}</td>
                      <td class="history-mono">${fmtNum(d.latestEnergyKwh)} kWh</td>
                      <td class="history-mono">#${d.lastSequenceNumber}</td>
                      <td><div class="quality-dist">${qDist || qualityBadge(d.lastQualityStatus)}</div></td>
                      <td class="history-mono" style="font-size:0.74rem;color:var(--text-muted);">${escapeHtml(span)}</td>
                    </tr>
                  `;
                }).join("")}
              </tbody>
            </table>
          </div>
        `;
      }
    }

    drawHistoryChart();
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

  // --- Interactive Terminal Controller (Offline xterm.js + Docker WebSocket) ---
  const XTERM_THEME = {
    background: "#070b12",
    foreground: "#e6edf7",
    cursor: "#38bdf8",
    cursorAccent: "#070b12",
    selectionBackground: "rgba(56, 189, 248, 0.3)",
    black: "#0f172a",
    red: "#f87171",
    green: "#4ade80",
    yellow: "#facc15",
    blue: "#60a5fa",
    magenta: "#c084fc",
    cyan: "#22d3ee",
    white: "#e2e8f0",
    brightBlack: "#64748b",
    brightRed: "#fca5a5",
    brightGreen: "#86efac",
    brightYellow: "#fde047",
    brightBlue: "#93c5fd",
    brightMagenta: "#d8b4fe",
    brightCyan: "#67e8f9",
    brightWhite: "#f8fafc"
  };

  function createTerminalController(opts) {
    let term = null;
    let fitAddon = null;
    let socket = null;
    let resizeObserver = null;
    let resizeDebounce = null;
    let connected = false;
    let interactive = false;
    let activeTarget = null;
    let activeMode = "attach";
    let sessionSeq = 0;

    function ensureInitialized() {
      if (term) return true;
      const hostEl = $(opts.hostId);
      if (!hostEl) return false;
      if (typeof window.Terminal !== "function") {
        hostEl.innerHTML = `<div class="empty-hint" style="padding:1rem;">xterm.js failed to load from /vendor/xterm/.</div>`;
        return false;
      }

      term = new window.Terminal({
        cursorBlink: true,
        fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", monospace',
        fontSize: 13,
        lineHeight: 1.2,
        scrollback: 3000,
        convertEol: false,
        theme: XTERM_THEME
      });

      if (window.FitAddon && typeof window.FitAddon.FitAddon === "function") {
        fitAddon = new window.FitAddon.FitAddon();
        term.loadAddon(fitAddon);
      }

      term.open(hostEl);
      term.onData((data) => {
        if (socket && socket.readyState === WebSocket.OPEN && interactive) {
          socket.send(JSON.stringify({ type: "input", data }));
        }
      });

      if (typeof ResizeObserver === "function") {
        resizeObserver = new ResizeObserver(() => {
          clearTimeout(resizeDebounce);
          resizeDebounce = setTimeout(() => fit(), 60);
        });
        resizeObserver.observe(hostEl);
      }

      fit();
      return true;
    }

    function fit() {
      if (!term || !fitAddon) return { cols: 120, rows: 32 };
      const hostEl = $(opts.hostId);
      if (!hostEl || hostEl.clientWidth <= 0 || hostEl.clientHeight <= 0) {
        return { cols: term.cols || 120, rows: term.rows || 32 };
      }
      try {
        fitAddon.fit();
      } catch {}

      const cols = Math.max(40, term.cols || 120);
      const rows = Math.max(12, term.rows || 32);
      if (socket && socket.readyState === WebSocket.OPEN && connected) {
        socket.send(JSON.stringify({ type: "resize", cols, rows }));
      }
      return { cols, rows };
    }

    function setUiState(statusLabel, badgeClass, subtitleText) {
      if (opts.onStateChange) {
        opts.onStateChange({
          connected,
          interactive,
          statusLabel,
          badgeClass,
          subtitleText,
          target: activeTarget,
          mode: activeMode
        });
      }
    }

    function disconnect(silent = false) {
      sessionSeq++;
      const prevSocket = socket;
      socket = null;
      const wasConnected = connected;
      connected = false;
      interactive = false;

      if (prevSocket) {
        prevSocket.onopen = null;
        prevSocket.onmessage = null;
        prevSocket.onerror = null;
        prevSocket.onclose = null;
        try {
          if (prevSocket.readyState === WebSocket.OPEN || prevSocket.readyState === WebSocket.CONNECTING) {
            prevSocket.close(1000, "Client disconnected");
          }
        } catch {}
      }

      if (!silent && wasConnected && term) {
        term.write("\r\n\x1b[90m[Console session disconnected]\x1b[0m\r\n");
      }

      setUiState("Disconnected", "badge-muted", null);
    }

    function connect(targetId, mode, displayName) {
      if (!ensureInitialized()) return;
      disconnect(true);

      const mySeq = ++sessionSeq;
      activeTarget = targetId;
      activeMode = mode === "exec" ? "exec" : "attach";
      connected = false;
      interactive = false;

      term.reset();
      const { cols, rows } = fit();
      const modeLabel = activeMode === "exec" ? "Shell (/bin/sh)" : "App Console";
      setUiState("Connecting…", "badge-warn", `Connecting to ${displayName || targetId} (${modeLabel})…`);

      const proto = location.protocol === "https:" ? "wss:" : "ws:";
      const url = `${proto}//${location.host}/ws/containers/${encodeURIComponent(targetId)}/terminal?mode=${encodeURIComponent(activeMode)}&cols=${cols}&rows=${rows}`;

      let wsConn;
      try {
        wsConn = new WebSocket(url);
        wsConn.binaryType = "arraybuffer";
      } catch (err) {
        term.writeln(`\x1b[31mFailed to open WebSocket: ${err.message}\x1b[0m`);
        setUiState("Error", "badge-err", err.message);
        return;
      }

      socket = wsConn;

      wsConn.onopen = () => {
        if (mySeq !== sessionSeq) return;
        connected = true;
        setUiState("Connected", "badge-ok", `${displayName || targetId} · ${modeLabel}`);
        requestAnimationFrame(() => {
          fit();
          term.focus();
        });
      };

      wsConn.onmessage = (evt) => {
        if (mySeq !== sessionSeq) return;
        if (evt.data instanceof ArrayBuffer) {
          term.write(new Uint8Array(evt.data));
          return;
        }
        if (typeof evt.data === "string") {
          let msg;
          try { msg = JSON.parse(evt.data); } catch { return; }

          if (msg.type === "meta") {
            connected = true;
            interactive = Boolean(msg.openStdin);
            const detail = msg.mode === "exec"
              ? `${msg.containerName} · Interactive Shell (/bin/sh)`
              : msg.tty
                ? `${msg.containerName} · Interactive App Console (TTY)`
                : `${msg.containerName} · Live Output Stream (Non-TTY)`;
            setUiState(msg.tty || msg.mode === "exec" ? "Connected (TTY)" : "Connected (Stream)", "badge-ok", detail);

            if (!msg.tty && msg.mode === "attach") {
              term.writeln("\x1b[33m[Non-TTY container — showing live stdout/stderr stream. Switch to 'Shell (/bin/sh)' for interactive commands.]\x1b[0m\r\n");
            }
            requestAnimationFrame(() => {
              fit();
              term.focus();
            });
          } else if (msg.type === "error") {
            term.writeln(`\r\n\x1b[31m[Error] ${msg.message}\x1b[0m`);
            setUiState("Error", "badge-err", msg.message);
            showToast(msg.message, false);
          }
        }
      };

      wsConn.onerror = () => {
        if (mySeq !== sessionSeq) return;
        setUiState("Error", "badge-err", "WebSocket connection failed.");
      };

      wsConn.onclose = (evt) => {
        if (mySeq !== sessionSeq) return;
        const wasConnected = connected;
        socket = null;
        connected = false;
        interactive = false;
        if (wasConnected && term) {
          const reason = evt.reason ? ` (${evt.reason})` : "";
          term.write(`\r\n\x1b[90m[Session closed${reason}]\x1b[0m\r\n`);
        }
        setUiState("Disconnected", "badge-muted", null);
      };
    }

    function sendInput(data) {
      if (!socket || socket.readyState !== WebSocket.OPEN) {
        showToast("Console is not connected.", false);
        return false;
      }
      if (!interactive) {
        showToast("This stream is read-only (non-TTY). Switch to Shell (/bin/sh) for input.", false);
        return false;
      }
      socket.send(JSON.stringify({ type: "input", data }));
      if (term) term.focus();
      return true;
    }

    function clear() {
      if (term) {
        term.clear();
        term.focus();
      }
    }

    function focus() {
      if (term) term.focus();
    }

    return {
      connect,
      disconnect,
      sendInput,
      clear,
      fit,
      focus,
      isConnected: () => connected,
      isInteractive: () => interactive,
      getActiveTarget: () => activeTarget,
      getActiveMode: () => activeMode
    };
  }

  function findContainerByServiceOrId(idOrService) {
    if (!state.snapshot || !idOrService) return null;
    const all = [...(state.snapshot.toolContainers || []), ...(state.snapshot.coreContainers || [])];
    return all.find((c) =>
      c.serviceName === idOrService ||
      c.id === idOrService ||
      c.name === idOrService) || null;
  }

  function renderQuickBar(elId, serviceName, mode, scope) {
    const bar = $(elId);
    if (!bar) return;

    if (mode === "exec") {
      const influxShortcuts = serviceName === "influxdb"
        ? `
          <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="influx ping" data-term-enter="true">influx ping</button>
          <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="influx bucket list" data-term-enter="true">bucket list</button>
        `
        : "";
      bar.innerHTML = `
        <span class="quickbar-label">Shell Shortcuts</span>
        ${influxShortcuts}
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="ls -la" data-term-enter="true">ls -la</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="env | sort" data-term-enter="true">env</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="exit" data-term-enter="true">exit</button>
        <span class="quickbar-hint">Interactive POSIX shell inside container</span>
      `;
      return;
    }

    if (serviceName === "rabbitmq-viewer") {
      bar.innerHTML = `
        <span class="quickbar-label">Viewer Hotkeys</span>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="c">C · Send Test Cmd</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="r">R · Reset List</button>
        <button class="btn btn-xs btn-danger" data-term-scope="${scope}" data-term-send="q">Q · Quit Viewer</button>
        <span class="quickbar-hint">Or type keys directly inside the terminal</span>
      `;
      return;
    }

    if (serviceName === "modbus-diagnose-client") {
      bar.innerHTML = `
        <span class="quickbar-label">Send Docker Host</span>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="dual-port-charger" data-term-enter="true" title="Send host dual-port-charger + Enter">dual-port-charger</button>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="battery" data-term-enter="true" title="Send host battery + Enter">battery</button>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="pv-simulator" data-term-enter="true" title="Send host pv-simulator + Enter">pv-simulator</button>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="windturbine-simulator" data-term-enter="true" title="Send host windturbine-simulator + Enter">windturbine-simulator</button>
        <span class="quickbar-label" style="margin-left:0.35rem;">Ports</span>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="1502" data-term-enter="true">1502</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="1503" data-term-enter="true">1503</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="1504" data-term-enter="true">1504</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="1505" data-term-enter="true">1505</button>
      `;
      return;
    }

    if (serviceName === "simulations-master") {
      bar.innerHTML = `
        <span class="quickbar-label">Master Hotkeys</span>
        <button class="btn btn-xs btn-success" data-term-scope="${scope}" data-term-send="s">S · Start</button>
        <button class="btn btn-xs btn-warning" data-term-scope="${scope}" data-term-send="p">P · Pause</button>
        <button class="btn btn-xs btn-primary" data-term-scope="${scope}" data-term-send="r">R · Resume</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="-">− Step</button>
        <button class="btn btn-xs btn-ghost" data-term-scope="${scope}" data-term-send="+">+ Step</button>
      `;
      return;
    }

    bar.innerHTML = `
      <span class="quickbar-hint">Tip: Click inside the terminal to type directly. Use <strong>App Console</strong> for live TUI output or <strong>Shell (/bin/sh)</strong> for container diagnostics.</span>
    `;
  }

  const toolsTerminal = createTerminalController({
    hostId: "toolsTerminalHost",
    onStateChange: (info) => {
      const badge = $("toolsConsoleBadge");
      badge.className = `status-badge ${info.badgeClass}`;
      badge.textContent = info.statusLabel;

      if (info.subtitleText) {
        $("toolsConsoleSubtitle").textContent = info.subtitleText;
      }

      $("btnToolsConsoleDisconnect").disabled = !info.connected;
      $("btnToolsConsoleCtrlC").disabled = !(info.connected && info.interactive);
      $("btnToolsConsoleConnect").textContent = info.connected ? "↻ Reconnect" : "▶ Connect";
      updateToolsConsoleOverlay();
    }
  });

  const modalTerminal = createTerminalController({
    hostId: "modalTerminalHost",
    onStateChange: (info) => {
      const badge = $("modalConsoleBadge");
      badge.className = `status-badge ${info.badgeClass}`;
      badge.textContent = info.statusLabel;
      if (info.subtitleText) {
        $("consoleModalSubtitle").textContent = info.subtitleText;
      }
      $("btnModalConsoleCtrlC").disabled = !(info.connected && info.interactive);
    }
  });

  function syncToolsConsoleSelectors(snap) {
    const select = $("toolsConsoleTarget");
    if (!select) return;

    const tools = snap.toolContainers || [];
    const core = snap.coreContainers || [];
    const currentVal = state.toolsConsole.selectedService || tools[0]?.serviceName || core[0]?.serviceName || "";

    const buildOption = (c) => {
      const stateTag = c.state === "running"
        ? "● Active"
        : c.state === "not_created"
          ? (c.imageAvailable === false ? "○ Not Built" : "○ Inactive")
          : "○ Stopped";
      return `<option value="${escapeHtml(c.serviceName)}" ${c.serviceName === currentVal ? "selected" : ""}>${escapeHtml(c.displayName)} (${stateTag})</option>`;
    };

    const nextHtml = `
      <optgroup label="Tools (On-Demand)">
        ${tools.map(buildOption).join("")}
      </optgroup>
      <optgroup label="Core Containers">
        ${core.map(buildOption).join("")}
      </optgroup>
    `;

    // Avoid disturbing an open native select dropdown while focused
    if (document.activeElement !== select) {
      select.innerHTML = nextHtml;
      select.value = currentVal;
    }

    renderQuickBar("toolsConsoleQuickBar", currentVal, state.toolsConsole.mode, "tools");
    updateToolsConsoleOverlay();
  }

  function updateToolsConsoleOverlay() {
    const overlay = $("toolsTerminalOverlay");
    if (!overlay) return;

    if (toolsTerminal.isConnected()) {
      overlay.classList.add("hidden");
      return;
    }

    overlay.classList.remove("hidden");
    const target = findContainerByServiceOrId(state.toolsConsole.selectedService);
    const titleEl = $("toolsOverlayTitle");
    const subEl = $("toolsOverlaySub");
    const actionsEl = $("toolsOverlayActions");

    if (!target) {
      titleEl.textContent = "Select a container to attach";
      subEl.textContent = "Choose any Tool or Core container above to open a live interactive terminal.";
      actionsEl.innerHTML = "";
      return;
    }

    if (target.state === "running") {
      titleEl.textContent = `${target.displayName} is running`;
      subEl.textContent = `Ready to attach in ${state.toolsConsole.mode === "exec" ? "Shell (/bin/sh)" : "App Console"} mode.`;
      actionsEl.innerHTML = `
        <button class="btn btn-success" id="btnOverlayConnect">▶ Connect Console</button>
      `;
    } else if (target.category === "tools") {
      if (target.state === "not_created" && target.imageAvailable === false) {
        titleEl.textContent = `${target.displayName} image not built yet`;
        subEl.innerHTML = `Build once on the host with <code>docker compose --profile tools build</code>, then click Activate.`;
        actionsEl.innerHTML = `
          <button class="btn btn-ghost" data-copy="docker compose --profile tools build">Copy Build Command</button>
          <button class="btn btn-success" data-tool-act="activate-connect" data-tool-service="${escapeHtml(target.serviceName)}">▶ Try Activate</button>
        `;
      } else {
        titleEl.textContent = `${target.displayName} is inactive`;
        subEl.textContent = "Activate the tool container to attach its live interactive terminal right here.";
        actionsEl.innerHTML = `
          <button class="btn btn-success" data-tool-act="activate-connect" data-tool-service="${escapeHtml(target.serviceName)}">▶ Activate &amp; Connect</button>
        `;
      }
    } else {
      titleEl.textContent = `${target.displayName} is ${target.state}`;
      subEl.textContent = "Start the container first to attach an interactive console.";
      actionsEl.innerHTML = target.state !== "not_created" && !target.isProtected
        ? `<button class="btn btn-success" data-container-act="start" data-container-id="${escapeHtml(target.id || target.serviceName)}">▶ Start Container</button>`
        : "";
    }
  }

  function connectToolsConsole() {
    const service = state.toolsConsole.selectedService;
    const target = findContainerByServiceOrId(service);
    if (!target) {
      showToast("Select a container first.", false);
      return;
    }
    if (target.state !== "running") {
      showToast(`${target.displayName} is not running. Activate or start it first.`, false);
      updateToolsConsoleOverlay();
      return;
    }
    renderQuickBar("toolsConsoleQuickBar", target.serviceName, state.toolsConsole.mode, "tools");
    toolsTerminal.connect(target.id || target.serviceName, state.toolsConsole.mode, target.displayName);
  }

  function setToolsConsoleMode(mode) {
    state.toolsConsole.mode = mode === "exec" ? "exec" : "attach";
    document.querySelectorAll("#toolsConsoleModeToggle .mode-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.consoleMode === state.toolsConsole.mode);
    });
    renderQuickBar("toolsConsoleQuickBar", state.toolsConsole.selectedService, state.toolsConsole.mode, "tools");
    if (toolsTerminal.isConnected()) {
      connectToolsConsole();
    } else {
      updateToolsConsoleOverlay();
    }
  }

  async function handleToolActivation(serviceName, mode) {
    state.busyContainers.add(serviceName);
    if (state.snapshot) renderContainersTabs(state.snapshot);

    try {
      if (mode === "deactivate") {
        const currentTarget = findContainerByServiceOrId(toolsTerminal.getActiveTarget());
        if (toolsTerminal.isConnected() && currentTarget?.serviceName === serviceName) {
          toolsTerminal.disconnect();
        }
        await apiPost(`/api/tools/${encodeURIComponent(serviceName)}/deactivate`);
      } else {
        const res = await apiPost(`/api/tools/${encodeURIComponent(serviceName)}/activate`);
        const snapRes = await fetch("/api/snapshot");
        if (snapRes.ok) applySnapshot(await snapRes.json());

        if (res.ok && res.data?.success && mode === "activate-connect") {
          state.toolsConsole.selectedService = serviceName;
          const select = $("toolsConsoleTarget");
          if (select) select.value = serviceName;
          setToolsConsoleMode("attach");
          connectToolsConsole();
          $("toolsConsolePanel")?.scrollIntoView({ behavior: "smooth", block: "nearest" });
        }
      }
    } finally {
      state.busyContainers.delete(serviceName);
      if (state.snapshot) renderContainersTabs(state.snapshot);
    }
  }

  function openConsoleModal(containerId, serviceName, displayName) {
    state.consoleModal.open = true;
    state.consoleModal.containerId = containerId;
    state.consoleModal.serviceName = serviceName;
    state.consoleModal.displayName = displayName;
    state.consoleModal.mode = "attach";

    $("consoleModalTitle").textContent = `Console · ${displayName}`;
    $("consoleModalSubtitle").textContent = "Connecting…";
    document.querySelectorAll("#modalConsoleModeToggle .mode-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.modalConsoleMode === "attach");
    });

    renderQuickBar("modalConsoleQuickBar", serviceName, "attach", "modal");
    $("consoleModal").classList.remove("hidden");

    requestAnimationFrame(() => {
      modalTerminal.connect(containerId, "attach", displayName);
    });
  }

  function closeConsoleModal() {
    state.consoleModal.open = false;
    state.consoleModal.containerId = null;
    state.consoleModal.serviceName = null;
    modalTerminal.disconnect(true);
    $("consoleModal").classList.add("hidden");
  }

  function setModalConsoleMode(mode) {
    if (!state.consoleModal.open || !state.consoleModal.containerId) return;
    state.consoleModal.mode = mode === "exec" ? "exec" : "attach";
    document.querySelectorAll("#modalConsoleModeToggle .mode-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.modalConsoleMode === state.consoleModal.mode);
    });
    renderQuickBar("modalConsoleQuickBar", state.consoleModal.serviceName, state.consoleModal.mode, "modal");
    modalTerminal.connect(state.consoleModal.containerId, state.consoleModal.mode, state.consoleModal.displayName);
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

    // History legend toggles & controls
    document.querySelectorAll("#historyChartLegend .legend-item").forEach((btn) => {
      btn.addEventListener("click", () => {
        const s = btn.dataset.histSeries;
        state.history.visibleSeries[s] = !state.history.visibleSeries[s];
        btn.classList.toggle("active", state.history.visibleSeries[s]);
        drawHistoryChart();
      });
    });

    $("historyRunSelect")?.addEventListener("change", (e) => {
      loadHistoryRunDetail(e.target.value);
    });

    $("btnRefreshHistory")?.addEventListener("click", () => {
      loadHistoryRuns(true);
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

    const refreshSnapshot = async () => {
      const res = await fetch("/api/snapshot");
      if (res.ok) applySnapshot(await res.json());
      showToast("Container status refreshed.", true);
    };
    $("btnRefreshContainers").addEventListener("click", refreshSnapshot);
    $("btnRefreshTools").addEventListener("click", refreshSnapshot);

    // Embedded Tools Console controls
    $("toolsConsoleTarget").addEventListener("change", (e) => {
      state.toolsConsole.selectedService = e.target.value;
      if (toolsTerminal.isConnected()) {
        toolsTerminal.disconnect();
      }
      renderQuickBar("toolsConsoleQuickBar", state.toolsConsole.selectedService, state.toolsConsole.mode, "tools");
      updateToolsConsoleOverlay();
    });

    $("toolsConsoleModeToggle").addEventListener("click", (e) => {
      const btn = e.target.closest("button[data-console-mode]");
      if (btn) setToolsConsoleMode(btn.dataset.consoleMode);
    });

    $("btnToolsConsoleConnect").addEventListener("click", connectToolsConsole);
    $("btnToolsConsoleDisconnect").addEventListener("click", () => toolsTerminal.disconnect());
    $("btnToolsConsoleCtrlC").addEventListener("click", () => toolsTerminal.sendInput("\x03"));
    $("btnToolsConsoleClear").addEventListener("click", () => toolsTerminal.clear());
    $("btnToolsConsoleExpand").addEventListener("click", () => {
      state.toolsConsole.expanded = !state.toolsConsole.expanded;
      $("toolsConsolePanel").classList.toggle("console-expanded", state.toolsConsole.expanded);
      $("btnToolsConsoleExpand").textContent = state.toolsConsole.expanded ? "✕ Collapse" : "⛶ Expand";
      requestAnimationFrame(() => toolsTerminal.fit());
    });

    // Core Container Console Modal controls
    $("consoleModalCloseBtn").addEventListener("click", closeConsoleModal);
    $("btnModalConsoleReconnect").addEventListener("click", () => {
      if (state.consoleModal.open && state.consoleModal.containerId) {
        modalTerminal.connect(state.consoleModal.containerId, state.consoleModal.mode, state.consoleModal.displayName);
      }
    });
    $("btnModalConsoleCtrlC").addEventListener("click", () => modalTerminal.sendInput("\x03"));
    $("btnModalConsoleClear").addEventListener("click", () => modalTerminal.clear());
    $("modalConsoleModeToggle").addEventListener("click", (e) => {
      const btn = e.target.closest("button[data-modal-console-mode]");
      if (btn) setModalConsoleMode(btn.dataset.modalConsoleMode);
    });
    $("consoleModal").addEventListener("click", (e) => {
      if (e.target === $("consoleModal")) closeConsoleModal();
    });

    // Logs Modal controls
    $("logsCloseBtn").addEventListener("click", closeLogsModal);
    $("logsRefreshBtn").addEventListener("click", fetchLogsNow);
    $("logsTailSelect").addEventListener("change", fetchLogsNow);
    $("logsAutoRefresh").addEventListener("change", resetLogsAutoTimer);
    $("logsFilterInput").addEventListener("input", renderFilteredLogs);
    $("logsModal").addEventListener("click", (e) => {
      if (e.target === $("logsModal")) closeLogsModal();
    });
    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape") {
        if (state.logModal.open) {
          closeLogsModal();
        } else if (state.toolsConsole.expanded && !document.activeElement?.closest(".xterm")) {
          state.toolsConsole.expanded = false;
          $("toolsConsolePanel").classList.remove("console-expanded");
          $("btnToolsConsoleExpand").textContent = "⛶ Expand";
          requestAnimationFrame(() => toolsTerminal.fit());
        }
      }
    });

    // Delegated clicks across dynamic cards
    document.body.addEventListener("click", async (evt) => {
      const btn = evt.target.closest("button");
      if (!btn) return;

      // Overlay quick connect button
      if (btn.id === "btnOverlayConnect") {
        connectToolsConsole();
        return;
      }

      // Quick helper terminal send buttons
      if (btn.dataset.termSend !== undefined) {
        const ctrl = btn.dataset.termScope === "modal" ? modalTerminal : toolsTerminal;
        const payload = btn.dataset.termSend + (btn.dataset.termEnter === "true" ? "\r" : "");
        ctrl.sendInput(payload);
        return;
      }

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

      // Open Core / Any container console modal
      if (btn.dataset.modalConsoleId) {
        openConsoleModal(
          btn.dataset.modalConsoleId,
          btn.dataset.modalConsoleService || btn.dataset.modalConsoleId,
          btn.dataset.modalConsoleName || btn.dataset.modalConsoleId
        );
        return;
      }

      // Open Tool container directly in embedded Tools Console
      if (btn.dataset.toolsOpenConsole) {
        const service = btn.dataset.toolsOpenConsole;
        state.toolsConsole.selectedService = service;
        const select = $("toolsConsoleTarget");
        if (select) select.value = service;
        setToolsConsoleMode("attach");
        connectToolsConsole();
        $("toolsConsolePanel")?.scrollIntoView({ behavior: "smooth", block: "nearest" });
        return;
      }

      // Tool Activate / Deactivate
      if (btn.dataset.toolAct && btn.dataset.toolService) {
        await handleToolActivation(btn.dataset.toolService, btn.dataset.toolAct);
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
      if (state.activeTab === "history") drawHistoryChart();
      if (state.activeTab === "tools") toolsTerminal.fit();
      if (state.consoleModal.open) modalTerminal.fit();
    });
  }

  // --- Boot ---
  bindEvents();
  setupChartHover();
  fetchSnapshotFallback();
  connectSignalR();
  fallbackPollTimer = setInterval(fetchSnapshotFallback, 2500);
})();
