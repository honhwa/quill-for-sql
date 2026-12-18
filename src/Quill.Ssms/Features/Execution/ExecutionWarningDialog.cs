using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Quill.Ssms.Features.Highlight;
using Quill.Ssms.Features.Tabs;
using Microsoft.VisualStudio.Shell.Interop;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>What the execution warning dialog shows.</summary>
    internal sealed class WarningRequest
    {
        public string EnvironmentName { get; set; } = "";
        /// <summary>CSS color name or #rrggbb from the environment definition ("" for none).</summary>
        public string EnvironmentColor { get; set; } = "";
        public string Server { get; set; } = "";
        public string Database { get; set; } = "";
        public string Document { get; set; } = "";
        public List<WarningItem> Items { get; } = new List<WarningItem>();
    }

    internal sealed class WarningItem
    {
        /// <summary>DELETE, UPDATE, TRUNCATE or DROP.</summary>
        public string Kind { get; set; } = "";
        /// <summary>1-based line in the document.</summary>
        public int Line { get; set; }
        /// <summary>The statement on one line, shortened.</summary>
        public string Statement { get; set; } = "";
        /// <summary>The whole statement, for the tooltip.</summary>
        public string FullStatement { get; set; } = "";
    }

    /// <summary>
    /// The modal "this script can destroy data" dialog, owned by SSMS's main window. Cancel is the default button
    /// (Enter and Esc both cancel); Execute has to be chosen on purpose (click or Alt+E).
    /// </summary>
    internal sealed class ExecutionWarningDialog : Window
    {
        private readonly Button _cancel;

        private ExecutionWarningDialog(WarningRequest request, TabTheme theme)
        {
            Title = "Quill - Execution warning";
            Width = 720;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            ThemeStyles.Apply(this, theme);

            var root = new DockPanel { LastChildFill = true };

            // Environment band: the color the user gave this environment, so production looks like production.
            var band = new Border { Background = new SolidColorBrush(EnvironmentColors.Parse(request.EnvironmentColor)), Padding = new Thickness(16, 10, 16, 10) };
            var bandText = EnvironmentColors.Readable(((SolidColorBrush)band.Background).Color);
            var bandLine = new TextBlock { Foreground = new SolidColorBrush(bandText), TextTrimming = TextTrimming.CharacterEllipsis };
            bandLine.Inlines.Add(new System.Windows.Documents.Run(string.IsNullOrEmpty(request.EnvironmentName) ? "(Not specified)" : request.EnvironmentName) { FontWeight = FontWeights.Bold, FontSize = 15 });
            bandLine.Inlines.Add(new System.Windows.Documents.Run("    " + Target(request)) { FontSize = 13 });
            band.Child = bandLine;
            DockPanel.SetDock(band, Dock.Top);
            root.Children.Add(band);

            // Buttons.
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 6, 16, 16) };
            var execute = new Button { Content = "_Execute", MinWidth = 96, MinHeight = 28, Margin = new Thickness(0, 0, 8, 0) };
            execute.Click += (s, e) => DialogResult = true;
            _cancel = new Button { Content = "Cancel", MinWidth = 96, MinHeight = 28, IsDefault = true, IsCancel = true };
            _cancel.SetResourceReference(StyleProperty, "Primary");
            buttons.Children.Add(execute);
            buttons.Children.Add(_cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            // Body: what was found.
            var body = new StackPanel { Margin = new Thickness(16, 12, 16, 8) };
            int n = request.Items.Count;
            body.Children.Add(new TextBlock
            {
                Text = $"{(string.IsNullOrEmpty(request.Document) ? "This script" : "\"" + request.Document + "\"")} contains {n} statement{(n == 1 ? "" : "s")} that can change or remove data. Execute anyway?",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 10),
            });

            var list = new StackPanel();
            foreach (var item in request.Items) list.Children.Add(Row(item, theme));
            body.Children.Add(new Border
            {
                Background = theme.Editor,
                BorderBrush = theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(0, 3, 0, 3),
                Child = new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            });
            body.Children.Add(new TextBlock
            {
                Text = "Statements between -- nowarn and -- endnowarn are not checked.",
                Foreground = theme.Muted,
                Margin = new Thickness(0, 8, 0, 0),
            });
            root.Children.Add(body);

            Content = root;
            Loaded += (s, e) => _cancel.Focus();
        }

        /// <summary>Shows the dialog (UI thread). True when the user chose Execute.</summary>
        public static bool Confirm(WarningRequest request)
        {
            var shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell));
            IntPtr owner = IntPtr.Zero;
            try
            {
                shell?.GetDialogOwnerHwnd(out owner);
            }
            catch (Exception ex)
            {
                Log.Write("Execution warning: GetDialogOwnerHwnd failed: " + ex.Message);
            }
            if (owner == IntPtr.Zero) owner = NativeMethods.MainWindow();

            bool modeless = false;
            try
            {
                var dialog = new ExecutionWarningDialog(request, TabTheme.Current());
                if (owner != IntPtr.Zero) new WindowInteropHelper(dialog).Owner = owner;
                else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                // The shell's convention around modal dialogs: no modeless UI (tool windows, other dialogs) meanwhile.
                modeless = shell != null && shell.EnableModeless(0) >= 0;
                return dialog.ShowDialog() == true;
            }
            catch (Exception ex)
            {
                // The question still has to be asked: fall back to a plain message box (No is the default).
                Log.Error("Execution warning dialog", ex);
                return MessageBox.Show(PlainText(request), "Quill - Execution warning", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            finally
            {
                if (modeless) shell.EnableModeless(1);
            }
        }

        private static string PlainText(WarningRequest r)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(string.IsNullOrEmpty(r.EnvironmentName) ? "(Not specified)" : r.EnvironmentName).Append(": ").AppendLine(Target(r)).AppendLine();
            foreach (var item in r.Items) sb.Append(item.Kind).Append(", line ").Append(item.Line).Append(": ").AppendLine(item.Statement);
            sb.AppendLine().Append("Execute anyway?");
            return sb.ToString();
        }

        private static string Target(WarningRequest r)
        {
            if (string.IsNullOrEmpty(r.Server)) return "not connected yet";
            return string.IsNullOrEmpty(r.Database) ? r.Server : r.Server + "." + r.Database;
        }

        private static UIElement Row(WarningItem item, TabTheme theme)
        {
            var grid = new Grid { Margin = new Thickness(8, 4, 8, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var kind = new TextBlock { Text = item.Kind, FontWeight = FontWeights.Bold, Foreground = theme.Error, VerticalAlignment = VerticalAlignment.Center };
            var line = new TextBlock { Text = "line " + item.Line, Foreground = theme.Muted, VerticalAlignment = VerticalAlignment.Center };
            var colors = SqlColors.For(((SolidColorBrush)theme.Editor).Color);
            var text = new TextBlock
            {
                FontFamily = theme.Mono,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (colors.Text != null) text.Foreground = colors.Text;
            colors.AddRuns(text.Inlines, item.Statement);
            if (!string.IsNullOrEmpty(item.FullStatement))
            {
                var full = new TextBlock { FontFamily = theme.Mono, MaxWidth = 900, TextWrapping = TextWrapping.Wrap };
                SqlColors.For(((SolidColorBrush)theme.Header).Color).AddRuns(full.Inlines, item.FullStatement);
                text.ToolTip = new ToolTip { Content = full, MaxWidth = 920 };
            }
            Grid.SetColumn(line, 1);
            Grid.SetColumn(text, 2);
            grid.Children.Add(kind);
            grid.Children.Add(line);
            grid.Children.Add(text);
            return grid;
        }
    }

    /// <summary>Environment colors (CSS names or #rrggbb) and readable text on top of them.</summary>
    internal static class EnvironmentColors
    {
        private static readonly Color Neutral = Color.FromRgb(0x5A, 0x5A, 0x5A);

        public static Color Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Neutral;
            try
            {
                if (ColorConverter.ConvertFromString(value.Trim()) is Color c) return Color.FromRgb(c.R, c.G, c.B);
            }
            catch (FormatException)
            {
                // not a color WPF knows
            }
            return Neutral;
        }

        /// <summary>Black or white, whichever contrasts more with the background (WCAG relative luminance).</summary>
        public static Color Readable(Color background)
        {
            double l = 0.2126 * Linear(background.R) + 0.7152 * Linear(background.G) + 0.0722 * Linear(background.B);
            double withWhite = 1.05 / (l + 0.05);
            double withBlack = (l + 0.05) / 0.05;
            return withBlack > withWhite ? Colors.Black : Colors.White;
        }

        private static double Linear(byte channel)
        {
            double c = channel / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
