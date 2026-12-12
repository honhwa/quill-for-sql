// Which server and database each SQL document's completion uses, sent to the language server with
// quill/setConnection. Sources, first match wins:
//   1. Quill: Set Connection for This File (kept in workspace state; Windows authentication);
//   2. the live connection of the editor: Azure Data Studio's azdata API, or the mssql extension's
//      exported API (getConnectionString) in VS Code;
//   3. the quill.connections setting (glob patterns, or a default for every SQL file).
// Passwords are never stored or logged. A SQL login's password is only taken from the mssql extension or
// ADS at run time (inside the connection string) and only sent to Quill's own server process.
import * as crypto from 'crypto';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { describeConnectionString } from './connectionString';
import {
  ConnectionStatus,
  ConnectionStatusRequest,
  ListDatabasesRequest,
  SetConnectionNotification,
  SetConnectionParams,
} from './protocol';

/** One entry of the quill.connections setting. */
interface ConfiguredConnection {
  pattern?: string;
  server?: string;
  database?: string;
  encrypt?: boolean;
  trustServerCertificate?: boolean;
}

/** A connection chosen with Quill: Set Connection for This File. */
interface FileConnection {
  server: string;
  database?: string;
}

/**
 * The part of the mssql extension's API Quill uses (ms-mssql.mssql, `IExtension` in its vscode-mssql.d.ts),
 * checked at run time: getConnectionString(connectionUriOrDetails, includePassword?, includeApplicationName?),
 * where the connection URI of a query editor is its document URI.
 */
interface MssqlApi {
  getConnectionString?(connectionUriOrDetails: string, includePassword?: boolean, includeApplicationName?: boolean): Thenable<string>;
}

/** The part of Azure Data Studio's `azdata.connection` namespace Quill uses. */
interface AzdataConnectionApi {
  getConnection(uri: string): Thenable<{ connectionId?: string } | undefined>;
  getConnectionString(connectionId: string, includePassword: boolean): Thenable<string>;
  registerConnectionEventListener(listener: { onConnectionEvent(type: string, ownerUri: string, profile: unknown): void }): void;
}

const FILE_CONNECTIONS_KEY = 'quill.fileConnections';
const LAST_SERVER_KEY = 'quill.lastServer';
/** A live (mssql/ADS) connection is looked up again before a completion request when older than this. */
const FRESH_MS = 2000;
/** The same for a document without a live connection (each lookup is a failed request inside mssql). */
const FRESH_UNCONNECTED_MS = 5000;
/** mssql's New Query opens the editor first and connects it a moment later: look again after this. */
const RECHECK_AFTER_OPEN_MS = 1500;
/** How long a completion request waits for that lookup; it carries on in the background. */
const ENSURE_WAIT_MS = 300;
const SOURCE_TIMEOUT_MS = 3000;
const POLL_MS = 3000;

export class ConnectionTracker implements vscode.Disposable {
  private client: LanguageClient | undefined;
  private readonly sent = new Map<string, string>();
  private readonly checked = new Map<string, number>();
  /** Documents whose last lookup found a live mssql/ADS connection. */
  private readonly live = new Set<string>();
  private readonly inflight = new Map<string, Promise<void>>();
  /** Untitled documents' Set Connection choices: their URIs are reused, so they are not persisted. */
  private readonly untitled = new Map<string, FileConnection>();
  private readonly disposables: vscode.Disposable[] = [];
  private readonly item: vscode.StatusBarItem;
  private readonly azdata = loadAzdata();
  private statusTimer: ReturnType<typeof setTimeout> | undefined;
  private readonly poll: ReturnType<typeof setInterval>;

