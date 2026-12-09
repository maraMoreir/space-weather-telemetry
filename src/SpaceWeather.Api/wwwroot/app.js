// Space Weather Telemetry — real-time dashboard.
// Initial state comes from the REST API once; afterwards only SignalR deltas are applied (no polling, never calls NASA directly).

const API = "/api/v1";
const HUB = "/hubs/space-weather";
const LEVELS = ["Low", "Moderate", "High", "Critical"];
const SVGNS = "http://www.w3.org/2000/svg";

const state = {
  condition: null,
  counts: { openAlerts: 0, openCriticalAlerts: 0, solarEventsLast7Days: 0, hazardousNeosUpcoming: 0 },
  solar: new Map(), // id -> SolarEventDto
  neos: new Map(),  // id -> NeoDto
  alerts: [],       // newest first
  checkpoints: [],
  highlightNeo: null,
};

// ---------- utils ----------
const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const sev = (level) => Math.max(0, LEVELS.indexOf(level));
const fmtTime = (iso) => (iso ? new Date(iso).toISOString().replace("T", " ").slice(0, 16) + "Z" : "—");
const ago = (iso) => {
  if (!iso) return "—";
  const s = Math.round((Date.now() - new Date(iso)) / 1000);
  if (s < 60) return `${s}s`;
  if (s < 3600) return `${Math.round(s / 60)}min`;
  if (s < 86400) return `${(s / 3600).toFixed(1)}h`;
  return `${(s / 86400).toFixed(1)}d`;
};
const tminus = (iso) => {
  const h = (new Date(iso) - Date.now()) / 3.6e6;
  if (Math.abs(h) < 48) return `${h >= 0 ? "T-" : "T+"}${Math.abs(h).toFixed(1)}h`;
  return `${h >= 0 ? "T-" : "T+"}${Math.abs(h / 24).toFixed(1)}d`;
};
const hash = (s) => [...String(s)].reduce((h, c) => (Math.imul(h ^ c.charCodeAt(0), 16777619) >>> 0), 2166136261);
const svg = (tag, attrs = {}, parent) => {
  const el = document.createElementNS(SVGNS, tag);
  for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
  parent?.appendChild(el);
  return el;
};
// API key (viewer/operator) kept only for this browser tab.
const apiKey = () => sessionStorage.getItem("swt-api-key") || "";
const authHeaders = () => (apiKey() ? { "X-Api-Key": apiKey() } : {});

async function getJson(url) {
  const r = await fetch(url, { headers: { Accept: "application/json", ...authHeaders() } });
  if (!r.ok) throw new Error(`${r.status} ${url}`);
  return r.json();
}

// ---------- initial load / resync ----------
async function loadSnapshot() {
  const since = new Date(Date.now() - 30 * 864e5).toISOString();
  const neoFrom = new Date(Date.now() - 864e5).toISOString();
  const [overview, alerts, solar, neos] = await Promise.all([
    getJson(`${API}/telemetry/overview`),
    getJson(`${API}/alerts?pageSize=100`),
    getJson(`${API}/events/solar?from=${encodeURIComponent(since)}&pageSize=200`),
    getJson(`${API}/events/neos?from=${encodeURIComponent(neoFrom)}&pageSize=200`),
  ]);
  state.condition = overview.condition;
  state.counts = overview.counts;
  state.checkpoints = overview.ingestion;
  state.solar = new Map(solar.items.map((e) => [e.id, e]));
  state.neos = new Map(neos.items.map((n) => [n.id, n]));
  state.alerts = alerts.items;
  renderAll();
}

// ---------- rendering ----------
function renderAll() {
  renderThreat();
  renderKp();
  renderFlares();
  renderCmes();
  renderNeos();
  renderAlerts();
  renderUplink();
}

function renderThreat() {
  const c = state.condition;
  const panel = $("threat-panel");
  const level = c?.level ?? "Low";
  panel.dataset.risk = level;
  $("threat-level").textContent = level;
  [...$("threat-bar").children].forEach((s, i) => s.classList.toggle("on", i <= sev(level)));
  $("threat-factors").innerHTML = (c?.factors ?? ["Aguardando primeiro ciclo de ingestão"])
    .map((f) => `<li class="${f.startsWith("RULE") ? "rule" : ""}">${esc(f)}</li>`).join("");
  $("c-open").textContent = state.counts.openAlerts;
  $("c-crit").textContent = state.counts.openCriticalAlerts;
  $("c-solar").textContent = state.counts.solarEventsLast7Days;
  $("c-pha").textContent = state.counts.hazardousNeosUpcoming;
}

