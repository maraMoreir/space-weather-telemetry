// Space Weather Telemetry — real-time dashboard.
// Initial state comes from the REST API once; afterwards only SignalR deltas are applied (no polling, never calls NASA directly).

// When the dashboard is served from a CDN/other domain, <meta name="swt-api-base"> points to the API (CORS must allow this origin).
const API_BASE = (document.querySelector('meta[name="swt-api-base"]')?.content || "").replace(/\/$/, "");
const API = `${API_BASE}/api/v1`;
const HUB = `${API_BASE}/hubs/space-weather`;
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
// ---------- auth (OIDC Authorization Code + PKCE via oidc-client-ts; tokens kept in sessionStorage) ----------
const auth = { manager: null, user: null };
const accessToken = () => (auth.user && !auth.user.expired ? auth.user.access_token : "");
const authHeaders = () => (accessToken() ? { Authorization: `Bearer ${accessToken()}` } : {});
const tokenRoles = () => {
  try {
    const p = JSON.parse(atob(accessToken().split(".")[1].replace(/-/g, "+").replace(/_/g, "/")));
    return [...new Set([...(p.roles ?? []), ...(p.realm_access?.roles ?? [])])];
  } catch { return []; }
};

async function initAuth() {
  const cfg = await (await fetch(`${API}/client-config`)).json();
  const a = cfg.auth ?? {};
  if (!a.authority) { renderAuth(); return; }
  const here = location.origin + location.pathname;
  auth.manager = new oidc.UserManager({
    authority: a.authority,
    client_id: a.clientId,
    scope: a.scope,
    redirect_uri: here,
    post_logout_redirect_uri: here,
    response_type: "code",
    ...(a.audience ? { extraQueryParams: { audience: a.audience } } : {}),
    userStore: new oidc.WebStorageStateStore({ store: sessionStorage }),
  });
  const qs = new URLSearchParams(location.search);
  if (qs.has("code") && qs.has("state")) {
    try { auth.user = await auth.manager.signinRedirectCallback(); }
    catch (e) { console.warn("signin callback failed", e); }
    history.replaceState({}, "", here);
  }
  auth.user = auth.user ?? (await auth.manager.getUser());
  if (auth.user?.expired) auth.user = null;
  renderAuth();
  if (!auth.user && a.requireAuthForRead) await auth.manager.signinRedirect();
}

function renderAuth() {
  const btn = $("auth-btn");
  if (!auth.manager) { $("auth-user").textContent = "login desativado"; btn.hidden = true; return; }
  btn.hidden = false;
  if (auth.user) {
    const roles = tokenRoles().filter((r) => r === "operator" || r === "viewer");
    $("auth-user").textContent = `${auth.user.profile?.preferred_username ?? "usuário"}${roles.length ? " · " + roles.join("/") : ""}`;
    btn.textContent = "SAIR";
    btn.onclick = () => auth.manager.signoutRedirect();
  } else {
    $("auth-user").textContent = "anônimo";
    btn.textContent = "ENTRAR";
    btn.onclick = () => auth.manager.signinRedirect();
  }
}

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

// ---------- NEO proximity chart ----------
// Horizontal "proximity ruler": Earth on the left, distance grows to the right on a log scale with plain-language
// reference marks (satellites, Moon). Dot colour = risk, dot size = asteroid size, dashed ring = PHA.
const KM_PER_LD = 384400;
const fmtInt = (n) => Math.round(n).toLocaleString("pt-BR");
const fmtKm = (km) => (km >= 1e6 ? `${(km / 1e6).toLocaleString("pt-BR", { maximumFractionDigits: 1 })} mi km` : `${fmtInt(km / 1000)} mil km`);
const fmtSize = (n) => (n.estimatedDiameterMaxMeters ? `${fmtInt(n.estimatedDiameterMinMeters ?? n.estimatedDiameterMaxMeters)}–${fmtInt(n.estimatedDiameterMaxMeters)} m` : "—");
const sizeHint = (m) => (!m ? "" : m < 25 ? "do tamanho de um ônibus ou menor" : m < 60 ? "do tamanho de um prédio" : m < 150 ? "do tamanho de um estádio" : "maior que um estádio");
const whenText = (iso) => {
  const h = (new Date(iso) - Date.now()) / 3.6e6;
  if (h < 0) return `passou há ${Math.abs(h) < 24 ? Math.round(-h) + " h" : Math.round(-h / 24) + " d"}`;
  return h < 24 ? `em ${Math.max(1, Math.round(h))} h` : `em ${(h / 24).toLocaleString("pt-BR", { maximumFractionDigits: 1 })} dias`;
};
const moonCompare = (ld) => (ld < 1 ? `${fmtInt(ld * 100)}% da distância da Lua` : `${ld.toLocaleString("pt-BR", { maximumFractionDigits: 1 })}× a distância da Lua`);
const RISK_PT = { Low: "Baixo", Moderate: "Moderado", High: "Alto", Critical: "Crítico" };

function upcomingNeos() {
  return [...state.neos.values()]
    .filter((n) => new Date(n.approachTimeUtc) > Date.now() - 864e5)
    .sort((a, b) => a.missDistanceLunar - b.missDistanceLunar);
}

