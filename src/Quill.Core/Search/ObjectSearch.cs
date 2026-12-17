using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Quill.Core.Completion;

namespace Quill.Core.Search
{
    /// <summary>Which kinds of objects to search.</summary>
    [Flags]
    public enum SearchKinds
    {
        None = 0,
        Tables = 1,
        Views = 2,
        Procedures = 4,
        Functions = 8,
        Triggers = 16,
        Constraints = 32,
        /// <summary>Synonyms, sequences, types, rules, queues.</summary>
        Other = 64,
        /// <summary>SQL Server Agent jobs (msdb): their names, step names and step commands.</summary>
        Jobs = 128,
        All = 255,
    }

    /// <summary>What to look in.</summary>
    [Flags]
    public enum SearchMatch
    {
        None = 0,
        Name = 1,
        /// <summary>The SQL of procedures, views, functions and triggers; check and default constraints; job steps.</summary>
        Definition = 2,
        /// <summary>Column names, and computed column definitions.</summary>
        Column = 4,
        All = 7,
    }

    public enum ObjectKind
    {
        Table,
        View,
        Procedure,
        Function,
        Trigger,
        Constraint,
        Synonym,
        Sequence,
        Type,
        Job,
        Other,
    }

    /// <summary>A column a search found.</summary>
    public sealed class SearchColumn
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        /// <summary>The computed column's definition, or null.</summary>
        public string Computed { get; set; }
    }

    /// <summary>One object a search found, with everything it matched on.</summary>
    public sealed class SearchHit
    {
        public string Database { get; set; } = "";
        /// <summary>Null for objects without one (database triggers, jobs).</summary>
        public string Schema { get; set; }
        public string Name { get; set; } = "";
        /// <summary>sys.objects type ("P", "U", "TR"...), "TT" for table types, "TY" for other types, "JOB" for jobs.</summary>
        public string Type { get; set; } = "";
        /// <summary>object_id; for types, minus the user_type_id; 0 for jobs.</summary>
        public int ObjectId { get; set; }
        /// <summary>A job's id.</summary>
        public string JobId { get; set; }
        /// <summary>A job's category_id (Object Explorer's path to a job needs it).</summary>
        public int JobCategoryId { get; set; }
        /// <summary>The table a trigger or constraint belongs to.</summary>
        public string ParentSchema { get; set; }
        public string ParentName { get; set; }

        public SearchMatch Matches { get; set; }
        /// <summary>The SQL that was searched (a module's definition, a constraint's, a job's steps), or null.</summary>
        public string Definition { get; set; }
        /// <summary>Matches in <see cref="Definition"/>.</summary>
        public int DefinitionMatches { get; set; }
        public List<SearchColumn> Columns { get; } = new List<SearchColumn>();

        /// <summary>One line to show for it: where it matched first, or what it belongs to.</summary>
        public string Snippet { get; set; } = "";
        /// <summary>The matches in <see cref="Snippet"/>: (start, length).</summary>
        public List<KeyValuePair<int, int>> SnippetMarks { get; } = new List<KeyValuePair<int, int>>();
        /// <summary>0 for the exact name, 1 a name match, 2 a column, 3 the definition only.</summary>
        public int Rank { get; set; }

        public ObjectKind Kind => ObjectSearch.KindOf(Type);
        public string TypeName => ObjectSearch.TypeName(Type);
        /// <summary>"dbo.Orders", "TrackChanges" (a database trigger), "Nightly load" (a job).</summary>
        public string DisplayName => string.IsNullOrEmpty(Schema) ? Name : Schema + "." + Name;
        /// <summary>"[dbo].[Orders]".</summary>
        public string QuotedName => string.IsNullOrEmpty(Schema) ? Identifiers.Quote(Name) : Identifiers.Quote(Schema) + "." + Identifiers.Quote(Name);
        public string ParentDisplayName => string.IsNullOrEmpty(ParentName) ? null : string.IsNullOrEmpty(ParentSchema) ? ParentName : ParentSchema + "." + ParentName;

        /// <summary>"Name, 3 in the definition, 2 columns".</summary>
        public string MatchSummary
        {
            get
            {
                var parts = new List<string>();
                if ((Matches & SearchMatch.Name) != 0) parts.Add("Name");
                if ((Matches & SearchMatch.Column) != 0) parts.Add(Columns.Count == 1 ? "Column" : Columns.Count + " columns");
                if ((Matches & SearchMatch.Definition) != 0)
                    parts.Add(Kind == ObjectKind.Job ? (DefinitionMatches == 1 ? "Step" : DefinitionMatches + " in steps")
                        : DefinitionMatches == 1 ? "Definition" : DefinitionMatches + " in definition");
                return string.Join(", ", parts);
            }
        }

        /// <summary>Tells objects apart across databases.</summary>
        public string Key => Database + "|" + Type + "|" + (JobId ?? (ObjectId != 0 ? ObjectId.ToString() : Schema + "." + Name));
    }

    /// <summary>What one database (or the server's jobs) gave.</summary>
    public sealed class DatabaseSearchResult
    {
        public List<SearchHit> Hits { get; set; } = new List<SearchHit>();
        /// <summary>The server stopped at <see cref="ObjectSearch.MaxRows"/> candidates: there may be more.</summary>
        public bool Capped { get; set; }
    }

    /// <summary>A row of <see cref="ObjectSearch.DatabaseSql"/>.</summary>
    public sealed class SearchRow
    {
        /// <summary>N (name), T (definition) or C (column).</summary>
        public char Match { get; set; }
        public int ObjectId { get; set; }
        public string Schema { get; set; }
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string ParentSchema { get; set; }
        public string ParentName { get; set; }
        public string Column { get; set; }
        public string ColumnType { get; set; }
        /// <summary>The definition (T) or computed column definition (C).</summary>
        public string Text { get; set; }
    }

    /// <summary>A row of <see cref="ObjectSearch.JobsSql"/>: one step of a job (a job without steps has one row).</summary>
    public sealed class JobStepRow
    {
        public string JobId { get; set; } = "";
        public string Job { get; set; } = "";
        public int Step { get; set; }
        public string StepName { get; set; }
        public string Subsystem { get; set; }
        public string Database { get; set; }
        public string Command { get; set; }
        public int CategoryId { get; set; }
    }

    /// <summary>
    /// Finds objects in a database by name, definition and columns: SQL Server narrows them down with LIKE (the
    /// catalog, a case-insensitive collation, at most <see cref="MaxRows"/> rows), then <see cref="SearchPattern"/>
    /// keeps the real matches (whole words, case) and finds them in the text. One <see cref="SearchHit"/> per object.
    /// </summary>
    public static class ObjectSearch
    {
        public const int MaxRows = 3000;

        /// <summary>Case- and width-insensitive, accent-sensitive: what the LIKE narrowing compares with.</summary>
        private const string Collation = "Latin1_General_100_CI_AS";

        private static readonly string[] TableTypes = { "U" };
        private static readonly string[] ViewTypes = { "V" };
        private static readonly string[] ProcedureTypes = { "P", "PC", "X", "RF" };
        private static readonly string[] FunctionTypes = { "FN", "IF", "TF", "FS", "FT", "AF" };
        private static readonly string[] TriggerTypes = { "TR", "TA" };
        private static readonly string[] ConstraintTypes = { "PK", "UQ", "F", "C", "D", "EC" };
        private static readonly string[] OtherTypes = { "SN", "SO", "R", "SQ" };

        public static ObjectKind KindOf(string type)
        {
            switch ((type ?? "").Trim().ToUpperInvariant())
            {
                case "U": return ObjectKind.Table;
                case "V": return ObjectKind.View;
                case "P": case "PC": case "X": case "RF": return ObjectKind.Procedure;
                case "FN": case "IF": case "TF": case "FS": case "FT": case "AF": return ObjectKind.Function;
                case "TR": case "TA": return ObjectKind.Trigger;
                case "PK": case "UQ": case "F": case "C": case "D": case "EC": return ObjectKind.Constraint;
                case "SN": return ObjectKind.Synonym;
                case "SO": return ObjectKind.Sequence;
                case "TT": case "TY": return ObjectKind.Type;
                case "JOB": return ObjectKind.Job;
                default: return ObjectKind.Other;
            }
        }

        public static SearchKinds GroupOf(ObjectKind kind)
        {
            switch (kind)
            {
                case ObjectKind.Table: return SearchKinds.Tables;
                case ObjectKind.View: return SearchKinds.Views;
                case ObjectKind.Procedure: return SearchKinds.Procedures;
                case ObjectKind.Function: return SearchKinds.Functions;
                case ObjectKind.Trigger: return SearchKinds.Triggers;
                case ObjectKind.Constraint: return SearchKinds.Constraints;
                case ObjectKind.Job: return SearchKinds.Jobs;
                default: return SearchKinds.Other;
            }
        }

        public static string TypeName(string type)
        {
            switch ((type ?? "").Trim().ToUpperInvariant())
            {
                case "U": return "Table";
                case "V": return "View";
                case "P": return "Procedure";
                case "PC": return "CLR procedure";
                case "X": return "Extended procedure";
                case "RF": return "Replication procedure";
                case "FN": return "Scalar function";
                case "IF": return "Inline function";
                case "TF": return "Table function";
                case "FS": case "FT": return "CLR function";
                case "AF": return "Aggregate";
                case "TR": return "Trigger";
                case "TA": return "CLR trigger";
                case "PK": return "Primary key";
                case "UQ": return "Unique key";
                case "F": return "Foreign key";
                case "C": return "Check constraint";
                case "D": return "Default";
                case "EC": return "Edge constraint";
                case "SN": return "Synonym";
                case "SO": return "Sequence";
                case "TT": return "Table type";
                case "TY": return "Type";
                case "R": return "Rule";
                case "SQ": return "Queue";
                case "JOB": return "Agent job";
                default: return type ?? "";
            }
        }

        private static List<string> TypesFor(SearchKinds kinds)
        {
            var types = new List<string>();
            if ((kinds & SearchKinds.Tables) != 0) types.AddRange(TableTypes);
            if ((kinds & SearchKinds.Views) != 0) types.AddRange(ViewTypes);
            if ((kinds & SearchKinds.Procedures) != 0) types.AddRange(ProcedureTypes);
            if ((kinds & SearchKinds.Functions) != 0) types.AddRange(FunctionTypes);
            if ((kinds & SearchKinds.Triggers) != 0) types.AddRange(TriggerTypes);
            if ((kinds & SearchKinds.Constraints) != 0) types.AddRange(ConstraintTypes);
            if ((kinds & SearchKinds.Other) != 0) types.AddRange(OtherTypes);
            return types;
        }

        private static string InList(IEnumerable<string> types) => "(" + string.Join(", ", types.Select(t => "'" + t + "'")) + ")";

        private static string Like(string column) => column + " collate " + Collation + " like @p";

        /// <summary>
        /// The query for one database (parameters @p, the LIKE pattern, and @max), or null when the options leave
        /// nothing to search there. Columns: m, object_id, schema_name, name, type, parent_schema, parent_name,
        /// column_name, column_type, max_length, precision, scale, text.
        /// </summary>
        public static string DatabaseSql(SearchKinds kinds, SearchMatch on)
        {
            var parts = new List<string>();
            const string Parent = " left join sys.objects p on p.object_id = o.parent_object_id left join sys.schemas ps on ps.schema_id = p.schema_id";
            var types = TypesFor(kinds);
            bool triggers = (kinds & SearchKinds.Triggers) != 0;
            bool other = (kinds & SearchKinds.Other) != 0;

            if ((on & SearchMatch.Name) != 0)
            {
                if (types.Count > 0)
                    parts.Add("select 'N', o.object_id, s.name, o.name, o.type, ps.name, p.name, null, null, null, null, null, null" +
                        " from sys.objects o join sys.schemas s on s.schema_id = o.schema_id" + Parent +
                        " where o.is_ms_shipped = 0 and o.type in " + InList(types) + " and " + Like("o.name"));
                if (triggers)
                    parts.Add("select 'N', t.object_id, null, t.name, 'TR', null, null, null, null, null, null, null, null" +
                        " from sys.triggers t where t.parent_class = 0 and " + Like("t.name"));
                if (other)
                {
                    parts.Add("select 'N', tt.type_table_object_id, s.name, tt.name, 'TT', null, null, null, null, null, null, null, null" +
                        " from sys.table_types tt join sys.schemas s on s.schema_id = tt.schema_id where " + Like("tt.name"));
                    parts.Add("select 'N', -t.user_type_id, s.name, t.name, 'TY', null, null, null, null, null, null, null, null" +
                        " from sys.types t join sys.schemas s on s.schema_id = t.schema_id where t.is_user_defined = 1 and t.is_table_type = 0 and " + Like("t.name"));
                }
            }

            if ((on & SearchMatch.Definition) != 0)
            {
                if (types.Count > 0)
                    parts.Add("select 'T', o.object_id, s.name, o.name, o.type, ps.name, p.name, null, null, null, null, null, m.definition" +
                        " from sys.sql_modules m join sys.objects o on o.object_id = m.object_id join sys.schemas s on s.schema_id = o.schema_id" + Parent +
                        " where o.is_ms_shipped = 0 and o.type in " + InList(types) + " and " + Like("m.definition"));
                if (triggers)
                    parts.Add("select 'T', t.object_id, null, t.name, 'TR', null, null, null, null, null, null, null, m.definition" +
                        " from sys.sql_modules m join sys.triggers t on t.object_id = m.object_id where t.parent_class = 0 and " + Like("m.definition"));
                if ((kinds & SearchKinds.Constraints) != 0)
                {
                    foreach (var table in new[] { "sys.check_constraints", "sys.default_constraints" })
                        parts.Add("select 'T', o.object_id, s.name, o.name, o.type, ps.name, p.name, null, null, null, null, null, o.definition" +
                            " from " + table + " o join sys.schemas s on s.schema_id = o.schema_id" + Parent +
                            " where o.is_ms_shipped = 0 and " + Like("o.definition"));
                }
            }

            if ((on & SearchMatch.Column) != 0)
            {
                var owners = new List<string>();
                if ((kinds & SearchKinds.Tables) != 0) owners.Add("U");
                if ((kinds & SearchKinds.Views) != 0) owners.Add("V");
                if ((kinds & SearchKinds.Functions) != 0) owners.AddRange(new[] { "IF", "TF", "FT" });
                if (owners.Count > 0)
                    parts.Add("select 'C', o.object_id, s.name, o.name, o.type, null, null, c.name, type_name(c.user_type_id), c.max_length, c.precision, c.scale, cc.definition" +
                        " from sys.columns c join sys.objects o on o.object_id = c.object_id join sys.schemas s on s.schema_id = o.schema_id" +
                        " left join sys.computed_columns cc on cc.object_id = c.object_id and cc.column_id = c.column_id" +
                        " where o.is_ms_shipped = 0 and o.type in " + InList(owners) + " and (" + Like("c.name") + " or " + Like("cc.definition") + ")");
                if (other)
                    parts.Add("select 'C', tt.type_table_object_id, s.name, tt.name, 'TT', null, null, c.name, type_name(c.user_type_id), c.max_length, c.precision, c.scale, null" +
                        " from sys.table_types tt join sys.schemas s on s.schema_id = tt.schema_id join sys.columns c on c.object_id = tt.type_table_object_id" +
                        " where " + Like("c.name"));
            }

            if (parts.Count == 0) return null;
            // A first branch that returns nothing gives every column its type.
            const string Typed = "select cast('' as char(1)) as m, cast(0 as int) as object_id, cast(null as sysname) as schema_name, cast(null as sysname) as name," +
                " cast(null as varchar(3)) as type, cast(null as sysname) as parent_schema, cast(null as sysname) as parent_name, cast(null as sysname) as column_name," +
                " cast(null as sysname) as column_type, cast(null as smallint) as max_length, cast(null as tinyint) as precision, cast(null as tinyint) as scale," +
                " cast(null as nvarchar(max)) as text where 1 = 0";
            return "select top (@max) * from (\n" + Typed + "\nunion all " + string.Join("\nunion all ", parts) + "\n) x";
        }

        /// <summary>Jobs (in msdb) whose name, a step's name or a step's command is like @p: every step of each, in order.</summary>
        public static string JobsSql =>
            "select cast(j.job_id as nvarchar(36)), j.name, s.step_id, s.step_name, s.subsystem, s.database_name, s.command, j.category_id" +
            " from msdb.dbo.sysjobs j left join msdb.dbo.sysjobsteps s on s.job_id = j.job_id" +
            " where " + Like("j.name") +
            " or exists (select 1 from msdb.dbo.sysjobsteps x where x.job_id = j.job_id and (" + Like("x.step_name") + " or " + Like("x.command") + "))" +
            " order by j.name, j.job_id, s.step_id";

        /// <summary>Databases the login can use: name and whether it is a system database (master, model, msdb, tempdb).</summary>
        public const string DatabasesSql =
            "select name, cast(case when database_id <= 4 then 1 else 0 end as bit) from sys.databases where state = 0 and has_dbaccess(name) = 1 order by name";

        // ---------------------------------------------------------------- running

        /// <summary>Searches one database (the connection's). Never returns more than <see cref="MaxRows"/> candidates' worth.</summary>
        public static async Task<DatabaseSearchResult> SearchDatabaseAsync(DbConnection connection, string database, SearchOptions options, SearchPattern pattern,
            CancellationToken cancel, int timeoutSeconds = 60)
        {
            string sql = DatabaseSql(options.Kinds, options.MatchOn);
            if (sql == null || !pattern.IsValid) return new DatabaseSearchResult();
            var rows = new List<SearchRow>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.CommandTimeout = timeoutSeconds;
                Add(cmd, "@p", DbType.String, pattern.Like, 4000);
                Add(cmd, "@max", DbType.Int32, MaxRows, 0);
                using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(cancel).ConfigureAwait(false))
                    {
                        string type = Str(r, 4)?.Trim() ?? "";
                        rows.Add(new SearchRow
                        {
                            Match = (Str(r, 0) ?? "N")[0],
                            ObjectId = r.IsDBNull(1) ? 0 : Convert.ToInt32(r.GetValue(1)),
                            Schema = Str(r, 2),
                            Name = Str(r, 3) ?? "",
                            Type = type,
                            ParentSchema = Str(r, 5),
                            ParentName = Str(r, 6),
                            Column = Str(r, 7),
                            ColumnType = r.IsDBNull(8) ? null : MetadataLoader.FormatType(Str(r, 8), ToInt(r, 9), ToInt(r, 10), ToInt(r, 11)),
                            Text = Str(r, 12),
                        });
                    }
                }
            }
            return new DatabaseSearchResult { Hits = Refine(database, rows, pattern), Capped = rows.Count >= MaxRows };
        }

        /// <summary>Searches the server's Agent jobs (run in any database: it reads msdb).</summary>
        public static async Task<List<SearchHit>> SearchJobsAsync(DbConnection connection, SearchOptions options, SearchPattern pattern,
            CancellationToken cancel, int timeoutSeconds = 30)
        {
            var rows = new List<JobStepRow>();
            if (!pattern.IsValid || (options.Kinds & SearchKinds.Jobs) == 0 || (options.MatchOn & (SearchMatch.Name | SearchMatch.Definition)) == 0) return new List<SearchHit>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = JobsSql;
                cmd.CommandTimeout = timeoutSeconds;
                Add(cmd, "@p", DbType.String, pattern.Like, 4000);
                using (var r = await cmd.ExecuteReaderAsync(cancel).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(cancel).ConfigureAwait(false))
                    {
                        rows.Add(new JobStepRow
                        {
                            JobId = Str(r, 0) ?? "",
                            Job = Str(r, 1) ?? "",
                            Step = ToInt(r, 2),
                            StepName = Str(r, 3),
                            Subsystem = Str(r, 4),
                            Database = Str(r, 5),
                            Command = Str(r, 6),
                            CategoryId = ToInt(r, 7),
                        });
                    }
                }
            }
            return RefineJobs(rows, pattern, options.MatchOn);
        }

        public static List<(string Name, bool System)> LoadDatabases(DbConnection connection)
        {
            var list = new List<(string, bool)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = DatabasesSql;
                cmd.CommandTimeout = 15;
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) list.Add((r.GetString(0), !r.IsDBNull(1) && r.GetBoolean(1)));
            }
            return list;
        }

        private static void Add(DbCommand cmd, string name, DbType type, object value, int size)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.DbType = type;
            if (size > 0) p.Size = size;
            p.Value = value;
            cmd.Parameters.Add(p);
        }

        private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i));

        private static int ToInt(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));

        // ---------------------------------------------------------------- what matched

        /// <summary>The candidates the server found, as hits: only the real matches, one per object.</summary>
        public static List<SearchHit> Refine(string database, IEnumerable<SearchRow> rows, SearchPattern pattern)
        {
            var byKey = new Dictionary<string, SearchHit>(StringComparer.OrdinalIgnoreCase);
            var order = new List<SearchHit>();
            foreach (var row in rows)
            {
                var probe = new SearchHit { Database = database ?? "", Schema = row.Schema, Name = row.Name, Type = row.Type, ObjectId = row.ObjectId };
                if (!byKey.TryGetValue(probe.Key, out var hit))
                {
                    hit = probe;
                    hit.ParentSchema = row.ParentSchema;
                    hit.ParentName = row.ParentName;
                }
                if (hit.ParentName == null && row.ParentName != null)
                {
                    hit.ParentSchema = row.ParentSchema;
                    hit.ParentName = row.ParentName;
                }

                bool matched = false;
                switch (row.Match)
                {
                    case 'N':
                        if (pattern.IsMatch(row.Name))
                        {
                            hit.Matches |= SearchMatch.Name;
                            matched = true;
                        }
                        break;
                    case 'T':
                        int count = pattern.Matches(row.Text).Count;
                        if (count > 0)
                        {
                            hit.Matches |= SearchMatch.Definition;
                            hit.Definition = row.Text;
                            hit.DefinitionMatches = count;
                            matched = true;
                        }
                        break;
                    case 'C':
                        bool named = pattern.IsMatch(row.Column);
                        bool computed = !named && pattern.IsMatch(row.Text);
                        if (named || computed)
                        {
                            hit.Matches |= SearchMatch.Column;
                            if (!hit.Columns.Any(c => string.Equals(c.Name, row.Column, StringComparison.OrdinalIgnoreCase)))
                                hit.Columns.Add(new SearchColumn { Name = row.Column ?? "", Type = row.ColumnType ?? "", Computed = row.Text });
                            matched = true;
                        }
                        break;
                }
                if (matched && !byKey.ContainsKey(hit.Key))
                {
                    byKey[hit.Key] = hit;
                    order.Add(hit);
                }
            }
            foreach (var hit in order) Describe(hit, pattern);
            return order;
        }

        /// <summary>Job steps as hits: one per job, its steps as the definition.</summary>
        public static List<SearchHit> RefineJobs(IEnumerable<JobStepRow> rows, SearchPattern pattern, SearchMatch on = SearchMatch.All)
        {
            var hits = new List<SearchHit>();
            foreach (var job in rows.GroupBy(r => r.JobId, StringComparer.OrdinalIgnoreCase))
            {
                var first = job.First();
                var hit = new SearchHit { Database = "msdb", Name = first.Job, Type = "JOB", JobId = first.JobId, JobCategoryId = first.CategoryId, Definition = JobText(job) };
                if ((on & SearchMatch.Name) != 0 && pattern.IsMatch(first.Job)) hit.Matches |= SearchMatch.Name;
                if ((on & SearchMatch.Definition) != 0)
                {
                    hit.DefinitionMatches = job.Sum(s => pattern.Matches(s.Command).Count + pattern.Matches(s.StepName).Count);
                    if (hit.DefinitionMatches > 0) hit.Matches |= SearchMatch.Definition;
                }
                if (hit.Matches == SearchMatch.None) continue;
                Describe(hit, pattern);
                hits.Add(hit);
            }
            return hits;
        }

        /// <summary>A job's steps as one script: "-- Step 1: Load (TSQL, database Shop)" and the command, for each.</summary>
        public static string JobText(IEnumerable<JobStepRow> steps)
        {
            var sb = new StringBuilder();
            foreach (var s in steps.Where(s => s.Step > 0).OrderBy(s => s.Step))
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append("-- Step ").Append(s.Step).Append(": ").Append(s.StepName ?? "");
                var where = new List<string>();
                if (!string.IsNullOrEmpty(s.Subsystem)) where.Add(s.Subsystem);
                if (!string.IsNullOrEmpty(s.Database)) where.Add("database " + s.Database);
                if (where.Count > 0) sb.Append(" (").Append(string.Join(", ", where)).Append(')');
                sb.Append('\n').Append((s.Command ?? "").Replace("\r\n", "\n").TrimEnd());
            }
            return sb.ToString();
        }

        /// <summary>Fills in the snippet and rank.</summary>
        private static void Describe(SearchHit hit, SearchPattern pattern)
        {
            bool name = (hit.Matches & SearchMatch.Name) != 0;
            hit.Rank = name ? (pattern.IsLiteral && string.Equals(hit.Name, pattern.Text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                : (hit.Matches & SearchMatch.Column) != 0 ? 2 : 3;
            hit.SnippetMarks.Clear();
            if ((hit.Matches & SearchMatch.Definition) != 0)
            {
                var first = FirstTelling(hit, pattern.Matches(hit.Definition, 200));
                if (first.HasValue)
                {
                    hit.Snippet = Snippet(hit.Definition, first.Value.Key, first.Value.Value, out _);
                    foreach (var m in pattern.Matches(hit.Snippet, 20)) hit.SnippetMarks.Add(m);
                    return;
                }
            }
            if ((hit.Matches & SearchMatch.Column) != 0)
            {
                hit.Snippet = string.Join(", ", hit.Columns.Select(c => c.Name + " " + c.Type + (c.Computed != null ? " = " + OneLine(c.Computed) : "")));
                foreach (var m in pattern.Matches(hit.Snippet, 20)) hit.SnippetMarks.Add(m);
                return;
            }
            hit.Snippet = hit.ParentDisplayName != null ? "on " + hit.ParentDisplayName : "";
        }

        /// <summary>The first match that is not just the object's own name ("create view dbo.OrderTotals"), else the first.</summary>
        private static KeyValuePair<int, int>? FirstTelling(SearchHit hit, List<KeyValuePair<int, int>> matches)
        {
            if (matches.Count == 0) return null;
            string text = hit.Definition;
            foreach (var m in matches)
            {
                bool own = false;
                for (int at = text.IndexOf(hit.Name, Math.Max(0, m.Key - hit.Name.Length), StringComparison.OrdinalIgnoreCase);
                     at >= 0 && at <= m.Key && !own;
                     at = at + 1 < text.Length ? text.IndexOf(hit.Name, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
                    own = m.Key + m.Value <= at + hit.Name.Length;
                if (!own) return m;
            }
            return matches[0];
        }

        /// <summary>
        /// The line around a match, trimmed, at most about <paramref name="width"/> characters (cut with "..." around
        /// the match); <paramref name="matchAt"/> is where the match starts in it.
        /// </summary>
        public static string Snippet(string text, int start, int length, out int matchAt, int width = 160)
        {
            matchAt = 0;
            if (string.IsNullOrEmpty(text)) return "";
            start = Math.Max(0, Math.Min(start, text.Length));
            int lineStart = start;
            while (lineStart > 0 && text[lineStart - 1] != '\n' && text[lineStart - 1] != '\r') lineStart--;
            int lineEnd = start;
            while (lineEnd < text.Length && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++;
            while (lineStart < start && char.IsWhiteSpace(text[lineStart])) lineStart++;
            while (lineEnd > start + length && char.IsWhiteSpace(text[lineEnd - 1])) lineEnd--;

            // The match near the start (a list column shows the first few dozen characters), at a word if one is near.
            const int lead = 40;
            string prefix = "", suffix = "";
            if (start - lineStart > lead)
            {
                int from = start - lead;
                int space = text.IndexOf(' ', from, lead - 10);
                lineStart = space >= 0 ? space + 1 : from;
                prefix = "...";
            }
            if (lineEnd - lineStart > width)
            {
                lineEnd = Math.Max(start + length, lineStart + width);
                suffix = "...";
            }
            matchAt = prefix.Length + start - lineStart;
            return prefix + text.Substring(lineStart, lineEnd - lineStart).Replace('\t', ' ') + suffix;
        }

        private static string OneLine(string s) => string.Join(" ", (s ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

        /// <summary>The usual order: exact names, then names, columns and definitions; then by kind and name.</summary>
        public static List<SearchHit> Sort(IEnumerable<SearchHit> hits) =>
            hits.OrderBy(h => h.Rank)
                .ThenBy(h => h.Kind)
                .ThenBy(h => h.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h.Database, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }
}
