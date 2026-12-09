import { expect } from "@playwright/test";

// Waits for a hosted Uno app to boot inside its iframe and turns on Uno's semantic DOM.
export async function appFrame(page, hostSelector, { index = 0 } = {}) {
  const iframe = page.locator(`${hostSelector} iframe`).nth(index);
  await iframe.waitFor({ state: "attached", timeout: 60_000 });
  const frame = await (await iframe.elementHandle()).contentFrame();
  await frame.waitForSelector("#uno-enable-accessibility", { state: "attached", timeout: 90_000 });
  await frame.evaluate(() => document.getElementById("uno-enable-accessibility").click());
  return frame;
}

export const byId = (frame, automationId) => frame.locator(`[xamlautomationid="${automationId}"]`);

export async function expectLabel(frame, automationId, matcher) {
  await expect(byId(frame, automationId)).toHaveAttribute("aria-label", matcher);
}

// Clicks a semantic element by clicking the canvas where Uno drew it.
export async function clickSemantic(page, frame, locator) {
  await locator.waitFor({ state: "attached" });
  const box = await locator.evaluate((el) => {
    const r = el.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  });
  const frameBox = await (await frame.frameElement()).boundingBox();
  await page.mouse.click(frameBox.x + box.x, frameBox.y + box.y);
}

// Reads one pixel of the page (screenshots are the only reliable way to see a WebGL canvas).
export async function pixelAt(page, x, y) {
  const png = await page.screenshot({ clip: { x, y, width: 1, height: 1 } });
  const ctx = page.context();
  const scratch = await ctx.newPage();
  const rgb = await scratch.evaluate(async (b64) => {
    const img = new Image();
    img.src = `data:image/png;base64,${b64}`;
    await img.decode();
    const c = document.createElement("canvas");
    c.width = c.height = 1;
    const g = c.getContext("2d");
    g.drawImage(img, 0, 0);
    return Array.from(g.getImageData(0, 0, 1, 1).data.slice(0, 3));
  }, png.toString("base64"));
  await scratch.close();
  return rgb;
}

export async function semanticCenter(frame, locator) {
  const box = await locator.evaluate((el) => {
    const r = el.getBoundingClientRect();
    return { x: r.left, y: r.top, w: r.width, h: r.height };
  });
  const frameBox = await (await frame.frameElement()).boundingBox();
  return { x: frameBox.x + box.x, y: frameBox.y + box.y, w: box.w, h: box.h };
}
