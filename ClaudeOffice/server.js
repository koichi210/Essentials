// Claude Office サーバ。Claude Code の会話記録(%USERPROFILE%\.claude)を読み取り専用で解析し、
// 3D 箱庭ダッシュボード(public/)へ JSON で渡す。npm パッケージは使わない(標準モジュールと node:sqlite のみ)。
'use strict';

const http = require('http');
const fs = require('fs');
const path = require('path');
const os = require('os');
const net = require('net');
const https = require('https');
const crypto = require('crypto');
const { StringDecoder } = require('string_decoder');
const { spawn, execFileSync } = require('child_process');

const PORT = Number(process.env.PORT) || 8765;
const HOST = '127.0.0.1';
const HISTORY_DAYS = Number(process.env.HISTORY_DAYS || 0);
const CLAUDE_DIR = process.env.CLAUDE_CONFIG_DIR || path.join(os.homedir(), '.claude');
const DATA_DIR = process.env.CLAUDE_OFFICE_DATA || path.join(process.env.LOCALAPPDATA || os.homedir(), 'ClaudeOffice');
const PUBLIC_DIR = path.join(__dirname, 'public');
const NOTIFY_FILE = path.join(__dirname, 'notify.json');
const ARCHIVE_FILE = path.join(DATA_DIR, 'archive.json');
const ALLOWED_ORIGINS = new Set([`http://127.0.0.1:${PORT}`, `http://localhost:${PORT}`]);
const ALLOWED_HOSTS = new Set([`127.0.0.1:${PORT}`, `localhost:${PORT}`]);
const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const MAX_EVENTS = 400;
const ARCHIVE_EVENTS = 200;
const SEGMENT_GAP_MS = 10 * 60 * 1000;

// ---------------------------------------------------------------- ログ

function log(message) {
  // 件名や本文は書かない。何が起きたかだけを残す
  const line = `${new Date().toISOString()} ${message}`;
  console.log(line);
}

// ---------------------------------------------------------------- 秘密のマスク

