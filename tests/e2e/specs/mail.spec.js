// @ts-check
const { test, expect } = require('@playwright/test');
const { sendSmtp } = require('./smtp');

const uid = () => Math.random().toString(36).slice(2, 8);

test.beforeEach(async ({ request }) => { await request.delete('/api/mailboxes'); });

test('SMTP delivery shows in UI sorted by date received (newest first)', async ({ page }) => {
  const box = `inbox-${uid()}@tempmail.local`;
  for (const n of [1, 2, 3]) {
    await sendSmtp({ from: 'app@myproduct.dev', rcpts: [box],
      data: `From: My App <app@myproduct.dev>\nTo: ${box}\nSubject: Notification ${n}\n\nHello ${n}` });
    await new Promise((r) => setTimeout(r, 30));
  }
  await page.goto('/#' + encodeURIComponent(box));
  const subjects = page.locator('#message-list .subj');
  await expect(subjects).toHaveText(['Notification 3', 'Notification 2', 'Notification 1']);

  await page.locator('#message-list li').first().click();
  await expect(page.locator('#msg-from')).toContainText('app@myproduct.dev');
  await expect(page.locator('#message-list li').first()).not.toHaveClass(/unread/);
});

test('Random address button opens a fresh mailbox in the configured domain', async ({ page }) => {
  await page.goto('/');
  await page.click('#random-btn');
  await expect(page.locator('#current-mailbox')).toHaveText(/^[a-z]+\.[a-z]+\.\d{4}@tempmail\.local$/);
});

test('Address pool exposes 1000 unique addresses', async ({ page, request }) => {
  const res = await (await request.get('/api/addresses/pool?take=1000')).json();
  expect(res.total).toBe(1000);
  expect(new Set(res.addresses).size).toBe(1000);
  await page.goto('/');
  await expect(page.locator('#pool-total')).toHaveText('1000');
  await page.locator('#pool summary').click();
  await page.fill('#pool-filter', 'user0042');
  await page.locator('#pool-list li', { hasText: 'user0042@tempmail.local' }).click();
  await expect(page.locator('#current-mailbox')).toHaveText('user0042@tempmail.local');
});

test('Compose renders Liquid, keeps user-supplied From, and delivers to To + Cc', async ({ page }) => {
  const to = `to-${uid()}@tempmail.local`;
  const cc = `cc-${uid()}@tempmail.local`;
  await page.goto('/');
  await page.click('#compose-btn');
  const f = page.locator('#compose-form');
  await f.locator('[name=from]').fill('qa-team@mycompany.dev');
  await f.locator('[name=to]').fill(to);
  await f.locator('[name=cc]').fill(cc);
  await f.locator('[name=subject]').fill('Welcome {{ user.name }}');
  await f.locator('[name=body]').fill('<h1>Hi {{ user.name | upcase }}</h1>{% for i in items %}<li>{{ i }}</li>{% endfor %}');
  await f.locator('[name=model]').fill('{"user":{"name":"Ada"},"items":["one","two"]}');

  await page.click('#preview-btn');
  await expect(page.frameLocator('#preview').locator('h1')).toHaveText('Hi ADA');

  await page.click('#send-btn');
  await expect(page.locator('#compose')).not.toBeVisible();

  for (const box of [to, cc]) {
    await page.goto('/#' + encodeURIComponent(box));
    await page.locator('#message-list li', { hasText: 'Welcome Ada' }).click();
    await expect(page.locator('#msg-from')).toHaveText('qa-team@mycompany.dev');
    await expect(page.locator('#msg-cc')).toContainText(cc);
    await expect(page.frameLocator('#msg-html').locator('li')).toHaveText(['one', 'two']);
  }
});

test('Liquid errors are reported in the compose dialog', async ({ page }) => {
  await page.goto('/');
  await page.click('#compose-btn');
  await page.locator('[name=body]').fill('{% for x in %}');
  await page.click('#preview-btn');
  await expect(page.locator('#compose-error')).toContainText('Liquid parse error');
});

test('Replies form a thread shared by every participant mailbox', async ({ page, request }) => {
  const a = `alice-${uid()}@tempmail.local`;
  const b = `bob-${uid()}@tempmail.local`;
  const root = await (await request.post('/api/send', { data: {
    from: 'support@app.dev', to: [a], cc: [b], subject: 'Ticket #1', body: 'first', isHtml: false } })).json();
  await request.post('/api/send', { data: {
    from: a, to: ['support@app.dev'], cc: [b], subject: 'Re: Ticket #1', body: 'second', isHtml: false, replyToMessageId: root.id } });

  await page.goto('/#' + encodeURIComponent(b));
  await expect(page.locator('#message-list li')).toHaveCount(2);
  await page.locator('#message-list li').first().click();
  await expect(page.locator('#thread-count')).toHaveText('2');
  await page.click('[data-tab=thread]');
  await expect(page.locator('#thread-list > li')).toHaveCount(2);

  // reply from the UI joins the same thread
  await page.click('#reply-btn');
  await expect(page.locator('[name=subject]')).toHaveValue('Re: Ticket #1');
  await page.locator('[name=body]').fill('third');
  await page.click('#send-btn');
  await page.locator('#message-list li').first().click();
  await expect(page.locator('#thread-count')).toHaveText('3');
});

test('Themes switch and persist', async ({ page }) => {
  await page.goto('/');
  for (const theme of ['green-white', 'black-blue', 'default']) {
    await page.selectOption('#theme-select', theme);
    await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
  }
  await page.selectOption('#theme-select', 'black-blue');
  await page.reload();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'black-blue');
  const bg = await page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  expect(bg).toBe('rgb(5, 7, 13)');
});

test('HTML email cannot run scripts (sandboxed iframe)', async ({ page }) => {
  const box = `xss-${uid()}@tempmail.local`;
  await sendSmtp({ from: 'evil@x.dev', rcpts: [box], data:
    `From: evil@x.dev\nTo: ${box}\nSubject: html\nContent-Type: text/html\n\n<p id="p">hi</p><script>parent.document.title='pwned'</script>` });
  await page.goto('/#' + encodeURIComponent(box));
  await page.locator('#message-list li').first().click();
  await expect(page.frameLocator('#msg-html').locator('#p')).toHaveText('hi');
  await expect(page).toHaveTitle('Temp Mail Server');
});

test('Delete removes a message from one mailbox only', async ({ page, request }) => {
  const a = `d1-${uid()}@tempmail.local`, b = `d2-${uid()}@tempmail.local`;
  await request.post('/api/send', { data: { from: 'x@app.dev', to: [a, b], subject: 'bye', body: 'x', isHtml: false } });
  await page.goto('/#' + encodeURIComponent(a));
  await page.locator('#message-list li').first().click();
  await page.click('#delete-btn');
  await expect(page.locator('#message-list')).toContainText('No messages yet.');
  const left = await (await request.get(`/api/mailboxes/${b}/messages`)).json();
  expect(left).toHaveLength(1);
});
