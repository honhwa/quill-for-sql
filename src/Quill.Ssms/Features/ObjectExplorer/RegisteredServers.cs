using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.ObjectExplorer
{
    /// <summary>
    /// SSMS's Registered Servers (View > Registered Servers), and connecting Object Explorer the way it does. A
    /// registered server keeps everything a connection needs (sign-in, saved password, encryption, trust server
    /// certificate, port, timeouts, ...), so My Servers stores only its name.
    ///
    /// How (all by reflection; the same in SSMS 19 and 22):
    /// - the servers: RegisteredServersStore.LocalFileStore.DatabaseEngineServerGroup (Microsoft.SqlServer.Management.
    ///   RegisteredServers), groups walked depth first; each RegisteredServer has Name, ServerName and ServerType;
    /// - connecting a registered server: Utils.ConnectToObjectExplorer(RegisteredServer, IWin32Window, IServerType)
    ///   in RegisteredServersUI (what its Connect > Object Explorer does: it asks for a password that is not saved,
    ///   then IObjectExplorerService.ConnectToServer); IServerType from ConnectionDlg's UIConnectionInfoUtil.GetServerType;
    /// - any other server: the Connect dialog's most recent entry for it, as its server list fills the dialog in.
    ///   SSMS 21+: SqlPackageBase's ShellConnectionDialog.MatchConnectionInfoToMruEntry (what Registered Servers
    ///   uses for central management servers) copies the whole entry: sign-in, saved password, encryption, trust
    ///   server certificate and the other options. SSMS 19 keeps only the sign-in per server (ConnectionDlg's
    ///   MruLoginSettingsProvider: authentication, user name, saved password). Not in the history: Windows sign-in.
    ///   Then IObjectExplorerService.TryConnectToServerWithDialogFallback (SSMS 21+: the Connect dialog opens when
    ///   it fails), else Utils.ConnectToObjectExplorer(UIConnectionInfo, ...), which asks for a missing password.
    /// </summary>
    internal static class RegisteredServers
    {
        /// <summary>The RegisteredServers package (RegisteredServersUI.pkgdef), loaded before its Utils are used.</summary>
        private static readonly Guid PackageGuid = new Guid("1886ae28-9166-4759-8e1e-08c54dee6e7c");
        private const string RegisteredServersAssembly = "Microsoft.SqlServer.Management.RegisteredServers";
        private const string RegisteredServersUIAssembly = "Microsoft.SqlServer.Management.RegisteredServersUI";

        private static List<Entry> _cache;
        private static DateTime _cacheTime;

        public sealed class Entry
        {
            public string Name;
            public string ServerName;
            public object Server; // RegisteredServer
        }

        /// <summary>The database engine servers registered in SSMS (read again after a few seconds, in case they changed).</summary>
        public static List<Entry> All()
        {
            if (_cache != null && DateTime.UtcNow - _cacheTime < TimeSpan.FromSeconds(5)) return _cache;
            var list = new List<Entry>();
            try
            {
                var store = FindType(RegisteredServersAssembly, "Microsoft.SqlServer.Management.RegisteredServers.RegisteredServersStore");
                var local = store?.GetProperty("LocalFileStore", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                Walk(SsmsConnection.Prop(local, "DatabaseEngineServerGroup"), list, 0);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("registered-servers-read", "My Servers: could not read Registered Servers: " + Describe(ex));
            }
            _cache = list;
            _cacheTime = DateTime.UtcNow;
            return list;
        }

        private static void Walk(object group, List<Entry> list, int depth)
        {
            if (group == null || depth > 32) return;
            if (SsmsConnection.Prop(group, "RegisteredServers") is IEnumerable servers)
            {
                foreach (var s in servers)
                {
                    string name = SsmsConnection.Prop(s, "Name") as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    list.Add(new Entry { Name = name.Trim(), ServerName = (SsmsConnection.Prop(s, "ServerName") as string ?? "").Trim(), Server = s });
                }
            }
            if (SsmsConnection.Prop(group, "ServerGroups") is IEnumerable groups)
                foreach (var g in groups) Walk(g, list, depth + 1);
        }

        /// <summary>The registered server a My Servers row names: by registered name, else by server name. Null when none.</summary>
        public static Entry Find(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return null;
            var all = All();
            return all.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(e => string.Equals(e.ServerName, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The server a registered name connects to, or null when it is not a registered name.</summary>
        public static string ServerNameOf(string name)
        {
            var all = _cache ?? All();
            return all.FirstOrDefault(e => string.Equals(e.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase))?.ServerName;
        }

        /// <summary>
        /// <see cref="ServerNameOf"/> for any thread (environments are looked up off the UI thread too): there it
        /// reads only what was read before, and the store is read on the UI thread only.
        /// </summary>
        public static string ServerNameOfAnyThread(string name)
        {
            var all = _cache;
            if (all == null)
            {
                var app = System.Windows.Application.Current;
                if (app == null || !app.Dispatcher.CheckAccess()) return null;
                all = All();
            }
            return all.FirstOrDefault(e => string.Equals(e.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase))?.ServerName;
        }

        /// <summary>Connects Object Explorer to a registered server, or by name with Windows sign-in. False when it could not start.</summary>
        public static bool Connect(string name)
        {
            var registered = Find(name);
            LoadPackage();
            var utils = FindType(RegisteredServersUIAssembly, "Microsoft.SqlServer.Management.RegisteredServers.Utils", UIAssemblyPath());
            var connect = utils?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "ConnectToObjectExplorer" && m.GetParameters().Length == 3).ToList();
            var owner = Owner();

            if (registered != null)
            {
                var serverType = ServerTypeFor(SsmsConnection.Prop(registered.Server, "ServerType"));
                var method = connect?.FirstOrDefault(m => m.GetParameters()[0].ParameterType.IsInstanceOfType(registered.Server));
                if (method == null || serverType == null)
                {
                    QuillHost.LogOnce("registered-servers-connect", "My Servers: Registered Servers' Utils.ConnectToObjectExplorer or the server type was not found");
                    return false;
                }
                method.Invoke(null, new[] { registered.Server, owner, serverType });
                Log.Write("My Servers: connecting to a registered server");
                return true;
            }

            var engine = DatabaseEngineType();
            var info = NewConnectionInfo(name.Trim(), engine);
            if (info == null)
            {
                QuillHost.LogOnce("registered-servers-ui", "My Servers: could not make a UIConnectionInfo");
                return false;
            }
            bool fromHistory = FromConnectHistory(info, engine);
            var oe = ObjectExplorerService();
            var fallback = oe?.GetType().GetInterfaces().Select(i => i.GetMethod("TryConnectToServerWithDialogFallback")).FirstOrDefault(m => m != null)
                ?? oe?.GetType().GetMethod("TryConnectToServerWithDialogFallback");
            if (fallback != null)
            {
                fallback.Invoke(oe, new[] { info });
                Log.Write("My Servers: connecting by server name, " + (fromHistory ? "as last connected in the Connect dialog" : "Windows sign-in") + " (Connect dialog if it fails)");
                return true;
            }
            var byInfo = connect?.FirstOrDefault(m => m.GetParameters()[0].ParameterType.IsInstanceOfType(info));
            if (byInfo == null || engine == null)
            {
                QuillHost.LogOnce("registered-servers-connect-ui", "My Servers: no way to connect Object Explorer by server name");
                return false;
            }
            byInfo.Invoke(null, new[] { info, owner, engine });
            Log.Write("My Servers: connecting by server name, " + (fromHistory ? "with the sign-in last used in the Connect dialog" : "Windows sign-in"));
            return true;
        }

        // ------------------------------------------------------------------ the Connect dialog's history

        private static bool _historyMatched;

        /// <summary>
        /// Fills <paramref name="info"/> (server name, Windows sign-in) in from the Connect dialog's most recent entry
        /// for its server. True when there was one.
        /// </summary>
        private static bool FromConnectHistory(object info, object serverType)
        {
            try
            {
                var dialogType = FindType("SqlPackageBase", "Microsoft.SqlServer.Management.UI.VSIntegration.ShellConnectionDialog");
                var match = dialogType?.GetMethod("MatchConnectionInfoToMruEntry");
                if (match != null) return FromHistoryEntry(dialogType, match, info, serverType);
                return FromHistorySignIn(info, serverType);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("registered-servers-history", "My Servers: reading the Connect dialog's history: " + Describe(ex));
                return false;
            }
        }

        /// <summary>SSMS 21+: the whole history entry, through ShellConnectionDialog.MatchConnectionInfoToMruEntry.</summary>
        private static bool FromHistoryEntry(Type dialogType, MethodInfo match, object info, object serverType)
        {
            var dialog = Activator.CreateInstance(dialogType);
            try
            {
                dialogType.GetMethod("AddServer")?.Invoke(dialog, new[] { serverType });
                // Func<UIConnectionInfo, UIConnectionInfo, bool>: (history entry, ours).
                var predicate = Delegate.CreateDelegate(match.GetParameters()[1].ParameterType,
                    typeof(RegisteredServers).GetMethod(nameof(SameServerAs), BindingFlags.NonPublic | BindingFlags.Static));
                _historyMatched = false;
                match.Invoke(dialog, new[] { info, predicate });
                return _historyMatched;
            }
            finally
            {
                (dialog as IDisposable)?.Dispose();
            }
        }

        private static bool SameServerAs(object entry, object ours)
        {
            bool same = SameServer(SsmsConnection.Prop(entry, "ServerName") as string, SsmsConnection.Prop(ours, "ServerName") as string);
            if (same) _historyMatched = true;
            return same;
        }

        private static bool SameServer(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && Quill.Core.Analysis.ServerList.Matches(new Quill.Core.Settings.ServerEntry { Server = a.Trim() }, b);

        /// <summary>
        /// SSMS 19: the sign-in the Connect dialog keeps per server (MruLoginSettingsProvider, an ILoginSettingsProvider):
        /// authentication, its most recent user name and the saved password, if any.
        /// </summary>
        private static bool FromHistorySignIn(object info, object serverType)
        {
            var providerType = FindType("ConnectionDlg", "Microsoft.SqlServer.Management.UI.ConnectionDlg.MruLoginSettingsProvider");
            var api = providerType?.GetInterface("ILoginSettingsProvider");
            if (api == null) return false;
            var provider = Activator.CreateInstance(providerType);
            MethodInfo Method(string name, int count) => api.GetMethods().FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);

            string ours = SsmsConnection.Prop(info, "ServerName") as string;
            var names = Method("GetServerInstanceNames", 1)?.Invoke(provider, new[] { serverType }) as IEnumerable<string>;
            string server = names?.FirstOrDefault(n => SameServer(n, ours));
            if (server == null) return false;
            var auth = Method("GetAuthenticationType", 2)?.Invoke(provider, new[] { serverType, server }) as int?;
            if (auth == null) return false;
            var type = info.GetType();
            type.GetProperty("ServerName")?.SetValue(info, server);
            type.GetProperty("AuthenticationType")?.SetValue(info, auth.Value);
            if (auth.Value == 0) return true; // Windows sign-in: already set
            var users = Method("GetServerInstanceUsernames", 3)?.Invoke(provider, new[] { serverType, server, (object)auth.Value }) as IEnumerable<string>;
            string user = users?.FirstOrDefault();
            if (user == null) return true;
            type.GetProperty("UserName")?.SetValue(info, user);
            if (Method("GetPasswordHash", 4)?.Invoke(provider, new[] { serverType, server, user, (object)auth.Value }) is System.Security.SecureString password && password.Length > 0)
                type.GetProperty("InMemoryPassword")?.SetValue(info, password);
            return true;
        }

        /// <summary>A UIConnectionInfo for <paramref name="server"/> with Windows sign-in, as Registered Servers makes one.</summary>
        private static object NewConnectionInfo(string server, object serverType)
        {
            var type = FindType("Microsoft.SqlServer.RegSvrEnum", "Microsoft.SqlServer.Management.Smo.RegSvrEnum.UIConnectionInfo");
            if (type == null || serverType == null) return null;
            var info = Activator.CreateInstance(type);
            type.GetProperty("ServerName")?.SetValue(info, server);
            if (SsmsConnection.Prop(serverType, "ServerType") is Guid guid) type.GetProperty("ServerType")?.SetValue(info, guid);
            var util = ConnectionUtil();
            var setWindows = util?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "SetWindowsAuthentication" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType.IsInstanceOfType(info));
            if (setWindows != null) setWindows.Invoke(null, new object[] { info, true });
            else type.GetProperty("AuthenticationType")?.SetValue(info, 0);
            type.GetProperty("UserName")?.SetValue(info, Environment.UserDomainName + "\\" + Environment.UserName);
            return info;
        }

        /// <summary>UIConnectionInfoUtil.GetServerType(ServerType) for a RegisteredServer's ServerType.</summary>
        private static object ServerTypeFor(object serverType)
        {
            if (serverType == null) return null;
            var get = ConnectionUtil()?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "GetServerType" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == serverType.GetType());
            return get?.Invoke(null, new[] { serverType });
        }

        /// <summary>The database engine's IServerType: UIConnectionInfoUtil.GetServerType(ServerType.DatabaseEngine).</summary>
        private static object DatabaseEngineType()
        {
            var get = ConnectionUtil()?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "GetServerType" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum);
            if (get == null) return null;
            var engine = Enum.Parse(get.GetParameters()[0].ParameterType, "DatabaseEngine");
            return get.Invoke(null, new[] { engine });
        }

        private static Type ConnectionUtil() =>
            FindType("ConnectionDlg", "Microsoft.SqlServer.Management.UI.ConnectionDlg.UIConnectionInfoUtil");

        /// <summary>IObjectExplorerService (SqlWorkbench.Interfaces), the service Object Explorer offers.</summary>
        internal static object ObjectExplorerService()
        {
            var type = FindType("SqlWorkbench.Interfaces", "Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer.IObjectExplorerService");
            return type == null ? null : QuillHost.Services?.Get<object>(type);
        }

        private static void LoadPackage()
        {
            try
            {
                var shell = QuillHost.Services?.Get<IVsShell>(typeof(SVsShell));
                if (shell == null) return;
                var guid = PackageGuid;
                if (shell.IsPackageLoaded(ref guid, out _) >= 0) return;
                shell.LoadPackage(ref guid, out _);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("registered-servers-package", "My Servers: loading the Registered Servers package: " + ex.Message);
            }
        }

        private static string UIAssemblyPath()
        {
            try
            {
                string ide = AppDomain.CurrentDomain.BaseDirectory;
                using (var p = Process.GetCurrentProcess())
                    if (p.MainModule?.FileName != null) ide = Path.GetDirectoryName(p.MainModule.FileName);
                return Path.Combine(ide ?? "", "Extensions", "Application", RegisteredServersUIAssembly + ".dll");
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>A type from an SSMS assembly: loaded already, else loaded by name (or from <paramref name="path"/>).</summary>
        private static Type FindType(string assembly, string type, string path = null)
        {
            var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == assembly);
            if (loaded == null)
            {
                try
                {
                    loaded = path != null && File.Exists(path) ? Assembly.LoadFrom(path) : Assembly.Load(assembly);
                }
                catch (Exception ex)
                {
                    QuillHost.LogOnce("registered-servers-load-" + assembly, $"My Servers: could not load {assembly}: {ex.Message}");
                    return null;
                }
            }
            return loaded.GetType(type);
        }

        /// <summary>SSMS's main window, as the owner of the password prompt.</summary>
        private static IWin32Window Owner()
        {
            try
            {
                var shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell));
                if (shell != null && shell.GetDialogOwnerHwnd(out IntPtr hwnd) >= 0 && hwnd != IntPtr.Zero) return new WindowHandle(hwnd);
            }
            catch (Exception)
            {
                // No owner: the prompt still shows.
            }
            return null;
        }

        private static string Describe(Exception ex) => (ex is TargetInvocationException t && t.InnerException != null ? t.InnerException : ex).Message;

        private sealed class WindowHandle : IWin32Window
        {
            public WindowHandle(IntPtr handle) => Handle = handle;
            public IntPtr Handle { get; }
        }
    }
}