function renderKp() {
  const g = $("kp-gauge");
  g.innerHTML = "";
  const storms = [...state.solar.values()].filter((e) => e.kind === "GST").sort((a, b) => b.startTimeUtc.localeCompare(a.startTimeUtc));
  const latest = storms[0];
  const kp = latest?.maxKp ?? 0;
  const cx = 110, cy = 112, r = 90;
  const pt = (v, rad = r) => {
    const a = Math.PI * (1 - v / 9);
    return [cx + rad * Math.cos(a), cy - rad * Math.sin(a)];
  };
  const arc = (from, to, color, w) => {
    const [x1, y1] = pt(from), [x2, y2] = pt(to);
    svg("path", { d: `M${x1} ${y1} A${r} ${r} 0 0 1 ${x2} ${y2}`, stroke: color, "stroke-width": w, fill: "none" }, g);
  };
  arc(0, 9, "rgba(255,255,255,.07)", 14);
  [[0, 5, "var(--low)"], [5, 6, "var(--moderate)"], [6, 8, "var(--high)"], [8, 9, "var(--critical)"]].forEach(([a, b, c]) => arc(a, b, c, 3));
  if (kp > 0) arc(0, Math.min(kp, 9), "var(--cyan)", 14);
  for (let i = 0; i <= 9; i++) {
    const [x1, y1] = pt(i, r + 9), [x2, y2] = pt(i, r + 15);
    svg("line", { x1, y1, x2, y2, stroke: "var(--muted)", "stroke-width": 1 }, g);
    const [tx, ty] = pt(i, r - 22);
    svg("text", { x: tx, y: ty + 3, "text-anchor": "middle", "font-size": 9, fill: "var(--muted)", "font-family": "var(--mono)" }, g).textContent = i;
  }
  const [nx, ny] = pt(Math.min(kp, 9), r - 4);
  svg("line", { x1: cx, y1: cy, x2: nx, y2: ny, stroke: "var(--amber)", "stroke-width": 2, style: "filter:drop-shadow(0 0 4px var(--amber))" }, g);
  svg("circle", { cx, cy, r: 5, fill: "var(--amber)" }, g);
  const gs = kp >= 9 ? 5 : kp >= 8 ? 4 : kp >= 7 ? 3 : kp >= 6 ? 2 : kp >= 5 ? 1 : 0;
  svg("text", { x: cx, y: cy - 30, "text-anchor": "middle", "font-size": 28, fill: "var(--text)", "font-family": "var(--mono)" }, g).textContent = kp.toFixed(2);
  svg("text", { x: cx, y: cy - 12, "text-anchor": "middle", "font-size": 10, fill: gs ? "var(--high)" : "var(--muted)", "letter-spacing": ".2em", "font-family": "var(--mono)" }, g).textContent = gs ? `G${gs} STORM` : "QUIET";
  $("kp-meta").textContent = latest ? `${latest.externalId} · ${ago(latest.startTimeUtc)} atrás` : "sem tempestade registrada";
}

