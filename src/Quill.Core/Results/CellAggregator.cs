using System;
using System.Collections.Generic;
using System.Globalization;

namespace Quill.Core.Results
{
    /// <summary>What the non-NULL cells of a selection turned out to be.</summary>
    public enum CellValueKind
    {
        /// <summary>No non-NULL cells.</summary>
        None,
        /// <summary>Every non-NULL cell is a number: SUM, AVG, MIN and MAX apply.</summary>
        Number,
        /// <summary>Every non-NULL cell is a date, time or datetimeoffset: MIN and MAX apply.</summary>
        Date,
        /// <summary>Anything else (including a mix of numbers and text): only COUNT and DISTINCT.</summary>
        Text,
    }

    /// <summary>The aggregates of a set of grid cells, as shown by the results summary bar.</summary>
    public sealed class CellAggregates
    {
        /// <summary>Cells looked at (NULL or not).</summary>
        public long CellCount { get; internal set; }
        public long NullCount { get; internal set; }
        /// <summary>Non-NULL cells, like SQL's COUNT(column).</summary>
        public long Count => CellCount - NullCount;
        /// <summary>Distinct non-NULL values (numbers by value, dates by instant, text by exact text).</summary>
        public long DistinctCount { get; internal set; }
        public CellValueKind Kind { get; internal set; }

        /// <summary>Set when the sum no longer fits a decimal: use the double values.</summary>
        public bool IsApproximate { get; internal set; }
        public decimal Sum { get; internal set; }
        public decimal Average { get; internal set; }
        public decimal Min { get; internal set; }
        public decimal Max { get; internal set; }
        public double SumApproximate { get; internal set; }
        public double AverageApproximate { get; internal set; }
        public double MinApproximate { get; internal set; }
        public double MaxApproximate { get; internal set; }

        /// <summary>Earliest and latest cell text for <see cref="CellValueKind.Date"/>, as the grid showed it.</summary>
        public string MinText { get; internal set; }
        public string MaxText { get; internal set; }

        /// <summary>The host stopped before the end of the selection (see <see cref="CellAggregator.Truncated"/>).</summary>
        public bool Truncated { get; internal set; }
    }

    /// <summary>
    /// Accumulates grid cells one at a time (no cell list is kept besides the distinct-value sets).
    /// Not thread-safe; hosts may run it on a background thread.
    /// </summary>
    public sealed class CellAggregator
    {
        /// <summary>The text SSMS shows for NULL.</summary>
        public const string NullText = "NULL";

        private readonly CultureInfo _culture;
        private long _cells;
        private long _nulls;
        private long _numbers;
        private long _dates;
        private bool _approximate;
        private decimal _sum;
        private double _sumApprox;
        private decimal _min = decimal.MaxValue;
        private decimal _max = decimal.MinValue;
        private double _minApprox = double.MaxValue;
        private double _maxApprox = double.MinValue;
        private DateTimeOffset _minDate = DateTimeOffset.MaxValue;
        private DateTimeOffset _maxDate = DateTimeOffset.MinValue;
        private string _minDateText;
        private string _maxDateText;
        private readonly HashSet<string> _distinctText = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<decimal> _distinctNumbers = new HashSet<decimal>();
        private readonly HashSet<double> _distinctApprox = new HashSet<double>();
        private readonly HashSet<DateTimeOffset> _distinctDates = new HashSet<DateTimeOffset>();

        /// <param name="culture">Second culture for numbers (after invariant); null = current culture.</param>
        public CellAggregator(CultureInfo culture = null)
        {
            _culture = culture ?? CultureInfo.CurrentCulture;
        }

        /// <summary>Set by the host when it stopped adding cells before the end of the selection.</summary>
        public bool Truncated { get; set; }

        public long CellCount => _cells;

        /// <summary>Adds a cell whose NULL-ness is unknown: null and the text "NULL" count as NULL.</summary>
        public void Add(string text) => Add(text, text == null || text == NullText);

        /// <summary>Adds a cell whose NULL-ness the host knows (so a 'NULL' string is a value).</summary>
        public void Add(string text, bool isNull)
        {
            _cells++;
            if (isNull || text == null)
            {
                _nulls++;
                return;
            }

            _distinctText.Add(text);
            if (CellValueParser.TryParseNumber(text, _culture, out decimal exact, out double approx, out bool isExact))
            {
                _numbers++;
                AddNumber(exact, approx, isExact);
            }
            else if (CellValueParser.TryParseDate(text, out DateTimeOffset date))
            {
                _dates++;
                _distinctDates.Add(date);
                if (date < _minDate || _minDateText == null)
                {
                    _minDate = date;
                    _minDateText = text.Trim();
                }
                if (date > _maxDate || _maxDateText == null)
                {
                    _maxDate = date;
                    _maxDateText = text.Trim();
                }
            }
        }

        private void AddNumber(decimal exact, double approx, bool isExact)
        {
            _sumApprox += approx;
            if (approx < _minApprox) _minApprox = approx;
            if (approx > _maxApprox) _maxApprox = approx;
            _distinctApprox.Add(approx);
            if (_approximate) return;
            if (!isExact)
            {
                _approximate = true;
                return;
            }
            try
            {
                _sum += exact;
            }
            catch (OverflowException)
            {
                _approximate = true;
                return;
            }
            if (exact < _min) _min = exact;
            if (exact > _max) _max = exact;
            _distinctNumbers.Add(exact);
        }

        public CellAggregates Result()
        {
            long count = _cells - _nulls;
            var r = new CellAggregates
            {
                CellCount = _cells,
                NullCount = _nulls,
                Truncated = Truncated,
            };
            if (count == 0)
            {
                r.Kind = CellValueKind.None;
                return r;
            }
            if (_numbers == count)
            {
                r.Kind = CellValueKind.Number;
                r.IsApproximate = _approximate;
                r.SumApproximate = _sumApprox;
                r.AverageApproximate = _sumApprox / count;
                r.MinApproximate = _minApprox;
                r.MaxApproximate = _maxApprox;
                if (_approximate)
                {
                    r.DistinctCount = _distinctApprox.Count;
                }
                else
                {
                    r.Sum = _sum;
                    r.Average = _sum / count;
                    r.Min = _min;
                    r.Max = _max;
                    r.DistinctCount = _distinctNumbers.Count;
                }
                return r;
            }
            if (_dates == count)
            {
                r.Kind = CellValueKind.Date;
                r.MinText = _minDateText;
                r.MaxText = _maxDateText;
                r.DistinctCount = _distinctDates.Count;
                return r;
            }
            r.Kind = CellValueKind.Text;
            r.DistinctCount = _distinctText.Count;
            return r;
        }
    }
}
