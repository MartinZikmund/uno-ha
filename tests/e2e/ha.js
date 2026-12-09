// Helpers for talking to the dev Home Assistant (credentials from dev/.secrets/ha.json).
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
export const secrets = JSON.parse(readFileSync(join(root, "dev", ".secrets", "ha.json"), "utf8"));
export const url = secrets.url;
export const repoRoot = root;

export async function rest(path, { method = "GET", body, token = secrets.admin.token, headers = {} } = {}) {
  const res = await fetch(`${url}${path}`, {
    method,
    headers: { Authorization: `Bearer ${token}`, ...(body && !(body instanceof Uint8Array) ? { "Content-Type": "application/json" } : {}), ...headers },
    body: body instanceof Uint8Array ? body : body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  return { status: res.status, json: text ? safeJson(text) : null };
}

function safeJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return text;
  }
}

export async function login({ username, password }) {
  const clientId = `${url}/`;
  const flow = await (await fetch(`${url}/auth/login_flow`, {
    method: "POST",
    body: JSON.stringify({ client_id: clientId, handler: ["homeassistant", null], redirect_uri: `${url}/` }),
  })).json();
  const step = await (await fetch(`${url}/auth/login_flow/${flow.flow_id}`, {
    method: "POST",
    body: JSON.stringify({ client_id: clientId, username, password }),
  })).json();
  const tokens = await (await fetch(`${url}/auth/token`, {
    method: "POST",
    body: new URLSearchParams({ grant_type: "authorization_code", code: step.result, client_id: clientId }),
  })).json();
  return { ...tokens, hassUrl: url, clientId, expires: Date.now() + tokens.expires_in * 1000 };
}

export function ws(token = secrets.admin.token) {
  return new Promise((resolve, reject) => {
    const socket = new WebSocket(`${url.replace(/^http/, "ws")}/api/websocket`);
    let id = 1;
    const pending = new Map();
    socket.onerror = reject;
    socket.onmessage = (ev) => {
      const msg = JSON.parse(ev.data);
      if (msg.type === "auth_required") {
        socket.send(JSON.stringify({ type: "auth", access_token: token }));
      } else if (msg.type === "auth_ok") {
        resolve({
          call(m) {
            const myId = id++;
            socket.send(JSON.stringify({ id: myId, ...m }));
            return new Promise((res, rej) => pending.set(myId, { res, rej }));
          },
          close: () => socket.close(),
        });
      } else if (msg.type === "result") {
        const p = pending.get(msg.id);
        pending.delete(msg.id);
        msg.success ? p.res(msg.result) : p.rej(new Error(JSON.stringify(msg.error)));
      }
    };
  });
}

export async function getState(entityId) {
  return (await rest(`/api/states/${entityId}`)).json;
}

export async function reloadUnoHa() {
  const entries = (await rest("/api/config/config_entries/entry?domain=uno_ha")).json;
  await rest(`/api/config/config_entries/entry/${entries[0].entry_id}/reload`, { method: "POST" });
}