function renderFlares() {
  const g = $("flare-chart");
  g.innerHTML = "";
  const W = 520, H = 220, L = 34, B = 20, T = 8;
  const flares = [...state.solar.values()].filter((e) => e.kind === "FLR" && e.flareClass);
  const now = Date.now();
  const t0 = Math.min(now - 7 * 864e5, ...flares.map((f) => +new Date(f.startTimeUtc)));
  const x = (t) => L + ((t - t0) / (now - t0)) * (W - L - 6);
  const flux = (fc) => {
    const base = { A: 1e-8, B: 1e-7, C: 1e-6, M: 1e-5, X: 1e-4 }[fc[0]] ?? 1e-8;
    return base * parseFloat(fc.slice(1) || "1");
  };
  const y = (f) => {
    const lg = Math.log10(Math.max(f, 1e-8));
    return H - B - ((lg + 8) / 5) * (H - B - T);
  };
  ["A", "B", "C", "M", "X"].forEach((cls, i) => {
    const yy = y(Math.pow(10, -8 + i));
    const yNext = y(Math.pow(10, -7 + i));
    svg("rect", { x: L, y: yNext, width: W - L, height: yy - yNext, fill: i >= 3 ? `rgba(255,${i === 4 ? 59 : 138},${i === 4 ? 92 : 61},.06)` : "transparent" }, g);
    svg("line", { x1: L, y1: yy, x2: W, y2: yy, stroke: "rgba(77,226,255,.12)", "stroke-dasharray": "2 4" }, g);
    svg("text", { x: 8, y: (yy + yNext) / 2 + 4, fill: i >= 3 ? "var(--amber)" : "var(--muted)", "font-size": 11, "font-family": "var(--mono)" }, g).textContent = cls;
  });
  for (let d = 0; d <= 7; d++) {
    const t = now - d * 864e5;
    if (t < t0) break;
    svg("text", { x: x(t), y: H - 4, "text-anchor": "middle", fill: "var(--muted)", "font-size": 9, "font-family": "var(--mono)" }, g).textContent = d === 0 ? "agora" : `-${d}d`;
  }
  flares.forEach((f) => {
    const t = +new Date(f.peakTimeUtc ?? f.startTimeUtc), fx = x(t), fy = y(flux(f.flareClass));
    const color = `var(--${f.risk.toLowerCase()})`;
    svg("line", { x1: fx, y1: H - B, x2: fx, y2: fy, stroke: color, "stroke-width": 2, opacity: 0.8 }, g);
    const c = svg("circle", { cx: fx, cy: fy, r: 4, fill: color, style: `filter:drop-shadow(0 0 5px ${color})` }, g);
    svg("title", {}, c).textContent = `${f.flareClass} · ${fmtTime(f.peakTimeUtc ?? f.startTimeUtc)}`;
  });
  const list = flares.sort((a, b) => b.startTimeUtc.localeCompare(a.startTimeUtc)).slice(0, 12);
  $("flare-list").innerHTML = list.length
    ? list.map((f) => `<li data-risk="${esc(f.risk)}"><span class="cls">${esc(f.flareClass)}</span><span>${esc(f.activeRegion ? "AR" + f.activeRegion : "—")} ${esc(f.sourceLocation ?? "")}</span><span class="t">${fmtTime(f.peakTimeUtc ?? f.startTimeUtc)}</span></li>`).join("")
    : `<li class="empty">nenhum flare na janela</li>`;
}

function renderCmes() {
  const cmes = [...state.solar.values()].filter((e) => e.kind === "CME").sort((a, b) => b.startTimeUtc.localeCompare(a.startTimeUtc)).slice(0, 12);
  $("cme-list").innerHTML = cmes.length
    ? cmes.map((c) => `
      <li class="cme" data-risk="${esc(c.risk)}">
        <div class="row"><span>${esc(c.externalId)}</span><span class="pill">${esc(c.risk)}</span></div>
        <div class="speed"><i style="width:${Math.min(100, ((c.speedKmS ?? 0) / 2500) * 100)}%"></i></div>
        <div class="row">
          <span>${c.speedKmS ? `${Math.round(c.speedKmS)} km/s` : "vel. n/d"}${c.predictedKp ? ` · Kp prev ${c.predictedKp}` : ""}</span>
          ${c.isEarthDirected ? `<span class="earth">⊕ TERRA</span>` : `<span class="t">não direcionada</span>`}
        </div>
        ${c.estimatedShockArrivalUtc ? `<div class="row"><span class="eta">choque ETA ${fmtTime(c.estimatedShockArrivalUtc)}</span><span class="eta">${tminus(c.estimatedShockArrivalUtc)}</span></div>` : ""}
      </li>`).join("")
    : `<li class="empty">nenhuma CME na janela</li>`;
}

