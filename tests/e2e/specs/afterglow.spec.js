import { expect, test } from "@playwright/test";
import { appFrame, byId, clickSemantic, expectLabel, pixelAt, semanticCenter } from "./app.js";
import { getState, rest } from "../ha.js";

// Masonry orders cards by column in the DOM, so find an Afterglow card by its config (see global-setup.js).
async function cardFrame(page, match) {
  const cards = page.locator("uno-app-card");
  await expect.poll(() => cards.count(), { timeout: 30_000 }).toBeGreaterThanOrEqual(3);
  const count = await cards.count();
  for (let i = 0; i < count; i++) {
    const config = await cards.nth(i).evaluate((el) => el._config);
    if (config?.app === "afterglow" && Object.entries(match).every(([key, value]) => config[key] === value)) {
      await cards.nth(i).scrollIntoViewIfNeeded();
      const iframe = cards.nth(i).locator("iframe");
      await iframe.waitFor({ state: "attached", timeout: 60_000 });
      const frame = await (await iframe.elementHandle()).contentFrame();
      await frame.waitForSelector("#uno-enable-accessibility", { state: "attached", timeout: 90_000 });
      await frame.evaluate(() => document.getElementById("uno-enable-accessibility").click());
      return frame;
    }
  }
  throw new Error(`No afterglow card matching ${JSON.stringify(match)}`);
}

async function cardShot(page, frame, readyId, path) {
  await byId(frame, readyId).waitFor({ state: "attached", timeout: 60_000 });
  const iframe = await frame.frameElement();
  await iframe.scrollIntoViewIfNeeded();
  await page.waitForTimeout(2500);
  await iframe.screenshot({ path });
}

const KITCHEN_CARD = { area: "Kitchen" };
const READONLY_CARD = { readonly: true };
const GRID_CARD = { columns: 2 };

const toggleFor = (frame, entityId) => frame.locator(`[role="switch"][aria-label="${entityId}"]`);

async function setLight(entityId, on) {
  await rest(`/api/services/light/turn_${on ? "on" : "off"}`, { method: "POST", body: { entity_id: entityId } });
  await expect.poll(async () => (await getState(entityId)).state).toBe(on ? "on" : "off");
}

const setTheme = (page, detail) =>
  page.evaluate((d) => document.querySelector("home-assistant").dispatchEvent(
    new CustomEvent("settheme", { detail: d, bubbles: true, composed: true })), detail);

async function openPanel(page) {
  await page.goto("/uno-afterglow");
  const frame = await appFrame(page, "uno-app-panel");
  await byId(frame, "Room_Kitchen").waitFor({ state: "attached", timeout: 60_000 });
  return frame;
}

async function openRoom(page, frame, name) {
  await clickSemantic(page, frame, byId(frame, `Room_${name}`));
  await expectLabel(frame, "DetailTitle", name);
  await page.waitForTimeout(500); // let the drawer finish sliding in
}

// Taps the scrim over a tile (tiles never move, unlike the drawer whose semantic position can lag
// after a theme change). A click right after another one is occasionally dropped; retry.
async function closeRoom(page, frame) {
  for (let attempt = 0; attempt < 3; attempt++) {
    await clickSemantic(page, frame, byId(frame, "Room_Bedroom"));
    try {
      await expect(byId(frame, "RoomDetail")).toHaveCount(0, { timeout: 3000 });
      return;
    } catch {
      // try again
    }
  }
  await expect(byId(frame, "RoomDetail")).toHaveCount(0);
}

// Presses the hold-to-confirm button for `ms` milliseconds.
async function hold(page, frame, automationId, ms) {
  const box = await semanticCenter(frame, byId(frame, automationId));
  await page.mouse.move(box.x + box.w / 2, box.y + box.h / 2);
  await page.mouse.down();
  await page.waitForTimeout(ms);
  await page.mouse.up();
}

