using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;
using Quill.Core.Settings;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// Supplies the completion set that <see cref="CompletionController"/> prepared for a session. Sessions not
    /// started by Quill carry no prepared set, so this source adds nothing to them.
    /// </summary>
    [Export(typeof(ICompletionSourceProvider))]
    [ContentType("text")]
    [Name("Quill SQL completion")]
    internal sealed class QuillCompletionSourceProvider : ICompletionSourceProvider
    {
        public ICompletionSource TryCreateCompletionSource(ITextBuffer textBuffer) => new QuillCompletionSource();
    }

    internal sealed class QuillCompletionSource : ICompletionSource
    {
        public void AugmentCompletionSession(ICompletionSession session, IList<CompletionSet> completionSets)
        {
            try
            {
                if (session.Properties.TryGetProperty(typeof(QuillCompletionSet), out QuillCompletionSet set) && !completionSets.Contains(set))
                    completionSets.Add(set);
            }
            catch (Exception ex)
            {
                Log.Error("AugmentCompletionSession", ex);
            }
        }

        public void Dispose()
        {
        }
    }

    internal sealed class QuillCompletion : Completion
    {
        public QuillCompletion(CompletionItem item)
            : base(item.Label, item.InsertText, item.Description, Icons.For(item.Kind), item.Kind.ToString())
        {
            Item = item;
        }

        public CompletionItem Item { get; }
    }

    /// <summary>
    /// The list shown for one session. Filtering and ranking are Quill's own (CompletionMatcher), not the
    /// editor's prefix matching: camel humps ("soh"), word starts and contains.
    /// </summary>
    internal sealed class QuillCompletionSet : CompletionSet
    {
        private readonly List<QuillCompletion> _all;
        private readonly Dictionary<CompletionItem, QuillCompletion> _byItem = new Dictionary<CompletionItem, QuillCompletion>();
        private readonly CompletionCollection _visible = new CompletionCollection();
        private readonly CompletionSettings _settings;

        public QuillCompletionSet(ITrackingSpan applicableTo, List<QuillCompletion> all, CompletionSettings settings)
            : base("Quill", "Quill", applicableTo, Enumerable.Empty<Completion>(), Enumerable.Empty<Completion>())
        {
            _all = all;
            _settings = settings;
            foreach (var c in all) _byItem[c.Item] = c;
            Filter();
        }

        public override IList<Completion> Completions => _visible;

        /// <summary>A user arrow key moved the selection: from then on it counts as chosen.</summary>
        public bool UserNavigated { get; set; }

        /// <summary>The typed text the list is filtered by (a leading [ is ignored).</summary>
        public string Typed
        {
            get
            {
                var text = ApplicableTo.GetText(ApplicableTo.TextBuffer.CurrentSnapshot);
                return text.StartsWith("[", StringComparison.Ordinal) ? text.Substring(1) : text;
            }
        }

        public override void Filter()
        {
            var sorted = CompletionMatcher.FilterAndSort(_all.Select(c => c.Item), Typed, _settings);
            _visible.Reset(sorted.Select(i => (Completion)_byItem[i]));
        }

        public override void SelectBestMatch()
        {
            if (_visible.Count == 0)
            {
                SelectionStatus = new CompletionSelectionStatus(null, false, false);
                return;
            }
            string typed = Typed;
            var best = (QuillCompletion)_visible[0];
            int score = CompletionMatcher.Score(best.Item, typed, _settings);
            // A real match (exact, prefix, camel humps, word start) is selected; a "contains" match or an empty
            // prefix only highlights, so Enter and Tab keep their normal meaning.
            bool selected = typed.Length > 0 && score >= 0 && score <= 3;
            if (typed.Length == 0 && _settings.PreselectWhenInputExpected) selected = true;
            SelectionStatus = new CompletionSelectionStatus(best, selected, _visible.Count == 1);
        }

        public override void Recalculate()
        {
            Filter();
            SelectBestMatch();
        }

        /// <summary>Moves the selection by delta items (wrapping when cyclic navigation is on).</summary>
        public void Move(int delta)
        {
            int count = _visible.Count;
            if (count == 0) return;
            int index = SelectionStatus?.Completion != null ? _visible.IndexOf(SelectionStatus.Completion) : -1;
            int next;
            if (index < 0) next = delta > 0 ? 0 : count - 1;
            else
            {
                next = index + delta;
                if (_settings.CyclicNavigation && Math.Abs(delta) == 1)
                    next = (next % count + count) % count;
                else
                    next = Math.Max(0, Math.Min(count - 1, next));
            }
            UserNavigated = true;
            SelectionStatus = new CompletionSelectionStatus(_visible[next], true, count == 1);
        }

        /// <summary>Observable list that is replaced as a whole on each filter (one Reset notification).</summary>
        private sealed class CompletionCollection : ObservableCollection<Completion>
        {
            public void Reset(IEnumerable<Completion> items)
            {
                CheckReentrancy();
                Items.Clear();
                foreach (var i in items) Items.Add(i);
                OnPropertyChanged(new PropertyChangedEventArgs("Count"));
                OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
    }

    /// <summary>Small letter badges for the list, drawn in code so no image resources need to be shipped.</summary>
    internal static class Icons
    {
        private static readonly Dictionary<CompletionKind, ImageSource> Cache = new Dictionary<CompletionKind, ImageSource>();

        public static ImageSource For(CompletionKind kind)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(kind, out var image)) return image;
                try
                {
                    image = Create(kind);
                }
                catch (Exception ex)
                {
                    Log.Error("icon " + kind, ex);
                    image = null;
                }
                Cache[kind] = image;
                return image;
            }
        }

        private static ImageSource Create(CompletionKind kind)
        {
            string letter;
            Color color;
            switch (kind)
            {
                case CompletionKind.Table: letter = "T"; color = Color.FromRgb(0x3E, 0x82, 0xD6); break;
                case CompletionKind.View: letter = "V"; color = Color.FromRgb(0x2E, 0x9E, 0x96); break;
                case CompletionKind.Procedure: letter = "P"; color = Color.FromRgb(0xA8, 0x5C, 0xC8); break;
                case CompletionKind.ScalarFunction:
                case CompletionKind.TableFunction:
                case CompletionKind.BuiltinFunction: letter = "f"; color = Color.FromRgb(0xD0, 0x84, 0x30); break;
                case CompletionKind.Column: letter = "c"; color = Color.FromRgb(0x5C, 0x9E, 0x4C); break;
                case CompletionKind.Variable:
                case CompletionKind.Parameter: letter = "@"; color = Color.FromRgb(0xA8, 0x96, 0x2E); break;
                case CompletionKind.Schema: letter = "S"; color = Color.FromRgb(0x80, 0x80, 0x80); break;
                case CompletionKind.Database: letter = "D"; color = Color.FromRgb(0x9C, 0x56, 0x34); break;
                case CompletionKind.Join: letter = "J"; color = Color.FromRgb(0xD0, 0x52, 0x52); break;
                case CompletionKind.Alias: letter = "a"; color = Color.FromRgb(0x4A, 0x88, 0xA0); break;
                case CompletionKind.Cte:
                case CompletionKind.TempTable: letter = "#"; color = Color.FromRgb(0x62, 0x72, 0xD0); break;
                case CompletionKind.Synonym: letter = "N"; color = Color.FromRgb(0x70, 0x70, 0xB0); break;
                case CompletionKind.TableType: letter = "Y"; color = Color.FromRgb(0x50, 0x80, 0xB0); break;
                case CompletionKind.Trigger: letter = "G"; color = Color.FromRgb(0xB0, 0x60, 0x80); break;
                case CompletionKind.Snippet: letter = "s"; color = Color.FromRgb(0x1F, 0x8A, 0x70); break;
                case CompletionKind.Principal: letter = "U"; color = Color.FromRgb(0x6A, 0x8A, 0x3C); break;
                default: letter = "k"; color = Color.FromRgb(0x70, 0x70, 0x90); break;
            }
            var group = new DrawingGroup();
            var back = new SolidColorBrush(color);
            back.Freeze();
            group.Children.Add(new GeometryDrawing(back, null, new RectangleGeometry(new Rect(0, 0, 16, 16), 3, 3)));
            var text = new FormattedText(letter, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 11, Brushes.White, 1.0);
            var origin = new Point((16 - text.Width) / 2, (16 - text.Height) / 2);
            group.Children.Add(new GeometryDrawing(Brushes.White, null, text.BuildGeometry(origin)));
            group.Freeze();
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }
    }
}
