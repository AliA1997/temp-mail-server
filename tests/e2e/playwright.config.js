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
    // Publish to a private folder so a dev server you already have running doesn't lock the build.
    command: 'dotnet publish ../../src/TempMail.Web -c Release -o ../../.e2e-build --nologo -v q && cd ../../.e2e-build && dotnet TempMail.Web.dll',
    url: `http://127.0.0.1:${WEB_PORT}/api/config`,
    timeout: 180_000,
    reuseExistingServer: false,
    env: {
      Urls: `http://127.0.0.1:${WEB_PORT}`,
      TempMail__Database: db,
      Smtp__Port: String(SMTP_PORT),
      Inbound__Token: 'e2e-secret-token-0001',
    },
  },
});
module.exports.SMTP_PORT = SMTP_PORT;