const SECRET_KV_RE = /\b(token|password|secret|api_key)(\s*[=/:]\s*)("?)([^\s"',;]+)/gi;
const BEARER_RE = /\bBearer\s+[^\s"',;]+/gi;
const LONG_WORD_RE = /[A-Za-z0-9_\-+/=.]{20,}/g;

function charClass(c) {
  if (c >= 'a' && c <= 'z') {
    return 1;
  }
  if (c >= 'A' && c <= 'Z') {
    return 2;
  }
  if (c >= '0' && c <= '9') {
    return 3;
  }
  return 4;
}

// 20字以上で「ランダムに見える」語か。単語や URL のパスを巻き込まないよう、大小英字＋数字の混在と文字種の切り替わり率で見る
function looksRandom(word) {
  if (/^[0-9a-f]{32,}$/i.test(word) && /[0-9]/.test(word)) {
    return true;
  }
  if (!(/[a-z]/.test(word) && /[A-Z]/.test(word) && /[0-9]/.test(word))) {
    return false;
  }
  let switches = 0;
  for (let i = 1; i < word.length; i++) {
    if (charClass(word[i]) !== charClass(word[i - 1])) {
      switches++;
    }
  }
  return switches / (word.length - 1) > 0.3;
}

function mask(text) {
  if (typeof text !== 'string' || text.length === 0) {
    return text;
  }
  return text
    .replace(SECRET_KV_RE, (m, key, sep, quote) => `${key}${sep}${quote}••••`)
    .replace(BEARER_RE, 'Bearer ••••')
    .replace(LONG_WORD_RE, (w) => (looksRandom(w) ? '••••' : w));
}

function clip(text, max) {
  if (typeof text !== 'string') {
    return '';
  }
  const t = text.replace(/\s+/g, ' ').trim();
  return t.length > max ? `${t.slice(0, max)}…` : t;
}

// ---------------------------------------------------------------- 日付

function dayKey(ms) {
  const d = new Date(ms);
  const p = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`;
}

function dayRange(key) {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(key || '');
  const base = m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : new Date();
  const from = new Date(base.getFullYear(), base.getMonth(), base.getDate()).getTime();
  const to = new Date(base.getFullYear(), base.getMonth(), base.getDate() + 1).getTime();
  return { from, to };
}

// ---------------------------------------------------------------- 会話記録(transcript)の解析

const sessions = new Map(); // id -> rec
let lastScan = 0;
let archiveDirty = false;

function newRecord(id, file, ws) {
  return {
    id, file, ws, offset: 0, carry: '', size: 0, lineEnd: 0,
    title: '', titleSource: '', cwd: '', rootCwd: '', branch: '', model: '',
    firstPrompt: '', lastPrompt: '', prompts: 0, toolCalls: 0, tools: {},
    events: [], segments: [], daily: {}, state: 'prompt', lastTool: null,
    bg: {}, wakeAt: 0, asking: false, lastReply: '', start: 0, end: 0,
    subagents: [], transcriptGone: false,
  };
}

function daily(rec, t) {
  const k = dayKey(t);
  if (!rec.daily[k]) {
    rec.daily[k] = { prompts: 0, toolCalls: 0, tools: {} };
  }
  return rec.daily[k];
}

// 前の区間から10分以内なら同じ区間に延長し、超えたら新しい区間にする(タイムラインの棒・稼働時間に使う)
function touch(rec, t) {
  if (!t || Number.isNaN(t)) {
    return;
  }
  if (!rec.start || t < rec.start) {
    rec.start = t;
  }
  if (t > rec.end) {
    rec.end = t;
  }
  const last = rec.segments[rec.segments.length - 1];
  if (last && t >= last.s && t - last.e <= SEGMENT_GAP_MS) {
    last.e = Math.max(last.e, t);
  } else if (!last || t > last.e) {
    rec.segments.push({ s: t, e: t });
  }
}

function pushEvent(rec, ev) {
  rec.events.push(ev);
  if (rec.events.length > MAX_EVENTS) {
    rec.events.splice(0, rec.events.length - MAX_EVENTS);
  }
}

// ツールの表示名。コマンド本文は秘密を含みうるので出さず、説明やファイル名だけにする
function toolLabel(name, input) {
  const i = input || {};
  switch (name) {
    case 'Bash':
    case 'PowerShell':
      return i.description || '';
    case 'Read':
    case 'Edit':
    case 'Write':
    case 'NotebookEdit':
      return path.basename(String(i.file_path || i.notebook_path || ''));
    case 'Grep':
      return i.pattern ? `"${clip(String(i.pattern), 40)}"` : '';
    case 'Glob':
      return i.pattern || '';
    case 'Agent':
    case 'Task':
      return i.description || '';
    case 'Skill':
      return i.skill || i.name || '';
    case 'WebSearch':
      return i.query || '';
    case 'WebFetch':
      try {
        return new URL(i.url).host;
      } catch {
        return '';
      }
    case 'TodoWrite':
      return 'TODO更新';
    case 'ScheduleWakeup':
      return i.reason || '';
    default:
      return '';
  }
}

function textOf(content) {
  if (typeof content === 'string') {
    return content;
  }
  if (Array.isArray(content)) {
    return content.filter((b) => b && b.type === 'text').map((b) => b.text || '').join('\n');
  }
  return '';
}

// 人の依頼の本文を取り出す。人の依頼でなければ null
function humanPrompt(o) {
  if (o.isMeta || o.isCompactSummary || o.toolUseResult) {
    return null;
  }
  if (o.origin && o.origin.kind && o.origin.kind !== 'human') {
    return null;
  }
  const content = o.message && o.message.content;
  if (Array.isArray(content) && content.some((b) => b && b.type === 'tool_result')) {
    return null;
  }
  let text = textOf(content);
  const cmd = /<command-name>([\s\S]*?)<\/command-name>/.exec(text);
  if (cmd) {
    const args = /<command-args>([\s\S]*?)<\/command-args>/.exec(text);
    text = `${cmd[1].trim()} ${args ? args[1].trim() : ''}`;
  }
  text = text.replace(/<system-reminder>[\s\S]*?<\/system-reminder>/g, '').replace(/<ide_[a-z_]*>[\s\S]*?<\/ide_[a-z_]*>/g, '').trim();
  if (!text || text.startsWith('<') || text.startsWith('[Request interrupted')) {
    return null;
  }
  return text;
}

function taskIdsIn(text) {
  const ids = [];
  const re = /<task-id>([\s\S]*?)<\/task-id>/g;
  let m;
  while ((m = re.exec(text)) !== null) {
    ids.push(m[1].trim());
  }
  return ids;
}

function finishTasks(rec, text) {
  const status = /<status>([\s\S]*?)<\/status>/.exec(text);
  if (status && status[1].trim() === 'running') {
    return;
  }
  for (const id of taskIdsIn(text)) {
    if (rec.bg[id]) {
      rec.bg[id].done = true;
    }
  }
}

function parseLine(rec, o) {
  const t = o.timestamp ? Date.parse(o.timestamp) : 0;
  switch (o.type) {
    case 'custom-title':
      rec.title = clip(o.customTitle, 80);
      rec.titleSource = 'custom';
      return;
    case 'ai-title':
      if (rec.titleSource !== 'custom') {
        rec.title = clip(o.aiTitle, 80);
        rec.titleSource = 'ai';
      }
      return;
    case 'summary':
      if (!rec.title) {
        rec.title = clip(o.summary, 80);
        rec.titleSource = 'summary';
      }
      return;
    case 'queue-operation':
      if (o.operation === 'enqueue' && typeof o.content === 'string') {
        finishTasks(rec, o.content);
      }
      return;
    case 'user':
      parseUser(rec, o, t);
      return;
    case 'assistant':
      parseAssistant(rec, o, t);
      return;
    default:
      return;
  }
}

function parseUser(rec, o, t) {
  if (o.isSidechain) {
    return;
  }
  touch(rec, t);
  if (o.cwd) {
    rec.cwd = o.cwd;
    if (!rec.rootCwd) {
      rec.rootCwd = o.cwd;
    }
  }
  if (o.gitBranch) {
    rec.branch = o.gitBranch;
  }
  const kind = o.origin && o.origin.kind;
  if (kind === 'task-notification' || kind === 'peer') {
    finishTasks(rec, textOf(o.message && o.message.content));
  }
  const prompt = humanPrompt(o);
  if (prompt !== null) {
    rec.prompts++;
    daily(rec, t || Date.now()).prompts++;
    const short = clip(prompt, 200);
    if (!rec.firstPrompt) {
      rec.firstPrompt = short;
    }
    rec.lastPrompt = short;
    rec.state = 'prompt';
    rec.asking = false;
    pushEvent(rec, { t, k: 'prompt', l: short });
    return;
  }
  if (Array.isArray(o.message && o.message.content)) {
    rec.state = 'thinking';
    rec.asking = false;
  }
  const r = o.toolUseResult;
  if (r && typeof r === 'object') {
    if (r.isAsync && r.agentId) {
      rec.bg[r.agentId] = { kind: 'agent', t, done: false };
    }
    if (r.backgroundTaskId) {
      rec.bg[r.backgroundTaskId] = { kind: 'cmd', t, done: false };
    }
  }
}

function parseAssistant(rec, o, t) {
  if (o.isSidechain) {
    return;
  }
  touch(rec, t);
  const msg = o.message || {};
  if (msg.model && msg.model !== '<synthetic>') {
    rec.model = msg.model;
  }
  if (!Array.isArray(msg.content)) {
    return;
  }
  for (const b of msg.content) {
    if (!b) {
      continue;
    }
    if (b.type === 'tool_use') {
      rec.toolCalls++;
      rec.tools[b.name] = (rec.tools[b.name] || 0) + 1;
      const d = daily(rec, t || Date.now());
      d.toolCalls++;
      d.tools[b.name] = (d.tools[b.name] || 0) + 1;
      const l = clip(toolLabel(b.name, b.input), 80);
      rec.lastTool = { n: b.name, l, t };
      rec.state = 'tool';
      pushEvent(rec, { t, k: 'tool', n: b.name, l });
      if (b.name === 'AskUserQuestion') {
        rec.asking = true;
      }
      if (b.name === 'ScheduleWakeup' && b.input && Number(b.input.delaySeconds) > 0) {
        rec.wakeAt = (t || Date.now()) + Number(b.input.delaySeconds) * 1000;
      }
    } else if (b.type === 'text' && b.text && b.text.trim()) {
      rec.state = 'reply';
      const full = b.text.trim();
      rec.lastReply = full.length > 600 ? full.slice(-600) : full;
      pushEvent(rec, { t, k: 'reply', l: clip(full, 200) });
    }
  }
}

const READ_CHUNK = 4 * 1024 * 1024;

function parseLines(rec, lines) {
  for (const line of lines) {
    if (!line.trim()) {
      continue;
    }
    try {
      parseLine(rec, JSON.parse(line));
    } catch {
      // 壊れた行は飛ばす
    }
  }
}

// 前回読んだ位置から追記分だけ読む。末尾の改行なし断片は次回へ持ち越し、サイズが縮んだら最初から
function readIncrement(rec) {
  const steps = readSteps(rec);
  let r = steps.next();
  while (!r.done) {
    r = steps.next();
  }
  return r.value;
}

// readIncrement の中身。1塊(READ_CHUNK)読むごとに yield するので、起動時の読み込みは塊の合間に要求へ応えられる。
// 途中の rec は読みかけなので、読み終わるまで sessions に入れないこと
function* readSteps(rec) {
  let st;
  try {
    st = fs.statSync(rec.file);
  } catch {
    if (!rec.transcriptGone) {
      rec.transcriptGone = true;
      archiveDirty = true;
    }
    return false;
  }
  rec.transcriptGone = false;
  if (st.size < rec.offset) {
    const keep = { title: rec.title, titleSource: rec.titleSource };
    Object.assign(rec, newRecord(rec.id, rec.file, rec.ws), keep);
  }
  if (st.size === rec.offset) {
    return false;
  }
  // 100MB 級の記録を一度に Buffer＋文字列にするとメモリが数百 MB 跳ねるので、4MB ずつ読んで行に分ける。
  // マルチバイトの途中切れは decoder が次の塊へ持ち越し、最後に end() で残りを carry に足す(一括で toString したのと同じ結果)
  const fd = fs.openSync(rec.file, 'r');
  try {
    const decoder = new StringDecoder('utf8');
    const chunk = Buffer.alloc(Math.min(READ_CHUNK, st.size - rec.offset));
    let pos = rec.offset;
    while (pos < st.size) {
      const n = fs.readSync(fd, chunk, 0, Math.min(chunk.length, st.size - pos), pos);
      if (n <= 0) {
        break;
      }
      const nl = chunk.lastIndexOf(0x0a, n - 1);
      if (nl >= 0) {
        // 最後の改行の直後(=読み終えた行の終わり)のバイト位置。次の起動はここから続きを読む
        rec.lineEnd = pos + nl + 1;
      }
      pos += n;
      const lines = (rec.carry + decoder.write(chunk.subarray(0, n))).split('\n');
      rec.carry = lines.pop() || '';
      parseLines(rec, lines);
      yield;
    }
    rec.carry += decoder.end();
    rec.offset = st.size;
  } finally {
    fs.closeSync(fd);
  }
  rec.size = st.size;
  archiveDirty = true;
  return true;
}

function readSubagents(rec) {
  const dir = path.join(path.dirname(rec.file), rec.id, 'subagents');
  let names;
  try {
    names = fs.readdirSync(dir).filter((n) => n.endsWith('.meta.json'));
  } catch {
    return;
  }
  const now = Date.now();
  const list = [];
  for (const n of names) {
    const agentId = n.slice(0, -'.meta.json'.length);
    try {
      const meta = JSON.parse(fs.readFileSync(path.join(dir, n), 'utf8'));
      const st = fs.statSync(path.join(dir, `${agentId}.jsonl`));
      list.push({
        id: agentId,
        type: meta.agentType || 'general-purpose',
        desc: clip(meta.description || '', 80),
        start: st.birthtimeMs,
        end: st.mtimeMs,
        active: now - st.mtimeMs < 90 * 1000,
      });
    } catch {
      // 書き込み途中などで読めないものは次回
    }
  }
  rec.subagents = list.sort((a, b) => a.start - b.start);
}

function scan(force) {
  const now = Date.now();
  if (!force && now - lastScan < 1500) {
    return;
  }
  lastScan = now;
  const root = path.join(CLAUDE_DIR, 'projects');
  let wss = [];
  try {
    wss = fs.readdirSync(root);
  } catch {
    return;
  }
  const minMtime = HISTORY_DAYS > 0 ? now - HISTORY_DAYS * 86400000 : 0;
  // このスキャンで stat 済みの記録(下の「消えたか」の確認で同じファイルをもう一度見ない)
  const visited = new Set();
  for (const ws of wss) {
    const dir = path.join(root, ws);
    let files;
    try {
      files = fs.readdirSync(dir).filter((f) => f.endsWith('.jsonl'));
    } catch {
      continue;
    }
    for (const f of files) {
      const id = f.slice(0, -6);
      if (!UUID_RE.test(id)) {
        continue;
      }
      const file = path.join(dir, f);
      let rec = sessions.get(id);
      if (!rec) {
        // 起動時の読み込みがまだの会話は、そちらに任せる(ここで読むと、読み終わるまで画面が固まる)
        if (loading && !force) {
          continue;
        }
        let st;
        try {
          st = fs.statSync(file);
        } catch {
          continue;
        }
        if (st.mtimeMs < minMtime) {
          continue;
        }
        rec = newRecord(id, file, ws);
        sessions.set(id, rec);
      } else if (rec.transcriptGone && rec.file !== file) {
        rec.file = file;
        rec.ws = ws;
      }
      visited.add(rec);
      if (readIncrement(rec)) {
        readSubagents(rec);
      } else if (rec.subagents.some((s) => s.active)) {
        readSubagents(rec);
      }
    }
  }
  for (const rec of sessions.values()) {
    if (!rec.transcriptGone && !visited.has(rec) && !fs.existsSync(rec.file)) {
      rec.transcriptGone = true;
      archiveDirty = true;
    }
  }
}

// 起動時の読み込み。記録が多いと最初の1回は1分を超えるので、新しい会話から少しずつ読み(大きい記録は後回し)、読み終えたものから画面に出す
const BIG_FILE = 100 * 1024 * 1024; // これより大きい記録は1件で何十秒もかかるので、ほかの会話を先に出す
let loading = null; // 読み込み中だけ { done, total }

async function initialLoad() {
  const minMtime = HISTORY_DAYS > 0 ? Date.now() - HISTORY_DAYS * 86400000 : 0;
  const root = path.join(CLAUDE_DIR, 'projects');
  const files = [];
  for (const ws of listDir(root)) {
    for (const f of listDir(path.join(root, ws))) {
      const id = f.slice(0, -6);
      if (!f.endsWith('.jsonl') || !UUID_RE.test(id) || sessions.has(id)) {
        continue;
      }
      const file = path.join(root, ws, f);
      try {
        const st = fs.statSync(file);
        if (st.mtimeMs >= minMtime) {
          files.push({ id, file, ws, mtime: st.mtimeMs, big: st.size > BIG_FILE });
        }
      } catch {
        // 一覧を取ってから消えたもの
      }
    }
  }
  files.sort((a, b) => a.big - b.big || b.mtime - a.mtime);
  loading = { done: 0, total: files.length };
  try {
    for (const { id, file, ws } of files) {
      // 読んでいる間に scan(true) が先に読み終えていたら、そちらを使う
      if (!sessions.has(id)) {
        const rec = newRecord(id, file, ws);
        try {
          for (const step of readSteps(rec)) {
            await new Promise(setImmediate);
          }
          readSubagents(rec);
          if (!sessions.has(id)) {
            sessions.set(id, rec);
          }
        } catch (e) {
          log(`会話記録を1件読めませんでした: ${e.code || e.name}`);
        }
      }
      loading.done++;
      await new Promise(setImmediate);
    }
  } finally {
    loading = null;
    unreadSummaries.clear();
  }
  scan(true);
}

function listDir(dir) {
  try {
    return fs.readdirSync(dir);
  } catch {
    return [];
  }
}

// ---------------------------------------------------------------- 在席情報

let liveCache = { at: 0, map: new Map() };

function isAlive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    // 他ユーザーのプロセス等で権限が無いだけなら生きている
    return e.code === 'EPERM';
  }
}

function readLive() {
  const now = Date.now();
  if (now - liveCache.at < 1000) {
    return liveCache.map;
  }
  const map = new Map();
  const dir = path.join(CLAUDE_DIR, 'sessions');
  let names = [];
  try {
    names = fs.readdirSync(dir).filter((n) => /^\d+\.json$/.test(n));
  } catch {
    // 在席なし
  }
  for (const n of names) {
    try {
      const j = JSON.parse(fs.readFileSync(path.join(dir, n), 'utf8'));
      if (!j.sessionId || !isAlive(Number(j.pid))) {
        continue;
      }
      map.set(j.sessionId, {
        pid: j.pid,
        sessionId: j.sessionId,
        name: clip(j.name || '', 60),
        status: j.status || 'idle',
        statusSince: j.statusUpdatedAt || j.updatedAt || j.startedAt || 0,
        startedAt: j.startedAt || 0,
        cwd: j.cwd || '',
        entrypoint: j.entrypoint || '',
        kind: j.kind || '',
        peerProtocol: j.peerProtocol,
        messagingSocketPath: j.messagingSocketPath || '',
      });
    } catch {
      // 書き込み途中は次回
    }
  }
  liveCache = { at: now, map };
  return map;
}

function publicLive(l) {
  return {
    pid: l.pid, sessionId: l.sessionId, name: mask(l.name), status: l.status, statusSince: l.statusSince,
    startedAt: l.startedAt, cwd: l.cwd, entrypoint: l.entrypoint, kind: l.kind,
  };
}

// 受信口の鍵(peerToken)。画面へは決して返さない
function peerToken(pid) {
  const dir = path.join(CLAUDE_DIR, 'sessions');
  try {
    const f = fs.readdirSync(dir).find((n) => n.startsWith(`${pid}.`) && n.endsWith('.key'));
    if (!f) {
      return null;
    }
    const raw = fs.readFileSync(path.join(dir, f), 'utf8');
    try {
      return JSON.parse(raw).peerToken || null;
    } catch {
      return raw.trim() || null;
    }
  } catch {
    return null;
  }
}

function hasPipe(l) {
  return !!(l && Number(l.peerProtocol) === 1 && l.messagingSocketPath && peerToken(l.pid));
}

// ---------------------------------------------------------------- 依頼が全部終わったか(progress)

function lastLine(text) {
  const lines = String(text || '').split('\n').map((s) => s.trim()).filter(Boolean);
  return lines.length ? lines[lines.length - 1] : '';
}

function endsWithQuestion(text) {
  // 末尾の絵文字・記号を除いてから ?/？ で終わるかを見る
  const stripped = lastLine(text).replace(/[\s\p{Extended_Pictographic}\u{FE0F}\u{200D}!！。.、,…~〜♪）)」』】*_`]+$/u, '');
  return /[?？]$/.test(stripped);
}

