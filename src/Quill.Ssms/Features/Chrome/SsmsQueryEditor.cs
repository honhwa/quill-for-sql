using System;
using System.Collections;
using System.Data;
using System.Text.RegularExpressions;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>The connection of one query window, as its editor holds it.</summary>
    internal sealed class QueryConnection
    {
        public bool Connected { get; set; }
        public string Server { get; set; } = "";
        /// <summary>The live connection's current database (follows USE and the database box).</summary>
        public string Database { get; set; } = "";
        /// <summary>Login name, without the "(spid)" SSMS shows after it.</summary>
        public string User { get; set; } = "";
        /// <summary>The session id (spid) SSMS shows after the login, or "".</summary>
        public string Spid { get; set; } = "";
    }

    /// <summary>
    /// Reads SSMS's query editor control (the window frame's DocView: SqlScriptEditorControl, derived from
    /// ScriptAndResultsEditorControl in SQLEditors.dll) by reflection. Verified against SSMS 17 (14.0) and 19 (16.200):
    /// - m_connectionInfoList (UIConnectionGroupInfo, a List of UIConnectionInfo: ServerName, UserName, AuthenticationType)
    /// - m_connection (IDbConnection; State, Database)
    /// - statusBarManager (QEStatusBarManager: LoginName "login (spid)", IsInitialized, singleServerBackColor,
    ///   isMultiServerConnection, UpdateStatusBar())
    /// - UpdateWindowCaption() (recomputes SSMS's own tab caption)
    /// </summary>
    internal static class SsmsQueryEditor
    {
        private static readonly Regex Spid = new Regex(@"\s*\((\d+)\)\s*$", RegexOptions.CultureInvariant);

        /// <summary>True for SSMS's query editor (other documents, such as designers, are left alone).</summary>
        public static bool IsQueryEditor(object docView) => Reflect.Has(docView, "m_connectionInfoList") && Reflect.Has(docView, "m_connection");

        public static QueryConnection Read(object docView)
        {
            var result = new QueryConnection();
            if (docView == null) return result;
            var connection = Reflect.Get(docView, "m_connection") as IDbConnection;
            if (connection == null || connection.State != ConnectionState.Open) return result;

            object info = null;
            if (Reflect.Get(docView, "m_connectionInfoList") is IList list && list.Count > 0) info = list[0];
            result.Server = Reflect.Get(info, "ServerName") as string ?? "";
            if (result.Server.Length == 0) result.Server = SafeDataSource(connection);
            result.Database = SafeDatabase(connection);
            result.User = Login(docView, info);
            var spid = Spid.Match(Reflect.Get(Reflect.Get(docView, "statusBarManager"), "LoginName") as string ?? "");
            if (spid.Success) result.Spid = spid.Groups[1].Value;
            result.Connected = result.Server.Length > 0;
            return result;
        }

        private static string Login(object docView, object info)
        {
            var login = Reflect.Get(Reflect.Get(docView, "statusBarManager"), "LoginName") as string;
            if (!string.IsNullOrWhiteSpace(login)) return Spid.Replace(login, "").Trim();
            var user = Reflect.Get(info, "UserName") as string;
            if (!string.IsNullOrWhiteSpace(user)) return user.Trim();
            // Windows authentication: SSMS shows DOMAIN\user.
            return Reflect.Get(info, "AuthenticationType") is int auth && auth == 0 ? Environment.UserDomainName + "\\" + Environment.UserName : "";
        }

        private static string SafeDatabase(IDbConnection connection)
        {
            try
            {
                return connection.Database ?? "";
            }
            catch (Exception)
            {
                return ""; // multi-server connections do not have one
            }
        }

        private static string SafeDataSource(IDbConnection connection)
        {
            try
            {
                return (connection as System.Data.Common.DbConnection)?.DataSource ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Asks SSMS to rebuild its own tab caption (used when Quill stops overriding it).</summary>
        public static void UpdateWindowCaption(object docView) => Reflect.Invoke(docView, "UpdateWindowCaption");

        /// <summary>The query window's status bar manager when it can be colored (initialized, single server).</summary>
        public static object StatusBar(object docView)
        {
            var manager = Reflect.Get(docView, "statusBarManager");
            if (manager == null) return null;
            if (!(Reflect.Get(manager, "IsInitialized") is bool initialized) || !initialized) return null;
            if (Reflect.Get(manager, "isMultiServerConnection") is bool multi && multi) return null;
            return Reflect.Field(manager, "singleServerBackColor") != null ? manager : null;
        }
    }
}
