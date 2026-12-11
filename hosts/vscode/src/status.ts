import * as vscode from 'vscode';

const SUCCESS_MS = 4000;
const MAX_TEXT = 80;

/**
 * Status bar item for quill/status messages. Successes show for a few seconds; errors stay until the
 * next success, and clicking one opens the log.
 */
export class StatusReporter implements vscode.Disposable {
  private readonly item: vscode.StatusBarItem;
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    this.item = vscode.window.createStatusBarItem('quill.status', vscode.StatusBarAlignment.Left, 0);
    this.item.name = 'Quill SQL';
  }

  show(message: string, success: boolean): void {
    this.clearTimer();
    const short = message.length > MAX_TEXT ? message.slice(0, MAX_TEXT - 3) + '...' : message;
    if (success) {
      this.item.text = `$(check) Quill: ${short}`;
      this.item.tooltip = message;
      this.item.backgroundColor = undefined;
      this.item.command = undefined;
      this.timer = setTimeout(() => this.item.hide(), SUCCESS_MS);
    } else {
      this.item.text = `$(error) Quill: ${short}`;
      this.item.tooltip = `${message}\n\nClick to open the Quill log.`;
      this.item.backgroundColor = new vscode.ThemeColor('statusBarItem.errorBackground');
      this.item.command = 'quill.showLog';
    }
    this.item.show();
  }

  dispose(): void {
    this.clearTimer();
    this.item.dispose();
  }

  private clearTimer(): void {
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }
}
