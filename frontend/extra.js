// Chức năng mở rộng QLTK: Auto Captcha check, Telegram test, Quản lý Server, Check Proxy live/die & Thao tác hàng loạt.

function renderServerManager() {
  const box = $("svListBox");
  if (!box) return;
  box.innerHTML = (state.servers || []).map(sv => `
    <div class="sv-row" data-id="${esc(sv.id)}">
      <b>${esc(sv.id)}</b>
      <span>${esc(sv.name)}</span>
      <span class="muted">${esc(sv.host)}</span>
      <span>:${sv.port}</span>
      <span class="bulk-bar">
        <button class="btn-mini sv-pick" data-id="${esc(sv.id)}" type="button">Sửa</button>
        <button class="btn-mini btn-rose sv-del" data-id="${esc(sv.id)}" type="button">Xóa</button>
      </span>
    </div>
  `).join("");

  box.querySelectorAll(".sv-pick").forEach(btn => {
    btn.addEventListener("click", () => {
      const sv = (state.servers || []).find(x => x.id === btn.dataset.id);
      if (!sv) return;
      $("svEditId").value = sv.id;
      $("svEditName").value = sv.name;
      $("svEditHost").value = sv.host;
      $("svEditPort").value = sv.port;
    });
  });

  box.querySelectorAll(".sv-del").forEach(btn => {
    btn.addEventListener("click", async () => {
      const id = btn.dataset.id;
      if (!confirm(`Xóa máy chủ ${id}?`)) return;
      try {
        const res = await api(`/api/servers?id=${encodeURIComponent(id)}`, "DELETE");
        if (res.servers) {
          state.servers = res.servers;
          populateServers();
          renderServerManager();
        }
      } catch (e) { alert(e.message); }
    });
  });
}