function progressOf(rec, live, treatIdle) {
  const now = Date.now();
  const last = mask(lastLine(rec.lastReply));
  if (live && live.status === 'busy' && !treatIdle) {
    return { k: 'working', last };
  }
  const since = live ? live.startedAt || 0 : 0;
  let agents = 0;
  let cmds = 0;
  for (const b of Object.values(rec.bg)) {
    if (!b.done && b.t >= since) {
      if (b.kind === 'agent') {
        agents++;
      } else {
        cmds++;
      }
    }
  }
  agents = Math.max(agents, rec.subagents.filter((s) => s.active).length);
  const wake = rec.wakeAt > now ? rec.wakeAt : 0;
  if (live && (agents > 0 || cmds > 0 || wake)) {
    return { k: 'background', agents, cmds, wake, last };
  }
  if (rec.asking || endsWithQuestion(rec.lastReply)) {
    return { k: 'question', last };
  }
  return { k: 'done', last };
}

// ---------------------------------------------------------------- VSCode のグループ

let groupCache = { at: 0, value: { groups: {}, hidden: [] } };
let sqliteModule;
try {
  sqliteModule = require('node:sqlite');
} catch {
  sqliteModule = null;
}

function readGroups() {
  const now = Date.now();
  if (now - groupCache.at < 10000) {
    return groupCache.value;
  }
  groupCache.at = now;
  if (!sqliteModule) {
    return groupCache.value;
  }
  const merged = { groups: {}, hidden: [] };
  let any = false;
  for (const product of ['Code', 'Code - Insiders']) {
    const file = path.join(process.env.APPDATA || '', product, 'User', 'globalStorage', 'state.vscdb');
    if (!fs.existsSync(file)) {
      continue;
    }
    try {
      const db = new sqliteModule.DatabaseSync(file, { readOnly: true });
      try {
        const row = db.prepare('SELECT value FROM ItemTable WHERE key = ?').get('Anthropic.claude-code');
        if (row && row.value) {
          const j = JSON.parse(typeof row.value === 'string' ? row.value : Buffer.from(row.value).toString('utf8'));
          for (const [ws, list] of Object.entries(j.sessionGroups || {})) {
            merged.groups[ws] = (merged.groups[ws] || []).concat(Array.isArray(list) ? list : []);
          }
          merged.hidden = merged.hidden.concat(Array.isArray(j.hiddenSessionIds) ? j.hiddenSessionIds : []);
          any = true;
        }
      } finally {
        db.close();
      }
    } catch {
      // 書き込み中は読めないので前回値を使う
      return groupCache.value;
    }
  }
  if (any) {
    groupCache.value = merged;
  }
  return groupCache.value;
}

// 一覧は会話の数だけ groupOf・hidden を引くので、グループを読み直したときに id からの索引を1回だけ作る
const groupIndexes = new WeakMap(); // readGroups() の値 -> { byId: Map(id -> 最初に見つかるグループ), hidden: Set }

function groupIndex(g) {
  let idx = groupIndexes.get(g);
  if (!idx) {
    const byId = new Map();
    for (const [ws, list] of Object.entries(g.groups)) {
      for (const item of list) {
        if (item && Array.isArray(item.sessionIds)) {
          for (const sid of item.sessionIds) {
            if (!byId.has(sid)) {
              byId.set(sid, { ws, item });
            }
          }
        }
      }
    }
    idx = { byId, hidden: new Set(g.hidden) };
    groupIndexes.set(g, idx);
  }
  return idx;
}

function groupOf(id) {
  const hit = groupIndex(readGroups()).byId.get(id);
  return hit ? { ws: hit.ws, id: hit.item.id, name: mask(hit.item.name || '') } : null;
}

// ---------------------------------------------------------------- 一覧用の形

function projectName(rec) {
  if (rec.rootCwd) {
    return path.basename(rec.rootCwd.replace(/[\\/]+$/, '')) || rec.rootCwd;
  }
  const parts = String(rec.ws || '').split('-').filter(Boolean);
  return parts.length ? parts[parts.length - 1] : '(不明)';
}

function light(rec, live) {
  const hidden = groupIndex(readGroups()).hidden.has(rec.id);
  return {
    id: rec.id,
    project: projectName(rec),
    cwd: rec.cwd,
    rootCwd: rec.rootCwd,
    branch: rec.branch,
    title: mask(rec.title || (live && live.name) || ''),
    firstPrompt: mask(rec.firstPrompt),
    lastPrompt: mask(rec.lastPrompt),
    start: rec.start,
    end: rec.end,
    prompts: rec.prompts,
    toolCalls: rec.toolCalls,
    segments: rec.segments,
    state: rec.state,
    lastTool: rec.lastTool ? { n: rec.lastTool.n, l: mask(rec.lastTool.l), t: rec.lastTool.t } : null,
    group: groupOf(rec.id),
    hidden,
    transcriptGone: rec.transcriptGone,
    isLive: !!live,
  };
}

function withoutSegments(o) {
  const { segments, ...rest } = o;
  return rest;
}

function maskedEvents(events, limit) {
  return events.slice(-limit).map((e) => ({ t: e.t, k: e.k, n: e.n, l: mask(e.l) }));
}

function recordFor(id) {
  let rec = sessions.get(id);
  if (!rec) {
    rec = newRecord(id, '', '');
    rec.transcriptGone = true;
  }
  return rec;
}

function stateResponse(dateKey, wantArchive) {
  scan(false);
  const live = readLive();
  const range = dayRange(dateKey);
  const liveList = [];
  for (const [id, l] of live) {
    const rec = sessions.get(id) || recordFor(id);
    liveList.push({
      ...light(rec, l),
      live: publicLive(l),
      recent: maskedEvents(rec.events, 5),
      subagents: rec.subagents.filter((s) => s.active).map((s) => ({ ...s, desc: mask(s.desc) })),
      progress: progressOf(rec, l, false),
    });
  }
  const day = [];
  const stats = { sessions: 0, prompts: 0, toolCalls: 0, tools: {}, activeMs: 0 };
  const key = dayKey(range.from);
  for (const rec of sessions.values()) {
    const overlap = rec.segments.filter((s) => s.e >= range.from && s.s < range.to);
    const isLive = live.has(rec.id);
    if (overlap.length === 0 && !(isLive && dayKey(Date.now()) === key)) {
      continue;
    }
    day.push(light(rec, live.get(rec.id)));
    stats.sessions++;
    for (const s of overlap) {
      stats.activeMs += Math.min(s.e, range.to) - Math.max(s.s, range.from);
    }
    const d = rec.daily[key];
    if (d) {
      stats.prompts += d.prompts;
      stats.toolCalls += d.toolCalls;
      for (const [n, c] of Object.entries(d.tools)) {
        stats.tools[n] = (stats.tools[n] || 0) + c;
      }
    }
  }
  day.sort((a, b) => a.start - b.start);
  const out = { now: Date.now(), date: range, live: liveList, day, stats, loading };
  if (wantArchive) {
    out.archive = [...sessions.values()]
      .filter((r) => r.start)
      .sort((a, b) => b.end - a.end)
      .slice(0, 160)
      .map((r) => ({ id: r.id, project: projectName(r), title: mask(r.title || r.firstPrompt), start: r.start, end: r.end, toolCalls: r.toolCalls }));
  }
  return out;
}

function sessionsResponse() {
  scan(false);
  const live = readLive();
  const list = [...sessions.values()].filter((r) => r.start).sort((a, b) => b.end - a.end).map((r) => withoutSegments(light(r, live.get(r.id))));
  const g = readGroups();
  const groups = {};
  for (const [ws, items] of Object.entries(g.groups)) {
    groups[ws] = items.map((i) => ({ id: i.id, name: mask(i.name || ''), sessionIds: i.sessionIds || [] }));
  }
  return { sessions: list, groups, hidden: g.hidden };
}

function sessionResponse(id) {
  scan(false);
  const rec = sessions.get(id);
  if (!rec) {
    return null;
  }
  const l = readLive().get(id);
  return {
    ...light(rec, l),
    model: rec.model,
    tools: rec.tools,
    events: maskedEvents(rec.events, MAX_EVENTS),
    subagents: rec.subagents.map((s) => ({ ...s, desc: mask(s.desc) })),
    live: l ? publicLive(l) : null,
    talk: talkRunning(id),
    chatRunning: chats.has(id),
    progress: progressOf(rec, l, false),
  };
}

// ---------------------------------------------------------------- 要約の保存(archive.json)

// 続きから読むための目印。読み終えた位置の直前 256 バイトと先頭 256 バイトの要約(別の内容に置き換わっていたら一致しない)
const FP_BYTES = 256;
const unreadSummaries = new Map(); // id -> 前回の要約。起動時の読み込みが済むまでの間、途中で保存しても消えないように持っておく
const fpCache = new Map(); // id -> { file, at, fp }。保存のたびに読み直さないよう、位置が変わったときだけ計算する

function fingerprint(file, at) {
  const fd = fs.openSync(file, 'r');
  try {
    const head = Buffer.alloc(Math.min(FP_BYTES, at));
    fs.readSync(fd, head, 0, head.length, 0);
    const tail = Buffer.alloc(Math.min(FP_BYTES, at));
    fs.readSync(fd, tail, 0, tail.length, at - tail.length);
    return crypto.createHash('sha1').update(head).update(tail).digest('hex');
  } finally {
    fs.closeSync(fd);
  }
}

function resumeOf(r) {
  if (r.transcriptGone || !r.file || !r.lineEnd) {
    return null;
  }
  const c = fpCache.get(r.id);
  if (c && c.file === r.file && c.at === r.lineEnd) {
    return { at: c.at, fp: c.fp };
  }
  try {
    const fp = fingerprint(r.file, r.lineEnd);
    fpCache.set(r.id, { file: r.file, at: r.lineEnd, fp });
    return { at: r.lineEnd, fp };
  } catch {
    return null;
  }
}

