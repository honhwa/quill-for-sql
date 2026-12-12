// Completion support around the language client. The list itself is standard LSP (textDocument/completion);
// this adds what LSP has no message for:
// - the document's connection is brought up to date before each completion request (ConnectionTracker);
// - quill/refreshCompletion: metadata an incomplete list waited for has arrived, so the list is asked for
//   again if the user is still at the same place;
// - Quill: Expand at Cursor (Tab in SSMS): `*` to the column list, `alter procedure name` to its definition.
//   Completion items for expansions run it after they are accepted.
import * as vscode from 'vscode';
import { LanguageClient, Middleware } from 'vscode-languageclient/node';
import { ConnectionTracker } from './connections';
import { ExpandAtCaretRequest, RefreshCompletionNotification, RefreshMetadataRequest } from './protocol';
import { QuillServer } from './server';
import { StatusReporter } from './status';

/** A refresh only re-opens a list asked for this recently. */
const REFRESH_WITHIN_MS = 20000;

interface IncompleteList {
  uri: string;
  version: number;
  line: number;
  character: number;
  at: number;
}

export interface ExpandArgs {
  /** Say nothing when nothing expands (the command ran after accepting a completion item). */
  quiet?: boolean;
  /** When nothing expands, run the normal Tab instead (for binding the command to Tab). */
  fallbackToTab?: boolean;
}

export class CompletionSupport {
  private incomplete: IncompleteList | undefined;

  constructor(
    private readonly connections: ConnectionTracker,
    private readonly status: StatusReporter,
    private readonly output: vscode.OutputChannel,
  ) {}

  /** Language client middleware: connection first, then the request; remembers incomplete lists. */
  readonly middleware: Middleware = {
    provideCompletionItem: async (document, position, context, token, next) => {
      await this.connections.ensure(document);
      const result = await next(document, position, context, token);
      if (result && !Array.isArray(result) && result.isIncomplete) {
        this.incomplete = { uri: document.uri.toString(), version: document.version, line: position.line, character: position.character, at: Date.now() };
      } else {
        this.incomplete = undefined;
      }
      return result;
    },
  };

  /** Called for each started language client. */
  attach(client: LanguageClient): void {
    client.onNotification(RefreshCompletionNotification, (p) => {
      this.connections.updateStatus();
      const pending = this.incomplete;
      const editor = vscode.window.activeTextEditor;
      if (!pending || !editor || Date.now() - pending.at > REFRESH_WITHIN_MS) return;
      const document = editor.document;
      const caret = editor.selection.active;
      if (client.code2ProtocolConverter.asUri(document.uri) !== p.textDocument.uri || document.uri.toString() !== pending.uri) return;
      if (document.version !== p.textDocument.version || document.version !== pending.version) return;
      if (!editor.selection.isEmpty || caret.line !== p.position.line || caret.character !== p.position.character) return;
      if (caret.line !== pending.line || caret.character !== pending.character) return;
      this.incomplete = undefined;
      void vscode.commands.executeCommand('editor.action.triggerSuggest');
    });
  }

  register(context: vscode.ExtensionContext, server: QuillServer): void {
    context.subscriptions.push(
      vscode.commands.registerCommand('quill.expandAtCursor', async (args?: ExpandArgs) => {
        const client = await server.ready();
        if (!client) return;
        try {
          await this.expandAtCursor(client, args ?? {});
        } catch (err) {
          const text = err instanceof Error ? err.message : String(err);
          this.output.appendLine(`Expand at cursor failed: ${text}`);
          this.status.show(`Expand failed: ${text}`, false);
        }
      }),
      vscode.commands.registerCommand('quill.refreshMetadata', async () => {
        const client = await server.ready();
        if (!client) return;
        await client.sendRequest(RefreshMetadataRequest);
        this.status.show('Suggestions are reloading from the database', true);
        this.connections.updateStatus();
      }),
    );
  }

  private async expandAtCursor(client: LanguageClient, args: ExpandArgs): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    if (!editor || editor.document.languageId !== 'sql' || !editor.selection.isEmpty) {
      if (args.fallbackToTab) await vscode.commands.executeCommand('tab');
      return;
    }
    const document = editor.document;
    await this.connections.ensure(document);
    const version = document.version;
    const caret = editor.selection.active;
    const result = await client.sendRequest(ExpandAtCaretRequest, {
      textDocument: client.code2ProtocolConverter.asTextDocumentIdentifier(document),
      position: client.code2ProtocolConverter.asPosition(caret),
    });
    if (!result) {
      if (args.fallbackToTab) await vscode.commands.executeCommand('tab');
      else if (!args.quiet) this.status.show('Nothing to expand at the cursor (a * in a select list, or alter procedure name)', true);
      return;
    }
    // Typing while the request was in flight makes the edit stale; running the command again redoes it.
    if (document.version !== version || vscode.window.activeTextEditor !== editor) return;

    const edit = client.protocol2CodeConverter.asTextEdit(result.edit);
    const applied = await editor.edit((builder) => builder.replace(edit.range, edit.newText));
    if (!applied) return;
    const target = client.protocol2CodeConverter.asPosition(result.caret);
    editor.selection = new vscode.Selection(target, target);
    editor.revealRange(new vscode.Range(target, target));
  }
}
