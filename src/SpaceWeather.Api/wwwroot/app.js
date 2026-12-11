const API_BASE = (document.querySelector('meta[name="swt-api-base"]')?.content || "").replace(/\/$/, "");
const API = `${API_BASE}/api/v1`;
const HUB = `${API_BASE}/hubs/space-weather`;
const SVG_NAMESPACE = "http://www.w3.org/2000/svg";
const MS_PER_HOUR = 3_600_000;
const MS_PER_DAY = 24 * MS_PER_HOUR;

const RISK_LEVELS = ["Low", "Moderate", "High", "Critical"];
const RISK_LABELS = { Low: "Baixo", Moderate: "Moderado", High: "Alto", Critical: "Crítico" };
const CATEGORY_LABELS = {
  SolarFlare: "Flare solar",
  CoronalMassEjection: "Ejeção de massa coronal",
  GeomagneticStorm: "Tempestade geomagnética",
  CompositeSpaceWeather: "Condição composta",
  NearEarthObject: "Asteroide próximo",
};
const ROLES = { operator: "operator", viewer: "viewer" };
const AUTH0_ROLES_CLAIM_SUFFIX = "/roles";
const HUB_GROUPS = { allTelemetry: "all-telemetry", criticalAlerts: "critical-alerts" };

const riskLabel = (level) => RISK_LABELS[level] ?? level;
const categoryLabel = (category) => CATEGORY_LABELS[category] ?? category;
const severityIndex = (level) => Math.max(0, RISK_LEVELS.indexOf(level));

const state = {
  condition: null,
  counts: { openAlerts: 0, openCriticalAlerts: 0, solarEventsLast7Days: 0, hazardousNeosUpcoming: 0 },
  solar: new Map(),
  neos: new Map(),
  alerts: [],
  checkpoints: [],
  highlightedNeoId: null,
};

const byId = (id) => document.getElementById(id);