// 記録が残っていて、前回読み終えた位置まで中身が変わっていなければ、要約から戻して続きだけ読む(起動時に全部を読み直さない)。
// 使えなければ null(従来どおり最初から読む)
function restoreRecord(s, minMtime) {
  const r = s.resume;
  if (!r || !s.file || !Number.isInteger(r.at) || r.at <= 0 || typeof r.fp !== 'string') {
    return null;
  }
  try {
    const st = fs.statSync(s.file);
    if (st.size < r.at || st.mtimeMs < minMtime || fingerprint(s.file, r.at) !== r.fp) {
      return null;
    }
  } catch {
    return null;
  }
  const { resume, ...rest } = s;
  const rec = Object.assign(newRecord(s.id, s.file, s.ws || ''), rest, { offset: r.at, carry: '', size: r.at, lineEnd: r.at, transcriptGone: false });
  fpCache.set(rec.id, { file: rec.file, at: r.at, fp: r.fp });
  return rec;
}

function loadArchive() {
  try {
    const j = JSON.parse(fs.readFileSync(ARCHIVE_FILE, 'utf8'));
    const minMtime = HISTORY_DAYS > 0 ? Date.now() - HISTORY_DAYS * 86400000 : 0;
    let restored = 0;
    for (const s of j.sessions || []) {
      if (!s || !UUID_RE.test(s.id) || sessions.has(s.id)) {
        continue;
      }
      // 記録が残っていれば続きから(戻せなければ最初から)読み直すので、要約そのままは記録が消えたものだけに使う
      if (s.file && fs.existsSync(s.file)) {
        const rec = restoreRecord(s, minMtime);
        if (rec) {
          sessions.set(rec.id, rec);
          // 最初から読んだときと同じく、サブエージェントはフォルダから取り直す
          rec.subagents = [];
          readSubagents(rec);
          restored++;
        } else {
          unreadSummaries.set(s.id, s);
        }
        continue;
      }
      const { resume, ...rest } = s;
      const rec = Object.assign(newRecord(s.id, s.file || '', s.ws || ''), rest, { offset: 0, carry: '' });
      if (Array.isArray(rec.events)) {
        rec.events = rec.events.slice(-ARCHIVE_EVENTS);
      }
      rec.transcriptGone = true;
      sessions.set(rec.id, rec);
    }
    log(`archive: ${sessions.size} 件を読み込み(うち続きから読む ${restored} 件)`);
  } catch {
    // 初回は無い
  }
}

function saveArchive(force) {
  if (!force && !archiveDirty) {
    return;
  }
  archiveDirty = false;
  const list = [];
  for (const r of sessions.values()) {
    if (!r.start) {
      continue;
    }
    const { offset, carry, size, lineEnd, ...rest } = r;
    // 記録が残っているものは次の起動で続きから読めるよう、出来事を全部(最大 MAX_EVENTS)と読み終えた位置を残す
    const resume = resumeOf(r);
    rest.events = resume ? r.events.slice() : r.events.slice(-ARCHIVE_EVENTS);
    if (resume) {
      rest.resume = resume;
    }
    list.push(rest);
  }
  for (const [id, s] of unreadSummaries) {
    if (!sessions.has(id)) {
      list.push(s);
    }
  }
  try {
    fs.mkdirSync(DATA_DIR, { recursive: true });
    const tmp = `${ARCHIVE_FILE}.tmp`;
    fs.writeFileSync(tmp, JSON.stringify({ version: 1, savedAt: Date.now(), sessions: list }));
    fs.renameSync(tmp, ARCHIVE_FILE);
  } catch (e) {
    log(`archive の保存に失敗: ${e.code || e.message}`);
  }
}

// ---------------------------------------------------------------- アカウント・使用率

let account = { email: '', org: '', usage: null, usageAt: 0, error: '' };
let usageFetching = false;

