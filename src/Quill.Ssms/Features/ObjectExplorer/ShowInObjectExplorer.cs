using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Quill.Core.Search;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// Show in Object Explorer (Find in Database's right-click, and F12 on a name in a query window): selects the
    /// object's node in Object Explorer and shows the tree.
    ///
    /// How: the server's root node (connecting Object Explorer with the query window's connection when it is not
    /// there), its database's node built the way Object Explorer builds it when clicked
    /// (<see cref="OpenQueryOnConnect.WhenDatabaseShown"/>), then down the folders to the object
    /// (<see cref="ObjectExplorerPath"/>: Tables; Programmability, Stored Procedures; ...), each expanded as if
    /// clicked and waited for, then the object's node selected. View.ObjectExplorer brings the tree to the front.
    ///
    /// Not IObjectExplorerService.FindNode and SynchronizeTree: FindNode only finds nodes Object Explorer has
    /// already built, so an object in a folder nobody had opened was never found.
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
                var connect = oe == null ? null
                    : oe.GetType().GetInterfaces().Select(i => i.GetMethod("ConnectToServer")).FirstOrDefault(m => m != null) ?? oe.GetType().GetMethod("ConnectToServer");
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
            OpenQueryOnConnect.WhenDatabaseShown(root, serverUrn, database, Context, start =>
            {
                var paths = ObjectExplorerPath.Paths(hit, serverUrn);
                Walk(start, paths, (node, found, label) =>
                {
                    var tree = node.TreeView;
                    if (tree == null || tree.IsDisposed)
                    {
                        status("Could not find " + hit.DisplayName + " in Object Explorer - the tree changed while looking");
                        return;
                    }
                    tree.SelectedNode = node;
                    node.EnsureVisible();
                    ShowTree();
                    shown?.Invoke(tree);
                    status(found ? "Selected " + hit.DisplayName + " in Object Explorer"
                        : "Could not find " + hit.DisplayName + " in Object Explorer; selected " + label);
                });
            }, why => status("Could not find " + hit.DisplayName + " in Object Explorer - " + why));
        }

        /// <summary>
        /// Goes down from <paramref name="start"/> along the first of <paramref name="paths"/> that leads all the
        /// way: at each node, expands it as if clicked (Object Explorer builds a folder in the background), waits
        /// until it has its children, and moves to the child that is the next step. A timer, so SSMS stays
        /// responsive; gives up after 60 s. <paramref name="done"/> hears the object's node, or the deepest node
        /// any path reached (and its name), with whether it was the object.
        /// </summary>
        private static void Walk(TreeNode start, List<ObjectExplorerStep[]> paths, Action<TreeNode, bool, string> done)
        {
            var tree = start.TreeView;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            int path = 0, step = 0, bestSteps = -1;
            var current = start;
            TreeNode best = start;
            string bestLabel = OpenQueryOnConnect.DisplayName(start);
            bool expandAsked = false;
            var timer = new Timer { Interval = 200 };

            void Finish(bool found)
            {
                timer.Stop();
                timer.Dispose();
                // An empty way (a kind Object Explorer does not list): its database is as near as it gets.
                if (found && paths[path].Length > 0) done(current, true, paths[path].Last().Label);
                else done(best, false, bestLabel);
            }

            // The next way, from the start again; false when there is none.
            bool NextPath()
            {
                if (path + 1 >= paths.Count) return false;
                path++;
                step = 0;
                current = start;
                expandAsked = false;
                return true;
            }

            timer.Tick += (s, e) =>
            {
                try
                {
                    // Levels already built are passed in one tick; one that has to be built ends the tick.
                    for (int guard = 0; guard < 64; guard++)
                    {
                        if (tree == null || tree.IsDisposed || current.TreeView == null)
                        {
                            Log.Write(Context + ": the tree changed while looking");
                            Finish(false);
                            return;
                        }
                        var steps = paths[path];
                        if (step >= steps.Length)
                        {
                            Finish(true);
                            return;
                        }
                        if (DateTime.UtcNow > deadline)
                        {
                            Log.Write($"{Context}: gave up after 60 s at {OpenQueryOnConnect.DisplayName(current)}, looking for {steps[step].Label}");
                            Finish(false);
                            return;
                        }
                        if (!expandAsked)
                        {
                            expandAsked = true;
                            if (!current.IsExpanded)
                            {
                                current.Expand();
                                return;
                            }
                        }
                        if (!OpenQueryOnConnect.Settled(current)) return;

                        var child = Child(current, steps[step]);
                        if (child != null)
                        {
                            current = child;
                            expandAsked = false;
                            if (step + 1 > bestSteps)
                            {
                                bestSteps = step + 1;
                                best = child;
                                bestLabel = steps[step].Label;
                            }
                            step++;
                            continue;
                        }
                        if (steps[step].Optional)
                        {
                            step++;
                            continue;
                        }
                        Log.Write($"{Context}: no {steps[step].Label} under {OpenQueryOnConnect.DisplayName(current)} (way {path + 1} of {paths.Count})");
                        if (!NextPath())
                        {
                            Finish(false);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(Context + " (walk)", ex);
                    Finish(false);
                }
            };
            timer.Start();
        }

        /// <summary>The child that best matches the step: by URN, then invariant name, then its text.</summary>
        private static TreeNode Child(TreeNode parent, ObjectExplorerStep step)
        {
            TreeNode best = null;
            int bestScore = 0;
            foreach (TreeNode n in parent.Nodes)
            {
                if (n.TreeView == null) continue;
                var info = SsmsConnection.Prop(SsmsConnection.Prop(n, "ContainedItem"), "Context");
                int score = step.Match(SsmsConnection.Prop(info, "Context") as string, SsmsConnection.Prop(info, "InvariantName") as string, OpenQueryOnConnect.DisplayName(n));
                if (score > bestScore)
                {
                    best = n;
                    bestScore = score;
                    if (score == 3) break;
                }
            }
            return best;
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
    }
}
