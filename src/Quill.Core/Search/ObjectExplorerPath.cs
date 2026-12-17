using System.Collections.Generic;

namespace Quill.Core.Search
{
    /// <summary>
    /// Where a search result is in SSMS's Object Explorer, as the URNs its nodes carry
    /// (Server[@Name='x']/Database[@Name='y']/Table[@Name='z' and @Schema='dbo']).
    /// </summary>
    public static class ObjectExplorerPath
    {
        /// <summary>
        /// The URNs to try for <paramref name="hit"/> under the server node <paramref name="serverUrn"/>, the object's
        /// own first, then what holds it (a key's table, then the database; a job's SQL Server Agent). A default
        /// constraint (under its column, which the search does not know) starts at its table.
        /// </summary>
        public static List<string> For(SearchHit hit, string serverUrn)
        {
            var urns = new List<string>();
            if (hit == null || string.IsNullOrEmpty(serverUrn)) return urns;
            if (hit.Kind == ObjectKind.Job)
            {
                string agent = serverUrn + "/JobServer";
                urns.Add(agent + "/Job[@Name=" + Quote(hit.Name) + " and @CategoryID=" + Quote(hit.JobCategoryId.ToString(System.Globalization.CultureInfo.InvariantCulture)) + "]");
                urns.Add(agent);
                return urns;
            }

            string database = serverUrn + "/Database[@Name=" + Quote(hit.Database) + "]";
            string type = (hit.Type ?? "").Trim().ToUpperInvariant();
            string own = Named(hit.Schema, hit.Name);
            switch (type)
            {
                case "U": urns.Add(database + "/Table" + own); break;
                case "V": urns.Add(database + "/View" + own); break;
                case "P":
                case "PC":
                    urns.Add(database + "/StoredProcedure" + own); break;
                case "FN":
                case "IF":
                case "TF":
                case "FS":
                case "FT":
                    urns.Add(database + "/UserDefinedFunction" + own); break;
                case "SN": urns.Add(database + "/Synonym" + own); break;
                case "SO": urns.Add(database + "/Sequence" + own); break;
                case "TT": urns.Add(database + "/UserDefinedTableType" + own); break;
                case "TY": urns.Add(database + "/UserDefinedDataType" + own); break;
                case "R": urns.Add(database + "/Rule" + own); break;
                case "TR":
                    if (string.IsNullOrEmpty(hit.ParentName))
                        urns.Add(database + "/DatabaseDdlTrigger[@Name=" + Quote(hit.Name) + "]");
                    else
                    {
                        // A table's trigger, or a view's INSTEAD OF trigger: the search does not say which.
                        string parent = Named(hit.ParentSchema, hit.ParentName);
                        urns.Add(database + "/Table" + parent + "/Trigger[@Name=" + Quote(hit.Name) + "]");
                        urns.Add(database + "/View" + parent + "/Trigger[@Name=" + Quote(hit.Name) + "]");
                    }
                    break;
                case "C":
                case "F":
                case "PK":
                case "UQ":
                case "D":
                    if (!string.IsNullOrEmpty(hit.ParentName))
                    {
                        string table = database + "/Table" + Named(hit.ParentSchema, hit.ParentName);
                        string child = type == "C" ? "Check" : type == "F" ? "ForeignKey" : type == "D" ? null : "Index";
                        if (child != null) urns.Add(table + "/" + child + "[@Name=" + Quote(hit.Name) + "]");
                        urns.Add(table);
                    }
                    break;
            }
            urns.Add(database);
            return urns;
        }

        private static string Named(string schema, string name) =>
            "[@Name=" + Quote(name) + " and @Schema=" + Quote(string.IsNullOrEmpty(schema) ? "dbo" : schema) + "]";

        /// <summary>A URN string literal: single quotes, doubled inside.</summary>
        public static string Quote(string value) => "'" + (value ?? "").Replace("'", "''") + "'";
    }
}
