using System;
using System.Collections.Generic;

namespace Quill.Core.History
{
    public enum HistoryRange { Today, LastWeek, LastMonth, All, Custom }

    /// <summary>What to list from the execution history. Every filter is optional.</summary>
    public sealed class HistoryQuery
    {
        public HistoryRange Range { get; set; } = HistoryRange.LastWeek;
        /// <summary>Start (inclusive, UTC) for <see cref="HistoryRange.Custom"/>; null = no lower bound.</summary>
        public DateTime? FromUtc { get; set; }
        /// <summary>End (exclusive, UTC) for <see cref="HistoryRange.Custom"/>; null = no upper bound.</summary>
        public DateTime? ToUtc { get; set; }
        /// <summary>Case-insensitive substring of the SQL text.</summary>
        public string Text { get; set; }
        /// <summary>Exact server name (case-insensitive).</summary>
        public string Server { get; set; }
        /// <summary>Exact database name (case-insensitive).</summary>
        public string Database { get; set; }
        public int Skip { get; set; }
        /// <summary>Most entries to return (newest first); 0 or less = all.</summary>
        public int Take { get; set; } = 1000;

        /// <summary>
        /// The [from, to) window in UTC for <see cref="Range"/>, relative to <paramref name="nowUtc"/>.
        /// Today starts at local midnight; last week and last month count back from now.
        /// </summary>
        public void Resolve(DateTime nowUtc, out DateTime? fromUtc, out DateTime? toUtc)
        {
            fromUtc = null;
            toUtc = null;
            var nowLocal = nowUtc.ToLocalTime();
            switch (Range)
            {
                case HistoryRange.Today:
                    fromUtc = nowLocal.Date.ToUniversalTime();
                    break;
                case HistoryRange.LastWeek:
                    fromUtc = nowUtc.AddDays(-7);
                    break;
                case HistoryRange.LastMonth:
                    fromUtc = nowLocal.AddMonths(-1).ToUniversalTime();
                    break;
                case HistoryRange.Custom:
                    fromUtc = FromUtc;
                    toUtc = ToUtc;
                    break;
            }
        }

        /// <summary>
        /// Reads a range name from settings ("today", "lastWeek", "last month", "all", ...). Unknown names give
        /// <see cref="HistoryRange.LastWeek"/>, SQL Complete's "Show history at startup from" default here.
        /// </summary>
        public static HistoryRange ParseRange(string name)
        {
            var key = (name ?? "").Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
            switch (key)
            {
                case "today": return HistoryRange.Today;
                case "week":
                case "lastweek": return HistoryRange.LastWeek;
                case "month":
                case "lastmonth": return HistoryRange.LastMonth;
                case "all":
                case "everything": return HistoryRange.All;
                default: return HistoryRange.LastWeek;
            }
        }
    }

    /// <summary>One page of query results, newest first.</summary>
    public sealed class HistoryPage
    {
        public HistoryPage(IReadOnlyList<HistoryEntry> entries, int total)
        {
            Entries = entries;
            Total = total;
        }

        /// <summary>Entries without their text (see <see cref="HistoryStore.LoadText"/>).</summary>
        public IReadOnlyList<HistoryEntry> Entries { get; }
        /// <summary>How many entries matched before Skip/Take.</summary>
        public int Total { get; }
    }
}
