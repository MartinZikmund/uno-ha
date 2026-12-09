#!/usr/bin/env node
// Starts the throwaway dev Home Assistant and onboards it with random credentials.
// Credentials land in dev/.secrets/ha.json (git-ignored).
//
//   node dev/scripts/onboard.mjs           start + onboard (idempotent)
//   node dev/scripts/onboard.mjs --reset   wipe runtime state first
import { execSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const devDir = join(dirname(fileURLToPath(import.meta.url)), "..");
const configDir = join(devDir, "config");
const secretsFile = join(devDir, ".secrets", "ha.json");
const url = process.env.UNO_HA_DEV_URL ?? "http://localhost:8123";
const clientId = `${url}/`;
const keep = new Set(["configuration.yaml", "automations.yaml", "scripts.yaml", "scenes.yaml"]);

const compose = (args) => execSync(`docker compose -f "${join(devDir, "docker-compose.yml")}" ${args}`, { stdio: "inherit" });

if (process.argv.includes("--reset")) {
  try { compose("down"); } catch { /* not running */ }
  for (const entry of readdirSync(configDir)) {
    if (!keep.has(entry)) {
      rmSync(join(configDir, entry), { recursive: true, force: true });
    }
  }
  rmSync(secretsFile, { force: true });
}

compose("up -d");
await waitForHa();

const onboardingRes = await fetch(`${url}/api/onboarding`);
// The onboarding API disappears (404) once onboarding is complete.
const userStepDone = !onboardingRes.ok || (await onboardingRes.json()).find((s) => s.step === "user")?.done;

if (userStepDone) {
  if (!existsSync(secretsFile)) {
    throw new Error("HA is already onboarded but dev/.secrets/ha.json is missing - rerun with --reset");
  }
  console.log("Already onboarded; credentials in dev/.secrets/ha.json");
  await ensureUnoHaEntry(JSON.parse(readFileSync(secretsFile, "utf8")).admin.token);
  process.exit(0);
}

const admin = { username: "admin", password: randomSecret() };
const user = { username: "viewer", password: randomSecret() };

const { auth_code } = await post("/api/onboarding/users", {
  client_id: clientId, name: "Dev Admin", username: admin.username, password: admin.password, language: "en",
});
const adminAccess = await exchangeCode(auth_code);
await post("/api/onboarding/core_config", {}, adminAccess);
await post("/api/onboarding/analytics", {}, adminAccess);
await post("/api/onboarding/integration", { client_id: clientId, redirect_uri: `${url}/?auth_callback=1` }, adminAccess);

const ws = await connectWs(adminAccess);
admin.token = await ws.call({ type: "auth/long_lived_access_token", client_name: "uno-ha-dev", lifespan: 3650 });

const created = await ws.call({ type: "config/auth/create", name: "Dev Viewer", group_ids: ["system-users"], local_only: false });
await ws.call({ type: "config/auth_provider/homeassistant/create", user_id: created.user.id, username: user.username, password: user.password });
ws.close();

const userWs = await connectWs(await login(user));
user.token = await userWs.call({ type: "auth/long_lived_access_token", client_name: "uno-ha-dev", lifespan: 3650 });
userWs.close();

mkdirSync(dirname(secretsFile), { recursive: true });
writeFileSync(secretsFile, JSON.stringify({ url, admin, user }, null, 2));
console.log("Onboarded; credentials written to dev/.secrets/ha.json");
await ensureUnoHaEntry(admin.token);

async function ensureUnoHaEntry(token) {
  const res = await fetch(`${url}/api/config/config_entries/entry?domain=uno_ha`, { headers: { Authorization: `Bearer ${token}` } });
  const entries = res.ok ? await res.json() : [];
  if (entries.length > 0) {
    return;
  }
  const flow = await post("/api/config/config_entries/flow", { handler: "uno_ha" }, token);
  const result = await post(`/api/config/config_entries/flow/${flow.flow_id}`, {}, token);
  console.log(`uno_ha entry: ${result.type}`);
}

function randomSecret() {
  return randomBytes(18).toString("base64url");
}

async function waitForHa() {
  for (let i = 0; i < 120; i++) {
    try {
      const res = await fetch(`${url}/manifest.json`);
      if (res.ok) {
        return;
      }
    } catch { /* starting */ }
    await new Promise((r) => setTimeout(r, 2000));
  }
  throw new Error("Home Assistant did not come up in time");
}

async function post(path, body, token) {
  const res = await fetch(`${url}${path}`, {
    method: "POST",
    headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: JSON.stringify(body),
  });
  if (!res.ok) {
    throw new Error(`${path} -> ${res.status} ${await res.text()}`);
  }
  return res.json();
}

async function exchangeCode(code) {
  const res = await fetch(`${url}/auth/token`, {
    method: "POST",
    body: new URLSearchParams({ grant_type: "authorization_code", code, client_id: clientId }),
  });
  if (!res.ok) {
    throw new Error(`token exchange -> ${res.status} ${await res.text()}`);
  }
  return (await res.json()).access_token;
}

async function login({ username, password }) {
  const flow = await post("/auth/login_flow", { client_id: clientId, handler: ["homeassistant", null], redirect_uri: `${url}/` });
  const result = await post(`/auth/login_flow/${flow.flow_id}`, { client_id: clientId, username, password });
  return exchangeCode(result.result);
}

function connectWs(accessToken) {
  return new Promise((resolve, reject) => {
    const socket = new WebSocket(`${url.replace(/^http/, "ws")}/api/websocket`);
    let nextId = 1;
    const pending = new Map();
    const api = {
      call(msg) {
        const id = nextId++;
        socket.send(JSON.stringify({ id, ...msg }));
        return new Promise((res, rej) => pending.set(id, { res, rej }));
      },
      close: () => socket.close(),
    };
    socket.onerror = reject;
    socket.onmessage = (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.type === "auth_required") {
        socket.send(JSON.stringify({ type: "auth", access_token: accessToken }));
      } else if (msg.type === "auth_ok") {
        resolve(api);
      } else if (msg.type === "auth_invalid") {
        reject(new Error(msg.message));
      } else if (msg.type === "result") {
        const p = pending.get(msg.id);
        pending.delete(msg.id);
        msg.success ? p.res(msg.result) : p.rej(new Error(JSON.stringify(msg.error)));
      }
    };
  });
}

