using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Quill.Ssms.Features.Tabs;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>What a notification shows.</summary>
    internal sealed class ToastContent
    {
        public string Title { get; set; } = "";
        /// <summary>Color of the bar on the left (outcome: green, red, gray; amber for a reminder).</summary>
        public Color Accent { get; set; } = Color.FromRgb(0x1E, 0x88, 0xE5);
        /// <summary>Plain lines under the title (document, server.database).</summary>
        public List<string> Lines { get; } = new List<string>();
        /// <summary>Error text, shown in red; null for none.</summary>
        public string Error { get; set; }
        /// <summary>Open transaction reminder, shown in an amber box; null for none.</summary>
        public string Reminder { get; set; }
        /// <summary>A small link at the bottom right (Settings), or null; <see cref="OnLink"/> runs on a click and the note closes.</summary>
        public string LinkText { get; set; }
        public string LinkToolTip { get; set; }
        public Action OnLink { get; set; }
        /// <summary>Seconds before it hides itself (paused while the mouse is over it); 0 keeps it until closed.</summary>
        public int DurationSeconds { get; set; } = 7;
    }

    /// <summary>
    /// A small non-modal notification in the bottom-right corner of the screen SSMS is on. It never takes the focus,
    /// stays above other windows, stacks above earlier ones, hides itself after a few seconds, and a click on it runs
    /// the click action (bring SSMS and the query window to the front).
    /// </summary>
    internal sealed class NotificationToast : Window
    {
        private const double Gap = 12;
        private static readonly List<NotificationToast> Open = new List<NotificationToast>();

        private readonly Action _onClick;
        private readonly DispatcherTimer _timer;
        private readonly IntPtr _screenOf;
        private bool _placed;

        private NotificationToast(ToastContent content, Action onClick, IntPtr screenOf)
        {
            _onClick = onClick;
            _screenOf = screenOf;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.Height;
            Width = 380;
            Left = -32000;
            Top = -32000;
            var theme = TabTheme.Current();
            ThemeStyles.Apply(this, theme);
            Background = theme.Header;
            BorderBrush = theme.Dark ? theme.Faint : theme.Border;
            BorderThickness = new Thickness(1);
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;
            UseLayoutRounding = true;
            Cursor = Cursors.Hand;
            Title = "Quill";

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var accent = new Border { Background = new SolidColorBrush(content.Accent) };
            grid.Children.Add(accent);

            var body = new StackPanel { Margin = new Thickness(12, 10, 4, 10) };
            body.Children.Add(new TextBlock { Text = content.Title, Foreground = theme.Strong, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock lastLine = null;
            foreach (var line in content.Lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                lastLine = new TextBlock { Text = line, Foreground = theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
                body.Children.Add(lastLine);
            }
            if (!string.IsNullOrEmpty(content.LinkText) && content.OnLink != null)
            {
                var link = Link(content.LinkText, content.LinkToolTip, content.OnLink, theme);
                if (lastLine != null)
                {
                    // On the last line, at its right end.
                    body.Children.Remove(lastLine);
                    var row = new DockPanel { LastChildFill = true, Margin = lastLine.Margin };
                    lastLine.Margin = new Thickness(0);
                    DockPanel.SetDock(link, Dock.Right);
                    row.Children.Add(link);
                    row.Children.Add(lastLine);
                    body.Children.Add(row);
                }
                else
                {
                    link.HorizontalAlignment = HorizontalAlignment.Right;
                    body.Children.Add(link);
                }
            }
            if (!string.IsNullOrEmpty(content.Error))
            {
                body.Children.Add(new TextBlock
                {
                    Text = content.Error,
                    Foreground = theme.Error,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 48,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }
            if (!string.IsNullOrEmpty(content.Reminder))
            {
                body.Children.Add(new Border
                {
                    Background = new SolidColorBrush(theme.Dark ? Color.FromRgb(0x42, 0x38, 0x1A) : Color.FromRgb(0xFF, 0xF4, 0xCC)),
                    BorderBrush = theme.Dark ? theme.Warning : new SolidColorBrush(Color.FromRgb(0xF2, 0xC0, 0x37)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 6, 0, 0),
                    Child = new TextBlock { Text = content.Reminder, TextWrapping = TextWrapping.Wrap },
                });
            }
            Grid.SetColumn(body, 1);
            grid.Children.Add(body);

            var close = new TextBlock
            {
                Text = "×",
                FontSize = 16,
                Foreground = theme.Muted,
                Padding = new Thickness(8, 2, 8, 4),
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Arrow,
                ToolTip = "Close",
                Background = Brushes.Transparent,
            };
            close.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Close();
            };
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);

            Content = grid;

            if (content.DurationSeconds > 0)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(content.DurationSeconds) };
                _timer.Tick += (s, e) => Close();
                MouseEnter += (s, e) => _timer.Stop();
                MouseLeave += (s, e) => _timer.Start();
            }
            MouseLeftButtonUp += OnClicked;
            // Shown off screen first; placed once it has rendered and its height is known.
            ContentRendered += (s, e) =>
            {
                _placed = true;
                Reflow();
                _timer?.Start();
            };
            Closed += (s, e) =>
            {
                _timer?.Stop();
                Open.Remove(this);
                Reflow();
            };
        }

        private TextBlock Link(string text, string toolTip, Action onClick, TabTheme theme)
        {
            var link = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = theme.Accent,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Cursor = Cursors.Hand,
                ToolTip = toolTip,
                Background = Brushes.Transparent,
            };
            link.MouseEnter += (s, e) => link.TextDecorations = TextDecorations.Underline;
            link.MouseLeave += (s, e) => link.TextDecorations = null;
            link.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true; // not the note's own click
                Close();
                try
                {
                    onClick();
                }
                catch (Exception ex)
                {
                    Log.Error("Notification link", ex);
                }
            };
            return link;
        }

        /// <summary>Shows a notification (UI thread). <paramref name="screenOf"/> picks the monitor (SSMS's main window).</summary>
        public static void Show(ToastContent content, Action onClick, IntPtr screenOf)
        {
            var toast = new NotificationToast(content, onClick, screenOf);
            Open.Add(toast);
            toast.Show();
        }

        private void OnClicked(object sender, MouseButtonEventArgs e)
        {
            if (e.Handled) return;
            e.Handled = true;
            Close();
            try
            {
                _onClick?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("notification click", ex);
            }
        }

        /// <summary>Places the open notifications from the bottom-right corner upwards, oldest at the bottom.</summary>
        private static void Reflow()
        {
            double bottom = double.NaN;
            foreach (var toast in Open)
            {
                if (!toast._placed) continue;
                var area = toast.WorkAreaInDips();
                if (double.IsNaN(bottom)) bottom = area.Bottom - Gap;
                toast.Left = area.Right - toast.ActualWidth - Gap;
                toast.Top = bottom - toast.ActualHeight;
                bottom = toast.Top - 8;
            }
        }

        /// <summary>The work area of SSMS's monitor in this window's device-independent units.</summary>
        private Rect WorkAreaInDips()
        {
            var work = SystemParameters.WorkArea;
            var px = NativeMethods.WorkArea(_screenOf);
            var source = PresentationSource.FromVisual(this);
            if (px.HasValue && source?.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformFromDevice;
                var r = px.Value;
                var topLeft = m.Transform(new Point(r.Left, r.Top));
                var bottomRight = m.Transform(new Point(r.Right, r.Bottom));
                work = new Rect(topLeft, bottomRight);
            }
            return work;
        }
    }
}