function renderNeos() {
  const g = $("neo-radar");
  g.innerHTML = "";
  const R = 150, MAX_LD = 60;
  const rad = (ld) => (R * Math.log10(1 + ld)) / Math.log10(1 + MAX_LD);
  // sweep
  const sweep = svg("g", { class: "sweep" }, g);
  const grad = svg("defs", {}, g);
  const lg = svg("linearGradient", { id: "sw", x1: 0, y1: 0, x2: 1, y2: 0 }, grad);
  svg("stop", { offset: "0", "stop-color": "rgba(77,226,255,0)" }, lg);
  svg("stop", { offset: "1", "stop-color": "rgba(77,226,255,.35)" }, lg);
  svg("path", { d: `M0 0 L${R} 0 A${R} ${R} 0 0 0 ${R * Math.cos(-0.5)} ${R * Math.sin(-0.5)} Z`, fill: "url(#sw)" }, sweep);
  // rings
  [[0.5, ""], [1, "LUA 1 LD"], [5, "5 LD"], [20, "20 LD"], [MAX_LD, "60 LD"]].forEach(([ld, label]) => {
    svg("circle", { r: rad(ld), fill: "none", stroke: ld === 1 ? "rgba(255,181,71,.5)" : "rgba(77,226,255,.18)", "stroke-dasharray": ld === 1 ? "none" : "3 5" }, g);
    if (label) svg("text", { x: 4, y: -rad(ld) - 3, fill: ld === 1 ? "var(--amber)" : "var(--muted)", "font-size": 8, "font-family": "var(--mono)" }, g).textContent = label;
  });
  svg("line", { x1: -R, y1: 0, x2: R, y2: 0, stroke: "rgba(77,226,255,.08)" }, g);
  svg("line", { x1: 0, y1: -R, x2: 0, y2: R, stroke: "rgba(77,226,255,.08)" }, g);
  svg("circle", { r: 6, fill: "#2b7bff", style: "filter:drop-shadow(0 0 8px #4de2ff)" }, g);

  const upcoming = [...state.neos.values()]
    .filter((n) => new Date(n.approachTimeUtc) > Date.now() - 864e5)
    .sort((a, b) => sev(b.risk) - sev(a.risk) || a.missDistanceLunar - b.missDistanceLunar);

  upcoming.forEach((n) => {
    const a = (hash(n.externalId) % 3600) / 10 * (Math.PI / 180);
    const r = rad(Math.min(n.missDistanceLunar, MAX_LD));
    const size = 2 + Math.min(5, Math.log10(1 + (n.estimatedDiameterMaxMeters ?? 10)) * 1.4);
    const b = svg("g", { class: "blip", "data-risk": n.risk, transform: `translate(${(r * Math.cos(a)).toFixed(1)} ${(r * Math.sin(a)).toFixed(1)})` }, g);
    if (sev(n.risk) >= 2) svg("circle", { class: "halo", r: size }, b);
    svg("circle", { class: "core", r: size }, b);
    svg("title", {}, b).textContent = `${n.name} · ${n.missDistanceLunar.toFixed(2)} LD · ${n.relativeVelocityKmS.toFixed(1)} km/s`;
    b.addEventListener("mouseenter", () => { state.highlightNeo = n.id; renderNeoTable(upcoming); });
    b.addEventListener("mouseleave", () => { state.highlightNeo = null; renderNeoTable(upcoming); });
  });
  renderNeoTable(upcoming);
}

function renderNeoTable(upcoming) {
  $("neo-rows").innerHTML = upcoming.length
    ? upcoming.slice(0, 14).map((n) => `
      <tr class="${n.isPotentiallyHazardous ? "pha" : ""} ${state.highlightNeo === n.id ? "hl" : ""}" data-risk="${esc(n.risk)}">
        <td>${n.nasaJplUrl ? `<a href="${esc(n.nasaJplUrl)}" target="_blank" rel="noopener">${esc(n.name)}</a>` : esc(n.name)}</td>
        <td>${n.missDistanceLunar.toFixed(2)}</td>
        <td>${n.relativeVelocityKmS.toFixed(1)}</td>
        <td>${tminus(n.approachTimeUtc)}</td>
        <td><span class="pill">${esc(n.risk)}</span></td>
      </tr>`).join("")
    : `<tr><td colspan="5" class="empty">sem aproximações na janela</td></tr>`;
}

