// @ts-check
const { defineConfig } = require('@playwright/test');
const path = require('path');
const os = require('os');

const WEB_PORT = 9100;
const SMTP_PORT = 2626;
const db = path.join(os.tmpdir(), `tempmail-e2e-${Date.now()}.db`);

module.exports = defineConfig({
  testDir: './specs',
  fullyParallel: false,
  workers: 1,
  timeout: 30_000,
  use: { baseURL: `http://127.0.0.1:${WEB_PORT}`, trace: 'retain-on-failure' },
  projects: [{ name: 'chromium', use: { browserName: 'chromium' } }],
  webServer: {
    command: 'dotnet run --project ../../src/TempMail.Web --no-launch-profile',
    url: `http://127.0.0.1:${WEB_PORT}/api/config`,
    timeout: 180_000,
    reuseExistingServer: false,
    env: {
      Urls: `http://127.0.0.1:${WEB_PORT}`,
      TempMail__Database: db,
      Smtp__Port: String(SMTP_PORT),
    },
  },
});
module.exports.SMTP_PORT = SMTP_PORT;
