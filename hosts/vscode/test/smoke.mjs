// Protocol smoke test for the Quill language server.
//
// Spawns the published server, drives it over stdio with Content-Length framed JSON-RPC (no LSP
// library, so the framing itself is tested too), and checks that every response is well-formed:
// lifecycle, document sync, formatting, range and on-type formatting, quill/* requests, settings
// reload, and error handling (bad JSON, bad params, unknown methods) without the server dying.
//
// Usage, from hosts/vscode:
//   node test/smoke.mjs [--dotnet <dotnet>] [--server <dll>] [--verbose]
//     --dotnet   dotnet executable (default: $QUILL_DOTNET or "dotnet")
//     --server   server dll relative to hosts/vscode (default: server/Quill.LanguageServer.dll)
//     --verbose  print the server's stderr log at the end
//
// The server gets a scratch settings directory (test/.smoke-settings), never the real one. Paths
// handed to the server are relative to hosts/vscode, so a Windows dotnet.exe started from WSL works.

import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const option = (name, fallback) => {
  const i = args.indexOf(name);
  return i >= 0 && i + 1 < args.length ? args[i + 1] : fallback;
};
const dotnet = option('--dotnet', process.env.QUILL_DOTNET || 'dotnet');
const serverDll = option('--server', 'server/Quill.LanguageServer.dll');
const verbose = args.includes('--verbose');
const settingsDirRel = 'test/.smoke-settings';
const settingsDir = path.join(root, settingsDirRel);

// ---------------------------------------------------------------- checks

