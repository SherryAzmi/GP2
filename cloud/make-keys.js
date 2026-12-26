// Makes this server's three keys, keeps them in <your user folder>/knee-rehab-keys/keys.json and gives them to Cloudflare.
// Run by the server's owner, once: node make-keys.js. It never prints a key. Keep a copy of that folder in a second safe place.
const fs = require('node:fs'), os = require('node:os'), path = require('node:path');
const { randomBytes } = require('node:crypto'), { spawnSync } = require('node:child_process');

const file = path.join(os.homedir(), 'knee-rehab-keys', 'keys.json');
if (fs.existsSync(file)) console.log(`Using the keys that are already in ${file}`); // a new notes key would make old notes unreadable
else {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const key = () => randomBytes(32).toString('base64url');
  fs.writeFileSync(file, JSON.stringify({ PULL_KEY: key(), ADMIN_KEY: key(), NOTES_KEY: '1:' + randomBytes(32).toString('base64') }, null, 2), { flag: 'wx' });
  console.log(`New keys saved in ${file}`);
}
if (process.argv.includes('--only-file')) process.exit();
const r = spawnSync(`wrangler secret bulk "${file}"`, { cwd: __dirname, shell: true, stdio: 'inherit' });
console.log(r.status === 0 ? '\nDone: the keys are on the server.' : '\nNot sent. Nothing is lost: run the same command again.');
process.exit(r.status ?? 1);