  constructor(
    private readonly context: vscode.ExtensionContext,
    private readonly output: vscode.OutputChannel,
  ) {
    this.item = vscode.window.createStatusBarItem('quill.connection', vscode.StatusBarAlignment.Right, 100);
    this.item.name = 'Quill SQL connection';
    this.item.command = 'quill.setConnection';

    this.disposables.push(
      this.item,
      vscode.window.onDidChangeActiveTextEditor((editor) => {
        if (!editor || !isSql(editor.document)) {
          this.updateStatus();
          return;
        }
        const document = editor.document;
        void this.sync(document).then(() => {
          this.updateStatus();
          if (this.live.has(key(document))) return;
          setTimeout(() => {
            if (vscode.window.activeTextEditor?.document === document) void this.sync(document);
          }, RECHECK_AFTER_OPEN_MS);
        });
      }),
      vscode.workspace.onDidOpenTextDocument((document) => {
        if (isSql(document)) void this.sync(document);
      }),
      vscode.workspace.onDidCloseTextDocument((document) => this.forget(document)),
      vscode.workspace.onDidChangeConfiguration((e) => {
        if (e.affectsConfiguration('quill.connections')) void this.syncAll(true);
      }),
      vscode.commands.registerCommand('quill.setConnection', () => this.setConnectionForFile()),
    );

    // ADS raises events for its connections; the mssql extension does not, so the active editor is polled.
    try {
      this.azdata?.registerConnectionEventListener({
        onConnectionEvent: (_type, ownerUri) => {
          const document = vscode.workspace.textDocuments.find((d) => d.uri.toString() === ownerUri || d.uri.toString(true) === ownerUri);
          if (document && isSql(document)) void this.sync(document, true).then(() => this.updateStatus());
        },
      });
    } catch (err) {
      this.output.appendLine(`Could not listen for Azure Data Studio connection events: ${message(err)}`);
    }
    this.poll = setInterval(() => {
      const editor = vscode.window.activeTextEditor;
      if (vscode.window.state.focused && editor && isSql(editor.document) && this.due(editor.document)) void this.sync(editor.document);
    }, POLL_MS);
  }

  /** A (new) language client is running: send every open SQL document's connection to it. */
  attach(client: LanguageClient): void {
    this.client = client;
    this.sent.clear();
    this.checked.clear();
    void this.syncAll(true);
  }

  /** Called before a completion request: refreshes the document's connection if it was not checked lately. */
  async ensure(document: vscode.TextDocument): Promise<void> {
    if (!this.due(document)) return;
    await Promise.race([this.sync(document), delay(ENSURE_WAIT_MS)]);
  }

  private due(document: vscode.TextDocument): boolean {
    const k = key(document);
    return Date.now() - (this.checked.get(k) ?? 0) >= (this.live.has(k) ? FRESH_MS : FRESH_UNCONNECTED_MS);
  }

  /** Re-reads the status bar item soon (after a load finished, for example). */
  updateStatus(): void {
    if (this.statusTimer) clearTimeout(this.statusTimer);
    this.statusTimer = setTimeout(() => {
      this.statusTimer = undefined;
      void this.renderStatus();
    }, 100);
  }

  dispose(): void {
    clearInterval(this.poll);
    if (this.statusTimer) clearTimeout(this.statusTimer);
    for (const d of this.disposables) d.dispose();
  }

  // ---------------------------------------------------------------- syncing

  private async syncAll(force: boolean): Promise<void> {
    await Promise.all(vscode.workspace.textDocuments.filter(isSql).map((d) => this.sync(d, force)));
    this.updateStatus();
  }

  private sync(document: vscode.TextDocument, force = false): Promise<void> {
    const k = key(document);
    const running = this.inflight.get(k);
    // A forced sync (after a setting or Set Connection changed) must look again once the running one is done.
    if (running) return force ? running.then(() => this.sync(document, true)) : running;
    const p = this.doSync(document, force)
      .catch((err) => this.output.appendLine(`Quill: looking up the connection of ${document.uri.toString(true)} failed: ${message(err)}`))
      .finally(() => this.inflight.delete(k));
    this.inflight.set(k, p);
    return p;
  }

  private async doSync(document: vscode.TextDocument, force: boolean): Promise<void> {
    const client = this.client;
    if (!client?.isRunning() || document.isClosed) return;
    const params = await this.resolve(document, client);
    this.checked.set(key(document), Date.now());
    if (params.source === 'mssql' || params.source === 'azdata') this.live.add(key(document));
    else this.live.delete(key(document));
    // A hash, so the map never holds a connection string (which can carry a password).
    const fingerprint = crypto.createHash('sha256').update(JSON.stringify(params)).digest('hex');
    if (!force && this.sent.get(key(document)) === fingerprint) return;
    if (!this.sent.has(key(document)) && !params.server && !params.connectionString && !force) {
      // Nothing known yet and nothing to say: the server already treats the document as unconnected.
      this.sent.set(key(document), fingerprint);
      return;
    }
    this.sent.set(key(document), fingerprint);
    await client.sendNotification(SetConnectionNotification, params);
    if (vscode.window.activeTextEditor?.document === document) this.updateStatus();
  }

