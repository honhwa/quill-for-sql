// Quill SQL for VS Code and Azure Data Studio. A thin LSP client: formatting is done by the .NET
// language server (src/Quill.LanguageServer) using the shared Quill engine and settings.
// Uses only the plain vscode API so that it also loads in Azure Data Studio.
import * as vscode from 'vscode';
import { registerCommands } from './commands';
import { QuillServer, SERVER_SETTINGS } from './server';
import { StatusReporter } from './status';

let server: QuillServer | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<void> {
  const output = vscode.window.createOutputChannel('Quill SQL');
  const status = new StatusReporter();
  server = new QuillServer(context, output, status);
  context.subscriptions.push(output, status, server);

  registerCommands(context, server, output, status);
  context.subscriptions.push(
    vscode.workspace.onDidChangeConfiguration((e) => {
      if (SERVER_SETTINGS.some((key) => e.affectsConfiguration(key))) void server?.restart();
    }),
  );

  await server.ready();
}

export async function deactivate(): Promise<void> {
  await server?.stop();
  server = undefined;
}