test.describe("afterglow", () => {
  test("shows a glowing tile per room and a one-line summary", async ({ page }) => {
    await setLight("light.kitchen_lights", true);
    const frame = await openPanel(page);

    for (const room of ["Living Room", "Kitchen", "Bedroom"]) {
      await expect(byId(frame, `Room_${room}`)).toHaveCount(1);
    }
    await expectLabel(frame, "Summary", /\d+ lights? on/);
    await expectLabel(frame, "ModeBadge", "Live");
  });

  test("a tile follows a light switched in Home Assistant within 2 s", async ({ page }) => {
    await setLight("light.kitchen_lights", false);
    const frame = await openPanel(page);
    await expectLabel(frame, "Room_Kitchen", /^Kitchen, no lights on/);

    await setLight("light.kitchen_lights", true);
    await expect(byId(frame, "Room_Kitchen")).toHaveAttribute("aria-label", /^Kitchen, 1 light on/, { timeout: 2000 });
  });

  test("room detail toggles a light", async ({ page }) => {
    await setLight("light.bed_light", true);
    const frame = await openPanel(page);
    await openRoom(page, frame, "Bedroom");
    await expect(byId(frame, "RoomDetail")).toHaveCount(1);
    const toggle = toggleFor(frame, "light.bed_light");
    await expect(toggle).toHaveAttribute("aria-checked", "true");

    await clickSemantic(page, frame, toggle);

    await expect.poll(async () => (await getState("light.bed_light")).state).toBe("off");
    await expect(toggle).toHaveAttribute("aria-checked", "false");
    await expectLabel(frame, "Room_Bedroom", /^Bedroom, no lights on/);
  });

  test("room off needs a hold and only touches that room", async ({ page }) => {
    await setLight("light.living_room_rgbww_lights", true);
    await setLight("light.ceiling_lights", true);
    await setLight("light.kitchen_lights", true);
    const frame = await openPanel(page);
    await openRoom(page, frame, "Living Room");
    await expectLabel(frame, "RoomOff", "Turn off 2 lights in Living Room");

    await hold(page, frame, "RoomOff", 120);
    await page.waitForTimeout(1500);
    expect((await getState("light.living_room_rgbww_lights")).state).toBe("on");
    expect((await getState("light.ceiling_lights")).state).toBe("on");

    await hold(page, frame, "RoomOff", 1100);
    await expect.poll(async () => (await getState("light.living_room_rgbww_lights")).state).toBe("off");
    await expect.poll(async () => (await getState("light.ceiling_lights")).state).toBe("off");
    expect((await getState("light.kitchen_lights")).state).toBe("on");
    await expect(byId(frame, "RoomOff")).toHaveAttribute("aria-disabled", "true");
    await expectLabel(frame, "Room_Living Room", /^Living Room, no lights on/);
  });

  test("scrubbing the timeline rewinds and Live comes back", async ({ page }) => {
    await setLight("light.kitchen_lights", false);
    await setLight("light.kitchen_lights", true);
    const frame = await openPanel(page);
    await openRoom(page, frame, "Kitchen");
    await expect(byId(frame, "RoomOff")).toHaveAttribute("aria-disabled", "false");

    const ribbon = await semanticCenter(frame, byId(frame, "Timeline"));
    await page.mouse.click(ribbon.x + 6, ribbon.y + ribbon.h / 2);

    await expectLabel(frame, "ModeBadge", /^Rewind · /);
    await expect(byId(frame, "RoomOff")).toHaveAttribute("aria-disabled", "true");
    await expect(toggleFor(frame, "light.kitchen_lights")).toHaveAttribute("aria-disabled", "true");

    await clickSemantic(page, frame, byId(frame, "LiveButton"));
    await expectLabel(frame, "ModeBadge", "Live");
    await expect(byId(frame, "RoomOff")).toHaveAttribute("aria-disabled", "false");
  });

  test("a card for one area opens straight into its room", async ({ page }) => {
    await page.goto("/uno-test/afterglow");
    const frame = await cardFrame(page, KITCHEN_CARD);
    await expectLabel(frame, "DetailTitle", "Kitchen");
    await expect(byId(frame, "RoomDetail")).toHaveCount(1);
    await expect(byId(frame, "Room_Kitchen")).toHaveCount(0);
    await expect(byId(frame, "DetailClose")).toHaveCount(0);
  });

  test("a read-only card disables every control", async ({ page }) => {
    await setLight("light.bed_light", true);
    await page.goto("/uno-test/afterglow");
    const frame = await cardFrame(page, READONLY_CARD);
    await expectLabel(frame, "DetailTitle", "Bedroom");
    const toggle = toggleFor(frame, "light.bed_light");
    await expect(toggle).toHaveAttribute("aria-checked", "true");
    await expect(toggle).toHaveAttribute("aria-disabled", "true");
    await expect(byId(frame, "RoomOff")).toHaveCount(0);
  });

  test("a compact card shows two columns of tiles", async ({ page }) => {
    await page.goto("/uno-test/afterglow");
    const frame = await cardFrame(page, GRID_CARD);
    await byId(frame, "Room_Bedroom").waitFor({ state: "attached", timeout: 60_000 });
    const first = await semanticCenter(frame, byId(frame, "Room_Bedroom"));
    const second = await semanticCenter(frame, byId(frame, "Room_Hallway"));
    expect(Math.abs(first.y - second.y)).toBeLessThan(2);
    expect(second.x).toBeGreaterThan(first.x + first.w - 1);
    expect(first.h).toBeLessThan(110);
  });

  test("follows HA dark mode", async ({ page }) => {
    const frame = await openPanel(page);
    await setTheme(page, { theme: "default", dark: false });
    const summary = await semanticCenter(frame, byId(frame, "DateText"));
    const background = () => pixelAt(page, summary.x + summary.w - 4, summary.y + summary.h / 2);
    expect((await background())[0]).toBeGreaterThan(200);

    try {
      await setTheme(page, { theme: "default", dark: true });
      await expect.poll(async () => (await background())[0], { timeout: 15_000 }).toBeLessThan(40);
    } finally {
      await setTheme(page, { theme: "default", dark: false });
    }
  });

  test("screenshots", async ({ page }) => {
    await setLight("light.living_room_rgbww_lights", true);
    await setLight("light.bed_light", true);
    const frame = await openPanel(page);
    let grid;
    await page.waitForTimeout(1500);
    await page.screenshot({ path: "screenshots/afterglow-panel-light.png" });
    try {
      await setTheme(page, { theme: "default", dark: true });
      await page.waitForTimeout(1500);
      await page.screenshot({ path: "screenshots/afterglow-panel-dark.png" });
      await openRoom(page, frame, "Living Room");
      await page.waitForTimeout(800);
      await page.screenshot({ path: "screenshots/afterglow-panel-detail-dark.png" });
      await closeRoom(page, frame);
      const ribbon = await semanticCenter(frame, byId(frame, "Timeline"));
      await page.mouse.click(ribbon.x + ribbon.w * 0.97, ribbon.y + ribbon.h / 2);
      await expectLabel(frame, "ModeBadge", /^Rewind/);
      await page.waitForTimeout(800);
      await page.screenshot({ path: "screenshots/afterglow-panel-rewind-dark.png" });
      await clickSemantic(page, frame, byId(frame, "LiveButton"));

      await page.goto("/uno-test/afterglow");
      grid = await cardFrame(page, GRID_CARD);
      await cardShot(page, grid, "Room_Kitchen", "screenshots/afterglow-card-grid-dark.png");
      await cardShot(page, await cardFrame(page, KITCHEN_CARD), "DetailTitle", "screenshots/afterglow-card-room-dark.png");
    } finally {
      await setTheme(page, { theme: "default", dark: false });
    }
    await cardShot(page, grid, "Room_Kitchen", "screenshots/afterglow-card-grid-light.png");

    await page.setViewportSize({ width: 420, height: 800 });
    await openPanel(page);
    await page.waitForTimeout(2000);
    await page.screenshot({ path: "screenshots/afterglow-panel-narrow.png" });
  });
});
