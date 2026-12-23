using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Reflection;
using Quill.Core.Tabs;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.Chrome;
using Quill.Ssms.Features.ObjectExplorer;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Puts a reopened window back on the server it was closed on. SSMS opens a file on the active window's
    /// connection, which may be another server, so the connection comes from the closed window itself (kept in
    /// memory while SSMS runs, never written anywhere), else from an open query window or an Object Explorer
    /// connection to the same server, the same login first. With none, the window opens not connected.
    /// </summary>
    internal static class ClosedConnections
    {
        private const int MaxKept = 100;
        private const string EditorControlType = "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ScriptEditorControl";
        private static readonly Dictionary<string, object> Kept = new Dictionary<string, object>(StringComparer.Ordinal);
        private static readonly List<string> KeptOrder = new List<string>();

        /// <summary>A query editor's connection (SSMS's UIConnectionInfo); null without one or for a multi-server window.</summary>
        public static object Of(object docView) =>
            Reflect.Get(docView, "m_connectionInfoList") is IList list && list.Count == 1 ? list[0] : null;

        /// <summary>Remembers a closed window's connection, for reopening it.</summary>
        public static void Keep(string id, object connection)
        {
            if (string.IsNullOrEmpty(id) || connection == null) return;
            lock (Kept)
            {
                if (!Kept.ContainsKey(id)) KeptOrder.Add(id);
                Kept[id] = connection;
                while (KeptOrder.Count > MaxKept)
                {
                    Kept.Remove(KeptOrder[0]);
                    KeptOrder.RemoveAt(0);
                }
            }
        }

        public static void Forget(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (Kept)
            {
                if (Kept.Remove(id)) KeptOrder.Remove(id);
            }
        }

        /// <summary>
        /// A copy of the connection to reopen the record on, set to its database; null when it had no server or
        /// nothing is connected to that server now. UI thread.
        /// </summary>
        public static object For(TabRecord r, IEnumerable<TabState> open)
        {
            if (r == null || string.IsNullOrEmpty(r.Server)) return null;
            object found;
            lock (Kept) Kept.TryGetValue(r.Id ?? "", out found);
            if (!OnServer(found, r.Server)) found = null;
            if (found == null)
            {
                object otherLogin = null;
                foreach (var s in open)
                {
                    var c = s.Window.Connection;
                    if (c == null || !c.Connected || !SameServer(c.Server, r.Server)) continue;
                    var connection = Of(s.Window.DocView);
                    if (!OnServer(connection, r.Server)) continue;
                    if (string.Equals(c.User ?? "", r.User ?? "", StringComparison.OrdinalIgnoreCase))
                    {
                        found = connection;
                        break;
                    }
                    if (otherLogin == null) otherLogin = connection;
                }
                found = found ?? otherLogin;
            }
            var copy = found != null ? Copy(found) : FromObjectExplorer(r.Server);
            if (copy != null && !string.IsNullOrEmpty(r.Database) && SsmsConnection.Prop(copy, "AdvancedOptions") is NameValueCollection options)
                options["DATABASE"] = r.Database;
            return copy;
        }

        /// <summary>The server a connection is on ("" for none).</summary>
        public static string ServerOf(object connection) => SsmsConnection.Prop(connection, "ServerName") as string ?? "";

        private static bool OnServer(object connection, string server) => connection != null && SameServer(ServerOf(connection), server);

        private static bool SameServer(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        private static object Copy(object connection) =>
            connection.GetType().GetMethod("Copy", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(connection, null);

        private static object FromObjectExplorer(string server)
        {
            try
            {
                foreach (var node in OpenQueryOnConnect.Roots())
                    if (OpenQueryOnConnect.ServerNode(node, out object info, out _, out string name) && SameServer(name, server))
                        return OpenQueryOnConnect.UIConnectionFor(info);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("tabs-reopen-oe:" + ex.GetType().Name, "Tabs: reading Object Explorer's connections failed: " + ex.Message);
            }
            return null;
        }

        /// <summary>
        /// Runs <paramref name="open"/> (which opens a file) with the new query editor put on
        /// <paramref name="connection"/> as it first shows, before it connects, or left not connected for null.
        /// This is ScriptEditorControl.NewScriptEditor, the event SSMS's own ScriptFactory.CreateNewScript gives a
        /// new window its connection with; without it SSMS connects the file to the active window's server.
        /// <paramref name="newWindow"/>: false when no editor showed (the file was already open), null when the
        /// event could not be used. Returns what <paramref name="open"/> returned. UI thread.
        /// </summary>
        public static bool OpenWith(object connection, Func<bool> open, out bool? newWindow)
        {
            newWindow = null;
            var stamp = new Stamp(connection);
            EventInfo ev = null;
            Delegate handler = null;
            try
            {
                // The assembly is SqlEditors (its file SQLEditors.dll); compared without case all the same.
                var type = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "SqlEditors", StringComparison.OrdinalIgnoreCase))?.GetType(EditorControlType);
                ev = type?.GetEvent("NewScriptEditor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (ev != null)
                {
                    handler = Delegate.CreateDelegate(ev.EventHandlerType, stamp, typeof(Stamp).GetMethod(nameof(Stamp.OnNewEditor)));
                    ev.GetAddMethod(true).Invoke(null, new object[] { handler });
                }
                else
                {
                    QuillHost.LogOnce("tabs-reopen-event", "Tabs: ScriptEditorControl.NewScriptEditor not found; a reopened file connects where SSMS puts it");
                }
            }
            catch (Exception ex)
            {
                handler = null;
                QuillHost.LogOnce("tabs-reopen-hook:" + ex.GetType().Name, "Tabs: watching for the reopened window failed: " + ex.Message);
            }
            try
            {
                bool opened = open();
                if (handler != null) newWindow = stamp.Seen;
                return opened;
            }
            finally
            {
                if (handler != null)
                {
                    try
                    {
                        ev.GetRemoveMethod(true).Invoke(null, new object[] { handler });
                    }
                    catch (Exception ex)
                    {
                        QuillHost.LogOnce("tabs-reopen-unhook:" + ex.GetType().Name, "Tabs: unhooking NewScriptEditor failed: " + ex.Message);
                    }
                }
            }
        }

        private sealed class Stamp
        {
            private readonly object _connection;

            public Stamp(object connection)
            {
                _connection = connection;
            }

            public bool Seen { get; private set; }

            /// <summary>
            /// The new editor, before it connects: SetConnection (the public ISqlScriptWindowWithConnection member)
            /// for a connection, which it then uses over the active window's; for none, what SSMS itself does for a
            /// restored window without a connection (no connection to use, no automatic connect).
            /// </summary>
            public void OnNewEditor(object sender, EventArgs e)
            {
                if (Seen) return;
                Seen = true;
                try
                {
                    if (_connection != null)
                    {
                        var set = sender.GetType().GetMethod("SetConnection", new[] { _connection.GetType() });
                        if (set != null) set.Invoke(sender, new[] { _connection });
                        else QuillHost.LogOnce("tabs-reopen-set", "Tabs: the query editor's SetConnection was not found");
                        return;
                    }
                    var toUse = Reflect.Field(sender, "m_connectionToUse");
                    var auto = Reflect.Field(sender, "autoConnect");
                    if (toUse == null || auto == null)
                    {
                        QuillHost.LogOnce("tabs-reopen-fields", "Tabs: the query editor's connection fields were not found");
                        return;
                    }
                    toUse.SetValue(sender, null);
                    auto.SetValue(sender, false);
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("tabs-reopen-stamp:" + ex.GetType().Name, "Tabs: setting the reopened window's connection failed: " + ex.Message);
                }
            }
        }
    }
}
