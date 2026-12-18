using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// Colors for Quill's tab windows, dark or light after the SQL editor's background (the same test the settings
    /// window uses), so they match SSMS's theme without the version-specific shell theming assemblies.
    /// </summary>
    internal sealed class TabTheme
    {
        public bool Dark { get; private set; }
        public Brush Window { get; private set; }
        public Brush Header { get; private set; }
        public Brush Border { get; private set; }
        public Brush Text { get; private set; }
        public Brush Strong { get; private set; }
        public Brush Muted { get; private set; }
        public Brush Faint { get; private set; }
        public Brush Accent { get; private set; }
        public Brush OnAccent { get; private set; }
        public Brush Selected { get; private set; }
        public Brush Hover { get; private set; }
        public Brush Input { get; private set; }
        public Brush Match { get; private set; }
        public Brush Warning { get; private set; }
        public Brush Error { get; private set; }
        public Brush Editor { get; private set; }
        public FontFamily Mono { get; private set; } = new FontFamily("Cascadia Mono, Consolas");
        public double MonoSize { get; private set; } = 12.5;

        public static TabTheme Current()
        {
            bool dark = true;
            Color? editor = null;
            var t = new TabTheme();
            try
            {
                var view = QuillPackage.GetFilter(QuillPackage.GetActiveTextView())?.WpfView;
                if (view?.Background is SolidColorBrush background)
                {
                    var c = background.Color;
                    dark = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 < 0.5;
                    if (c.A == 255) editor = c;
                }
                else dark = DarkWithoutEditor();
                var text = view?.FormattedLineSource?.DefaultTextProperties;
                if (text != null)
                {
                    t.Mono = text.Typeface.FontFamily;
                    t.MonoSize = Math.Max(10, Math.Min(18, text.FontRenderingEmSize));
                }
            }
            catch (Exception)
            {
                // Dark, the SSMS default.
            }
            t.Dark = dark;
            t.Window = B(dark ? "#252526" : "#FFFFFF");
            t.Header = B(dark ? "#2D2D30" : "#F3F3F3");
            t.Border = B(dark ? "#3F3F46" : "#CCCEDB");
            t.Text = B(dark ? "#E6E6E6" : "#1E1E1E");
            t.Strong = B(dark ? "#FFFFFF" : "#000000");
            t.Muted = B(dark ? "#A6A6A6" : "#555555");
            t.Faint = B(dark ? "#7A7A7A" : "#8A8A8A");
            t.Accent = B(dark ? "#3794FF" : "#0063B1");
            t.OnAccent = B("#FFFFFF");
            t.Selected = B(dark ? "#094771" : "#CCE4F7");
            t.Hover = B(dark ? "#2A2D2E" : "#EEF5FC");
            t.Input = B(dark ? "#1E1E1E" : "#FFFFFF");
            t.Match = B(dark ? "#613214" : "#FFE28A");
            t.Warning = B(dark ? "#E2B93B" : "#9A6A00");
            t.Error = B(dark ? "#F48771" : "#C42B1C");
            t.Editor = editor.HasValue ? Frozen(new SolidColorBrush(editor.Value)) : B(dark ? "#1E1E1E" : "#FFFFFF");
            return t;
        }

        /// <summary>
        /// No query window to look at (a notification at startup): the last editor seen, else the shell's own window
        /// color, which Visual Studio keeps in the application's resources. Dark when neither is known.
        /// </summary>
        private static bool DarkWithoutEditor()
        {
            var c = Highlight.EditorPalette.Background ?? (Application.Current?.TryFindResource("VsBrush.Window") as SolidColorBrush)?.Color;
            return c == null || (0.2126 * c.Value.R + 0.7152 * c.Value.G + 0.0722 * c.Value.B) / 255 < 0.5;
        }

        private static SolidColorBrush Frozen(SolidColorBrush b)
        {
            b.Freeze();
            return b;
        }

        private static SolidColorBrush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        /// <summary>A flat button in the theme's colors.</summary>
        public Button Button(string text, bool accent = false)
        {
            var label = new TextBlock { Text = text, Foreground = accent ? OnAccent : Text };
            var border = new Border
            {
                Background = accent ? Accent : Header,
                BorderBrush = accent ? Accent : Border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 4, 12, 4),
                CornerRadius = new CornerRadius(3),
                Child = label,
            };
            var b = new Button { Template = ButtonTemplate(), Content = border, Cursor = Cursors.Hand, Focusable = true };
            b.MouseEnter += (s, e) => border.Opacity = 0.85;
            b.MouseLeave += (s, e) => border.Opacity = 1;
            return b;
        }

        /// <summary>A borderless button with a Segoe MDL2 Assets glyph and a few words, quiet until pointed at (like the close X).</summary>
        public Button ToolButton(string glyph, string text, string tooltip)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = Muted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 7, 0),
            };
            var label = new TextBlock { Text = text, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(icon);
            line.Children.Add(label);
            var border = new Border { Background = Brushes.Transparent, Height = 28, Padding = new Thickness(9, 0, 10, 0), CornerRadius = new CornerRadius(3), Child = line };
            var b = new Button { Template = ButtonTemplate(), Content = border, Cursor = Cursors.Hand, Focusable = false, ToolTip = tooltip };
            b.MouseEnter += (s, e) =>
            {
                if (!b.IsEnabled) return;
                border.Background = Hover;
                icon.Foreground = label.Foreground = Strong;
            };
            b.MouseLeave += (s, e) =>
            {
                border.Background = Brushes.Transparent;
                icon.Foreground = label.Foreground = Muted;
            };
            b.IsEnabledChanged += (s, e) => line.Opacity = b.IsEnabled ? 1 : 0.45;
            return b;
        }

        /// <summary>A small borderless button with a Segoe MDL2 Assets glyph (the list's close X).</summary>
        public Button IconButton(string glyph, string tooltip)
        {
            var label = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 11,
                Foreground = Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var border = new Border { Background = Brushes.Transparent, Width = 30, Height = 28, CornerRadius = new CornerRadius(3), Child = label };
            var b = new Button { Template = ButtonTemplate(), Content = border, Cursor = Cursors.Hand, Focusable = false, ToolTip = tooltip };
            b.MouseEnter += (s, e) =>
            {
                border.Background = Hover;
                label.Foreground = Strong;
            };
            b.MouseLeave += (s, e) =>
            {
                border.Background = Brushes.Transparent;
                label.Foreground = Muted;
            };
            return b;
        }

        private static ControlTemplate _buttonTemplate;

        private static ControlTemplate ButtonTemplate()
        {
            if (_buttonTemplate != null) return _buttonTemplate;
            var t = new ControlTemplate(typeof(Button));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            _buttonTemplate = t;
            return t;
        }

        /// <summary>Owns <paramref name="window"/> by SSMS's main window.</summary>
        public static void OwnBySsms(Window window)
        {
            try
            {
                var main = Application.Current?.MainWindow;
                if (main != null && !ReferenceEquals(main, window)) window.Owner = main;
                else
                {
                    var shell = QuillHost.Services?.Get<Microsoft.VisualStudio.Shell.Interop.IVsUIShell>(typeof(Microsoft.VisualStudio.Shell.Interop.SVsUIShell));
                    if (shell != null && shell.GetDialogOwnerHwnd(out IntPtr hwnd) >= 0 && hwnd != IntPtr.Zero)
                        new WindowInteropHelper(window).Owner = hwnd;
                }
            }
            catch (Exception)
            {
                // Unowned: still works, may hide behind SSMS.
            }
        }
    }

    /// <summary>Tab context menu > Rename Tab...: the name, or empty for the automatic name again.</summary>
    internal sealed class RenameTabDialog : Window
    {
        private readonly TextBox _name;
        private bool _ok;

        private RenameTabDialog(string current, TabTheme theme)
        {
            Title = "Rename Tab";
            ThemeStyles.TitleBar(this, theme);
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = theme.Window;
            Foreground = theme.Text;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;

            var panel = new StackPanel { Margin = new Thickness(16, 14, 16, 14), Width = 360 };
            panel.Children.Add(new TextBlock { Text = "Tab name", Foreground = theme.Muted, Margin = new Thickness(0, 0, 0, 5) });
            _name = new TextBox
            {
                Text = current ?? "",
                Padding = new Thickness(5, 4, 5, 4),
                Background = theme.Input,
                Foreground = theme.Text,
                CaretBrush = theme.Text,
                BorderBrush = theme.Border,
                SelectionBrush = theme.Selected,
            };
            panel.Children.Add(_name);
            panel.Children.Add(new TextBlock
            {
                Text = "Empty: the name follows the SQL again.",
                Foreground = theme.Faint,
                Margin = new Thickness(0, 5, 0, 12),
                TextWrapping = TextWrapping.Wrap,
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = theme.Button("OK", accent: true);
            ok.IsDefault = true;
            ok.Click += (s, e) =>
            {
                _ok = true;
                Close();
            };
            var cancel = theme.Button("Cancel");
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += (s, e) => Close();
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) =>
            {
                _name.Focus();
                _name.SelectAll();
            };
        }

        /// <summary>The new name ("" for the automatic name), or null when cancelled.</summary>
        public static string Ask(string current, Window owner = null)
        {
            var dialog = new RenameTabDialog(current, TabTheme.Current());
            if (owner != null) dialog.Owner = owner;
            else TabTheme.OwnBySsms(dialog);
            dialog.ShowDialog();
            return dialog._ok ? dialog._name.Text.Trim() : null;
        }
    }
}
