using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// One SSMS query window, reached by reflection (SSMS's assemblies are never referenced: their versions differ
    /// per release). The window is the document frame's DocView, SQLEditors' SqlScriptEditorControl:
    /// - Connection (UIConnectionInfo: ServerName, UserName, AuthenticationType), IsConnected, CurrentDB, IsExecuting;
    /// - field m_sqlResultsControl (DisplaySQLResultsControl) with the events ScriptExecutionStarted (EventHandler,
    ///   raised on the UI thread in ValidateAndRun just before the script is handed to the execution thread) and
    ///   ScriptExecutionCompleted (args.ExecutionResult: Success 1, Failure 2, Cancel 4, Timeout 8, Halted 16; raised
    ///   on the UI thread), m_hadErrorsDuringExecution, and m_textMessagesPage / m_textResultsPage
    ///   (VSTextEditorTabPage.TextView.TextView is the IVsTextView of the Messages / text results pane).
    /// All of these were checked by reflection against SQLEditors.dll of SSMS 17 (14.0) and SSMS 19 (16.200).
    /// MDX/DMX/XMLA/DAX windows have no m_sqlResultsControl and are not SQL query windows.
    /// </summary>
    internal sealed class SqlQueryWindow
    {
        private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        private const int VSFPROPID_DocView = -3001;
        private const int VSFPROPID_Caption = -3004;
        private const int VSFPROPID_pszMkDocument = -4003;
        private const uint SEID_DocumentFrame = 2;

        private static readonly ConditionalWeakTable<object, SqlQueryWindow> Windows = new ConditionalWeakTable<object, SqlQueryWindow>();

        private readonly object _results;
        private Action _onStarted;
        private Action<int> _onCompleted;

        private SqlQueryWindow(object control, object results)
        {
            Control = control;
            _results = results;
        }

        /// <summary>SSMS's SqlScriptEditorControl.</summary>
        public object Control { get; }

        /// <summary>The window's frame, refreshed on every execution (used to bring the window back to the front).</summary>
        public IVsWindowFrame Frame { get; private set; }

        /// <summary>True when ScriptExecutionStarted is hooked (Started is then raised at the real start).</summary>
        public bool StartHooked { get; private set; }

        /// <summary>True when ScriptExecutionCompleted is hooked (else completion is polled through IsExecuting).</summary>
        public bool CompletionHooked { get; private set; }

        /// <summary>Per-window state owned by the execution monitor.</summary>
        public object Tag { get; set; }

        // ---------------------------------------------------------------- lookup

        /// <summary>The active document window if it is a SQL query window, else null.</summary>
        public static SqlQueryWindow Active()
        {
            var selection = QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
            if (selection == null) return null;
            if (selection.GetCurrentElementValue(SEID_DocumentFrame, out object value) < 0 || !(value is IVsWindowFrame frame)) return null;
            if (frame.GetProperty(VSFPROPID_DocView, out object docView) < 0 || docView == null) return null;
            var window = For(docView);
            if (window != null) window.Frame = frame;
            return window;
        }

        /// <summary>The DocView object of the active document window (any kind), for "is this window in front" checks.</summary>
        public static object ActiveDocView()
        {
            try
            {
                var selection = QuillHost.Services?.Get<IVsMonitorSelection>(typeof(SVsShellMonitorSelection));
                if (selection == null || selection.GetCurrentElementValue(SEID_DocumentFrame, out object value) < 0) return null;
                if (value is IVsWindowFrame frame && frame.GetProperty(VSFPROPID_DocView, out object docView) >= 0) return docView;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("exec-activedoc", "Execution monitor: reading the active document failed: " + ex.Message);
            }
            return null;
        }

        private static SqlQueryWindow For(object docView)
        {
            if (Windows.TryGetValue(docView, out var known)) return known;
            var results = Field(docView, "m_sqlResultsControl");
            if (results == null)
            {
                QuillHost.LogOnce("exec-notsql:" + docView.GetType().FullName, $"Execution monitor: {docView.GetType().FullName} is not a SQL query window (no m_sqlResultsControl)");
                return null;
            }
            var window = new SqlQueryWindow(docView, results);
            window.HookEvents();
            Windows.Add(docView, window);
            return window;
        }

        // ---------------------------------------------------------------- execution events

        /// <summary>Sets the callbacks for the start and end of an execution (end: SSMS's ScriptExecutionResult flags).</summary>
        public void OnExecution(Action started, Action<int> completed)
        {
            _onStarted = started;
            _onCompleted = completed;
        }

        private void HookEvents()
        {
            StartHooked = Hook("ScriptExecutionStarted", nameof(ScriptExecutionStarted));
            CompletionHooked = Hook("ScriptExecutionCompleted", nameof(ScriptExecutionCompleted));
            QuillHost.LogOnce("exec-hooks", $"Execution monitor: {_results.GetType().Name} events hooked: started={StartHooked}, completed={CompletionHooked}");
        }

        private bool Hook(string eventName, string handlerName)
        {
            try
            {
                var ev = FindEvent(_results.GetType(), eventName);
                var add = ev?.GetAddMethod(true);
                if (add == null) return false;
                // The handler takes (object, EventArgs); CreateDelegate binds it to SSMS's delegate type, whose
                // second parameter (ScriptExecutionCompletedEventArgs) derives from EventArgs.
                var method = typeof(SqlQueryWindow).GetMethod(handlerName, BindingFlags.NonPublic | BindingFlags.Instance);
                var handler = Delegate.CreateDelegate(ev.EventHandlerType, this, method);
                add.Invoke(_results, new object[] { handler });
                return true;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("exec-hook:" + eventName, $"Execution monitor: hooking {eventName} failed: {ex.Message}");
                return false;
            }
        }

        private void ScriptExecutionStarted(object sender, EventArgs e)
        {
            try
            {
                _onStarted?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("execution started", ex);
            }
        }

        private void ScriptExecutionCompleted(object sender, EventArgs e)
        {
            try
            {
                int result = 0;
                var value = Prop(e, "ExecutionResult");
                if (value != null) result = Convert.ToInt32(value);
                _onCompleted?.Invoke(result);
            }
            catch (Exception ex)
            {
                Log.Error("execution completed", ex);
            }
        }

        // ---------------------------------------------------------------- state

        /// <summary>SSMS's own "a query is running in this window", or null when it cannot be read.</summary>
        public bool? IsExecuting => Prop(Control, "IsExecuting") as bool?;

        /// <summary>True when the last execution reported errors (m_hadErrorsDuringExecution).</summary>
        public bool HadErrors => Field(_results, "m_hadErrorsDuringExecution") is bool b && b;

        public bool IsConnected => Prop(Control, "IsConnected") is bool b && b;

        /// <summary>
        /// Server, login and current database of the window ("" when not connected). Never the password. When the
        /// window cannot be read, falls back to SSMS's active connection (ServiceCache.ScriptFactory), so warnings
        /// still use the right environment.
        /// </summary>
        public void ReadConnection(out string server, out string user, out string database)
        {
            server = user = database = "";
            try
            {
                if (!IsConnected) return;
                var ci = Prop(Control, "Connection");
                if (ci != null)
                {
                    server = Prop(ci, "ServerName") as string ?? "";
                    user = Prop(ci, "UserName") as string ?? "";
                    if (user.Length == 0 && Prop(ci, "AuthenticationType") is int auth && auth == 0) user = WindowsUser();
                }
                database = Prop(Control, "CurrentDB") as string ?? "";
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("exec-conn", "Execution monitor: reading the query window's connection failed: " + ex.Message);
                var c = CodeCompletion.SsmsConnection.Current();
                server = c?.Server ?? "";
                user = c?.User ?? "";
                database = c?.InitialDatabase ?? "";
            }
            if (database.Length == 0 && server.Length > 0)
                database = CodeCompletion.SsmsConnection.DatabaseFromCaption(Caption, server) ?? "";
        }

        /// <summary>The frame caption ("SQLQuery1.sql - SERVER.Database (login (53))").</summary>
        public string Caption
        {
            get
            {
                try
                {
                    return Frame != null && Frame.GetProperty(VSFPROPID_Caption, out object c) >= 0 ? c as string ?? "" : "";
                }
                catch
                {
                    return "";
                }
            }
        }

        /// <summary>Short document name for display: the file name of the moniker, else the caption up to " - ".</summary>
        public string DocumentName
        {
            get
            {
                try
                {
                    if (Frame != null && Frame.GetProperty(VSFPROPID_pszMkDocument, out object mk) >= 0 && mk is string moniker && moniker.Length > 0)
                        return System.IO.Path.GetFileName(moniker);
                }
                catch
                {
                    // fall back to the caption
                }
                var caption = Caption;
                int dash = caption.IndexOf(" - ", StringComparison.Ordinal);
                return (dash > 0 ? caption.Substring(0, dash) : caption).TrimEnd('*', ' ');
            }
        }

        /// <summary>The editor view the user last worked in (the code window can be split), or null.</summary>
        public IWpfTextView TextView()
        {
            try
            {
                if (Control is IVsCodeWindow codeWindow)
                {
                    if (codeWindow.GetLastActiveView(out IVsTextView view) < 0 || view == null) codeWindow.GetPrimaryView(out view);
                    if (view != null) return QuillHost.AdaptersFactory?.GetWpfTextView(view);
                }
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("exec-view", "Execution monitor: reading the query window's view failed: " + ex.Message);
            }
            return null;
        }

        /// <summary>Text of the Messages pane (or the text results pane, where messages go in "results to text"), first lines only.</summary>
        public string MessagesText(int maxLines = 5000)
        {
            foreach (var page in new[] { "m_textMessagesPage", "m_textResultsPage" })
            {
                try
                {
                    var tab = Field(_results, page);
                    var control = tab == null ? null : Prop(tab, "TextView");
                    if (!(Prop(control, "TextView") is IVsTextView view)) continue;
                    if (view.GetBuffer(out IVsTextLines lines) < 0 || lines == null) continue;
                    lines.GetLastLineIndex(out int last, out int lastIndex);
                    int endLine = Math.Min(last, maxLines);
                    int endIndex = endLine == last ? lastIndex : 0;
                    if (lines.GetLineText(0, 0, endLine, endIndex, out string text) >= 0 && !string.IsNullOrEmpty(text)) return text;
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("exec-messages:" + page, $"Execution monitor: reading {page} failed: {ex.Message}");
                }
            }
            return null;
        }

        /// <summary>Brings this window to the front inside SSMS. False when it is gone.</summary>
        public bool Show()
        {
            try
            {
                return Frame != null && Frame.Show() >= 0;
            }
            catch (Exception ex)
            {
                Log.Write("Execution monitor: showing the query window failed: " + ex.Message);
                return false;
            }
        }

        // ---------------------------------------------------------------- reflection

        private static string WindowsUser()
        {
            try
            {
                return WindowsIdentity.GetCurrent().Name;
            }
            catch
            {
                return Environment.UserName;
            }
        }

        /// <summary>A property declared anywhere in the class hierarchy (a "new" property in a subclass wins).</summary>
        internal static object Prop(object o, string name)
        {
            if (o == null) return null;
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                foreach (var p in t.GetProperties(Declared))
                {
                    if (p.Name != name || p.GetIndexParameters().Length != 0) continue;
                    return p.GetValue(o);
                }
            }
            return null;
        }

        internal static object Field(object o, string name)
        {
            if (o == null) return null;
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, Declared);
                if (f != null) return f.GetValue(o);
            }
            return null;
        }

        private static EventInfo FindEvent(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var e = t.GetEvent(name, Declared);
                if (e != null) return e;
            }
            return null;
        }
    }
}
