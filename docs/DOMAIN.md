# Domain model

The bounded context is **Mail Capture**: receive, store, thread and display development email.
Nothing is ever relayed out.

## Ubiquitous language

| Term | Meaning |
|---|---|
| **Mailbox** | An email address that has received at least one message. Mailboxes are implicit: there is no account and no sign-up. |
| **Message** | One received email, stored once no matter how many people received it. |
| **Delivery** | The link between one mailbox and one message, with its own *seen* flag. Deleting removes a delivery. A message is deleted once it has no deliveries left. |
| **Recipients** | The mailboxes a message is delivered to. For SMTP this is the envelope (`RCPT TO`), which covers To, Cc and Bcc. For compose it is To + Cc + Bcc. |
| **Thread** | Messages linked by `In-Reply-To` / `References`. It is shared by every mailbox that holds any of its messages. |
| **Address pool** | 1000 fixed, unique addresses (`user0001…user1000@domain`) for test fixtures. |
| **Template** | A Liquid subject or body rendered against a JSON model when composing. |

## Building blocks

| Kind | Type | File |
|---|---|---|
| Value object | `EmailAddress`: normalized, validated | `src/TempMail.Domain/EmailAddress.cs` |
| Aggregate root | `Message` | `src/TempMail.Domain/Message.cs` |
| Read models | `MessageSummary`, `MailboxSummary` | `src/TempMail.Domain/Message.cs` |
| Domain service | `ThreadingPolicy`: picks the thread for a new message | `src/TempMail.Domain/Threading.cs` |
| Domain service | `AddressGenerator`: random addresses and the pool | `src/TempMail.Domain/AddressGenerator.cs` |
| Port | `IMessageRepository` | `src/TempMail.Domain/IMessageRepository.cs` |
| Port | `ITemplateRenderer` | `src/TempMail.Domain/ITemplateRenderer.cs` |
| Application service | `MessageIngestor`: raw MIME → threaded `Message` | `src/TempMail.Infrastructure/MessageIngestor.cs` |
| Application service | `ComposeService`: UI/API send, Liquid, replies | `src/TempMail.Infrastructure/ComposeService.cs` |
| Adapter | `SqliteMessageRepository` | `src/TempMail.Infrastructure/SqliteMessageRepository.cs` |
| Adapter | `FluidTemplateRenderer` (Liquid) | `src/TempMail.Infrastructure/FluidTemplateRenderer.cs` |
| Adapter | `SmtpListener`: receive-only SMTP | `src/TempMail.Infrastructure/SmtpListener.cs` |
| Anti-corruption layer | `SendGridTranslator`: SendGrid v3 mail/send and Inbound Parse → MIME + envelope | `src/TempMail.Infrastructure/SendGridTranslator.cs` |
| Policy | `InboundAccessPolicy`: which requests count as local, and the webhook token check | `src/TempMail.Infrastructure/InboundAccessPolicy.cs` |
| Adapter | `InboundTokenStore`: generates, stores, validates and rotates the webhook token | `src/TempMail.Infrastructure/InboundTokenStore.cs` |
| Adapter | HTTP API + UI | `src/TempMail.Web` |

## Rules (invariants)

1. An address is stored in lower case, with no surrounding whitespace or `<>`.
2. A message has at least one recipient.
3. When composing, **From is the user's input**. It is validated, never generated.
4. Bcc recipients get a delivery but never appear in the stored headers.
5. A reply joins the thread of the first known message it references (In-Reply-To, then References
   from newest to oldest). If it references nothing known, it starts a thread keyed by its oldest
   reference, or by its own Message-ID.
6. Mailbox listings are ordered by received time, newest first. Threads are ordered oldest first.
7. Deleting from one mailbox never affects another mailbox's copy.
8. Mail arrives through four channels: local SMTP, the SendGrid v3 mock, the raw webhook and the SendGrid Parse webhook.
   All of them go through `MessageIngestor`, so threading, Cc/Bcc and storage work the same for each.
9. A request counts as local only if its Host is loopback *and* it has no proxy/tunnel forwarding headers.
   Requests that aren't local may only reach `/api/inbound/*`, and only with the configured token. The token is generated on first run (32 random bytes, base64url), stored in the SQLite `settings` table and
   changeable only from the local UI. A configured `Inbound__Token` replaces it at startup.

## Storage (SQLite)

```
messages(id PK, message_id, in_reply_to, refs, thread_id, from_addr, to_json, cc_json,
         subject, text_body, html_body, raw BLOB, received_ticks, size)
deliveries(mailbox, message_id → messages.id, seen, PK(mailbox, message_id))
```

## Compared with Inbucket

| Inbucket | Here |
|---|---|
| Go, memory or file store | C#, SQLite |
| One copy per mailbox | One message, many deliveries (shared threads) |
| No compose | Compose with Liquid, Cc/Bcc, replies |
| POP3 server | Not included (the UI and API cover the dev use case) |
| Mailbox naming policy and retention | Fixed pool and random addresses; manual purge |