  private forget(document: vscode.TextDocument): void {
    const k = key(document);
    this.sent.delete(k);
    this.checked.delete(k);
    this.live.delete(k);
  }

  private async resolve(document: vscode.TextDocument, client: LanguageClient): Promise<SetConnectionParams> {
    const uri = client.code2ProtocolConverter.asUri(document.uri);
    const file = this.fileConnection(document);
    if (file) return { uri, server: file.server, database: file.database || undefined, authentication: 'integrated', source: 'file' };

    const live = (await this.fromAzdata(document)) ?? (await this.fromMssql(document));
    if (live) return { uri, ...live };

    const configured = configuredConnection(document);
    if (configured?.server) {
      return {
        uri,
        server: configured.server,
        database: configured.database || undefined,
        authentication: 'integrated',
        encrypt: configured.encrypt,
        trustServerCertificate: configured.trustServerCertificate,
        source: 'settings',
      };
    }
    return { uri };
  }

  // ---------------------------------------------------------------- sources

  private fileConnection(document: vscode.TextDocument): FileConnection | undefined {
    if (document.uri.scheme === 'untitled') return this.untitled.get(document.uri.toString());
    const saved = this.context.workspaceState.get<Record<string, FileConnection>>(FILE_CONNECTIONS_KEY) ?? {};
    return saved[document.uri.toString()];
  }

  private async saveFileConnection(document: vscode.TextDocument, connection: FileConnection | undefined): Promise<void> {
    const k = document.uri.toString();
    if (document.uri.scheme === 'untitled') {
      if (connection) this.untitled.set(k, connection);
      else this.untitled.delete(k);
      return;
    }
    const saved = { ...(this.context.workspaceState.get<Record<string, FileConnection>>(FILE_CONNECTIONS_KEY) ?? {}) };
    if (connection) saved[k] = connection;
    else delete saved[k];
    await this.context.workspaceState.update(FILE_CONNECTIONS_KEY, saved);
  }

  /** Azure Data Studio: the editor's connection profile, then its connection string. */
  private async fromAzdata(document: vscode.TextDocument): Promise<Omit<SetConnectionParams, 'uri'> | undefined> {
    const azdata = this.azdata;
    if (!azdata) return undefined;
    for (const uri of candidateUris(document)) {
      const profile = await withTimeout(azdata.getConnection(uri)).catch(() => undefined);
      if (!profile?.connectionId) continue;
      const id = profile.connectionId;
      return this.fromConnectionString('azdata', (includePassword) => azdata.getConnectionString(id, includePassword));
    }
    return undefined;
  }

  /** VS Code: the mssql extension's connection for the document, if it is connected. */
  private async fromMssql(document: vscode.TextDocument): Promise<Omit<SetConnectionParams, 'uri'> | undefined> {
    const extension = vscode.extensions.getExtension<MssqlApi>('ms-mssql.mssql');
    // Not active means no query window has been connected yet; do not start it from here.
    if (!extension?.isActive) return undefined;
    const api = extension.exports;
    const getConnectionString = api?.getConnectionString;
    if (typeof getConnectionString !== 'function') return undefined;

    // A document mssql has not connected makes getConnectionString fail; that is the "not connected" answer.
    for (const uri of candidateUris(document)) {
      const result = await this.fromConnectionString('mssql', (includePassword) =>
        getConnectionString.call(api, uri, includePassword, false),
      );
      if (result) return result;
    }
    return undefined;
  }

  /**
   * Reads the connection string without the password first. Only a SQL login needs the password, and only
   * then is it asked for again with it (never while LSP message tracing would write it to the log).
   */
  private async fromConnectionString(
    source: string,
    get: (includePassword: boolean) => Thenable<string>,
  ): Promise<Omit<SetConnectionParams, 'uri'> | undefined> {
    const plain = await withTimeout(get(false)).catch(() => undefined);
    if (typeof plain !== 'string' || plain.trim().length === 0) return undefined;
    const info = describeConnectionString(plain);
    let connectionString = plain;
    if (info.sqlLogin) {
      if (traceIsVerbose()) {
        this.logOnce(`trace:${info.server}`, `Quill: not passing the SQL login's password for ${info.server} to the language server while quill.trace.server is "verbose" (the trace would show it). Completion lists keywords only.`);
      } else {
        const withPassword = await withTimeout(get(true)).catch(() => undefined);
        if (typeof withPassword === 'string' && withPassword.length > 0) connectionString = withPassword;
      }
    }
    return {
      server: info.server,
      database: info.database || undefined,
      authentication: info.integrated ? 'integrated' : info.sqlLogin ? 'sqlLogin' : info.authentication,
      user: info.user,
      connectionString,
      source,
    };
  }

