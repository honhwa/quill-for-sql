using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Quill.Settings.Model;

namespace Quill.Settings.Ui
{
    /// <summary>
    /// A text box that offers values as you type: a list under it, filtered by the text (values that start with it
    /// first, then those that contain it), each with where it came from. Down and Up move through the list, Enter
    /// or Tab takes the highlighted value, Esc closes it. Free text is always allowed.
    /// </summary>
    internal sealed class SuggestBox : Grid
    {
        private readonly Func<IReadOnlyList<Suggestion>> _source;
        private readonly Popup _popup;
        private readonly ListBox _list;
        private Window _window;
        private bool _picking;

        public SuggestBox(Func<IReadOnlyList<Suggestion>> source)
        {
            _source = source;
            Box = new TextBox();
            Children.Add(Box);

            _list = new ListBox { Focusable = false, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, MaxHeight = 260 };
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 2, 0, 0), Padding = new Thickness(3), Child = _list };
            border.SetResourceReference(Border.BackgroundProperty, "Bg.Popup");
            border.SetResourceReference(Border.BorderBrushProperty, "Border.Input");
            _popup = new Popup
            {
                PlacementTarget = Box,
                Placement = PlacementMode.Bottom,
                AllowsTransparency = true,
                StaysOpen = true,
                Focusable = false,
                Child = border,
            };
            Children.Add(_popup);

