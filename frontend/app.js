const state = {
  httpPort: 20312,
  tcpPort: 20311,
  accounts: [],
  servers: [],
  maps: [],
  settings: {},
  runtimes: {},
  logs: [],
  selectedIds: new Set(),
  editingId: "",
  activeTab: "kep",
  maintenanceActive: false,
  maintenanceReason: "",
};

const $ = (id) => document.getElementById(id);
const fmtNum = (n) => (!n || n <= 0) ? "0" : Number(n).toLocaleString("vi-VN");
const fmtShort = (n) => {
  if (!n || n <= 0) return "0";
  if (n >= 1e9) return (n / 1e9).toFixed(2).replace(/\.00$/, "") + " tỷ";
  if (n >= 1e6) return (n / 1e6).toFixed(2).replace(/\.00$/, "") + " tr";
  if (n >= 1e3) return (n / 1e3).toFixed(1).replace(/\.0$/, "") + "k";
  return String(n);
};
const parsePower = (s) => {
  const d = String(s || "").replace(/\D+/g, "");
  return d ? Number(d) : 0;
};
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c]));
const isPrivacyOn = () => !!(state.settings && state.settings.PrivacyMode);
const maskVal = (s) => {
  const str = String(s ?? "");
  if (!str) return str;
  return isPrivacyOn() ? "••••••" : str;
};
const SYS_LOG_SOURCES = new Set(["QLTK", "IPC", "IMPORT", "PROXY", "TỌA ĐỘ", "NET", "CAPTCHA", "MAINT", "TELE"]);
function maskLogText(text) {
  let out = String(text ?? "");
  if (!isPrivacyOn() || !out) return out;
  for (const a of state.accounts) {
    const rt = state.runtimes[a.id] || {};
    for (const secret of [a.username, rt.char_name, a.proxy]) {
      if (secret && secret.length >= 2) out = out.split(secret).join("••••••");
    }
  }
  return out;
}

async function api(url, method = "GET", body = null) {
  const opt = { method, headers: {} };
  if (body !== null) {
    opt.headers["Content-Type"] = "application/json";
    opt.body = JSON.stringify(body);
  }
  const res = await fetch(url, opt);
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
  return data;
}

function applyTheme() {
  document.body.classList.toggle("light-soft", state.settings && state.settings.DarkTheme === false);
}

function populateServers() {
  const svSel = $("fServer");
  const prev = svSel.value || "sv7";
  svSel.innerHTML = state.servers.map(s => `<option value="${esc(s.id)}">${esc(s.name)}</option>`).join("");
  if (state.servers.some(s => s.id === prev)) svSel.value = prev;
  else if (state.servers.length) svSel.value = state.servers[0].id;
}

function populateCatalogs() {
  populateServers();
  const mapOpts = state.maps.map(m => `<option value="${m.map_id}">[${m.map_id}] ${esc(m.name)}</option>`).join("");
  $("qMap").innerHTML = mapOpts;
  $("sTargetMap").innerHTML = mapOpts;
}

function syncRoleFields() {
  const isKep = $("fRole").value === "kep";
  $("lblTargetPower").classList.toggle("hidden", isKep);
  $("fTargetPower").classList.toggle("hidden", isKep);
}

function renderAll() {
  applyTheme();
  renderHeaderAndSpot();
  renderKpis();
  renderCharStats();
  renderTable();
  renderLogs();
}

