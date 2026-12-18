using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Quill.Settings.Ui
{
    /// <summary>A message box in the settings window's colors, called like <see cref="MessageBox"/>.</summary>
    internal sealed class MessageDialog : Window
    {
        private MessageBoxResult _result;

        private MessageDialog(string text, string title, MessageBoxButton buttons)
        {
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
            panel.Children.Add(new TextBlock { Text = text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            bool yesNo = buttons == MessageBoxButton.YesNo || buttons == MessageBoxButton.YesNoCancel;
            var first = Add(row, yesNo ? "_Yes" : "OK", yesNo ? MessageBoxResult.Yes : MessageBoxResult.OK);
            first.IsDefault = true;
            first.SetResourceReference(StyleProperty, "AccentButton");
            if (yesNo) Add(row, "_No", MessageBoxResult.No);
            if (buttons == MessageBoxButton.OKCancel || buttons == MessageBoxButton.YesNoCancel) Add(row, "Cancel", MessageBoxResult.Cancel);
            panel.Children.Add(row);
            Content = panel;

            // Closed without a button: the same as Esc.
            _result = buttons == MessageBoxButton.OK ? MessageBoxResult.OK : buttons == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.Cancel;
            Loaded += (s, e) =>
            {
                Theme.DarkTitleBar(this, Theme.IsDark);
                first.Focus();
            };
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };
        }

        private Button Add(Panel row, string text, MessageBoxResult result)
        {
            var b = new Button { Content = text, MinWidth = 86, Margin = new Thickness(row.Children.Count == 0 ? 0 : 8, 0, 0, 0) };
            b.Click += (s, e) =>
            {
                _result = result;
                Close();
            };
            row.Children.Add(b);
            return b;
        }

        public static MessageBoxResult Show(Window owner, string text, string title, MessageBoxButton buttons)
        {
            var d = new MessageDialog(text, title, buttons) { Owner = owner };
            d.ShowDialog();
            return d._result;
        }
    }
}
