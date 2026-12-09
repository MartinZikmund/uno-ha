import { expect, test } from "@playwright/test";

// Needs the LightsDemo Debug build running standalone: UNO_HA_URL/UNO_HA_TOKEN set, then
// `dotnet run -c Debug -f net10.0-browserwasm` in samples/LightsDemo (serves http://localhost:5000).
const devUrl = process.env.UNO_HA_STANDALONE_URL ?? "http://localhost:5000/";

test("standalone Debug build talks to HA over the direct websocket", async ({ page, request }) => {
  const up = await request.get(devUrl).then((r) => r.ok()).catch(() => false);
  test.skip(!up, `standalone app not running at ${devUrl}`);

  await page.goto(devUrl);
  await page.waitForSelector("#uno-enable-accessibility", { state: "attached", timeout: 120_000 });
  await page.waitForFunction(() => globalThis.UnoHaBridge !== undefined);
  // Turn on the semantic DOM only once the page has content (see README test notes).
  await page.waitForTimeout(8000);
  await page.evaluate(() => document.getElementById("uno-enable-accessibility").click());

  await expect(page.locator('[xamlautomationid="HostSummary"]')).toHaveAttribute("aria-label", /^Standalone/);
  await expect(page.locator('[role="switch"][aria-label="light.bed_light"]')).toHaveCount(1); // Docker HA demo entity
  await expect(page.locator('[role="switch"][aria-label="light.living_room"]')).toHaveCount(0); // mock-only entity
  await page.screenshot({ path: "screenshots/standalone-dev.png" });
});
