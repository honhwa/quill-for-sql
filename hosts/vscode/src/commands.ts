import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { EnsureSettingsFileRequest, FormatStatementRequest, ReloadRequest, SettingsInfoRequest } from './protocol';
import { QuillServer } from './server';
import { openSettingsWindow } from './settingsWindow';
import { StatusReporter } from './status';

export function registerCommands(
  context: vscode.ExtensionContext,
  server: QuillServer,
  output: vscode.OutputChannel,
  status: StatusReporter,
): void {
  // Runs a command against the server; failures go to the status bar and the log instead of a popup.
  const withClient = (name: string, action: (client: LanguageClient) => Promise<void>) => async () => {
    const client = await server.ready();
    if (!client) return;
    try {
      await action(client);
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      output.appendLine(`${name} failed: ${message}`);
      status.show(`${name} failed: ${message}`, false);
    }
  };

  context.subscriptions.push(
    vscode.commands.registerCommand('quill.formatStatement', withClient('Format statement', formatStatement)),
    vscode.commands.registerCommand('quill.openSettingsWindow', withClient('Open Quill Settings', (client) => openSettingsWindow(context, client))),
    vscode.commands.registerCommand('quill.openSettings', withClient('Open settings', openSettings)),
    vscode.commands.registerCommand('quill.openProfile', withClient('Open profile', openProfile)),
    // The server reports the outcome of a reload with quill/status.
    vscode.commands.registerCommand('quill.reload', withClient('Reload settings', async (client) => {
      await client.sendRequest(ReloadRequest);
    })),
    vscode.commands.registerCommand('quill.showLog', () => output.show(true)),
  );
}

async function formatStatement(client: LanguageClient): Promise<void> {
  const editor = vscode.window.activeTextEditor;
  if (!editor || editor.document.languageId !== 'sql') return;

  const document = editor.document;
  const version = document.version;
  const edits = await client.sendRequest(FormatStatementRequest, {
    textDocument: client.code2ProtocolConverter.asTextDocumentIdentifier(document),
    position: client.code2ProtocolConverter.asPosition(editor.selection.active),
  });
  if (!edits || edits.length === 0) return;
  // Typing while the request was in flight makes the edit stale; the user can simply run it again.
  if (document.version !== version) return;

  const converted = await client.protocol2CodeConverter.asTextEdits(edits);
  if (!converted || converted.length === 0) return;
  const workspaceEdit = new vscode.WorkspaceEdit();
  workspaceEdit.set(document.uri, converted);
  await vscode.workspace.applyEdit(workspaceEdit);
}

async function openSettings(client: LanguageClient): Promise<void> {
  const info = await client.sendRequest(EnsureSettingsFileRequest);
  await openJson(info.settingsPath);
}

async function openProfile(client: LanguageClient): Promise<void> {
  const info = await client.sendRequest(SettingsInfoRequest);
  if (await exists(info.profilePath)) {
    await openJson(info.profilePath);
    return;
  }
  void vscode.window.showInformationMessage(
    `Profile "${info.activeProfile}" has no file (${info.profilePath}), so it uses the built-in defaults. Opening settings.json instead.`,
  );
  await openSettings(client);
}

async function openJson(file: string): Promise<void> {
  const document = await vscode.workspace.openTextDocument(vscode.Uri.file(file));
  // Quill's JSON allows comments and trailing commas.
  const shown = document.languageId === 'json' ? await vscode.languages.setTextDocumentLanguage(document, 'jsonc') : document;
  await vscode.window.showTextDocument(shown, { preview: false });
}

async function exists(file: string): Promise<boolean> {
  try {
    await vscode.workspace.fs.stat(vscode.Uri.file(file));
    return true;
  } catch {
    return false;
  }
}
