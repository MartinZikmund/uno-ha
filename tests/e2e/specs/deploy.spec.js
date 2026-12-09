import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test } from "@playwright/test";
import { repoRoot, rest, secrets, ws } from "../ha.js";

// Builds a zip with Python's zipfile so names like ../evil survive verbatim.
function zip(files) {
  const script = "import io,json,sys,zipfile\nb=io.BytesIO()\nz=zipfile.ZipFile(b,'w')\n[z.writestr(k,v) for k,v in json.loads(sys.argv[1]).items()]\nz.close()\nsys.stdout.buffer.write(b.getvalue())";
  return new Uint8Array(execFileSync("python", ["-c", script, JSON.stringify(files)]));
}

const upload = (app, files, token = secrets.admin.token) =>
  rest(`/api/uno_ha/apps/${app}`, { method: "POST", body: zip(files), token, headers: { "Content-Type": "application/zip" } });

async function panels() {
  const conn = await ws();
  const result = await conn.call({ type: "get_panels" });
  conn.close();
  return result;
}

test.describe("deploy endpoint", () => {
  test.afterAll(async () => {
    await rest("/api/uno_ha/apps/e2e-tmp", { method: "DELETE" });
  });

  test("installs, replaces in place and registers a panel", async ({ request }) => {
    expect((await upload("e2e-tmp", { "index.html": "v1", "old.js": "x", "uno-ha.json": '{"title":"E2E Temp"}' })).status).toBe(200);
    expect((await panels())["uno-e2e-tmp"].title).toBe("E2E Temp");
    expect(await (await request.get("/uno_ha/apps/e2e-tmp/")).text()).toBe("v1");

    expect((await upload("e2e-tmp", { "index.html": "v2", "uno-ha.json": '{"title":"E2E Temp 2"}' })).status).toBe(200);
    expect(await (await request.get("/uno_ha/apps/e2e-tmp/")).text()).toBe("v2");
    expect((await request.get("/uno_ha/apps/e2e-tmp/old.js")).status()).toBe(404);
    expect((await panels())["uno-e2e-tmp"].title).toBe("E2E Temp 2");
  });

  test("rejects non-admin users", async ({ request }) => {
    const res = await upload("lights-demo", { "index.html": "pwned" }, secrets.user.token);
    expect(res.status).toBe(401);
    expect(await (await request.get("/uno_ha/apps/lights-demo/")).text()).not.toBe("pwned");
    expect((await rest("/api/uno_ha/apps/lights-demo", { method: "DELETE", token: secrets.user.token })).status).toBe(401);
  });

  test("rejects zip-slip and keeps the installed app", async ({ request }) => {
    const before = await (await request.get("/uno_ha/apps/lights-demo/")).text();
    for (const evil of ["../../configuration.yaml", "/etc/evil", "sub/../../x"]) {
      const res = await upload("lights-demo", { "index.html": "x", [evil]: "pwned" });
      expect(res.status, evil).toBe(400);
    }
    expect(await (await request.get("/uno_ha/apps/lights-demo/")).text()).toBe(before);
  });

  test("rejects bad app names", async () => {
    expect((await upload("..", { "index.html": "x" })).status).toBeGreaterThanOrEqual(400);
    expect((await upload("Bad_Name", { "index.html": "x" })).status).toBe(400);
  });
});

test.describe("dotnet publish -p:HaDeploy=true", () => {
  test.setTimeout(15 * 60_000);

  test("deploys the sample and it appears", async ({ page, request }) => {
    const project = join(repoRoot, "samples", "HouseStatus");
    execFileSync("dotnet", ["publish", "-c", "Release", "-f", "net10.0-browserwasm", "-nologo", "-v", "m", "-p:HaDeploy=true"], {
      cwd: project,
      env: { ...process.env, UNO_HA_URL: secrets.url, UNO_HA_TOKEN: secrets.admin.token, MSBUILDDISABLENODEREUSE: "1" },
      stdio: "pipe",
    });

    const published = readFileSync(join(project, "bin/Release/net10.0-browserwasm/publish/wwwroot/uno-config.js"), "utf8");
    expect(await (await request.get("/uno_ha/apps/house-status/uno-config.js")).text()).toBe(published);
    expect((await panels())["uno-house-status"].title).toBe("House Status");

    await page.goto("/uno-house-status");
    await expect(page.locator("ha-sidebar").getByText("House Status")).toBeVisible();
  });
});
