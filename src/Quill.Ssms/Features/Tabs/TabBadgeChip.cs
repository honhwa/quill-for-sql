using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Quill.Core.Tabs;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// What a window's SQL does (<see cref="TabSummary.Tags"/>: SP, DELETE, EXEC, SELECT ...) as small colored
    /// tags, for Quill's tab list: blue for what a script defines, red for DROP, DELETE and TRUNCATE, amber for
    /// UPDATE, INSERT and MERGE, green for EXEC, gray for SELECT. A tab itself can only show its name as text.
    /// </summary>
    internal static class TabBadgeChip
    {
        public static Border Create(string label, TabTheme t)
        {
            var color = ColorOf(TabNamer.KindOf(label), t.Dark);
            var text = new SolidColorBrush(color);
            text.Freeze();
            var fill = new SolidColorBrush(Color.FromArgb(t.Dark ? (byte)0x30 : (byte)0x1C, color.R, color.G, color.B));
            fill.Freeze();
            return new Border
            {
                Background = fill,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = text,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        /// <summary>
        /// The environment (when the connection has one with a color) as a solid chip in its color, then the tags;
        /// null for neither.
        /// </summary>
        public static StackPanel Tags(IReadOnlyList<string> tags, TabTheme t, string environment = null, Color? environmentColor = null)
        {
            bool env = !string.IsNullOrEmpty(environment) && environmentColor != null;
            if (!env && (tags == null || tags.Count == 0)) return null;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            if (env) panel.Children.Add(Environment(environment, environmentColor.Value));
            if (tags != null) foreach (var tag in tags) panel.Children.Add(Create(tag, t));
            return panel;
        }

        /// <summary>An environment's name on its color (solid, so it reads apart from the tags), in black or white text.</summary>
        public static Border Environment(string name, Color color)
        {
            var fill = new SolidColorBrush(color);
            fill.Freeze();
            return new Border
            {
                Background = fill,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Environment: " + name,
                Child = new TextBlock
                {
                    Text = name,
                    Foreground = TextOn(color) == Colors.Black ? Brushes.Black : Brushes.White,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        /// <summary>Black or white, whichever reads on <paramref name="fill"/>.</summary>
        public static Color TextOn(Color fill) =>
            (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255 > 0.6 ? Colors.Black : Colors.White;

        /// <summary>The name to show beside the tags: without its label (SP GetOrders -> GetOrders), unless the user named it.</summary>
        public static string ShownName(TabRecord r)
        {
            string name = string.IsNullOrEmpty(r.Name) ? r.SsmsName : r.Name;
            if (r.CustomName == null && r.TagList.Length > 0 && TabNamer.SplitBadge(name, out _, out var rest, out _)) return rest;
            return name ?? "";
        }

        private static Color ColorOf(TabBadge kind, bool dark)
        {
            switch (kind)
            {
                case TabBadge.Runs: return dark ? Color.FromRgb(0x7E, 0xE7, 0x87) : Color.FromRgb(0x1A, 0x7F, 0x37);
                case TabBadge.Changes: return dark ? Color.FromRgb(0xE3, 0xB3, 0x41) : Color.FromRgb(0x9A, 0x67, 0x00);
                case TabBadge.Removes: return dark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xCF, 0x22, 0x2E);
                case TabBadge.Reads: return dark ? Color.FromRgb(0xA8, 0xB1, 0xBD) : Color.FromRgb(0x57, 0x60, 0x6A);
                default: return dark ? Color.FromRgb(0x6C, 0xB6, 0xFF) : Color.FromRgb(0x0B, 0x5C, 0xAD);
            }
        }
    }
}
