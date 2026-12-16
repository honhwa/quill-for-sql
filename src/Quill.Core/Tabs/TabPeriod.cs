using System;
using System.Globalization;

namespace Quill.Core.Tabs
{
    /// <summary>
    /// When a closed window was last worked in, as a group in Quill's tab list: a day for the last week (Today,
    /// Yesterday, Monday, Dec 14), then a week (Week of Nov 30) up to five weeks back, a month (November;
    /// "November 2025" in another year) up to a year back, then the year.
    /// </summary>
    public sealed class TabPeriod : IEquatable<TabPeriod>
    {
        private TabPeriod(string key, string label, bool recent)
        {
            Key = key;
            Label = label;
            Recent = recent;
        }

        /// <summary>The same for every window in the group ("d2026-12-16", "w2026-11-30", "m2026-11", "y2025").</summary>
        public string Key { get; }
        public string Label { get; }
        /// <summary>Today or Yesterday.</summary>
        public bool Recent { get; }

        /// <summary>The group for <paramref name="local"/>, seen at <paramref name="now"/> (both local times).</summary>
        public static TabPeriod Of(DateTime local, DateTime now)
        {
            var culture = CultureInfo.CurrentCulture;
            var day = local.Date;
            var today = now.Date;
            int days = (int)(today - day).TotalDays;
            if (days <= 0) return new TabPeriod("d" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Today", true);
            if (days == 1) return new TabPeriod("d" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Yesterday", true);
            if (days < 7) return new TabPeriod("d" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.ToString("dddd, MMM d", culture), false);
            if (days < 35)
            {
                int back = ((int)day.DayOfWeek - (int)culture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
                var start = day.AddDays(-back);
                return new TabPeriod("w" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Week of " + start.ToString("MMM d", culture), false);
            }
            var firstMonth = new DateTime(today.Year, today.Month, 1).AddMonths(-11);
            if (day >= firstMonth)
            {
                string month = day.ToString(day.Year == today.Year ? "MMMM" : "MMMM yyyy", culture);
                return new TabPeriod("m" + day.ToString("yyyy-MM", CultureInfo.InvariantCulture), month, false);
            }
            return new TabPeriod("y" + day.Year.ToString(CultureInfo.InvariantCulture), day.Year.ToString(CultureInfo.InvariantCulture), false);
        }

        public bool Equals(TabPeriod other) => other != null && other.Key == Key;
        public override bool Equals(object obj) => Equals(obj as TabPeriod);
        public override int GetHashCode() => Key.GetHashCode();
    }
}
