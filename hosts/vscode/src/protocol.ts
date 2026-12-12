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

// ---------------------------------------------------------------- completion: connections and expansions
// Keep in sync with src/Quill.LanguageServer/Protocol/CompletionTypes.cs.

/**
 * The server and database a document's completion uses. Either `connectionString` (handed over at run time
 * by the mssql extension or Azure Data Studio; never stored) or the separate fields (Windows authentication).
 * No server and no connection string clears the document's connection.
 */
export interface SetConnectionParams {
  uri: string;
  server?: string;
  database?: string;
  /** "integrated" (default) or what the source reported. */
  authentication?: string;
  user?: string;
  encrypt?: boolean;
  trustServerCertificate?: boolean;
  connectionString?: string;
  /** mssql, azdata, file (Quill: Set Connection) or settings (quill.connections). */
  source?: string;
}

export interface ExpandAtCaretParams {
  textDocument: TextDocumentIdentifier;
  position: Position;
}

export interface ExpandAtCaretResult {
  edit: TextEdit;
  /** Where the caret goes once the edit is applied. */
  caret: Position;
}

export interface ConnectionStatusParams {
  textDocument: TextDocumentIdentifier;
  position?: Position;
}

export interface ConnectionStatus {
  state: 'none' | 'unsupported' | 'loading' | 'loaded' | 'failed' | 'excluded';
  server?: string;
  database?: string;
  authentication?: string;
  user?: string;
  source?: string;
  objects?: number;
  columns?: number;
  message?: string;
}

export interface ListDatabasesResult {
  databases: string[];
  error?: string;
}

export interface RefreshCompletionParams {
  textDocument: { uri: string; version: number };
  position: Position;
}

export const SetConnectionNotification = new NotificationType<SetConnectionParams>('quill/setConnection');

/** Tab expansion at a position: `*` to the column list, `alter procedure name` to its definition. Null when nothing expands. */
export const ExpandAtCaretRequest = new RequestType<ExpandAtCaretParams, ExpandAtCaretResult | null, void>('quill/expandAtCaret');

export const ConnectionStatusRequest = new RequestType<ConnectionStatusParams, ConnectionStatus, void>('quill/connectionStatus');

/** Database names on a server, with Windows authentication. */
export const ListDatabasesRequest = new RequestType<{ server: string }, ListDatabasesResult, void>('quill/listDatabases');

/** Forgets cached metadata; open documents reload theirs in the background. */
export const RefreshMetadataRequest = new RequestType0<boolean, void>('quill/refreshMetadata');

/** Metadata an incomplete completion list waited for has arrived. */
export const RefreshCompletionNotification = new NotificationType<RefreshCompletionParams>('quill/refreshCompletion');
