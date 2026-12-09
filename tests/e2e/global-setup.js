import { mkdirSync, writeFileSync } from "node:fs";
import { login, secrets, url, ws } from "./ha.js";

export const DASHBOARD = "uno-test";

export default async function globalSetup() {
  const tokens = await login(secrets.admin);
  mkdirSync(".auth", { recursive: true });
  writeFileSync(".auth/state.json", JSON.stringify({
    cookies: [],
    origins: [{ origin: url, localStorage: [{ name: "hassTokens", value: JSON.stringify(tokens) }] }],
  }));

  const conn = await ws();
  const dashboards = await conn.call({ type: "lovelace/dashboards/list" });
  if (!dashboards.some((d) => d.url_path === DASHBOARD)) {
    await conn.call({ type: "lovelace/dashboards/create", url_path: DASHBOARD, title: "Uno test", icon: "mdi:test-tube", mode: "storage", show_in_sidebar: true, require_admin: false });
  }
  await conn.call({
    type: "lovelace/config/save",
    url_path: DASHBOARD,
    config: {
      views: [{
        title: "Uno",
        path: "uno",
        type: "masonry",
        cards: [
          { type: "custom:uno-app-card", app: "lights-demo", height: "420px" },
          { type: "custom:uno-app-card", app: "house-status", height: "420px" },
          { type: "entities", entities: ["light.bed_light", "light.ceiling_lights", "light.kitchen_lights"] },
          { type: "custom:uno-app-card", app: "lights-demo", height: "300px", lights: ["light.bed_light"] },
        ],
      }],
    },
  });
  conn.close();
}