function renderHeaderAndSpot() {
  const s = state.settings || {};
  const mapId = s.TargetMap || 92;
  const zoneId = s.TargetZone ?? 5;
  const kepCount = state.accounts.filter(a => a.role === "kep").length;
  const vicCount = state.accounts.length - kepCount;
  $("headerMeta").textContent = `Map M${mapId} · Khu ${zoneId} • ${kepCount} Acc Kẹp · ${vicCount} Giảm SM • IPC ${state.tcpPort}`;

  if (document.activeElement !== $("qMap")) $("qMap").value = String(mapId);
  if (document.activeElement !== $("qZone")) $("qZone").value = String(zoneId);
  if (document.activeElement !== $("qMode")) $("qMode").value = s.VictimMode || "kep_revive";
  if ($("qReviveTarget") && document.activeElement !== $("qReviveTarget")) {
    $("qReviveTarget").value = s.ReviveTarget || "char";
    $("qReviveTarget").style.display = (s.VictimMode === "home_tele") ? "none" : "";
  }
  if (document.activeElement !== $("qSpeed")) $("qSpeed").value = String(s.GameSpeed || 2);

  const autoSpot = s.AutoMobSpot !== false;
  $("lblKepCoord").textContent = autoSpot ? "Giữa 2 quái" : (s.KepX > 0 ? `(${s.KepX}, ${s.KepY})` : "Chưa đặt");
  $("lblVicCoord").textContent = autoSpot ? "Theo mỏ neo" : (s.VictimX > 0 ? `(${s.VictimX}, ${s.VictimY})` : "Chưa đặt");

  const mb = $("maintBanner");
  if (mb) {
    if (state.maintenanceActive) {
      mb.textContent = "⚠ " + (state.maintenanceReason || "Server NRO đang bảo trì — tạm nghỉ VPS, tự dò mỗi 60s...");
      mb.classList.remove("hidden");
    } else {
      mb.classList.add("hidden");
    }
  }

  const priv = isPrivacyOn();
  const btnPriv = $("btnPrivacy");
  if (btnPriv) {
    btnPriv.textContent = priv ? "👁 Đang che" : "👁 Che TK";
    btnPriv.classList.toggle("btn-privacy-on", priv);
  }
  const inputType = priv ? "password" : "text";
  if ($("fUser").type !== inputType) $("fUser").type = inputType;
  if ($("fProxy").type !== inputType) $("fProxy").type = inputType;
}

function renderKpis() {
  const total = state.accounts.length;
  let running = 0, runKep = 0, runVic = 0;
  let vicTotalSm = 0, vicWithSm = 0, vicTotalRed = 0, vicDeaths = 0, vicRate = 0, vicReached = 0;
  let singleVictim = null;
  const victims = state.accounts.filter(a => a.role !== "kep");

  for (const a of state.accounts) {
    const rt = state.runtimes[a.id] || {};
    const isRun = rt.pid > 0 || rt.in_game || rt.connected;
    if (isRun) {
      running++;
      if (a.role === "kep") runKep++;
      else runVic++;
    }
    if (a.role !== "kep") {
      if (rt.current_power > 0) { vicTotalSm += rt.current_power; vicWithSm++; }
      if (rt.reduced_power > 0) vicTotalRed += rt.reduced_power;
      if (rt.death_count > 0) vicDeaths += rt.death_count;
      if (rt.drop_per_min > 0) vicRate += rt.drop_per_min;
      const goal = a.target_power > 0 ? a.target_power : (state.settings.TargetPower || 0);
      if (goal > 0 && rt.current_power > 0 && rt.current_power <= goal) vicReached++;
    }
  }

  $("kpiRunning").textContent = `Đang chạy: ${running}/${total} (${runKep} Kẹp · ${runVic} Giảm)`;
  if (victims.length === 1) {
    singleVictim = victims[0];
    const rt = state.runtimes[singleVictim.id] || {};
    const nv = maskVal(rt.char_name || singleVictim.username);
    $("kpiSmTitle").textContent = `SM HIỆN TẠI — ${nv}`;
    $("kpiCurrentSm").textContent = rt.current_power > 0 ? fmtNum(rt.current_power) : "0";
    const hpStr = rt.hp_max > 0 ? `HP ${fmtShort(rt.hp)}/${fmtShort(rt.hp_max)}` : "Chưa vào game";
    const mzStr = rt.map_id >= 0 ? `M${rt.map_id} K${rt.zone_id}` : "-";
    $("kpiCurrentMeta").textContent = `${hpStr} • ${mzStr} • ${new Date().toLocaleTimeString("vi-VN")}`;
  } else {
    const avg = vicWithSm > 0 ? Math.floor(vicTotalSm / vicWithSm) : 0;
    $("kpiSmTitle").textContent = `SM HIỆN TẠI (${victims.length} ACC GIẢM SM)`;
    $("kpiCurrentSm").textContent = fmtNum(vicTotalSm);
    $("kpiCurrentMeta").textContent = `TB: ${fmtNum(avg)} / acc giảm SM • ${new Date().toLocaleTimeString("vi-VN")}`;
  }

  $("kpiReached").textContent = `Đạt mốc: ${vicReached} acc`;
  $("kpiReducedSm").textContent = vicTotalRed > 0 ? `-${fmtNum(vicTotalRed)}` : "0";
  $("kpiReducedMeta").textContent = `${vicDeaths} lượt chết • ${fmtNum(vicRate)}/phút`;
  $("accCountBadge").textContent = `${total} tài khoản`;
}