function wireExtraFeatures() {
  // Chọn nhanh theo vai trò
  $("btnSelKep").addEventListener("click", () => {
    state.selectedIds.clear();
    state.accounts.filter(a => a.role === "kep").forEach(a => state.selectedIds.add(a.id));
    renderCharStats();
    renderTable();
  });

  $("btnSelVic").addEventListener("click", () => {
    state.selectedIds.clear();
    state.accounts.filter(a => a.role !== "kep").forEach(a => state.selectedIds.add(a.id));
    renderCharStats();
    renderTable();
  });

  // Dán list acc trực tiếp
  const closePaste = () => $("pasteModal").classList.add("hidden");
  $("btnPasteAcc").addEventListener("click", () => {
    $("txtPasteAcc").value = "";
    $("pasteModal").classList.remove("hidden");
    $("txtPasteAcc").focus();
  });
  $("btnClosePaste").addEventListener("click", closePaste);
  $("btnCancelPaste").addEventListener("click", closePaste);
  $("btnConfirmPaste").addEventListener("click", async () => {
    const text = $("txtPasteAcc").value.trim();
    if (!text) return alert("Hãy dán danh sách tài khoản trước.");
    try {
      const res = await api("/api/accounts/import", "POST", { text, default_role: $("fRole").value });
      closePaste();
      alert(`Đã nhập ${res.added} tài khoản (bỏ qua ${res.skipped}).`);
    } catch (e) { alert(e.message); }
  });

  // Đổi Server hàng loạt & Gỡ Proxy hàng loạt
  $("btnBulkSv").addEventListener("click", async () => {
    const ids = getTargetIds();
    if (!ids.length) return alert("Hãy tick chọn tài khoản cần đổi máy chủ.");
    const svId = $("fServer").value;
    const svName = (state.servers.find(s => s.id === svId) || {}).name || svId;
    if (!confirm(`Đổi ${ids.length} tài khoản đã tick sang ${svName}?`)) return;
    try {
      const res = await api("/api/accounts/bulk", "POST", { ids, server_id: svId });
      alert(`Đã đổi máy chủ cho ${res.changed} tài khoản.`);
    } catch (e) { alert(e.message); }
  });

  $("btnBulkClearPrx").addEventListener("click", async () => {
    const ids = getTargetIds();
    if (!ids.length) return alert("Hãy tick chọn tài khoản cần gỡ Proxy.");
    if (!confirm(`Gỡ Proxy khỏi ${ids.length} tài khoản đã tick?`)) return;
    try {
      const res = await api("/api/accounts/bulk", "POST", { ids, clear_proxy: true });
      alert(`Đã gỡ Proxy khỏi ${res.changed} tài khoản.`);
    } catch (e) { alert(e.message); }
  });

  // Check Proxy Live/Die & Gán cho acc đã tick
  $("btnCheckProxy").addEventListener("click", async () => {
    const lines = $("sProxyLines").value.split(/\r?\n/).map(s => s.trim()).filter(Boolean);
    if (!lines.length) return alert("Chưa nhập danh sách proxy.");
    const out = $("proxyCheckResult");
    out.className = "cap-status muted";
    out.textContent = `Đang kiểm tra ${lines.length} proxy tới server NRO...`;
    try {
      const res = await api("/api/proxies/check", "POST", { lines, server_id: $("fServer").value });
      if (res.live_lines && res.live_lines.length > 0) {
        $("sProxyLines").value = res.live_lines.join("\n");
      }
      const bestPing = (res.items || []).filter(x => x.alive).map(x => x.ping_ms).sort((a, b) => a - b)[0];
      out.className = res.live > 0 ? "cap-status cap-ok" : "cap-status cap-err";
      out.textContent = `Kết quả: ${res.live} sống / ${res.die} chết` + (bestPing !== undefined ? ` (nhanh nhất ${bestPing}ms — đã lọc giữ proxy sống)` : "");
    } catch (e) {
      out.className = "cap-status cap-err";
      out.textContent = "Lỗi check proxy: " + e.message;
    }
  });

  $("btnAssignProxySel").addEventListener("click", async () => {
    const ids = getTargetIds();
    if (!ids.length) return alert("Chưa tick chọn tài khoản nào trong bảng.");
    const lines = $("sProxyLines").value.split(/\r?\n/);
    try {
      const res = await api("/api/proxies/assign", "POST", { lines, ids });
      alert(`Đã gán proxy cho ${res.assigned} tài khoản đã tick (bỏ qua ${res.invalid} dòng sai).`);
    } catch (e) { alert(e.message); }
  });

  // Kiểm tra API Key Captcha (không tốn lượt)
  $("btnCheckCaptcha").addEventListener("click", async () => {
    const st = $("capCheckStatus");
    st.className = "cap-status muted";
    st.textContent = "Đang kiểm tra kết nối & API Key Captcha...";
    try {
      const res = await api("/api/captcha/check", "POST", {
        url: $("sCapUrl").value.trim(),
        key: $("sCapKey").value.trim(),
      });
      st.className = res.alive ? "cap-status cap-ok" : "cap-status cap-err";
      st.textContent = res.message + (res.detail ? ` — ${res.detail}` : "");
    } catch (e) {
      st.className = "cap-status cap-err";
      st.textContent = "Lỗi kiểm tra: " + e.message;
    }
  });

  // Test Telegram
  $("btnTestTele").addEventListener("click", async () => {
    try {
      await api("/api/telegram/test", "POST", {
        token: $("sTeleToken").value.trim(),
        chat_id: $("sTeleChat").value.trim(),
      });
      alert("Đã gửi tin nhắn kiểm tra Telegram thành công!");
    } catch (e) { alert("Lỗi gửi Telegram: " + e.message); }
  });

  // Quản lý Server (Thêm/Sửa & Khôi phục 21 SV gốc)
  $("btnSaveServer").addEventListener("click", async () => {
    try {
      const res = await api("/api/servers", "POST", {
        id: $("svEditId").value.trim(),
        name: $("svEditName").value.trim(),
        host: $("svEditHost").value.trim(),
        port: Number($("svEditPort").value) || 14445,
      });
      if (res.servers) {
        state.servers = res.servers;
        populateServers();
        renderServerManager();
      }
      $("svEditId").value = "";
      $("svEditName").value = "";
      $("svEditHost").value = "";
      $("svEditPort").value = "14445";
    } catch (e) { alert(e.message); }
  });

  $("btnResetServers").addEventListener("click", async () => {
    if (!confirm("Khôi phục danh sách 21 máy chủ NRO chuẩn Teamobi?")) return;
    try {
      const res = await api("/api/servers/reset", "POST");
      if (res.servers) {
        state.servers = res.servers;
        populateServers();
        renderServerManager();
      }
    } catch (e) { alert(e.message); }
  });
}
