using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;
using Quill.Core.Completion;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>An entry of the snippet list.</summary>
    internal sealed class SnippetItem : Observable
    {
        private readonly SnippetSession _session;

        public SnippetItem(Snippet snippet, SnippetSession session)
        {
            Snippet = snippet;
            _session = session;
        }

        public Snippet Snippet { get; }
        public string Shortcut => string.IsNullOrWhiteSpace(Snippet.Shortcut) ? "(no shortcut)" : Snippet.Shortcut;
        public string Description => Snippet.Description;
        public string Problem => _session.Problem(Snippet);
        public Visibility ProblemVisibility => Problem == null ? Visibility.Collapsed : Visibility.Visible;
        public void Refresh() => RaiseAll();
    }

    /// <summary>The snippets page: the list on the left, the selected snippet's shortcut, description and body on the right.</summary>
    public partial class SnippetsPage : UserControl
    {
        private static readonly EnumChoice[] Contexts =
        {
            new EnumChoice(SnippetContext.Statement, "Where a statement can start", null),
            new EnumChoice(SnippetContext.Expression, "In expressions (lists, conditions)", null),
            new EnumChoice(SnippetContext.Any, "Anywhere", null),
        };

        private SnippetSession _session;
        private TextEditor _body;
        private List<SnippetItem> _items = new List<SnippetItem>();
        private bool _loading;

        public SnippetsPage()
        {
            InitializeComponent();
            ContextBox.ItemsSource = Contexts;
        }

        /// <summary>Called once the window knows the editor font.</summary>
        internal void Init(string font, double size)
        {
            _body = SqlEditor.Create(false, font, size);
            _body.TextChanged += OnBody;
            BodyHost.Children.Add(_body);
        }

        internal SnippetSession Session
        {
            get => _session;
            set
            {
                if (_session != null) _session.Changed -= OnSessionChanged;
                _session = value;
                if (_session != null) _session.Changed += OnSessionChanged;
                Rebuild(null);
            }
        }

        private Snippet Current => (List.SelectedItem as SnippetItem)?.Snippet;

        private void OnSessionChanged(Snippet s)
        {
            if (s == null) Rebuild(Current);
            else
            {
                // The edited one, and any other with the same shortcut (a clash comes or goes).
                foreach (var i in _items) i.Refresh();
                UpdateProblem();
            }
        }

        private void Rebuild(Snippet select)
        {
            if (_session == null) return;
            var terms = FilterBox.Text.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            _items = _session.Snippets
                .Where(s => terms.All(t => (s.Shortcut + " " + s.Description + " " + s.Body).ToLowerInvariant().Contains(t)))
                .Select(s => new SnippetItem(s, _session))
                .ToList();
            List.ItemsSource = _items;
            List.SelectedItem = _items.FirstOrDefault(i => i.Snippet == select) ?? _items.FirstOrDefault();
            BuiltInNote.Visibility = _session.HasFile ? Visibility.Collapsed : Visibility.Visible;
            ShowCurrent();
        }

        /// <summary>Shows the snippets matching a search from the window's search box.</summary>
        internal void Filter(string text)
        {
            FilterBox.Text = text ?? "";
        }

        private void ShowCurrent()
        {
            var s = Current;
            _loading = true;
            Details.IsEnabled = s != null;
            NothingText.Visibility = s == null ? Visibility.Visible : Visibility.Collapsed;
            ShortcutBox.Text = s?.Shortcut ?? "";
            DescriptionBox.Text = s?.Description ?? "";
            ContextBox.SelectedItem = Contexts.FirstOrDefault(c => s != null && Equals(c.Value, s.Context));
            if (_body != null)
            {
                _body.Text = (s?.Body ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                _body.ScrollToHome();
            }
            _loading = false;
            DuplicateButton.IsEnabled = RemoveButton.IsEnabled = s != null;
            UpdateProblem();
        }

        private void UpdateProblem()
        {
            var problem = Current == null ? null : _session.Problem(Current);
            ProblemText.Text = problem ?? "";
            ProblemText.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Edited(Action<Snippet> change)
        {
            if (_loading || Current == null) return;
            change(Current);
            _session.Touch(Current);
        }

        private void OnPicked(object sender, SelectionChangedEventArgs e) => ShowCurrent();
        private void OnShortcut(object sender, TextChangedEventArgs e) => Edited(s => s.Shortcut = ShortcutBox.Text.Trim());
        private void OnDescription(object sender, TextChangedEventArgs e) => Edited(s => s.Description = DescriptionBox.Text);
        private void OnBody(object sender, EventArgs e) => Edited(s => s.Body = _body.Text.Replace("\r\n", "\n"));

        private void OnContext(object sender, SelectionChangedEventArgs e)
        {
            if (ContextBox.SelectedItem is EnumChoice c) Edited(s => s.Context = (SnippetContext)c.Value);
        }

        private void OnFilter(object sender, TextChangedEventArgs e)
        {
            FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Rebuild(Current);
        }

        private void OnFilterKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && FilterBox.Text.Length > 0)
            {
                FilterBox.Clear();
                e.Handled = true;
            }
        }

        private int InsertIndex => Current == null ? _session.Snippets.Count : _session.Snippets.IndexOf(Current) + 1;

        private void OnNew(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            FilterBox.Clear();
            var s = _session.Add(InsertIndex, new Snippet("", "", "$end$"));
            Rebuild(s);
            ShortcutBox.Focus();
        }

        private void OnDuplicate(object sender, RoutedEventArgs e)
        {
            var c = Current;
            if (c == null) return;
            var s = _session.Add(InsertIndex, new Snippet(c.Shortcut + "2", c.Description, c.Body, c.Context));
            Rebuild(s);
            ShortcutBox.Focus();
            ShortcutBox.SelectAll();
        }

        private void OnRemove(object sender, RoutedEventArgs e)
        {
            var c = Current;
            if (c == null) return;
            int index = _items.FindIndex(i => i.Snippet == c);
            _session.Remove(c);
            var next = _items.Where(i => i.Snippet != c).ElementAtOrDefault(Math.Max(0, index - 1));
            Rebuild(next?.Snippet);
        }
    }
}