function renderNeos() {
  const g = $("neo-chart");
  g.innerHTML = "";
  const W = 760, L = 70, Rpad = 20, AXIS_Y = 196, TOP = 24;
  const MIN_LD = 0.02, MAX_LD = 80;
  const x = (ld) => L + (Math.log10(Math.min(Math.max(ld, MIN_LD), MAX_LD) / MIN_LD) / Math.log10(MAX_LD / MIN_LD)) * (W - L - Rpad);

  // "closer than the Moon" zone
  svg("rect", { x: L, y: TOP - 8, width: x(1) - L, height: AXIS_Y - TOP + 8, fill: "rgba(255,181,71,.05)" }, g);
  svg("text", { x: (L + x(1)) / 2, y: TOP - 12, "text-anchor": "middle", fill: "var(--amber)", "font-size": 10, "font-family": "var(--mono)", "letter-spacing": ".12em" }, g).textContent = "MAIS PERTO QUE A LUA";
  svg("text", { x: (x(1) + W - Rpad) / 2, y: TOP - 12, "text-anchor": "middle", fill: "var(--muted)", "font-size": 10, "font-family": "var(--mono)", "letter-spacing": ".12em" }, g).textContent = "MAIS LONGE QUE A LUA";

  // Earth
  svg("circle", { cx: 30, cy: AXIS_Y - 70, r: 16, fill: "#1f6fff", style: "filter:drop-shadow(0 0 10px #4de2ff)" }, g);
  svg("path", { d: "M18 118 q8 -6 14 0 t12 2", stroke: "#5dffa0", "stroke-width": 3, fill: "none", opacity: .7 }, g);
  svg("text", { x: 30, y: AXIS_Y - 42, "text-anchor": "middle", fill: "var(--text)", "font-size": 11, "font-family": "var(--mono)" }, g).textContent = "TERRA";

  // axis + reference marks in plain language
  svg("line", { x1: L, y1: AXIS_Y, x2: W - Rpad, y2: AXIS_Y, stroke: "rgba(77,226,255,.35)" }, g);
  const refs = [
    [0.094, "satélites GPS/TV", "36 mil km", "var(--muted)"],
    [1, "LUA", "384 mil km", "var(--amber)"],
    [10, "10× Lua", "3,8 mi km", "var(--muted)"],
    [50, "50× Lua", "19 mi km", "var(--muted)"],
  ];
  for (const [ld, label, km, color] of refs) {
    const xx = x(ld);
    svg("line", { x1: xx, y1: TOP - 4, x2: xx, y2: AXIS_Y + 4, stroke: color, "stroke-width": ld === 1 ? 1.5 : 1, "stroke-dasharray": ld === 1 ? "none" : "3 4", opacity: ld === 1 ? 0.9 : 0.5 }, g);
    svg("text", { x: xx, y: AXIS_Y + 17, "text-anchor": "middle", fill: color, "font-size": 10, "font-family": "var(--mono)" }, g).textContent = label;
    svg("text", { x: xx, y: AXIS_Y + 30, "text-anchor": "middle", fill: "var(--muted)", "font-size": 9, "font-family": "var(--mono)" }, g).textContent = km;
  }
  svg("circle", { cx: x(1), cy: TOP + 6, r: 6, fill: "#d9d4c7", opacity: 0.9 }, g);

  const neos = upcomingNeos();
  if (!neos.length) {
    svg("text", { x: W / 2, y: AXIS_Y / 2 + 10, "text-anchor": "middle", fill: "var(--muted)", "font-size": 12, "font-family": "var(--mono)" }, g).textContent = "nenhuma aproximação nos próximos dias";
    renderNeoTable(neos);
    return;
  }

  // place dots in lanes so nearby ones don't overlap
  const lanes = [AXIS_Y - 22, AXIS_Y - 52, AXIS_Y - 82, AXIS_Y - 112, AXIS_Y - 142];
  const lastX = lanes.map(() => -Infinity);
  const tip = $("neo-tip");
  neos.forEach((n) => {
    const cx = x(n.missDistanceLunar);
    const r = 3 + Math.min(7, Math.log10(1 + (n.estimatedDiameterMaxMeters ?? 10)) * 2);
    const labelled = sev(n.risk) >= 1 || n.missDistanceLunar < 1;
    // lastX holds the right edge (dot + label) already used in each lane
    let lane = lastX.findIndex((edge) => cx - r - 4 > edge);
    if (lane < 0) lane = lastX.indexOf(Math.min(...lastX));
    lastX[lane] = cx + r + (labelled ? 10 + n.name.replace(/[()]/g, "").length * 6.4 : 4);
    const cy = lanes[lane];
    const dot = svg("g", { class: `neo-dot ${state.highlightNeo === n.id ? "hl" : ""}`, "data-risk": n.risk, tabindex: 0 }, g);
    svg("line", { x1: cx, y1: cy + r, x2: cx, y2: AXIS_Y, stroke: "var(--sev)", opacity: 0.25 }, dot);
    if (sev(n.risk) >= 2) svg("circle", { class: "halo", cx, cy, r }, dot);
    if (n.isPotentiallyHazardous) svg("circle", { class: "pha", cx, cy, r: r + 4 }, dot);
    svg("circle", { class: "core", cx, cy, r }, dot);
    if (labelled)
      svg("text", { x: cx + r + 6, y: cy + 3 }, dot).textContent = n.name.replace(/[()]/g, "");

    const show = (ev) => {
      state.highlightNeo = n.id;
      renderNeoTable(neos);
      tip.dataset.risk = n.risk;
      tip.innerHTML = `<b>${esc(n.name)}</b><br>
        Passa a <b>${esc(fmtKm(n.missDistanceKm))}</b> da Terra (${esc(moonCompare(n.missDistanceLunar))})<br>
        Quando: ${esc(whenText(n.approachTimeUtc))} · ${esc(fmtTime(n.approachTimeUtc))}<br>
        Velocidade: ${esc(n.relativeVelocityKmS.toLocaleString("pt-BR", { maximumFractionDigits: 1 }))} km/s (${esc(fmtInt(n.relativeVelocityKmS * 3600))} km/h)<br>
        Tamanho estimado: ${esc(fmtSize(n))} ${n.estimatedDiameterMaxMeters ? "· " + esc(sizeHint(n.estimatedDiameterMaxMeters)) : ""}<br>
        ${n.isPotentiallyHazardous ? "Classificado pela NASA como <b>potencialmente perigoso</b> (órbita e tamanho, não risco de impacto agora)<br>" : ""}
        Risco no painel: <b>${esc(RISK_PT[n.risk] ?? n.risk)}</b>`;
      const box = g.closest(".panel").getBoundingClientRect();
      const px = (ev.clientX ?? box.left + 40) - box.left + 14, py = (ev.clientY ?? box.top + 80) - box.top + 14;
      tip.style.left = `${Math.min(px, box.width - 330)}px`;
      tip.style.top = `${py}px`;
      tip.hidden = false;
    };
    const hide = () => { state.highlightNeo = null; tip.hidden = true; renderNeoTable(neos); };
    dot.addEventListener("mousemove", show);
    dot.addEventListener("focus", show);
    dot.addEventListener("mouseleave", hide);
    dot.addEventListener("blur", hide);
  });
  renderNeoTable(neos);
}

