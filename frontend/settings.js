function switchSettingsTab(tab) {
  state.activeTab = tab;
  document.querySelectorAll(".tab-btn").forEach(b => b.classList.toggle("active", b.dataset.tab === tab));
  document.querySelectorAll(".tab-pane").forEach(p => p.classList.toggle("active", p.id === `pane-${tab}`));
}

function openSettingsModal(tab = "kep") {
  const s = state.settings || {};
  $("sTargetMap").value = String(s.TargetMap ?? 92);
  $("sTargetZone").value = String(s.TargetZone ?? 5);
  $("sKepX").value = s.KepX ?? 0;
  $("sKepY").value = s.KepY ?? 0;
  $("sKepAntiAfk").value = s.KepAntiAfkMode || "wiggle";
  $("sAutoMobSpot").checked = s.AutoMobSpot !== false;
  $("sKepInvisible").checked = s.KepUseInvisible !== false;
  $("sKepAutoBean").checked = s.KepAutoEatBean !== false;
  $("sKepAskBean").checked = s.KepAutoAskClanBean !== false;
  $("sBossDodge").checked = s.BossDodgeEnabled !== false;
  $("sKepYardat").checked = !!s.KepUseYardat;
  $("sKepFastFuture").checked = !!s.KepFastFuture;

  $("sVictimMode").value = s.VictimMode || "kep_revive";
  $("sReviveTarget").value = s.ReviveTarget || "char";
  $("sTargetPower").value = s.TargetPower > 0 ? String(s.TargetPower) : "";
  $("sVicX").value = s.VictimX ?? 0;
  $("sVicY").value = s.VictimY ?? 0;
  $("sVicFallback").value = s.VictimFallbackHomeSec ?? 45;
  $("sVicYardat").checked = s.VictimUseYardat !== false;
  $("sVicPickGold").checked = s.VictimAutoPickGold !== false;
  $("sVicHugMob").checked = s.VictimHugMobIfIdle !== false;
  $("sUseCapsule").checked = s.UseCapsule !== false;
  $("sFastFuture").checked = !!s.FastFutureShip;

  $("sGameSpeed").value = String(s.GameSpeed || 2);
  $("sFps").value = s.TargetFps ?? 35;
  $("sWinW").value = s.WindowWidth ?? 480;
  $("sWinH").value = s.WindowHeight ?? 320;
  $("sStagger").value = s.LaunchStaggerMs ?? 1200;
  $("sMapDelay").value = s.MapDelayMs ?? 220;
  $("sMaxTabs").value = s.MaxTabs ?? 0;
  $("sExePath").value = s.GameExePath || "game\\NroClient250.exe";
  $("sHeadless").checked = !!s.HeadlessMode;
  $("sBlackScreen").checked = !!s.BlackScreenMode;
  $("sReduceGfx").checked = !!s.ReduceGfx;
  $("sAutoMaint").checked = s.AutoMaintenance !== false;
  $("sAutoTile").checked = s.AutoTileOnStart !== false;
  $("sShowHud").checked = s.ShowHud !== false;
  $("sAutoRestart").checked = s.AutoRestartOnCrash !== false;
  $("sDarkTheme").checked = s.DarkTheme !== false;

  $("sAutoCaptcha").checked = s.AutoCaptchaEnabled !== false;
  $("sCapUrl").value = s.CaptchaAPIURL || "";
  $("sCapKey").value = s.CaptchaAPIKey || "";
  $("sTeleOn").checked = !!s.TelegramEnabled;
  $("sTeleToken").value = s.TelegramToken || "";
  $("sTeleChat").value = s.TelegramChatID || "";
  if (typeof renderServerManager === "function") renderServerManager();

  switchSettingsTab(tab);
  $("settingsModal").classList.remove("hidden");
}

async function captureCoords(role, syncMapZone = false) {
  const selectedId = Array.from(state.selectedIds)[0] || "";
  const selectedAcc = state.accounts.find(a => a.id === selectedId);
  const accId = (selectedAcc && selectedAcc.role === role) ? selectedAcc.id : "";
  try {
    const res = await api("/api/coords/capture", "POST", { role, account_id: accId, sync_map_zone: syncMapZone });
    if (res.settings) state.settings = res.settings;
    if (role === "kep") {
      $("sKepX").value = res.x;
      $("sKepY").value = res.y;
    } else {
      $("sVicX").value = res.x;
      $("sVicY").value = res.y;
    }
    renderAll();
  } catch (e) { alert(e.message); }
}

async function savePartialSettings(patch) {
  const merged = Object.assign({}, state.settings, patch);
  state.settings = await api("/api/settings", "POST", merged);
  renderAll();
}

