'use strict';
const $ = (s) => document.querySelector(s);
const state = { mailbox: null, message: null, pool: [] };

async function api(path, opts = {}) {
  const res = await fetch('/api' + path, { headers: { 'Content-Type': 'application/json' }, ...opts });
  if (!res.ok) {
    let msg = res.statusText;
    try { msg = (await res.json()).error || msg; } catch { /* no body */ }
    throw new Error(msg);
  }
  return res.status === 204 ? null : res.json();
}
function el(tag, props = {}, ...kids) {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...kids.filter((k) => k != null));
  return e;
}
function toast(text) {
  const t = $('#toast'); t.textContent = text; t.classList.add('show');
  setTimeout(() => t.classList.remove('show'), 1800);
}
// Scripts stay blocked (the iframe is also sandboxed); remote images, stylesheets and fonts load like in a mail client.
const EMAIL_CSP = '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; img-src data: cid: http: https:; style-src \'unsafe-inline\' http: https:; font-src data: http: https:">';
const BASE_STYLE = '<style>body{margin:8px;font-family:system-ui,sans-serif;overflow-wrap:anywhere}pre{white-space:pre-wrap}img{max-width:100%;height:auto}</style>';
const escapeHtml = (t) => t.replace(/[&<>]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c]));
// Put the CSP inside <head> and keep any <!DOCTYPE> first, so the email renders in standards mode.
function safeDoc(html) {
  const head = EMAIL_CSP + BASE_STYLE;
  const doctype = /^\s*<!doctype[^>]*>/i.exec(html);
  const rest = doctype ? html.slice(doctype[0].length) : html;
  const withHead = /<head[^>]*>/i.test(rest) ? rest.replace(/<head[^>]*>/i, (h) => h + head)
    : /<html[^>]*>/i.test(rest) ? rest.replace(/<html[^>]*>/i, (h) => h + '<head>' + head + '</head>')
    : '<head>' + head + '</head><body>' + rest + '</body>';
  return (doctype ? doctype[0] : '<!DOCTYPE html>') + withHead;
}
function closeViewer() { openSeq++; state.message = null; $('#viewer').hidden = true; }
const fmt = (d) => new Date(d).toLocaleString();
const list = (s) => s.split(/[,;\s]+/).map((x) => x.trim()).filter(Boolean);

// ---- themes
$('#theme-select').value = document.documentElement.dataset.theme;
$('#theme-select').addEventListener('change', (e) => {
  document.documentElement.dataset.theme = e.target.value;
  localStorage.setItem('theme', e.target.value);
});

// ---- mailboxes
async function loadMailboxes() {
  const boxes = await api('/mailboxes');
  $('#mailbox-list').replaceChildren(...boxes.map((b) => {
    const li = el('li', { textContent: b.address, className: b.address === state.mailbox ? 'selected' : '' });
    li.dataset.address = b.address;
    if (b.unreadCount) li.append(el('span', { className: 'badge', textContent: b.unreadCount }));
    li.onclick = () => openMailbox(b.address);
    return li;
  }));
}
const ADDRESS_RE = /^[^\s@<>]+@[^\s@<>]+$/;
async function openMailbox(address) {
  const box = address.trim().toLowerCase();
  if (!ADDRESS_RE.test(box)) { toast('Not a valid email address'); return; }
  if (box !== state.mailbox) closeViewer();
  state.mailbox = box;
  $('#mailbox-input').value = state.mailbox;
  $('#current-mailbox').textContent = state.mailbox;
  history.replaceState(null, '', '#' + encodeURIComponent(state.mailbox));
  await loadMessages();
  loadMailboxes();
}
async function loadMessages() {
  const box = state.mailbox;
  if (!box) return;
  const msgs = await api(`/mailboxes/${encodeURIComponent(box)}/messages`); // newest first
  if (box !== state.mailbox) return; // user switched mailbox while this was loading
  $('#message-list').replaceChildren(...msgs.map((m) => {
    const li = el('li', { className: 'msg' + (m.seen ? '' : ' unread') + (state.message?.id === m.id ? ' selected' : '') },
      el('div', { className: 'subj', textContent: m.subject }),
      el('div', { className: 'from', textContent: m.from }),
      el('div', { className: 'date', textContent: fmt(m.receivedAt) }));
    li.dataset.id = m.id;
    li.onclick = () => openMessage(m.id);
    return li;
  }));
  // The open message was deleted (here, in another tab, or by a purge): stop showing it.
  if (state.message && !msgs.some((m) => m.id === state.message.id)) closeViewer();
  if (!msgs.length) $('#message-list').append(el('li', { className: 'muted', textContent: 'No messages yet.' }));
}

