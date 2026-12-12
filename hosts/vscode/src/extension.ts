// Quill SQL for VS Code and Azure Data Studio. A thin LSP client: formatting and completion are done by
// the .NET language server (src/Quill.LanguageServer) using the shared Quill engine and settings.
// Uses only the plain vscode API so that it also loads in Azure Data Studio.
import * as vscode from 'vscode';
import { registerCommands } from './commands';
import { CompletionSupport } from './completion';
import { ConnectionTracker } from './connections';
import { QuillServer, SERVER_SETTINGS } from './server';
import { StatusReporter } from './status';

let server: QuillServer | undefined;

export async function activate(context: vscode.ExtensionContext): Promise<void> {
  const output = vscode.window.createOutputChannel('Quill SQL');
  const status = new StatusReporter();
  const connections = new ConnectionTracker(context, output);
  const completion = new CompletionSupport(connections, status, output);
  server = new QuillServer(context, output, status, {
    middleware: completion.middleware,
    started: (client) => {
      completion.attach(client);
      connections.attach(client);
    },
  });
  context.subscriptions.push(output, status, connections, server);

  registerCommands(context, server, output, status);
  completion.register(context, server);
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
