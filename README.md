# Temp Mail Server

A local-only email catcher for development. Point your app's SMTP settings at it, and every
email it sends shows up in a web UI. No accounts, no passwords, no relaying: any address
you send to becomes a mailbox.

Based on the idea behind [Inbucket](https://github.com/inbucket/inbucket), rewritten in C# / .NET 10
with SQLite storage, Liquid templates, threads and themes.

| | |
|---|---|
| Web UI | http://127.0.0.1:9000 |
| SMTP | `127.0.0.1:2525`, no auth, no TLS |
| Storage | SQLite file `data/tempmail.db` (next to the app) |
| Mail domain | `@tempmail.local` (any domain is accepted) |

## Quick start

```bash
dotnet run --project src/TempMail.Web
```

Then point your app at it, for example:

```
SMTP_HOST=127.0.0.1  SMTP_PORT=2525  SMTP_USER=  SMTP_PASS=  SMTP_SECURE=false
```

**Receiving real email from Gmail or SendGrid:** see [docs/receiving-real-email.md](docs/receiving-real-email.md)
(your own domain → Cloudflare Email Routing or SendGrid Inbound Parse → HTTPS tunnel → this server).
**SendGrid SDK in local dev:** set its base URL to `http://127.0.0.1:9000`. The built-in `/v3/mail/send` mock catches the mail.

Setup guides for each OS: [Ubuntu](docs/running-ubuntu.md) and [Windows](docs/running-windows.md).

## Features

- **Any address is a mailbox.** Type an address, click **Random** for a fresh one, or pick one of
  **1000 fixed addresses** (`user0001@tempmail.local` … `user1000@tempmail.local`) from the pool.
- **Newest first.** Messages are sorted by the time they were received.
- **Cc and Bcc.** Every recipient gets the same stored copy. Bcc recipients are delivered to but
  never written into the headers.
- **Threads shared between mailboxes.** Replies are grouped by `In-Reply-To` / `References`, and
  everyone in the conversation sees the same thread.
- **Compose with your own From.** The From address is always the one you type. It is never generated.
- **Liquid templates.** The subject and body are rendered as [Liquid](https://shopify.github.io/liquid/)
  using a JSON model. **Preview** shows the result without sending it.
- **Themes:** Default, Green & White, Black & Blue. Your choice is saved in the browser.
- **Safe HTML display.** Email HTML is shown in a sandboxed iframe with a strict Content-Security-Policy.
  Scripts don't run; remote images, stylesheets and fonts load like in a normal mail client (so tracking pixels do too).
- **Local only.** Both servers bind to `127.0.0.1`. A request counts as local only if it comes from a loopback
  address, with a local Host header and no tunnel/proxy headers. Anything else (a tunnel, or your LAN if you bind to
  `0.0.0.0`) can reach only the token-protected `/api/inbound/*` webhooks. Requests from other websites
  in your browser can't change anything (cross-site requests get 403).

## Configuration

Set these in `src/TempMail.Web/appsettings.json` or as environment variables (`__` is the separator):

| Key | Env var | Default |
|---|---|---|
| `Urls` | `Urls` | `http://127.0.0.1:9000` |
| `TempMail:Database` | `TempMail__Database` | `data/tempmail.db` |
| `TempMail:Domain` | `TempMail__Domain` | `tempmail.local` |
| `TempMail:PoolSize` | `TempMail__PoolSize` | `1000` |
| `Smtp:Host` / `Smtp:Port` | `Smtp__Host` / `Smtp__Port` | `127.0.0.1` / `2525` |
| `Inbound:Token` | `Inbound__Token` | unset: a random token is generated, stored in SQLite, and managed in the UI (⚙ Webhooks). If set, it replaces the stored token at each startup. |
| `Smtp:MaxMessageBytes` | `Smtp__MaxMessageBytes` | 25 MB. This also caps webhook request bodies (413 above it). |
| `Smtp:MaxSessions` | `Smtp__MaxSessions` | `100` concurrent SMTP connections (more get `421`) |

## HTTP API

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/config` | Domain and SMTP port |
| POST | `/api/addresses/random` | New random address |
| GET | `/api/addresses/pool?skip=&take=` | The fixed address pool |
| GET | `/api/mailboxes` | Mailboxes with counts |
| GET | `/api/mailboxes/{addr}/messages` | Message summaries, newest first |
| DELETE | `/api/mailboxes/{addr}` | Empty one mailbox |
| DELETE | `/api/mailboxes` | Delete all mail |
| GET | `/api/messages/{id}?mailbox=` | Full message (marks it seen for that mailbox) |
| GET | `/api/messages/{id}/raw` | Raw RFC 5322 source |
| DELETE | `/api/mailboxes/{addr}/messages/{id}` | Remove from one mailbox |
| GET | `/api/threads/{threadId}` | Whole conversation, oldest first |
| POST | `/api/send` | Compose: `{from,to[],cc[],bcc[],subject,body,isHtml,model,replyToMessageId}` |
| POST | `/api/templates/render` | `{template, model}` → `{output}` |
| GET/PUT | `/api/settings/inbound` | Show or set the webhook token (local only) |
| POST | `/api/settings/inbound/regenerate` | New random token (local only) |
| POST | `/v3/mail/send` | SendGrid v3 mock (local only) → 202 |
| POST | `/api/inbound/raw` | Internet webhook: raw MIME (token required) |
| POST | `/api/inbound/sendgrid` | SendGrid Inbound Parse webhook (token required) |

The API is handy for automated tests, for example to check that a signup email arrived:
`GET /api/mailboxes/new-user@tempmail.local/messages`.

## Tests

```bash
dotnet test                       # domain + infrastructure (xUnit)
cd tests/e2e && npm install && npx playwright install chromium && npx playwright test
```

The Playwright suite publishes a Release build to `.e2e-build/` and runs it on ports 9100/2626 with a throwaway
database and the token `e2e-secret-token-0001`. Your own running dev server isn't affected.

## Layout

See [docs/DOMAIN.md](docs/DOMAIN.md) for the domain model.

```
src/TempMail.Domain          entities, value objects, domain services, ports (no dependencies)
src/TempMail.Infrastructure  SQLite repository, SMTP listener, MIME ingestion, Liquid, compose
src/TempMail.Web             ASP.NET Core minimal API + static UI (wwwroot)
tests/TempMail.Tests         xUnit
tests/e2e                    Playwright
tools/                       Cloudflare Email Worker for receiving real email
docs/                        domain model, OS setup guides, receiving real email
```