  private readonly logged = new Set<string>();
  private logOnce(k: string, text: string): void {
    if (this.logged.has(k)) return;
    this.logged.add(k);
    this.output.appendLine(text);
  }

  // ---------------------------------------------------------------- status bar

  private async renderStatus(): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    const client = this.client;
    if (!editor || !isSql(editor.document) || !client?.isRunning()) {
      this.item.hide();
      return;
    }
    let status: ConnectionStatus | undefined;
    try {
      status = await client.sendRequest(ConnectionStatusRequest, {
        textDocument: client.code2ProtocolConverter.asTextDocumentIdentifier(editor.document),
        position: client.code2ProtocolConverter.asPosition(editor.selection.active),
      });
    } catch {
      status = undefined;
    }
    if (vscode.window.activeTextEditor !== editor) return;
    if (!status) {
      this.item.hide();
      return;
    }

    const where = `${status.server ?? ''}${status.database ? ` / ${status.database}` : ''}`;
    const from = status.source ? ` (from ${sourceName(status.source)})` : '';
    switch (status.state) {
      case 'none':
        this.item.text = '$(database) Quill: no connection';
        this.item.tooltip = 'Quill completion has no connection for this file, so it lists keywords and names from the script only.\n\nClick to set one.';
        break;
      case 'unsupported':
        this.item.text = `$(warning) Quill: ${status.server}`;
        this.item.tooltip = `${where}${from}: ${status.message}`;
        break;
      case 'loading':
        this.item.text = `$(sync~spin) Quill: ${status.database}`;
        this.item.tooltip = `Loading the objects of ${where}${from}...`;
        this.updateStatusLater();
        break;
      case 'failed':
        this.item.text = `$(warning) Quill: ${status.database}`;
        this.item.tooltip = `Could not load the objects of ${where}${from}: ${status.message}\n\nQuill tries again in a minute (or run Quill: Refresh Suggestions).`;
        this.updateStatusLater();
        break;
      case 'excluded':
        this.item.text = `$(database) Quill: ${status.database}`;
        this.item.tooltip = `${where}${from}: excluded from completion (completion.excludedDatabases).`;
        break;
      default:
        this.item.text = `$(database) Quill: ${status.database}`;
        this.item.tooltip = `${where}${from}: ${status.objects} objects, ${status.columns} columns.\n\nClick to change the connection Quill uses for this file.`;
        break;
    }
    this.item.show();
  }

  private updateStatusLater(): void {
    if (this.statusTimer) clearTimeout(this.statusTimer);
    this.statusTimer = setTimeout(() => {
      this.statusTimer = undefined;
      void this.renderStatus();
    }, 1500);
  }

  // ---------------------------------------------------------------- Quill: Set Connection for This File

  private async setConnectionForFile(): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    if (!editor || !isSql(editor.document)) {
      void vscode.window.showInformationMessage('Open a SQL file first.');
      return;
    }
    const document = editor.document;
    const client = this.client;
    const current = this.fileConnection(document);

    type Choice = vscode.QuickPickItem & { action: 'connect' | 'clear' | 'settings' };
    const choices: Choice[] = [
      { label: '$(plug) Connect to a server...', description: 'Windows authentication', action: 'connect' },
    ];
    if (current) {
      choices.push({
        label: '$(close) Stop using this connection',
        description: `${current.server}${current.database ? ` / ${current.database}` : ''}`,
        detail: 'Use the mssql connection or quill.connections again.',
        action: 'clear',
      });
    }
    choices.push({ label: '$(gear) Edit quill.connections', description: 'connections per folder or file pattern', action: 'settings' });
    const choice = await vscode.window.showQuickPick(choices, { placeHolder: 'Connection Quill uses for completion in this file' });
    if (!choice) return;

    if (choice.action === 'settings') {
      await vscode.commands.executeCommand('workbench.action.openSettings', 'quill.connections');
      return;
    }
    if (choice.action === 'clear') {
      await this.saveFileConnection(document, undefined);
      await this.sync(document, true);
      this.updateStatus();
      return;
    }

    const lastServer = this.context.globalState.get<string>(LAST_SERVER_KEY) ?? '.';
    const server = (
      await vscode.window.showInputBox({
        title: 'Quill: Set Connection',
        prompt: 'SQL Server instance (Windows authentication)',
        value: current?.server ?? lastServer,
        ignoreFocusOut: true,
      })
    )?.trim();
    if (!server) return;
    await this.context.globalState.update(LAST_SERVER_KEY, server);

    let databases: string[] = [];
    let error: string | undefined;
    if (client?.isRunning()) {
      const result = await vscode.window.withProgress(
        { location: vscode.ProgressLocation.Window, title: `Quill: reading databases on ${server}` },
        () => Promise.resolve(client.sendRequest(ListDatabasesRequest, { server })).catch((err) => ({ databases: [], error: message(err) })),
      );
      databases = result.databases ?? [];
      error = result.error;
    }

    let database: string | undefined;
    if (databases.length > 0) {
      database = await vscode.window.showQuickPick(databases, {
        title: `Quill: Set Connection - ${server}`,
        placeHolder: 'Database',
        ignoreFocusOut: true,
      });
    } else {
      database = (
        await vscode.window.showInputBox({
          title: `Quill: Set Connection - ${server}`,
          prompt: error ? `Could not list the databases (${error}). Database name:` : 'Database name',
          value: current?.database ?? '',
          ignoreFocusOut: true,
        })
      )?.trim();
    }
    if (database === undefined) return;

    await this.saveFileConnection(document, { server, database: database || undefined });
    await this.sync(document, true);
    this.updateStatus();
  }
}

