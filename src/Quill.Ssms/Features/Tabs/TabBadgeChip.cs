using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Quill.Core.Tabs;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// The label a tab name starts with (SP, EXEC, UPDATE ...; <see cref="TabNamer.SplitBadge"/>) as a small
    /// colored chip, for Quill's tab list: blue for what a script defines, green for EXEC, amber for UPDATE,
    /// INSERT and MERGE, red for DELETE and TRUNCATE. A tab itself can only show it as text.
    /// </summary>
    internal static class TabBadgeChip
    {
        public static Border Create(string badge, TabBadge kind, TabTheme t)
        {
            var color = ColorOf(kind, t.Dark);
            var text = new SolidColorBrush(color);
            text.Freeze();
            var fill = new SolidColorBrush(Color.FromArgb(t.Dark ? (byte)0x33 : (byte)0x1F, color.R, color.G, color.B));
            fill.Freeze();
            return new Border
            {
                Background = fill,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badge,
                    Foreground = text,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        /// <summary>The name with its chip before it, or just the name when it has no label.</summary>
        public static FrameworkElement WithName(string name, TextBlock text, TabTheme t)
        {
            if (!TabNamer.SplitBadge(name, out var badge, out var rest, out var kind))
            {
                text.Text = name;
                return text;
            }
            text.Text = rest;
            var line = new DockPanel { LastChildFill = true };
            var chip = Create(badge, kind, t);
            DockPanel.SetDock(chip, Dock.Left);
            line.Children.Add(chip);
            line.Children.Add(text);
            return line;
        }

        private static Color ColorOf(TabBadge kind, bool dark)
        {
            switch (kind)
            {
                case TabBadge.Runs: return dark ? Color.FromRgb(0x7E, 0xE7, 0x87) : Color.FromRgb(0x1A, 0x7F, 0x37);
                case TabBadge.Changes: return dark ? Color.FromRgb(0xE3, 0xB3, 0x41) : Color.FromRgb(0x9A, 0x67, 0x00);
                case TabBadge.Removes: return dark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xCF, 0x22, 0x2E);
                default: return dark ? Color.FromRgb(0x6C, 0xB6, 0xFF) : Color.FromRgb(0x0B, 0x5C, 0xAD);
            }
        }
    }
}
