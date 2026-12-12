using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// Fail-soft wrapper for the caption and color work: the first exception in an area (tab caption, tab color,
    /// status bar, main title, ...) is logged and switches that area off for the rest of the session, so a changed
    /// SSMS internal costs one log entry instead of an error on every refresh.
    /// </summary>
    internal static class ChromeGuard
    {
        private static readonly HashSet<string> Broken = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Color?> Colors = new Dictionary<string, Color?>(StringComparer.OrdinalIgnoreCase);

        public static bool IsOff(string area)
        {
            lock (Broken) return Broken.Contains(area);
        }

        public static bool Run(string area, Action action)
        {
            if (IsOff(area)) return false;
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                lock (Broken) Broken.Add(area);
                Log.Error("Chrome: " + area + " failed and is off until SSMS restarts", ex);
                return false;
            }
        }

        /// <summary>A CSS color name or #rrggbb (as in settings.json), or null when empty or not a color.</summary>
        public static Color? ParseColor(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            lock (Colors)
            {
                if (Colors.TryGetValue(text, out var cached)) return cached;
                Color? color = TryParse(text) ?? (text[0] != '#' ? TryParse("#" + text) : null);
                if (color == null) Log.Write("Chrome: '" + text + "' is not a color (use a name such as Tomato, or #rrggbb)");
                Colors[text] = color;
                return color;
            }
        }

        private static Color? TryParse(string text)
        {
            try
            {
                return ColorConverter.ConvertFromString(text) is Color c ? c : (Color?)null;
            }
            catch (FormatException)
            {
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }
    }
}
