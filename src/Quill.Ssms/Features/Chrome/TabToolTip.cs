using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>What a query window's tab tooltip shows.</summary>
    internal sealed class TabToolTipInfo
    {
        /// <summary>The tab's whole caption (the tab shortens a long one).</summary>
        public string Title { get; set; }
        public bool Connected { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public string Login { get; set; }
        public string Spid { get; set; }
        /// <summary>The environment's name (Production, ...), or null when none is set for the connection.</summary>
        public string Environment { get; set; }
        public Color? EnvironmentColor { get; set; }
        /// <summary>The saved file, or null for an untitled window.</summary>
        public string File { get; set; }
        /// <summary>The first lines of the SQL, or null.</summary>
        public string Preview { get; set; }
    }

    /// <summary>
    /// A query window tab's tooltip: the tab's name, then the server and the database large (what a look at a tab
    /// is usually for), the environment, the login and session, the file, and the first lines of the SQL. Colors
    /// follow SSMS's theme.
    /// </summary>
    internal static class TabToolTip
    {
        private const string TemplateXaml =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ToolTip'>" +
            "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='4' " +
            "Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'><ContentPresenter /></Border></ControlTemplate>";

        private static ControlTemplate _template;

        public static ToolTip Create()
        {
            if (_template == null) _template = (ControlTemplate)XamlReader.Parse(TemplateXaml);
            return new ToolTip { Template = _template, HasDropShadow = false, Padding = new Thickness(12, 9, 14, 10) };
        }

        /// <summary>Fills <paramref name="tip"/> for <paramref name="info"/>, in the current theme's colors.</summary>
        public static void Fill(ToolTip tip, TabToolTipInfo info)
        {
            var t = TabTheme.Current();
            tip.Background = t.Header;
            tip.BorderBrush = t.Border;
            tip.Foreground = t.Text;
            tip.Content = Build(info, t);
        }

        public static FrameworkElement Build(TabToolTipInfo i, TabTheme t)
        {
            var root = new StackPanel { MaxWidth = 640 };
            TextElement.SetFontFamily(root, new FontFamily("Segoe UI"));
            TextElement.SetFontSize(root, 12);

            if (!string.IsNullOrWhiteSpace(i.Title))
                root.Children.Add(new TextBlock { Text = i.Title, Foreground = t.Strong, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 7) });

            if (i.Connected)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                AddRow(grid, t, "Server", i.Server, Badge(i, t));
                if (!string.IsNullOrEmpty(i.Database)) AddRow(grid, t, "Database", i.Database, null);
                root.Children.Add(grid);

                string login = string.IsNullOrEmpty(i.Login) ? "" : i.Login;
                if (!string.IsNullOrEmpty(i.Spid)) login += (login.Length > 0 ? "  ·  " : "") + "session " + i.Spid;
                if (login.Length > 0)
                    root.Children.Add(new TextBlock { Text = login, Foreground = t.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
            }
            else
            {
                root.Children.Add(new TextBlock { Text = "Not connected", Foreground = t.Muted, FontSize = 13 });
            }

            if (!string.IsNullOrEmpty(i.File))
                root.Children.Add(new TextBlock { Text = i.File, Foreground = t.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });

            if (!string.IsNullOrEmpty(i.Preview))
            {
                root.Children.Add(new Border { Height = 1, Background = t.Border, Margin = new Thickness(0, 9, 0, 8) });
                root.Children.Add(new TextBlock
                {
                    Text = i.Preview,
                    FontFamily = t.Mono,
                    FontSize = Math.Max(10.5, t.MonoSize - 1.5),
                    Foreground = t.Muted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            return root;
        }

        private static void AddRow(Grid grid, TabTheme t, string label, string value, UIElement after)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, Foreground = t.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 12, 0) };
            Grid.SetRow(name, row);
            grid.Children.Add(name);

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text = value, Foreground = t.Strong, FontSize = 15.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            if (after != null) line.Children.Add(after);
            Grid.SetRow(line, row);
            Grid.SetColumn(line, 1);
            grid.Children.Add(line);
        }

        /// <summary>The environment (Production, ...) as a small badge in its color, or null.</summary>
        private static UIElement Badge(TabToolTipInfo i, TabTheme t)
        {
            if (string.IsNullOrEmpty(i.Environment)) return null;
            var color = i.EnvironmentColor;
            var text = new TextBlock { Text = i.Environment, FontSize = 11, FontWeight = FontWeights.SemiBold };
            var badge = new Border
            {
                Child = text,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 2),
                Margin = new Thickness(10, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (color != null)
            {
                var c = color.Value;
                badge.Background = new SolidColorBrush(c);
                bool light = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 > 0.6;
                text.Foreground = light ? Brushes.Black : Brushes.White;
            }
            else
            {
                badge.BorderBrush = t.Border;
                badge.BorderThickness = new Thickness(1);
                text.Foreground = t.Muted;
            }
            return badge;
        }
    }
}
