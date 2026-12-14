using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Threading;
using Quill.Core.Analysis;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Features.History;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// objectExplorer.openQueryOnConnect: when Object Explorer connects to a server that a rule in
    /// objectExplorer.openQueryRules names, open a new query window on the rule's database, as if you had
    /// right-clicked the database and picked New Query.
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

        private static void Connected(TreeNode node)
        {
            var info = SsmsConnection.Prop(SsmsConnection.Prop(node, "ContainedItem"), "Context");
            if (info == null) return;
            string urn = SsmsConnection.Prop(info, "Context") as string ?? "";
            if (!urn.StartsWith("Server", StringComparison.Ordinal)) return; // Analysis Services, Integration Services, ...
            var connection = SsmsConnection.Prop(info, "Connection");
            string server = SsmsConnection.Prop(connection, "ServerName") as string;
            if (string.IsNullOrEmpty(server)) return;

            var settings = QuillHost.Engine.Settings;
            var databases = OpenQueryRules.DatabasesFor(settings, server);
            if (databases.Count == 0) return;
            // First, as it brings Object Explorer forward: the query window opened next takes the focus back.
            if (settings.ObjectExplorer.OpenQuerySelectsDatabase) SelectDatabase(node.TreeView, urn, databases[0]);
            foreach (var database in databases)
            {
                try
                {
                    var ui = UIConnectionFor(info);
                    if (ui == null)
                    {
                        QuillHost.LogOnce("open-on-connect-ui", "Open query on connect: no connection from Object Explorer's Utils.GetUIConnectionWithDatabaseForNode");
                        return;
                    }
                    SetDatabase(ui, database);
                    if (QueryWindowOpener.OpenEmpty(ui))
                    {
                        Log.Write($"Open query on connect: {server} -> new query window on {database}");
                        QuillHost.SetStatus($"Quill: opened a query window on {server}.{database}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"Open query on connect ({server}.{database})", ex);
                }
            }
        }

        /// <summary>
        /// Expands the server's Databases folder and selects the database, so the tree shows which database the
        /// window is on: Object Explorer's own FindNode and SynchronizeTree (what Synchronize uses). SynchronizeTree
        /// also expands the node it selects, later, once the folder has loaded; <see cref="KeepFolded"/> folds the
        /// database again when that happens.
        /// </summary>
        private static void SelectDatabase(TreeView tree, string serverUrn, string database)
        {
            try
            {
                var type = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "SqlWorkbench.Interfaces")
                    ?.GetType("Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.IObjectExplorerService");
                var service = type != null ? QuillHost.Services?.Get<object>(type) : null;
                var find = type?.GetMethod("FindNode");
                var sync = type?.GetMethod("SynchronizeTree");
                if (service == null || find == null || sync == null)
                {
                    QuillHost.LogOnce("open-on-connect-sync", "Open query on connect: no Object Explorer service to select the database with");
                    return;
                }
                var node = find.Invoke(service, new object[] { serverUrn + "/Database[@Name='" + database.Replace("'", "''") + "']" });
                if (node == null)
                {
                    Log.Write($"Open query on connect: no database {database} in Object Explorer under {serverUrn}");
                    return;
                }
                if (tree != null) KeepFolded(tree, database);
                sync.Invoke(service, new[] { node });
            }
            catch (Exception ex)
            {
                Log.Error($"Open query on connect (select {database} in Object Explorer)", ex);
            }
        }

        /// <summary>
        /// Folds the database node the first time it expands in the next 20 seconds (SynchronizeTree's doing; the
        /// folder loads in the background, so it comes after SynchronizeTree returns). Once only: a later expand is
        /// yours.
        /// </summary>
        private static void KeepFolded(TreeView tree, string database)
        {
            Timer expiry = null;
            TreeViewEventHandler onExpand = null;
            void Stop()
            {
                tree.AfterExpand -= onExpand;
                expiry?.Stop();
                expiry?.Dispose();
                expiry = null;
            }
            onExpand = (s, e) =>
            {
                try
                {
                    var n = e.Node;
                    if (n?.Parent == null || !string.Equals(n.Text, database, StringComparison.OrdinalIgnoreCase)) return;
                    Stop();
                    tree.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (n.TreeView != null && n.IsExpanded) n.Collapse();
                        }
                        catch (Exception ex)
                        {
                            Log.Error("Open query on connect (fold the database)", ex);
                        }
                    }));
                }
                catch (Exception ex)
                {
                    Log.Error("Open query on connect (fold the database)", ex);
                }
            };
            tree.AfterExpand += onExpand;
            expiry = new Timer { Interval = 20000 };
            expiry.Tick += (s, e) => Stop();
            expiry.Start();
        }

        /// <summary>A copy of the node's connection: ObjectExplorer's internal Utils.GetUIConnectionWithDatabaseForNode.</summary>
        private static object UIConnectionFor(object nodeInformation)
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