function alertHtml(a, isNew = false) {
  return `
    <li class="alert ${a.acknowledgedAtUtc ? "acked" : ""} ${isNew ? "new" : ""}" data-risk="${esc(a.level)}" data-id="${esc(a.id)}">
      <div class="foot" style="margin:0"><span class="pill">${esc(a.level)}</span><span>${esc(a.category)}</span></div>
      <div class="title">${esc(a.title)}</div>
      <div class="msg">${esc(a.message)}</div>
      <div class="foot">
        <span>${fmtTime(a.raisedAtUtc)}</span>
        ${a.acknowledgedAtUtc ? `<span>ACK · ${esc(a.acknowledgedBy)}</span>` : `<button type="button" data-ack="${esc(a.id)}">ACK</button>`}
      </div>
    </li>`;
}

function renderAlerts(newId) {
  $("alert-feed").innerHTML = state.alerts.length
    ? state.alerts.slice(0, 60).map((a) => alertHtml(a, a.id === newId)).join("")
    : `<li class="empty">nenhum alerta emitido</li>`;
}

function renderUplink() {
  $("ckpt-rows").innerHTML = state.checkpoints.map((c) => `
    <tr>
      <td>${esc(c.source)}</td>
      <td class="${c.consecutiveFailures ? "bad" : "ok"}">${c.consecutiveFailures ? `FALHA ×${c.consecutiveFailures}` : "NOMINAL"}</td>
      <td title="${esc(c.lastError ?? "")}">${ago(c.lastSuccessAtUtc)}</td>
      <td>${c.itemsLastRun} itens</td>
    </tr>`).join("") || `<tr><td class="empty">aguardando primeiro ciclo</td></tr>`;
}

function log(html) {
  const li = document.createElement("li");
  li.innerHTML = `<b>${new Date().toISOString().slice(11, 19)}Z</b> ${html}`;
  $("delta-log").prepend(li);
  while ($("delta-log").children.length > 40) $("delta-log").lastChild.remove();
}

function toast(alert) {
  const el = document.createElement("div");
  el.className = "toast";
  el.dataset.risk = alert.level;
  el.innerHTML = `<div class="k">${esc(alert.level.toUpperCase())} · ${esc(alert.category)}</div><div>${esc(alert.title)}</div>`;
  $("toasts").appendChild(el);
  setTimeout(() => el.remove(), alert.level === "Critical" ? 12000 : 6000);
}

// ---------- real-time ----------
const conn = new signalR.HubConnectionBuilder()
  .withUrl(HUB, { accessTokenFactory: () => apiKey() })
  .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
  .configureLogging(signalR.LogLevel.Warning)
  .build();

conn.on("OnTelemetryUpdated", (u) => {
  state.condition = u.condition;
  u.solarEvents.forEach((e) => state.solar.set(e.id, e));
  u.nearEarthObjects.forEach((n) => state.neos.set(n.id, n));
  if (u.checkpoints?.length) state.checkpoints = u.checkpoints;
  recomputeCounts();
  $("last-delta").textContent = new Date().toISOString().slice(11, 19) + "Z";
  log(`${esc(u.source)}: <b>+${u.created}</b> novos, <b>~${u.revised}</b> revisados · condição ${esc(u.condition.level)}`);
  renderThreat(); renderKp(); renderFlares(); renderCmes(); renderNeos(); renderUplink();
});

// Derived counters are recomputed locally from the deltas (alert counters are maintained by alert events).
function recomputeCounts() {
  const weekAgo = Date.now() - 7 * 864e5;
  state.counts.solarEventsLast7Days = [...state.solar.values()].filter((e) => +new Date(e.startTimeUtc) >= weekAgo).length;
  state.counts.hazardousNeosUpcoming = [...state.neos.values()].filter((n) => n.isPotentiallyHazardous && +new Date(n.approachTimeUtc) >= Date.now()).length;
}

conn.on("OnNewAlert", (a) => {
  if (state.alerts.some((x) => x.id === a.id)) return; // at-least-once delivery: dedupe by id
  state.alerts.unshift(a);
  state.counts.openAlerts++;
  if (a.level === "Critical") state.counts.openCriticalAlerts++;
  renderAlerts(a.id); renderThreat();
  toast(a);
  log(`alerta <b>${esc(a.level)}</b>: ${esc(a.title)}`);
});

