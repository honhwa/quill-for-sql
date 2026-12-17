using System;
using System.Collections.Generic;
using System.Globalization;

namespace Quill.Core.Search
{
    /// <summary>
    /// One node on the way down Object Explorer's tree to an object: a folder (Tables, Programmability...) or
    /// the object itself.
    /// </summary>
    public sealed class ObjectExplorerStep
    {
        public ObjectExplorerStep(string label, string urn, bool isObject, bool optional, params string[] names)
        {
            Label = label;
            Urn = urn;
            IsObject = isObject;
            Optional = optional;
            Names = names ?? new string[0];
        }

        /// <summary>What to call it when the walk stops there: "Tables", "dbo.Orders".</summary>
        public string Label { get; }

        /// <summary>
        /// The node's URN when it has one of its own, as in Server[@Name='x']/Database[@Name='y']/Table[...]. A
        /// folder has none (its nodes carry their parent's URN).
        /// </summary>
        public string Urn { get; }

        public bool IsObject { get; }

        /// <summary>
        /// A node that is only there in some layouts (a schema's node when Object Explorer groups objects by
        /// schema): passed over when its parent has no such child.
        /// </summary>
        public bool Optional { get; }

        /// <summary>
        /// The node's invariant names (Object Explorer's UniqueName, as in UserTables) and English text (Tables;
        /// for an object its name as the tree shows it).
        /// </summary>
        public IReadOnlyList<string> Names { get; }

