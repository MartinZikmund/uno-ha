import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "./specs",
  timeout: 120_000,
  expect: { timeout: 30_000 },
  workers: 1,
  reporter: [["list"]],
  globalSetup: "./global-setup.js",
  use: {
    baseURL: process.env.UNO_HA_DEV_URL ?? "http://localhost:8123",
    storageState: ".auth/state.json",
    viewport: { width: 1280, height: 800 },
  },
});
