// @ts-check
// Regression tests for the code-review fixes.
const { test, expect } = require('@playwright/test');
const net = require('net');
const uid = () => Math.random().toString(36).slice(2, 8);

function smtpSession(script) {
  // Sends raw bytes and collects every reply line.
  return new Promise((resolve, reject) => {
    const sock = net.connect(2626, '127.0.0.1');
    let out = '';
    sock.on('data', (d) => (out += d.toString()));
    sock.on('error', reject);
    sock.on('close', () => resolve(out));
    sock.once('data', () => { sock.write(script); });
    setTimeout(() => sock.end(), 1500);
  });
}

test('SMTP: "\\n.\\n" inside DATA does not end the message (no smuggling)', async ({ request }) => {
  const box = `smug-${uid()}@tempmail.local`;
  const out = await smtpSession(
    `EHLO t\r\nMAIL FROM:<a@x.dev>\r\nRCPT TO:<${box}>\r\nDATA\r\n` +
    `Subject: one\r\n\r\nbody\n.\nMAIL FROM:<evil@x.dev>\r\n.\r\nQUIT\r\n`);
  expect(out).toContain('250 OK queued');
  expect(out).not.toContain('502');
  const list = await (await request.get(`/api/mailboxes/${box}/messages`)).json();
  expect(list).toHaveLength(1);
  const raw = await (await request.get(`/api/messages/${list[0].id}/raw`)).text();
  expect(raw).toContain('body\n.\nMAIL FROM:<evil@x.dev>');
});

test('SMTP: a failed message does not end the session; the next one is stored', async ({ request }) => {
  const box = `pipe-${uid()}@tempmail.local`;
  const out = await smtpSession(
    `EHLO t\r\n${'X'.repeat(3000)}\r\nMAIL FROM:<a@x.dev>\r\nRCPT TO:<${box}>\r\nDATA\r\nSubject: ok\r\n\r\nx\r\n.\r\nQUIT\r\n`);
  expect(out).toContain('500 Line too long');
  expect(out).toContain('250 OK queued');
  expect(await (await request.get(`/api/mailboxes/${box}/messages`)).json()).toHaveLength(1);
});

test('CSRF: another site cannot regenerate the token or purge mail', async ({ request }) => {
  const evil = { headers: { Origin: 'https://evil.example', 'Sec-Fetch-Site': 'cross-site' } };
  expect((await request.post('/api/settings/inbound/regenerate', evil)).status()).toBe(403);
  expect((await request.delete('/api/mailboxes', evil)).status()).toBe(403);
  expect((await request.post('/api/settings/inbound/regenerate', { headers: { Origin: 'https://evil.example' } })).status()).toBe(403);
  await request.put('/api/settings/inbound', { data: { token: 'e2e-secret-token-0001' } });
});

test('Liquid: runaway loop returns 400 quickly', async ({ request }) => {
  const res = await request.post('/api/templates/render', { data: { template: '{% for i in (1..100000000) %}x{% endfor %}' } });
  expect(res.status()).toBe(400);
});

test('SendGrid mock: Handlebars-only content without template data is stored as-is', async ({ request }) => {
  const to = `hb-${uid()}@tempmail.local`;
  const res = await request.post('/v3/mail/send', { data: {
    from: { email: 'a@app.dev' }, personalizations: [{ to: [{ email: to }], substitutions: { '-name-': '{{ x }}' } }],
    subject: 'Hi -name-', content: [{ type: 'text/html', value: '{{#if vip}}VIP{{/if}} {% raw %}' }] } });
  expect(res.status()).toBe(202);
  const [m] = await (await request.get(`/api/mailboxes/${to}/messages`)).json();
  expect(m.subject).toBe('Hi {{ x }}'); // substitution value is data, not template code
});

test('Webhook body over the size limit is rejected with 413', async ({ request }) => {
  const big = 'x'.repeat(26 * 1024 * 1024);
  const res = await request.post('/api/inbound/raw?token=e2e-secret-token-0001', { data: big, headers: { 'Content-Type': 'message/rfc822' } });
  expect(res.status()).toBe(413);
});

test('UI: invalid address shows a message and does not break polling', async ({ page }) => {
  const errors = [];
  page.on('pageerror', (e) => errors.push(e));
  await page.goto('/#not-an-address');
  await expect(page.locator('#toast')).toHaveText('Not a valid email address');
  await expect(page.locator('#current-mailbox')).toHaveText('No mailbox selected');
  await page.waitForTimeout(3500);
  expect(errors).toEqual([]);
});

test('UI: email HTML gets a CSP that blocks remote images', async ({ page }) => {
  const box = `csp-${uid()}@tempmail.local`;
  await page.request.post('/api/send', { data: { from: 'a@app.dev', to: [box], subject: 'img', isHtml: true,
    body: '<img id="px" src="https://tracker.example/p.gif">' } });
  const finished = [], blocked = [];
  page.on('requestfinished', (r) => { if (r.url().includes('tracker.example')) finished.push(r.url()); });
  page.on('requestfailed', (r) => { if (r.url().includes('tracker.example')) blocked.push(r.failure()?.errorText); });
  await page.goto('/#' + encodeURIComponent(box));
  await page.locator('#message-list li').first().click();
  await expect(page.frameLocator('#msg-html').locator('#px')).toBeAttached();
  await expect.poll(() => blocked).toContain('csp'); // Chromium cancels it before any network I/O
  expect(finished).toEqual([]);
});