        /// <summary>
        /// How well a tree node is this step: 3 by URN, 2 by invariant name, 1 by its text (which may end with a
        /// note, as in "dbo.Orders (System-Versioned)" or "Tables (filtered)"), 0 not at all.
        /// </summary>
        public int Match(string urn, string invariantName, string text)
        {
            if (Urn != null && string.Equals(urn, Urn, StringComparison.OrdinalIgnoreCase)) return 3;
            foreach (var name in Names)
                if (string.Equals(invariantName, name, StringComparison.OrdinalIgnoreCase)) return 2;
            if (text == null) return 0;
            foreach (var name in Names)
            {
                if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase)) return 1;
                if (text.StartsWith(name + " (", StringComparison.OrdinalIgnoreCase)) return 1;
            }
            return 0;
        }

        public override string ToString() => Label;
    }

    /// <summary>
    /// Where a search result is in SSMS's Object Explorer: the folders to open below its database's node (a
    /// job: below the server's) and the object's node, as Object Explorer names them.
    /// </summary>
    public static class ObjectExplorerPath
    {
        private static ObjectExplorerStep Folder(string text, params string[] invariant)
        {
            var names = new List<string>(invariant) { text };
            return new ObjectExplorerStep(text, null, false, false, names.ToArray());
        }

        private static ObjectExplorerStep Tables => Folder("Tables", "UserTables");
        private static ObjectExplorerStep Views => Folder("Views");
        private static ObjectExplorerStep Programmability => Folder("Programmability", "UserProgrammability");
        private static ObjectExplorerStep Procedures => Folder("Stored Procedures", "StoredProcedures");
        private static ObjectExplorerStep Functions => Folder("Functions", "UsrDbFunctions");
        private static ObjectExplorerStep TableFunctions => Folder("Table-valued Functions", "Table-valuedFunctions");
        private static ObjectExplorerStep ScalarFunctions => Folder("Scalar-valued Functions", "Scalar-valuedFunctions");
        private static ObjectExplorerStep Synonyms => Folder("Synonyms");
        private static ObjectExplorerStep Types => Folder("Types");
        private static ObjectExplorerStep TableTypes => Folder("User-Defined Table Types", "UserDefinedTableTypes");
        private static ObjectExplorerStep DataTypes => Folder("User-Defined Data Types", "UserDefinedDataTypes");
        private static ObjectExplorerStep Sequences => Folder("Sequences");
        private static ObjectExplorerStep Rules => Folder("Rules");
        private static ObjectExplorerStep DatabaseTriggers => Folder("Database Triggers", "DatabaseTriggers");
        private static ObjectExplorerStep Triggers => Folder("Triggers");
        private static ObjectExplorerStep Keys => Folder("Keys");
        private static ObjectExplorerStep Constraints => Folder("Constraints");
        private static ObjectExplorerStep Jobs => Folder("Jobs");

        /// <summary>
        /// The ways down to <paramref name="hit"/>, to try in order (a trigger: on a table, then on a view), each
        /// from the database's node (a job: the server's, <paramref name="serverUrn"/>). An empty way for a kind
        /// Object Explorer does not show on its own: the database is as near as it gets.
        /// </summary>
        public static List<ObjectExplorerStep[]> Paths(SearchHit hit, string serverUrn)
        {
            var paths = new List<ObjectExplorerStep[]>();
            if (hit == null || string.IsNullOrEmpty(serverUrn)) return paths;
            if (hit.Kind == ObjectKind.Job)
            {
                string agentUrn = serverUrn + "/JobServer";
                string category = hit.JobCategoryId.ToString(CultureInfo.InvariantCulture);
                paths.Add(new[]
                {
                    new ObjectExplorerStep("SQL Server Agent", agentUrn, false, false, "JobServer", "SQL Server Agent"),
                    Jobs,
                    new ObjectExplorerStep(hit.Name, agentUrn + "/Job[@Name=" + Quote(hit.Name) + " and @CategoryID=" + Quote(category) + "]", true, false, hit.Name),
                });
                return paths;
            }

            string database = serverUrn + "/Database[@Name=" + Quote(hit.Database) + "]";
            string type = (hit.Type ?? "").Trim().ToUpperInvariant();
            ObjectExplorerStep Own(string urnType) =>
                new ObjectExplorerStep(hit.DisplayName, database + "/" + urnType + Named(hit.Schema, hit.Name), true, false, Display(hit.Schema, hit.Name));
            ObjectExplorerStep Schema(string schema) =>
                new ObjectExplorerStep(SchemaOf(schema), database + "/Schema[@Name=" + Quote(SchemaOf(schema)) + "]", false, true, SchemaOf(schema));
            ObjectExplorerStep[] Path(params ObjectExplorerStep[] steps) => steps;

            switch (type)
            {
                case "U": paths.Add(Path(Schema(hit.Schema), Tables, Own("Table"))); break;
                case "V": paths.Add(Path(Schema(hit.Schema), Views, Own("View"))); break;
                case "P":
                case "PC":
                    paths.Add(Path(Schema(hit.Schema), Programmability, Procedures, Own("StoredProcedure"))); break;
                case "FN":
                case "FS":
                    paths.Add(Path(Schema(hit.Schema), Programmability, Functions, ScalarFunctions, Own("UserDefinedFunction"))); break;
                case "IF":
                case "TF":
                case "FT":
                    paths.Add(Path(Schema(hit.Schema), Programmability, Functions, TableFunctions, Own("UserDefinedFunction"))); break;
                case "SN": paths.Add(Path(Schema(hit.Schema), Synonyms, Own("Synonym"))); break;
                case "SO": paths.Add(Path(Schema(hit.Schema), Programmability, Sequences, Own("Sequence"))); break;
                case "TT": paths.Add(Path(Schema(hit.Schema), Programmability, Types, TableTypes, Own("UserDefinedTableType"))); break;
                case "TY": paths.Add(Path(Schema(hit.Schema), Programmability, Types, DataTypes, Own("UserDefinedDataType"))); break;
                case "R": paths.Add(Path(Schema(hit.Schema), Programmability, Rules, Own("Rule"))); break;
                case "TR":
                    if (string.IsNullOrEmpty(hit.ParentName))
                    {
                        paths.Add(Path(Programmability, DatabaseTriggers,
                            new ObjectExplorerStep(hit.Name, database + "/DatabaseDdlTrigger[@Name=" + Quote(hit.Name) + "]", true, false, hit.Name)));
                    }
                    else
                    {
                        // A table's trigger, or a view's INSTEAD OF trigger: the search does not say which.
                        foreach (var holder in new[] { ("Table", Tables), ("View", Views) })
                        {
                            string parentUrn = database + "/" + holder.Item1 + Named(hit.ParentSchema, hit.ParentName);
                            paths.Add(Path(Schema(hit.ParentSchema), holder.Item2, Parent(hit, parentUrn), Triggers,
                                new ObjectExplorerStep(hit.Name, parentUrn + "/Trigger[@Name=" + Quote(hit.Name) + "]", true, false, hit.Name)));
                        }
                    }
                    break;
                case "C":
                case "D":
                case "F":
                case "PK":
                case "UQ":
                    if (!string.IsNullOrEmpty(hit.ParentName))
                    {
                        string tableUrn = database + "/Table" + Named(hit.ParentSchema, hit.ParentName);
                        // A default's own node is under its column, which the search does not know: matched by name.
                        string urn = type == "C" ? tableUrn + "/Check[@Name=" + Quote(hit.Name) + "]"
                            : type == "F" ? tableUrn + "/ForeignKey[@Name=" + Quote(hit.Name) + "]"
                            : type == "D" ? null
                            : tableUrn + "/Index[@Name=" + Quote(hit.Name) + "]";
                        paths.Add(Path(Schema(hit.ParentSchema), Tables, Parent(hit, tableUrn), type == "C" || type == "D" ? Constraints : Keys,
                            new ObjectExplorerStep(hit.Name, urn, true, false, hit.Name)));
                    }
                    break;
            }
            if (paths.Count == 0) paths.Add(new ObjectExplorerStep[0]);
            return paths;
        }

        /// <summary>The table or view that holds a trigger, key or constraint.</summary>
        private static ObjectExplorerStep Parent(SearchHit hit, string urn) =>
            new ObjectExplorerStep(Display(hit.ParentSchema, hit.ParentName), urn, true, false, Display(hit.ParentSchema, hit.ParentName));

        private static string SchemaOf(string schema) => string.IsNullOrEmpty(schema) ? "dbo" : schema;

        /// <summary>The object as the tree shows it: dbo.Orders.</summary>
        private static string Display(string schema, string name) => SchemaOf(schema) + "." + name;

        private static string Named(string schema, string name) =>
            "[@Name=" + Quote(name) + " and @Schema=" + Quote(SchemaOf(schema)) + "]";

        /// <summary>A URN string literal: single quotes, doubled inside.</summary>
        public static string Quote(string value) => "'" + (value ?? "").Replace("'", "''") + "'";
    }
}
