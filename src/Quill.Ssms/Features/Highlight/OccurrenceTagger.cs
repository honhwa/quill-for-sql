using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;

namespace Quill.Ssms.Features.Highlight
{
    /// <summary>
    /// The marker Quill paints behind every occurrence of the identifier at the caret: a subtle translucent
    /// blue-grey that reads on both light and dark editor themes. Adjustable in Tools > Options > Fonts and Colors
    /// ("Quill Highlighted Reference").
    /// </summary>
    [Export(typeof(EditorFormatDefinition))]
    [Name(FormatName)]
    [UserVisible(true)]
    internal sealed class OccurrenceFormatDefinition : MarkerFormatDefinition
    {
        public const string FormatName = "Quill/HighlightedReference";

        public OccurrenceFormatDefinition()
        {
            DisplayName = "Quill Highlighted Reference";
            // The marker manager prefers BackgroundColor over Fill (and draws it at 80% opacity), and BackgroundColor
            // is what Fonts and Colors edits, so this is the only colour set.
            BackgroundColor = Color.FromArgb(0x60, 0x7F, 0x9F, 0xBF);
            ZOrder = 5;
        }
    }

    /// <summary>
    /// Highlight occurrences (completion.highlightOccurrences). Created for every editable text view, but only
    /// computes in views Quill attached its command filter to (SQL editors).
    /// </summary>
    [Export(typeof(IViewTaggerProvider))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    [TagType(typeof(TextMarkerTag))]
    internal sealed class OccurrenceTaggerProvider : IViewTaggerProvider
    {
        public OccurrenceTaggerProvider()
        {
            AssemblyResolver.Register();
        }

        public ITagger<T> CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag
        {
            try
            {
                if (OccurrenceTagger.Disabled || textView == null || buffer == null || textView.TextBuffer != buffer) return null;
                return textView.Properties.GetOrCreateSingletonProperty(typeof(OccurrenceTagger), () => new OccurrenceTagger(textView)) as ITagger<T>;
            }
            catch (Exception ex)
            {
                OccurrenceTagger.Fail("create", ex);
                return null;
            }
        }
    }

    /// <summary>
    /// Recomputes about 250 ms after the caret stops (or the text changes) on a snapshot, off the UI thread, and
    /// tags the result when the caret is still where it was. Two or more occurrences are needed to show anything.
    /// </summary>
    internal sealed class OccurrenceTagger : ITagger<TextMarkerTag>
    {
        private static readonly TextMarkerTag Tag = new TextMarkerTag(OccurrenceFormatDefinition.FormatName);
        private static readonly NormalizedSnapshotSpanCollection Empty = new NormalizedSnapshotSpanCollection();

        private readonly ITextView _view;
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _timer;
        private NormalizedSnapshotSpanCollection _spans = Empty;
        private int _generation;
        private bool _closed;

        /// <summary>Set after an unexpected failure: highlighting stays off for the rest of the session.</summary>
        internal static bool Disabled { get; private set; }

        public OccurrenceTagger(ITextView view)
        {
            _view = view;
            _dispatcher = (view as IWpfTextView)?.VisualElement.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += OnTick;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.TextBuffer.Changed += OnTextChanged;
            _view.Closed += OnClosed;
        }

        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

        public IEnumerable<ITagSpan<TextMarkerTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var current = _spans;
            if (current.Count == 0 || spans.Count == 0) yield break;
            var snapshot = spans[0].Snapshot;
            if (current[0].Snapshot != snapshot)
            {
                // Edits clear the highlights; a different snapshot here is a request racing with that.
                if (current[0].Snapshot.TextBuffer != snapshot.TextBuffer) yield break;
                current = new NormalizedSnapshotSpanCollection(current.Select(s => s.TranslateTo(snapshot, SpanTrackingMode.EdgeExclusive)));
            }
            foreach (var span in current)
                if (spans.IntersectsWith(new NormalizedSnapshotSpanCollection(span))) yield return new TagSpan<TextMarkerTag>(span, Tag);
        }

        // ---------------------------------------------------------------- events

        private bool IsSql => _view.Properties.ContainsProperty(typeof(SqlCommandFilter));

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            if (_closed || Disabled || !IsSql) return;
            try
            {
                // Off the highlighted identifier: clear now rather than after the delay.
                int caret = e.NewPosition.BufferPosition.Position;
                var current = _spans;
                if (current.Count > 0 && (current[0].Snapshot != e.NewPosition.BufferPosition.Snapshot || !current.Any(s => s.Start.Position <= caret && caret <= s.End.Position)))
                    Set(Empty);
                Restart();
            }
            catch (Exception ex)
            {
                Fail("caret", ex);
            }
        }

