using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Core.Analysis;
using Quill.Core.Settings;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// My Servers (QuillSettings.Servers): a drop-down on the Standard toolbar and in Tools > Quill listing the rows
    /// with In menu on, and Object Explorer connected at startup to the rows with At startup on.
    ///
    /// The menu's items are one dynamic command (Quill.vsct cmdidMyServersFirst, DynamicItemStart): the shell asks
    /// for FirstItemId, FirstItemId + 1, ... until one is not supported. A priority command target answers, so the
    /// list is right before QuillPackage itself has loaded (SSMS 21+ load it only when a Quill command runs); the
    /// package passes them here too. A server Object Explorer is connected to is checked.
    ///
    /// Picking a server that is not connected connects it (<see cref="RegisteredServers.Connect"/>); then
    /// <see cref="OpenQueryOnConnect"/> runs the New query and Select in tree of every row that matches it. Picking
    /// one that is connected does that row's New query and Select in tree again, or selects the server in Object
    /// Explorer when both are off.
    /// </summary>
    internal static class MyServers
    {
        /// <summary>cmdidMyServersFirst in Quill.vsct; the items use the ids after it.</summary>
        public const uint FirstItemId = 0x0400;
        public const int MaxItems = 64;
        /// <summary>cmdidEditMyServers in Quill.vsct.</summary>
        public const uint EditId = 0x0211;

        private const uint TextName = 1; // OLECMDTEXTF_NAME
        private static uint _cookie;
        private static bool _registered;
        private static bool _startupDone;

        public static bool IsCommand(uint id) => id == EditId || (id >= FirstItemId && id < FirstItemId + MaxItems);

        public static void Start()
        {
            // A row may name a server by its registration, also for the environment it gives (EnvironmentResolver).
            EnvironmentResolver.RegisteredServerName = RegisteredServers.ServerNameOfAnyThread;
            Register();
            ConnectAtStartup();
        }

        private static void Register()
        {
            if (_registered) return;
            try
            {
                var register = QuillHost.Services?.Get<IVsRegisterPriorityCommandTarget>(typeof(SVsRegisterPriorityCommandTarget));
                if (register == null) return;
                _registered = register.RegisterPriorityCommandTarget(0, new Target(), out _cookie) >= 0;
                if (!_registered) Log.Write("My Servers: could not register the menu's command target; the menu fills in once Quill's package loads");
            }
            catch (Exception ex)
            {
                Log.Error("My Servers: registering the menu's command target", ex);
            }
        }

        private static List<ServerEntry> Rows() => ServerList.MenuRows(QuillHost.Engine?.Settings);

        // ------------------------------------------------------------------ the menu

        /// <summary>The status (and, for the items, the text) of a My Servers command; NOTSUPPORTED past the last item.</summary>
        public static int QueryStatus(uint id, ref uint flags, IntPtr text)
        {
            if (id == EditId)
            {
                flags = OleCmdFlags.Supported | OleCmdFlags.Enabled;
                return HResult.S_OK;
            }
            int index = (int)(id - FirstItemId);
            var rows = Rows();
            if (index == 0 && rows.Count == 0)
            {
                flags = OleCmdFlags.Supported;
                SetText(text, "No servers yet");
                return HResult.S_OK;
            }
            if (index >= rows.Count) return HResult.OLECMDERR_E_NOTSUPPORTED;
            var row = rows[index];
            flags = OleCmdFlags.Supported | OleCmdFlags.Enabled;
            if (ConnectedRoot(row) != null) flags |= OleCmdFlags.Latched;
            SetText(text, Label(row));
            return HResult.S_OK;
        }

        public static void Exec(uint id)
        {
            if (id == EditId)
            {
                SettingsWindow.Open("servers");
                return;
            }
            var rows = Rows();
            int index = (int)(id - FirstItemId);
            if (index < 0 || index >= rows.Count) return;
            Pick(rows[index]);
        }

        /// <summary>
        /// The row's name (Cloud Prod), else "server" or "server (database)"; &amp; doubled so it is not read as an
        /// access key.
        /// </summary>
        private static string Label(ServerEntry row)
        {
            string server = row.Server.Trim(), database = (row.Database ?? "").Trim(), name = (row.Name ?? "").Trim();
            string label = name.Length > 0 ? name : database.Length > 0 ? server + " (" + database + ")" : server;
            return label.Replace("&", "&&");
        }

        private static void Pick(ServerEntry row)
        {
            var root = ConnectedRoot(row);
            if (root != null && OpenQueryOnConnect.ServerNode(root, out var info, out var urn, out var server))
            {
                if (row.OpenQuery || (row.SelectDatabase && !string.IsNullOrWhiteSpace(row.Database)))
                    OpenQueryOnConnect.Act(root, info, urn, server, new[] { row });
                else
                    OpenQueryOnConnect.SelectServer(root);
                return;
            }
            if (!RegisteredServers.Connect(row.Server))
                QuillHost.SetStatus("Quill: could not connect to " + row.Server.Trim() + " - see Quill's log");
        }

        /// <summary>Object Explorer's root node for the row's server, or null when it is not connected.</summary>
        private static TreeNode ConnectedRoot(ServerEntry row)
        {
            foreach (var node in OpenQueryOnConnect.Roots())
            {
                try
                {
                    if (OpenQueryOnConnect.ServerNode(node, out _, out _, out var server) && ServerList.Matches(row, server, RegisteredServers.ServerNameOf))
                        return node;
                }
                catch (Exception)
                {
                    // A node being torn down: not connected.
                }
            }
            return null;
        }

        /// <summary>Writes a command's text into the shell's OLECMDTEXT (when it asks for the name).</summary>
        internal static void SetText(IntPtr text, string value)
        {
            if (text == IntPtr.Zero) return;
            // OLECMDTEXT: uint cmdtextf, uint cwActual, uint cwBuf, then cwBuf WCHARs.
            if ((uint)Marshal.ReadInt32(text, 0) != TextName) return;
            int capacity = Marshal.ReadInt32(text, 8);
            if (capacity <= 0) return;
            int count = Math.Min(capacity - 1, value.Length);
            Marshal.Copy(value.ToCharArray(), 0, text + 12, count);
            Marshal.WriteInt16(text, 12 + count * 2, 0);
            Marshal.WriteInt32(text, 4, count + 1);
        }

        private sealed class Target : IOleCommandTarget
        {
            public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
            {
                if (pguidCmdGroup != Guids.CmdSet || cCmds == 0 || prgCmds == null || prgCmds.Length == 0) return HResult.OLECMDERR_E_NOTSUPPORTED;
                if (!IsCommand(prgCmds[0].cmdID)) return HResult.OLECMDERR_E_NOTSUPPORTED;
                try
                {
                    return MyServers.QueryStatus(prgCmds[0].cmdID, ref prgCmds[0].cmdf, pCmdText);
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("my-servers-status", "My Servers: menu status failed: " + ex.Message);
                    return HResult.OLECMDERR_E_NOTSUPPORTED;
                }
            }

            public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
            {
                if (pguidCmdGroup != Guids.CmdSet || !IsCommand(nCmdID)) return HResult.OLECMDERR_E_NOTSUPPORTED;
                if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) return HResult.S_OK;
                try
                {
                    MyServers.Exec(nCmdID);
                }
                catch (Exception ex)
                {
                    Log.Error("My Servers", ex);
                    QuillHost.SetStatus("Quill: " + ex.Message);
                }
                return HResult.S_OK;
            }
        }

        // ------------------------------------------------------------------ at startup

        /// <summary>SSMS's own package (SqlStudio), which runs the startup option (the Connect dialog).</summary>
        private static readonly Guid SqlStudioPackage = new Guid("04401ff3-8b0f-4d2d-85eb-2a3542867a8b");

        /// <summary>
        /// With servers to connect at startup, SSMS's own Connect dialog at startup (its startup option, Tools >
        /// Options > Environment > Startup) is not wanted. Two ways, as Quill may load before or after SSMS runs it:
        ///
        /// Before: SSMS 21+ skip the option when started with -quiet. SqlStudio.RunStartupAction waits for the shell,
        /// then reads the package's quietMode field on an idle moment; Quill sets that field (it has no other use).
        ///
        /// After (Quill loads in the background, so usually): the dialog is open. A timer, which runs inside the
        /// dialog's modal loop, finds it and closes it, as Cancel does. A Connect dialog is SSMS's startup one only
        /// when SSMS's startup routine is on the stack below the timer (SqlStudio's RunStartupAction in SSMS 21+, its
        /// OnCmdUIContextChanged in SSMS 17-20), so a Connect dialog opened any other way is left alone.
        /// </summary>
        public static void SkipSsmsStartupDialog()
        {
            try
            {
                if (ServerList.StartupRows(QuillHost.Engine?.Settings).Count == 0 || !StartingUp()) return;
                SetQuietMode();
                WatchForStartupDialog();
            }
            catch (Exception ex)
            {
                Log.Error("My Servers: skipping SSMS's Connect dialog at startup", ex);
            }
        }

        private static void SetQuietMode()
        {
            var shell = QuillHost.Services?.Get<IVsShell>(typeof(SVsShell));
            var guid = SqlStudioPackage;
            if (shell == null || shell.IsPackageLoaded(ref guid, out IVsPackage package) < 0 || package == null) return;
            var quiet = package.GetType().GetField("quietMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (quiet == null || quiet.FieldType != typeof(bool) || (bool)quiet.GetValue(package)) return;
            quiet.SetValue(package, true);
            Log.Write("My Servers: set SSMS's quiet mode, so it skips its Connect dialog at startup");
        }

        private static void WatchForStartupDialog()
        {
            DateTime until;
            using (var p = Process.GetCurrentProcess())
                until = p.StartTime + TimeSpan.FromSeconds(150);
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (DateTime.Now > until)
                    {
                        timer.Stop();
                        return;
                    }
                    if (!DialogOpen() || !InSsmsStartupAction()) return;
                    string closed = CloseConnectDialog();
                    if (closed == null) return;
                    timer.Stop();
                    Log.Write("My Servers: closed SSMS's Connect dialog at startup (" + closed + "); connecting the servers set to connect at startup");
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    Log.Error("My Servers: closing SSMS's Connect dialog at startup", ex);
                }
            };
            timer.Start();
        }

        /// <summary>SSMS's startup routine is on the stack: the open dialog is the one it opened.</summary>
        private static bool InSsmsStartupAction()
        {
            foreach (var frame in new StackTrace(false).GetFrames() ?? new StackFrame[0])
            {
                var method = frame.GetMethod();
                if (method == null) continue;
                bool inSqlStudio = false;
                for (var t = method.DeclaringType; t != null && !inSqlStudio; t = t.DeclaringType)
                    inSqlStudio = t.Name == "SqlStudio" && (t.Namespace ?? "").StartsWith("Microsoft.SqlServer.Management", StringComparison.Ordinal);
                if (!inSqlStudio) continue;
                string names = method.Name + "|" + method.DeclaringType.Name;
                if (names.Contains("RunStartupAction") || names.Contains("OnCmdUIContextChanged")) return true;
            }
            return false;
        }

        /// <summary>Closes the open Connect dialog as Cancel does; returns its type's name, or null when none is open.</summary>
        private static string CloseConnectDialog()
        {
            // SSMS 21+: a WPF window (Microsoft.SqlServer.ConnectionDlg.UI.ConnectionDialogFrame).
            var app = System.Windows.Application.Current;
            if (app != null)
            {
                foreach (var window in app.Windows.Cast<System.Windows.Window>().ToList())
                {
                    if (!window.IsVisible || !IsConnectDialog(window.GetType())) continue;
                    window.Close();
                    return window.GetType().Name;
                }
            }
            // SSMS 17-20 (and the classic dialog): a Windows Forms dialog.
            foreach (var form in Application.OpenForms.Cast<Form>().ToList())
            {
                if (!form.Visible || !form.Modal || !IsConnectDialog(form.GetType())) continue;
                form.DialogResult = DialogResult.Cancel;
                return form.GetType().Name;
            }
            return null;
        }

        private static bool IsConnectDialog(Type type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.Name == "ConnectionDialogFrame" || t.Name == "ConnectionDialog") return true;
            return false;
        }

        /// <summary>
        /// Connects the At startup rows once, while SSMS is starting: after any dialog SSMS opens at startup (its
        /// own Connect dialog) has closed, so a server connected there is not connected twice.
        /// </summary>
        private static void ConnectAtStartup()
        {
            if (_startupDone) return;
            _startupDone = true;
            if (ServerList.StartupRows(QuillHost.Engine?.Settings).Count == 0 || !StartingUp()) return;
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) =>
            {
                try
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        timer.Stop();
                        Log.Write("My Servers: gave up connecting at startup (a dialog stayed open)");
                        return;
                    }
                    if (DialogOpen()) return;
                    timer.Stop();
                    foreach (var row in ServerList.StartupRows(QuillHost.Engine?.Settings))
                    {
                        if (ConnectedRoot(row) != null) continue;
                        try
                        {
                            RegisteredServers.Connect(row.Server);
                        }
                        catch (Exception ex)
                        {
                            Log.Error("My Servers: connecting at startup", ex);
                        }
                    }
                }
                catch (Exception ex)
                {
                    timer.Stop();
                    Log.Error("My Servers: connecting at startup", ex);
                }
            };
            timer.Start();
        }

        /// <summary>SSMS's main window is disabled while a modal dialog (the Connect dialog at startup) is open.</summary>
        private static bool DialogOpen()
        {
            var main = System.Windows.Application.Current?.MainWindow;
            IntPtr hwnd = main != null ? new System.Windows.Interop.WindowInteropHelper(main).Handle : IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
                using (var p = Process.GetCurrentProcess())
                    hwnd = p.MainWindowHandle;
            return hwnd != IntPtr.Zero && !IsWindowEnabled(hwnd);
        }

        private static bool StartingUp()
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                    return DateTime.Now - p.StartTime < TimeSpan.FromSeconds(120);
            }
            catch (Exception)
            {
                return false;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}
