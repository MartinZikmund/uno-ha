import { expect, test } from "@playwright/test";
import { appFrame } from "./app.js";
import { getState, rest } from "../ha.js";

const PATHS = { History: "/history", "Lights Demo": "/uno-lights-demo", "House Status": "/uno-house-status" };
const sidebar = (page, title) => page.locator(`ha-sidebar a[href="${PATHS[title]}"]`);

test.use({ actionTimeout: 15_000 });

async function panelFrame(page) {
  const iframe = page.locator("uno-app-panel iframe");
  await iframe.waitFor({ state: "attached" });
  return (await iframe.elementHandle()).contentFrame();
}

async function setLight(entityId, on) {
  await rest(`/api/services/light/turn_${on ? "on" : "off"}`, { method: "POST", body: { entity_id: entityId } });
  await expect.poll(async () => (await getState(entityId)).state).toBe(on ? "on" : "off");
}

test.describe("keep-alive", () => {
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => localStorage.removeItem("unoHaKeepAlive"));
  });

  test("a panel survives navigating away and back without rebooting", async ({ page }) => {
    const boots = [];
    page.on("request", (r) => { if (/\/uno_ha\/apps\/lights-demo\/uno-config\.js/.test(r.url())) boots.push(r.url()); });

    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    await frame.evaluate(() => { window.__unoHaMarker = 42; });
    expect(boots).toHaveLength(1);

    await sidebar(page, "History").click();
    await expect(page).toHaveURL(/\/history/);
    const parkedVisible = await page.evaluate(() => {
      const iframe = document.querySelector("#uno-ha-keep-alive iframe");
      return iframe ? iframe.contentWindow.UnoHaBridge.isVisible() : "missing";
    });
    expect(parkedVisible).toBe(false);

    const started = Date.now();
    await sidebar(page, "Lights Demo").click();
    const back = await panelFrame(page);
    expect(await back.evaluate(() => window.__unoHaMarker)).toBe(42);
    expect(await back.evaluate(() => window.UnoHaBridge.isVisible())).toBe(true);
    expect(Date.now() - started).toBeLessThan(1500);
    expect(boots).toHaveLength(1);
  });

  test("the browser back button keeps it alive too", async ({ page }) => {
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    await frame.evaluate(() => { window.__unoHaMarker = 7; });

    await sidebar(page, "History").click();
    await expect(page).toHaveURL(/\/history/);
    await page.goBack();

    expect(await (await panelFrame(page)).evaluate(() => window.__unoHaMarker)).toBe(7);
  });

  test("changes made while hidden show up on return", async ({ page }) => {
    await setLight("light.kitchen_lights", true);
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    const toggle = frame.locator('[role="switch"][aria-label="light.kitchen_lights"]');
    await expect(toggle).toHaveAttribute("aria-checked", "true");

    await sidebar(page, "History").click();
    await expect(page).toHaveURL(/\/history/);
    await setLight("light.kitchen_lights", false);
    await sidebar(page, "Lights Demo").click();

    const back = await panelFrame(page);
    await expect(back.locator('[role="switch"][aria-label="light.kitchen_lights"]')).toHaveAttribute("aria-checked", "false");
  });

  test("only the most recent app is kept", async ({ page }) => {
    await page.goto("/uno-lights-demo");
    const lights = await appFrame(page, "uno-app-panel");
    await lights.evaluate(() => { window.__unoHaMarker = "lights"; });

    await sidebar(page, "House Status").click();
    const house = await appFrame(page, "uno-app-panel");
    await house.evaluate(() => { window.__unoHaMarker = "house"; });

    await sidebar(page, "History").click();
    await expect(page).toHaveURL(/\/history/);
    await page.waitForTimeout(3500); // parking grace period, then the older app is dropped
    expect(await page.locator("#uno-ha-keep-alive iframe").count()).toBe(1);

    await sidebar(page, "Lights Demo").click();
    const relaunched = await appFrame(page, "uno-app-panel");
    expect(await relaunched.evaluate(() => window.__unoHaMarker)).toBeUndefined();
  });

  test("can be turned off", async ({ page }) => {
    await page.addInitScript(() => localStorage.setItem("unoHaKeepAlive", "0"));
    await page.goto("/uno-lights-demo");
    const frame = await appFrame(page, "uno-app-panel");
    await frame.evaluate(() => { window.__unoHaMarker = 1; });

    await sidebar(page, "History").click();
    await expect(page).toHaveURL(/\/history/);
    await sidebar(page, "Lights Demo").click();

    const again = await appFrame(page, "uno-app-panel");
    expect(await again.evaluate(() => window.__unoHaMarker)).toBeUndefined();
  });

  test("fingerprinted files are cached for good, entry files revalidate", async ({ request }) => {
    const index = await request.get("/uno_ha/apps/lights-demo/");
    expect(index.headers()["cache-control"]).toBe("no-cache");
    const html = await index.text();
    const framework = html.match(/_framework\/dotnet\.native\.[a-z0-9]+\.js/)[0];
    expect((await request.get(`/uno_ha/apps/lights-demo/${framework}`)).headers()["cache-control"]).toBe("public, max-age=31536000, immutable");
  });
});
