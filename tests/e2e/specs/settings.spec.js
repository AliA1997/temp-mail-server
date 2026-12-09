// @ts-check
const { test, expect } = require('@playwright/test');
const ORIGINAL = 'e2e-secret-token-0001';
const raw = (to) => `From: a@gmail.com\r\nTo: ${to}\r\nSubject: tok\r\n\r\nx`;

test.afterEach(async ({ request }) => { await request.put('/api/settings/inbound', { data: { token: ORIGINAL } }); });

test('UI shows the webhook token and lets the user set and regenerate it', async ({ page, request }) => {
  await page.goto('/');
  await page.click('#settings-btn');
  await expect(page.locator('#token-input')).toHaveValue(ORIGINAL);
  await expect(page.locator('#token-input')).toHaveAttribute('type', 'password');
  await page.click('#token-show');
  await expect(page.locator('#token-input')).toHaveAttribute('type', 'text');
  await expect(page.locator('#token-env-warning')).toBeVisible(); // e2e sets Inbound__Token
  await expect(page.locator('#sg-path')).toHaveValue(`/api/inbound/sendgrid?token=${ORIGINAL}`);

  // invalid token is rejected with a message
  await page.fill('#token-input', 'short');
  await page.click('#token-save');
  await expect(page.locator('#settings-error')).toContainText('16–200 characters');

  // set a custom token
  const custom = 'my-custom-token-123456';
  await page.fill('#token-input', custom);
  await page.click('#token-save');
  await expect(page.locator('#sg-path')).toHaveValue(`/api/inbound/sendgrid?token=${custom}`);
  const box = 'tok@mail.example.com';
  expect((await request.post(`/api/inbound/raw?token=${ORIGINAL}`, { data: raw(box) })).status()).toBe(401);
  expect((await request.post(`/api/inbound/raw?token=${custom}`, { data: raw(box) })).status()).toBe(200);

  // regenerate
  page.once('dialog', (d) => d.accept());
  await page.click('#token-regenerate');
  await expect(page.locator('#token-input')).not.toHaveValue(custom);
  const fresh = await page.locator('#token-input').inputValue();
  expect(fresh).toMatch(/^[A-Za-z0-9_-]{43}$/);
  expect((await request.post(`/api/inbound/raw?token=${custom}`, { data: raw(box) })).status()).toBe(401);
  expect((await request.post(`/api/inbound/raw?token=${fresh}`, { data: raw(box) })).status()).toBe(200);
});

test('Token settings cannot be read or changed through a tunnel', async ({ request }) => {
  const t = { headers: { 'X-Forwarded-For': '203.0.113.9' } };
  expect((await request.get('/api/settings/inbound', t)).status()).toBe(404);
  expect((await request.put('/api/settings/inbound', { ...t, data: { token: 'attacker-token-123456' } })).status()).toBe(404);
});
