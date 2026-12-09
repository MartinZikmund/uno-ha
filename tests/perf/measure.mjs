// Measures what a running (or kept-alive) Uno app costs, client and server side, on the Docker HA.
//   node tests/perf/measure.mjs        (needs dev/.secrets/ha.json and both samples deployed)
// Client: private memory + CPU time summed over the whole Chromium process tree (headed, real GPU).
// Server: HA container CPU from its cgroup counter.
import { execSync } from "node:child_process";
import { createRequire } from "node:module";
import { login, rest, secrets, url } from "../e2e/ha.js";

const require = createRequire(new URL("../e2e/package.json", import.meta.url));
const { chromium } = require("@playwright/test");
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const MB = 1024 * 1024;

function processTree(rootPid) {
  const json = execSync(
    `powershell -NoProfile -Command "Get-CimInstance Win32_Process | Select-Object ProcessId,ParentProcessId,PrivatePageCount,KernelModeTime,UserModeTime | ConvertTo-Json -Compress"`,
    { maxBuffer: 64 * MB }).toString();
  const all = JSON.parse(json);
  const ids = new Set([rootPid]);
  for (let grew = true; grew;) {
    grew = false;
    for (const p of all) if (ids.has(p.ParentProcessId) && !ids.has(p.ProcessId)) { ids.add(p.ProcessId); grew = true; }
  }
  const tree = all.filter((p) => ids.has(p.ProcessId));
  return {
    memMB: tree.reduce((s, p) => s + Number(p.PrivatePageCount), 0) / MB,
    cpuS: tree.reduce((s, p) => s + Number(p.KernelModeTime) + Number(p.UserModeTime), 0) / 1e7,
  };
}

const serverCpuS = () => Number(execSync(`docker exec uno-ha-dev sh -c "grep usage_usec /sys/fs/cgroup/cpu.stat"`).toString().split(/\s+/)[1]) / 1e6;

// Generates state changes via REST (not through the browser), `rate` per second.
// "light": a light LightsDemo shows (its toggle animates); "sensor": an entity LightsDemo does not show.
async function churn(seconds, rate, kind) {
  const end = Date.now() + seconds * 1000;
  let i = 0;
  while (Date.now() < end) {
    if (kind === "light") {
      await rest(`/api/services/light/turn_${i % 2 ? "off" : "on"}`, { method: "POST", body: { entity_id: "light.kitchen_lights" } });
    } else {
      await rest("/api/states/sensor.uno_perf_probe", { method: "POST", body: { state: String(i), attributes: { unit_of_measurement: "W" } } });
    }
    i++;
    await sleep(1000 / rate);
  }
}

async function sample(browserPid, seconds, load) {
  await sleep(3000); // settle
  const c0 = processTree(browserPid), s0 = serverCpuS(), t0 = Date.now();
  if (load) await churn(seconds, 10, load); else await sleep(seconds * 1000);
  const c1 = processTree(browserPid), s1 = serverCpuS(), dt = (Date.now() - t0) / 1000;
  return { memMB: c1.memMB, clientCpuPct: ((c1.cpuS - c0.cpuS) / dt) * 100, serverCpuPct: ((s1 - s0) / dt) * 100 };
}

const marker = `--uno-ha-perf-${process.pid}`;
const browser = await chromium.launch({ headless: false, args: ["--window-size=1300,850", marker] });
const browserPid = Number(execSync(
  `powershell -NoProfile -Command "(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*${marker}*' -and $_.CommandLine -notlike '*--type=*' } | Select-Object -First 1).ProcessId"`).toString().trim());
if (!browserPid) throw new Error("browser process not found");
const tokens = await login(secrets.admin);
const context = await browser.newContext({ viewport: { width: 1280, height: 800 } });
await context.addInitScript((t) => localStorage.setItem("hassTokens", t), JSON.stringify(tokens));
const page = await context.newPage();

async function openPanel() {
  await page.goto(`${url}/uno-lights-demo`);
  const iframe = page.locator("uno-app-panel iframe");
  await iframe.waitFor({ state: "attached" });
  const frame = await (await iframe.elementHandle()).contentFrame();
  await frame.waitForSelector("#uno-canvas", { state: "attached", timeout: 120000 });
  await sleep(4000);
  return frame;
}

const rows = [];
const LOADS = { "": "idle", sensor: "10/s, entity not shown", light: "10/s, shown light (animates)" };
const record = async (name, ...loads) => {
  for (const load of loads) {
    const r = await sample(browserPid, 20, load);
    rows.push({ scenario: name, load: LOADS[load], ...r });
    console.error(name, LOADS[load], JSON.stringify(r));
  }
};

await page.goto(`${url}/history`);
await record("HA page only (no app)", "", "sensor", "light");

const frame = await openPanel();
const wasmMB = await frame.evaluate(() => {
  const rt = globalThis.getDotnetRuntime?.(0);
  return rt?.Module?.HEAPU8 ? rt.Module.HEAPU8.length / 1048576 : null;
});
await record("1 app, visible", "", "sensor", "light");

// A kept-alive app: navigate away through the sidebar; the host parks it and the SDK pauses it.
await page.locator('ha-sidebar a[href="/history"]').click();
await page.waitForURL(/\/history/);
const parked = await page.evaluate(() => {
  const iframe = document.querySelector("#uno-ha-keep-alive iframe");
  return iframe ? iframe.contentWindow.UnoHaBridge.isVisible() === false : false;
});
if (!parked) throw new Error("app was not parked");
await record("1 app, kept alive off screen (paused)", "", "sensor", "light");

// Two more live instances (dashboard with two cards) on top of nothing else.
await page.goto(`${url}/uno-test/uno`);
await page.locator("uno-app-card iframe").nth(1).waitFor({ state: "attached" });
await sleep(8000);
await record("dashboard: 3 app cards visible", "", "sensor", "light");

await browser.close();
await rest("/api/states/sensor.uno_perf_probe", { method: "DELETE" });
const cores = Number(execSync(`powershell -NoProfile -Command "(Get-CimInstance Win32_Processor | Measure-Object NumberOfLogicalProcessors -Sum).Sum"`).toString().trim());
console.log(`logical cores: ${cores}; CPU % is of ONE core; .NET WASM heap of one app: ${wasmMB?.toFixed(0)} MB`);
console.log("| scenario | load | client memory (MB) | client CPU | HA server CPU |\n|---|---|---:|---:|---:|");
for (const r of rows) console.log(`| ${r.scenario} | ${r.load} | ${r.memMB.toFixed(0)} | ${r.clientCpuPct.toFixed(1)} % | ${r.serverCpuPct.toFixed(2)} % |`);
