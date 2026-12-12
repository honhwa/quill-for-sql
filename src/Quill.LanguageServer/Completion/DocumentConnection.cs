using System;
using System.Collections.Generic;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Completion
{
    /// <summary>
    /// The server login a document's completion reads metadata with, built from quill/setConnection.
    /// Immutable. A connection string handed over by the mssql extension may carry a password: it is kept
    /// in memory only, never logged, and never part of <see cref="Key"/> or <see cref="ToString"/>.
    /// </summary>
    internal sealed class DocumentConnection
    {
        private readonly SqlConnectionStringBuilder _template;

        private DocumentConnection(SqlConnectionStringBuilder template, string server, string database, string authentication, string user, string source, string unsupportedReason)
        {
            _template = template;
            Server = server ?? "";
            Database = database ?? "";
            Authentication = authentication;
            User = user ?? "";
            Source = source ?? "";
            UnsupportedReason = unsupportedReason;
        }

        public string Server { get; }
        /// <summary>The database the editor is connected to ("" for the login's default).</summary>
        public string Database { get; }
        /// <summary>"integrated", "sqlLogin" or what the client reported.</summary>
        public string Authentication { get; }
        public string User { get; }
        public string Source { get; }

        /// <summary>Why metadata cannot be loaded for this connection (null when it can).</summary>
        public string UnsupportedReason { get; }
        public bool Supported => UnsupportedReason == null;

        /// <summary>Server + login: the metadata cache key. Never contains a password.</summary>
        public string Key => Server.ToUpperInvariant() + "|" + Authentication + "|" + User.ToUpperInvariant();

        public override string ToString() =>
            Server + " (" + (Authentication == Integrated ? "Windows" : Authentication == SqlLogin ? "SQL login " + User : Authentication) + ")";

        public const string Integrated = "integrated";
        public const string SqlLogin = "sqlLogin";

        /// <summary>A connection string for <paramref name="database"/> (null: the connection's own database).</summary>
        public string ConnectionString(string database)
        {
            if (!Supported) throw new InvalidOperationException(UnsupportedReason);
            var b = new SqlConnectionStringBuilder(_template.ConnectionString);
            var db = string.IsNullOrEmpty(database) ? Database : database;
            if (!string.IsNullOrEmpty(db)) b.InitialCatalog = db;
            else b.Remove("Initial Catalog");
            return b.ConnectionString;
        }

        /// <summary>
        /// Builds the connection from the client's message. Null when the message clears the connection.
        /// Throws <see cref="ArgumentException"/> for a connection string that does not parse (the message
        /// never contains the string itself).
        /// </summary>
        public static DocumentConnection From(SetConnectionParams p)
        {
            if (p == null) return null;
            if (!string.IsNullOrWhiteSpace(p.ConnectionString)) return FromConnectionString(p.ConnectionString, p.Source);
            if (string.IsNullOrWhiteSpace(p.Server)) return null;

            string auth = NormalizeAuthentication(p.Authentication);
            var b = Defaults(new SqlConnectionStringBuilder { DataSource = p.Server.Trim() });
            bool encrypt = p.Encrypt ?? false;
            b.Encrypt = encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional;
            // Without encryption the certificate is not checked anyway; with it, trust only when asked to.
            b.TrustServerCertificate = p.TrustServerCertificate ?? !encrypt;
            string reason = null;
            if (auth == Integrated) b.IntegratedSecurity = true;
            else if (auth == SqlLogin) reason = "a SQL login needs the password, which Quill only takes from the mssql extension at run time";
            else reason = "authentication '" + p.Authentication + "' is not supported";
            return new DocumentConnection(b, b.DataSource, p.Database?.Trim(), auth, auth == Integrated ? "" : p.User, p.Source, reason);
        }

        private static DocumentConnection FromConnectionString(string connectionString, string source)
        {
            var b = Parse(connectionString, out var skipped);
            Defaults(b);
            string auth;
            string reason = null;
            if (b.IntegratedSecurity)
            {
                auth = Integrated;
                b.UserID = "";
                b.Password = "";
            }
            else if (b.Authentication == SqlAuthenticationMethod.NotSpecified || b.Authentication == SqlAuthenticationMethod.SqlPassword)
            {
                auth = SqlLogin;
                if (string.IsNullOrEmpty(b.UserID)) reason = "the connection string has neither Integrated Security nor a user";
                else if (string.IsNullOrEmpty(b.Password)) reason = "no password was handed over for SQL login " + b.UserID;
            }
            else
            {
                auth = b.Authentication.ToString();
                reason = "authentication " + auth + " is not supported yet";
            }
            return new DocumentConnection(b, b.DataSource, b.InitialCatalog, auth, auth == Integrated ? "" : b.UserID, source, reason) { SkippedKeywords = skipped };
        }

        /// <summary>Keywords of the client's connection string this SqlClient does not know (left out). Never values.</summary>
        public IReadOnlyList<string> SkippedKeywords { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// Parses a connection string. A keyword this SqlClient does not know (the mssql extension may use a
        /// newer one) is left out instead of failing the whole connection.
        /// </summary>
        private static SqlConnectionStringBuilder Parse(string connectionString, out IReadOnlyList<string> skipped)
        {
            skipped = Array.Empty<string>();
            try
            {
                return new SqlConnectionStringBuilder(connectionString);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                // Fall through to keyword by keyword.
            }

            var generic = new DbConnectionStringBuilder();
            try
            {
                generic.ConnectionString = connectionString;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException)
            {
                // The exception text can quote the connection string (and its password): do not pass it on.
                throw new ArgumentException("The connection string does not parse");
            }
            var b = new SqlConnectionStringBuilder();
            var left = new List<string>();
            foreach (string key in generic.Keys)
            {
                try
                {
                    b[key] = generic[key];
                }
                catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException || ex is KeyNotFoundException)
                {
                    left.Add(key);
                }
            }
            skipped = left;
            return b;
        }

        /// <summary>Quill's own small pool, short timeouts, and a name that shows in sys.dm_exec_sessions.</summary>
        private static SqlConnectionStringBuilder Defaults(SqlConnectionStringBuilder b)
        {
            b.ApplicationName = "Quill";
            b.Pooling = true;
            b.MaxPoolSize = 4;
            b.ConnectTimeout = b.ConnectTimeout <= 0 ? 15 : Math.Min(b.ConnectTimeout, 15);
            b.PersistSecurityInfo = false;
            b.MultipleActiveResultSets = false;
            return b;
        }

        private static string NormalizeAuthentication(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Integrated;
            switch (value.Trim().ToLowerInvariant())
            {
                case "integrated":
                case "windows":
                case "sspi":
                    return Integrated;
                case "sqllogin":
                case "sql":
                    return SqlLogin;
                default:
                    return value.Trim();
            }
        }
    }
}
