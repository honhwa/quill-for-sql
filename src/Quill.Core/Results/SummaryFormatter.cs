using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Quill.Core.Results
{
    /// <summary>
    /// Text for the results summary bar, in SQL Complete's order: MAX, MIN, AVG, SUM, COUNT, DISTINCT
    /// (then NULL when there are any). Numbers are rounded to at most <c>decimalPlaces</c> digits after the
    /// decimal point, with trailing zeros dropped ("Limit the number of characters after delimiter up to N").
    /// </summary>
    public static class SummaryFormatter
    {
        /// <summary>Gap between the parts of the bar.</summary>
        public const string Separator = "     ";

        /// <summary>Label/value pairs, for hosts that draw the labels differently from the values.</summary>
        public static IReadOnlyList<KeyValuePair<string, string>> Parts(CellAggregates a, int decimalPlaces, CultureInfo culture = null)
        {
            var parts = new List<KeyValuePair<string, string>>();
            if (a == null || a.CellCount == 0) return parts;
            culture = culture ?? CultureInfo.InvariantCulture;
            int places = Math.Max(0, Math.Min(decimalPlaces, 10));

            void Add(string label, string value) => parts.Add(new KeyValuePair<string, string>(label, value));

            if (a.Kind == CellValueKind.Number)
            {
                if (a.IsApproximate)
                {
                    Add("MAX", FormatNumber(a.MaxApproximate, places, culture));
                    Add("MIN", FormatNumber(a.MinApproximate, places, culture));
                    Add("AVG", FormatNumber(a.AverageApproximate, places, culture));
                    Add("SUM", FormatNumber(a.SumApproximate, places, culture));
                }
                else
                {
                    Add("MAX", FormatNumber(a.Max, places, culture));
                    Add("MIN", FormatNumber(a.Min, places, culture));
                    Add("AVG", FormatNumber(a.Average, places, culture));
                    Add("SUM", FormatNumber(a.Sum, places, culture));
                }
            }
            else if (a.Kind == CellValueKind.Date)
            {
                Add("MAX", a.MaxText);
                Add("MIN", a.MinText);
            }
            Add("COUNT", Count(a.Count));
            Add("DISTINCT", Count(a.DistinctCount));
            if (a.NullCount > 0) Add("NULL", Count(a.NullCount));
            return parts;
        }

        /// <summary>One line: "MAX 55     MIN 2     AVG 24.56     SUM 614     COUNT 25     DISTINCT 18".</summary>
        public static string Format(CellAggregates a, int decimalPlaces, CultureInfo culture = null)
        {
            var parts = Parts(a, decimalPlaces, culture);
            if (parts.Count == 0) return "";
            var sb = new StringBuilder();
            foreach (var p in parts)
            {
                if (sb.Length > 0) sb.Append(Separator);
                sb.Append(p.Key).Append(' ').Append(p.Value);
            }
            if (a.Truncated) sb.Append(Separator).Append("(first ").Append(a.CellCount.ToString("N0", CultureInfo.InvariantCulture)).Append(" cells)");
            return sb.ToString();
        }

        public static string FormatNumber(decimal value, int decimalPlaces, CultureInfo culture = null)
        {
            culture = culture ?? CultureInfo.InvariantCulture;
            int places = Math.Max(0, Math.Min(decimalPlaces, 28));
            decimal rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
            if (rounded == 0) rounded = 0m; // no "-0"
            return rounded.ToString(Pattern(places), culture);
        }

        public static string FormatNumber(double value, int decimalPlaces, CultureInfo culture = null)
        {
            culture = culture ?? CultureInfo.InvariantCulture;
            if (double.IsNaN(value) || double.IsInfinity(value)) return value.ToString(culture);
            if (Math.Abs(value) >= 1e15) return value.ToString("G15", culture);
            int places = Math.Max(0, Math.Min(decimalPlaces, 15));
            double rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
            if (rounded == 0) rounded = 0d; // no "-0"
            return rounded.ToString(Pattern(places), culture);
        }

        private static string Pattern(int places) => places == 0 ? "0" : "0." + new string('#', places);

        private static string Count(long n) => n.ToString(CultureInfo.InvariantCulture);
    }
}
