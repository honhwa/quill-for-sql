using System;
using System.Collections.Generic;
using System.Linq;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Join guesses from names and types, for tables no foreign key relates.
    ///
    /// A column refers to a table when its name is the table's name plus an ending that points at a row: Id, Guid,
    /// Uid, Key, No, Number or Code (OrderId, order_id, Order_Guid, OrderNo), the table's name taken whole, without
    /// a tbl prefix, singular (Orders, Categories), or as its last _ part (LineItemId for Order_LineItem). With
    /// <c>allowPrefix</c> a word may come first (FromShipmentId, ParentOrderId).
    ///
    /// The column it points at is chosen by type among: the table's key (its one primary-key column, else a column
    /// named Id), a column with the same name, a column with the same ending named after its own table
    /// (Order.OrderGuid for Order_Guid), a column named just like the ending (Guid), and any column named after its
    /// own table (Order.OrderId, a uniqueidentifier, for Order_Guid). A column of another kind of type never matches
    /// (a uniqueidentifier never points at a bigint key); an exact type beats a merely compatible one (int, bigint).
    /// </summary>
    internal static class JoinNaming
    {
        private static readonly string[] Prefixes = { "tbl", "tb", "t_" };

        /// <summary>Endings of a column that points at a row of another table.</summary>
        private static readonly string[] Endings = { "id", "guid", "uid", "uuid", "key", "no", "num", "number", "code" };

        public struct Reference
        {
            public bool Found;
            /// <summary>A word comes before the table's name (FromShipmentId).</summary>
            public bool Prefixed;
            /// <summary>The normalized ending: "id", "guid", ...</summary>
            public string Ending;
        }

        public struct Target
        {
            public string Column;
            /// <summary>Lower is better: 0 the key with the same type, then same name, then other candidates; +4 when the type only fits.</summary>
            public int Rank;
        }

        /// <summary>Whether <paramref name="column"/> reads as a reference to <paramref name="table"/>, and how.</summary>
        public static Reference Match(string column, string table, bool allowPrefix)
        {
            string c = Norm(column);
            var forms = Forms(table);
            if (forms.Count == 0) return default;
            foreach (var end in Endings)
            {
                if (c.Length <= end.Length || !c.EndsWith(end, StringComparison.Ordinal)) continue;
                if (forms.Contains(c.Substring(0, c.Length - end.Length))) return new Reference { Found = true, Ending = end };
            }
            if (!allowPrefix) return default;
            foreach (var end in Endings)
            {
                if (c.Length <= end.Length || !c.EndsWith(end, StringComparison.Ordinal)) continue;
                string rest = c.Substring(0, c.Length - end.Length);
                foreach (var f in forms)
                    if (rest.Length - f.Length >= 2 && rest.EndsWith(f, StringComparison.Ordinal) && WordStartsAt(column, rest.Length - f.Length))
                        return new Reference { Found = true, Prefixed = true, Ending = end };
            }
            return default;
        }

        /// <summary>
        /// Whether a word starts in <paramref name="raw"/> at the <paramref name="normalized"/>-th letter of its
        /// normalized form: after an underscore, or a capital after a small letter (To|Shipment, not Re|order).
        /// </summary>
        private static bool WordStartsAt(string raw, int normalized)
        {
            int seen = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch == '_' || ch == '[' || ch == ']' || ch == ' ' || ch == '"') continue;
                if (seen == normalized)
                {
                    if (i > 0 && raw[i - 1] == '_') return true;
                    return char.IsUpper(ch) && i > 0 && char.IsLower(raw[i - 1]);
                }
                seen++;
            }
            return false;
        }

        /// <summary>True when <paramref name="column"/> reads as a reference to <paramref name="table"/>: "OrderId" for Order.</summary>
        public static bool Refers(string column, string table) => Match(column, table, false).Found;

        /// <summary>
        /// The columns of <paramref name="table"/> that <paramref name="column"/> (a reference to it, ending in
        /// <paramref name="ending"/>) may point at, best first. See the class summary.
        /// </summary>
        public static List<Target> Targets(string table, IEnumerable<(string Name, string DataType, bool IsPrimaryKey)> columns, string column, string type, string ending)
        {
            var cols = columns.ToList();
            var found = new List<Target>();
            void Consider(string name, int rank)
            {
                if (string.IsNullOrEmpty(name)) return;
                var col = cols.FirstOrDefault(c => Eq(c.Name, name));
                if (col.Name == null || found.Any(f => Eq(f.Column, col.Name))) return;
                if (!Compatible(col.DataType, type)) return;
                found.Add(new Target { Column = col.Name, Rank = rank + (SameType(col.DataType, type) ? 0 : 4) });
            }

            Consider(KeyOf(table, cols.Select(c => (c.Name, c.IsPrimaryKey))), 0);
            Consider(column, 1);
            foreach (var c in cols)
            {
                var m = Match(c.Name, table, false);
                if (m.Found && m.Ending == ending) Consider(c.Name, 2);
            }
            Consider(cols.FirstOrDefault(c => Norm(c.Name) == ending).Name, 2);
            foreach (var c in cols)
                if (Match(c.Name, table, false).Found) Consider(c.Name, 3);
            return found.OrderBy(f => f.Rank).ToList();
        }

        /// <summary>The table's key: its one primary-key column, else a column named Id, else one named after the table plus Id.</summary>
        public static string KeyOf(string table, IEnumerable<(string Name, bool IsPrimaryKey)> columns)
        {
            var list = columns.ToList();
            var pk = list.Where(c => c.IsPrimaryKey).ToList();
            if (pk.Count == 1) return pk[0].Name;
            if (pk.Count > 1) return null; // a composite key is not what a single reference column points at
            var id = list.FirstOrDefault(c => string.Equals(c.Name, "id", StringComparison.OrdinalIgnoreCase));
            if (id.Name != null) return id.Name;
            return list.FirstOrDefault(c => Norm(c.Name).EndsWith("id", StringComparison.Ordinal) && Refers(c.Name, table)).Name;
        }

        /// <summary>A shared column name that says nothing about a relationship (two surrogate keys both called Id).</summary>
        public static bool IsGeneric(string column) => Norm(column) == "id";

        /// <summary>False when both types are known and of different kinds (a number and a string, say).</summary>
        public static bool Compatible(string a, string b)
        {
            string ka = Kind(a), kb = Kind(b);
            return ka == null || kb == null || ka == kb;
        }

        /// <summary>The same base type (bigint and bigint; varchar(20) and varchar(50)).</summary>
        public static bool SameType(string a, string b)
        {
            string ba = BaseType(a), bb = BaseType(b);
            return ba.Length > 0 && ba == bb;
        }

        private static string BaseType(string type)
        {
            string t = (type ?? "").Trim().ToLowerInvariant();
            int paren = t.IndexOf('(');
            return paren > 0 ? t.Substring(0, paren).Trim() : t;
        }

        private static string Kind(string type)
        {
            switch (BaseType(type))
            {
                case "int": case "bigint": case "smallint": case "tinyint": case "decimal": case "numeric":
                    return "number";
                case "char": case "varchar": case "nchar": case "nvarchar":
                    return "string";
                case "uniqueidentifier":
                    return "guid";
                case "date": case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset":
                    return "date";
                case "bit":
                    return "bit";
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

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string Norm(string s) =>
            new string((s ?? "").Where(ch => ch != '_' && ch != '[' && ch != ']' && ch != ' ' && ch != '"').ToArray()).ToLowerInvariant();
    }
}