// ---------------------------------------------------------------- helpers

function isSql(document: vscode.TextDocument): boolean {
  return document.languageId === 'sql';
}

function key(document: vscode.TextDocument): string {
  return document.uri.toString();
}

/** The mssql extension keys connections by uri.toString(true); ADS by uri.toString(). Try both. */
function candidateUris(document: vscode.TextDocument): string[] {
  const a = document.uri.toString(true);
  const b = document.uri.toString();
  return a === b ? [a] : [a, b];
}

/** The first quill.connections entry whose pattern matches the document (an entry without one matches all). */
function configuredConnection(document: vscode.TextDocument): ConfiguredConnection | undefined {
  const entries = vscode.workspace.getConfiguration('quill', document.uri).get<ConfiguredConnection[]>('connections') ?? [];
  const folder = vscode.workspace.getWorkspaceFolder(document.uri);
  for (const entry of entries) {
    if (!entry || typeof entry.server !== 'string' || entry.server.trim().length === 0) continue;
    const pattern = entry.pattern?.trim();
    if (!pattern) return entry;
    // A relative pattern ("reports/**") is relative to the document's workspace folder.
    const relative = folder && !/^(\*\*|\/|[a-zA-Z]:)/.test(pattern);
    const glob: vscode.GlobPattern = relative ? new vscode.RelativePattern(folder, pattern) : pattern;
    if (vscode.languages.match({ pattern: glob }, document) > 0) return entry;
  }
  return undefined;
}

function traceIsVerbose(): boolean {
  const trace = vscode.workspace.getConfiguration('quill').get<unknown>('trace.server');
  if (typeof trace === 'string') return trace === 'verbose';
  if (trace && typeof trace === 'object') return (trace as { verbosity?: string }).verbosity === 'verbose';
  return false;
}

function loadAzdata(): AzdataConnectionApi | undefined {
  try {
    // Only Azure Data Studio provides this module; VS Code throws.
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const azdata = require('azdata') as { connection?: AzdataConnectionApi };
    const connection = azdata?.connection;
    return connection && typeof connection.getConnection === 'function' && typeof connection.getConnectionString === 'function'
      ? connection
      : undefined;
  } catch {
    return undefined;
  }
}

function sourceName(source: string): string {
  switch (source) {
    case 'mssql':
      return 'the mssql extension';
    case 'azdata':
      return 'Azure Data Studio';
    case 'file':
      return 'Quill: Set Connection';
    case 'settings':
      return 'quill.connections';
    default:
      return source;
  }
}

function withTimeout<T>(value: Thenable<T>, ms = SOURCE_TIMEOUT_MS): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('timed out')), ms);
    Promise.resolve(value).then(
      (v) => {
        clearTimeout(timer);
        resolve(v);
      },
      (err) => {
        clearTimeout(timer);
        reject(err);
      },
    );
  });
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function message(err: unknown): string {
  return err instanceof Error ? err.message : String(err);
}
