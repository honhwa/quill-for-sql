using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Join guesses from names, for tables no foreign key relates: a column named after a table plus "Id"
    /// (OrderId, Order_Id, OrderID; for tables named Orders, tblOrder or Sales_Order too) refers to that table's
    /// key, which is its one primary-key column, else a column named Id, else one named after the table plus Id.
    /// </summary>
    internal static class JoinNaming
    {
        private static readonly string[] Prefixes = { "tbl", "tb", "t_" };

        /// <summary>True when <paramref name="column"/> reads as a reference to <paramref name="table"/>: "OrderId" for Order.</summary>
        public static bool Refers(string column, string table)
        {
            string c = Norm(column);
            if (c.Length <= 2 || !c.EndsWith("id", StringComparison.Ordinal)) return false;
            string stem = c.Substring(0, c.Length - 2);
            return Forms(table).Contains(stem);
        }

        /// <summary>The column a reference to the table points at: see the class summary. Null when there is none.</summary>
        public static string KeyOf(string table, IEnumerable<(string Name, bool IsPrimaryKey)> columns)
        {
            var list = columns.ToList();
            var pk = list.Where(c => c.IsPrimaryKey).ToList();
            if (pk.Count == 1) return pk[0].Name;
            if (pk.Count > 1) return null; // a composite key is not what a single "...Id" column points at
            var id = list.FirstOrDefault(c => string.Equals(c.Name, "id", StringComparison.OrdinalIgnoreCase));
            if (id.Name != null) return id.Name;
            return list.FirstOrDefault(c => Refers(c.Name, table)).Name;
        }

        /// <summary>A shared column name that says nothing about a relationship (two surrogate keys both called Id).</summary>
        public static bool IsGeneric(string column) => Norm(column) == "id";

        /// <summary>False when both types are known and of different kinds (a number and a string, say).</summary>
        public static bool Compatible(string a, string b)
        {
            string ka = Kind(a), kb = Kind(b);
            return ka == null || kb == null || ka == kb;
        }

        private static string Kind(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            string t = type.Trim().ToLowerInvariant();
            int paren = t.IndexOf('(');
            if (paren > 0) t = t.Substring(0, paren).Trim();
            switch (t)
            {
                case "int": case "bigint": case "smallint": case "tinyint": case "decimal": case "numeric":
                    return "number";
                case "char": case "varchar": case "nchar": case "nvarchar":
                    return "string";
                case "uniqueidentifier":
                    return "guid";
                default:
                    return null;
            }
        }

        /// <summary>The names a column may use for the table: whole, without a tbl prefix, singular, and its last _ part.</summary>
        private static HashSet<string> Forms(string table)
        {
            var forms = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(table)) return forms;
            string raw = table.Trim().Trim('[', ']');
            void Add(string s)
            {
                string n = Norm(s);
                if (n.Length < 2) return;
                forms.Add(n);
                forms.Add(Singular(n));
            }

            Add(raw);
            foreach (var p in Prefixes)
                if (raw.Length > p.Length + 1 && raw.StartsWith(p, StringComparison.OrdinalIgnoreCase) && (p.EndsWith("_") || char.IsUpper(raw[p.Length]) || raw[p.Length] == '_'))
                    Add(raw.Substring(p.Length));
            int us = raw.LastIndexOf('_');
            if (us > 0 && raw.Length - us - 1 >= 3) Add(raw.Substring(us + 1));
            return forms;
        }

        private static string Singular(string n)
        {
            if (n.EndsWith("ies", StringComparison.Ordinal) && n.Length > 4) return n.Substring(0, n.Length - 3) + "y";
            foreach (var end in new[] { "sses", "xes", "ches", "shes", "uses" })
                if (n.EndsWith(end, StringComparison.Ordinal) && n.Length > end.Length + 1) return n.Substring(0, n.Length - 2);
            if (n.EndsWith("s", StringComparison.Ordinal) && !n.EndsWith("ss", StringComparison.Ordinal) && n.Length > 3) return n.Substring(0, n.Length - 1);
            return n;
        }

        private static string Norm(string s) =>
            new string((s ?? "").Where(ch => ch != '_' && ch != '[' && ch != ']' && ch != ' ' && ch != '"').ToArray()).ToLowerInvariant();
    }
}