function renderCharStats() {
  const bar = $("charStatsBar");
  let acc = null;
  if (state.selectedIds.size > 0) {
    const firstId = Array.from(state.selectedIds)[0];
    acc = state.accounts.find(a => a.id === firstId);
  }
  if (!acc) acc = state.accounts.find(a => a.role !== "kep") || state.accounts[0];
  if (!acc) {
    bar.innerHTML = `<span class="muted">Thông số nhân vật: chưa có tài khoản nào.</span>`;
    return;
  }
  const rt = state.runtimes[acc.id] || {};
  const nv = maskVal(rt.char_name || acc.username);
  const yardat = rt.wearing_yardat ? "Đang mặc" : (rt.has_yardat ? "Trong túi" : "Không");
  const invisTag = rt.wearing_invisible ? `<span class="cs-item cs-ok"><b>Vô hình</b></span>` : "";
  const petTag = rt.pet_power > 0 ? `<span class="cs-item">Đệ SM: <b>${fmtShort(rt.pet_power)}</b>${rt.pet_dead ? " (Chết)" : ""}</span>` : "";
  const extra = acc.role === "kep"
    ? `<span class="cs-item ${rt.heal_ready ? "cs-ok" : ""}">Trị thương: <b>${rt.heal_ready ? "Sẵn sàng" : (rt.heal_cd_ms > 0 ? Math.ceil(rt.heal_cd_ms / 1000) + "s" : "-")}</b></span>${invisTag}`
    : `<span class="cs-item">TĐ: <b>(${rt.pos_x || 0}, ${rt.pos_y || 0})</b></span>${petTag}`;

  bar.innerHTML = `
    <span class="cs-item"><b>${esc(nv)}</b> [${esc(acc.role_display)}]</span>
    <span class="cs-item cs-hp">HP: <b>${fmtShort(rt.hp)}/${fmtShort(rt.hp_max)}</b></span>
    <span class="cs-item cs-ki">KI: <b>${fmtShort(rt.mp)}/${fmtShort(rt.mp_max)}</b></span>
    <span class="cs-item">SM: <b>${fmtShort(rt.current_power)}</b></span>
    <span class="cs-item">TN: <b>${fmtShort(rt.potential)}</b></span>
    <span class="cs-item">SĐ: <b>${fmtShort(rt.damage)}</b></span>
    <span class="cs-item">Giáp: <b>${rt.defense || 0}</b></span>
    <span class="cs-item">CM: <b>${rt.crit || 0}%</b></span>
    <span class="cs-item ${rt.wearing_yardat ? "cs-ok" : ""}">Yardat: <b>${yardat}</b></span>
    ${extra}
  `;
}

