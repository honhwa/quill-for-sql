import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import {
  Executable,
  LanguageClient,
  LanguageClientOptions,
  Middleware,
  RevealOutputChannelOn,
  TransportKind,
} from 'vscode-languageclient/node';
import { StatusNotification } from './protocol';
import { StatusReporter } from './status';

/** What other parts of the extension add to each language client (completion, connections). */
export interface ClientHooks {
  middleware?: Middleware;
  /** Called after each (re)start, once the client is running. */
  started?(client: LanguageClient): void;
}

/** Settings that require a server restart when they change. */
export const SERVER_SETTINGS = ['quill.settingsDirectory', 'quill.serverPath', 'quill.dotnetPath'];

/** Owns the language client: starts the .NET server on demand and restarts it when its settings change. */
export class QuillServer implements vscode.Disposable {
  private client: LanguageClient | undefined;
  private starting: Promise<LanguageClient | undefined> | undefined;

  constructor(
    private readonly context: vscode.ExtensionContext,
    private readonly output: vscode.OutputChannel,
    private readonly status: StatusReporter,
    private readonly hooks: ClientHooks = {},
  ) {}

  /** The running client, starting the server if needed; undefined (after telling the user) if it cannot start. */
  ready(): Promise<LanguageClient | undefined> {
    if (this.client?.isRunning()) return Promise.resolve(this.client);
    this.starting ??= this.start().finally(() => (this.starting = undefined));
    return this.starting;
  }

  async restart(): Promise<void> {
    await this.stop();
    await this.ready();
  }

  async stop(): Promise<void> {
    const client = this.client;
    this.client = undefined;
    if (!client) return;
    try {
      await client.dispose();
    } catch (err) {
      this.output.appendLine(`Stopping the language server failed: ${err}`);
    }
  }

  dispose(): void {
    void this.stop();
  }

  private async start(): Promise<LanguageClient | undefined> {
    await this.stop();
    const config = vscode.workspace.getConfiguration('quill');
    const executable = this.resolveExecutable(config);
    const commandLine = [executable.command, ...(executable.args ?? [])].join(' ');

    const serverPath = executable.args?.[0] ?? executable.command;
    if (!fs.existsSync(serverPath) && path.isAbsolute(serverPath)) {
      this.reportStartFailure(`Quill language server not found at ${serverPath}. Reinstall the extension or set quill.serverPath.`);
      return undefined;
    }

    const clientOptions: LanguageClientOptions = {
      // The mssql extension's language id; no scheme, so untitled query windows are included.
      documentSelector: [{ language: 'sql' }],
      initializationOptions: {
        settingsDirectory: config.get<string>('settingsDirectory')?.trim() || undefined,
      },
      outputChannel: this.output,
      revealOutputChannelOn: RevealOutputChannelOn.Never,
      middleware: this.hooks.middleware,
    };

    const client = new LanguageClient('quill', 'Quill SQL', { run: executable, debug: executable }, clientOptions);
    client.onNotification(StatusNotification, (p) => this.status.show(p.message, p.success));

    this.output.appendLine(`Starting ${commandLine}`);
    try {
      await client.start();
    } catch (err) {
      void client.dispose().catch(() => undefined);
      this.reportStartFailure(
        `Quill could not start its language server (${commandLine}): ${err instanceof Error ? err.message : err}. ` +
          'It needs the .NET 8 (or newer) runtime; set quill.dotnetPath if dotnet is not on PATH.',
      );
      return undefined;
    }

    this.client = client;
    try {
      this.hooks.started?.(client);
    } catch (err) {
      this.output.appendLine(`Quill: setting up the language client failed: ${err instanceof Error ? err.message : err}`);
    }
    return client;
  }

  private resolveExecutable(config: vscode.WorkspaceConfiguration): Executable {
    const configured = config.get<string>('serverPath')?.trim();
    const serverPath = configured
      ? expandHome(configured)
      : this.context.asAbsolutePath(path.join('server', 'Quill.LanguageServer.dll'));

    if (/\.dll$/i.test(serverPath)) {
      const dotnet = expandHome(config.get<string>('dotnetPath')?.trim() || 'dotnet');
      return { command: dotnet, args: [serverPath], transport: TransportKind.stdio };
    }
    return { command: serverPath, args: [], transport: TransportKind.stdio };
  }

  private reportStartFailure(message: string): void {
    this.output.appendLine(message);
    this.status.show('Language server not running', false);
    void vscode.window.showErrorMessage(message, 'Open Settings', 'Show Log').then((choice) => {
      if (choice === 'Open Settings') void vscode.commands.executeCommand('workbench.action.openSettings', 'quill.');
      if (choice === 'Show Log') this.output.show(true);
    });
  }
}

function expandHome(p: string): string {
  return p === '~' || p.startsWith('~/') || p.startsWith('~\\') ? path.join(os.homedir(), p.slice(1)) : p;
}
