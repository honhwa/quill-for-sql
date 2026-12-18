using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>A question with a yes and a Cancel in the theme's colors. Cancel is the default (Enter and Esc).</summary>
    internal sealed class ConfirmDialog : Window
    {
        private ConfirmDialog(TabTheme theme, string title, string question, string detail, string yes)
        {
            Title = title;
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            UseLayoutRounding = true;
            ThemeStyles.Apply(this, theme);

            var panel = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            panel.Children.Add(new TextBlock { Text = question, FontSize = 14, Foreground = theme.Strong, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(detail))
                panel.Children.Add(new TextBlock { Text = detail, Foreground = theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var ok = new Button { Content = yes, MinWidth = 90, Padding = new Thickness(12, 2, 12, 2) };
            ok.Click += (s, e) => DialogResult = true;
            var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(8, 0, 0, 0), IsDefault = true, IsCancel = true };
            cancel.SetResourceReference(StyleProperty, "Primary");
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) => cancel.Focus();
        }

        /// <summary>True when <paramref name="yes"/> was chosen.</summary>
        public static bool Ask(Window owner, string title, string question, string detail, string yes) =>
            new ConfirmDialog(TabTheme.Current(), title, question, detail, yes) { Owner = owner }.ShowDialog() == true;
    }
}