conn.on("OnAlertAcknowledged", (ack) => {
  const a = state.alerts.find((x) => x.id === ack.alertId);
  if (!a || a.acknowledgedAtUtc) return;
  a.acknowledgedAtUtc = ack.acknowledgedAtUtc;
  a.acknowledgedBy = ack.acknowledgedBy;
  state.counts.openAlerts = Math.max(0, state.counts.openAlerts - 1);
  if (a.level === "Critical") state.counts.openCriticalAlerts = Math.max(0, state.counts.openCriticalAlerts - 1);
  renderAlerts(); renderThreat();
});

function setLink(s, label) {
  $("link-status").dataset.state = s;
  $("link-status").querySelector(".txt").textContent = label;
}
conn.onreconnecting(() => setLink("connecting", "RECONECTANDO"));
conn.onreconnected(async () => { setLink("connected", "LINK ATIVO"); await loadSnapshot(); log("link restabelecido · estado ressincronizado"); });
conn.onclose(() => setLink("disconnected", "SEM LINK"));

$("alert-feed").addEventListener("click", async (ev) => {
  const id = ev.target?.dataset?.ack;
  if (!id) return;
  ev.target.disabled = true;
  try {
    const r = await fetch(`${API}/alerts/${id}/acknowledge`, { method: "POST", headers: authHeaders() });
    if (r.status === 401 || r.status === 403) {
      ev.target.disabled = false;
      toast({ level: "High", category: "ACESSO", title: "ACK exige uma chave com papel operator (campo CHAVE no topo)." });
      $("api-key").focus();
    } else if (!r.ok) ev.target.disabled = false;
  } catch { ev.target.disabled = false; }
});

$("critical-only").addEventListener("change", async (ev) => {
  if (conn.state !== signalR.HubConnectionState.Connected) return;
  if (ev.target.checked) { await conn.invoke("Subscribe", "critical-alerts"); await conn.invoke("Unsubscribe", "all-telemetry"); log("modo somente críticos"); }
  else { await conn.invoke("Subscribe", "all-telemetry"); await conn.invoke("Unsubscribe", "critical-alerts"); await loadSnapshot(); log("telemetria completa"); }
});

$("api-key").value = apiKey();
$("api-key").addEventListener("change", async (ev) => {
  sessionStorage.setItem("swt-api-key", ev.target.value.trim());
  log("chave atualizada · reconectando");
  await conn.stop();
  await boot();
});

// ---------- chrome ----------
setInterval(() => { $("utc-clock").textContent = new Date().toISOString().slice(11, 19); }, 1000);
setInterval(() => { renderUplink(); renderCmes(); }, 30000); // re-render relative times only, no network

(function starfield() {
  const c = $("starfield"), ctx = c.getContext("2d");
  let stars = [];
  const resize = () => {
    c.width = innerWidth * devicePixelRatio; c.height = innerHeight * devicePixelRatio;
    stars = Array.from({ length: 220 }, () => ({ x: Math.random() * c.width, y: Math.random() * c.height, r: Math.random() * 1.2 * devicePixelRatio, p: Math.random() * Math.PI * 2 }));
  };
  addEventListener("resize", resize); resize();
  const reduce = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const draw = (t) => {
    ctx.clearRect(0, 0, c.width, c.height);
    for (const s of stars) {
      ctx.globalAlpha = 0.35 + 0.35 * Math.sin(s.p + t / 1400);
      ctx.fillStyle = "#cfe8f2";
      ctx.beginPath(); ctx.arc(s.x, s.y, s.r, 0, Math.PI * 2); ctx.fill();
    }
    if (!reduce) requestAnimationFrame(draw);
  };
  requestAnimationFrame(draw);
})();

// ---------- boot ----------
async function boot() {
  try { await loadSnapshot(); } catch (e) { log(`falha ao carregar snapshot: ${esc(e.message)}${/401/.test(e.message) ? " · informe a CHAVE" : ""}`); }
  try { await conn.start(); setLink("connected", "LINK ATIVO"); log("SignalR conectado · grupo all-telemetry"); }
  catch (e) { setLink("disconnected", "SEM LINK"); log(`falha SignalR: ${esc(e.message)}`); }
}
boot();
