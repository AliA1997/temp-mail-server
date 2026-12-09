// Cloudflare Email Worker: forwards every email sent to your domain to temp-mail-server.
// Settings (Worker → Settings → Variables):
//   INBOUND_URL  = https://<your-tunnel-host>/api/inbound/raw
//   INBOUND_TOKEN (secret) = same value as Inbound__Token on the server
export default {
  async email(message, env) {
    const raw = await new Response(message.raw).arrayBuffer();
    const res = await fetch(env.INBOUND_URL, {
      method: 'POST',
      headers: {
        Authorization: `Bearer ${env.INBOUND_TOKEN}`,
        'Content-Type': 'message/rfc822',
        'X-Envelope-To': message.to,
        'X-Envelope-From': message.from,
      },
      body: raw,
    });
    // Server down/tunnel closed → temporary failure, so the sender retries later.
    if (!res.ok) message.setReject(`temp-mail-server returned ${res.status}`);
  },
};