// ---- message view
let openSeq = 0;
async function openMessage(id) {
  const seq = ++openSeq;
  let m;
  try { m = await api(`/messages/${id}?mailbox=${encodeURIComponent(state.mailbox)}`); }
  catch (e) { if (seq === openSeq) { closeViewer(); toast(e.message === 'Not Found' ? 'Message was deleted' : e.message); loadMessages(); } return; }
  if (seq !== openSeq) return; // a newer click won
  state.message = m;
  $('#viewer').hidden = false;
  $('#msg-subject').textContent = m.subject;
  $('#msg-from').textContent = m.from;
  $('#msg-to').textContent = m.to.join(', ');
  $('#msg-cc').textContent = m.cc.join(', ') || '—';
  $('#msg-date').textContent = fmt(m.receivedAt);
  $('#raw-link').href = `/api/messages/${m.id}/raw`;
  $('#msg-html').srcdoc = safeDoc(m.htmlBody ?? `<pre>${escapeHtml(m.textBody ?? '')}</pre>`);
  $('#msg-text').textContent = m.textBody ?? '(no text part)';
  const thread = await api(`/threads/${encodeURIComponent(m.threadId)}?mailbox=${encodeURIComponent(state.mailbox)}`);
  if (seq !== openSeq) return;
  $('#thread-count').textContent = thread.length;
  $('#thread-list').replaceChildren(...thread.map((t) => el('li', {},
    el('strong', { textContent: t.subject }), el('div', { className: 'muted', textContent: `${t.from} → ${t.recipients.join(', ')} · ${fmt(t.receivedAt)}` }),
    el('pre', { textContent: t.textBody ?? htmlToText(t.htmlBody ?? '') }))));
  showTab(m.htmlBody ? 'html' : 'text');
  loadMessages(); loadMailboxes();
}
function htmlToText(html) {
  const doc = new DOMParser().parseFromString(html, 'text/html'); // inert: no scripts run, nothing loads
  doc.querySelectorAll('style,script,head').forEach((n) => n.remove());
  return (doc.body?.innerText ?? doc.body?.textContent ?? '').trim();
}
function showTab(tab) {
  document.querySelectorAll('.tab').forEach((b) => b.setAttribute('aria-selected', b.dataset.tab === tab));
  $('#msg-html').hidden = tab !== 'html';
  $('#msg-text').hidden = tab !== 'text';
  $('#thread-list').hidden = tab !== 'thread';
}
document.querySelectorAll('.tab').forEach((b) => (b.onclick = () => showTab(b.dataset.tab)));

$('#delete-btn').onclick = async () => {
  const id = state.message.id;
  closeViewer();
  $(`#message-list li[data-id="${id}"]`)?.remove();
  await api(`/mailboxes/${encodeURIComponent(state.mailbox)}/messages/${id}`, { method: 'DELETE' });
  toast('Deleted');
  loadMessages(); loadMailboxes();
};
$('#purge-all-btn').onclick = async () => {
  if (!confirm('Delete every stored message?')) return;
  closeViewer();
  await api('/mailboxes', { method: 'DELETE' });
  loadMessages(); loadMailboxes();
};

// ---- addresses
$('#open-form').addEventListener('submit', (e) => { e.preventDefault(); openMailbox($('#mailbox-input').value); });
$('#random-btn').onclick = async () => openMailbox((await api('/addresses/random', { method: 'POST' })).address);
$('#copy-btn').onclick = async () => { await navigator.clipboard?.writeText($('#mailbox-input').value); toast('Copied'); };
$('#refresh-btn').onclick = () => { loadMailboxes(); loadMessages(); };
async function loadPool() {
  const p = await api('/addresses/pool?take=1000');
  state.pool = p.addresses; $('#pool-total').textContent = p.total; renderPool();
}
function renderPool() {
  const f = $('#pool-filter').value.toLowerCase();
  $('#pool-list').replaceChildren(...state.pool.filter((a) => a.includes(f)).slice(0, 200)
    .map((a) => { const li = el('li', { textContent: a }); li.onclick = () => openMailbox(a); return li; }));
}
$('#pool-filter').addEventListener('input', renderPool);

