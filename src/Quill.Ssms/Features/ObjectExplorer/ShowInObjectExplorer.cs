using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Quill.Core.Search;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// Find in Database's Show in Object Explorer: selects a result's node in Object Explorer and shows the tree.
    ///
    /// How: the server's root node (connecting Object Explorer with the query window's connection when it is not
    /// there), its Databases folder built the way Object Explorer builds it when clicked
    /// (<see cref="OpenQueryOnConnect.WhenDatabaseShown"/>), then IObjectExplorerService.FindNode on the object's URN
    /// (<see cref="ObjectExplorerPath"/>: the object's own, then what holds it) and SynchronizeTree, which expands
    /// down to it and selects it. View.ObjectExplorer brings the tree to the front.
    /// </summary>
    internal static class ShowInObjectExplorer
    {
        private const string Context = "Show in Object Explorer";

        /// <summary>Starts finding <paramref name="hit"/>; <paramref name="status"/> hears how it went.</summary>
        public static void Show(SsmsConnection connection, SearchHit hit, Action<string> status, Action<Control> shown = null)
        {
            if (connection == null || hit == null) return;
            var root = Root(connection.Server);
            if (root != null)
            {
                Locate(root, hit, status, shown);
                return;
            }
            if (!Connect(connection))
            {
                status("Connect to " + connection.Server + " in Object Explorer first");
                return;
            }
            status("Connecting Object Explorer to " + connection.Server + "...");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            var timer = new Timer { Interval = 250 };
            timer.Tick += (s, e) =>
            {
                var node = Root(connection.Server);
                if (node == null && DateTime.UtcNow < deadline) return;
                timer.Stop();
                timer.Dispose();
                if (node == null)
                {
                    Log.Write(Context + ": Object Explorer did not connect to " + connection.Server + " in time");
                    status("Object Explorer did not connect to " + connection.Server);
                    return;
                }
                Locate(node, hit, status, shown);
            };
            timer.Start();
        }

        /// <summary>Object Explorer's root node for <paramref name="server"/> (by the name it was connected with).</summary>
        private static TreeNode Root(string server)
        {
            foreach (var node in OpenQueryOnConnect.Roots())
                if (OpenQueryOnConnect.ServerNode(node, out _, out _, out string name) && string.Equals(name, server, StringComparison.OrdinalIgnoreCase))
                    return node;
            return null;
        }

        /// <summary>IObjectExplorerService.ConnectToServer with a copy of the query window's connection.</summary>
        private static bool Connect(SsmsConnection connection)
        {
            try
            {
                var ui = connection.UiConnection;
                var copy = ui?.GetType().GetMethod("Copy", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(ui, null);
                var oe = RegisteredServers.ObjectExplorerService();
                var connect = Method(oe, "ConnectToServer");
                if (copy == null || connect == null) return false;
                connect.Invoke(oe, new[] { copy });
                Log.Write(Context + ": connecting Object Explorer to " + connection.Server);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(Context + " (connect)", ex);
                return false;
            }
        }

        private static void Locate(TreeNode root, SearchHit hit, Action<string> status, Action<Control> shown)
        {
            if (!OpenQueryOnConnect.ServerNode(root, out _, out string serverUrn, out _)) return;
            string database = hit.Kind == ObjectKind.Job ? null : hit.Database;
            status("Finding " + hit.DisplayName + " in Object Explorer...");
            OpenQueryOnConnect.WhenDatabaseShown(root, serverUrn, database, Context, node =>
            {
                string where = Synchronize(hit, serverUrn);
                if (where == null)
                {
                    // Not found by URN: the database (or server) node at least.
                    node.TreeView.SelectedNode = node;
                    node.EnsureVisible();
                    where = "its database";
                }
                var tree = node.TreeView;
                ShowTree();
                shown?.Invoke(tree);
                status(where == "it" ? "Selected " + hit.DisplayName + " in Object Explorer" : "Could not find " + hit.DisplayName + " in Object Explorer; selected " + where);
            }, why => status("Could not find " + hit.DisplayName + " in Object Explorer - " + why));
        }

        /// <summary>FindNode and SynchronizeTree on the first URN found: "it", "its table", ...; null for none.</summary>
        private static string Synchronize(SearchHit hit, string serverUrn)
        {
            var oe = RegisteredServers.ObjectExplorerService();
            var find = Method(oe, "FindNode");
            var sync = Method(oe, "SynchronizeTree");
            if (find == null || sync == null)
            {
                QuillHost.LogOnce("oe-sync-methods", Context + ": IObjectExplorerService.FindNode or SynchronizeTree not found");
                return null;
            }
            var urns = ObjectExplorerPath.For(hit, serverUrn);
            for (int i = 0; i < urns.Count; i++)
            {
                object node;
                try
                {
                    node = find.Invoke(oe, new object[] { urns[i] });
                }
                catch (Exception ex)
                {
                    Log.Write($"{Context}: FindNode failed for {urns[i]}: {(ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message}");
                    continue;
                }
                if (node == null) continue;
                sync.Invoke(oe, new[] { node });
                if (i > 0) Log.Write($"{Context}: {urns[0]} not found; selected {urns[i]}");
                // The last is always what holds everything (the database; for a job, SQL Server Agent); a trigger's
                // second is the trigger on a view.
                if (i == urns.Count - 1) return hit.Kind == ObjectKind.Job ? "SQL Server Agent" : "its database";
                return i == 0 || hit.Kind == ObjectKind.Trigger ? "it" : "its table";
            }
            return null;
        }

        /// <summary>View.ObjectExplorer: shows the tree and gives it the focus.</summary>
        private static void ShowTree()
        {
            try
            {
                var dte = SsmsConnection.Dte();
                dte?.GetType().InvokeMember("ExecuteCommand", BindingFlags.InvokeMethod, null, dte, new object[] { "View.ObjectExplorer", "" });
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("oe-show", Context + ": View.ObjectExplorer failed: " + ex.Message);
            }
        }

        private static MethodInfo Method(object target, string name) =>
            target == null ? null
                : target.GetType().GetInterfaces().Select(i => i.GetMethod(name)).FirstOrDefault(m => m != null) ?? target.GetType().GetMethod(name);
    }
}
