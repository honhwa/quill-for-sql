using System;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.TextManager.Interop;
using Quill.Ssms.CodeCompletion;
using VsTextSpan = Microsoft.VisualStudio.TextManager.Interop.TextSpan;

namespace Quill.Ssms.Features.History
{
    /// <summary>
    /// Opens SQL in a new query window, the way SSMS's New Query does:
    /// ServiceCache.ScriptFactory.CreateNewBlankScript(ScriptType.Sql, UIConnectionInfo, null), found by reflection
    /// (same signature in SSMS 17 and 19). It returns the new window's doc view, SSMS's ScriptEditorControl, which
    /// is an IVsCodeWindow, so the text goes straight into its buffer.
    ///
    /// Connection: when the active window is connected to the entry's server, the new window gets a copy of that
    /// connection with the entry's database; otherwise it opens unconnected (never on a different server).
    /// Fallbacks: DTE File.NewQuery and the newly active view, then the clipboard.
    /// </summary>
    internal static class QueryWindowOpener
    {
        private const string ServiceCacheTypeName = "Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache";

        /// <summary>Opens a query window with <paramref name="text"/>. Returns a status bar message. Call on the UI thread.</summary>
        public static string Open(string text, string server, string database)
        {
            text = text ?? "";
            var before = QuillPackage.GetActiveTextView();
            bool connected = false;
            object docView = null;
            bool created = false;
            try
            {
                docView = CreateBlankScript(server, database, out connected, out created);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("history-open:" + ex.GetType().Name, "History: ScriptFactory.CreateNewBlankScript failed: " + Unwrap(ex));
            }

            if (docView is IVsCodeWindow codeWindow)
            {
                codeWindow.GetBuffer(out IVsTextLines lines);
                codeWindow.GetPrimaryView(out IVsTextView view);
                if (Insert(lines, view, text)) return Opened(connected, server, database);
            }

            if (!created) created = RunDteCommand("File.NewQuery");
            if (!created) return ToClipboard(text, false);
            var active = QuillPackage.GetActiveTextView();
            if (active != null && !ReferenceEquals(active, before) && active.GetBuffer(out IVsTextLines activeLines) >= 0 && Insert(activeLines, active, text))
                return Opened(connected, server, database);
            return ToClipboard(text, true);
        }

        /// <summary>
        /// Opens <paramref name="text"/> in a new query window on <paramref name="uiConnection"/> (SSMS's UIConnectionInfo:
        /// a copy, set to <paramref name="database"/>), with <paramref name="selectLength"/> characters selected at
        /// <paramref name="select"/> (one line) and scrolled into view. Returns a status bar message. UI thread.
        /// </summary>
        public static string OpenOn(string text, object uiConnection, string server, string database, int select = 0, int selectLength = 0)
        {
            text = text ?? "";
            object docView = null;
            bool connected = false;
            try
            {
                var factory = ScriptFactory();
                var create = factory != null ? FindCreateNewBlankScript(factory.GetType()) : null;
                if (create != null)
                {
                    object connection = null;
                    if (uiConnection != null)
                    {
                        // Copy() clones AdvancedOptions, so the window it came from is not touched.
                        connection = uiConnection.GetType().GetMethod("Copy", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(uiConnection, null);
                        if (connection != null && !string.IsNullOrEmpty(database) && SsmsConnection.Prop(connection, "AdvancedOptions") is NameValueCollection options)
                            options["DATABASE"] = database;
                        connected = connection != null;
                    }
                    var scriptType = Enum.ToObject(create.GetParameters()[0].ParameterType, 0); // ScriptType.Sql
                    docView = create.Invoke(factory, new[] { scriptType, connection, null });
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("search-open:" + ex.GetType().Name, "Opening a query window on a connection failed: " + Unwrap(ex));
            }
            if (docView is IVsCodeWindow codeWindow)
            {
                codeWindow.GetBuffer(out IVsTextLines lines);
                codeWindow.GetPrimaryView(out IVsTextView view);
                if (Insert(lines, view, text, select, selectLength)) return Opened(connected, server, database);
            }
            return docView != null ? ToClipboard(text, true) : Open(text, server, database);
        }

        private static string Opened(bool connected, string server, string database)
        {
            if (connected) return "Quill: opened in a new query window on " + server + (string.IsNullOrEmpty(database) ? "" : "." + database);
            return string.IsNullOrEmpty(server)
                ? "Quill: opened in a new query window (not connected)"
                : "Quill: opened in a new query window, not connected (it ran on " + server + ")";
        }

        private static string ToClipboard(string text, bool windowOpened)
        {
            if (!SetClipboard(text)) return "Quill: could not open a query window or use the clipboard";
            return windowOpened
                ? "Quill: opened a new query window; the SQL is on the clipboard, paste it there"
                : "Quill: could not open a query window; the SQL is on the clipboard";
        }

        /// <summary>Copies text to the clipboard, retrying while another program holds it.</summary>
        internal static bool SetClipboard(string text)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    System.Windows.Clipboard.SetText(text ?? "");
                    return true;
                }
                catch (COMException)
                {
                    Thread.Sleep(50);
                }
                catch (Exception ex)
                {
                    Log.Error("History: clipboard", ex);
                    return false;
                }
            }
            return false;
        }

