using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Quill.Core.Completion
{
    /// <summary>
    /// Hand-written signatures of common T-SQL built-in functions and documented system procedures, for
    /// parameter info. Parameter specs: "name", "name type", "[name]" (optional), "[name...]" (optional, repeats),
    /// each optionally followed by ": documentation".
    /// </summary>
    internal static class BuiltinSignatures
    {
        /// <summary>How the arguments of a built-in are separated.</summary>
        internal enum ArgumentForm
        {
            Commas,
            /// <summary>CAST(expression AS data_type): the second argument starts after AS.</summary>
            AsType,
            /// <summary>TRIM([characters FROM] string).</summary>
            Trim,
        }

        private const string DatePart = "year, quarter, month, dayofyear, day, week, iso_week, weekday, hour, minute, second, millisecond, microsecond, nanosecond";
        private const string Over = " OVER ([PARTITION BY ...] ORDER BY ...)";

        private static readonly Dictionary<string, SignatureInfo> Functions = new Dictionary<string, SignatureInfo>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ArgumentForm> Forms = new Dictionary<string, ArgumentForm>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, SignatureInfo> Procedures = new Dictionary<string, SignatureInfo>(StringComparer.OrdinalIgnoreCase);

        static BuiltinSignatures()
        {
            // ------------------------------------------------------------ date and time
            F("DATEADD", null, "Adds number datepart intervals to date. Returns the type of date.",
                "datepart: " + DatePart, "number: intervals to add (negative subtracts)", "date: date, time or datetime expression");
            F("DATEDIFF", "int", "Number of datepart boundaries crossed between startdate and enddate.",
                "datepart: " + DatePart, "startdate", "enddate");
            F("DATEDIFF_BIG", "bigint", "Number of datepart boundaries crossed between startdate and enddate.",
                "datepart: " + DatePart, "startdate", "enddate");
            F("DATEPART", "int", "The datepart of date as a number.", "datepart: " + DatePart, "date");
            F("DATENAME", "nvarchar", "The datepart of date as text (month and weekday names).", "datepart: " + DatePart, "date");
            F("DATETRUNC", null, "Truncates date to the start of its datepart (SQL Server 2022).", "datepart: " + DatePart, "date");
            F("DATE_BUCKET", null, "Start of the datepart bucket of the given width that holds date (SQL Server 2022).",
                "datepart: " + DatePart, "number: bucket width", "date", "[origin]: default 1900-01-01");
            F("DAY", "int", "Day of the month.", "date");
            F("MONTH", "int", "Month number.", "date");
            F("YEAR", "int", "Year number.", "date");
            F("EOMONTH", "date", "Last day of the month of start_date.", "start_date", "[month_to_add]: months to add first");
            F("DATEFROMPARTS", "date", null, "year", "month", "day");
            F("DATETIMEFROMPARTS", "datetime", null, "year", "month", "day", "hour", "minute", "seconds", "milliseconds");
            F("DATETIME2FROMPARTS", "datetime2", null, "year", "month", "day", "hour", "minute", "seconds", "fractions", "precision");
            F("SMALLDATETIMEFROMPARTS", "smalldatetime", null, "year", "month", "day", "hour", "minute");
            F("TIMEFROMPARTS", "time", null, "hour", "minute", "seconds", "fractions", "precision");
            F("DATETIMEOFFSETFROMPARTS", "datetimeoffset", null,
                "year", "month", "day", "hour", "minute", "seconds", "fractions", "hour_offset", "minute_offset", "precision");
            F("GETDATE", "datetime", "Current date and time of the server.");
            F("GETUTCDATE", "datetime", "Current UTC date and time.");
            F("SYSDATETIME", "datetime2(7)", "Current date and time of the server, full precision.");
            F("SYSUTCDATETIME", "datetime2(7)", "Current UTC date and time, full precision.");
            F("SYSDATETIMEOFFSET", "datetimeoffset(7)", "Current date and time with the server's time zone offset.");
            F("SWITCHOFFSET", "datetimeoffset", "The same instant in another time zone offset.", "datetimeoffset_expression", "timezoneoffset_expression: '+hh:mm' or minutes");
            F("TODATETIMEOFFSET", "datetimeoffset", "Attaches a time zone offset to a datetime.", "datetime_expression", "timezoneoffset_expression: '+hh:mm' or minutes");
            F("ISDATE", "int", "1 when expression is a valid date, time or datetime.", "expression");

            // ------------------------------------------------------------ strings
            F("ASCII", "int", "Code of the first character.", "character_expression");
            F("CHAR", "char(1)", "The character with this code.", "integer_expression");
            F("NCHAR", "nchar(1)", "The Unicode character with this code.", "integer_expression");
            F("UNICODE", "int", "Unicode code of the first character.", "ncharacter_expression");
            F("CHARINDEX", "int", "1-based position of expressionToFind in expressionToSearch, 0 when not found.",
                "expressionToFind", "expressionToSearch", "[start_location]: 1-based position to start searching");
            F("PATINDEX", "int", "1-based position of the first match of pattern, 0 when not found.", "pattern: '%pattern%' with LIKE wildcards", "expression");
            F("CONCAT", null, "Joins the arguments as text; NULL counts as an empty string.", "argument1", "argument2", "[argumentN...]");
            F("CONCAT_WS", null, "Joins the arguments with a separator, skipping NULLs.", "separator", "argument1", "argument2", "[argumentN...]");
            F("FORMAT", "nvarchar", "Formats a value with a .NET format string.", "value", "format: e.g. 'yyyy-MM-dd', 'N2', 'C'", "[culture]: e.g. 'en-US'");
            F("LEFT", null, "The leftmost characters.", "character_expression", "integer_expression: number of characters");
            F("RIGHT", null, "The rightmost characters.", "character_expression", "integer_expression: number of characters");
            F("LEN", "int", "Number of characters, not counting trailing spaces.", "string_expression");
            F("DATALENGTH", "int", "Number of bytes.", "expression");
            F("LOWER", null, null, "character_expression");
            F("UPPER", null, null, "character_expression");
            F("LTRIM", null, "Removes leading spaces (or the given characters, SQL Server 2022).", "character_expression", "[characters]");
            F("RTRIM", null, "Removes trailing spaces (or the given characters, SQL Server 2022).", "character_expression", "[characters]");
            F("TRIM", null, "Removes leading and trailing spaces (or the given characters).", "[characters FROM]", "string");
            Form("TRIM", ArgumentForm.Trim);
            F("QUOTENAME", "nvarchar(258)", "Delimits a name: [name] by default.", "character_string", "[quote_character]: '[', '\"' or ''''");
            F("REPLACE", null, "Replaces every occurrence of string_pattern.", "string_expression", "string_pattern", "string_replacement");
            F("REPLICATE", null, "Repeats a string.", "string_expression", "integer_expression: number of times");
            F("REVERSE", null, null, "string_expression");
            F("SPACE", "varchar", "A string of spaces.", "integer_expression");
            F("STR", "varchar", "Number to text.", "float_expression", "[length]: default 10", "[decimal]: digits after the point");
            F("STUFF", null, "Deletes length characters at start and inserts replace_with_expression there.",
                "character_expression", "start: 1-based", "length", "replace_with_expression");
            F("SUBSTRING", null, "Part of a string.", "expression", "start: 1-based", "length");
            F("STRING_AGG", null, "Joins the values of a group with a separator.", "expression", "separator");
            Suffix("STRING_AGG", " [WITHIN GROUP (ORDER BY ...)]");
            F("STRING_SPLIT", "table", "Rows of a value column (and ordinal when enable_ordinal is 1).",
                "string", "separator: a single character", "[enable_ordinal]: 1 adds the ordinal column (SQL Server 2022)");
            F("STRING_ESCAPE", "nvarchar", "Escapes special characters.", "text", "type: 'json'");
            F("TRANSLATE", null, "Replaces each character of characters with the one at the same position in translations.",
                "inputString", "characters", "translations");
            F("SOUNDEX", "char(4)", null, "character_expression");
            F("DIFFERENCE", "int", "SOUNDEX similarity, 0 to 4.", "character_expression1", "character_expression2");

            // ------------------------------------------------------------ math
            F("ABS", null, null, "numeric_expression");
            F("CEILING", null, "Smallest integer greater than or equal to the value.", "numeric_expression");
            F("FLOOR", null, "Largest integer less than or equal to the value.", "numeric_expression");
            F("SIGN", null, "-1, 0 or 1.", "numeric_expression");
            F("ROUND", null, "Rounds to length decimal places.", "numeric_expression", "length: decimal places (negative rounds left of the point)",
                "[function]: 0 rounds (default), anything else truncates");
            F("POWER", null, null, "float_expression", "y: the power");
            F("SQRT", "float", null, "float_expression");
            F("SQUARE", "float", null, "float_expression");
            F("EXP", "float", null, "float_expression");
            F("LOG", "float", "Natural logarithm, or the logarithm to base.", "float_expression", "[base]");
            F("LOG10", "float", null, "float_expression");
            F("PI", "float", null);
            F("RAND", "float", "Random number from 0 to 1.", "[seed]");
            F("GREATEST", null, "The largest argument (SQL Server 2022).", "expression1", "[expressionN...]");
            F("LEAST", null, "The smallest argument (SQL Server 2022).", "expression1", "[expressionN...]");

            // ------------------------------------------------------------ conversion and logic
            F("CAST", null, "Converts expression to data_type.", "expression", "data_type: e.g. varchar(20), decimal(18, 2), date");
            Form("CAST", ArgumentForm.AsType);
            F("TRY_CAST", null, "Converts expression to data_type; NULL when the conversion fails.", "expression", "data_type: e.g. varchar(20), decimal(18, 2), date");
            Form("TRY_CAST", ArgumentForm.AsType);
            const string style = "[style]: dates: 23 yyyy-mm-dd, 112 yyyymmdd, 120 yyyy-mm-dd hh:mi:ss, 121 with milliseconds, 126 ISO 8601, 101 mm/dd/yyyy, 103 dd/mm/yyyy";
            F("CONVERT", null, "Converts expression to data_type.", "data_type: e.g. varchar(20), date", "expression", style);
            F("TRY_CONVERT", null, "Converts expression to data_type; NULL when the conversion fails.", "data_type: e.g. varchar(20), date", "expression", style);
            F("PARSE", null, "Converts text to a date/time or number type, with an optional USING culture.", "string_value", "data_type [USING culture]");
            Form("PARSE", ArgumentForm.AsType);
            F("TRY_PARSE", null, "Like PARSE; NULL when the conversion fails.", "string_value", "data_type [USING culture]");
            Form("TRY_PARSE", ArgumentForm.AsType);
            F("ISNULL", null, "replacement_value when check_expression is NULL; the result has the type of check_expression.",
                "check_expression", "replacement_value");
            F("COALESCE", null, "The first argument that is not NULL.", "expression1", "expression2", "[expressionN...]");
            F("NULLIF", null, "NULL when the two are equal, else the first.", "expression1", "expression2");
            F("IIF", null, "true_value when boolean_expression holds, else false_value.", "boolean_expression", "true_value", "false_value");
            F("CHOOSE", null, "The value at the 1-based index.", "index: 1-based", "value1", "value2", "[valueN...]");
            F("ISNUMERIC", "int", "1 when expression converts to a numeric type.", "expression");

            // ------------------------------------------------------------ aggregates and windows
            F("COUNT", "int", "Number of rows (*) or of non-NULL values.", "* | [DISTINCT] expression");
            F("COUNT_BIG", "bigint", "Number of rows (*) or of non-NULL values.", "* | [DISTINCT] expression");
            F("SUM", null, null, "[DISTINCT] expression");
            F("AVG", null, null, "[DISTINCT] expression");
            F("MIN", null, null, "expression");
            F("MAX", null, null, "expression");
            F("STDEV", "float", null, "[DISTINCT] expression");
            F("STDEVP", "float", null, "[DISTINCT] expression");
            F("VAR", "float", null, "[DISTINCT] expression");
            F("VARP", "float", null, "[DISTINCT] expression");
            F("CHECKSUM_AGG", "int", null, "[DISTINCT] expression");
            F("GROUPING", "tinyint", "1 when the column is aggregated in a ROLLUP/CUBE row.", "column_expression");
            F("GROUPING_ID", "int", null, "column_expression", "[column_expressionN...]");
            F("APPROX_COUNT_DISTINCT", "bigint", null, "expression");
            F("ROW_NUMBER", "bigint", "Sequential row number within the partition.");
            Suffix("ROW_NUMBER", Over);
            F("RANK", "bigint", "Rank within the partition, with gaps after ties.");
            Suffix("RANK", Over);
            F("DENSE_RANK", "bigint", "Rank within the partition, without gaps.");
            Suffix("DENSE_RANK", Over);
            F("NTILE", "bigint", "Group number when the rows are split into integer_expression groups.", "integer_expression");
            Suffix("NTILE", Over);
            F("LAG", null, "Value from a previous row.", "scalar_expression", "[offset]: rows back, default 1", "[default]: when there is no such row");
            Suffix("LAG", Over);
            F("LEAD", null, "Value from a following row.", "scalar_expression", "[offset]: rows ahead, default 1", "[default]: when there is no such row");
            Suffix("LEAD", Over);
            F("FIRST_VALUE", null, null, "scalar_expression");
            Suffix("FIRST_VALUE", Over);
            F("LAST_VALUE", null, null, "scalar_expression");
            Suffix("LAST_VALUE", Over);
            F("PERCENT_RANK", "float", null);
            Suffix("PERCENT_RANK", Over);
            F("CUME_DIST", "float", null);
            Suffix("CUME_DIST", Over);
            F("PERCENTILE_CONT", "float", null, "numeric_literal: 0.0 to 1.0");
            Suffix("PERCENTILE_CONT", " WITHIN GROUP (ORDER BY ...) OVER ([PARTITION BY ...])");
            F("PERCENTILE_DISC", null, null, "numeric_literal: 0.0 to 1.0");
            Suffix("PERCENTILE_DISC", " WITHIN GROUP (ORDER BY ...) OVER ([PARTITION BY ...])");

            // ------------------------------------------------------------ system and metadata
            F("OBJECT_ID", "int", "Object id, or NULL when there is no such object.",
                "object_name: '[database.][schema.]name'", "[object_type]: 'U' table, 'V' view, 'P' procedure, 'FN' scalar function, 'IF'/'TF' table function, 'TR' trigger");
            F("OBJECT_NAME", "sysname", null, "object_id", "[database_id]");
            F("OBJECT_SCHEMA_NAME", "sysname", null, "object_id", "[database_id]");
            F("OBJECT_DEFINITION", "nvarchar(max)", "Source of a module.", "object_id");
            F("OBJECTPROPERTY", "int", null, "id", "property: e.g. 'IsUserTable', 'IsProcedure'");
            F("SCHEMA_NAME", "sysname", null, "[schema_id]");
            F("SCHEMA_ID", "int", null, "[schema_name]");
            F("DB_NAME", "nvarchar(128)", "Database name (the current one without an argument).", "[database_id]");
            F("DB_ID", "int", "Database id (the current one without an argument).", "[database_name]");
            F("COL_NAME", "sysname", null, "table_id", "column_id");
            F("COL_LENGTH", "smallint", "Defined length of a column in bytes.", "table", "column");
            F("COLUMNPROPERTY", "int", null, "id", "column", "property");
            F("TYPE_NAME", "sysname", null, "type_id");
            F("TYPE_ID", "int", null, "type_name");
            F("USER_NAME", "nvarchar(128)", null, "[id]");
            F("SUSER_SNAME", "nvarchar(128)", null, "[server_user_sid]");
            F("SERVERPROPERTY", "sql_variant", null, "property: e.g. 'ProductVersion', 'Edition', 'ServerName'");
            F("DATABASEPROPERTYEX", "sql_variant", null, "database", "property: e.g. 'Status', 'Recovery', 'Collation'");
            F("NEWID", "uniqueidentifier", null);
            F("NEWSEQUENTIALID", "uniqueidentifier", "Only in a DEFAULT constraint.");
            F("SCOPE_IDENTITY", "numeric(38,0)", "Last identity value inserted in this scope.");
            F("IDENT_CURRENT", "numeric(38,0)", "Last identity value generated for a table, in any session.", "table_or_view");
            F("ERROR_NUMBER", "int", null);
            F("ERROR_MESSAGE", "nvarchar(4000)", null);
            F("ERROR_SEVERITY", "int", null);
            F("ERROR_STATE", "int", null);
            F("ERROR_LINE", "int", null);
            F("ERROR_PROCEDURE", "nvarchar(128)", null);
            F("XACT_STATE", "smallint", "1 committable transaction, -1 uncommittable, 0 none.");
            F("HASHBYTES", "varbinary(8000)", null, "algorithm: 'SHA2_256', 'SHA2_512', 'SHA1', 'MD5'", "input");
            F("CHECKSUM", "int", null, "expression: or * for all columns", "[expressionN...]");
            F("BINARY_CHECKSUM", "int", null, "expression: or * for all columns", "[expressionN...]");
            F("HOST_NAME", "nvarchar(128)", "Workstation name of the client.");
            F("APP_NAME", "nvarchar(128)", "Application name of the session.");
            F("FORMATMESSAGE", "nvarchar(2047)", null, "msg_number_or_string", "[param_valueN...]");
            F("SESSION_CONTEXT", "sql_variant", "Value set with sp_set_session_context.", "key: N'key'");
            F("COMPRESS", "varbinary(max)", "GZIP compression.", "expression");
            F("DECOMPRESS", "varbinary(max)", "GZIP decompression.", "expression");

            // ------------------------------------------------------------ JSON and rowset functions
            F("JSON_VALUE", "nvarchar(4000)", "A scalar value from JSON text.", "expression", "path: e.g. '$.customer.name'");
            F("JSON_QUERY", "nvarchar(max)", "An object or array from JSON text.", "expression", "[path]");
            F("JSON_MODIFY", "nvarchar(max)", "JSON text with one value changed.", "expression", "path", "newValue");
            F("ISJSON", null, "1 when the text is valid JSON.", "expression", "[json_type_constraint]: VALUE, ARRAY, OBJECT or SCALAR");
            F("OPENJSON", "table", "Rows from a JSON array or object.", "jsonExpression", "[path]");
            Suffix("OPENJSON", " [WITH (column type [path], ...)]");
            F("GENERATE_SERIES", "table", "Rows of a value column from start to stop (SQL Server 2022).", "start", "stop", "[step]");

            // ------------------------------------------------------------ system procedures
            P("sp_executesql", "Runs a statement that can be reused with parameters.",
                "@stmt nvarchar(max): the statement", "[@params nvarchar(max)]: N'@p1 int, @p2 varchar(10) output'",
                "[@param1 = value...]: the values, positional or by name");
            P("sp_rename", "Renames an object, column or index.",
                "@objname nvarchar(1035): 'schema.table' or 'schema.table.column'", "@newname sysname",
                "[@objtype varchar(13)]: 'COLUMN', 'INDEX', 'OBJECT', 'DATABASE', 'USERDATATYPE', 'STATISTICS'");
            P("sp_help", "Describes an object, or lists the objects of the database.", "[@objname nvarchar(776)]");
            P("sp_helptext", "Prints the source of a module.", "@objname nvarchar(776)", "[@columnname sysname]");
            P("sp_spaceused", "Rows and disk space of a table or of the database.",
                "[@objname nvarchar(776)]", "[@updateusage varchar(5)]", "[@mode varchar(11)]", "[@oneresultset bit]", "[@include_total_xtp_storage bit]");
            P("sp_set_session_context", "Sets a value for SESSION_CONTEXT.", "@key sysname", "@value sql_variant", "[@read_only bit]");
            P("sp_getapplock", "Takes an application lock.",
                "@Resource nvarchar(255)", "@LockMode varchar(32): 'Shared', 'Update', 'IntentShared', 'IntentExclusive', 'Exclusive'",
                "[@LockOwner varchar(32)]: 'Transaction' (default) or 'Session'", "[@LockTimeout int]", "[@DbPrincipal sysname]");
            P("sp_releaseapplock", "Releases an application lock.", "@Resource nvarchar(255)", "[@LockOwner varchar(32)]", "[@DbPrincipal sysname]");
            P("sp_describe_first_result_set", "Describes the first result set of a batch.",
                "@tsql nvarchar(max)", "[@params nvarchar(max)]", "[@browse_information_mode tinyint]");
            P("sp_who", "Current sessions.", "[@loginame sysname]: a login, a session id or 'ACTIVE'");
        }

        /// <summary>A built-in function's signature, or null.</summary>
        public static SignatureInfo Function(string name) => name != null && Functions.TryGetValue(name, out var s) ? s : null;

        /// <summary>A documented system procedure's signature, or null.</summary>
        public static SignatureInfo Procedure(string name) => name != null && Procedures.TryGetValue(name, out var s) ? s : null;

        public static ArgumentForm FormOf(string name) => name != null && Forms.TryGetValue(name, out var f) ? f : ArgumentForm.Commas;

        public static IEnumerable<string> FunctionNames => Functions.Keys;

        // ---------------------------------------------------------------- table building

        private static void F(string name, string returns, string doc, params string[] parameters)
        {
            var ps = parameters.Select(Parse).ToList();
            var form = FormOf(name);
            Functions[name] = Compose(name, SignatureKind.BuiltinFunction, ps, returns, doc, form, null);
        }

        /// <summary>Text after the closing parenthesis (OVER clause, WITHIN GROUP, WITH (...)).</summary>
        private static void Suffix(string name, string suffix)
        {
            var s = Functions[name];
            Functions[name] = Compose(s.Name, s.Kind, s.Parameters.ToList(), s.ReturnType, s.Documentation, FormOf(name), suffix);
        }

        /// <summary>Arguments not separated by commas (CAST, TRIM): rebuilds the label with the right separators.</summary>
        private static void Form(string name, ArgumentForm form)
        {
            Forms[name] = form;
            var s = Functions[name];
            Functions[name] = Compose(s.Name, s.Kind, s.Parameters.ToList(), s.ReturnType, s.Documentation, form, null);
        }

        private static void P(string name, string doc, params string[] parameters)
        {
            var ps = parameters.Select(Parse).ToList();
            Procedures[name] = ComposeProcedure(name, SignatureKind.SystemProcedure, ps, doc);
        }

        private static SignatureParameter Parse(string spec)
        {
            string doc = null;
            int colon = spec.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0)
            {
                doc = spec.Substring(colon + 2);
                spec = spec.Substring(0, colon);
            }
            bool optional = false;
            if (spec.Length > 2 && spec[0] == '[' && spec[spec.Length - 1] == ']' && !spec.EndsWith(" FROM]", StringComparison.Ordinal))
            {
                optional = true;
                spec = spec.Substring(1, spec.Length - 2);
            }
            else if (spec.StartsWith("[", StringComparison.Ordinal) && spec.EndsWith(" FROM]", StringComparison.Ordinal))
            {
                // TRIM's "[characters FROM]" keeps its brackets as written.
                return new SignatureParameter { Name = "characters", Label = spec, IsOptional = true, Documentation = doc };
            }
            bool variadic = spec.EndsWith("...", StringComparison.Ordinal);
            if (variadic) spec = spec.Substring(0, spec.Length - 3);
            string name = spec, type = null;
            // "@name type": procedures carry the parameter type after the name.
            if (spec.StartsWith("@", StringComparison.Ordinal))
            {
                int space = spec.IndexOf(' ');
                if (space > 0)
                {
                    name = spec.Substring(0, space);
                    type = spec.Substring(space + 1);
                }
            }
            return new SignatureParameter { Name = name, DataType = type, IsOptional = optional, IsVariadic = variadic, Documentation = doc };
        }

        // ---------------------------------------------------------------- labels

        /// <summary>The text shown for a parameter: "name type", "[name]", "[name, ...]".</summary>
        internal static string ParameterLabel(SignatureParameter p)
        {
            if (!string.IsNullOrEmpty(p.Label) && p.Label.StartsWith("[", StringComparison.Ordinal) && p.Label.EndsWith(" FROM]", StringComparison.Ordinal)) return p.Label;
            string text = p.Name + (string.IsNullOrEmpty(p.DataType) ? "" : " " + p.DataType) + (p.IsOutput ? " output" : "");
            if (p.IsVariadic) text += ", ...";
            return p.IsOptional ? "[" + text + "]" : text;
        }

        /// <summary>NAME(p1, p2) returns type, with each parameter's place in the label.</summary>
        internal static SignatureInfo Compose(string name, SignatureKind kind, List<SignatureParameter> ps, string returns, string doc, ArgumentForm form, string suffix)
        {
            var sb = new StringBuilder(name).Append('(');
            for (int i = 0; i < ps.Count; i++)
            {
                if (i > 0) sb.Append(form == ArgumentForm.AsType ? " AS " : form == ArgumentForm.Trim ? " " : ", ");
                ps[i] = Place(ps[i], sb);
            }
            sb.Append(')');
            if (!string.IsNullOrEmpty(suffix)) sb.Append(suffix);
            if (!string.IsNullOrEmpty(returns)) sb.Append(" returns ").Append(returns);
            return new SignatureInfo { Name = name, Kind = kind, Label = sb.ToString(), Parameters = ps, ReturnType = returns, Documentation = doc };
        }

        /// <summary>name @p1 type, @p2 type output (procedures take no parentheses).</summary>
        internal static SignatureInfo ComposeProcedure(string name, SignatureKind kind, List<SignatureParameter> ps, string doc)
        {
            var sb = new StringBuilder(name);
            for (int i = 0; i < ps.Count; i++)
            {
                sb.Append(i == 0 ? " " : ", ");
                ps[i] = Place(ps[i], sb);
            }
            return new SignatureInfo { Name = name, Kind = kind, Label = sb.ToString(), Parameters = ps, Documentation = doc };
        }

        private static SignatureParameter Place(SignatureParameter p, StringBuilder sb)
        {
            string label = ParameterLabel(p);
            var placed = new SignatureParameter
            {
                Name = p.Name,
                DataType = p.DataType,
                IsOptional = p.IsOptional,
                IsOutput = p.IsOutput,
                IsVariadic = p.IsVariadic,
                Documentation = p.Documentation,
                Label = label,
                LabelStart = sb.Length,
            };
            sb.Append(label);
            return placed;
        }
    }
}
