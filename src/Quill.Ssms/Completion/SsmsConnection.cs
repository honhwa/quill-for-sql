using System;
using System.Collections.Specialized;
using System.Data.SqlClient;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// The connection of the active query window, read from SSMS through reflection (no reference to SSMS
    /// assemblies, whose versions differ per release):
    /// ServiceCache.ScriptFactory.CurrentlyActiveWndConnectionInfo.UIConnectionInfo (SqlPackageBase).
    /// Verified in SSMS 17 (14.0.0.0) and SSMS 19 (16.200.0.0).
    /// </summary>
    internal sealed class SsmsConnection
    {
        public string Server { get; private set; } = "";
        public string User { get; private set; } = "";
        public int AuthenticationType { get; private set; }
        /// <summary>The database picked in the connect dialog ("" for the login's default).</summary>
        public string InitialDatabase { get; private set; } = "";
        public bool Encrypt { get; private set; }
        public bool TrustServerCertificate { get; private set; }
        private SecureString _password;

        /// <summary>Server + login: the cache key for metadata (never includes the password).</summary>
        public string Key => Server.ToUpperInvariant() + "|" + AuthenticationType + "|" + User.ToUpperInvariant();

        public bool Supported => AuthenticationType == 0 || AuthenticationType == 1;

        public override string ToString() => $"{Server} ({(AuthenticationType == 0 ? "Windows" : AuthenticationType == 1 ? "SQL login " + User : "auth type " + AuthenticationType)})";

        public string ConnectionString(string database)
        {
            var b = new SqlConnectionStringBuilder
            {
                DataSource = Server,
                ApplicationName = "Quill",
                ConnectTimeout = 15,
                Pooling = true,
                MaxPoolSize = 4,
                Encrypt = Encrypt,
                TrustServerCertificate = TrustServerCertificate || !Encrypt,
            };
            if (!string.IsNullOrEmpty(database)) b.InitialCatalog = database;
            if (AuthenticationType == 0) b.IntegratedSecurity = true;
            else
            {
                b.UserID = User;
                b.Password = Plain(_password);
            }
            return b.ConnectionString;
        }

        private static Type _serviceCache;
        private static bool _searched;

        /// <summary>The active window's connection, or null when it has none or SSMS's types are not found.</summary>
        public static SsmsConnection Current()
        {
            try
            {
                var sc = ServiceCacheType();
                if (sc == null) return null;
                var factory = sc.GetProperty("ScriptFactory", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                if (factory == null) return null;
                var wnd = Prop(factory, "CurrentlyActiveWndConnectionInfo");
                if (wnd == null) return null;
                return FromUi(Prop(wnd, "UIConnectionInfo"));
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("conn-err:" + ex.GetType().Name, "Reading the SSMS connection failed: " + ex);
                return null;
            }
        }

        /// <summary>SSMS's UIConnectionInfo for a connection (a query window's, Object Explorer's), or null.</summary>
        public object UiConnection { get; private set; }

        /// <summary>A connection from SSMS's UIConnectionInfo (any query window's), or null without a server.</summary>
        public static SsmsConnection FromUi(object ui)
        {
            try
            {
                if (ui == null) return null;
                var c = new SsmsConnection
                {
                    Server = Prop(ui, "ServerName") as string ?? "",
                    User = Prop(ui, "UserName") as string ?? "",
                    AuthenticationType = Prop(ui, "AuthenticationType") is int t ? t : 0,
                };
                if (c.Server.Length == 0) return null;
                var adv = Prop(ui, "AdvancedOptions") as NameValueCollection;
                if (adv != null)
                {
                    string db = adv["DATABASE"];
                    if (!string.IsNullOrEmpty(db) && !db.StartsWith("<", StringComparison.Ordinal)) c.InitialDatabase = db;
                    c.Encrypt = IsTrue(adv["ENCRYPT_CONNECTION"]) || IsTrue(adv["Encrypt"]);
                    c.TrustServerCertificate = IsTrue(adv["TRUST_SERVER_CERTIFICATE"]) || IsTrue(adv["TrustServerCertificate"]);
                    QuillHost.LogOnce("advkeys", "UIConnectionInfo.AdvancedOptions keys: " + string.Join(", ", adv.AllKeys));
                }
                if (c.AuthenticationType == 1)
                {
                    var pw = Prop(ui, "Password") as string;
                    if (!string.IsNullOrEmpty(pw)) c._password = Secure(pw);
                    else if (Prop(ui, "InMemoryPassword") is SecureString ss) c._password = ss.Copy();
                }
                c.UiConnection = ui;
                return c;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("conn-err:" + ex.GetType().Name, "Reading the SSMS connection failed: " + ex);
                return null;
            }
        }

        internal static Type ServiceCacheType()
        {
            if (_serviceCache != null || _searched) return _serviceCache;
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SqlPackageBase");
            if (asm == null) return null; // not loaded yet: look again next time
            _searched = true;
            _serviceCache = asm.GetType("Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache");
            Log.Write($"ServiceCache from {asm.GetName()}: {(_serviceCache != null ? "found" : "missing")}");
            return _serviceCache;
        }

        /// <summary>DTE (ServiceCache.ExtensibilityModel), for the active window caption.</summary>
        public static object Dte()
        {
            try
            {
                return ServiceCacheType()?.GetProperty("ExtensibilityModel", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Reads a property from the object's class or any interface it implements (explicit implementations too).</summary>
        internal static object Prop(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p == null)
            {
                foreach (var i in t.GetInterfaces())
                {
                    p = i.GetProperty(name);
                    if (p != null) break;
                }
            }
            if (p != null) return p.GetValue(o);
            if (Marshal.IsComObject(o))
                return t.InvokeMember(name, BindingFlags.GetProperty, null, o, null);
            return null;
        }

        private static bool IsTrue(string s) => string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";

        private static SecureString Secure(string s)
        {
            var ss = new SecureString();
            foreach (char ch in s) ss.AppendChar(ch);
            ss.MakeReadOnly();
            return ss;
        }

        private static string Plain(SecureString ss)
        {
            if (ss == null) return "";
            IntPtr p = IntPtr.Zero;
            try
            {
                p = Marshal.SecureStringToGlobalAllocUnicode(ss);
                return Marshal.PtrToStringUni(p) ?? "";
            }
            finally
            {
                if (p != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(p);
            }
        }

        /// <summary>
        /// The window's current database from its caption, "SQLQuery1.sql - SERVER.Database (login (53))".
        /// Null when the caption does not have that shape.
        /// </summary>
        public static string DatabaseFromCaption(string caption, string server)
        {
            if (string.IsNullOrEmpty(caption) || string.IsNullOrEmpty(server)) return null;
            int at = caption.IndexOf(" - " + server + ".", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            string rest = caption.Substring(at + 3 + server.Length + 1);
            int end = rest.IndexOf(" (", StringComparison.Ordinal);
            string db = (end >= 0 ? rest.Substring(0, end) : rest).Trim().TrimEnd('*').Trim();
            return db.Length == 0 ? null : db;
        }
    }
}
