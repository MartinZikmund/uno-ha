import { expect, test } from "@playwright/test";
import { appFrame, expectLabel } from "./app.js";

test.describe("display", () => {
  for (const [app, title, marker] of [
    ["lights-demo", "Lights Demo", "HostSummary"],
    ["house-status", "House Status", "Sensors"],
  ]) {
    test(`${app} shows as a sidebar panel`, async ({ page }) => {
      const requests = [];
      page.on("request", (r) => requests.push(new URL(r.url()).pathname));

      await page.goto(`/uno-${app}`);
      await expect(page.locator("ha-sidebar").getByText(title)).toBeVisible();
      const frame = await appFrame(page, "uno-app-panel");
      await frame.locator(`[xamlautomationid="${marker}"]`).waitFor({ state: "attached" });

      expect(frame.url()).toMatch(new RegExp(`/uno_ha/apps/${app}/$`));
      // Sub-path hosting: no asset may escape to the site root.
      expect(requests.filter((p) => p.startsWith("/_framework") || p.startsWith("/package_"))).toEqual([]);
      await page.waitForTimeout(1500);
      await page.screenshot({ path: `screenshots/panel-${app}.png` });
    });
  }

  test("both apps work as cards on a dashboard", async ({ page }) => {
    await page.goto("/uno-test/uno");
    const lights = await appFrame(page, "uno-app-card", { index: 0 });
    const house = await appFrame(page, "uno-app-card", { index: 1 });

    await expectLabel(lights, "HostSummary", /^Card · Dev Admin \(admin\)/);
    await house.locator('[xamlautomationid="Sensors"]').waitFor({ state: "attached" });
    expect(lights.url()).toMatch(/\/uno_ha\/apps\/lights-demo\/$/);
    expect(house.url()).toMatch(/\/uno_ha\/apps\/house-status\/$/);
    await page.waitForTimeout(1500);
    await page.screenshot({ path: "screenshots/dashboard-cards.png", fullPage: true });
  });

  test("panel shows a menu button on narrow screens", async ({ page }) => {
    await page.setViewportSize({ width: 420, height: 800 });
    await page.goto("/uno-lights-demo");
    await appFrame(page, "uno-app-panel");
    await expect(page.locator("uno-app-panel ha-menu-button")).toBeVisible();
    await page.waitForTimeout(1500);
    await page.screenshot({ path: "screenshots/panel-narrow.png" });
  });

  test("card for a missing app shows an error instead of an iframe", async ({ page }) => {
    await page.goto("/uno-test/uno");
    await page.waitForFunction(() => document.querySelector("home-assistant")?.hass?.connected);
    await page.evaluate(async () => {
      await customElements.whenDefined("uno-app-card");
      const card = document.createElement("uno-app-card");
      card.setConfig({ type: "custom:uno-app-card", app: "not-installed" });
      card.id = "missing-card";
      document.body.appendChild(card);
      card.hass = document.querySelector("home-assistant").hass;
    });
    await expect(page.locator("#missing-card ha-alert")).toContainText('Uno app "not-installed" is not installed');
    await expect(page.locator("#missing-card iframe")).toHaveCount(0);
  });

  test("bundle is served from the sub-path with correct types", async ({ request }) => {
    const index = await request.get("/uno_ha/apps/lights-demo/");
    expect(index.status()).toBe(200);
    const html = await index.text();
    expect(html).not.toMatch(/(src|href)="\/(?!\/)/);
    const manifest = await (await request.get("/uno_ha/apps/lights-demo/uno-ha.json")).json();
    expect(manifest.title).toBe("Lights Demo");
    expect((await request.get("/uno_ha/apps/lights-demo")).url()).toMatch(/\/uno_ha\/apps\/lights-demo\/$/);
  });
});
