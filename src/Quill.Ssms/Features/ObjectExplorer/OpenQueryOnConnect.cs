using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Threading;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.History;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// The Servers rows' New query and Select in tree (QuillSettings.Servers): when Object Explorer connects to a
    /// server a row names, open a new query window on the row's database, as if you had right-clicked the database
    /// and picked New Query, and select the database in the tree.
    ///
    /// How: Object Explorer's tree (ObjectExplorerControl, a WinForms TreeView found the way
    /// <see cref="DarkTreeFeature"/> finds it) gets one root node per connected server when it connects
    /// (ObjectExplorerControl.AddHierarchy). A timer looks for root nodes it has not seen. For a SQL Server
    /// node (ExplorerHierarchyNode.ContainedItem.Context, an INodeInformation whose URN starts with "Server"),
    /// the connection comes from SSMS's own Utils.GetUIConnectionWithDatabaseForNode (what New Query on a node
    /// uses), the database is set on that copy, and the window opens through ScriptFactory.CreateNewBlankScript.
    /// Nodes already there when Quill starts count as new only while SSMS itself is starting up.
    /// </summary>
    internal static class OpenQueryOnConnect
    {
        private static DispatcherTimer _timer;
        private static readonly HashSet<TreeNode> Seen = new HashSet<TreeNode>();
        private static List<TreeView> _trees = new List<TreeView>();
        private static int _ticks;
        private static bool _primed;
        private static bool _broken;

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            Tick();
        }

        private static void Tick()
        {
            if (_broken) return;
            try
            {
                // Finding the tree walks every window: do it when there is none yet, and every 10 s after.
                if (_trees.Count == 0 || _trees.Any(t => t.IsDisposed) || ++_ticks % 10 == 0) _trees = DarkTreeFeature.FindTrees();
                var roots = new List<TreeNode>();
                foreach (var tree in _trees)
                    if (!tree.IsDisposed)
                        foreach (TreeNode node in tree.Nodes)
                            roots.Add(node);

                if (!_primed)
                {
                    // Connected before Quill started: only new while SSMS is still starting (connect at startup).
                    _primed = true;
                    if (!StartingUp()) Seen.UnionWith(roots);
                }
                Seen.IntersectWith(roots);
                foreach (var node in roots)
                {
                    if (!Seen.Add(node)) continue;
                    try
                    {
                        Connected(node);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Open query on connect (node)", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                _broken = true;
                Log.Error("Open query on connect", ex);
            }
        }

        /// <summary>The servers Object Explorer is connected to (its database-engine root nodes), for the settings window.</summary>
        internal static List<string> ConnectedServers()
        {
            var servers = new List<string>();
            foreach (var tree in DarkTreeFeature.FindTrees())
            {
                if (tree.IsDisposed) continue;
                foreach (TreeNode node in tree.Nodes)
                {
                    try
                    {
                        var info = SsmsConnection.Prop(SsmsConnection.Prop(node, "ContainedItem"), "Context");
                        string urn = SsmsConnection.Prop(info, "Context") as string ?? "";
                        if (!urn.StartsWith("Server", StringComparison.Ordinal)) continue;
                        string server = SsmsConnection.Prop(SsmsConnection.Prop(info, "Connection"), "ServerName") as string;
                        if (!string.IsNullOrEmpty(server)) servers.Add(server);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Object Explorer servers for the settings window", ex);
                    }
                }
            }
            return servers;
        }

        private static bool StartingUp()
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                    return DateTime.Now - p.StartTime < TimeSpan.FromSeconds(90);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Rows whose next connection runs none of their actions, and since when (a few minutes at most).</summary>
        private static readonly List<KeyValuePair<ServerEntry, DateTime>> Quiet = new List<KeyValuePair<ServerEntry, DateTime>>();

        /// <summary>
        /// The next connection to the row's server opens no query window and selects nothing (Compare Schemas
        /// connects it for itself).
        /// </summary>
        internal static void QuietNextConnect(ServerEntry row)
        {
            if (row != null) Quiet.Add(new KeyValuePair<ServerEntry, DateTime>(row, DateTime.UtcNow));
        }

        private static bool TakeQuiet(string server)
        {
            Quiet.RemoveAll(q => DateTime.UtcNow - q.Value > TimeSpan.FromMinutes(3));
            int i = Quiet.FindIndex(q => ServerList.Matches(q.Key, server, RegisteredServers.ServerNameOf));
            if (i < 0) return false;
            Quiet.RemoveAt(i);
            return true;
        }

        private static void Connected(TreeNode node)
        {
            if (!ServerNode(node, out var info, out var urn, out var server)) return;
            if (TakeQuiet(server))
            {
                Log.Write("Open query on connect: " + server + " connected for Compare Schemas; its My Servers actions skipped");
                return;
            }
            Act(node, info, urn, server, ServerList.Matching(QuillHost.Engine.Settings, server, RegisteredServers.ServerNameOf));
        }

        /// <summary>
        /// A SQL Server root node of Object Explorer: its node information, URN (Server[@Name='x']) and server name.
        /// False for Analysis Services, Integration Services and the like.
        /// </summary>
        internal static bool ServerNode(TreeNode node, out object info, out string urn, out string server)
        {
            info = SsmsConnection.Prop(SsmsConnection.Prop(node, "ContainedItem"), "Context");
            urn = SsmsConnection.Prop(info, "Context") as string ?? "";
            server = SsmsConnection.Prop(SsmsConnection.Prop(info, "Connection"), "ServerName") as string;
            return info != null && urn.StartsWith("Server", StringComparison.Ordinal) && !string.IsNullOrEmpty(server);
        }

        /// <summary>
        /// Object Explorer's SQL Server root nodes now (the trees found at the last tick).
        /// </summary>
        internal static List<TreeNode> Roots()
        {
            if (_trees.Count == 0 || _trees.Any(t => t.IsDisposed)) _trees = DarkTreeFeature.FindTrees();
            var roots = new List<TreeNode>();
            foreach (var tree in _trees)
                if (!tree.IsDisposed)
                    foreach (TreeNode node in tree.Nodes)
                        roots.Add(node);
            return roots;
        }

        /// <summary>
        /// The rows' actions on a connected server: a query window on each New query row's database (a blank one:
        /// the login's default; each database once), and the first Select in tree row's database selected.
        /// </summary>
        internal static void Act(TreeNode node, object info, string urn, string server, IList<ServerEntry> rows)
        {
            if (rows.Count == 0) return;
            // Waits for Object Explorer in the background; the selection does not take the focus from the window.
            var select = rows.FirstOrDefault(r => r.SelectDatabase && !string.IsNullOrWhiteSpace(r.Database));
            if (select != null) SelectDatabase(node, urn, select.Database.Trim());
            var opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                string database = (row.Database ?? "").Trim();
                if (!row.OpenQuery || !opened.Add(database)) continue;
                try
                {
                    var ui = UIConnectionFor(info);
                    if (ui == null)
                    {
                        QuillHost.LogOnce("open-on-connect-ui", "Open query on connect: no connection from Object Explorer's Utils.GetUIConnectionWithDatabaseForNode");
                        return;
                    }
                    if (database.Length > 0) SetDatabase(ui, database);
                    if (QueryWindowOpener.OpenEmpty(ui))
                    {
                        string where = database.Length > 0 ? server + "." + database : server;
                        Log.Write($"Open query on connect: new query window on {where}");
                        QuillHost.SetStatus($"Quill: opened a query window on {where}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"Open query on connect ({server}.{database})", ex);
                }
            }
        }

        /// <summary>Selects a server's root node in Object Explorer and scrolls it into view.</summary>
        internal static void SelectServer(TreeNode node)
        {
            var tree = node?.TreeView;
            if (tree == null || tree.IsDisposed) return;
            tree.SelectedNode = node;
            node.EnsureVisible();
        }

        /// <summary>
        /// Expands the server's Databases folder and selects the database (not expanded), so the tree shows which
        /// database the window is on. Everything goes through Object Explorer's own asynchronous expand, as if
        /// clicked: a timer waits until the server node has finished building its folders, expands Databases
        /// (TreeNode.Expand, so OnBeforeExpand builds it in the background), waits for that build, then selects
        /// the database node.
        ///
        /// Not ObjectExplorerService.FindNode/SynchronizeTree: right after connecting, the server's folders are
        /// still being built on a worker thread, and SynchronizeTree can find the Databases node before it is in
        /// the tree (TreeView null). Its synchronous EnumerateChildren then marks the folder enumerated without
        /// adding anything, and the folder stays on "expanding..." until refreshed (SSMS 22).
        /// </summary>
        private static void SelectDatabase(TreeNode server, string serverUrn, string database) =>
            WhenDatabaseShown(server, serverUrn, database, "Open query on connect", node =>
            {
                node.TreeView.SelectedNode = node;
                node.EnsureVisible();
            });

        /// <summary>
        /// Runs <paramref name="found"/> with the database's node once the server's Databases folder has been built
        /// the way <see cref="SelectDatabase"/> describes (a timer; gives up after 60 s, logged with <paramref name="context"/>).
        /// A null database: as soon as the server node has built its folders, with the server node.
        /// </summary>
        internal static void WhenDatabaseShown(TreeNode server, string serverUrn, string database, string context, Action<TreeNode> found, Action<string> failed = null)
        {
            var tree = server?.TreeView;
            if (tree == null || tree.IsDisposed) return;
            string databaseUrn = serverUrn + "/Database[@Name='" + (database ?? "").Replace("'", "''") + "']";
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            bool expandedServer = false, expandedFolder = false;
            var timer = new Timer { Interval = 250 };
            void Stop()
            {
                timer.Stop();
                timer.Dispose();
            }
            void Fail(string why)
            {
                Stop();
                Log.Write(context + ": " + why);
                failed?.Invoke(why);
            }
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (tree.IsDisposed || server.TreeView == null) { Fail("the server is no longer in Object Explorer"); return; }
                    if (DateTime.UtcNow > deadline)
                    {
                        Fail($"gave up finding {database ?? "the server"} in Object Explorer (the tree did not finish loading in time)");
                        return;
                    }

                    // 1. The server node has built its folders, and they are in the tree.
                    if (!Settled(server))
                    {
                        if (!expandedServer && !server.IsExpanded && !Expanding(server) && Enumerated(server) == false)
                        {
                            expandedServer = true;
                            server.Expand();
                        }
                        return;
                    }
                    if (database == null)
                    {
                        Stop();
                        found(server);
                        return;
                    }
                    var folder = Child(server, n => PathEndsWith(n, "/Databases") || string.Equals(DisplayName(n), "Databases", StringComparison.OrdinalIgnoreCase));
                    if (folder == null)
                    {
                        Fail("no Databases folder under the server in Object Explorer");
                        return;
                    }

                    // 2. Databases expanded the normal way.
                    if (!expandedFolder)
                    {
                        expandedFolder = true;
                        if (!folder.IsExpanded) folder.Expand();
                        return;
                    }

                    // 3. Its databases built: select ours.
                    if (!Settled(folder)) return;
                    Stop();
                    var node = Child(folder, n => string.Equals(Urn(n), databaseUrn, StringComparison.OrdinalIgnoreCase))
                        ?? Child(folder, n => string.Equals(DisplayName(n), database, StringComparison.OrdinalIgnoreCase));
                    if (node == null)
                    {
                        Fail($"no database {database} in Object Explorer under {serverUrn}");
                        return;
                    }
                    found(node);
                }
                catch (Exception ex)
                {
                    Stop();
                    Log.Error($"{context} (find {database} in Object Explorer)", ex);
                    failed?.Invoke(ex.Message);
                }
            };
            timer.Start();
        }

        /// <summary>Not expanding, children enumerated (when Object Explorer says), and still in the tree.</summary>
        internal static bool Settled(TreeNode node) => node.TreeView != null && !Expanding(node) && Enumerated(node) != false;

        /// <summary>ExplorerHierarchyNode.Expanding: building its children in the background ("(expanding...)").</summary>
        private static bool Expanding(TreeNode node) => SsmsConnection.Prop(node, "Expanding") as bool? == true;

        /// <summary>ExplorerHierarchyNode.ChildrenEnumerated, or null when the node does not say.</summary>
        private static bool? Enumerated(TreeNode node) => SsmsConnection.Prop(node, "ChildrenEnumerated") as bool?;

        private static TreeNode Child(TreeNode parent, Func<TreeNode, bool> match)
        {
            foreach (TreeNode n in parent.Nodes)
                if (n.TreeView != null && match(n)) return n;
            return null;
        }

        /// <summary>The node's name without the "(expanding...)" its Text shows while loading.</summary>
        internal static string DisplayName(TreeNode node) => SsmsConnection.Prop(node, "DisplayName") as string ?? node.Text;

        /// <summary>ExplorerHierarchyNode.InvariantPath ("Server/Databases"): not translated, unlike the text.</summary>
        private static bool PathEndsWith(TreeNode node, string suffix) =>
            (SsmsConnection.Prop(node, "InvariantPath") as string)?.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>The node's URN (ContainedItem.Context.Context), as in Server[@Name='x']/Database[@Name='y'].</summary>
        internal static string Urn(TreeNode node) =>
            SsmsConnection.Prop(SsmsConnection.Prop(SsmsConnection.Prop(node, "ContainedItem"), "Context"), "Context") as string;

        /// <summary>A copy of the node's connection: ObjectExplorer's internal Utils.GetUIConnectionWithDatabaseForNode.</summary>
        internal static object UIConnectionFor(object nodeInformation)
        {
            var utils = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "ObjectExplorer")
                ?.GetType("Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.Utils");
            var method = utils?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "GetUIConnectionWithDatabaseForNode" && m.GetParameters().Length == 1);
            return method?.Invoke(null, new[] { nodeInformation });
        }

        /// <summary>
        /// ConnectionDlg's UIConnectionInfoUtil.SetDatabaseName (what New Query on a database node uses) when it is
        /// loaded, else the DATABASE advanced option (as History does).
        /// </summary>
        private static void SetDatabase(object ui, string database)
        {
            var util = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "ConnectionDlg")
                ?.GetType("Microsoft.SqlServer.Management.UI.ConnectionDlg.UIConnectionInfoUtil");
            var set = util?.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "SetDatabaseName" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType.IsInstanceOfType(ui));
            if (set != null)
            {
                set.Invoke(null, new[] { ui, database });
                return;
            }
            if (SsmsConnection.Prop(ui, "AdvancedOptions") is NameValueCollection options) options["DATABASE"] = database;
        }
    }
}
