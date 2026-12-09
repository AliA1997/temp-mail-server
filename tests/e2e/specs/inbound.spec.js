// @ts-check
const { test, expect } = require('@playwright/test');

const uid = () => Math.random().toString(36).slice(2, 8);
const TOKEN = 'e2e-secret-token-0001';

test('Cloudflare-style raw webhook delivers a real Gmail-like message (token required)', async ({ request, page }) => {
  const box = `real-${uid()}@mail.example.com`;
  const raw = [
    'From: Real Person <someone@gmail.com>', `To: ${box}`, 'Cc: other@mail.example.com',
    'Subject: Sent from Gmail', 'Message-ID: <abc123@mail.gmail.com>', 'Content-Type: text/plain', '', 'Hello from the internet',
  ].join('\r\n');

  const denied = await request.post('/api/inbound/raw', { data: raw, headers: { 'Content-Type': 'message/rfc822' } });
  expect(denied.status()).toBe(401);
  const wrong = await request.post('/api/inbound/raw?token=nope', { data: raw });
  expect(wrong.status()).toBe(401);

  const ok = await request.post('/api/inbound/raw', {
    data: raw, headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'message/rfc822', 'X-Envelope-To': box },
  });
  expect(ok.status()).toBe(200);

  await page.goto('/#' + encodeURIComponent(box));
  await page.locator('#message-list li', { hasText: 'Sent from Gmail' }).click();
  await expect(page.locator('#msg-from')).toContainText('someone@gmail.com');
});

test('SendGrid Inbound Parse webhook: raw mode and parsed-fields mode', async ({ request }) => {
  const box = `sg-${uid()}@mail.example.com`;
  const raw = `From: noreply@sendgrid-user.dev\r\nTo: ${box}\r\nSubject: Parse raw\r\n\r\nbody`;
  const r1 = await request.post(`/api/inbound/sendgrid?token=${TOKEN}`, {
    multipart: { email: raw, envelope: JSON.stringify({ to: [box], from: 'noreply@sendgrid-user.dev' }) },
  });
  expect(r1.status()).toBe(200);

  const r2 = await request.post(`/api/inbound/sendgrid?token=${TOKEN}`, {
    multipart: { from: 'App <app@sendgrid-user.dev>', to: box, subject: 'Parse fields', text: 'plain', html: '<b>bold</b>',
      envelope: JSON.stringify({ to: [box] }) },
  });
  expect(r2.status()).toBe(200);

  const list = await (await request.get(`/api/mailboxes/${box}/messages`)).json();
  expect(list.map((m) => m.subject)).toEqual(['Parse fields', 'Parse raw']);
  expect(list[0].from).toContain('app@sendgrid-user.dev');
});

test('SendGrid v3 /mail/send mock: personalizations, cc/bcc, user From, template data', async ({ request }) => {
  const a = `sga-${uid()}@tempmail.local`, b = `sgb-${uid()}@tempmail.local`, hidden = `sgc-${uid()}@tempmail.local`;
  const res = await request.post('/v3/mail/send', {
    headers: { Authorization: 'Bearer SG.anything' },
    data: {
      from: { email: 'billing@mycompany.dev', name: 'Billing' },
      personalizations: [{ to: [{ email: a, name: 'Ada' }], cc: [{ email: b }], bcc: [{ email: hidden }],
        dynamic_template_data: { name: 'Ada', total: 42 } }],
      subject: 'Invoice for {{ name }}',
      content: [{ type: 'text/html', value: '<p>Total: {{ total }}</p>' }],
    },
  });
  expect(res.status()).toBe(202);
  for (const box of [a, b, hidden]) {
    const [m] = await (await request.get(`/api/mailboxes/${box}/messages`)).json();
    expect(m.subject).toBe('Invoice for Ada');
    expect(m.from).toContain('billing@mycompany.dev');
    const full = await (await request.get(`/api/messages/${m.id}`)).json();
    expect(full.htmlBody).toContain('Total: 42');
  }
  const rawSrc = await (await request.get(`/api/messages/${(await (await request.get(`/api/mailboxes/${a}/messages`)).json())[0].id}/raw`)).text();
  expect(rawSrc).not.toContain(hidden);
});

test('Requests through a tunnel (non-localhost Host) only reach inbound endpoints', async ({ request }) => {
  const viaTunnel = { headers: { Host: 'abc.trycloudflare.com' } };
  expect((await request.get('/', viaTunnel)).status()).toBe(404);
  expect((await request.get('/api/mailboxes', viaTunnel)).status()).toBe(404);
  expect((await request.post('/v3/mail/send', { ...viaTunnel, data: {} })).status()).toBe(404);
  expect((await request.post('/api/inbound/raw', { ...viaTunnel, data: 'x' })).status()).toBe(401);
  // Tunnel that rewrites Host to 127.0.0.1 is still detected by its forwarding headers.
  for (const h of ['X-Forwarded-For', 'Cf-Connecting-Ip'])
    expect((await request.get('/api/mailboxes', { headers: { [h]: '203.0.113.9' } })).status()).toBe(404);
});