// ---- compose
const form = $('#compose-form');
function openCompose(reply) {
  form.reset(); $('#compose-error').textContent = ''; $('#preview').hidden = true;
  form.from.value = localStorage.getItem('lastFrom') || '';
  form.model.value = '{}';
  if (reply) {
    form.replyTo.value = reply.id;
    form.to.value = (reply.from.match(/[^<\s]+@[^>\s]+/) || [''])[0];
    form.from.value = state.mailbox;
    form.subject.value = reply.subject.startsWith('Re:') ? reply.subject : 'Re: ' + reply.subject;
  } else if (state.mailbox) form.to.value = state.mailbox;
  $('#compose').showModal();
}
$('#compose-btn').onclick = () => openCompose();
$('#reply-btn').onclick = () => openCompose(state.message);
$('#cancel-btn').onclick = () => $('#compose').close();
$('#preview-btn').onclick = async () => {
  try {
    const { output } = await api('/templates/render', { method: 'POST', body: JSON.stringify({ template: form.body.value, model: form.model.value }) });
    const pv = $('#preview'); pv.hidden = false;
    pv.srcdoc = safeDoc(form.isHtml.checked ? output : `<pre>${escapeHtml(output)}</pre>`);
    $('#compose-error').textContent = '';
  } catch (e) { $('#compose-error').textContent = e.message; }
};
form.addEventListener('submit', async (e) => {
  e.preventDefault();
  const body = {
    from: form.from.value, to: list(form.to.value), cc: list(form.cc.value), bcc: list(form.bcc.value),
    subject: form.subject.value, body: form.body.value, isHtml: form.isHtml.checked,
    model: form.model.value, replyToMessageId: form.replyTo.value || null,
  };
  try {
    await api('/send', { method: 'POST', body: JSON.stringify(body) });
    localStorage.setItem('lastFrom', body.from);
    $('#compose').close(); toast('Sent');
    loadMailboxes(); loadMessages();
  } catch (err) { $('#compose-error').textContent = err.message; }
});

// ---- polling: one request at a time, backs off while the server is unreachable
let pollDelay = 3000;
async function poll() {
  try {
    await Promise.all([loadMailboxes(), loadMessages()]);
    if (pollDelay !== 3000) toast('Reconnected');
    pollDelay = 3000;
    $('#smtp-info').classList.remove('error');
  } catch {
    pollDelay = Math.min(pollDelay * 2, 30000);
    $('#smtp-info').classList.add('error');
  }
  setTimeout(poll, pollDelay);
}

// Any failed click handler shows its error instead of failing silently.
window.addEventListener('unhandledrejection', (e) => { toast(e.reason?.message || 'Request failed'); e.preventDefault(); });

// ---- boot
(async () => {
  const c = await api('/config');
  $('#smtp-info').textContent = `SMTP ${c.smtpHost}:${c.smtpPort} · domain @${c.domain}`;
  $('#mailbox-input').placeholder = `anything@${c.domain}`;
  await Promise.all([loadMailboxes(), loadPool()]);
  if (location.hash.length > 1) openMailbox(decodeURIComponent(location.hash.slice(1)));
  poll();
})();
window.addEventListener('hashchange', () => {
  const box = decodeURIComponent(location.hash.slice(1));
  if (box && box !== state.mailbox) { closeViewer(); openMailbox(box); }
});

// ---- webhook token settings
function showSettings(s) {
  $('#token-input').value = s.token;
  $('#raw-path').value = s.rawPath;
  $('#sg-path').value = s.sendGridPath;
  $('#token-env-warning').hidden = !s.configuredExternally;
  $('#settings-error').textContent = '';
}
$('#settings-btn').onclick = async () => { showSettings(await api('/settings/inbound')); $('#settings').showModal(); };
$('#settings-close').onclick = () => $('#settings').close();
$('#token-show').onclick = () => {
  const i = $('#token-input'); const hidden = i.type === 'password';
  i.type = hidden ? 'text' : 'password'; $('#token-show').textContent = hidden ? 'Hide' : 'Show';
};
$('#token-copy').onclick = async () => { await navigator.clipboard?.writeText($('#token-input').value); toast('Token copied'); };
$('#token-regenerate').onclick = async () => {
  if (!confirm('Regenerate the token? Existing webhooks stop working until you update them.')) return;
  showSettings(await api('/settings/inbound/regenerate', { method: 'POST' })); toast('Token regenerated');
};
$('#settings-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  try {
    showSettings(await api('/settings/inbound', { method: 'PUT', body: JSON.stringify({ token: $('#token-input').value }) }));
    toast('Token saved');
  } catch (err) { $('#settings-error').textContent = err.message; }
});
