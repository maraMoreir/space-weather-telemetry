// Builds the static dashboard for Vercel (or any CDN): copies the API's wwwroot to dist/
// and points <meta name="swt-api-base"> at the API given in SWT_API_BASE (e.g. https://swt-api.onrender.com).
// No secrets here: the dashboard only learns public OIDC settings from GET /api/v1/client-config.
import { cpSync, readFileSync, rmSync, writeFileSync } from "node:fs";

const apiBase = (process.env.SWT_API_BASE ?? "").trim().replace(/\/$/, "");
if (!/^https:\/\/[^\s"<>]+$/.test(apiBase)) {
  console.error("SWT_API_BASE must be the API's https URL, e.g. https://swt-api.onrender.com");
  process.exit(1);
}

rmSync("dist", { recursive: true, force: true });
cpSync("src/SpaceWeather.Api/wwwroot", "dist", { recursive: true });

const index = "dist/index.html";
const html = readFileSync(index, "utf8").replace(
  /<meta name="swt-api-base" content="[^"]*"\s*\/>/,
  `<meta name="swt-api-base" content="${apiBase}" />`);
if (!html.includes(apiBase)) { console.error("swt-api-base meta tag not found"); process.exit(1); }
writeFileSync(index, html);
console.log(`dashboard built in dist/ -> API ${apiBase}`);