function wireSettingsModal() {
  $("btnPrivacy").addEventListener("click", () => savePartialSettings({ PrivacyMode: !state.settings.PrivacyMode }));
  $("btnTopKep").addEventListener("click", () => openSettingsModal("kep"));
  $("btnTopVictim").addEventListener("click", () => openSettingsModal("victim"));
  $("btnTopSys").addEventListener("click", () => openSettingsModal("system"));
  $("btnTopExtra").addEventListener("click", () => openSettingsModal("extra"));
  $("qSpeed").addEventListener("change", () => savePartialSettings({ GameSpeed: Number($("qSpeed").value) }));
  $("btnApplyMapZone").addEventListener("click", () => savePartialSettings({
    TargetMap: Number($("qMap").value),
    TargetZone: Number($("qZone").value),
    VictimMode: $("qMode").value,
    ReviveTarget: $("qReviveTarget").value,
  }));
  $("qMode").addEventListener("change", () => savePartialSettings({ VictimMode: $("qMode").value }));
  $("qReviveTarget").addEventListener("change", () => savePartialSettings({ ReviveTarget: $("qReviveTarget").value }));
  $("btnGetKepCoord").addEventListener("click", () => captureCoords("kep", true));
  $("btnGetVicCoord").addEventListener("click", () => captureCoords("victim", false));
  $("btnModalGetKep").addEventListener("click", () => captureCoords("kep", true));
  $("btnModalGetVic").addEventListener("click", () => captureCoords("victim", false));

  document.querySelectorAll(".tab-btn").forEach(btn => btn.addEventListener("click", () => switchSettingsTab(btn.dataset.tab)));
  document.querySelectorAll("[data-size]").forEach(btn => btn.addEventListener("click", () => {
    const [w, h] = btn.dataset.size.split("x").map(Number);
    if (w > 0 && h > 0) { $("sWinW").value = w; $("sWinH").value = h; }
  }));
  const closeModal = () => $("settingsModal").classList.add("hidden");
  $("btnCloseModal").addEventListener("click", closeModal);
  $("btnCancelModal").addEventListener("click", closeModal);
  $("btnResetStats").addEventListener("click", () => api("/api/actions", "POST", { action: "reset_stats", ids: [] }));
  $("btnAssignProxy").addEventListener("click", async () => {
    const lines = $("sProxyLines").value.split(/\r?\n/);
    const res = await api("/api/proxies/assign", "POST", { lines });
    alert(`Đã gán proxy cho ${res.assigned} tài khoản (bỏ qua ${res.invalid} dòng sai).`);
  });

  $("btnSaveSettings").addEventListener("click", async () => {
    try {
      await savePartialSettings({
        TargetMap: Number($("sTargetMap").value),
        TargetZone: Number($("sTargetZone").value),
        KepX: Number($("sKepX").value),
        KepY: Number($("sKepY").value),
        AutoMobSpot: $("sAutoMobSpot").checked,
        KepUseInvisible: $("sKepInvisible").checked,
        KepAntiAfkMode: $("sKepAntiAfk").value,
        KepAutoEatBean: $("sKepAutoBean").checked,
        KepAutoAskClanBean: $("sKepAskBean").checked,
        BossDodgeEnabled: $("sBossDodge").checked,
        KepUseYardat: $("sKepYardat").checked,
        KepFastFuture: $("sKepFastFuture").checked,
        VictimMode: $("sVictimMode").value,
        ReviveTarget: $("sReviveTarget").value,
        TargetPower: parsePower($("sTargetPower").value),
        VictimX: Number($("sVicX").value),
        VictimY: Number($("sVicY").value),
        VictimFallbackHomeSec: Number($("sVicFallback").value) || 0,
        VictimUseYardat: $("sVicYardat").checked,
        VictimAutoPickGold: $("sVicPickGold").checked,
        VictimHugMobIfIdle: $("sVicHugMob").checked,
        UseCapsule: $("sUseCapsule").checked,
        FastFutureShip: $("sFastFuture").checked,
        GameSpeed: Number($("sGameSpeed").value),
        TargetFps: Number($("sFps").value),
        WindowWidth: Number($("sWinW").value),
        WindowHeight: Number($("sWinH").value),
        LaunchStaggerMs: Number($("sStagger").value),
        MapDelayMs: Number($("sMapDelay").value),
        MaxTabs: Number($("sMaxTabs").value) || 0,
        GameExePath: $("sExePath").value.trim(),
        HeadlessMode: $("sHeadless").checked,
        BlackScreenMode: $("sBlackScreen").checked,
        ReduceGfx: $("sReduceGfx").checked,
        AutoMaintenance: $("sAutoMaint").checked,
        AutoTileOnStart: $("sAutoTile").checked,
        ShowHud: $("sShowHud").checked,
        AutoRestartOnCrash: $("sAutoRestart").checked,
        DarkTheme: $("sDarkTheme").checked,
        AutoCaptchaEnabled: $("sAutoCaptcha").checked,
        CaptchaAPIURL: $("sCapUrl").value.trim(),
        CaptchaAPIKey: $("sCapKey").value.trim(),
        TelegramEnabled: $("sTeleOn").checked,
        TelegramToken: $("sTeleToken").value.trim(),
        TelegramChatID: $("sTeleChat").value.trim(),
      });
      closeModal();
    } catch (e) { alert(e.message); }
  });
}