function renderTable() {
  const tb = $("accBody");
  tb.innerHTML = "";
  state.accounts.forEach((a, i) => {
    const rt = state.runtimes[a.id] || {};
    const tr = document.createElement("tr");
    if (state.selectedIds.has(a.id)) tr.classList.add("selected");
    const mz = rt.map_id >= 0
      ? (rt.zone_id >= 0 ? `M${rt.map_id} · K${rt.zone_id}${rt.pos_x > 0 ? ` (${rt.pos_x},${rt.pos_y})` : ""}` : `M${rt.map_id}`)
      : "-";
    const hpStr = rt.hp_max > 0 ? `${fmtShort(rt.hp)}/${fmtShort(rt.hp_max)}` : "-";
    const curSm = rt.current_power > 0 ? fmtNum(rt.current_power) : "-";
    let redSm = a.role === "kep" ? "-" : "0";
    if (a.role !== "kep") {
      if (rt.reduced_power > 0) redSm = rt.death_count > 0 ? `-${fmtNum(rt.reduced_power)} (${rt.death_count})` : `-${fmtNum(rt.reduced_power)}`;
      else if (rt.death_count > 0) redSm = `0 (${rt.death_count})`;
    }
    const ram = rt.ram_mb > 0 ? `${rt.ram_mb}M` : "-";
    const autoOn = rt.auto_enabled !== false;
    const vis = rt.window_visible !== false;
    const isHeadless = rt.run_mode === "headless";
    const eyeCell = isHeadless
      ? `<span class="badge" title="Đang chạy ẩn bằng Rust Multi-Session">👻 Ẩn</span>`
      : `<button class="btn-mini btn-eye" data-id="${a.id}" data-vis="${vis ? "1" : "0"}">${vis ? "Ẩn" : "Hiện"}</button>`;

    tr.innerHTML = `
      <td class="c-chk"><input type="checkbox" class="row-chk" data-id="${a.id}" ${state.selectedIds.has(a.id) ? "checked" : ""} /></td>
      <td class="c-stt">${i + 1}</td>
      <td>${esc(maskVal(a.username))}</td>
      <td>${esc(rt.char_name ? maskVal(rt.char_name) : "-")}</td>
      <td class="c-role ${a.role === "kep" ? "role-kep" : "role-victim"}">${esc(a.role_display)}</td>
      <td>${esc(a.server_name)}</td>
      <td class="c-map">${esc(mz)}</td>
      <td class="c-num">${hpStr}</td>
      <td class="c-num">${curSm}</td>
      <td class="c-num">${redSm}</td>
      <td class="c-ram">${ram}</td>
      <td>${esc(rt.status || "Chờ chạy")}</td>
      <td class="c-auto"><button class="auto-pill ${autoOn ? "auto-on" : "auto-off"}" data-id="${a.id}" data-on="${autoOn ? "1" : "0"}" title="Bấm để Tạm dừng / Chạy tiếp auto">${autoOn ? "Bật" : "Tắt"}</button></td>
      <td class="c-eye">${eyeCell}</td>
    `;
    tr.addEventListener("click", (ev) => {
      if (ev.target.closest("input, button")) return;
      state.selectedIds.clear();
      state.selectedIds.add(a.id);
      fillEditor(a);
      renderCharStats();
      renderTable();
    });
    tb.appendChild(tr);
  });

  tb.querySelectorAll(".row-chk").forEach(cb => {
    cb.addEventListener("change", () => {
      const id = cb.dataset.id;
      if (cb.checked) state.selectedIds.add(id);
      else state.selectedIds.delete(id);
      const acc = state.accounts.find(x => x.id === id);
      if (cb.checked && acc) fillEditor(acc);
      renderCharStats();
      renderTable();
    });
  });

  tb.querySelectorAll(".auto-pill").forEach(btn => {
    btn.addEventListener("click", async () => {
      const action = btn.dataset.on === "1" ? "auto_off" : "auto_on";
      await api("/api/actions", "POST", { action, ids: [btn.dataset.id] });
    });
  });

  tb.querySelectorAll(".btn-eye").forEach(btn => {
    btn.addEventListener("click", async () => {
      const action = btn.dataset.vis === "1" ? "hide" : "show";
      await api("/api/actions", "POST", { action, ids: [btn.dataset.id] });
    });
  });
}

