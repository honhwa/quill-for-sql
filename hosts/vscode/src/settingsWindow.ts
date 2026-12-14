import { spawn } from 'child_process';
import * as crypto from 'crypto';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { SettingsInfoRequest } from './protocol';

/**
 * Quill: Settings... opens Quill Settings (QuillSettings.exe, Windows only) on its Formatting page, with the active
 * SQL editor's selection (or the whole file) as the preview's SQL, VS Code's light or dark look and the editor font.
 * It edits the same settings directory the language server watches, so saved changes reload on their own.
 */
export async function openSettingsWindow(context: vscode.ExtensionContext, client: LanguageClient): Promise<void> {
  if (process.platform !== 'win32') {
    void vscode.window.showInformationMessage('Quill Settings is a Windows app. Use Quill: Open Settings (settings.json) instead.');
    return;
  }
  const configured = vscode.workspace.getConfiguration('quill').get<string>('settingsAppPath')?.trim();
  const exe = configured || context.asAbsolutePath(path.join('server', 'settings', 'QuillSettings.exe'));
  if (!fs.existsSync(exe)) {
    void vscode.window.showErrorMessage(`Quill Settings not found at ${exe}. Set quill.settingsAppPath to QuillSettings.exe.`);
    return;
  }

  const info = await client.sendRequest(SettingsInfoRequest);
  const args = ['--page', 'formatting', '--host', 'VS Code', '--settings-dir', info.directory];

  const editor = vscode.window.activeTextEditor;
  if (editor && editor.document.languageId === 'sql') {
    const selected = editor.selections.filter((s) => !s.isEmpty).map((s) => editor.document.getText(s)).join('\n');
    const sql = selected.trim().length > 0 ? selected : editor.document.getText();
    if (sql.trim().length > 0 && sql.length <= 2_000_000) {
      // QuillSettings.exe deletes it once read (it is in the temp folder).
      const folder = path.join(os.tmpdir(), 'Quill');
      fs.mkdirSync(folder, { recursive: true });
      const file = path.join(folder, `settings-sample-${crypto.randomBytes(8).toString('hex')}.sql`);
      fs.writeFileSync(file, sql, 'utf8');
      args.push('--sample', file);
    }
  }

  const kind = vscode.window.activeColorTheme.kind;
  const dark = kind === vscode.ColorThemeKind.Dark || kind === vscode.ColorThemeKind.HighContrast;
  args.push('--theme', dark ? 'dark' : 'light');

  const editorConfig = vscode.workspace.getConfiguration('editor');
  const family = (editorConfig.get<string>('fontFamily') ?? '').split(',')[0]?.trim().replace(/^['"]|['"]$/g, '');
  if (family) args.push('--font', family);
  const size = editorConfig.get<number>('fontSize');
  if (size && size > 0) args.push('--font-size', String(size));

  const child = spawn(exe, args, { detached: true, stdio: 'ignore', windowsHide: false });
  child.on('error', (err) => void vscode.window.showErrorMessage(`Quill Settings could not start: ${err.message}`));
  child.unref();
}