        private static object CreateBlankScript(string server, string database, out bool connected, out bool created)
        {
            connected = false;
            created = false;
            var factory = ScriptFactory();
            if (factory == null) return null;
            var create = FindCreateNewBlankScript(factory.GetType());
            if (create == null)
            {
                QuillHost.LogOnce("history-open-missing", "History: IScriptFactory.CreateNewBlankScript(ScriptType, UIConnectionInfo, IDbConnection) not found");
                return null;
            }

            object connection = null;
            var ui = SsmsConnection.Prop(SsmsConnection.Prop(factory, "CurrentlyActiveWndConnectionInfo"), "UIConnectionInfo");
            if (ui != null && !string.IsNullOrEmpty(server) && string.Equals(SsmsConnection.Prop(ui, "ServerName") as string, server, StringComparison.OrdinalIgnoreCase))
            {
                // Copy() clones AdvancedOptions, so the active window's own connection is not touched.
                connection = ui.GetType().GetMethod("Copy", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(ui, null);
                if (connection != null && !string.IsNullOrEmpty(database) && SsmsConnection.Prop(connection, "AdvancedOptions") is NameValueCollection options)
                    options["DATABASE"] = database;
                connected = connection != null;
            }

            var scriptType = Enum.ToObject(create.GetParameters()[0].ParameterType, 0); // ScriptType.Sql
            var result = create.Invoke(factory, new[] { scriptType, connection, null });
            created = true;
            return result;
        }

        /// <summary>
        /// Opens an empty query window on an SSMS UIConnectionInfo (SSMS's own New Query does the same). True when
        /// SSMS created the window. Call on the UI thread.
        /// </summary>
        internal static bool OpenEmpty(object uiConnection)
        {
            var factory = ScriptFactory();
            var create = factory != null ? FindCreateNewBlankScript(factory.GetType()) : null;
            if (create == null) return false;
            var scriptType = Enum.ToObject(create.GetParameters()[0].ParameterType, 0); // ScriptType.Sql
            create.Invoke(factory, new[] { scriptType, uiConnection, null });
            return true;
        }

        private static object ScriptFactory()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SqlPackageBase");
            var serviceCache = asm?.GetType(ServiceCacheTypeName);
            return serviceCache?.GetProperty("ScriptFactory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        }

        private static MethodInfo FindCreateNewBlankScript(Type type)
        {
            bool Matches(MethodInfo m)
            {
                if (m.Name != "CreateNewBlankScript") return false;
                var p = m.GetParameters();
                return p.Length == 3 && p[0].ParameterType.IsEnum && p[1].ParameterType.Name == "UIConnectionInfo";
            }

            return type.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(Matches)
                ?? type.GetInterfaces().SelectMany(i => i.GetMethods()).FirstOrDefault(Matches);
        }

        /// <summary>Replaces the whole buffer with the text; the caret at the start, or the given part selected.</summary>
        private static bool Insert(IVsTextLines lines, IVsTextView view, string text, int select = 0, int selectLength = 0)
        {
            if (lines == null) return false;
            try
            {
                if (lines.GetLastLineIndex(out int lastLine, out int lastIndex) < 0) return false;
                IntPtr p = Marshal.StringToCoTaskMemUni(text);
                try
                {
                    if (lines.ReplaceLines(0, 0, lastLine, lastIndex, p, text.Length, new VsTextSpan[1]) < 0) return false;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(p);
                }
                if (view != null)
                {
                    LineAndColumn(text, select, out int line, out int column);
                    if (selectLength > 0)
                    {
                        view.SetSelection(line, column, line, column + selectLength);
                        view.CenterLines(Math.Max(0, line - 8), 17);
                    }
                    else
                    {
                        view.SetCaretPos(line, column);
                    }
                    view.SendExplicitFocus();
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("History: inserting into the new query window", ex);
                return false;
            }
        }

        /// <summary>Where <paramref name="offset"/> is in <paramref name="text"/>: 0-based line and column (\r\n, \n or \r line breaks).</summary>
        private static void LineAndColumn(string text, int offset, out int line, out int column)
        {
            line = 0;
            int lineStart = 0;
            offset = Math.Max(0, Math.Min(offset, text.Length));
            for (int i = 0; i < offset; i++)
            {
                char c = text[i];
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
                if (c == '\n' || c == '\r')
                {
                    line++;
                    lineStart = i + 1;
                }
            }
            column = offset - lineStart;
        }

        private static bool RunDteCommand(string command)
        {
            try
            {
                var dte = SsmsConnection.Dte();
                if (dte == null) return false;
                dte.GetType().InvokeMember("ExecuteCommand", BindingFlags.InvokeMethod, null, dte, new object[] { command, "" });
                return true;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("history-dte:" + ex.GetType().Name, $"History: DTE.ExecuteCommand({command}) failed: {Unwrap(ex)}");
                return false;
            }
        }

        private static Exception Unwrap(Exception ex) => ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
    }
}
