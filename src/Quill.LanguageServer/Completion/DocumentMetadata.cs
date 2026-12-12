using System;
using System.Collections.Generic;
using Quill.Core.Completion;

namespace Quill.LanguageServer.Completion
{
    /// <summary>
    /// <see cref="ICompletionMetadata"/> for one request in one document: its connection and the database in
    /// use at the caret. Nothing here blocks except <see cref="GetDefinition"/> in an explicit expansion.
    /// </summary>
    internal sealed class DocumentMetadata : ICompletionMetadata
    {
        /// <summary>How long an explicit ALTER expansion waits for the definition.</summary>
        public static readonly TimeSpan DefinitionWait = TimeSpan.FromSeconds(10);

        /// <summary>
        /// What <see cref="GetDefinition"/> returns while building a list: just enough for Core to see that the
        /// expansion applies. The real definition is fetched when the user picks the expansion.
        /// </summary>
        internal const string DefinitionPlaceholder = "CREATE PROCEDURE quill_placeholder AS RETURN";

        private readonly MetadataCache _cache;
        private readonly bool _fetchDefinitions;
        private DatabaseModel _current;
        private bool _currentRead;

        /// <param name="fetchDefinitions">
        /// True for quill/expandAtCaret: definitions are read from the server (bounded wait). False while
        /// building a completion list: <see cref="GetDefinition"/> only says whether the object exists.
        /// </param>
        public DocumentMetadata(MetadataCache cache, DocumentConnection connection, string database, bool fetchDefinitions)
        {
            _cache = cache;
            Connection = connection;
            Database = database;
            _fetchDefinitions = fetchDefinitions;
        }

        public DocumentConnection Connection { get; }
        public string Database { get; }

        /// <summary>Something this request asked for is still loading: the list is incomplete.</summary>
        public bool Pending { get; private set; }

        /// <summary>State of the current database after <see cref="Current"/> was read.</summary>
        public MetadataState State { get; private set; }

        /// <summary>Error from the last definition fetch, for the status bar.</summary>
        public string DefinitionError { get; private set; }

        public DatabaseModel Current
        {
            get
            {
                if (!_currentRead)
                {
                    _current = _cache.GetModel(Connection, Database, out var state);
                    State = state;
                    if (state == MetadataState.Loading) Pending = true;
                    _currentRead = true;
                }
                return _current;
            }
        }

        public IReadOnlyList<string> DatabaseNames
        {
            get
            {
                var names = _cache.GetDatabaseNames(Connection, out bool loading);
                if (loading) Pending = true;
                return names;
            }
        }

        public DatabaseModel GetDatabase(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (string.Equals(name, Database, StringComparison.OrdinalIgnoreCase)) return Current;
            var model = _cache.GetModel(Connection, name, out var state);
            if (state == MetadataState.Loading) Pending = true;
            return model;
        }

        public string GetDefinition(string database, string schema, string name)
        {
            if (string.IsNullOrEmpty(database)) database = Database;
            if (!_fetchDefinitions)
            {
                var o = GetDatabase(database)?.Find(schema, name);
                return o != null && IsModule(o.Kind) ? DefinitionPlaceholder : null;
            }
            var text = _cache.LoadDefinition(Connection, database, schema, name, DefinitionWait, out var error);
            DefinitionError = error;
            return text;
        }

        private static bool IsModule(DbObjectKind kind) =>
            kind == DbObjectKind.Procedure || kind == DbObjectKind.ScalarFunction || kind == DbObjectKind.TableFunction
            || kind == DbObjectKind.View || kind == DbObjectKind.Trigger;
    }
}