function renderLogs() {
  const box = $("logBox");
  const priv = isPrivacyOn();
  const lines = (state.logs || []).slice(-50).map(l => {
    const src = (priv && l.source && !SYS_LOG_SOURCES.has(l.source)) ? "••••••" : l.source;
    return `[${l.time}] [${l.level}] [${src}] ${maskLogText(l.message)}`;
  });
  const atBottom = box.scrollTop + box.clientHeight >= box.scrollHeight - 24;
  box.textContent = lines.join("\n");
  if (atBottom) box.scrollTop = box.scrollHeight;
}

function fillEditor(a) {
  state.editingId = a.id;
  $("fId").value = a.id;
  $("fUser").value = a.username;
  $("fPass").value = "";
  $("fServer").value = a.server_id;
  $("fRole").value = a.role || "kep";
  $("fUseProxy").checked = !!a.use_proxy;
  $("fProxy").disabled = !a.use_proxy;
  $("fProxy").value = a.proxy || "";
  $("fTargetPower").value = a.target_power > 0 ? String(a.target_power) : "";
  syncRoleFields();
}

function clearEditor() {
  state.editingId = "";
  $("fId").value = "";
  $("fUser").value = "";
  $("fPass").value = "";
  $("fUseProxy").checked = false;
  $("fProxy").disabled = true;
  $("fProxy").value = "";
  $("fTargetPower").value = "";
  syncRoleFields();
}

function getTargetIds() { return Array.from(state.selectedIds); }

