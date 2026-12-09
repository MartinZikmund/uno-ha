import { mkdirSync, writeFileSync } from "node:fs";
import { login, secrets, url, ws } from "./ha.js";

export const DASHBOARD = "uno-test";

// Afterglow groups by area; the demo integration creates areas but assigns nothing to them.
const AREA_ENTITIES = {
  living_room: ["light.living_room_rgbww_lights", "light.ceiling_lights", "cover.living_room_window", "climate.hvac", "switch.decorative_lights"],
  kitchen: ["light.kitchen_lights", "cover.kitchen_window", "lock.kitchen_door", "binary_sensor.movement_backyard"],
  bedroom: ["light.bed_light", "cover.bedroom_curtains", "climate.heatpump"],
  office: ["light.office_rgbw_lights", "cover.office_blind", "climate.ecobee"],
  hallway: ["light.entrance_color_white_lights", "cover.hall_window", "lock.front_door", "cover.garage_door"],
};

async function assignAreas(conn) {
  const areas = await conn.call({ type: "config/area_registry/list" });
  for (const [areaId, name] of [["office", "Office"], ["hallway", "Hallway"]]) {
    if (!areas.some((a) => a.area_id === areaId)) {
      await conn.call({ type: "config/area_registry/create", name });
    }
  }
  const registry = new Map((await conn.call({ type: "config/entity_registry/list" })).map((e) => [e.entity_id, e]));
  for (const [areaId, entities] of Object.entries(AREA_ENTITIES)) {
    for (const entity of entities.map((id) => registry.get(id)).filter(Boolean)) {
      // Entities without a name of their own take their device's area.
      if (entity.device_id) {
        await conn.call({ type: "config/device_registry/update", device_id: entity.device_id, area_id: areaId });
      } else {
        await conn.call({ type: "config/entity_registry/update", entity_id: entity.entity_id, area_id: areaId });
      }
    }
  }
}

export default async function globalSetup() {
  const tokens = await login(secrets.admin);
  mkdirSync(".auth", { recursive: true });
  writeFileSync(".auth/state.json", JSON.stringify({
    cookies: [],
    origins: [{ origin: url, localStorage: [{ name: "hassTokens", value: JSON.stringify(tokens) }] }],
  }));

  const conn = await ws();
  await assignAreas(conn);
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
      }, {
        // Own view: masonry orders cards by column in the DOM, so extra cards on "uno" would shift its indexes.
        title: "Afterglow",
        path: "afterglow",
        type: "masonry",
        cards: [
          { type: "custom:uno-app-card", app: "afterglow", height: "460px", area: "Kitchen" },
          { type: "custom:uno-app-card", app: "afterglow", height: "460px", area: "Bedroom", readonly: true },
          { type: "custom:uno-app-card", app: "afterglow", height: "460px", columns: 2 },
        ],
      }],
    },
  });
  conn.close();
}