        private void OnTextChanged(object sender, TextContentChangedEventArgs e)
        {
            if (_closed || Disabled || !IsSql) return;
            Set(Empty);
            Restart();
        }

        private void Restart()
        {
            _generation++;
            _timer.Stop();
            _timer.Start();
        }

        private void OnTick(object sender, EventArgs e)
        {
            _timer.Stop();
            if (_closed || Disabled) return;
            try
            {
                Compute();
            }
            catch (Exception ex)
            {
                Fail("compute", ex);
            }
        }

        private void Compute()
        {
            if (!_view.Properties.TryGetProperty(typeof(SqlCommandFilter), out SqlCommandFilter filter))
            {
                Set(Empty);
                return;
            }
            var engine = QuillHost.Engine;
            var settings = engine.Settings.Completion;
            if (!settings.Enabled || !settings.HighlightOccurrences)
            {
                Set(Empty);
                return;
            }
            var point = _view.Caret.Position.BufferPosition;
            var snapshot = point.Snapshot;
            int caret = point.Position;
            if (!NearIdentifier(snapshot, caret))
            {
                Set(Empty);
                return;
            }

            string text = snapshot.GetText();
            ICompletionMetadata md = null;
            try
            {
                md = filter.Completion?.MetadataFor(text, caret);
                // Read on the UI thread; the background work only uses the cached model.
                _ = md?.Current;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("occurrences-metadata", "Highlight occurrences: no database metadata (" + ex.Message + "); columns are matched by name");
                md = null;
            }

            int generation = _generation;
            Task.Run(() =>
            {
                IReadOnlyList<Quill.Core.TextSpan> found;
                try
                {
                    found = engine.OccurrencesAt(text, caret, md);
                }
                catch (Exception ex)
                {
                    _dispatcher.BeginInvoke((Action)(() => Fail("analysis", ex)));
                    return;
                }
                _dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
                {
                    try
                    {
                        if (_closed || generation != _generation || _view.TextBuffer.CurrentSnapshot != snapshot) return;
                        if (found.Count < 2)
                        {
                            Set(Empty);
                            return;
                        }
                        Set(new NormalizedSnapshotSpanCollection(snapshot, found.Select(s => new Span(s.Start, s.Length))));
                    }
                    catch (Exception ex)
                    {
                        Fail("apply", ex);
                    }
                }));
            });
        }

        /// <summary>Cheap pre-check: an identifier character (or a closing bracket) touches the caret.</summary>
        private static bool NearIdentifier(ITextSnapshot snapshot, int caret)
        {
            bool Word(int i) => i >= 0 && i < snapshot.Length && (char.IsLetterOrDigit(snapshot[i]) || snapshot[i] == '_' || snapshot[i] == '@' || snapshot[i] == '#' || snapshot[i] == '$' || snapshot[i] == ']' || snapshot[i] == '[' || snapshot[i] == '"');
            return Word(caret) || Word(caret - 1);
        }

        private void Set(NormalizedSnapshotSpanCollection spans)
        {
            var old = _spans;
            if (old.Count == 0 && spans.Count == 0) return;
            _spans = spans;
            var handler = TagsChanged;
            if (handler == null) return;
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            handler(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _closed = true;
            _timer.Stop();
            _timer.Tick -= OnTick;
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.TextBuffer.Changed -= OnTextChanged;
            _view.Closed -= OnClosed;
        }

        /// <summary>Logs the first failure and switches highlighting off; SSMS itself is never affected.</summary>
        internal static void Fail(string what, Exception ex)
        {
            if (Disabled) return;
            Disabled = true;
            Log.Error("highlight occurrences (" + what + "), now off for this session", ex);
        }
    }
}
