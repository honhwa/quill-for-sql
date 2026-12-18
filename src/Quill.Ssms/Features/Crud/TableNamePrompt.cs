using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Quill.Ssms.Features.Tabs;
using Microsoft.VisualStudio.Shell.Interop;

namespace Quill.Ssms.Features.Crud
{
    /// <summary>
    /// A small modal WPF prompt for "schema.table", used when Generate CRUD Procedures finds no name at the caret.
    /// Built in code (no XAML), owned by the SSMS main window.
    /// </summary>
    internal static class TableNamePrompt
    {
        /// <summary>The typed name, or null when cancelled.</summary>
        public static string Ask(string initial, string database)
        {
            var theme = TabTheme.Current();
            var label = new TextBlock
            {
                Text = string.IsNullOrEmpty(database) ? "Table (schema.table):" : $"Table in {database} (schema.table):",
                Foreground = theme.Muted,
                Margin = new Thickness(0, 0, 0, 6),
            };
            var box = new TextBox { Text = initial ?? "", MinWidth = 360, MinHeight = 28 };
            box.SetResourceReference(FrameworkElement.StyleProperty, "Field");
            var ok = new Button { Content = "Generate", IsDefault = true, MinWidth = 90, MinHeight = 28, Margin = new Thickness(0, 0, 8, 0) };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, MinHeight = 28 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(label);
            panel.Children.Add(box);
            panel.Children.Add(buttons);

            var window = new Window
            {
                Title = "Quill - Generate CRUD Procedures",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12.5,
                UseLayoutRounding = true,
                Content = panel,
                SizeToContent = SizeToContent.WidthAndHeight,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            ThemeStyles.Apply(window, theme);
            ok.Click += (s, e) => window.DialogResult = true;
            window.Loaded += (s, e) =>
            {
                box.Focus();
                box.SelectAll();
            };

            var shell = QuillHost.Services?.Get<IVsUIShell>(typeof(SVsUIShell));
            try
            {
                if (shell != null && shell.GetDialogOwnerHwnd(out IntPtr owner) >= 0 && owner != IntPtr.Zero)
                    new WindowInteropHelper(window).Owner = owner;
                else
                    window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                shell?.EnableModeless(0);
                return window.ShowDialog() == true ? box.Text.Trim() : null;
            }
            finally
            {
                shell?.EnableModeless(1);
            }
        }
    }
}
