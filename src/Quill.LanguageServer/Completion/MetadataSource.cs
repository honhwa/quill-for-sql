using System.Collections.Generic;
using Microsoft.Data.SqlClient;
using Quill.Core.Completion;

namespace Quill.LanguageServer.Completion
{
    /// <summary>A database's model together with the change probe taken just before it was read.</summary>
    internal sealed class LoadedDatabase
    {
        public LoadedDatabase(DatabaseModel model, string probe)
        {
            Model = model;
            Probe = probe;
        }

        public DatabaseModel Model { get; }
        /// <summary><see cref="MetadataLoader.ProbeChanges"/> result, or null when change detection is off.</summary>
        public string Probe { get; }
    }

    /// <summary>Where <see cref="MetadataCache"/> gets its data. Calls block; the cache runs them in the background.</summary>
    internal interface IMetadataSource
    {
        LoadedDatabase Load(DocumentConnection connection, string database, bool probe);
        string Probe(DocumentConnection connection, string database);
        List<string> LoadDatabaseNames(DocumentConnection connection);
        string LoadDefinition(DocumentConnection connection, string database, string schema, string name, int timeoutSeconds);
    }

    /// <summary>SQL Server through Microsoft.Data.SqlClient, on Quill's own pooled connections.</summary>
    internal sealed class SqlMetadataSource : IMetadataSource
    {
        public LoadedDatabase Load(DocumentConnection connection, string database, bool probe)
        {
            using (var conn = Open(connection, database))
            {
                string p = probe ? MetadataLoader.ProbeChanges(conn) : null;
                return new LoadedDatabase(MetadataLoader.Load(conn, database), p);
            }
        }

        public string Probe(DocumentConnection connection, string database)
        {
            using (var conn = Open(connection, database))
                return MetadataLoader.ProbeChanges(conn);
        }

        public List<string> LoadDatabaseNames(DocumentConnection connection)
        {
            using (var conn = Open(connection, "master"))
                return MetadataLoader.LoadDatabaseNames(conn);
        }

        public string LoadDefinition(DocumentConnection connection, string database, string schema, string name, int timeoutSeconds)
        {
            using (var conn = Open(connection, database))
                return MetadataLoader.LoadDefinition(conn, schema, name, timeoutSeconds);
        }

        private static SqlConnection Open(DocumentConnection connection, string database)
        {
            var conn = new SqlConnection(connection.ConnectionString(database));
            try
            {
                conn.Open();
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }
    }
}
