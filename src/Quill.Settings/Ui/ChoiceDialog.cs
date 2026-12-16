using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Quill.Settings.Ui
{
    /// <summary>A small themed dialog of check boxes, each with a line saying what it means (export and import).</summary>
    internal sealed class ChoiceDialog : Window
    {
        internal sealed class Choice
        {
            public string Label;
            /// <summary>A muted line under the label; null for none.</summary>
            public string Detail;
            public bool Checked = true;
            public bool Enabled = true;
            public object Tag;
            internal CheckBox Box;
        }

        private readonly List<Choice> _choices;
        private readonly Button _ok;

        private ChoiceDialog(string title, string intro, List<Choice> choices, string note, string okText)
        {
            _choices = choices;
            Title = title;
            SizeToContent = SizeToContent.Height;
            Width = 460;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "Bg.Panel");
            SetResourceReference(ForegroundProperty, "Fg.Default");
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;

            var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            if (!string.IsNullOrEmpty(intro))
                panel.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

            var list = new StackPanel();
            foreach (var c in choices)
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = c.Label, TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrEmpty(c.Detail))
                {
                    var detail = new TextBlock { Text = c.Detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
                    detail.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
                    content.Children.Add(detail);
                }
                c.Box = new CheckBox { Content = content, IsChecked = c.Checked && c.Enabled, IsEnabled = c.Enabled, Margin = new Thickness(0, 0, 0, 8) };
                c.Box.Checked += (s, e) => Update();
                c.Box.Unchecked += (s, e) => Update();
                list.Children.Add(c.Box);
            }
            panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            if (!string.IsNullOrEmpty(note))
            {
                var text = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
                text.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Muted");
                panel.Children.Add(text);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            _ok = new Button { Content = okText, MinWidth = 86, Padding = new Thickness(12, 4, 12, 4), IsDefault = true };
            _ok.SetResourceReference(StyleProperty, "AccentButton");
            _ok.Click += (s, e) => DialogResult = true;
            var cancel = new Button { Content = "Cancel", MinWidth = 86, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;

            Loaded += (s, e) =>
            {
                Theme.DarkTitleBar(this, Theme.IsDark);
                Update();
                _ok.Focus();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) DialogResult = false;
            };
        }

        private void Update() => _ok.IsEnabled = _choices.Any(c => c.Box.IsChecked == true);

        /// <summary>The choices ticked, or null when cancelled.</summary>
        public static List<Choice> Ask(Window owner, string title, string intro, List<Choice> choices, string note, string okText)
        {
            var d = new ChoiceDialog(title, intro, choices, note, okText) { Owner = owner };
            return d.ShowDialog() == true ? choices.Where(c => c.Box.IsChecked == true).ToList() : null;
        }
    }
}