const HTML_ESCAPES = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
const escapeHtml = (text) => String(text ?? "").replace(/[&<>"']/g, (character) => HTML_ESCAPES[character]);

const formatUtc = (iso) => (iso ? new Date(iso).toISOString().replace("T", " ").slice(0, 16) + "Z" : "—");

const formatElapsed = (iso) => {
  if (!iso) return "—";
  const seconds = Math.round((Date.now() - new Date(iso)) / 1000);
  if (seconds < 60) return `${seconds}s`;
  if (seconds < 3600) return `${Math.round(seconds / 60)}min`;
  if (seconds < 86400) return `${(seconds / 3600).toFixed(1)}h`;
  return `${(seconds / 86400).toFixed(1)}d`;
};

const formatCountdown = (iso) => {
  const hours = (new Date(iso) - Date.now()) / MS_PER_HOUR;
  const prefix = hours >= 0 ? "T-" : "T+";
  if (Math.abs(hours) < 48) return `${prefix}${Math.abs(hours).toFixed(1)}h`;
  return `${prefix}${Math.abs(hours / 24).toFixed(1)}d`;
};

const createSvg = (tag, attributes = {}, parent) => {
  const element = document.createElementNS(SVG_NAMESPACE, tag);
  for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
  parent?.appendChild(element);
  return element;
};

const byNewestStart = (first, second) => second.startTimeUtc.localeCompare(first.startTimeUtc);

const auth = { manager: null, user: null };
const accessToken = () => (auth.user && !auth.user.expired ? auth.user.access_token : "");
const authHeaders = () => (accessToken() ? { Authorization: `Bearer ${accessToken()}` } : {});

const tokenRoles = () => {
  try {
    const payloadBase64 = accessToken().split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    const payloadJson = new TextDecoder().decode(Uint8Array.from(atob(payloadBase64), (character) => character.charCodeAt(0)));
    const payload = JSON.parse(payloadJson);
    const auth0Roles = Object.entries(payload)
      .filter(([claim]) => claim.endsWith(AUTH0_ROLES_CLAIM_SUFFIX))
      .flatMap(([, roles]) => roles);
    return [...new Set([...(payload.roles ?? []), ...(payload.realm_access?.roles ?? []), ...auth0Roles])];
  } catch {
    return [];
  }
};

async function initAuth() {
  const clientConfig = await (await fetch(`${API}/client-config`)).json();
  const authConfig = clientConfig.auth ?? {};
  if (!authConfig.authority) {
    renderAuth();
    return;
  }

  const currentPage = location.origin + location.pathname;
  auth.manager = new oidc.UserManager({
    authority: authConfig.authority,
    client_id: authConfig.clientId,
    scope: authConfig.scope,
    redirect_uri: currentPage,
    post_logout_redirect_uri: currentPage,
    response_type: "code",
    ...(authConfig.audience ? { extraQueryParams: { audience: authConfig.audience } } : {}),
    userStore: new oidc.WebStorageStateStore({ store: sessionStorage }),
  });

  const queryString = new URLSearchParams(location.search);
  if (queryString.has("code") && queryString.has("state")) {
    try {
      auth.user = await auth.manager.signinRedirectCallback();
    } catch (error) {
      console.warn("signin callback failed", error);
    }
    history.replaceState({}, "", currentPage);
  }

  auth.user = auth.user ?? (await auth.manager.getUser());
  if (auth.user?.expired) auth.user = null;
  renderAuth();
  if (!auth.user && authConfig.requireAuthForRead) await auth.manager.signinRedirect();
}

function renderAuth() {
  const authButton = byId("auth-btn");
  if (!auth.manager) {
    byId("auth-user").textContent = "login desativado";
    authButton.hidden = true;
    return;
  }

  authButton.hidden = false;
  if (auth.user) {
    const roles = tokenRoles().filter((role) => role === ROLES.operator || role === ROLES.viewer);
    const userName = auth.user.profile?.preferred_username ?? "usuário";
    byId("auth-user").textContent = `${userName}${roles.length ? " · " + roles.join("/") : ""}`;
    authButton.textContent = "SAIR";
  } else {
    byId("auth-user").textContent = "anônimo";
    authButton.textContent = "ENTRAR";
  }
}

byId("auth-btn").addEventListener("click", () => {
  if (!auth.manager) return;
  if (auth.user) auth.manager.signoutRedirect();
  else auth.manager.signinRedirect();
});

async function getJson(url) {
  const response = await fetch(url, { headers: { Accept: "application/json", ...authHeaders() } });
  if (!response.ok) throw new Error(`${response.status} ${url}`);
  return response.json();
}

async function loadSnapshot() {
  const solarFrom = new Date(Date.now() - 30 * MS_PER_DAY).toISOString();
  const neoFrom = new Date(Date.now() - MS_PER_DAY).toISOString();
  const [overview, alerts, solarEvents, neos] = await Promise.all([
    getJson(`${API}/telemetry/overview`),
    getJson(`${API}/alerts?pageSize=100`),
    getJson(`${API}/events/solar?from=${encodeURIComponent(solarFrom)}&pageSize=200`),
    getJson(`${API}/events/neos?from=${encodeURIComponent(neoFrom)}&pageSize=200`),
  ]);
  state.condition = overview.condition;
  state.counts = overview.counts;
  state.checkpoints = overview.ingestion;
  state.solar = new Map(solarEvents.items.map((solarEvent) => [solarEvent.id, solarEvent]));
  state.neos = new Map(neos.items.map((neo) => [neo.id, neo]));
  state.alerts = alerts.items;
  renderAll();
}

function renderAll() {
  renderThreat();
  renderKp();
  renderFlares();
  renderCmes();
  renderNeos();
  renderAlerts();
  renderIngestionStatus();
}

function renderThreat() {
  const condition = state.condition;
  const level = condition?.level ?? "Low";
  byId("threat-panel").dataset.risk = level;
  byId("threat-level").textContent = riskLabel(level);
  [...byId("threat-bar").children].forEach((segment, index) => segment.classList.toggle("on", index <= severityIndex(level)));
  byId("threat-factors").innerHTML = (condition?.factors ?? ["Aguardando primeiro ciclo de ingestão"])
    .map((factor) => `<li class="${factor.startsWith("REGRA") ? "rule" : ""}">${escapeHtml(factor)}</li>`)
    .join("");
  byId("c-open").textContent = state.counts.openAlerts;
  byId("c-crit").textContent = state.counts.openCriticalAlerts;
  byId("c-solar").textContent = state.counts.solarEventsLast7Days;
  byId("c-pha").textContent = state.counts.hazardousNeosUpcoming;
}

function kpToGScale(kp) {
  if (kp >= 9) return 5;
  if (kp >= 8) return 4;
  if (kp >= 7) return 3;
  if (kp >= 6) return 2;
  if (kp >= 5) return 1;
  return 0;
}

function renderKp() {
  const gauge = byId("kp-gauge");
  gauge.innerHTML = "";
  const storms = [...state.solar.values()].filter((solarEvent) => solarEvent.kind === "GST").sort(byNewestStart);
  const latestStorm = storms[0];
  const kp = latestStorm?.maxKp ?? 0;

  const centerX = 110, centerY = 112, radius = 90;
  const pointOnArc = (kpValue, arcRadius = radius) => {
    const angle = Math.PI * (1 - kpValue / 9);
    return [centerX + arcRadius * Math.cos(angle), centerY - arcRadius * Math.sin(angle)];
  };
  const drawArc = (fromKp, toKp, color, strokeWidth) => {
    const [startX, startY] = pointOnArc(fromKp), [endX, endY] = pointOnArc(toKp);
    createSvg("path", {
      d: `M${startX} ${startY} A${radius} ${radius} 0 0 1 ${endX} ${endY}`,
      stroke: color, "stroke-width": strokeWidth, fill: "none",
    }, gauge);
  };

  drawArc(0, 9, "rgba(255,255,255,.07)", 14);
  const severityBands = [[0, 5, "var(--low)"], [5, 6, "var(--moderate)"], [6, 8, "var(--high)"], [8, 9, "var(--critical)"]];
  severityBands.forEach(([fromKp, toKp, color]) => drawArc(fromKp, toKp, color, 3));
  if (kp > 0) drawArc(0, Math.min(kp, 9), "var(--cyan)", 14);

  for (let tick = 0; tick <= 9; tick++) {
    const [outerX, outerY] = pointOnArc(tick, radius + 9), [innerX, innerY] = pointOnArc(tick, radius + 15);
    createSvg("line", { x1: outerX, y1: outerY, x2: innerX, y2: innerY, stroke: "var(--muted)", "stroke-width": 1 }, gauge);
    const [labelX, labelY] = pointOnArc(tick, radius - 22);
    createSvg("text", { x: labelX, y: labelY + 3, "text-anchor": "middle", "font-size": 9, fill: "var(--muted)", "font-family": "var(--mono)" }, gauge).textContent = tick;
  }

  const [needleX, needleY] = pointOnArc(Math.min(kp, 9), radius - 4);
  createSvg("line", { x1: centerX, y1: centerY, x2: needleX, y2: needleY, stroke: "var(--amber)", "stroke-width": 2, style: "filter:drop-shadow(0 0 4px var(--amber))" }, gauge);
  createSvg("circle", { cx: centerX, cy: centerY, r: 5, fill: "var(--amber)" }, gauge);

  const gScale = kpToGScale(kp);
  createSvg("text", { x: centerX, y: centerY - 30, "text-anchor": "middle", "font-size": 28, fill: "var(--text)", "font-family": "var(--mono)" }, gauge).textContent = kp.toFixed(2);
  createSvg("text", {
    x: centerX, y: centerY - 12, "text-anchor": "middle", "font-size": 10,
    fill: gScale ? "var(--high)" : "var(--muted)", "letter-spacing": ".2em", "font-family": "var(--mono)",
  }, gauge).textContent = gScale ? `TEMPESTADE G${gScale}` : "CALMO";

  byId("kp-meta").textContent = latestStorm
    ? `${latestStorm.externalId} · ${formatElapsed(latestStorm.startTimeUtc)} atrás`
    : "sem tempestade registrada";
}

const FLARE_BASE_FLUX = { A: 1e-8, B: 1e-7, C: 1e-6, M: 1e-5, X: 1e-4 };
const flarePeakFlux = (flareClass) => (FLARE_BASE_FLUX[flareClass[0]] ?? 1e-8) * parseFloat(flareClass.slice(1) || "1");

function renderFlares() {
  const chart = byId("flare-chart");
  chart.innerHTML = "";
  const width = 520, height = 220, padLeft = 34, padBottom = 20, padTop = 8;
  const flares = [...state.solar.values()].filter((solarEvent) => solarEvent.kind === "FLR" && solarEvent.flareClass);
  const now = Date.now();
  const windowStart = Math.min(now - 7 * MS_PER_DAY, ...flares.map((flare) => +new Date(flare.startTimeUtc)));
  const timeToX = (time) => padLeft + ((time - windowStart) / (now - windowStart)) * (width - padLeft - 6);
  const fluxToY = (flux) => {
    const logFlux = Math.log10(Math.max(flux, 1e-8));
    return height - padBottom - ((logFlux + 8) / 5) * (height - padBottom - padTop);
  };

  ["A", "B", "C", "M", "X"].forEach((classLetter, index) => {
    const bandBottom = fluxToY(Math.pow(10, -8 + index));
    const bandTop = fluxToY(Math.pow(10, -7 + index));
    const isStrongBand = index >= 3;
    const bandFill = isStrongBand ? `rgba(255,${index === 4 ? 59 : 138},${index === 4 ? 92 : 61},.06)` : "transparent";
    createSvg("rect", { x: padLeft, y: bandTop, width: width - padLeft, height: bandBottom - bandTop, fill: bandFill }, chart);
    createSvg("line", { x1: padLeft, y1: bandBottom, x2: width, y2: bandBottom, stroke: "rgba(77,226,255,.12)", "stroke-dasharray": "2 4" }, chart);
    createSvg("text", {
      x: 8, y: (bandBottom + bandTop) / 2 + 4, fill: isStrongBand ? "var(--amber)" : "var(--muted)", "font-size": 11, "font-family": "var(--mono)",
    }, chart).textContent = classLetter;
  });

  for (let daysAgo = 0; daysAgo <= 7; daysAgo++) {
    const time = now - daysAgo * MS_PER_DAY;
    if (time < windowStart) break;
    createSvg("text", {
      x: timeToX(time), y: height - 4, "text-anchor": "middle", fill: "var(--muted)", "font-size": 9, "font-family": "var(--mono)",
    }, chart).textContent = daysAgo === 0 ? "agora" : `-${daysAgo}d`;
  }

  flares.forEach((flare) => {
    const peakTime = flare.peakTimeUtc ?? flare.startTimeUtc;
    const pointX = timeToX(+new Date(peakTime)), pointY = fluxToY(flarePeakFlux(flare.flareClass));
    const color = `var(--${flare.risk.toLowerCase()})`;
    createSvg("line", { x1: pointX, y1: height - padBottom, x2: pointX, y2: pointY, stroke: color, "stroke-width": 2, opacity: 0.8 }, chart);
    const marker = createSvg("circle", { cx: pointX, cy: pointY, r: 4, fill: color, style: `filter:drop-shadow(0 0 5px ${color})` }, chart);
    createSvg("title", {}, marker).textContent = `${flare.flareClass} · ${formatUtc(peakTime)}`;
  });

  const recentFlares = flares.sort(byNewestStart).slice(0, 12);
  byId("flare-list").innerHTML = recentFlares.length
    ? recentFlares.map((flare) => `
      <li data-risk="${escapeHtml(flare.risk)}">
        <span class="cls">${escapeHtml(flare.flareClass)}</span>
        <span>${escapeHtml(flare.activeRegion ? "AR" + flare.activeRegion : "—")} ${escapeHtml(flare.sourceLocation ?? "")}</span>
        <span class="t">${formatUtc(flare.peakTimeUtc ?? flare.startTimeUtc)}</span>
      </li>`).join("")
    : `<li class="empty">nenhum flare na janela</li>`;
}

const CME_SPEED_BAR_MAX_KMS = 2500;

function renderCmes() {
  const cmes = [...state.solar.values()].filter((solarEvent) => solarEvent.kind === "CME").sort(byNewestStart).slice(0, 12);
  byId("cme-list").innerHTML = cmes.length
    ? cmes.map((cme) => `
      <li class="cme" data-risk="${escapeHtml(cme.risk)}">
        <div class="row"><span>${escapeHtml(cme.externalId)}</span><span class="pill">${escapeHtml(riskLabel(cme.risk))}</span></div>
        <div class="speed"><i style="width:${Math.min(100, ((cme.speedKmS ?? 0) / CME_SPEED_BAR_MAX_KMS) * 100)}%"></i></div>
        <div class="row">
          <span>${cme.speedKmS ? `${Math.round(cme.speedKmS)} km/s` : "vel. n/d"}${cme.predictedKp ? ` · Kp previsto ${cme.predictedKp}` : ""}</span>
          ${cme.isEarthDirected ? `<span class="earth">⊕ TERRA</span>` : `<span class="t">não direcionada</span>`}
        </div>
        ${cme.estimatedShockArrivalUtc ? `
        <div class="row">
          <span class="eta">chegada do choque ${formatUtc(cme.estimatedShockArrivalUtc)}</span>
          <span class="eta">${formatCountdown(cme.estimatedShockArrivalUtc)}</span>
        </div>` : ""}
      </li>`).join("")
    : `<li class="empty">nenhuma CME na janela</li>`;
}

const formatInteger = (value) => Math.round(value).toLocaleString("pt-BR");
const formatDistanceKm = (km) =>
  km >= 1e6 ? `${(km / 1e6).toLocaleString("pt-BR", { maximumFractionDigits: 1 })} mi km` : `${formatInteger(km / 1000)} mil km`;
const formatDiameter = (neo) =>
  neo.estimatedDiameterMaxMeters
    ? `${formatInteger(neo.estimatedDiameterMinMeters ?? neo.estimatedDiameterMaxMeters)}–${formatInteger(neo.estimatedDiameterMaxMeters)} m`
    : "—";

function describeSize(meters) {
  if (!meters) return "";
  if (meters < 25) return "do tamanho de um ônibus ou menor";
  if (meters < 60) return "do tamanho de um prédio";
  if (meters < 150) return "do tamanho de um estádio";
  return "maior que um estádio";
}

function describeApproachTime(iso) {
  const hours = (new Date(iso) - Date.now()) / MS_PER_HOUR;
  if (hours < 0) return `passou há ${Math.abs(hours) < 24 ? Math.round(-hours) + " h" : Math.round(-hours / 24) + " d"}`;
  return hours < 24
    ? `em ${Math.max(1, Math.round(hours))} h`
    : `em ${(hours / 24).toLocaleString("pt-BR", { maximumFractionDigits: 1 })} dias`;
}

const compareToMoon = (lunarDistances) =>
  lunarDistances < 1
    ? `${formatInteger(lunarDistances * 100)}% da distância da Lua`
    : `${lunarDistances.toLocaleString("pt-BR", { maximumFractionDigits: 1 })}× a distância da Lua`;

const neoDisplayName = (neo) => neo.name.replace(/[()]/g, "");

function upcomingNeos() {
  return [...state.neos.values()]
    .filter((neo) => new Date(neo.approachTimeUtc) > Date.now() - MS_PER_DAY)
    .sort((first, second) => first.missDistanceLunar - second.missDistanceLunar);
}

function renderNeos() {
  const chart = byId("neo-chart");
  chart.innerHTML = "";
  const width = 760, padLeft = 70, padRight = 20, axisY = 196, padTop = 24;
  const minLunarDistance = 0.02, maxLunarDistance = 80;
  const distanceToX = (lunarDistances) => {
    const clamped = Math.min(Math.max(lunarDistances, minLunarDistance), maxLunarDistance);
    return padLeft + (Math.log10(clamped / minLunarDistance) / Math.log10(maxLunarDistance / minLunarDistance)) * (width - padLeft - padRight);
  };
  const moonX = distanceToX(1);

  createSvg("rect", { x: padLeft, y: padTop - 8, width: moonX - padLeft, height: axisY - padTop + 8, fill: "rgba(255,181,71,.05)" }, chart);
  const headingStyle = { "text-anchor": "middle", "font-size": 10, "font-family": "var(--mono)", "letter-spacing": ".12em" };
  createSvg("text", { x: (padLeft + moonX) / 2, y: padTop - 12, fill: "var(--amber)", ...headingStyle }, chart).textContent = "MAIS PERTO QUE A LUA";
  createSvg("text", { x: (moonX + width - padRight) / 2, y: padTop - 12, fill: "var(--muted)", ...headingStyle }, chart).textContent = "MAIS LONGE QUE A LUA";

  createSvg("circle", { cx: 30, cy: axisY - 70, r: 16, fill: "#1f6fff", style: "filter:drop-shadow(0 0 10px #4de2ff)" }, chart);
  createSvg("path", { d: "M18 118 q8 -6 14 0 t12 2", stroke: "#5dffa0", "stroke-width": 3, fill: "none", opacity: 0.7 }, chart);
  createSvg("text", { x: 30, y: axisY - 42, "text-anchor": "middle", fill: "var(--text)", "font-size": 11, "font-family": "var(--mono)" }, chart).textContent = "TERRA";

  createSvg("line", { x1: padLeft, y1: axisY, x2: width - padRight, y2: axisY, stroke: "rgba(77,226,255,.35)" }, chart);
  const referenceMarks = [
    { lunarDistances: 0.094, label: "satélites GPS/TV", distanceLabel: "36 mil km", color: "var(--muted)" },
    { lunarDistances: 1, label: "LUA", distanceLabel: "384 mil km", color: "var(--amber)" },
    { lunarDistances: 10, label: "10× Lua", distanceLabel: "3,8 mi km", color: "var(--muted)" },
    { lunarDistances: 50, label: "50× Lua", distanceLabel: "19 mi km", color: "var(--muted)" },
  ];
  for (const mark of referenceMarks) {
    const markX = distanceToX(mark.lunarDistances);
    const isMoon = mark.lunarDistances === 1;
    createSvg("line", {
      x1: markX, y1: padTop - 4, x2: markX, y2: axisY + 4, stroke: mark.color,
      "stroke-width": isMoon ? 1.5 : 1, "stroke-dasharray": isMoon ? "none" : "3 4", opacity: isMoon ? 0.9 : 0.5,
    }, chart);
    createSvg("text", { x: markX, y: axisY + 17, "text-anchor": "middle", fill: mark.color, "font-size": 10, "font-family": "var(--mono)" }, chart).textContent = mark.label;
    createSvg("text", { x: markX, y: axisY + 30, "text-anchor": "middle", fill: "var(--muted)", "font-size": 9, "font-family": "var(--mono)" }, chart).textContent = mark.distanceLabel;
  }
  createSvg("circle", { cx: moonX, cy: padTop + 6, r: 6, fill: "#d9d4c7", opacity: 0.9 }, chart);

  const neos = upcomingNeos();
  if (!neos.length) {
    createSvg("text", {
      x: width / 2, y: axisY / 2 + 10, "text-anchor": "middle", fill: "var(--muted)", "font-size": 12, "font-family": "var(--mono)",
    }, chart).textContent = "nenhuma aproximação nos próximos dias";
    renderNeoTable(neos);
    return;
  }

  const laneY = [axisY - 22, axisY - 52, axisY - 82, axisY - 112, axisY - 142];
  const laneRightEdge = laneY.map(() => -Infinity);
  const tooltip = byId("neo-tip");

  neos.forEach((neo) => {
    const dotX = distanceToX(neo.missDistanceLunar);
    const dotRadius = 3 + Math.min(7, Math.log10(1 + (neo.estimatedDiameterMaxMeters ?? 10)) * 2);
    const hasLabel = severityIndex(neo.risk) >= 1 || neo.missDistanceLunar < 1;

    let lane = laneRightEdge.findIndex((rightEdge) => dotX - dotRadius - 4 > rightEdge);
    if (lane < 0) lane = laneRightEdge.indexOf(Math.min(...laneRightEdge));
    laneRightEdge[lane] = dotX + dotRadius + (hasLabel ? 10 + neoDisplayName(neo).length * 6.4 : 4);
    const dotY = laneY[lane];

    const dot = createSvg("g", { class: `neo-dot ${state.highlightedNeoId === neo.id ? "hl" : ""}`, "data-risk": neo.risk, tabindex: 0 }, chart);
    createSvg("line", { x1: dotX, y1: dotY + dotRadius, x2: dotX, y2: axisY, stroke: "var(--sev)", opacity: 0.25 }, dot);
    if (severityIndex(neo.risk) >= 2) createSvg("circle", { class: "halo", cx: dotX, cy: dotY, r: dotRadius }, dot);
    if (neo.isPotentiallyHazardous) createSvg("circle", { class: "pha", cx: dotX, cy: dotY, r: dotRadius + 4 }, dot);
    createSvg("circle", { class: "core", cx: dotX, cy: dotY, r: dotRadius }, dot);
    if (hasLabel) createSvg("text", { x: dotX + dotRadius + 6, y: dotY + 3 }, dot).textContent = neoDisplayName(neo);

    const showTooltip = (pointerEvent) => {
      state.highlightedNeoId = neo.id;
      renderNeoTable(neos);
      tooltip.dataset.risk = neo.risk;
      tooltip.innerHTML = neoTooltipHtml(neo);
      const panelBox = chart.closest(".panel").getBoundingClientRect();
      const left = (pointerEvent.clientX ?? panelBox.left + 40) - panelBox.left + 14;
      const top = (pointerEvent.clientY ?? panelBox.top + 80) - panelBox.top + 14;
      tooltip.style.left = `${Math.min(left, panelBox.width - 330)}px`;
      tooltip.style.top = `${top}px`;
      tooltip.hidden = false;
    };
    const hideTooltip = () => {
      state.highlightedNeoId = null;
      tooltip.hidden = true;
      renderNeoTable(neos);
    };
    dot.addEventListener("mousemove", showTooltip);
    dot.addEventListener("focus", showTooltip);
    dot.addEventListener("mouseleave", hideTooltip);
    dot.addEventListener("blur", hideTooltip);
  });
  renderNeoTable(neos);
}

function neoTooltipHtml(neo) {
  const velocity = neo.relativeVelocityKmS.toLocaleString("pt-BR", { maximumFractionDigits: 1 });
  const sizeDescription = neo.estimatedDiameterMaxMeters ? "· " + escapeHtml(describeSize(neo.estimatedDiameterMaxMeters)) : "";
  const hazardNote = neo.isPotentiallyHazardous
    ? "Classificado pela NASA como <b>potencialmente perigoso</b> (órbita e tamanho, não risco de impacto agora)<br>"
    : "";
  return `<b>${escapeHtml(neo.name)}</b><br>
    Passa a <b>${escapeHtml(formatDistanceKm(neo.missDistanceKm))}</b> da Terra (${escapeHtml(compareToMoon(neo.missDistanceLunar))})<br>
    Quando: ${escapeHtml(describeApproachTime(neo.approachTimeUtc))} · ${escapeHtml(formatUtc(neo.approachTimeUtc))}<br>
    Velocidade: ${escapeHtml(velocity)} km/s (${escapeHtml(formatInteger(neo.relativeVelocityKmS * 3600))} km/h)<br>
    Tamanho estimado: ${escapeHtml(formatDiameter(neo))} ${sizeDescription}<br>
    ${hazardNote}
    Risco no painel: <b>${escapeHtml(riskLabel(neo.risk))}</b>`;
}

function renderNeoTable(neos) {
  const rows = [...neos]
    .sort((first, second) => severityIndex(second.risk) - severityIndex(first.risk) || first.missDistanceLunar - second.missDistanceLunar)
    .slice(0, 12);
  byId("neo-rows").innerHTML = rows.length
    ? rows.map((neo) => `
      <tr class="${neo.isPotentiallyHazardous ? "pha" : ""} ${state.highlightedNeoId === neo.id ? "hl" : ""}" data-risk="${escapeHtml(neo.risk)}">
        <td>${neo.nasaJplUrl ? `<a href="${escapeHtml(neo.nasaJplUrl)}" target="_blank" rel="noopener">${escapeHtml(neo.name)}</a>` : escapeHtml(neo.name)}</td>
        <td>${escapeHtml(formatDistanceKm(neo.missDistanceKm))}</td>
        <td class="${neo.missDistanceLunar < 1 ? "closer" : ""}">${escapeHtml(compareToMoon(neo.missDistanceLunar))}</td>
        <td>${escapeHtml(formatInteger(neo.relativeVelocityKmS * 3600))} km/h</td>
        <td>${escapeHtml(formatDiameter(neo))}</td>
        <td>${escapeHtml(describeApproachTime(neo.approachTimeUtc))}</td>
        <td><span class="pill">${escapeHtml(riskLabel(neo.risk))}</span></td>
      </tr>`).join("")
    : `<tr><td colspan="7" class="empty">sem aproximações na janela</td></tr>`;
}

function renderAlertItem(alert, { highlight = false } = {}) {
  const acknowledgement = alert.acknowledgedAtUtc
    ? `<span>RECONHECIDO · ${escapeHtml(alert.acknowledgedBy)}</span>`
    : `<button type="button" data-ack="${escapeHtml(alert.id)}">RECONHECER</button>`;
  return `
    <li class="alert ${alert.acknowledgedAtUtc ? "acked" : ""} ${highlight ? "new" : ""}" data-risk="${escapeHtml(alert.level)}" data-id="${escapeHtml(alert.id)}">
      <div class="foot" style="margin:0"><span class="pill">${escapeHtml(riskLabel(alert.level))}</span><span>${escapeHtml(categoryLabel(alert.category))}</span></div>
      <div class="title">${escapeHtml(alert.title)}</div>
      <div class="msg">${escapeHtml(alert.message)}</div>
      <div class="foot">
        <span>${formatUtc(alert.raisedAtUtc)}</span>
        ${acknowledgement}
      </div>
    </li>`;
}

function renderAlerts(newAlertId) {
  byId("alert-feed").innerHTML = state.alerts.length
    ? state.alerts.slice(0, 60).map((alert) => renderAlertItem(alert, { highlight: alert.id === newAlertId })).join("")
    : `<li class="empty">nenhum alerta emitido</li>`;
}

function renderIngestionStatus() {
  byId("ckpt-rows").innerHTML = state.checkpoints.map((checkpoint) => `
    <tr>
      <td>${escapeHtml(checkpoint.source)}</td>
      <td class="${checkpoint.consecutiveFailures ? "bad" : "ok"}">${checkpoint.consecutiveFailures ? `FALHA ×${checkpoint.consecutiveFailures}` : "OK"}</td>
      <td title="${escapeHtml(checkpoint.lastError ?? "")}">${formatElapsed(checkpoint.lastSuccessAtUtc)}</td>
      <td>${checkpoint.itemsLastRun} itens</td>
    </tr>`).join("") || `<tr><td class="empty">aguardando primeiro ciclo</td></tr>`;
}

const MAX_ACTIVITY_LOG_ENTRIES = 40;

function appendActivityLog(trustedHtml) {
  const entry = document.createElement("li");
  entry.innerHTML = `<b>${new Date().toISOString().slice(11, 19)}Z</b> ${trustedHtml}`;
  const activityLog = byId("delta-log");
  activityLog.prepend(entry);
  while (activityLog.children.length > MAX_ACTIVITY_LOG_ENTRIES) activityLog.lastChild.remove();
}

function showToast(alert) {
  const toast = document.createElement("div");
  toast.className = "toast";
  toast.dataset.risk = alert.level;
  toast.innerHTML = `<div class="k">${escapeHtml(riskLabel(alert.level).toUpperCase())} · ${escapeHtml(categoryLabel(alert.category))}</div><div>${escapeHtml(alert.title)}</div>`;
  byId("toasts").appendChild(toast);
  setTimeout(() => toast.remove(), alert.level === "Critical" ? 12000 : 6000);
}

const hubConnection = new signalR.HubConnectionBuilder()
  .withUrl(HUB, { accessTokenFactory: () => accessToken(), withCredentials: false })
  .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
  .configureLogging(signalR.LogLevel.Warning)
  .build();

hubConnection.on("OnTelemetryUpdated", (update) => {
  state.condition = update.condition;
  update.solarEvents.forEach((solarEvent) => state.solar.set(solarEvent.id, solarEvent));
  update.nearEarthObjects.forEach((neo) => state.neos.set(neo.id, neo));
  if (update.checkpoints?.length) state.checkpoints = update.checkpoints;
  recomputeCounts();
  byId("last-delta").textContent = new Date().toISOString().slice(11, 19) + "Z";
  appendActivityLog(`${escapeHtml(update.source)}: <b>+${update.created}</b> novos, <b>~${update.revised}</b> revisados · condição ${escapeHtml(riskLabel(update.condition.level))}`);
  renderThreat();
  renderKp();
  renderFlares();
  renderCmes();
  renderNeos();
  renderIngestionStatus();
});

function recomputeCounts() {
  const weekAgo = Date.now() - 7 * MS_PER_DAY;
  state.counts.solarEventsLast7Days = [...state.solar.values()]
    .filter((solarEvent) => +new Date(solarEvent.startTimeUtc) >= weekAgo).length;
  state.counts.hazardousNeosUpcoming = [...state.neos.values()]
    .filter((neo) => neo.isPotentiallyHazardous && +new Date(neo.approachTimeUtc) >= Date.now()).length;
}

hubConnection.on("OnNewAlert", (alert) => {
  if (state.alerts.some((existing) => existing.id === alert.id)) return;
  state.alerts.unshift(alert);
  state.counts.openAlerts++;
  if (alert.level === "Critical") state.counts.openCriticalAlerts++;
  renderAlerts(alert.id);
  renderThreat();
  showToast(alert);
  appendActivityLog(`alerta <b>${escapeHtml(riskLabel(alert.level))}</b>: ${escapeHtml(alert.title)}`);
});

hubConnection.on("OnAlertAcknowledged", (acknowledgement) => {
  const alert = state.alerts.find((existing) => existing.id === acknowledgement.alertId);
  if (!alert || alert.acknowledgedAtUtc) return;
  alert.acknowledgedAtUtc = acknowledgement.acknowledgedAtUtc;
  alert.acknowledgedBy = acknowledgement.acknowledgedBy;
  state.counts.openAlerts = Math.max(0, state.counts.openAlerts - 1);
  if (alert.level === "Critical") state.counts.openCriticalAlerts = Math.max(0, state.counts.openCriticalAlerts - 1);
  renderAlerts();
  renderThreat();
});

function setLinkStatus(connectionState, label) {
  byId("link-status").dataset.state = connectionState;
  byId("link-status").querySelector(".txt").textContent = label;
}

hubConnection.onreconnecting(() => setLinkStatus("connecting", "RECONECTANDO…"));
hubConnection.onreconnected(async () => {
  setLinkStatus("connected", "CONECTADO");
  await loadSnapshot();
  appendActivityLog("conexão restabelecida · dados ressincronizados");
});
hubConnection.onclose(() => setLinkStatus("disconnected", "DESCONECTADO"));

byId("alert-feed").addEventListener("click", async (clickEvent) => {
  const button = clickEvent.target;
  const alertId = button?.dataset?.ack;
  if (!alertId) return;
  button.disabled = true;
  try {
    const response = await fetch(`${API}/alerts/${alertId}/acknowledge`, { method: "POST", headers: authHeaders() });
    if (response.status === 401 || response.status === 403) {
      button.disabled = false;
      showToast({
        level: "High",
        category: "ACESSO",
        title: response.status === 401
          ? "Entre (botão ENTRAR) com um usuário operador para reconhecer alertas."
          : "Seu usuário não tem permissão de operador.",
      });
    } else if (!response.ok) {
      button.disabled = false;
    }
  } catch {
    button.disabled = false;
  }
});

byId("critical-only").addEventListener("change", async (changeEvent) => {
  if (hubConnection.state !== signalR.HubConnectionState.Connected) return;
  if (changeEvent.target.checked) {
    await hubConnection.invoke("Subscribe", HUB_GROUPS.criticalAlerts);
    await hubConnection.invoke("Unsubscribe", HUB_GROUPS.allTelemetry);
    appendActivityLog("recebendo somente alertas críticos");
  } else {
    await hubConnection.invoke("Subscribe", HUB_GROUPS.allTelemetry);
    await hubConnection.invoke("Unsubscribe", HUB_GROUPS.criticalAlerts);
    await loadSnapshot();
    appendActivityLog("recebendo toda a telemetria");
  }
});

setInterval(() => { byId("utc-clock").textContent = new Date().toISOString().slice(11, 19); }, 1000);
setInterval(() => { renderIngestionStatus(); renderCmes(); }, 30000);

(function animateStarfield() {
  const canvas = byId("starfield");
  const context = canvas.getContext("2d");
  let stars = [];
  const resize = () => {
    canvas.width = innerWidth * devicePixelRatio;
    canvas.height = innerHeight * devicePixelRatio;
    stars = Array.from({ length: 220 }, () => ({
      x: Math.random() * canvas.width,
      y: Math.random() * canvas.height,
      radius: Math.random() * 1.2 * devicePixelRatio,
      phase: Math.random() * Math.PI * 2,
    }));
  };
  addEventListener("resize", resize);
  resize();

  const prefersReducedMotion = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const draw = (timestamp) => {
    context.clearRect(0, 0, canvas.width, canvas.height);
    for (const star of stars) {
      context.globalAlpha = 0.35 + 0.35 * Math.sin(star.phase + timestamp / 1400);
      context.fillStyle = "#cfe8f2";
      context.beginPath();
      context.arc(star.x, star.y, star.radius, 0, Math.PI * 2);
      context.fill();
    }
    if (!prefersReducedMotion) requestAnimationFrame(draw);
  };
  requestAnimationFrame(draw);
})();

const STARTUP = { noticeDelayMs: 1500, timeoutMs: 90_000, retryDelayMs: 3000 };
const startup = { startedAt: Date.now(), ready: false, noticeTimer: 0, elapsedTimer: 0, deadlineTimer: 0 };

const wait = (milliseconds) => new Promise((resolve) => setTimeout(resolve, milliseconds));
const isAuthError = (error) => /401|403/.test(error?.message ?? "");
const startupElapsedMs = () => Date.now() - startup.startedAt;

function renderWakeupElapsed() {
  byId("wakeup-elapsed").textContent = `aguardando há ${Math.round(startupElapsedMs() / 1000)} s`;
}

function showWakeupNotice() {
  if (startup.ready) return;
  byId("wakeup").hidden = false;
  renderWakeupElapsed();
  startup.elapsedTimer = setInterval(renderWakeupElapsed, 1000);
}

function hideWakeupNotice() {
  startup.ready = true;
  clearTimeout(startup.noticeTimer);
  clearTimeout(startup.deadlineTimer);
  clearInterval(startup.elapsedTimer);
  byId("wakeup").hidden = true;
}

function showWakeupFailure() {
  if (startup.ready) return;
  clearInterval(startup.elapsedTimer);
  const wakeup = byId("wakeup");
  wakeup.hidden = false;
  wakeup.dataset.state = "failed";
  byId("wakeup-title").textContent = "O SERVIDOR NÃO RESPONDEU";
  byId("wakeup-text").textContent =
    "Já passou mais de um minuto e meio sem resposta. O servidor gratuito pode estar demorando mais que o normal para acordar. Espere alguns instantes e tente novamente.";
  byId("wakeup-elapsed").textContent = "";
  byId("wakeup-retry").hidden = false;
}

byId("wakeup-retry").addEventListener("click", () => location.reload());

async function retryUntilDeadline(task) {
  for (;;) {
    try {
      return await task();
    } catch (error) {
      if (isAuthError(error) || startupElapsedMs() + STARTUP.retryDelayMs >= STARTUP.timeoutMs) throw error;
      await wait(STARTUP.retryDelayMs);
    }
  }
}

async function boot() {
  startup.noticeTimer = setTimeout(showWakeupNotice, STARTUP.noticeDelayMs);
  startup.deadlineTimer = setTimeout(showWakeupFailure, STARTUP.timeoutMs);
  try {
    await retryUntilDeadline(initAuth);
  } catch (error) {
    appendActivityLog(`login indisponível: ${escapeHtml(error.message)}`);
    renderAuth();
  }
  try {
    await retryUntilDeadline(loadSnapshot);
  } catch (error) {
    const loginHint = isAuthError(error) ? " · faça login" : "";
    appendActivityLog(`falha ao carregar os dados iniciais: ${escapeHtml(error.message)}${loginHint}`);
    if (isAuthError(error)) hideWakeupNotice();
  }
  try {
    await retryUntilDeadline(() => hubConnection.start());
    setLinkStatus("connected", "CONECTADO");
    appendActivityLog("conectado em tempo real");
    hideWakeupNotice();
  } catch (error) {
    setLinkStatus("disconnected", "DESCONECTADO");
    appendActivityLog(`falha na conexão em tempo real: ${escapeHtml(error.message)}`);
    showWakeupFailure();
  }
}

boot();
