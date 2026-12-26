// Tests a real spray device without the server, Unity or a patient. Usage: node test-splash.js [port]
// The device connects to ws://<this PC's address>:8790/live?key=test (same Wi-Fi). Never point it at a person: only at a sink.
const http = require('node:http'), os = require('node:os'), { createHash } = require('node:crypto');
const port = Number(process.argv[2]) || 8790, devices = new Set();

// One text message as a WebSocket frame (all are shorter than 126 bytes).
const send = (m) => { const b = Buffer.from(JSON.stringify(m)); for (const s of devices) s.write(Buffer.concat([Buffer.from([0x81, b.length]), b])); };

http.createServer((q, a) => a.end('spray test')).on('upgrade', (q, s) => {
  if (!/^\/live\?key=test$/.test(q.url)) { console.log(`refused: the device asked for ${q.url}, not /live?key=test`); return s.end('HTTP/1.1 401 Unauthorized\r\n\r\n'); }
  const accept = createHash('sha1').update(q.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
  s.write(`HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`);
  devices.add(s);
  console.log('device connected');
  s.on('data', (d) => {
    const kind = d[0] & 15, n = d[1] & 127;
    if (kind === 8) return s.end();
    if (kind !== 9 || n > 125 || d.length < 6 + n) return;
    const text = d.subarray(6, 6 + n).map((x, i) => x ^ d[2 + (i % 4)]); // a ping gets its own text back
    s.write(Buffer.concat([Buffer.from([0x8a, n]), text]));
  });
  s.on('error', () => {});
  s.on('close', () => { devices.delete(s); console.log('device gone: it must be OFF now'); });
}).listen(port, () => {
  const mine = Object.values(os.networkInterfaces()).flat().filter((x) => x.family === 'IPv4' && !x.internal).map((x) => x.address);
  console.log(`Device address: ${mine.map((x) => `ws://${x}:${port}/live?key=test`).join('  or  ')}`);
  console.log('Type a letter and Enter:\n  s  normal splash, 0.8 s          -> sprays 0.8 s (again within 3 s -> must NOT spray)\n  l  too long, 9 s                 -> must stop after 1.5 s\n' +
    '  o  old message, 10 s late        -> must NOT spray\n  d  two at once                   -> must spray only once\n  a  angle message                 -> must NOT spray\n  c  cut the connection in a spray -> must stop at once');
});

const splash = (ms, late = 0) => ({ type: 'splash', ms, t: Date.now() - late });
const tests = {
  s: () => send(splash(800)), l: () => send(splash(9000)), o: () => send(splash(800, 10_000)), d: () => { send(splash(800)); send(splash(800)); },
  a: () => send({ type: 'angle', angle: 40, target: 60, limit: 90, leg: 'Left', t: Date.now() }),
  c: () => { send(splash(1500)); setTimeout(() => { for (const s of devices) s.destroy(); }, 400); },
};
require('node:readline').createInterface({ input: process.stdin }).on('line', (x) => {
  const go = tests[x.trim().toLowerCase()];
  if (!go) return;
  if (!devices.size) return console.log('no device is connected');
  go();
  console.log('sent');
}).on('close', () => process.exit());