function readJson(file) {
  try {
    return JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch {
    return null;
  }
}

function accountResponse() {
  const cfg = readJson(process.env.CLAUDE_CONFIG_DIR ? path.join(CLAUDE_DIR, '.claude.json') : path.join(os.homedir(), '.claude.json')) || {};
  const oa = cfg.oauthAccount || {};
  account.email = oa.emailAddress || '';
  account.org = oa.organizationName || '';
  if (Date.now() - account.usageAt > 2 * 60 * 1000 && !usageFetching) {
    fetchUsage();
  }
  return account;
}

function fetchUsage() {
  const cred = readJson(path.join(CLAUDE_DIR, '.credentials.json'));
  const token = cred && cred.claudeAiOauth && cred.claudeAiOauth.accessToken;
  if (!token) {
    account.error = 'ログイン情報がありません';
    account.usageAt = Date.now();
    return;
  }
  usageFetching = true;
  const req = https.request({
    host: 'api.anthropic.com',
    path: '/api/oauth/usage',
    method: 'GET',
    timeout: 10000,
    headers: { Authorization: `Bearer ${token}`, 'anthropic-beta': 'oauth-2025-04-20', 'User-Agent': 'claude-office' },
  }, (res) => {
    let body = '';
    res.on('data', (c) => {
      body += c;
    });
    res.on('end', () => {
      usageFetching = false;
      account.usageAt = Date.now();
      if (res.statusCode !== 200) {
        // 失敗時は前回値を残す
        account.error = `使用率を取得できません (${res.statusCode})`;
        return;
      }
      try {
        const j = JSON.parse(body);
        const pick = (x) => (x ? { percent: Math.round(Number(x.utilization) || 0), resetsAt: x.resets_at ? Date.parse(x.resets_at) : 0 } : null);
        account.usage = { fiveHour: pick(j.five_hour), sevenDay: pick(j.seven_day) };
        account.error = '';
      } catch {
        account.error = '使用率の形式が読めません';
      }
    });
  });
  req.on('timeout', () => req.destroy(new Error('timeout')));
  req.on('error', () => {
    usageFetching = false;
    account.usageAt = Date.now();
    account.error = '使用率を取得できません';
  });
  req.end();
}

// ---------------------------------------------------------------- 子プロセス用の環境変数

// VSCode や Claude Code の中から起動されたときの環境変数を外さないと、窓や会話の入れ子に吸い込まれる
function cleanEnv(prefixes, names) {
  const env = { ...process.env };
  for (const k of Object.keys(env)) {
    if (prefixes.some((p) => k.toUpperCase().startsWith(p)) || names.includes(k.toUpperCase())) {
      delete env[k];
    }
  }
  return env;
}

// ---------------------------------------------------------------- VSCode で開く

function stripJsonc(text) {
  return text.replace(/("(?:\\.|[^"\\])*")|\/\/[^\n]*|\/\*[\s\S]*?\*\//g, (m, str) => str || '').replace(/,(\s*[}\]])/g, '$1');
}

function uriToPath(uri) {
  if (!uri) {
    return '';
  }
  try {
    return decodeURIComponent(String(uri).replace(/^file:\/\/\//, '')).replace(/\//g, '\\');
  } catch {
    return '';
  }
}

function norm(p) {
  try {
    return fs.realpathSync.native(p).toLowerCase();
  } catch {
    return path.resolve(p).toLowerCase();
  }
}

function workspaceFolders(file) {
  try {
    const j = JSON.parse(stripJsonc(fs.readFileSync(file, 'utf8')));
    return (j.folders || []).map((f) => norm(path.resolve(path.dirname(file), f.path || uriToPath(f.uri) || '')));
  } catch {
    return [];
  }
}

// 開く対象: 開いている .code-workspace のうちフォルダを含むもの(先頭フォルダ一致を優先) → 開いているフォルダ窓 → backupWorkspaces → フォルダそのもの
function vscodeTarget(rootCwd) {
  const want = norm(rootCwd);
  const storage = readJson(path.join(process.env.APPDATA || '', 'Code', 'User', 'globalStorage', 'storage.json')) || {};
  const ws = storage.windowsState || {};
  const windows = [ws.lastActiveWindow, ...(ws.openedWindows || [])].filter(Boolean);
  const workspaces = windows.map((w) => w.workspace && uriToPath(w.workspace.configURIPath || w.workspace.configPath)).filter(Boolean);
  let best = null;
  for (const file of workspaces) {
    const folders = workspaceFolders(file);
    if (folders[0] === want) {
      return file;
    }
    if (!best && folders.includes(want)) {
      best = file;
    }
  }
  if (best) {
    return best;
  }
  for (const w of windows) {
    if (w.folder && norm(uriToPath(w.folder)) === want) {
      return uriToPath(w.folder);
    }
  }
  const backup = storage.backupWorkspaces || {};
  for (const w of backup.workspaces || []) {
    const file = uriToPath(w.configURIPath);
    if (file && workspaceFolders(file).includes(want)) {
      return file;
    }
  }
  return rootCwd;
}

function findCodeCli() {
  const candidates = [
    path.join(process.env.LOCALAPPDATA || '', 'Programs', 'Microsoft VS Code', 'bin', 'code.cmd'),
    path.join(process.env.ProgramFiles || 'C:\\Program Files', 'Microsoft VS Code', 'bin', 'code.cmd'),
  ];
  try {
    const where = execFileSync('where.exe', ['code.cmd'], { encoding: 'utf8', windowsHide: true }).split(/\r?\n/).filter(Boolean);
    candidates.push(...where);
  } catch {
    // PATH に無い
  }
  for (const cmd of candidates) {
    try {
      const text = fs.readFileSync(cmd, 'utf8');
      const m = /\\([^\\"]+)\\resources\\app\\out\\cli\.js/.exec(text);
      const root = path.resolve(path.dirname(cmd), '..');
      const exe = path.join(root, 'Code.exe');
      const cli = m ? path.join(root, m[1], 'resources', 'app', 'out', 'cli.js') : path.join(root, 'resources', 'app', 'out', 'cli.js');
      if (fs.existsSync(exe) && fs.existsSync(cli)) {
        return { exe, cli };
      }
    } catch {
      // 次の候補
    }
  }
  return null;
}

function runCode(code, args) {
  const env = cleanEnv(['VSCODE_', 'ELECTRON_'], []);
  env.ELECTRON_RUN_AS_NODE = '1';
  const child = spawn(code.exe, [code.cli, ...args], { env, detached: true, stdio: 'ignore', windowsHide: true, shell: false });
  child.unref();
}

function openInVscode(id) {
  scan(false);
  const rec = sessions.get(id);
  if (!rec || rec.transcriptGone) {
    return '会話の記録がありません';
  }
  if (!rec.rootCwd || !fs.existsSync(rec.rootCwd)) {
    return 'フォルダがありません';
  }
  if (talkRunning(id)) {
    return '箱庭で話している会話です';
  }
  const l = readLive().get(id);
  if (l && l.entrypoint !== 'claude-vscode') {
    return 'ターミナルで開いている会話です';
  }
  const code = findCodeCli();
  if (!code) {
    return 'VSCode が見つかりません';
  }
  runCode(code, [vscodeTarget(rec.rootCwd)]);
  setTimeout(() => runCode(code, ['--open-url', `vscode://anthropic.claude-code/open?session=${id}`]), 1500);
  log('VSCode で開く');
  return null;
}

// ---------------------------------------------------------------- 会話の続きを送る

const chats = new Map(); // id -> { stop() }

// claude がツールで起動した子プロセスも残さないよう、プロセス名ではなく PID の木ごと止める
function killTree(pid) {
  try {
    execFileSync('taskkill', ['/PID', String(pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' });
  } catch {
    // 既に終わっている
  }
}

function findClaudeExe() {
  const ext = path.join(os.homedir(), '.vscode', 'extensions');
  try {
    const dirs = fs.readdirSync(ext).filter((d) => d.startsWith('anthropic.claude-code-'));
    const ver = (d) => (/claude-code-(\d+)\.(\d+)\.(\d+)/.exec(d) || [0, 0, 0, 0]).slice(1).map(Number);
    dirs.sort((a, b) => {
      const x = ver(a);
      const y = ver(b);
      return y[0] - x[0] || y[1] - x[1] || y[2] - x[2];
    });
    for (const d of dirs) {
      const exe = path.join(ext, d, 'resources', 'native-binary', 'claude.exe');
      if (fs.existsSync(exe)) {
        return exe;
      }
    }
  } catch {
    // 拡張が無い
  }
  return 'claude';
}

// 'claude' しか見つからなければ ~/.local/bin/claude.exe をフルパスで使う(秘書さん等から起動されると PATH が細いことがある)
function findClaudeExeFull() {
  const exe = findClaudeExe();
  if (exe !== 'claude') {
    return exe;
  }
  const local = path.join(os.homedir(), '.local', 'bin', 'claude.exe');
  return fs.existsSync(local) ? local : null;
}

function chatPrecheck(id, text) {
  scan(true);
  const rec = sessions.get(id);
  if (!rec) {
    return 'セッションがありません';
  }
  if (rec.transcriptGone) {
    return '要約しか残っていない会話です';
  }
  if (typeof text !== 'string' || !text.trim()) {
    return '本文が空です';
  }
  if (text.length > 20000) {
    return '本文が長すぎます(20,000字まで)';
  }
  if (!rec.rootCwd || !fs.existsSync(rec.rootCwd)) {
    return 'フォルダがありません';
  }
  if (chats.has(id)) {
    return 'この会話には送信中です';
  }
  if (talkRunning(id)) {
    return '箱庭で話している会話です';
  }
  const l = readLive().get(id);
  if (!l) {
    // どこでも開いていない会話は、箱庭で claude を動かして本人の発言として送る(画面が /api/talk を使う)
    return 'どこでも開いていない会話は「💬 ここで話す」で送ってね';
  }
  if (!hasPipe(l)) {
    return '開いている会話ですが受信口がありません';
  }
  return null;
}

function writeEvent(res, ev) {
  if (!res.writableEnded && !res.destroyed) {
    res.write(`${JSON.stringify(ev)}\n`);
  }
}

// 開いている会話: 名前付きパイプ(受信口)へ auth と user を書き、transcript の増分から返事を流す
function chatPipe(id, text, res) {
  const rec = sessions.get(id);
  const l = readLive().get(id);
  const token = peerToken(l.pid);
  const msgId = crypto.randomUUID();
  const started = Date.now();
  let from = 0;
  try {
    from = fs.statSync(rec.file).size;
  } catch {
    from = rec.offset;
  }
  let done = false;
  let seen = false;
  let replied = false;
  let idleSince = 0;
  let carry = '';
  let timer = null;
  const finish = (ok, extra) => {
    if (done) {
      return;
    }
    done = true;
    clearInterval(timer);
    chats.delete(id);
    writeEvent(res, { t: 'done', ok, ms: Date.now() - started, ...extra });
    res.end();
    log(`続きを送る(受信口) 終了 ok=${ok}`);
  };
  chats.set(id, { stop: () => finish(false, { stopped: true }) });
  writeEvent(res, { t: 'start', peer: true });
  const sock = net.connect(l.messagingSocketPath, () => {
    sock.write(`${JSON.stringify({ type: 'auth', token })}\n`);
    // "now" は相手の作業を中断してしまうので next で順番待ちに入れる
    sock.write(`${JSON.stringify({ type: 'user', message: { role: 'user', content: text }, priority: 'next', from: 'dashboard', msg_id: msgId })}\n`);
    sock.end();
  });
  sock.on('error', () => finish(false, { error: '受信口に送れませんでした' }));
  timer = setInterval(() => {
    let st;
    try {
      st = fs.statSync(rec.file);
    } catch {
      return;
    }
    if (st.size > from) {
      const fd = fs.openSync(rec.file, 'r');
      const buf = Buffer.alloc(st.size - from);
      fs.readSync(fd, buf, 0, buf.length, from);
      fs.closeSync(fd);
      from = st.size;
      const lines = (carry + buf.toString('utf8')).split('\n');
      carry = lines.pop() || '';
      for (const line of lines) {
        let o;
        try {
          o = JSON.parse(line);
        } catch {
          continue;
        }
        if (!seen && o.type === 'user' && o.origin && o.origin.msg_id === msgId) {
          seen = true;
          writeEvent(res, { t: 'seen' });
          continue;
        }
        if (!seen) {
          continue;
        }
        if (o.type === 'assistant' && o.message && Array.isArray(o.message.content)) {
          o.message.content.forEach((b, i) => {
            if (b.type === 'text' && b.text) {
              replied = true;
              writeEvent(res, { t: 'text', k: `${o.uuid || o.message.id}:${i}`, d: mask(b.text) });
            } else if (b.type === 'tool_use') {
              writeEvent(res, { t: 'tool', n: b.name, l: mask(clip(toolLabel(b.name, b.input), 80)) });
            }
          });
        } else if (o.type === 'system' && (o.subtype === 'stop_hook_summary' || o.subtype === 'turn_duration')) {
          finish(true);
          return;
        }
      }
    }
    const live = readLive().get(id);
    const idle = !live || live.status === 'idle';
    if (idle) {
      idleSince = idleSince || Date.now();
    } else {
      idleSince = 0;
    }
    if (replied && idleSince && Date.now() - idleSince > 3000) {
      finish(true);
    } else if (!seen && idleSince && Date.now() - idleSince > 90000) {
      finish(true, { error: '受け取られていません(保留かも)' });
    } else if (Date.now() - started > 30 * 60 * 1000) {
      finish(false, { error: '30分で打ち切りました' });
    }
  }, 500);
}

// ---------------------------------------------------------------- 会話ログ(記録をターミナル風の文字列にする)

const ANSI = {
  accent: '\x1b[38;2;217;119;87m', cyan: '\x1b[38;2;125;211;252m', green: '\x1b[38;2;134;239;172m', gray: '\x1b[38;2;156;163;175m',
  dim: '\x1b[2m', bold: '\x1b[1m', reset: '\x1b[0m',
};
const LOG_BODY_MAX = 20000;
const LOG_MAX_PIECES = 1500;
const LOG_CACHE_IDLE_MS = 10 * 60 * 1000;

// 記録の中の制御文字(ESC など)はそのまま流すと画面を壊すので外す。改行とタブだけ残す
function plain(text) {
  return String(text || '').replace(/\r\n?/g, '\n').replace(/[\x00-\x08\x0b-\x1f\x7f-\x9f]/g, '');
}

// 本文は 20,000 字で切ってマスクし、2行目以降は2字下げる
function logBody(text) {
  let t = plain(text).trim();
  if (t.length > LOG_BODY_MAX) {
    t = `${t.slice(0, LOG_BODY_MAX)}…（長いので省略）`;
  }
  return mask(t).replace(/\n/g, '\n  ');
}

function logTime(o) {
  const t = o.timestamp ? Date.parse(o.timestamp) : 0;
  if (!t) {
    return '--:--';
  }
  const d = new Date(t);
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}

function renderLogUser(o) {
  const { accent, cyan, gray, dim, bold, reset } = ANSI;
  if (o.isCompactSummary) {
    return `\n${dim}── 会話が長くなったので要約して続けたよ ──${reset}\n\n`;
  }
  const content = o.message && o.message.content;
  if (o.isMeta || (Array.isArray(content) && content.some((b) => b && b.type === 'tool_result'))) {
    return null;
  }
  const kind = (o.origin && o.origin.kind) || o.turnOrigin || '';
  if (kind === 'task-notification' || kind === 'task_notification') {
    return `${dim}🔔 裏の作業から知らせが届いたよ${reset}\n`;
  }
  let text = '';
  if (Array.isArray(content)) {
    text = content.map((b) => {
      if (b && b.type === 'text') {
        return b.text || '';
      }
      return b && b.type === 'image' ? '[画像]' : '';
    }).filter(Boolean).join('\n');
  } else if (typeof content === 'string') {
    text = content;
  }
  // VSCode が添える開いているファイル等のタグは本人の発言ではないので外してから判定する(humanPrompt と同じ)
  text = text.replace(/<system-reminder>[\s\S]*?<\/system-reminder>/g, '').replace(/<ide_[a-z_]*>[\s\S]*?<\/ide_[a-z_]*>/g, '').trim();
  if (!text) {
    return null;
  }
  if (text.startsWith('[Request interrupted by user')) {
    return `${dim}■ 中断したよ${reset}\n`;
  }
  if (text.startsWith('<')) {
    const cmd = /<command-name>([\s\S]*?)<\/command-name>/.exec(text);
    if (!cmd || !cmd[1].trim()) {
      return null;
    }
    return `${gray}› /${plain(cmd[1]).trim().replace(/^\/+/, '')}${reset}\n`;
  }
  const peer = kind === 'peer' ? `${cyan}📨 別のセッションから${reset} ` : '';
  return `\n${dim}${logTime(o)}${reset} ${peer}${accent}${bold}›${reset} ${bold}${logBody(text)}${reset}\n`;
}

function renderLogAssistant(o) {
  const { cyan, green, gray, dim, reset } = ANSI;
  const content = o.message && o.message.content;
  if (!Array.isArray(content)) {
    return null;
  }
  let out = '';
  for (const b of content) {
    if (!b) {
      continue;
    }
    if (b.type === 'text' && b.text && b.text.trim()) {
      out += `\n${green}●${reset} ${logBody(b.text)}\n`;
    } else if (b.type === 'tool_use') {
      // コマンド本文・結果は出さない。説明は toolLabel() の1行(120字まで)だけ
      const desc = clip(mask(plain(toolLabel(b.name, b.input))), 120);
      out += `${dim}⎿${reset} ${cyan}${plain(b.name)}${reset}${desc ? ` ${gray}${desc}${reset}` : ''}\n`;
    }
  }
  return out || null;
}

// 記録1行の描き方。出さない行は null
function renderLogEntry(o) {
  if (!o || typeof o !== 'object') {
    return null;
  }
  if (o.type === 'user') {
    return renderLogUser(o);
  }
  if (o.type === 'assistant') {
    return renderLogAssistant(o);
  }
  return null;
}

const logCache = new Map(); // id -> newLogCache()

function newLogCache(file) {
  return { file, offset: 0, rest: '', decoder: new StringDecoder('utf8'), nodes: new Map(), last: null, pieces: null, usedAt: Date.now() };
}

// 追記分だけ読んで uuid の木に足す。マルチバイトの途中切れは decoder、改行なしの断片は rest に持ち越す
function readLogInto(c) {
  let st;
  try {
    st = fs.statSync(c.file);
  } catch {
    return false;
  }
  if (st.size < c.offset) {
    Object.assign(c, newLogCache(c.file));
  }
  if (st.size === c.offset) {
    return false;
  }
  const fd = fs.openSync(c.file, 'r');
  try {
    const chunk = Buffer.alloc(Math.min(4 * 1024 * 1024, st.size - c.offset));
    while (c.offset < st.size) {
      const n = fs.readSync(fd, chunk, 0, Math.min(chunk.length, st.size - c.offset), c.offset);
      if (n <= 0) {
        break;
      }
      c.offset += n;
      const lines = (c.rest + c.decoder.write(chunk.subarray(0, n))).split('\n');
      c.rest = lines.pop() || '';
      for (const line of lines) {
        addLogLine(c, line);
      }
    }
  } finally {
    fs.closeSync(fd);
  }
  c.pieces = null;
  return true;
}

function addLogLine(c, line) {
  if (!line.trim()) {
    return;
  }
  let o;
  try {
    o = JSON.parse(line);
  } catch {
    return; // 壊れた行は飛ばす
  }
  if (!o || !o.uuid || o.isSidechain) {
    return;
  }
  c.nodes.set(o.uuid, { parent: o.parentUuid || o.logicalParentUuid || null, s: renderLogEntry(o) });
  if (o.type === 'user' || o.type === 'assistant') {
    c.last = o.uuid;
  }
}

// 最後の発言から親をたどって、いま続いている1本だけを古い順に。要約の境目は logicalParentUuid でつながる
function logPieces(c) {
  if (c.pieces) {
    return c.pieces;
  }
  const out = [];
  const seen = new Set();
  let u = c.last;
  while (u && !seen.has(u)) {
    seen.add(u);
    const node = c.nodes.get(u);
    if (!node) {
      break;
    }
    if (node.s !== null) {
      out.push({ u, s: node.s });
    }
    u = node.parent;
  }
  out.reverse();
  c.pieces = out;
  return out;
}

// 画面が持っている件数 n と最後の uuid h が今の道と合えば差分だけ、合わなければ最後の 1500 件を描き直し
function sliceLog(pieces, n, h) {
  const total = pieces.length;
  if (n > 0 && n <= total && pieces[n - 1].u === h) {
    return { total, reset: false, pieces: pieces.slice(n) };
  }
  const skipped = Math.max(0, total - LOG_MAX_PIECES);
  return { total, reset: true, skipped, pieces: pieces.slice(skipped) };
}

function logResponse(id, n, h) {
  scan(false);
  const rec = sessions.get(id);
  if (!rec || rec.transcriptGone || !rec.file) {
    return null;
  }
  const now = Date.now();
  for (const [k, v] of logCache) {
    if (now - v.usedAt > LOG_CACHE_IDLE_MS) {
      logCache.delete(k);
    }
  }
  let c = logCache.get(id);
  if (!c || c.file !== rec.file) {
    c = newLogCache(rec.file);
    logCache.set(id, c);
  }
  c.usedAt = now;
  readLogInto(c);
  const l = readLive().get(id);
  return {
    ok: true,
    live: l ? (l.entrypoint === 'claude-vscode' ? 'claude-vscode' : 'cli') : null,
    talk: talkRunning(id),
    chatRunning: chats.has(id),
    ...sliceLog(logPieces(c), n, h),
  };
}

// ---------------------------------------------------------------- 箱庭で話す(VSCode 拡張と同じく stream-json で claude を動かし続ける)
// 画面(ターミナル)は使わず JSON の行を送り合うので、ネイティブ部品は要らない。
// 発言には origin:{kind:'human'} を付ける → 記録では本人の発言(turnOrigin: human)になる。
// ツールの承認は --permission-prompt-tool stdio で control_request(can_use_tool) として届き、画面の答えを control_response で返す。

const TALK_KEEP_MS = 10 * 60 * 1000;
const TALK_TEXT_MAX = 20000;
const talks = new Map(); // id -> { id, dir, child, clients:Set, startedAt, exited, code, err, busy, model, asks:Map, partial:Map, msgKey, out, decoder }

function talkRunning(id) {
  const t = talks.get(id);
  return !!(t && !t.exited);
}

function dirName(dir) {
  return path.basename(String(dir).replace(/[\\/]+$/, '')) || dir;
}

// 今までに使ったフォルダ: rootCwd||cwd を大文字小文字無視でまとめ、最後に使った順・実在するものだけ 40 件
function usedDirs() {
  const map = new Map();
  for (const r of sessions.values()) {
    const dir = r.rootCwd || r.cwd;
    if (!dir) {
      continue;
    }
    const key = dir.replace(/[\\/]+$/, '').toLowerCase();
    const cur = map.get(key);
    if (!cur) {
      map.set(key, { dir, project: dirName(dir), last: r.end || 0 });
    } else if ((r.end || 0) > cur.last) {
      cur.last = r.end;
    }
  }
  const out = [];
  for (const d of [...map.values()].sort((a, b) => b.last - a.last)) {
    if (out.length >= 40) {
      break;
    }
    if (fs.existsSync(d.dir)) {
      out.push(d);
    }
  }
  return out;
}

function talkTitle(id) {
  const rec = sessions.get(id);
  return mask((rec && (rec.title || rec.firstPrompt)) || '') || '(新しい会話)';
}

function talksResponse() {
  scan(false);
  return {
    talks: [...talks.values()].map((t) => ({
      id: t.id, dir: t.dir, project: dirName(t.dir), title: talkTitle(t.id), startedAt: t.startedAt, exited: t.exited, code: t.code, busy: t.busy, asks: t.asks.size,
    })),
    dirs: usedDirs(),
  };
}

// 承認のときに見せる中身。承認するには何をするのかが見えないといけないので、コマンドもマスクして出す
function askDetail(tool, input) {
  const i = input || {};
  const cut = (s, n) => {
    const t = plain(String(s || ''));
    return t.length > n ? `${t.slice(0, n)}…（長いので省略）` : t;
  };
  switch (tool) {
    case 'Bash':
    case 'PowerShell':
      return cut(i.command, 2000);
    case 'Write':
      return `${cut(i.file_path, 300)}\n${cut(i.content, 600)}`;
    case 'Edit':
      return `${cut(i.file_path, 300)}\n- ${cut(i.old_string, 300)}\n+ ${cut(i.new_string, 300)}`;
    case 'ExitPlanMode':
      return cut(i.plan, 4000);
    case 'AskUserQuestion':
      return '';
    default:
      try {
        return cut(JSON.stringify(i, null, 1), 1200);
      } catch {
        return '';
      }
  }
}

function publicAsk(a) {
  const out = {
    rid: a.rid,
    tool: a.tool,
    desc: clip(mask(plain(a.description || toolLabel(a.tool, a.input))), 200),
    detail: mask(askDetail(a.tool, a.input)),
    canAlways: a.suggestions.length > 0,
  };
  if (a.tool === 'AskUserQuestion' && Array.isArray(a.input.questions)) {
    out.questions = a.input.questions.slice(0, 4).map((q) => ({
      question: mask(plain(q && q.question)),
      header: mask(plain(q && q.header)),
      multiSelect: !!(q && q.multiSelect),
      options: (q && Array.isArray(q.options) ? q.options : []).slice(0, 6).map((o) => ({ label: mask(plain(o && o.label)), description: mask(plain(o && o.description)) })),
    }));
  }
  return out;
}

function talkWrite(t, o) {
  if (!t.exited && t.child.stdin && t.child.stdin.writable) {
    t.child.stdin.write(`${JSON.stringify(o)}\n`);
  }
}

function talkBroadcast(t, ev) {
  for (const res of t.clients) {
    writeEvent(res, ev);
  }
}

function talkHello(t) {
  return {
    t: 'hello', id: t.id, dir: t.dir, model: t.model, busy: t.busy, exited: t.exited, code: t.code,
    asks: [...t.asks.values()].map(publicAsk),
    live: [...t.partial.entries()].map(([k, d]) => ({ k, d: mask(d) })),
  };
}

function talkControl(t, o) {
  const r = o.request || {};
  if (r.subtype === 'can_use_tool') {
    const a = {
      rid: o.request_id, tool: String(r.tool_name || ''), input: r.input && typeof r.input === 'object' ? r.input : {}, toolUseId: r.tool_use_id,
      description: r.description || '', suggestions: Array.isArray(r.permission_suggestions) ? r.permission_suggestions : [],
    };
    t.asks.set(a.rid, a);
    talkBroadcast(t, { t: 'ask', ask: publicAsk(a) });
    return;
  }
  // フックの呼び出しなどは箱庭では扱わないので、待たせないよう断る
  talkWrite(t, { type: 'control_response', response: { subtype: 'error', request_id: o.request_id, error: 'Claude Office では扱いません' } });
}

function talkOut(t, o) {
  switch (o.type) {
    case 'system':
      if (o.subtype === 'init') {
        t.model = o.model || '';
        talkBroadcast(t, { t: 'model', model: t.model });
      }
      return;
    case 'stream_event': {
      const ev = o.event || {};
      if (ev.type === 'message_start') {
        t.msgKey = (ev.message && ev.message.id) || crypto.randomUUID();
      } else if (ev.type === 'content_block_delta' && ev.delta && ev.delta.type === 'text_delta') {
        // 断片だと秘密をマスクしきれないので、ブロックごとに連結した全文をマスクして送る
        const key = `${t.msgKey}:${ev.index}`;
        const full = (t.partial.get(key) || '') + ev.delta.text;
        t.partial.set(key, full);
        talkBroadcast(t, { t: 'text', k: key, d: mask(full) });
      }
      return;
    }
    case 'assistant': {
      const msg = o.message || {};
      for (const b of Array.isArray(msg.content) ? msg.content : []) {
        if (b && b.type === 'tool_use') {
          talkBroadcast(t, { t: 'tool', n: b.name, l: clip(mask(plain(toolLabel(b.name, b.input))), 120) });
        } else if (b && b.type === 'text' && msg.id) {
          // 書き終わった文は記録(会話ログ)に出るので、途中経過は消す
          for (const k of [...t.partial.keys()]) {
            if (k.startsWith(`${msg.id}:`)) {
              t.partial.delete(k);
            }
          }
          talkBroadcast(t, { t: 'textDone', m: msg.id });
        }
      }
      return;
    }
    case 'result':
      t.busy = false;
      t.partial.clear();
      talkBroadcast(t, { t: 'idle', ok: !o.is_error, error: o.is_error ? clip(mask(plain(String(o.result || 'エラー'))), 200) : '' });
      return;
    case 'control_request':
      talkControl(t, o);
      return;
    case 'control_cancel_request':
      if (t.asks.delete(o.request_id)) {
        talkBroadcast(t, { t: 'askDone', rid: o.request_id });
      }
      return;
    default:
      return;
  }
}

function startTalk(body) {
  let id;
  let dir;
  let args;
  if (body.sessionId !== undefined) {
    id = String(body.sessionId);
    if (!UUID_RE.test(id)) {
      return { error: '会話 ID が不正です' };
    }
    if (talkRunning(id)) {
      return { ok: true, id, existing: true };
    }
    scan(true);
    const rec = sessions.get(id);
    if (!rec || rec.transcriptGone) {
      return { error: '元の記録が無い会話は開けないよ（要約のみ）' };
    }
    dir = rec.rootCwd || rec.cwd;
    if (!dir || !fs.existsSync(dir)) {
      return { error: 'フォルダがありません' };
    }
    if (readLive().get(id)) {
      return { error: 'VSCode（またはほかのターミナル）で開いている会話だよ。同時に開くと記録が枝分かれしちゃうから、そっちを閉じてから開いてね' };
    }
    if (chats.has(id)) {
      return { error: '詳細の窓から送った返事を作ってる途中だよ' };
    }
    args = ['--resume', id];
  } else {
    scan(false);
    const want = typeof body.cwd === 'string' ? body.cwd : '';
    const hit = want ? usedDirs().find((d) => norm(d.dir) === norm(want)) : null;
    if (!hit) {
      return { error: '今までに使ったフォルダではありません' };
    }
    dir = hit.dir;
    // 最初の発言の前から会話と結びつくよう、ID はこちらで決めて渡す
    id = crypto.randomUUID();
    args = ['--session-id', id];
  }
  const exe = findClaudeExeFull();
  if (!exe) {
    return { error: 'claude.exe が見つかりません' };
  }
  const extra = String(process.env.CLAUDE_OFFICE_TALK_ARGS || '').split(/\s+/).filter(Boolean);
  const env = cleanEnv(['CLAUDE_CODE_', 'CLAUDE_AGENT_SDK_', 'VSCODE_', 'TERM_PROGRAM'], ['CLAUDECODE', 'CLAUDE_PID', 'CLAUDE_EFFORT', 'MCP_CONNECTION_NONBLOCKING']);
  const all = ['--output-format', 'stream-json', '--verbose', '--input-format', 'stream-json', '--include-partial-messages', '--permission-prompt-tool', 'stdio', ...extra, ...args];
  let child;
  try {
    child = spawn(exe, all, { cwd: dir, env, windowsHide: true, shell: false });
  } catch (e) {
    return { error: `claude を起動できません: ${clip(String((e && e.message) || e), 200)}` };
  }
  const t = {
    id, dir, child, clients: new Set(), startedAt: Date.now(), exited: false, code: null, err: '', busy: false, model: '',
    asks: new Map(), partial: new Map(), msgKey: 'm', out: '', decoder: new StringDecoder('utf8'),
  };
  talks.set(id, t);
  child.stdout.on('data', (c) => {
    const lines = (t.out + t.decoder.write(c)).split('\n');
    t.out = lines.pop() || '';
    for (const line of lines) {
      if (!line.trim()) {
        continue;
      }
      try {
        talkOut(t, JSON.parse(line));
      } catch {
        // JSON でない行は飛ばす
      }
    }
  });
  child.stderr.on('data', (c) => {
    t.err = (t.err + c.toString('utf8')).slice(-4000);
  });
  const finish = (code) => {
    if (t.exited) {
      return;
    }
    t.exited = true;
    t.code = code;
    t.busy = false;
    t.asks.clear();
    const err = code ? clip(mask(plain(t.err)), 300) : '';
    for (const res of t.clients) {
      writeEvent(res, { t: 'exit', code, err });
      res.end();
    }
    t.clients.clear();
    log(`箱庭で話す 終了 code=${code}`);
    // 一覧には 10 分残してから消す
    setTimeout(() => {
      if (talks.get(id) === t) {
        talks.delete(id);
      }
    }, TALK_KEEP_MS).unref();
  };
  child.on('error', () => {
    t.err = t.err || 'claude を起動できません';
    finish(-1);
  });
  child.on('exit', (code) => finish(code));
  child.stdin.on('error', () => {
    // 終わった直後の書き込み
  });
  log(`箱庭で話す 起動 (${args[0]})`);
  return { ok: true, id };
}

function streamTalk(id, req, res) {
  const t = talks.get(id);
  if (!t) {
    sendJson(res, 404, { error: 'not found' });
    return;
  }
  res.writeHead(200, { 'Content-Type': 'application/x-ndjson; charset=utf-8', 'Cache-Control': 'no-cache' });
  writeEvent(res, talkHello(t));
  if (t.exited) {
    writeEvent(res, { t: 'exit', code: t.code, err: t.code ? clip(mask(plain(t.err)), 300) : '' });
    res.end();
    return;
  }
  t.clients.add(res);
  const drop = () => t.clients.delete(res);
  req.on('close', drop);
  res.on('close', drop);
}

function sendTalk(t, text) {
  if (typeof text !== 'string' || !text.trim()) {
    return '本文が空です';
  }
  if (text.length > TALK_TEXT_MAX) {
    return '本文が長すぎます(20,000字まで)';
  }
  talkWrite(t, { type: 'user', message: { role: 'user', content: text }, parent_tool_use_id: null, session_id: '', origin: { kind: 'human' } });
  t.busy = true;
  talkBroadcast(t, { t: 'busy' });
  return null;
}

function answerTalk(t, body) {
  const a = t.asks.get(String(body.rid || ''));
  if (!a) {
    return 'もう答え済みか、取り消された問い合わせです';
  }
  let response;
  if (body.allow) {
    let updatedInput = a.input;
    if (a.tool === 'AskUserQuestion' && body.answers && typeof body.answers === 'object') {
      const answers = {};
      for (const [q, v] of Object.entries(body.answers).slice(0, 8)) {
        answers[String(q).slice(0, 500)] = String(v).slice(0, 2000);
      }
      updatedInput = { ...a.input, answers };
    }
    response = { behavior: 'allow', updatedInput, toolUseID: a.toolUseId };
    if (body.always && a.suggestions.length) {
      response.updatedPermissions = a.suggestions;
    }
  } else {
    response = { behavior: 'deny', message: String(body.message || 'ユーザーが許可しませんでした').slice(0, 2000), toolUseID: a.toolUseId };
  }
  talkWrite(t, { type: 'control_response', response: { subtype: 'success', request_id: a.rid, response } });
  t.asks.delete(a.rid);
  talkBroadcast(t, { t: 'askDone', rid: a.rid });
  return null;
}

function interruptTalk(t) {
  talkWrite(t, { type: 'control_request', request_id: crypto.randomUUID(), request: { subtype: 'interrupt' } });
}

function killAllTalks() {
  for (const t of talks.values()) {
    if (!t.exited) {
      killTree(t.child.pid);
    }
  }
}

// ---------------------------------------------------------------- 通知(notify.json と WinRT トースト)

const NOTIFY_DEFAULTS = {
  enabled: true, done: true, question: true,
  doneText: '✅ {name}：完了したよ', questionText: '❓ {name}：質問があるよ',
  duration: 'short', sound: true, quiet: false, quietFrom: '22:00', quietTo: '08:00', sameMinutes: 10,
};

function normalizeNotify(s) {
  const o = { ...NOTIFY_DEFAULTS };
  const src = s && typeof s === 'object' ? s : {};
  for (const k of ['enabled', 'done', 'question', 'sound', 'quiet']) {
    if (typeof src[k] === 'boolean') {
      o[k] = src[k];
    }
  }
  for (const k of ['doneText', 'questionText']) {
    if (typeof src[k] === 'string') {
      o[k] = src[k].slice(0, 120);
    }
  }
  if (['short', 'long', 'sticky'].includes(src.duration)) {
    o.duration = src.duration;
  }
  for (const k of ['quietFrom', 'quietTo']) {
    if (typeof src[k] === 'string' && /^([01]\d|2[0-3]):[0-5]\d$/.test(src[k])) {
      o[k] = src[k];
    }
  }
  const n = Number(src.sameMinutes);
  if (Number.isFinite(n)) {
    o.sameMinutes = Math.max(0, Math.min(240, Math.round(n)));
  }
  return o;
}

function loadNotify() {
  return normalizeNotify(readJson(NOTIFY_FILE));
}

function saveNotify(settings) {
  const o = normalizeNotify(settings);
  // 手で開いても読みやすいよう CRLF で保存する
  fs.writeFileSync(NOTIFY_FILE, JSON.stringify(o, null, 2).replace(/\n/g, '\r\n'), 'utf8');
  return o;
}

function minutesOf(hhmm) {
  const [h, m] = hhmm.split(':').map(Number);
  return h * 60 + m;
}

// 日またぎ(22:00〜08:00)にも対応する
function inQuiet(s, now) {
  if (!s.quiet) {
    return false;
  }
  const cur = now.getHours() * 60 + now.getMinutes();
  const from = minutesOf(s.quietFrom);
  const to = minutesOf(s.quietTo);
  return from <= to ? cur >= from && cur < to : cur >= from || cur < to;
}

function xmlEscape(s) {
  return String(s).replace(/[<>&"']/g, (c) => ({ '<': '&lt;', '>': '&gt;', '&': '&amp;', '"': '&quot;', "'": '&apos;' }[c]));
}

function showToast(s, kind, rec, live) {
  const name = (live && live.name) || rec.title || projectName(rec);
  const title = rec.title || '';
  const text = (kind === 'question' ? s.questionText : s.doneText).replace(/\{name\}/g, name).replace(/\{title\}/g, title);
  const url = `http://127.0.0.1:${PORT}/?session=${rec.id}`;
  const attrs = [`activationType="protocol"`, `launch="${xmlEscape(url)}"`];
  if (s.duration === 'long') {
    attrs.push('duration="long"');
  }
  if (s.duration === 'sticky') {
    attrs.push('scenario="reminder"');
  }
  const lines = [text, title, lastLine(rec.lastReply)].filter(Boolean).map((l) => `<text>${xmlEscape(clip(mask(l), 200))}</text>`).join('');
  let xml = `<toast ${attrs.join(' ')}><visual><binding template="ToastGeneric">${lines}</binding></visual>`;
  if (!s.sound) {
    xml += '<audio silent="true"/>';
  }
  if (s.duration === 'sticky') {
    xml += `<actions><action content="箱庭で開く" activationType="protocol" arguments="${xmlEscape(url)}"/><action content="閉じる" activationType="system" arguments="dismiss"/></actions>`;
  }
  xml += '</toast>';
  const appId = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe';
  const ps = [
    '[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null',
    '[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null',
    '$x = New-Object Windows.Data.Xml.Dom.XmlDocument',
    `$x.LoadXml('${xml.replace(/'/g, "''")}')`,
    '$t = [Windows.UI.Notifications.ToastNotification]::new($x)',
    `$t.Tag = '${rec.id}'`,
    "$t.Group = 'claude-office'",
    `[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('${appId}').Show($t)`,
  ].join('\n');
  const encoded = Buffer.from(ps, 'utf16le').toString('base64');
  const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-EncodedCommand', encoded], {
    windowsHide: true, stdio: 'ignore', env: cleanEnv(['VSCODE_', 'CLAUDE_CODE_'], ['CLAUDECODE']),
  });
  child.on('error', () => log('トーストを出せませんでした'));
  log(`通知: ${kind}`);
}

const lastNotified = new Map(); // id -> { kind, reply, at }

// Stop フック直後は返事が書き切れていないので1.5秒待ち、在席が busy のままでも idle とみなして判定する
function onHookStop(id) {
  setTimeout(() => {
    scan(true);
    const rec = sessions.get(id);
    if (!rec) {
      return;
    }
    const s = loadNotify();
    if (!s.enabled || inQuiet(s, new Date())) {
      return;
    }
    const live = readLive().get(id);
    const p = progressOf(rec, live, true);
    if (p.k !== 'done' && p.k !== 'question') {
      return;
    }
    if ((p.k === 'done' && !s.done) || (p.k === 'question' && !s.question)) {
      return;
    }
    const prev = lastNotified.get(id);
    if (prev && prev.kind === p.k && prev.reply === rec.lastReply && Date.now() - prev.at < s.sameMinutes * 60000) {
      return;
    }
    lastNotified.set(id, { kind: p.k, reply: rec.lastReply, at: Date.now() });
    showToast(s, p.k, rec, live);
  }, 1500);
}

// ---------------------------------------------------------------- HTTP

const MIME = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8', '.png': 'image/png', '.svg': 'image/svg+xml', '.ico': 'image/x-icon',
};

function sendJson(res, code, obj) {
  const body = JSON.stringify(obj);
  res.writeHead(code, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-cache' });
  res.end(body);
}

function serveStatic(req, res, pathname) {
  const rel = pathname === '/' ? 'index.html' : decodeURIComponent(pathname).replace(/^\/+/, '');
  const file = path.resolve(PUBLIC_DIR, rel);
  if (file !== PUBLIC_DIR && !file.startsWith(PUBLIC_DIR + path.sep)) {
    res.writeHead(403);
    res.end();
    return;
  }
  // no-cache(毎回確認)のまま、変わっていなければ 304 で本文を送らない(three.js など 1MB 超を再読み込みのたびに読まない)
  fs.stat(file, (serr, st) => {
    if (serr || !st.isFile()) {
      res.writeHead(404);
      res.end();
      return;
    }
    const etag = `W/"${st.size.toString(16)}-${Math.floor(st.mtimeMs).toString(16)}"`;
    const headers = { 'Content-Type': MIME[path.extname(file).toLowerCase()] || 'application/octet-stream', 'Cache-Control': 'no-cache', ETag: etag };
    if (req.headers['if-none-match'] === etag) {
      res.writeHead(304, headers);
      res.end();
      return;
    }
    fs.readFile(file, (err, data) => {
      if (err) {
        res.writeHead(404);
        res.end();
        return;
      }
      res.writeHead(200, headers);
      res.end(data);
    });
  });
}

// POST は Content-Type が JSON で、Origin が無いか自分自身のときだけ受ける(他サイトからの CSRF 対策)
function postAllowed(req) {
  const type = String(req.headers['content-type'] || '').split(';')[0].trim().toLowerCase();
  const origin = req.headers.origin;
  return type === 'application/json' && (!origin || ALLOWED_ORIGINS.has(origin));
}

function readBody(req, limit) {
  return new Promise((resolve, reject) => {
    let size = 0;
    const chunks = [];
    req.on('data', (c) => {
      size += c.length;
      if (size > limit) {
        reject(Object.assign(new Error('too large'), { status: 413 }));
        req.destroy();
        return;
      }
      chunks.push(c);
    });
    req.on('end', () => {
      try {
        const text = Buffer.concat(chunks).toString('utf8');
        resolve(text ? JSON.parse(text) : {});
      } catch {
        reject(Object.assign(new Error('bad json'), { status: 400 }));
      }
    });
    req.on('error', reject);
  });
}

async function handle(req, res) {
  const url = new URL(req.url, `http://${HOST}:${PORT}`);
  const p = url.pathname;
  // ターミナルは「claude にキーを送る口」なので、ほかのドメインを 127.0.0.1 に向け直した要求(DNS リバインディング)は受けない
  if (p.startsWith('/api/') && !ALLOWED_HOSTS.has(String(req.headers.host || '').toLowerCase())) {
    sendJson(res, 403, { error: 'forbidden host' });
    return;
  }
  let m;
  if (req.method === 'GET') {
    // /log は /api/session/ の前で判定する(後ろだと ID に /log が付いた扱いで 404 になる)
    if ((m = /^\/api\/session\/([^/]+)\/log$/.exec(p))) {
      const n = Math.max(0, Math.floor(Number(url.searchParams.get('n')) || 0));
      const r = UUID_RE.test(m[1]) ? logResponse(m[1], n, url.searchParams.get('h') || '') : null;
      sendJson(res, r ? 200 : 404, r || { ok: false, error: '元の記録が無いよ（要約のみ）' });
      return;
    }
    if (p === '/api/talks') {
      sendJson(res, 200, talksResponse());
      return;
    }
    if (p === '/api/state') {
      sendJson(res, 200, stateResponse(url.searchParams.get('date'), url.searchParams.get('archive') === '1'));
      return;
    }
    if (p === '/api/sessions') {
      sendJson(res, 200, sessionsResponse());
      return;
    }
    if (p.startsWith('/api/session/')) {
      const id = p.slice('/api/session/'.length);
      const s = UUID_RE.test(id) ? sessionResponse(id) : null;
      sendJson(res, s ? 200 : 404, s || { error: 'not found' });
      return;
    }
    if (p === '/api/account') {
      sendJson(res, 200, accountResponse());
      return;
    }
    if (p === '/api/notify-settings') {
      sendJson(res, 200, { settings: loadNotify(), defaults: NOTIFY_DEFAULTS, file: NOTIFY_FILE });
      return;
    }
    if (p.startsWith('/api/')) {
      sendJson(res, 404, { error: 'not found' });
      return;
    }
    serveStatic(req, res, p);
    return;
  }
  if (req.method !== 'POST') {
    res.writeHead(405);
    res.end();
    return;
  }
  if (!postAllowed(req)) {
    sendJson(res, 403, { error: 'forbidden' });
    return;
  }
  try {
    if (p === '/api/talk/start') {
      const body = await readBody(req, 64 * 1024);
      const r = startTalk(body);
      sendJson(res, r.ok ? 200 : 409, r.ok ? r : { ok: false, error: r.error });
      return;
    }
    if ((m = /^\/api\/talk\/([^/]+)\/(stream|send|answer|interrupt|kill)$/.exec(p))) {
      const body = await readBody(req, 80 * 1024);
      const id = m[1];
      if (m[2] === 'stream') {
        streamTalk(UUID_RE.test(id) ? id : '', req, res);
        return;
      }
      const t = UUID_RE.test(id) ? talks.get(id) : null;
      if (!t) {
        sendJson(res, 404, { ok: false, error: 'not found' });
        return;
      }
      if (t.exited) {
        sendJson(res, 409, { ok: false, error: 'もう終わっています' });
        return;
      }
      let err = null;
      if (m[2] === 'send') {
        err = sendTalk(t, body.text);
      } else if (m[2] === 'answer') {
        err = answerTalk(t, body);
      } else if (m[2] === 'interrupt') {
        interruptTalk(t);
      } else {
        killTree(t.child.pid);
        log('箱庭で話す 終える');
      }
      sendJson(res, err ? 409 : 200, err ? { ok: false, error: err } : { ok: true });
      return;
    }
    if (p === '/api/hook/stop') {
      const body = await readBody(req, 4 * 1024 * 1024);
      sendJson(res, 200, { ok: true });
      if (UUID_RE.test(body.session_id || '')) {
        onHookStop(body.session_id);
      }
      return;
    }
    if ((m = /^\/api\/open\/([^/]+)$/.exec(p))) {
      await readBody(req, 64 * 1024);
      const err = UUID_RE.test(m[1]) ? openInVscode(m[1]) : '会話 ID が不正です';
      sendJson(res, err ? 400 : 200, err ? { error: err } : { ok: true });
      return;
    }
    if ((m = /^\/api\/chat\/([^/]+)\/stop$/.exec(p))) {
      await readBody(req, 64 * 1024);
      const c = UUID_RE.test(m[1]) && chats.get(m[1]);
      if (c) {
        c.stop();
      }
      sendJson(res, 200, { ok: !!c });
      return;
    }
    if ((m = /^\/api\/chat\/([^/]+)$/.exec(p))) {
      const body = await readBody(req, 80 * 1024);
      const id = m[1];
      const err = UUID_RE.test(id) ? chatPrecheck(id, body.text) : '会話 ID が不正です';
      if (err) {
        sendJson(res, 409, { error: err });
        return;
      }
      res.writeHead(200, { 'Content-Type': 'application/x-ndjson; charset=utf-8', 'Cache-Control': 'no-cache' });
      // 開いている会話の受信口へ(別のセッションからの発言として届く)。ページを閉じても送信は止めない
      chatPipe(id, body.text, res);
      return;
    }
    if (p === '/api/notify-settings') {
      const body = await readBody(req, 64 * 1024);
      sendJson(res, 200, { settings: saveNotify(body.settings || body), defaults: NOTIFY_DEFAULTS, file: NOTIFY_FILE });
      return;
    }
    if (p === '/api/notify-test') {
      const body = await readBody(req, 64 * 1024);
      // 保存前の値で出す。時間帯と ON/OFF は見ない
      const s = normalizeNotify(body.settings);
      const kind = body.kind === 'question' ? 'question' : 'done';
      const fake = newRecord('00000000-0000-0000-0000-000000000000', '', '');
      fake.title = 'テスト通知';
      fake.lastReply = kind === 'question' ? 'この内容で進めてよいですか？' : '作業が終わりました。';
      showToast(s, kind, fake, { name: 'テスト' });
      sendJson(res, 200, { ok: true });
      return;
    }
  } catch (e) {
    sendJson(res, e.status || 500, { error: e.status === 413 ? 'too large' : 'bad request' });
    return;
  }
  sendJson(res, 404, { error: 'not found' });
}

// ---------------------------------------------------------------- 起動

module.exports = {
  mask, looksRandom, humanPrompt, toolLabel, endsWithQuestion, progressOf, newRecord, parseLine, normalizeNotify, inQuiet, stripJsonc, projectName, touch,
  renderLogEntry, newLogCache, readLogInto, logPieces, sliceLog, handle, talkOut, sendTalk, answerTalk, publicAsk,
  readIncrement, resumeOf, restoreRecord, initialLoad, loadArchive, saveArchive, stateResponse, sessions,
};

if (require.main === module) {
  loadArchive();
  setInterval(() => saveArchive(false), 60 * 1000);
  const server = http.createServer((req, res) => {
    handle(req, res).catch(() => {
      if (!res.headersSent) {
        sendJson(res, 500, { error: 'server error' });
      }
    });
  });
  // 会話記録が多いと初回の読み込みに 1 分以上かかる。先に待ち受けを始めて、
  // 起動を待つ側(秘書さん等)がポートの開通で「起動した」と分かるようにしてから読む。
  // 読み込みは少しずつ進めるので、その間に来た要求にも応える(読み終えた会話だけが入る)。
  server.listen(PORT, HOST, () => {
    log(`Claude Office: http://${HOST}:${PORT}/ (待ち受け開始、会話記録を読み込み中)`);
    initialLoad().then(() => {
      saveArchive(true);
      log(`会話記録の読み込み完了 (${sessions.size} 件)`);
    }).catch((e) => log(`会話記録の読み込みに失敗: ${e.code || e.message}`));
  });
  const shutdown = () => {
    saveArchive(true);
    // サーバを止めると箱庭で話している claude も終わる(記録はそこまで残る)
    killAllTalks();
    process.exit(0);
  };
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);
  process.on('SIGBREAK', shutdown);
}
