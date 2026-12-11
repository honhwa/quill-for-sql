using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Quill.Core.Settings;

namespace Quill.Core.Results
{
    /// <summary>CSV output options (Options > Data Export > CSV).</summary>
    public sealed class CsvOptions
    {
        /// <summary>Field separator: ",", ";", "\t" or " " (any string works).</summary>
        public string Separator { get; set; } = ",";
        /// <summary>Quote character(s); empty disables quoting altogether.</summary>
        public string Quote { get; set; } = "\"";
        /// <summary>Quote every value, not only the ones that need it. NULL stays unquoted, so it differs from ''.</summary>
        public bool ForceQuote { get; set; }
        /// <summary>First row holds the column names.</summary>
        public bool Header { get; set; } = true;
        /// <summary>Written for NULL cells.</summary>
        public string NullText { get; set; } = "";
        public string NewLine { get; set; } = "\r\n";
        /// <summary>For files: UTF-8 with a byte order mark (Excel then reads accents correctly); otherwise the ANSI code page.</summary>
        public bool Unicode { get; set; } = true;

        public static CsvOptions From(CsvExportSettings settings)
        {
            settings = settings ?? new CsvExportSettings();
            return new CsvOptions
            {
                Separator = NormalizeSeparator(settings.Separator),
                Quote = settings.Quote ?? "",
                ForceQuote = settings.ForceQuote,
                Header = settings.Header,
                Unicode = settings.Unicode,
            };
        }

        /// <summary>Accepts the separator itself or a name: comma, semicolon, tab, space (also "\t" typed as two characters).</summary>
        public static string NormalizeSeparator(string separator)
        {
            if (string.IsNullOrEmpty(separator)) return ",";
            switch (separator.Trim().ToLowerInvariant())
            {
                case "comma": return ",";
                case "semicolon": return ";";
                case "tab":
                case "\\t": return "\t";
                case "space": return " ";
            }
            return separator;
        }
    }

    /// <summary>
    /// Writes cells as CSV (RFC 4180 style). A value is quoted when it contains the separator, the quote,
    /// a line break, or starts or ends with a space; a quote inside a quoted value is doubled. A null cell
    /// is SQL NULL and is written as <see cref="CsvOptions.NullText"/>, never quoted.
    /// </summary>
    public static class CsvWriter
    {
        /// <summary>One table: an optional header row, then the data rows.</summary>
        public static string Write(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows, CsvOptions options)
        {
            var sw = new StringWriter(CultureInfo.InvariantCulture);
            Write(sw, header, rows, options);
            return sw.ToString();
        }

        public static void Write(TextWriter writer, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows, CsvOptions options)
        {
            options = options ?? new CsvOptions();
            if (options.Header && header != null) WriteRow(writer, header, options, isHeader: true);
            if (rows == null) return;
            foreach (var row in rows) WriteRow(writer, row, options, isHeader: false);
        }

        public static void WriteRow(TextWriter writer, IReadOnlyList<string> values, CsvOptions options, bool isHeader = false)
        {
            options = options ?? new CsvOptions();
            for (int i = 0; i < values.Count; i++)
            {
                if (i > 0) writer.Write(options.Separator);
                string v = values[i];
                writer.Write(v == null && !isHeader ? options.NullText ?? "" : Field(v ?? "", options));
            }
            writer.Write(options.NewLine);
        }

        /// <summary>A single non-NULL value, quoted and escaped as needed.</summary>
        public static string Field(string value, CsvOptions options)
        {
            value = value ?? "";
            string quote = options.Quote ?? "";
            if (quote.Length == 0) return value;
            if (!options.ForceQuote && !NeedsQuotes(value, options)) return value;
            return quote + value.Replace(quote, quote + quote) + quote;
        }

        private static bool NeedsQuotes(string value, CsvOptions options)
        {
            if (value.Length == 0) return false;
            if (!string.IsNullOrEmpty(options.Separator) && value.IndexOf(options.Separator, StringComparison.Ordinal) >= 0) return true;
            if (value.IndexOf(options.Quote, StringComparison.Ordinal) >= 0) return true;
            if (value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0) return true;
            return value[0] == ' ' || value[value.Length - 1] == ' ' || value[0] == '\t' || value[value.Length - 1] == '\t';
        }

        /// <summary>
        /// Encoding for CSV files: UTF-8 with BOM when <see cref="CsvOptions.Unicode"/> is on, else the ANSI code
        /// page of the current culture (UTF-8 without BOM where that code page is not available, as on .NET Core
        /// without the code pages provider). The clipboard always takes the text as Unicode.
        /// </summary>
        public static Encoding FileEncoding(CsvOptions options)
        {
            if (options == null || options.Unicode) return new UTF8Encoding(true);
            try
            {
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
            }
            catch (Exception)
            {
                return new UTF8Encoding(false);
            }
        }

        /// <summary>The bytes of a CSV file (with the BOM when Unicode).</summary>
        public static byte[] ToFileBytes(string csv, CsvOptions options)
        {
            var encoding = FileEncoding(options);
            var preamble = encoding.GetPreamble();
            var body = encoding.GetBytes(csv ?? "");
            var bytes = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
            return bytes;
        }
    }
}