function renderNeoTable(neos) {
  const rows = [...neos].sort((a, b) => sev(b.risk) - sev(a.risk) || a.missDistanceLunar - b.missDistanceLunar).slice(0, 12);
  $("neo-rows").innerHTML = rows.length
    ? rows.map((n) => `
      <tr class="${n.isPotentiallyHazardous ? "pha" : ""} ${state.highlightNeo === n.id ? "hl" : ""}" data-risk="${esc(n.risk)}">
        <td>${n.nasaJplUrl ? `<a href="${esc(n.nasaJplUrl)}" target="_blank" rel="noopener">${esc(n.name)}</a>` : esc(n.name)}</td>
        <td>${esc(fmtKm(n.missDistanceKm))}</td>
        <td class="${n.missDistanceLunar < 1 ? "closer" : ""}">${esc(moonCompare(n.missDistanceLunar))}</td>
        <td>${esc(fmtInt(n.relativeVelocityKmS * 3600))} km/h</td>
        <td>${esc(fmtSize(n))}</td>
        <td>${esc(whenText(n.approachTimeUtc))}</td>
        <td><span class="pill">${esc(RISK_PT[n.risk] ?? n.risk)}</span></td>
      </tr>`).join("")
    : `<tr><td colspan="7" class="empty">sem aproximações na janela</td></tr>`;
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
  .withUrl(HUB, { accessTokenFactory: () => accessToken(), withCredentials: false })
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
      toast({ level: "High", category: "ACESSO", title: r.status === 401 ? "Entre (botão ENTRAR) com um usuário operador para reconhecer alertas." : "Seu usuário não tem o papel operator." });
    } else if (!r.ok) ev.target.disabled = false;
  } catch { ev.target.disabled = false; }
});

$("critical-only").addEventListener("change", async (ev) => {
  if (conn.state !== signalR.HubConnectionState.Connected) return;
  if (ev.target.checked) { await conn.invoke("Subscribe", "critical-alerts"); await conn.invoke("Unsubscribe", "all-telemetry"); log("modo somente críticos"); }
  else { await conn.invoke("Subscribe", "all-telemetry"); await conn.invoke("Unsubscribe", "critical-alerts"); await loadSnapshot(); log("telemetria completa"); }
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
  try { await initAuth(); } catch (e) { log(`login indisponível: ${esc(e.message)}`); renderAuth(); }
  try { await loadSnapshot(); } catch (e) { log(`falha ao carregar snapshot: ${esc(e.message)}${/401|403/.test(e.message) ? " · faça login" : ""}`); }
  try { await conn.start(); setLink("connected", "LINK ATIVO"); log("SignalR conectado · grupo all-telemetry"); }
  catch (e) { setLink("disconnected", "SEM LINK"); log(`falha SignalR: ${esc(e.message)}`); }
}
boot();
