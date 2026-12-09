import { expect, test } from "@playwright/test";
import { appFrame, byId, clickSemantic, expectLabel, pixelAt, semanticCenter } from "./app.js";
import { getState, rest } from "../ha.js";

async function clickUntilStatus(page, frame, automationId, status) {
  for (let attempt = 0; attempt < 3; attempt++) {
    await clickSemantic(page, frame, byId(frame, automationId));
    try {
      await expect(byId(frame, "Status")).toHaveAttribute("aria-label", status, { timeout: 3000 });
      return;
    } catch {
      // try again
    }
  }
  await expectLabel(frame, "Status", status);
}

const toggleFor = (frame, entityId) => frame.locator(`[role="switch"][aria-label="${entityId}"]`);

async function setLight(entityId, on) {
  await rest(`/api/services/light/turn_${on ? "on" : "off"}`, { method: "POST", body: { entity_id: entityId } });
  await expect.poll(async () => (await getState(entityId)).state).toBe(on ? "on" : "off");
}

test.describe("talk", () => {
  test("reads states and follows live changes made elsewhere", async ({ page }) => {
    await setLight("light.kitchen_lights", true);
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    const toggle = toggleFor(frame, "light.kitchen_lights");
    await expect(toggle).toHaveAttribute("aria-checked", "true");

    await setLight("light.kitchen_lights", false);
    await expect(toggle).toHaveAttribute("aria-checked", "false");

    await setLight("light.kitchen_lights", true);
    await expect(toggle).toHaveAttribute("aria-checked", "true");
  });

  test("calls actions from the app", async ({ page }) => {
    await setLight("light.bed_light", true);
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    const toggle = toggleFor(frame, "light.bed_light");
    await expect(toggle).toHaveAttribute("aria-checked", "true");

    await clickSemantic(page, frame, toggle);

    await expect.poll(async () => (await getState("light.bed_light")).state).toBe("off");
    await expect(toggle).toHaveAttribute("aria-checked", "false");
  });

  test("triggers an automation and runs a script", async ({ page }) => {
    await setLight("light.bed_light", false);
    const ceilingBefore = (await getState("light.ceiling_lights")).state;
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");

    await clickUntilStatus(page, frame, "TriggerAutomation", /Triggered automation\.test_toggle_ceiling_lights/);
    await expect.poll(async () => (await getState("light.ceiling_lights")).state).not.toBe(ceilingBefore);

    // A click right after another one is occasionally dropped by the app; retry until the app reacts.
    await clickUntilStatus(page, frame, "RunScript", /Ran script\.test_bed_light_blue/);
    await expect.poll(async () => (await getState("light.bed_light")).attributes.rgb_color).toEqual([0, 0, 255]);
    await expectLabel(frame, "Status", /Ran script\.test_bed_light_blue/);
  });

  test("subscribes to events and sends raw messages", async ({ page }) => {
    await page.goto("/uno-house-status");
    const frame = await appFrame(page, "uno-app-panel");
    // Raw config/area_registry/list result rendered by the app (demo creates areas).
    await expect(byId(frame, "Areas")).toHaveAttribute("aria-label", /Living Room/);

    await rest("/api/services/light/toggle", { method: "POST", body: { entity_id: "light.ceiling_lights" } });
    await expect.poll(() => frame.evaluate(() => document.getElementById("uno-semantics-root").innerHTML)).toContain("light.toggle");
  });

  test("exposes host context: panel vs card, user, language", async ({ page }) => {
    await page.goto("/uno-lights-demo");
    const panel = await appFrame(page, "uno-app-panel");
    await expectLabel(panel, "HostSummary", "Panel · Dev Admin (admin) · en · light theme");

    await page.goto("/uno-test/uno");
    const card = await appFrame(page, "uno-app-card");
    await expectLabel(card, "HostSummary", "Card · Dev Admin (admin) · en · light theme");
  });

  test("card config limits the lights, and All off only touches those", async ({ page }) => {
    await setLight("light.bed_light", true);
    await setLight("light.kitchen_lights", true);
    await page.goto("/uno-test/uno");
    const frame = await appFrame(page, "uno-app-card", { index: 2 });
    await expect(toggleFor(frame, "light.bed_light")).toHaveCount(1);
    await expect(toggleFor(frame, "light.kitchen_lights")).toHaveCount(0);
    await expect(byId(frame, "TriggerAutomation")).toHaveCount(1); // demo automation exists in the Docker HA
    await expect(byId(frame, "Announce")).toHaveCount(0); // no announce_entity configured

    await clickSemantic(page, frame, byId(frame, "AllOff"));

    await expect.poll(async () => (await getState("light.bed_light")).state).toBe("off");
    expect((await getState("light.kitchen_lights")).state).toBe("on");
  });

  const setTheme = (page, detail) =>
    page.evaluate((d) => document.querySelector("home-assistant").dispatchEvent(
      new CustomEvent("settheme", { detail: d, bubbles: true, composed: true })), detail);

  test("follows HA dark mode live", async ({ page }) => {
    await page.goto("/uno-lights-demo");
    await setTheme(page, { theme: "default", dark: false });
    const frame = await appFrame(page, "uno-app-panel");
    await expectLabel(frame, "HostSummary", /light theme$/);
    const title = await semanticCenter(frame, byId(frame, "HostSummary"));
    const background = () => pixelAt(page, title.x + title.w - 4, title.y + title.h / 2);
    const [lr] = await background();
    expect(lr).toBeGreaterThan(200);

    try {
      await setTheme(page, { theme: "default", dark: true });
      await expectLabel(frame, "HostSummary", /dark theme$/);
      await expect.poll(async () => (await background())[0], { timeout: 15_000 }).toBeLessThan(80);
      await page.waitForTimeout(800);
      await page.screenshot({ path: "screenshots/panel-dark.png" });
    } finally {
      await setTheme(page, { theme: "default", dark: false });
    }
    await expectLabel(frame, "HostSummary", /light theme$/);
  });

  test("maps the HA primary color to the Uno accent live", async ({ page }) => {
    await page.goto("/uno-lights-demo");
    await setTheme(page, { theme: "default", dark: false });
    const frame = await appFrame(page, "uno-app-panel");
    const button = await semanticCenter(frame, byId(frame, "TriggerAutomation"));
    const sample = () => pixelAt(page, button.x + 6, button.y + button.h / 2);
    // HA default primary is light blue
    await expect.poll(async () => { const [r, , b] = await sample(); return `${b > r + 60}`; }, { timeout: 15_000 }).toBe("true");

    try {
      await setTheme(page, { theme: "uno-purple", dark: false });
      await expect.poll(async () => {
        const [r, g, b] = await sample();
        return r > g + 40 && b > g + 40; // #9c27b0 purple
      }, { timeout: 15_000 }).toBe(true);
      await page.waitForTimeout(800);
      await page.screenshot({ path: "screenshots/panel-purple-accent.png" });
    } finally {
      await setTheme(page, { theme: "default", dark: false });
    }
  });
});
