using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// A setting's help text, laid out from light markup in its description: each line is a paragraph, a line that
    /// starts with "- " is a bullet, and **text** is a term in bold. Its color comes from TextElement.Foreground.
    /// </summary>
    internal sealed class HelpText : StackPanel
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(HelpText), new PropertyMetadata(null, (d, e) => ((HelpText)d).Build()));

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        /// <summary>The text without its markup, on one line: for tooltips and search.</summary>
        public static string Plain(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? l.Substring(2) : l);
            return string.Join(" ", lines).Replace("**", "");
        }

        private void Build()
        {
            Children.Clear();
            string text = Text;
            if (string.IsNullOrEmpty(text)) return;
            bool first = true, lastBullet = false;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                bool bullet = line.StartsWith("- ", StringComparison.Ordinal);
                var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
                AddInlines(block, bullet ? line.Substring(2) : line);
                // Bullets sit close together; paragraphs get a little more room.
                double top = first ? 0 : bullet && lastBullet ? 2 : 5;
                if (bullet)
                {
                    var row = new Grid { Margin = new Thickness(2, top, 0, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(new TextBlock { Text = "•" });
                    Grid.SetColumn(block, 1);
                    row.Children.Add(block);
                    Children.Add(row);
                }
                else
                {
                    block.Margin = new Thickness(0, top, 0, 0);
                    Children.Add(block);
                }
                first = false;
                lastBullet = bullet;
            }
        }

        private static void AddInlines(TextBlock block, string line)
        {
            string[] parts = line.Split(new[] { "**" }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                var run = new Run(parts[i]);
                if (i % 2 == 1)
                {
                    run.FontWeight = FontWeights.SemiBold;
                    run.SetResourceReference(TextElement.ForegroundProperty, "Fg.Default");
                }
                block.Inlines.Add(run);
            }
        }
    }
}
