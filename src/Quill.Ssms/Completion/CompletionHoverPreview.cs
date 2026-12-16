using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Ssms.Features.Highlight;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// Shows an item's tooltip when the mouse rests on it in the completion list for
    /// <c>completion.hoverPreviewDelayMs</c> (0 = off). The selection is left alone, so Tab and Enter still commit
    /// the selected item, and hovering the selected item adds nothing (the list already shows its tooltip).
    /// The content matches that tooltip: <see cref="ObjectToolTip"/> for database objects, the description and
    /// body for snippets, the description for the rest.
    ///
    /// The editor's legacy presenter (DefaultCompletionSessionPresenter, checked in the SSMS 19 and 22 shells) is
    /// a WPF control: its ListBoxes hold internal CompletionView items with a public Completion property. The
    /// mouse is watched on the presenter's surface, so nothing inside it has to be found first; a list that does
    /// not look like that leaves the preview off (logged once).
    /// </summary>
    internal sealed class CompletionHoverPreview
    {
        private static readonly Dictionary<Type, PropertyInfo> CompletionProperties = new Dictionary<Type, PropertyInfo>();

        private readonly ICompletionSession _session;
        private readonly ITextView _view;
        private readonly DispatcherTimer _timer;
        private IPopupIntellisensePresenter _presenter;
        private UIElement _surface;
        private CompletionSet _set;
        private Popup _popup;
        /// <summary>The row the mouse rests on: the delay is running for it, or its preview is showing.</summary>
        private ListBoxItem _row;

        private CompletionHoverPreview(ICompletionSession session, int delayMs)
        {
            _session = session;
            _view = session.TextView;
            _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(delayMs) };
            _timer.Tick += OnTick;
            _session.Dismissed += OnDismissed;
            _session.PresenterChanged += OnPresenterChanged;
            _session.SelectedCompletionSetChanged += OnSelectedSetChanged;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.LostAggregateFocus += OnLostFocus;
            HookSet(_session.SelectedCompletionSet);
            HookPresenter(_session.Presenter);
        }

        /// <summary>Adds the preview to a started session; it unhooks itself when the session is dismissed.</summary>
        public static void Attach(ICompletionSession session, int delayMs)
        {
            if (session == null || session.IsDismissed || delayMs <= 0) return;
            try
            {
                new CompletionHoverPreview(session, delayMs);
            }
            catch (Exception ex)
            {
                Log.Error("completion hover preview", ex);
            }
        }

        // ---------------------------------------------------------------- hooks

        private void HookPresenter(IIntellisensePresenter presenter)
        {
            if (_presenter != null) _presenter.SurfaceElementChanged -= OnSurfaceChanged;
            _presenter = presenter as IPopupIntellisensePresenter;
            if (_presenter != null) _presenter.SurfaceElementChanged += OnSurfaceChanged;
            else if (presenter != null)
                QuillHost.LogOnce("hover-preview-presenter", "Completion hover preview off: the list is a " + presenter.GetType().FullName);
            HookSurface(_presenter?.SurfaceElement);
        }

        private void HookSurface(UIElement surface)
        {
            if (ReferenceEquals(surface, _surface)) return;
            Hide();
            if (_surface != null)
            {
                _surface.RemoveHandler(UIElement.MouseMoveEvent, (MouseEventHandler)OnMouseMove);
                _surface.RemoveHandler(UIElement.PreviewMouseDownEvent, (MouseButtonEventHandler)OnMouseDown);
                _surface.RemoveHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScrolled);
                _surface.MouseLeave -= OnMouseLeave;
                _surface.IsVisibleChanged -= OnVisibleChanged;
            }
            _surface = surface;
            if (_surface != null)
            {
                // handledEventsToo: the list's own handlers must not hide a move, click or scroll from us.
                _surface.AddHandler(UIElement.MouseMoveEvent, (MouseEventHandler)OnMouseMove, true);
                _surface.AddHandler(UIElement.PreviewMouseDownEvent, (MouseButtonEventHandler)OnMouseDown, true);
                _surface.AddHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScrolled, true);
                _surface.MouseLeave += OnMouseLeave;
                _surface.IsVisibleChanged += OnVisibleChanged;
            }
        }

        private void HookSet(CompletionSet set)
        {
            if (_set != null) _set.SelectionStatusChanged -= OnSelectionChanged;
            _set = set;
            if (_set != null) _set.SelectionStatusChanged += OnSelectionChanged;
        }

        private void OnDismissed(object sender, EventArgs e)
        {
            Hide();
            _timer.Tick -= OnTick;
            _session.Dismissed -= OnDismissed;
            _session.PresenterChanged -= OnPresenterChanged;
            _session.SelectedCompletionSetChanged -= OnSelectedSetChanged;
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.LostAggregateFocus -= OnLostFocus;
            HookSet(null);
            HookPresenter(null);
            _popup = null;
        }

        private void OnPresenterChanged(object sender, EventArgs e) => Guard(() => HookPresenter(_session.Presenter));

        private void OnSurfaceChanged(object sender, EventArgs e) => Guard(() => HookSurface(_presenter?.SurfaceElement));

        private void OnSelectedSetChanged(object sender, ValueChangedEventArgs<CompletionSet> e) => Guard(() =>
        {
            Hide();
            HookSet(e.NewValue);
        });

        // Anything that moves the list or its selection hides the preview; the next mouse move starts the delay again.
        private void OnSelectionChanged(object sender, ValueChangedEventArgs<CompletionSelectionStatus> e) => Hide();

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e) => Hide();

        private void OnLostFocus(object sender, EventArgs e) => Hide();

        private void OnScrolled(object sender, ScrollChangedEventArgs e) => Hide();

        private void OnMouseDown(object sender, MouseButtonEventArgs e) => Hide();

        private void OnMouseLeave(object sender, MouseEventArgs e) => Hide();

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Hide();

        // ---------------------------------------------------------------- hover

        private void OnMouseMove(object sender, MouseEventArgs e) => Guard(() =>
        {
            var row = RowAt(e.OriginalSource as DependencyObject);
            if (ReferenceEquals(row, _row)) return;
            Hide();
            if (row == null) return;
            _row = row;
            _timer.Start();
        });

        private void OnTick(object sender, EventArgs e) => Guard(() =>
        {
            _timer.Stop();
            var row = _row;
            if (row == null || _session.IsDismissed || _surface == null || !row.IsMouseOver) return;
            if (PresentationSource.FromVisual(row) == null || PresentationSource.FromVisual(_surface) == null) return;
            var completion = CompletionOf(row);
            if (completion == null || ReferenceEquals(completion, _session.SelectedCompletionSet?.SelectionStatus?.Completion)) return;
            Show(completion, row);
        });

        private void Show(Completion completion, ListBoxItem row)
        {
            bool dark = StarExpansionHint.IsDark(_view);
            var content = Content(completion, dark);
            if (content == null) return;

            var box = new Border
            {
                Background = Solid(dark ? Color.FromRgb(0x42, 0x42, 0x45) : Color.FromRgb(0xF6, 0xF6, 0xF6)),
                BorderBrush = Solid(dark ? Color.FromRgb(0x5A, 0x5A, 0x5E) : Color.FromRgb(0xCC, 0xCE, 0xDB)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 3, 6, 4),
                IsHitTestVisible = false,
                Focusable = false,
                Child = content,
            };
            TextElement.SetForeground(box, Solid(dark ? Color.FromRgb(0xF1, 0xF1, 0xF1) : Color.FromRgb(0x1E, 0x1E, 0x1E)));
            TextElement.SetFontFamily(box, TextElement.GetFontFamily(_surface));
            TextElement.SetFontSize(box, TextElement.GetFontSize(_surface));

            if (_popup == null)
            {
                _popup = new Popup
                {
                    Placement = PlacementMode.Right,
                    StaysOpen = true,
                    Focusable = false,
                    AllowsTransparency = false,
                    PopupAnimation = PopupAnimation.None,
                };
            }
            _popup.IsOpen = false;
            // Beside the whole list (not the row, whose right edge is under the scroll bar), level with the row:
            // where the list puts the selected item's tooltip.
            _popup.PlacementTarget = _surface;
            _popup.HorizontalOffset = 2;
            _popup.VerticalOffset = row.TranslatePoint(new Point(0, 0), _surface).Y;
            _popup.Child = box;
            _popup.IsOpen = true;
        }

        private void Hide()
        {
            _timer.Stop();
            _row = null;
            if (_popup == null || !_popup.IsOpen) return;
            _popup.IsOpen = false;
            _popup.Child = null;
        }

        private UIElement Content(Completion completion, bool dark)
        {
            var item = (completion as QuillCompletion)?.Item;
            if (item?.Object != null) return ObjectToolTip.Create(item.Object, item.Kind, dark);

            string text = completion.Description;
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Replace("\r\n", "\n").TrimEnd();
            if (item?.Snippet == null) return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };

            // A snippet's description is its own text, a blank line, then the first lines it inserts: the body
            // reads better in the editor's font.
            int split = text.IndexOf("\n\n", StringComparison.Ordinal);
            var panel = new StackPanel();
            if (split > 0) panel.Children.Add(new TextBlock { Text = text.Substring(0, split), TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(0, 0, 0, 4) });
            var body = new TextBlock { FontFamily = EditorFont() };
            var background = dark ? Color.FromRgb(0x42, 0x42, 0x45) : Color.FromRgb(0xF6, 0xF6, 0xF6);
            SqlColors.For(background).AddRuns(body.Inlines, split > 0 ? text.Substring(split + 2) : text);
            panel.Children.Add(body);
            return panel;
        }

        private FontFamily EditorFont()
        {
            try
            {
                var family = (_view as IWpfTextView)?.FormattedLineSource?.DefaultTextProperties?.Typeface?.FontFamily;
                if (family != null) return family;
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("hover-preview-font", "Completion hover preview: editor font unavailable: " + ex.Message);
            }
            return new FontFamily("Consolas");
        }

        // ---------------------------------------------------------------- the presenter's list

        /// <summary>The list row an element under the mouse belongs to; null off the rows (scroll bar, filters).</summary>
        private ListBoxItem RowAt(DependencyObject node)
        {
            for (int depth = 0; node != null && depth < 64; depth++)
            {
                if (node is ListBoxItem row) return row;
                if (ReferenceEquals(node, _surface)) return null;
                node = node is Visual || node is Visual3D
                    ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
                    : (node is ContentElement ce ? ContentOperations.GetParent(ce) : null) ?? LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        /// <summary>The completion a row shows: the item itself, or the presenter's view of it (its Completion property).</summary>
        private static Completion CompletionOf(ListBoxItem row)
        {
            var list = ItemsControl.ItemsControlFromItemContainer(row);
            object data = list?.ItemContainerGenerator.ItemFromContainer(row);
            if (data == null || data == DependencyProperty.UnsetValue) data = row.DataContext;
            if (data is Completion completion) return completion;
            if (data == null) return null;

            var type = data.GetType();
            if (!CompletionProperties.TryGetValue(type, out var property))
            {
                try
                {
                    property = type.GetProperty("Completion", BindingFlags.Public | BindingFlags.Instance);
                }
                catch (AmbiguousMatchException)
                {
                    property = null;
                }
                if (property != null && (!typeof(Completion).IsAssignableFrom(property.PropertyType) || property.GetIndexParameters().Length > 0)) property = null;
                CompletionProperties[type] = property;
                if (property == null)
                    QuillHost.LogOnce("hover-preview-item", "Completion hover preview off: list items are " + type.FullName + ", with no Completion property");
            }
            return property?.GetValue(data) as Completion;
        }

        // ---------------------------------------------------------------- helpers

        private static Brush Solid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>A failure here must never reach the editor: hide, log once, and keep going.</summary>
        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("hover-preview-error", "Completion hover preview failed: " + ex);
                try
                {
                    Hide();
                }
                catch
                {
                    // Already failing; the next session starts clean.
                }
            }
        }
    }
}
