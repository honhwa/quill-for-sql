using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using Quill.Core.Formatting;
using Quill.Core.Settings;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>What the "Match my style" page needs from the window.</summary>
    internal interface IMatchHost
    {
        OptionCatalog FormatCatalog { get; }
        IReadOnlyList<string> ProfileNames();
        /// <summary>The profile open on the Formatting page.</summary>
        string OpenProfileName { get; }
        /// <summary>A profile's options: the open one with its unsaved changes, another as saved; null when it cannot be read.</summary>
        FormatProfile ProfileFor(string name);
        QuillSettings CurrentSettings();
        void SaveAsNewProfile(FormatProfile learned, string sql);
        void UpdateProfile(string name, FormatProfile learned, string sql);
        void ShowStatus(string text, bool error = false);
    }

    /// <summary>
    /// "Match my style": the user pastes SQL laid out their way, and StyleLearner finds the formatting settings that
    /// lay it out the same. The result is saved as a new profile, or into the starting one.
    /// </summary>
    public partial class MatchStylePage : UserControl
    {
        private TextEditor _sample;
        private TextEditor _layout;
        private CancellationTokenSource _cancel;
        private MatchOutcome _outcome;
        private string _outcomeStart;
        private string _outcomeSql;
        private string _start;
        private bool _startPicked;
        private bool _loadingStart;

        public MatchStylePage()
        {
            InitializeComponent();
        }

        internal IMatchHost Host { get; set; }

        /// <summary>Finding settings in the background (the screenshot mode waits for it).</summary>
        public bool IsBusy => _cancel != null;

        public void Init(string fontFamily, double fontSize)
        {
            _sample = SqlEditor.Create(false, fontFamily, fontSize);
            _layout = SqlEditor.Create(true, fontFamily, fontSize);
            _layout.Visibility = Visibility.Collapsed;
            EditorHost.Children.Insert(0, _sample);
            EditorHost.Children.Insert(1, _layout);
            _sample.TextChanged += OnSampleEdited;
            _sample.PreviewKeyDown += OnEditorKey;
            ShowOutcome();
        }

        /// <summary>The page opens: the profiles may have changed, and the start follows the open profile until one is picked.</summary>
        public void Refresh()
        {
            var names = Host.ProfileNames().ToList();
            string pick = (_startPicked ? names.FirstOrDefault(n => Same(n, _start)) : null)
                ?? names.FirstOrDefault(n => Same(n, Host.OpenProfileName)) ?? names.FirstOrDefault();
            _loadingStart = true;
            StartBox.ItemsSource = names;
            StartBox.SelectedItem = pick;
            _loadingStart = false;
            _start = pick;
            ShowOutcome();
        }

        /// <summary>Puts SQL in the box (the screenshot mode).</summary>
        public void SetSample(string sql) => _sample.Text = sql ?? "";

        public void ShowLayoutView() => ShowLayout.IsChecked = true;

        // ---------------------------------------------------------------- finding the settings

        private void OnFind(object sender, RoutedEventArgs e) => Find();

        public async void Find()
        {
            if (_cancel != null || Host == null) return;
            string sql = _sample.Text;
            if (string.IsNullOrWhiteSpace(sql))
            {
                Host.ShowStatus("Paste some SQL first. The more kinds of statement, the more settings Quill can match.");
                return;
            }
            var start = Host.ProfileFor(_start);
            if (start == null) return;
            start = start.Clone();
            var settings = Host.CurrentSettings();
            var catalog = Host.FormatCatalog;
            string startName = _start;
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            var progress = new Progress<double>(v => Progress.Value = v);
            SetRunning(true);
            try
            {
                var outcome = await Task.Run(() => StyleMatch.Run(catalog, start, settings, sql, token, progress));
                _outcome = outcome;
                _outcomeStart = startName;
                _outcomeSql = sql;
                Host.ShowStatus(outcome.Settings.Count == 0 ? $"Your SQL matches {startName} already." : "Found the settings. Look them over, then save them.");
            }
            catch (OperationCanceledException)
            {
                Host.ShowStatus("Stopped.");
            }
            catch (Exception ex)
            {
                Host.ShowStatus("Could not match your style: " + ex.Message, error: true);
            }
            finally
            {
                _cancel.Dispose();
                _cancel = null;
                SetRunning(false);
                ShowOutcome();
            }
        }

        private void OnCancel(object sender, RoutedEventArgs e) => _cancel?.Cancel();

        private void SetRunning(bool running)
        {
            FindButton.IsEnabled = !running;
            StartBox.IsEnabled = !running;
            CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            Progress.Value = 0;
            Progress.Visibility = running ? Visibility.Visible : Visibility.Hidden;
            SaveNewButton.IsEnabled = !running;
            UpdateButton.IsEnabled = !running;
        }

        private void OnEditorKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Find();
                e.Handled = true;
            }
        }

        // ---------------------------------------------------------------- the results

        /// <summary>The results changed, or what they were found from: draws the list, the views and the buttons.</summary>
        private void ShowOutcome()
        {
            if (_sample == null) return;
            Placeholder.Visibility = _sample.Document.TextLength == 0 ? Visibility.Visible : Visibility.Collapsed;
            Results.Children.Clear();
            var o = _outcome;
            bool stale = o != null && (_sample.Text != _outcomeSql || !Same(_start, _outcomeStart));
            UpdateButton.Content = "Update " + (_outcomeStart ?? _start ?? "the profile");
            UpdateButton.ToolTip = $"Change these settings in {_outcomeStart}. They show as unsaved changes on the Formatting page until you save.";
            bool canSave = o != null && o.Settings.Count > 0;
            SaveBar.Visibility = canSave ? Visibility.Visible : Visibility.Collapsed;
            ShowLayout.IsEnabled = o != null;
            if (o == null)
            {
                ShowLayout.IsChecked = false;
                ShowSample.IsChecked = true;
                Legend.Visibility = Visibility.Collapsed;
                Mark(_sample, null);
                ShowHowItWorks();
                return;
            }

            SqlEditor.SetTextKeepingScroll(_layout, o.Formatted);
            Mark(_sample, stale ? null : o.SampleLines);
            Mark(_layout, o.FormattedLines);
            Legend.Visibility = o.SampleLines.Count > 0 && (!stale || ShowLayout.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

            if (stale)
                Add(Paragraph(_sample.Text != _outcomeSql
                    ? "Your SQL changed since. Find my settings again to include the change."
                    : $"These were found starting from {_outcomeStart}. Find my settings again to start from {_start}.", "Marker.Dirty", top: 0, bottom: 12));

            int n = o.Settings.Count;
            var r = o.Result;
            if (r.Statements == 0)
            {
                Add(Heading("Nothing to match", 0));
                Add(Paragraph("Quill found no statement it could read in your SQL.", "Fg.Muted"));
            }
            else
            {
                Add(Heading(n == 0 ? $"{_outcomeStart} matches already" : n == 1 ? "1 setting to change" : $"{n} settings to change", 0));
                int lines = o.SampleLines.Count;
                if (lines == 0)
                    Add(Paragraph(n == 0 ? "Quill already lays out your SQL just as you wrote it." : "With these, Quill lays out your SQL just as you wrote it.", "Fg.Good"));
                else
                    Add(Paragraph((lines == 1 ? "1 line still differs" : $"{lines} lines still differ") +
                        ": no setting lays them out your way. They are marked in your SQL.", "Fg.Muted"));
                int mixed = o.Settings.Count(s => s.Mixed);
                if (mixed > 0)
                    Add(Paragraph($"Your SQL isn't consistent about {(mixed == 1 ? "1 of them" : mixed + " of them")}: the way it is written most wins.", "Fg.Muted"));
            }

            // Left out first: a batch Quill can't read is easy to miss at the end of a long list.
            foreach (var p in r.Problems)
                Add(Paragraph(Capital(p.Message) + (p.Message.EndsWith(".") ? "" : ".") + " Quill can't read that batch, so it was left out.", "Fg.Error"));

            if (n > 0)
            {
                var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var s in o.Settings) list.Children.Add(SettingItem(s));
                Add(list);
            }

            if (r.Statements > 0 && r.NotCovered.Count > 0)
            {
                Add(Heading("Not in your SQL", 18));
                Add(Paragraph(Sentence(r.NotCovered.Select(StyleAreas.Describe).ToList()) +
                    $". Their settings stay as in {_outcomeStart}: paste some and find again to match them too.", "Fg.Muted"));
            }

        }

        private void ShowHowItWorks()
        {
            Add(Heading("How it works", 0));
            foreach (var line in new[]
            {
                "Paste SQL you wrote, or laid out by hand the way you like it.",
                "Find my settings tries Quill's formatting settings until its layout matches yours. Nothing changes until you save.",
                "The more kinds of statement you paste, the more settings it can match. Settings your SQL doesn't show keep the starting profile's values.",
                "If your SQL isn't consistent, the way it is written most wins, and the setting is marked as mixed.",
            })
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var dot = new TextBlock { Text = "•", Margin = new Thickness(2, 0, 9, 0) };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(Paragraph(line, "Fg.Muted", bottom: 0));
                Add(row);
            }
        }

        private static FrameworkElement SettingItem(MatchedSetting s)
        {
            var panel = new StackPanel();
            var where = new TextBlock { Text = s.Def.Breadcrumb, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            where.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
            panel.Children.Add(where);
            var label = new TextBlock { Text = s.Def.Label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Default");
            panel.Children.Add(label);

            var values = new TextBlock { TextWrapping = TextWrapping.Wrap };
            values.Inlines.Add(Run(s.From, "Fg.Muted"));
            values.Inlines.Add(Run("  →  ", "Fg.Faint"));
            var to = Run(s.To, "Accent");
            to.FontWeight = FontWeights.SemiBold;
            values.Inlines.Add(to);
            if (s.Evidence != null)
            {
                values.Inlines.Add(Run("    ", "Fg.Faint"));
                if (s.Mixed)
                {
                    var icon = Run(" ", "Marker.Dirty");
                    icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
                    icon.FontSize = 10.5;
                    values.Inlines.Add(icon);
                }
                values.Inlines.Add(Run(s.Evidence, s.Mixed ? "Marker.Dirty" : "Fg.Faint"));
            }
            panel.Children.Add(values);

            var item = new Border { Padding = new Thickness(0, 8, 0, 9), BorderThickness = new Thickness(0, 0, 0, 1), Child = panel, Background = Brushes.Transparent };
            item.SetResourceReference(Border.BorderBrushProperty, "Border.Default");
            if (!string.IsNullOrEmpty(s.Def.Description)) item.ToolTip = new TextBlock { Text = s.Def.Description, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
            return item;
        }

        private void Add(UIElement e) => Results.Children.Add(e);

        private static TextBlock Heading(string text, double top)
        {
            var t = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4), TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Strong");
            return t;
        }

        private static TextBlock Paragraph(string text, string brush, double top = 0, double bottom = 6)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, bottom) };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        private static Run Run(string text, string brush)
        {
            var r = new Run(text);
            r.SetResourceReference(TextElement.ForegroundProperty, brush);
            return r;
        }

        private static string Sentence(List<string> parts)
        {
            if (parts.Count == 0) return "";
            string s = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];
            return Capital(s);
        }

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        private static void Mark(TextEditor editor, HashSet<int> lines) =>
            SqlEditor.Highlights(editor).Set(new HashSet<int>(), lines ?? new HashSet<int>(), editor.TextArea.TextView);

        // ---------------------------------------------------------------- saving

        private void OnSaveNew(object sender, RoutedEventArgs e)
        {
            if (_outcome == null) return;
            var learned = _outcome.Profile.Clone();
            learned.Description = $"Found from your SQL by Match my style, starting from {_outcomeStart}.";
            Host.SaveAsNewProfile(learned, _outcomeSql);
        }

        private void OnUpdate(object sender, RoutedEventArgs e)
        {
            if (_outcome == null) return;
            Host.UpdateProfile(_outcomeStart, _outcome.Profile.Clone(), _outcomeSql);
        }

        // ---------------------------------------------------------------- the SQL box

        private void OnStartPicked(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingStart || !(StartBox.SelectedItem is string name)) return;
            _start = name;
            _startPicked = true;
            ShowOutcome();
        }

        private void OnSampleEdited(object sender, EventArgs e)
        {
            Placeholder.Visibility = _sample.Document.TextLength == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_outcome == null) return;
            // Line numbers moved: the marks would be on the wrong lines. Redraw once when it goes stale.
            if (_sample.Text != _outcomeSql && SqlEditor.Highlights(_sample).ImpactCount > 0) ShowOutcome();
            else if (_sample.Text == _outcomeSql) ShowOutcome();
        }

        private void OnViewChanged(object sender, RoutedEventArgs e)
        {
            if (_sample == null) return;
            bool layout = ShowLayout.IsChecked == true;
            _sample.Visibility = layout ? Visibility.Collapsed : Visibility.Visible;
            _layout.Visibility = layout ? Visibility.Visible : Visibility.Collapsed;
            Placeholder.Visibility = !layout && _sample.Document.TextLength == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_outcome != null) ShowOutcome();
        }

        private void OnPaste(object sender, RoutedEventArgs e)
        {
            string text = null;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                // Clipboard busy: nothing to paste.
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                Host.ShowStatus("The clipboard has no text.");
                return;
            }
            ShowSample.IsChecked = true;
            var doc = _sample.Document;
            string sep = doc.TextLength == 0 ? "" : doc.Text.EndsWith("\n\n") || doc.Text.EndsWith("\r\n\r\n") ? "" : doc.Text.EndsWith("\n") ? "\n" : "\n\n";
            doc.Insert(doc.TextLength, sep + text);
            _sample.ScrollToEnd();
            _sample.Focus();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _cancel?.Cancel();
            _outcome = null;
            _outcomeSql = null;
            _outcomeStart = null;
            _sample.Text = "";
            _layout.Text = "";
            ShowSample.IsChecked = true;
            ShowOutcome();
            _sample.Focus();
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