            Box.TextChanged += (s, e) =>
            {
                if (!_picking && Box.IsKeyboardFocusWithin) Refresh();
            };
            Box.GotKeyboardFocus += (s, e) => Refresh();
            Box.LostKeyboardFocus += (s, e) => Close();
            Box.PreviewKeyDown += OnKey;
            Loaded += (s, e) => Attach();
            Unloaded += (s, e) =>
            {
                Close();
                Detach();
            };
        }

        /// <summary>The text box itself: its Text, and TextChanged for the value.</summary>
        public TextBox Box { get; }

        private TextBlock _placeholder;

        /// <summary>Faint text shown while the box is empty (what blank means), or null for none.</summary>
        public string Placeholder
        {
            get => _placeholder?.Text;
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    if (_placeholder != null) _placeholder.Visibility = Visibility.Collapsed;
                    return;
                }
                if (_placeholder == null)
                {
                    _placeholder = new TextBlock { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, FontStyle = FontStyles.Italic };
                    _placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
                    Children.Insert(1, _placeholder);
                    Box.TextChanged += (s, e) => ShowPlaceholder();
                    Box.Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(AlignPlaceholder), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                _placeholder.Text = value;
                AlignPlaceholder();
                ShowPlaceholder();
            }
        }

        /// <summary>Starts the placeholder where typed text starts (the caret position of character 0, once laid out).</summary>
        private void AlignPlaceholder()
        {
            if (_placeholder == null) return;
            // Until laid out: WPF's text view starts its text 7px inside the content host.
            double left = Box.Padding.Left + Box.BorderThickness.Left + 7;
            if (Box.IsLoaded)
            {
                var first = Box.GetRectFromCharacterIndex(0);
                if (!first.IsEmpty && first.Left > 0) left = first.Left;
            }
            _placeholder.Margin = new Thickness(left, 0, Box.Padding.Right + 2, 0);
        }

        private void ShowPlaceholder()
        {
            if (_placeholder != null) _placeholder.Visibility = string.IsNullOrEmpty(Box.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool IsOpen => _popup.IsOpen;

        /// <summary>Fills the list from what is typed, and shows it when it has something to offer.</summary>
        private void Refresh()
        {
            IReadOnlyList<Suggestion> all;
            try
            {
                all = _source() ?? Array.Empty<Suggestion>();
            }
            catch (Exception)
            {
                all = Array.Empty<Suggestion>();
            }
            string typed = (Box.Text ?? "").Trim();
            if (typed == "*") typed = ""; // "any": offer everything, as for an empty box
            var matches = typed.Length == 0
                ? all.ToList()
                : all.Where(x => x.Value.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    .Concat(all.Where(x => !x.Value.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && x.Value.IndexOf(typed, StringComparison.OrdinalIgnoreCase) >= 0))
                    .ToList();
            // Nothing to add when the one match is what is already there.
            if (matches.Count == 0 || (matches.Count == 1 && string.Equals(matches[0].Value, typed, StringComparison.OrdinalIgnoreCase)))
            {
                Close();
                return;
            }

            _list.Items.Clear();
            foreach (var m in matches) _list.Items.Add(Item(m));
            _list.SelectedIndex = -1;
            _popup.MinWidth = Math.Max(Box.ActualWidth, 160);
            _popup.IsOpen = true;
        }

        private ListBoxItem Item(Suggestion s)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var value = new TextBlock { Text = s.Value, TextTrimming = TextTrimming.CharacterEllipsis };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Default");
            var source = new TextBlock { Text = s.Source, Margin = new Thickness(16, 0, 0, 0), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            source.SetResourceReference(TextBlock.ForegroundProperty, "Fg.Faint");
            Grid.SetColumn(source, 1);
            row.Children.Add(value);
            row.Children.Add(source);

            var item = new ListBoxItem { Content = row, Focusable = false, Tag = s, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            item.SetResourceReference(StyleProperty, "SuggestItem");
            item.PreviewMouseLeftButtonDown += (o, e) =>
            {
                Pick(s);
                e.Handled = true;
            };
            return item;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down:
                    if (!IsOpen) Refresh();
                    else if (_list.Items.Count > 0) _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                    Reveal();
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (IsOpen && _list.SelectedIndex > 0) _list.SelectedIndex--;
                    Reveal();
                    e.Handled = IsOpen;
                    break;
                case Key.Enter:
                    if (IsOpen && _list.SelectedItem is ListBoxItem enter && enter.Tag is Suggestion se)
                    {
                        Pick(se);
                        e.Handled = true;
                    }
                    break;
                case Key.Tab:
                    // Takes the highlighted value, then moves on as Tab does.
                    if (IsOpen && _list.SelectedItem is ListBoxItem tab && tab.Tag is Suggestion st) Pick(st);
                    break;
                case Key.Escape:
                    if (IsOpen)
                    {
                        Close();
                        e.Handled = true;
                    }
                    break;
            }
        }

        private void Reveal()
        {
            if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
        }

        private void Pick(Suggestion s)
        {
            _picking = true;
            try
            {
                Box.Text = s.Value;
                Box.CaretIndex = Box.Text.Length;
            }
            finally
            {
                _picking = false;
            }
            Close();
            if (!Box.IsKeyboardFocusWithin) Box.Focus();
        }

        private void Close()
        {
            if (_popup.IsOpen) _popup.IsOpen = false;
        }

        // The list stays open on its own (StaysOpen), so it closes when the window moves, loses focus, scrolls,
        // or is clicked anywhere but the box and the list.
        private void Attach()
        {
            _window = Window.GetWindow(this);
            if (_window == null) return;
            _window.PreviewMouseDown += OnWindowMouseDown;
            _window.Deactivated += OnWindowChanged;
            _window.LocationChanged += OnWindowChanged;
            _window.SizeChanged += OnWindowChanged;
            _window.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScroll));
        }

        private void Detach()
        {
            if (_window == null) return;
            _window.PreviewMouseDown -= OnWindowMouseDown;
            _window.Deactivated -= OnWindowChanged;
            _window.LocationChanged -= OnWindowChanged;
            _window.SizeChanged -= OnWindowChanged;
            _window.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScroll));
            _window = null;
        }

        private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (IsOpen && !Box.IsMouseOver && !(_popup.Child?.IsMouseOver ?? false)) Close();
        }

        private void OnWindowChanged(object sender, EventArgs e) => Close();

        private void OnScroll(object sender, ScrollChangedEventArgs e)
        {
            // The list's own scrolling bubbles here too (through the popup): only the page scrolling closes it.
            if ((e.OriginalSource as FrameworkElement)?.TemplatedParent == _list) return;
            if (IsOpen && (e.VerticalChange != 0 || e.HorizontalChange != 0)) Close();
        }
    }
}
