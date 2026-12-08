// 並べ替えテストの正解(TestData/*.expected.json)を、MagicLauncher の server.js に実際に書かせて作る。
// node Tests/Launcher.Tests/make-expected.js で実行する(Essentials\Launcher から)。
// 本番は触らない: PORT=8791・MAGIC_LAUNCHER_DATA=一時フォルダ・MAGIC_LAUNCHER_DRY_RUN=1 で別に立てる。
// MagicLauncher の server.js の並べ替え(/api/circles・/api/tags/swap・/api/tag・/api/items/swap)を変えたら作り直す。
'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawn } = require('child_process');

const PORT = 8791;
const BASE = `http://127.0.0.1:${PORT}`;
const testData = path.join(__dirname, 'TestData');
const server = path.join(__dirname, '..', '..', '..', 'MagicLauncher', 'server.js');
const base = path.join(testData, 'messy.expected.json');

// 名前 → server.js に送る操作(それぞれ messy.expected.json から始める)
const cases = [
  ['circles-swap', '/api/circles', { order: ['Games', 'Main'] }],
  ['tags-swap-circles', '/api/tags/swap', { a: 'ツール', b: 'ゲーム' }],
  ['tags-swap-same-circle', '/api/tags/swap', { a: 'ツール', b: '色なし' }],
  ['tags-swap-number-key', '/api/tags/swap', { a: '1', b: 'Web' }],
  ['tag-move', '/api/tag', { name: '色なし', circle: 'Games' }],
  ['tag-move-new-circle', '/api/tag', { name: 'Web', circle: '新しい陣' }],
  ['items-swap', '/api/items/swap', { a: 'i811029a7', b: 'i97a90eb0' }],
];

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

(async () => {
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'launcher-expected-'));
  const dataDir = path.join(tmp, 'data');
  const config = path.join(tmp, 'work', 'launcher.json');
  fs.mkdirSync(dataDir, { recursive: true });
  fs.mkdirSync(path.dirname(config), { recursive: true });
  fs.writeFileSync(path.join(dataDir, 'settings.json'), JSON.stringify({ configPath: config }));
  if (JSON.parse(fs.readFileSync(path.join(dataDir, 'settings.json'), 'utf8')).configPath !== config) {
    throw new Error('settings.json の configPath が一時フォルダになっていません');
  }

  const child = spawn(process.execPath, [server], {
    env: { ...process.env, PORT: String(PORT), MAGIC_LAUNCHER_DATA: dataDir, MAGIC_LAUNCHER_DRY_RUN: '1' },
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  try {
    fs.copyFileSync(base, config);
    for (let i = 0; ; i++) {
      try {
        if ((await fetch(`${BASE}/api/state`)).ok) break;
      } catch (e) {
        if (i > 100) throw e;
      }
      await sleep(100);
    }
    for (const [name, api, body] of cases) {
      fs.copyFileSync(base, config);
      const r = await fetch(BASE + api, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Launcher': '1' },
        body: JSON.stringify(body),
      });
      if (!r.ok) {
        throw new Error(`${name}: ${r.status} ${await r.text()}`);
      }
      fs.copyFileSync(config, path.join(testData, `${name}.expected.json`));
      console.log(`${name}.expected.json`);
    }
  } finally {
    child.kill();
    fs.rmSync(tmp, { recursive: true, force: true });
  }
})().catch((e) => {
  console.error(e);
  process.exit(1);
});