let failures = 0;
let warnings = 0;
function check(name, ok, detail) {
  if (!ok) failures++;
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail !== undefined ? `  ${typeof detail === 'string' ? detail : JSON.stringify(detail)}` : ''}`);
}
function warn(name, detail) {
  warnings++;
  console.log(`WARN  ${name}${detail ? `  ${detail}` : ''}`);
}

const isUInt = (n) => Number.isInteger(n) && n >= 0;
const isPosition = (p) => p && isUInt(p.line) && isUInt(p.character);
const isRange = (r) =>
  r && isPosition(r.start) && isPosition(r.end) &&
  (r.start.line < r.end.line || (r.start.line === r.end.line && r.start.character <= r.end.character));
const isTextEditArray = (x) => Array.isArray(x) && x.every((e) => e && isRange(e.range) && typeof e.newText === 'string');
const isError = (msg, code) => msg.error && Number.isInteger(msg.error.code) && typeof msg.error.message === 'string' && (code === undefined || msg.error.code === code);

/** Applies LSP edits (UTF-16 positions, \n \r\n \r line breaks), as a client would. */
function applyEdits(text, edits) {
  const starts = [0];
  for (let i = 0; i < text.length; i++) {
    if (text[i] === '\r' && text[i + 1] === '\n') i++;
    if (text[i] === '\n' || text[i] === '\r') starts.push(i + 1);
  }
  const offset = (p) => (p.line >= starts.length ? text.length : Math.min(starts[p.line] + p.character, p.line + 1 < starts.length ? starts[p.line + 1] : text.length));
  const sorted = [...edits].sort((a, b) => offset(b.range.start) - offset(a.range.start));
  for (const e of sorted) text = text.slice(0, offset(e.range.start)) + e.newText + text.slice(offset(e.range.end));
  return text;
}

// ---------------------------------------------------------------- connection

class Connection {
  constructor(child) {
    this.child = child;
    this.nextId = 1;
    this.pending = new Map();
    this.notifications = [];
    this.allNotifications = [];
    this.nullIdResponses = [];
    this.malformed = [];
    this.buffer = Buffer.alloc(0);
    child.stdout.on('data', (chunk) => this.onData(chunk));
  }

  onData(chunk) {
    this.buffer = Buffer.concat([this.buffer, chunk]);
    for (;;) {
      const headerEnd = this.buffer.indexOf('\r\n\r\n');
      if (headerEnd < 0) return;
      const header = this.buffer.subarray(0, headerEnd).toString('ascii');
      const match = /^Content-Length: (\d+)$/im.exec(header);
      if (!match) {
        this.malformed.push(`bad header: ${header}`);
        this.buffer = this.buffer.subarray(headerEnd + 4);
        continue;
      }
      const start = headerEnd + 4;
      const length = Number(match[1]);
      if (this.buffer.length < start + length) return;
      const body = this.buffer.subarray(start, start + length).toString('utf8');
      this.buffer = this.buffer.subarray(start + length);
      let msg;
      try {
        msg = JSON.parse(body);
      } catch {
        this.malformed.push(`bad JSON: ${body}`);
        continue;
      }
      this.onMessage(msg);
    }
  }

  onMessage(msg) {
    if (msg.jsonrpc !== '2.0') this.malformed.push(`missing jsonrpc 2.0: ${JSON.stringify(msg)}`);
    if (typeof msg.method === 'string') {
      if ('id' in msg) this.malformed.push(`unexpected server request: ${msg.method}`);
      else {
        this.notifications.push(msg);
        this.allNotifications.push(msg);
      }
      return;
    }
    const hasResult = 'result' in msg;
    const hasError = 'error' in msg;
    if (hasResult === hasError) this.malformed.push(`response needs exactly one of result/error: ${JSON.stringify(msg)}`);
    if (msg.id === null) {
      this.nullIdResponses.push(msg);
      return;
    }
    const waiter = this.pending.get(msg.id);
    if (!waiter) {
      this.malformed.push(`response for unknown id ${msg.id}`);
      return;
    }
    this.pending.delete(msg.id);
    waiter(msg);
  }

  write(body) {
    const bytes = Buffer.from(body, 'utf8');
    this.child.stdin.write(`Content-Length: ${bytes.length}\r\n\r\n`);
    this.child.stdin.write(bytes);
  }

  /** Sends a request and resolves with the whole response message. */
  request(method, params) {
    const id = this.nextId++;
    const message = { jsonrpc: '2.0', id, method };
    if (params !== undefined) message.params = params;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`${method}: no response within 20 s`));
      }, 20000);
      this.pending.set(id, (msg) => {
        clearTimeout(timer);
        resolve(msg);
      });
      this.write(JSON.stringify(message));
    });
  }

  notify(method, params) {
    this.write(JSON.stringify({ jsonrpc: '2.0', method, params }));
  }

  /** Waits until a notification matching the predicate arrives (or was already received). */
  async waitForNotification(predicate, timeoutMs) {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      const found = this.notifications.find(predicate);
      if (found) return found;
      await sleep(50);
    }
    return undefined;
  }
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------------------------------------------------------------- setup

fs.rmSync(settingsDir, { recursive: true, force: true });
fs.mkdirSync(path.join(settingsDir, 'profiles'), { recursive: true });
const writeSettings = (json) => fs.writeFileSync(path.join(settingsDir, 'settings.json'), json);
writeSettings(`{
  // comments and trailing commas are allowed
  "formatting": { "formatOnSemicolon": true, },
}
`);

console.log(`Server: ${dotnet} ${serverDll} (cwd ${root})`);
const child = spawn(dotnet, [serverDll, '--stdio', '--verbose'], { cwd: root, stdio: ['pipe', 'pipe', 'pipe'] });
let stderr = '';
child.stderr.on('data', (d) => (stderr += d.toString()));
const exited = new Promise((resolve) => child.on('exit', (code) => resolve(code)));
child.on('error', (err) => {
  console.error(`Could not start the server: ${err.message}`);
  process.exit(2);
});
const lsp = new Connection(child);

const uri = 'file:///c%3A/temp/smoke%20test.sql';
// CRLF line breaks, a non-BMP character (two UTF-16 code units) and a GO batch separator.
const lines = [
  'select a, b from dbo.t where x = 1;',
  "SELECT N'café \u{1F600}' AS e, c FROM dbo.u WHERE c > 2;",
  'GO',
  'update t set a = 1 where id = 2;',
  '',
];
let text = lines.join('\r\n');

try {
  // ---------------------------------------------------------------- lifecycle
  let r = await lsp.request('textDocument/formatting', { textDocument: { uri } });
  check('request before initialize -> ServerNotInitialized (-32002)', isError(r, -32002), r.error);

  r = await lsp.request('initialize', {
    processId: process.pid,
    clientInfo: { name: 'quill-smoke-test', version: '1' },
    rootUri: null,
    capabilities: {},
    initializationOptions: { settingsDirectory: settingsDirRel },
  });
  const caps = r.result?.capabilities;
  check('initialize returns capabilities', !!caps, r.error);
  check('  textDocumentSync {openClose: true, change: 1}', caps?.textDocumentSync?.openClose === true && caps?.textDocumentSync?.change === 1, caps?.textDocumentSync);
  check('  documentFormattingProvider', caps?.documentFormattingProvider === true);
  check('  documentRangeFormattingProvider', caps?.documentRangeFormattingProvider === true);
  check('  documentOnTypeFormattingProvider ";"', caps?.documentOnTypeFormattingProvider?.firstTriggerCharacter === ';', caps?.documentOnTypeFormattingProvider);
  check('  serverInfo', r.result?.serverInfo?.name === 'Quill', r.result?.serverInfo);

  r = await lsp.request('initialize', { processId: null, rootUri: null, capabilities: {} });
  check('second initialize -> InvalidRequest (-32600)', isError(r, -32600), r.error);

  lsp.notify('initialized', {});
  lsp.notify('$/setTrace', { value: 'off' }); // unknown notification: ignored

  // ---------------------------------------------------------------- quill/settingsInfo
  r = await lsp.request('quill/settingsInfo');
  let info = r.result;
  check('quill/settingsInfo', info && ['directory', 'settingsPath', 'profilePath', 'activeProfile'].every((k) => typeof info[k] === 'string') && 'lastError' in info, info);
  check('  uses the settings directory from initializationOptions', /[\\/]\.smoke-settings$/.test(info?.directory ?? ''), info?.directory);
  check('  no settings error', info?.lastError === null, info?.lastError);

  // ---------------------------------------------------------------- document sync + formatting
  lsp.notify('textDocument/didOpen', { textDocument: { uri, languageId: 'sql', version: 1, text } });

  r = await lsp.request('textDocument/formatting', { textDocument: { uri }, options: { tabSize: 4, insertSpaces: true } });
  check('textDocument/formatting -> TextEdit[]', isTextEditArray(r.result), r.error ?? r.result);
  if (isTextEditArray(r.result)) console.log(`      ${r.result.length} edit(s); formatted text: ${JSON.stringify(applyEdits(text, r.result))}`);

  // Line 1 contains the surrogate pair; select the whole line like VSCodeVim's == does.
  r = await lsp.request('textDocument/rangeFormatting', {
    textDocument: { uri },
    range: { start: { line: 1, character: 0 }, end: { line: 1, character: lines[1].length } },
    options: { tabSize: 4, insertSpaces: true },
  });
  check('textDocument/rangeFormatting -> TextEdit[]', isTextEditArray(r.result), r.error ?? r.result);

  r = await lsp.request('textDocument/onTypeFormatting', {
    textDocument: { uri },
    position: { line: 0, character: lines[0].length }, // just after the ';'
    ch: ';',
    options: { tabSize: 4, insertSpaces: true },
  });
  check('textDocument/onTypeFormatting ";" -> TextEdit[]', isTextEditArray(r.result), r.error ?? r.result);

  r = await lsp.request('quill/formatStatement', { textDocument: { uri }, position: { line: 3, character: 3 } });
  check('quill/formatStatement -> TextEdit[]', isTextEditArray(r.result), r.error ?? r.result);

  // Full-text didChange, then format the new text.
  text = text.replace('select a, b', 'select a, b, c');
  lsp.notify('textDocument/didChange', { textDocument: { uri, version: 2 }, contentChanges: [{ text }] });
  r = await lsp.request('textDocument/formatting', { textDocument: { uri }, options: { tabSize: 4, insertSpaces: true } });
  check('formatting after didChange -> TextEdit[]', isTextEditArray(r.result), r.error ?? r.result);

  const statuses = lsp.notifications.filter((n) => n.method === 'quill/status');
  check('quill/status notifications {message, success}', statuses.length >= 4 && statuses.every((n) => typeof n.params?.message === 'string' && typeof n.params?.success === 'boolean'), statuses.map((n) => n.params));

  // ---------------------------------------------------------------- error handling
  r = await lsp.request('quill/noSuchMethod', {});
  check('unknown request -> MethodNotFound (-32601)', isError(r, -32601), r.error);

  r = await lsp.request('textDocument/formatting');
  check('missing params -> InvalidParams (-32602)', isError(r, -32602), r.error);

  r = await lsp.request('textDocument/formatting', { textDocument: 42 });
  check('wrong param types -> InvalidParams (-32602)', isError(r, -32602), r.error);

  r = await lsp.request('textDocument/rangeFormatting', { textDocument: { uri } });
  check('rangeFormatting without range -> InvalidParams (-32602)', isError(r, -32602), r.error);

  r = await lsp.request('textDocument/formatting', { textDocument: { uri: 'file:///not/open.sql' } });
  check('document not open -> RequestFailed (-32803)', isError(r, -32803), r.error);

  lsp.write('{"jsonrpc": "2.0", "id": 999, "method": ');
  const deadline = Date.now() + 5000;
  while (lsp.nullIdResponses.length === 0 && Date.now() < deadline) await sleep(50);
  check('malformed JSON -> ParseError (-32700) with id null', lsp.nullIdResponses.some((m) => isError(m, -32700)), lsp.nullIdResponses);

  r = await lsp.request('quill/settingsInfo');
  check('server still serving after errors', !!r.result, r.error);

  // ---------------------------------------------------------------- reload
  writeSettings('{ "formatting": { "activeProfile": ');
  r = await lsp.request('quill/reload');
  check('quill/reload with broken settings.json -> lastError set', typeof r.result?.lastError === 'string', r.result ?? r.error);
  if (r.result?.lastError) console.log(`      lastError: ${r.result.lastError}`);

  fs.writeFileSync(path.join(settingsDir, 'profiles', 'Smoke.json'), '{ "name": "Smoke" }\n');
  writeSettings('{ "formatting": { "activeProfile": "Smoke", "formatOnSemicolon": true } }\n');
  r = await lsp.request('quill/reload');
  info = r.result;
  check('quill/reload with fixed settings.json -> profile Smoke, no error', info?.activeProfile === 'Smoke' && info?.lastError === null && /Smoke\.json$/.test(info?.profilePath ?? ''), info ?? r.error);

  // Hot reload through the file watcher (soft check: depends on file-change events reaching the server).
  lsp.notifications.length = 0;
  writeSettings('{ "formatting": { "activeProfile": "Default" } }\n');
  const reloaded = await lsp.waitForNotification((n) => n.method === 'quill/status' && /profile Default/.test(n.params?.message ?? ''), 5000);
  if (reloaded) check('file watcher reloads settings on change', true, reloaded.params);
  else warn('file watcher reload not seen within 5 s', '(file-change events may not cross the WSL boundary)');

  r = await lsp.request('textDocument/onTypeFormatting', {
    textDocument: { uri },
    position: { line: 0, character: text.split('\r\n')[0].length },
    ch: ';',
    options: { tabSize: 4, insertSpaces: true },
  });
  check('onTypeFormatting with formatOnSemicolon off -> []', reloaded ? Array.isArray(r.result) && r.result.length === 0 : isTextEditArray(r.result), r.result ?? r.error);

  // Keyword case while typing (formatWordsWhileTyping, on by default): the space after "SELECT" lowers it.
  check('  onTypeFormatting also triggers on space', caps?.documentOnTypeFormattingProvider?.moreTriggerCharacter?.includes(' '), caps?.documentOnTypeFormattingProvider);
  const typedUri = 'file:///c%3A/temp/typed.sql';
  const typed = 'SELECT a FROM ';
  lsp.notify('textDocument/didOpen', { textDocument: { uri: typedUri, languageId: 'sql', version: 1, text: typed } });
  r = await lsp.request('textDocument/onTypeFormatting', {
    textDocument: { uri: typedUri },
    position: { line: 0, character: typed.length },
    ch: ' ',
    options: { tabSize: 4, insertSpaces: true },
  });
  check('onTypeFormatting " " after a keyword -> keyword case edit', isTextEditArray(r.result) && applyEdits(typed, r.result) === 'SELECT a from ', r.result ?? r.error);
  lsp.notify('textDocument/didClose', { textDocument: { uri: typedUri } });

  lsp.notify('textDocument/didClose', { textDocument: { uri } });
  r = await lsp.request('textDocument/formatting', { textDocument: { uri } });
  check('formatting after didClose -> RequestFailed', isError(r, -32803), r.error);

  // ---------------------------------------------------------------- shutdown
  r = await lsp.request('shutdown');
  check('shutdown -> result null', 'result' in r && r.result === null, r);

  r = await lsp.request('quill/settingsInfo');
  check('request after shutdown -> InvalidRequest (-32600)', isError(r, -32600), r.error);

  lsp.notify('exit');
  const code = await Promise.race([exited, sleep(10000).then(() => 'timeout')]);
  check('exit -> process exits with code 0', code === 0, code);

  check('every message from the server was well-formed', lsp.malformed.length === 0, lsp.malformed);

  const logs = lsp.allNotifications.filter((n) => n.method === 'window/logMessage');
  if (logs.length) console.log(`      window/logMessage: ${JSON.stringify(logs.map((n) => n.params))}`);
} catch (err) {
  failures++;
  console.log(`FAIL  ${err.stack ?? err}`);
  child.kill();
} finally {
  fs.rmSync(settingsDir, { recursive: true, force: true });
}

if (verbose || failures) console.log(`\n--- server stderr ---\n${stderr.trimEnd()}`);
console.log(`\n${failures === 0 ? 'OK' : `${failures} FAILED`}${warnings ? `, ${warnings} warning(s)` : ''}`);
process.exit(failures === 0 ? 0 : 1);
