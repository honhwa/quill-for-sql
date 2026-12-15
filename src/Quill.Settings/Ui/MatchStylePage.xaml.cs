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
using System.Windows.Threading;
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
        private bool _pasted;
        private DispatcherTimer _findSoon;
        private readonly Border[] _dots;
        private readonly TextBlock[] _nums;
        private readonly TextBlock[] _titles;

        public MatchStylePage()
        {
            InitializeComponent();
            _dots = new[] { Dot1, Dot2, Dot3 };
            _nums = new[] { Num1, Num2, Num3 };
            _titles = new[] { Title1, Title2, Title3 };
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
            DataObject.AddPastingHandler(_sample.TextArea, (s, e) => _pasted = true);
            ShowOutcome();
        }

        /// <summary>
        /// The page opens, or another profile opens in the bar above it: Quill starts from that one. Settings found from
        /// another profile are found again from this one.
        /// </summary>
        public void Refresh()
        {
            _start = Host.OpenProfileName;
            if (_outcome != null && !Same(_start, _outcomeStart) && _sample.Text == _outcomeSql) FindSoon();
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

        /// <summary>Finds the settings shortly: after a paste, or when Quill is to start from another profile. A search already running stops first.</summary>
        private void FindSoon()
        {
            if (_findSoon == null)
            {
                _findSoon = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
                _findSoon.Tick += (s, e) =>
                {
                    if (!IsVisible)
                    {
                        // Another page opened meanwhile (saving a new profile does): this page looks again when it is back.
                        _findSoon.Stop();
                        return;
                    }
                    if (_cancel != null)
                    {
                        _cancel.Cancel(); // and look again on a later tick, once it has stopped
                        return;
                    }
                    _findSoon.Stop();
                    Find();
                };
            }
            _findSoon.Stop();
            _findSoon.Start();
        }

        private void SetRunning(bool running)
        {
            FindButton.IsEnabled = !running;
            CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            Progress.Value = 0;
            Progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            SaveNewButton.IsEnabled = !running;
            UpdateButton.IsEnabled = !running;
            UpdateSteps();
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
            UpdateButton.Content = "Apply to " + (_outcomeStart ?? _start ?? "the profile");
            UpdateButton.ToolTip = $"Change these settings in {_outcomeStart ?? _start}. They show as unsaved changes on the Formatting page until you save.";
            bool canSave = o != null && o.Settings.Count > 0;
            SaveButtons.Visibility = canSave ? Visibility.Visible : Visibility.Collapsed;
            ShowLayout.IsEnabled = o != null;
            UpdateSteps();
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
            Add(Heading("Good to know", 0));
            foreach (var line in new[]
            {
                "Use SQL you wrote, or laid out by hand the way you like it.",
                $"The more kinds of statement you paste, the more settings Quill can match. Settings your SQL doesn't show keep their values from {_start ?? "the profile"}.",
                "If your SQL isn't consistent, the way it is written most wins, and the setting is marked as mixed.",
                "Nothing changes until you save.",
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
            if (!string.IsNullOrEmpty(s.Def.Description)) item.ToolTip = new TextBlock { Text = HelpText.Plain(s.Def.Description), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
            return item;
        }

        private enum StepState { Later, Now, Done }

        /// <summary>Paste, find, save: which step is done, which is next, and what each says now.</summary>
        private void UpdateSteps()
        {
            if (_sample == null) return;
            bool hasSql = !string.IsNullOrWhiteSpace(_sample.Text);
            var o = _outcome;
            bool running = _cancel != null;
            bool edited = o != null && _sample.Text != _outcomeSql;
            bool found = o != null && !running && !edited && Same(_start, _outcomeStart) && o.Result.Statements > 0;
            int n = o?.Settings.Count ?? 0;
            string start = _start ?? "the profile";

            Step(0, hasSql ? StepState.Done : StepState.Now);
            Detail1.Text = hasSql
                ? "Add more if you like: different kinds of statement match more settings."
                : "Into the box on the right. A few statements of different kinds work best: a SELECT with joins, an UPDATE, a CASE.";

            var find = !hasSql ? StepState.Later : found ? StepState.Done : StepState.Now;
            Step(1, find);
            Detail2.Text = running ? "Trying Quill's settings against your SQL..."
                : edited ? "Your SQL changed. Find them again to include the change."
                : found && n > 0 ? (n == 1 ? "Found 1 setting to change. It's listed below." : $"Found {n} settings to change. They're listed below.")
                : $"Quill starts from the {start} profile and changes what your SQL lays out differently. It starts by itself when you paste.";
            FindButton.Content = found ? "Find again" : "Find my settings";
            if (find == StepState.Now && !running) FindButton.SetResourceReference(StyleProperty, "AccentButton");
            else FindButton.ClearValue(StyleProperty);

            Step(2, found && n > 0 ? StepState.Now : found ? StepState.Done : StepState.Later);
            Detail3.Text = found && n == 0 ? $"Nothing to save: {start} lays out your SQL this way already."
                : o != null && n > 0 ? $"Look them over, then save them as a new profile to format with, or apply them to {_outcomeStart ?? start}."
                : $"A new profile to format with, or changes to {start}.";
        }

        private void Step(int i, StepState state)
        {
            _nums[i].Text = state == StepState.Done ? "\uE73E" : (i + 1).ToString();
            if (state == StepState.Done) _nums[i].FontFamily = new FontFamily("Segoe MDL2 Assets");
            else _nums[i].ClearValue(TextBlock.FontFamilyProperty);
            _dots[i].SetResourceReference(Border.BackgroundProperty, state == StepState.Now ? "Accent" : state == StepState.Done ? "Accent.Soft" : "Bg.Input");
            _nums[i].SetResourceReference(TextBlock.ForegroundProperty, state == StepState.Now ? "Fg.OnAccent" : state == StepState.Done ? "Accent" : "Fg.Muted");
            _titles[i].SetResourceReference(TextBlock.ForegroundProperty, state == StepState.Later ? "Fg.Muted" : "Fg.Strong");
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

        private void OnSampleEdited(object sender, EventArgs e)
        {
            Placeholder.Visibility = _sample.Document.TextLength == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_pasted)
            {
                _pasted = false;
                FindSoon();
            }
            UpdateSteps();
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
            FindSoon();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _findSoon?.Stop();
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
