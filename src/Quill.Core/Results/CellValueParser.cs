using System;
using System.Globalization;

namespace Quill.Core.Results
{
    /// <summary>
    /// Reads numbers and dates out of grid cell text. SSMS writes dates in ISO form with the invariant
    /// culture ("2024-01-15 10:30:00.000", "... +02:00" for datetimeoffset, "10:30:00.1234567" for time),
    /// and numbers with plain ToString(), which uses the current culture for decimal and float but the
    /// invariant culture for SqlDecimal. So numbers are tried invariant first, then in the given culture;
    /// neither allows thousands separators (the grid never writes them, and "1,234" is ambiguous).
    /// </summary>
    public static class CellValueParser
    {
        private const NumberStyles Styles = NumberStyles.Float;

        /// <summary>
        /// Parses a number. <paramref name="exact"/> is set when the value fits a decimal (sums stay exact);
        /// otherwise only <paramref name="approximate"/> is meaningful (huge float values like 1E+300).
        /// </summary>
        public static bool TryParseNumber(string text, CultureInfo culture, out decimal exact, out double approximate, out bool isExact)
        {
            exact = 0;
            approximate = 0;
            isExact = false;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (!LooksNumeric(text)) return false;

            if (decimal.TryParse(text, Styles, CultureInfo.InvariantCulture, out exact) ||
                (culture != null && !ReferenceEquals(culture, CultureInfo.InvariantCulture) && decimal.TryParse(text, Styles, culture, out exact)))
            {
                isExact = true;
                approximate = (double)exact;
                return true;
            }
            if (double.TryParse(text, Styles, CultureInfo.InvariantCulture, out approximate) ||
                (culture != null && double.TryParse(text, Styles, culture, out approximate)))
            {
                if (double.IsNaN(approximate) || double.IsInfinity(approximate)) return false;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Parses a date, date and time, datetimeoffset or time of day in the forms the grid writes
        /// (ISO, invariant). Values without an offset are taken as UTC so they compare consistently.
        /// </summary>
        public static bool TryParseDate(string text, out DateTimeOffset value)
        {
            value = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (!LooksLikeDateOrTime(s)) return false;
            return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out value);
        }

        // Cheap pre-checks so text such as "NaN", "Infinity" or "Jan 5" is never taken for a value.
        private static bool LooksNumeric(string text)
        {
            bool digit = false;
            foreach (char c in text)
            {
                if (c >= '0' && c <= '9') digit = true;
                else if (char.IsLetter(c) && c != 'e' && c != 'E') return false;
            }
            return digit;
        }

        private static bool LooksLikeDateOrTime(string s)
        {
            // yyyy-MM-dd... or H:mm / HH:mm:ss...
            if (s.Length >= 10 && IsDigits(s, 0, 4) && s[4] == '-' && IsDigits(s, 5, 2) && s[7] == '-' && IsDigits(s, 8, 2)) return true;
            int colon = s.IndexOf(':');
            return (colon == 1 || colon == 2) && IsDigits(s, 0, colon) && s.Length >= colon + 3 && IsDigits(s, colon + 1, 2);
        }

        private static bool IsDigits(string s, int start, int count)
        {
            if (start + count > s.Length) return false;
            for (int i = start; i < start + count; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }
    }
}
