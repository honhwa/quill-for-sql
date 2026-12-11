// Quill's own LSP messages (quill/*). Keep in sync with src/Quill.LanguageServer/Protocol/QuillTypes.cs.
import {
  NotificationType,
  Position,
  RequestType,
  RequestType0,
  TextDocumentIdentifier,
  TextEdit,
} from 'vscode-languageclient/node';

export interface SettingsInfo {
  /** The settings directory in use. */
  directory: string;
  settingsPath: string;
  /** File of the active profile; it may not exist ("Default" is built in). */
  profilePath: string;
  activeProfile: string;
  /** Error from the last load of settings.json or the profile. */
  lastError: string | null;
}

export interface FormatStatementParams {
  textDocument: TextDocumentIdentifier;
  position: Position;
}

export interface StatusParams {
  message: string;
  success: boolean;
}

/** Formats the innermost statement at a position. */
export const FormatStatementRequest = new RequestType<FormatStatementParams, TextEdit[] | null, void>('quill/formatStatement');

export const SettingsInfoRequest = new RequestType0<SettingsInfo, void>('quill/settingsInfo');

/** Writes settings.json with defaults if it does not exist yet. */
export const EnsureSettingsFileRequest = new RequestType0<SettingsInfo, void>('quill/ensureSettingsFile');

/** Reloads settings.json and the active profile now (the server also reloads when they change on disk). */
export const ReloadRequest = new RequestType0<SettingsInfo, void>('quill/reload');

/** Sent after each format and settings reload, for the status bar. */
export const StatusNotification = new NotificationType<StatusParams>('quill/status');
