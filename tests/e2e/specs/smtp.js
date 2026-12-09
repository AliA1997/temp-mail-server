// Tiny SMTP client used to deliver mail like a real app would (no extra dependencies).
const net = require('net');

function sendSmtp({ port = 2626, from, rcpts, data }) {
  return new Promise((resolve, reject) => {
    const sock = net.connect(port, '127.0.0.1');
    const steps = [
      'EHLO test', `MAIL FROM:<${from}>`, ...rcpts.map((r) => `RCPT TO:<${r}>`), 'DATA',
      data.replace(/\r?\n/g, '\r\n').replace(/^\./gm, '..') + '\r\n.', 'QUIT',
    ];
    let buf = '';
    sock.on('data', (chunk) => {
      buf += chunk.toString();
      const lines = buf.split('\r\n'); buf = lines.pop();
      for (const line of lines) {
        if (/^\d{3}-/.test(line)) continue; // multi-line reply continues
        if (/^[45]/.test(line)) { sock.destroy(); return reject(new Error(line)); }
        const next = steps.shift();
        if (next === undefined) { sock.end(); return resolve(); }
        sock.write(next + '\r\n');
      }
    });
    sock.on('error', reject);
  });
}
module.exports = { sendSmtp };
