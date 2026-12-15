using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Quill.Settings.Ui
{
    /// <summary>A small themed prompt for a name, checked as it is typed.</summary>
    internal sealed class InputDialog : Window
    {
        private readonly TextBox _box;
        private readonly TextBlock _error;
        private readonly Button _ok;
        private readonly CheckBox _check;
        private readonly Func<string, string> _validate;

        private InputDialog(string title, string label, string initial, Func<string, string> validate, string checkLabel = null, bool isChecked = false)
        {
            _validate = validate;
            Title = title;
            SizeToContent = SizeToContent.Height;
            Width = 420;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "Bg.Panel");
            SetResourceReference(ForegroundProperty, "Fg.Default");
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;

            var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6) });
            _box = new TextBox { Text = initial ?? "" };
            _box.TextChanged += (s, e) => Check();
            panel.Children.Add(_box);
            _error = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
            _error.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Error");
            panel.Children.Add(_error);
            if (checkLabel != null)
            {
                _check = new CheckBox { Content = checkLabel, IsChecked = isChecked, Margin = new Thickness(0, 4, 0, 0) };
                panel.Children.Add(_check);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _ok = new Button { Content = "OK", Width = 86, IsDefault = true };
            _ok.SetResourceReference(StyleProperty, "AccentButton");
            _ok.Click += (s, e) =>
            {
                if (Check()) DialogResult = true;
            };
            var cancel = new Button { Content = "Cancel", Width = 86, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;

            Loaded += (s, e) =>
            {
                Theme.DarkTitleBar(this, Theme.IsDark);
                _box.Focus();
                _box.SelectAll();
                Check();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) DialogResult = false;
            };
        }

        public string Value => _box.Text.Trim();

        private bool Check()
        {
            string problem = _validate?.Invoke(_box.Text);
            _error.Text = problem ?? "";
            _ok.IsEnabled = problem == null;
            return problem == null;
        }

        /// <summary>The name entered, or null when cancelled.</summary>
        public static string Ask(Window owner, string title, string label, string initial, Func<string, string> validate)
        {
            var d = new InputDialog(title, label, initial, validate) { Owner = owner };
            return d.ShowDialog() == true ? d.Value : null;
        }

        /// <summary>The name entered, or null when cancelled, with a check box under it (its state comes back in isChecked).</summary>
        public static string Ask(Window owner, string title, string label, string initial, Func<string, string> validate, string checkLabel, ref bool isChecked)
        {
            var d = new InputDialog(title, label, initial, validate, checkLabel, isChecked) { Owner = owner };
            if (d.ShowDialog() != true) return null;
            isChecked = d._check.IsChecked == true;
            return d.Value;
        }
    }
}
