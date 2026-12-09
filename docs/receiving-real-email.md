# Receiving real email (Gmail, Outlook, SendGrid, …)

`@tempmail.local` only works for apps on your own machine that use the local SMTP server.
For a real mail service to deliver to you, three things are needed:

1. **A domain you control**, for example a spare one or a subdomain like `devmail.example.com`. Its
   MX record decides where the internet delivers its mail.
2. **A service that accepts that mail** and passes it on as an HTTPS request (webhook): **Cloudflare Email
   Routing** (free) or **SendGrid Inbound Parse**.
3. **A tunnel** so the webhook can reach `127.0.0.1:9000` without opening ports: `cloudflared` or `ngrok`.

```
Gmail / SendGrid ──SMTP──▶ MX of devmail.example.com (Cloudflare or SendGrid)
                                │ HTTPS POST + token
                                ▼
            https://<tunnel>/api/inbound/...  ──tunnel──▶ 127.0.0.1:9000 (temp-mail-server)
```

Port 25 never opens. Through the tunnel, the internet can reach **only** `/api/inbound/*`, and
only with the token. The UI and every other API return 404 to tunneled requests. A request is local only if
it comes from a loopback IP, with a `localhost`/`127.0.0.1` Host header and no proxy headers such as
`X-Forwarded-For` or `Cf-Connecting-Ip`. Webhook bodies are capped at `Smtp__MaxMessageBytes` (413 above it).

## Step 1: Get your webhook token

On first start, the server generates a random token and saves it in its SQLite database, so webhooks
work right away. Open the UI and click **⚙ Webhooks** to:

- **Show / Copy** the token
- **Save** your own token (16–200 characters: letters, digits, `-` `_` `.` `~`, so it's safe in a URL)
- **Regenerate** it, if it leaked (then update the Cloudflare worker or the SendGrid Parse URL)

The dialog also shows the paths to paste into Cloudflare and SendGrid.

Optional: setting `Inbound__Token` in the environment or `appsettings.json` replaces the stored token at **every startup**
(the dialog warns you when that's the case). Changes made in the UI then last only until the next restart.

To use your real domain for random and pool addresses, set `TempMail__Domain=devmail.example.com` before starting.

## Step 2: Open a tunnel

```bash
cloudflared tunnel --url http://127.0.0.1:9000   # prints https://<random>.trycloudflare.com
# or: ngrok http 9000
```
A quick tunnel gets a new URL every time it starts. For a URL that stays the same, use a
[named Cloudflare tunnel](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/)
on a hostname such as `mailhook.example.com`.

## Step 3a: Cloudflare Email Routing (recommended, free)

1. Add the domain to Cloudflare (its DNS must be on Cloudflare).
2. **Email → Email Routing → Enable**. Cloudflare adds the MX/SPF records.
3. **Email Workers → Create**, then paste [`tools/cloudflare-email-worker.js`](../tools/cloudflare-email-worker.js).
   Set `INBOUND_URL=https://<tunnel>/api/inbound/raw` and the secret `INBOUND_TOKEN`.
4. **Routing rules → Catch-all → Send to Worker** (the worker above).

Send an email from Gmail to `anything@devmail.example.com`. It shows up in the UI within seconds.
If the server or tunnel is down, the worker rejects the email and the sender gets a bounce.

## Step 3b: SendGrid Inbound Parse

1. DNS: `MX devmail.example.com → mx.sendgrid.net` (priority 10).
2. SendGrid → **Settings → Inbound Parse → Add Host & URL**:
   - Domain: `devmail.example.com`
   - URL: `https://<tunnel>/api/inbound/sendgrid?token=<your token>` (SendGrid can't send custom headers, so the token goes in the URL)
   - Tick **POST the raw, full MIME message** (recommended: attachments and threading headers are kept).
     Without it, the server rebuilds the message from SendGrid's parsed fields.

## Sending *with* SendGrid *to* these addresses

| Your app uses… | To catch its mail |
|---|---|
| SendGrid's **Web API** (v3 `/mail/send`), with a real send | Send to `someone@devmail.example.com`. It arrives through step 3a or 3b like any other email. |
| SendGrid's **Web API**, in local dev with no real send | Point the SDK at the built-in mock. Any API key is accepted. See below. |
| SendGrid's **SMTP relay** (`smtp.sendgrid.net`), in local dev | Change the host to `127.0.0.1` and the port to `2525`. Username and password are ignored. |

### SendGrid v3 mock: `POST http://127.0.0.1:9000/v3/mail/send`

It accepts the same JSON as SendGrid: `from`, `reply_to`, `subject`, `content`, `headers`,
`personalizations[].to/cc/bcc/subject/dynamic_template_data/substitutions`.
It creates one message per personalization and returns `202`. When `dynamic_template_data` is present, subjects and
content are rendered as Liquid, so `{{ name }}` placeholders work. Handlebars-only syntax such as `{{#if}}` that Liquid can't parse
is kept as-is. `substitutions` are applied afterwards, as plain text. A `template_id` that points at a
template stored in SendGrid can't be rendered locally, so the message shows the template ID and data instead.
The mock only answers requests made from your own machine.

```js
// Node (@sendgrid/mail)
const sgMail = require('@sendgrid/mail');
const client = require('@sendgrid/client');
client.setApiKey('SG.local-dev');
client.setDefaultRequest('baseUrl', 'http://127.0.0.1:9000');
sgMail.setClient(client);
```
```csharp
// C# (SendGrid NuGet)
var client = new SendGridClient(new SendGridClientOptions { ApiKey = "SG.local-dev", Host = "http://127.0.0.1:9000" });
```
```python
# Python (sendgrid)
sg = SendGridAPIClient(api_key="SG.local-dev", host="http://127.0.0.1:9000")
```

## Webhook reference

| Endpoint | Auth | Body |
|---|---|---|
| `POST /api/inbound/raw` | `Authorization: Bearer <token>` or `?token=` | Raw RFC 5322. Recipients come from `X-Envelope-To` (comma-separated); if it's missing, from the To/Cc headers. |
| `POST /api/inbound/sendgrid` | `?token=` or Bearer | SendGrid Inbound Parse form: `email` (raw mode) or `from,to,cc,subject,text,html`, plus `envelope`. |

## Security notes

- This tool stores mail without checking where it came from: there's no spam filter and no SPF/DKIM checks. Use a domain
  that's only for testing, and don't publish its addresses.
- Keep the token secret. If it leaks, click **⚙ Webhooks → Regenerate** and update the worker or the Parse URL.
  The token settings themselves can't be reached through the tunnel.
- Close the tunnel when you're done. Mail sent while it's closed bounces (Cloudflare) or is retried for a
  while and then dropped (SendGrid).