function wireEvents() {
  $("fRole").addEventListener("change", syncRoleFields);
  $("fUseProxy").addEventListener("change", () => { $("fProxy").disabled = !$("fUseProxy").checked; });
  $("btnClearForm").addEventListener("click", clearEditor);
  $("chkAll").addEventListener("change", () => {
    state.selectedIds.clear();
    if ($("chkAll").checked) state.accounts.forEach(a => state.selectedIds.add(a.id));
    renderCharStats();
    renderTable();
  });

  $("btnShutdown").addEventListener("click", async () => {
    if (!confirm("Tắt toàn bộ tab game và thoát hẳn QLTK?")) return;
    await api("/api/actions", "POST", { action: "shutdown", ids: [] });
    window.close();
  });

  wireSettingsModal();
  if (typeof wireExtraFeatures === "function") wireExtraFeatures();

  // Account CRUD
  $("btnAdd").addEventListener("click", async () => {
    try {
      await api("/api/accounts", "POST", {
        username: $("fUser").value.trim(),
        password: $("fPass").value,
        server_id: $("fServer").value,
        role: $("fRole").value,
        custom_map_id: -1,
        use_proxy: $("fUseProxy").checked,
        proxy: $("fProxy").value.trim(),
        target_power: parsePower($("fTargetPower").value),
      });
      clearEditor();
    } catch (e) { alert(e.message); }
  });

  $("btnEdit").addEventListener("click", async () => {
    const id = $("fId").value || Array.from(state.selectedIds)[0];
    if (!id) return alert("Hãy chọn 1 tài khoản trong bảng để sửa.");
    try {
      await api("/api/accounts", "PUT", {
        id,
        username: $("fUser").value.trim(),
        password: $("fPass").value,
        server_id: $("fServer").value,
        role: $("fRole").value,
        custom_map_id: -1,
        use_proxy: $("fUseProxy").checked,
        proxy: $("fProxy").value.trim(),
        target_power: parsePower($("fTargetPower").value),
      });
    } catch (e) { alert(e.message); }
  });

  $("btnDel").addEventListener("click", async () => {
    const ids = getTargetIds();
    if (!ids.length) return alert("Chưa chọn tài khoản để xóa.");
    if (!confirm(`Xóa ${ids.length} tài khoản đã chọn?`)) return;
    await api("/api/accounts/delete", "POST", { ids });
    ids.forEach(id => state.selectedIds.delete(id));
  });

  $("btnImport").addEventListener("click", () => $("fileImport").click());
  $("fileImport").addEventListener("change", async (ev) => {
    const file = ev.target.files[0];
    if (!file) return;
    const text = await file.text();
    const res = await api("/api/accounts/import", "POST", { text, default_role: $("fRole").value });
    alert(`Đã nhập ${res.added} tài khoản (bỏ qua ${res.skipped}).`);
    ev.target.value = "";
  });

  // Main controls + 2-mode Run Picker Modal (Hiện tab .NET 10 / Ẩn tab Rust Swarm)
  const bindAction = (btnId, action) => $(btnId).addEventListener("click", () => api("/api/actions", "POST", { action, ids: getTargetIds() }));
  const closeRunMode = () => $("runModeModal").classList.add("hidden");
  $("btnStart").addEventListener("click", () => {
    const ids = getTargetIds();
    $("runModeCount").textContent = ids.length ? `${ids.length}` : `toàn bộ (${state.accounts.length})`;
    $("runModeModal").classList.remove("hidden");
  });
  $("btnCloseRunMode").addEventListener("click", closeRunMode);
  $("btnCancelRunMode").addEventListener("click", closeRunMode);
  $("btnRunVisible").addEventListener("click", async () => {
    closeRunMode();
    await api("/api/actions", "POST", { action: "start", ids: getTargetIds(), mode: "visible" });
  });
  $("btnRunHeadless").addEventListener("click", async () => {
    closeRunMode();
    await api("/api/actions", "POST", { action: "start", ids: getTargetIds(), mode: "headless" });
  });
  bindAction("btnStop", "stop");
  bindAction("btnShowWin", "show");
  bindAction("btnHideWin", "hide");
  bindAction("btnTile", "tile");
  bindAction("btnReset", "reset");
  $("btnClearLog").addEventListener("click", () => api("/api/logs/clear", "POST"));
}

async function boot() {
  wireEvents();
  const data = await api("/api/bootstrap");
  state.httpPort = data.http_port;
  state.tcpPort = data.tcp_port;
  state.accounts = data.accounts || [];
  state.servers = data.servers || [];
  state.maps = data.maps || [];
  state.settings = data.settings || {};
  state.runtimes = data.runtimes || {};
  state.logs = data.logs || [];
  state.maintenanceActive = !!data.maintenance_active;
  state.maintenanceReason = data.maintenance_reason || "";
  populateCatalogs();
  syncRoleFields();
  renderAll();

  const es = new EventSource("/api/events");
  es.addEventListener("snapshot", (ev) => {
    try {
      const snap = JSON.parse(ev.data);
      state.accounts = snap.accounts || state.accounts;
      if (snap.servers && snap.servers.length) {
        const oldSig = state.servers.map(s => `${s.id}:${s.name}:${s.host}:${s.port}`).join("|");
        const newSig = snap.servers.map(s => `${s.id}:${s.name}:${s.host}:${s.port}`).join("|");
        if (oldSig !== newSig) {
          state.servers = snap.servers;
          populateServers();
          if (typeof renderServerManager === "function") renderServerManager();
        }
      }
      state.runtimes = snap.runtimes || {};
      state.logs = snap.logs || [];
      if (snap.settings) state.settings = snap.settings;
      state.maintenanceActive = !!snap.maintenance_active;
      state.maintenanceReason = snap.maintenance_reason || "";
      renderAll();
    } catch {}
  });
}

boot().catch(console.error);
