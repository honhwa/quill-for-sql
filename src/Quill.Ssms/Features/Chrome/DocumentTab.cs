using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// The document well tab of one window frame: the shell's DocumentTabItem (Microsoft.VisualStudio.Shell.ViewManager)
    /// whose DataContext is the frame's View (WindowFrame.FrameView). Same type names in the VS 2015 and VS 2017 shells
    /// (SSMS 17 and 18-20). Colored with an adorner, so the shell's tab template and its selected/hover states are
    /// left alone, and widened (Adjust tab width by caption) by lifting the MaxWidth of its TabItemTextControl.
    /// </summary>
    internal sealed class DocumentTab
    {
        private const int MaxVisuals = 100000;
        private readonly FrameworkElement _tab;
        private TabColorAdorner _adorner;
        private TabBadgeAdorner _badge;
        private FrameworkElement _text;
        private object _textMaxWidth;
        private Action _doubleClick;
        private Action _rightClick;
        private MouseButtonEventHandler _onMouseDown;
        private MouseButtonEventHandler _onRightDown;

        private DocumentTab(FrameworkElement tab)
        {
            _tab = tab;
        }

        /// <summary>Still the tab of this view and still on screen (tabs are re-created when a document moves).</summary>
        public bool IsValidFor(object frameView) =>
            ReferenceEquals(_tab.DataContext, frameView) && PresentationSource.FromVisual(_tab) != null;

        /// <summary>Finds the tab whose DataContext is <paramref name="frameView"/> in any of the application's windows.</summary>
        public static DocumentTab Find(object frameView)
        {
            if (frameView == null) return null;
            var app = Application.Current;
            if (app == null) return null;
            int budget = MaxVisuals;
            foreach (Window window in app.Windows)
            {
                var tab = FindIn(window, frameView, ref budget);
                if (tab != null) return new DocumentTab(tab);
                if (budget <= 0) break;
            }
            return null;
        }

        private static FrameworkElement FindIn(DependencyObject root, object frameView, ref int budget)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0 && budget-- > 0)
            {
                var node = stack.Pop();
                if (node is FrameworkElement fe && IsTabItem(fe.GetType()))
                {
                    if (ReferenceEquals(fe.DataContext, frameView)) return fe;
                    continue; // tabs do not contain tabs
                }
                if (!(node is Visual) && !(node is System.Windows.Media.Media3D.Visual3D)) continue;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) stack.Push(VisualTreeHelper.GetChild(node, i));
            }
            return null;
        }

        private static readonly Dictionary<Type, bool> TabTypes = new Dictionary<Type, bool>();

        private static bool IsTabItem(Type type)
        {
            if (TabTypes.TryGetValue(type, out bool known)) return known;
            bool isTab = false;
            for (var t = type; t != null && !isTab; t = t.BaseType) isTab = t.Name == "DocumentTabItem";
            TabTypes[type] = isTab;
            return isTab;
        }

        /// <summary>Tints the tab with the color, or removes the tint for null. False when there is no adorner layer.</summary>
        public bool SetColor(Color? color)
        {
            if (color == null)
            {
                _adorner?.Detach();
                _adorner = null;
                return true;
            }
            if (_adorner != null)
            {
                _adorner.SetColor(color.Value);
                return true;
            }
            var layer = AdornerLayer.GetAdornerLayer(_tab);
            if (layer == null) return false;
            _adorner = new TabColorAdorner(_tab, layer, color.Value);
            layer.Add(_adorner);
            _badge?.BringToFront(); // the badge stays above the tint
            return true;
        }

        /// <summary>
        /// A label before the tab's caption (null or empty: none), filled with <paramref name="color"/>, or faintly
        /// with the caption's own text color without one. False when there is no adorner layer.
        /// </summary>
        public bool SetBadge(string text, Color? color)
        {
            if (string.IsNullOrEmpty(text))
            {
                _badge?.Detach();
                _badge = null;
                return true;
            }
            if (_badge != null)
            {
                _badge.Set(text, color);
                return true;
            }
            var layer = AdornerLayer.GetAdornerLayer(_tab);
            if (layer == null) return false;
            _badge = new TabBadgeAdorner(_tab, layer);
            layer.Add(_badge);
            _badge.Set(text, color);
            return true;
        }

        /// <summary>Lets the tab grow to its whole caption (true) or restores the shell's width limit (false).</summary>
        public void SetAdjustWidth(bool adjust)
        {
            if (adjust)
            {
                if (_text == null)
                {
                    _text = FindDescendant(_tab, "TabItemTextControl");
                    if (_text == null) return;
                    _textMaxWidth = _text.ReadLocalValue(FrameworkElement.MaxWidthProperty);
                }
                if (!double.IsPositiveInfinity(_text.MaxWidth))
                {
                    _text.MaxWidth = double.PositiveInfinity;
                    Refit(_text);
                }
            }
            else if (_text != null)
            {
                if (_textMaxWidth == DependencyProperty.UnsetValue) _text.ClearValue(FrameworkElement.MaxWidthProperty);
                else if (_textMaxWidth is BindingExpressionBase binding) _text.SetBinding(FrameworkElement.MaxWidthProperty, binding.ParentBindingBase);
                else _text.SetValue(FrameworkElement.MaxWidthProperty, _textMaxWidth);
                Refit(_text);
                _text = null;
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/> on a double-click on the tab (not on its buttons) instead of the shell's
        /// double-click (floating the document), and <paramref name="rightClick"/> before the tab's context menu
        /// opens; nulls give the double-click back.
        /// </summary>
        public void SetDoubleClick(Action action, Action rightClick = null)
        {
            _doubleClick = action;
            _rightClick = rightClick;
            if (rightClick != null && _onRightDown == null)
            {
                _onRightDown = (s, e) => _rightClick?.Invoke();
                _tab.PreviewMouseRightButtonDown += _onRightDown;
            }
            else if (rightClick == null && _onRightDown != null)
            {
                _tab.PreviewMouseRightButtonDown -= _onRightDown;
                _onRightDown = null;
            }
            if (action == null)
            {
                if (_onMouseDown != null) _tab.PreviewMouseLeftButtonDown -= _onMouseDown;
                _onMouseDown = null;
                return;
            }
            if (_onMouseDown != null) return;
            _onMouseDown = (s, e) =>
            {
                if (e.ClickCount != 2 || _doubleClick == null || OnButton(e.OriginalSource as DependencyObject)) return;
                e.Handled = true;
                try
                {
                    _doubleClick();
                }
                catch (Exception ex)
                {
                    Log.Error("Tab double-click", ex);
                }
            };
            _tab.PreviewMouseLeftButtonDown += _onMouseDown;
        }

        /// <summary>The click is on one of the tab's buttons (close, pin).</summary>
        private bool OnButton(DependencyObject source)
        {
            for (var d = source; d != null && !ReferenceEquals(d, _tab); d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ButtonBase) return true;
            return false;
        }

        /// <summary>The tab's own element (the tab list button is looked for near it).</summary>
        public FrameworkElement Element => _tab;

        /// <summary>Removes everything Quill added to the tab.</summary>
        public void Reset()
        {
            SetBadge(null, null);
            SetColor(null);
            SetAdjustWidth(false);
            SetDoubleClick(null);
        }

        /// <summary>TabItemTextControl only re-fits (middle ellipsis) when its text changes.</summary>
        private static void Refit(FrameworkElement text)
        {
            try
            {
                Reflect.Invoke(text, "UpdateTextContent");
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("chrome-refit", "Tab width: re-fitting the caption failed: " + ex.Message);
            }
        }

        internal static FrameworkElement FindDescendant(DependencyObject root, string typeName)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            int budget = 5000;
            while (stack.Count > 0 && budget-- > 0)
            {
                var node = stack.Pop();
                if (!ReferenceEquals(node, root) && node is FrameworkElement fe && Reflect.IsType(fe, typeName)) return fe;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) stack.Push(VisualTreeHelper.GetChild(node, i));
            }
            return null;
        }
    }

    /// <summary>
    /// A translucent fill over a document tab: strong, with a solid stripe along the top, on the tab showing in its
    /// group (TabItem.IsSelected); on the others only a trace of the color, with the caption dimmed, so the color
    /// covering the theme's own selected look still leaves no doubt which one that is. Not hit-testable. An adorner
    /// draws above the tab, so the fill would tint the caption too and wash it out; the caption's text is drawn
    /// again on top of the fill (a live VisualBrush of its TextBlock), keeping the theme's own text color. The
    /// caption itself is made transparent meanwhile: drawn twice, the text's edges added up and it looked bold
    /// and smeared. (Its TextBlock keeps its own opacity, so the brush still shows it; the caption stays
    /// hit-testable, so its tooltip still works.)
    /// </summary>
    internal sealed class TabColorAdorner : Adorner
    {
        private const byte SelectedAlpha = 0x88;
        private const byte FillAlpha = 0x16;
        /// <summary>A tab not showing in its group: its caption (and badge) drawn this faint.</summary>
        internal const double InactiveOpacity = 0.55;
        private const double StripeHeight = 3;
        private readonly AdornerLayer _layer;
        private Brush _selectedFill;
        private Brush _fill;
        private Brush _stripe;
        private FrameworkElement _caption;
        private FrameworkElement _captionText;
        private object _captionOpacity;
        private VisualBrush _captionBrush;
        private bool _copyFailed;

        public TabColorAdorner(UIElement tab, AdornerLayer layer, Color color) : base(tab)
        {
            _layer = layer;
            IsHitTestVisible = false;
            SetColor(color);
            tab.IsVisibleChanged += OnTabVisibleChanged;
            tab.AddHandler(Selector.SelectedEvent, (RoutedEventHandler)OnSelectionChanged, true);
            tab.AddHandler(Selector.UnselectedEvent, (RoutedEventHandler)OnSelectionChanged, true);
        }

        /// <summary>Showing in its group; anything but a TabItem counts as shown.</summary>
        internal static bool IsSelected(UIElement tab) => !(tab is TabItem item) || item.IsSelected;

        private void OnSelectionChanged(object sender, RoutedEventArgs e) => InvalidateVisual();

        /// <summary>
        /// What the copy is drawn from: the TextBlock in the tab's caption (TabItemTextControl: a Border in SSMS 21
        /// and 22, a UserControl before), found again when the tab rebuilt its template. Without one, the caption
        /// itself, left showing.
        /// </summary>
        private FrameworkElement CaptionText()
        {
            if (_caption != null && _caption.IsDescendantOf(AdornedElement) && _captionText != null
                && (ReferenceEquals(_captionText, _caption) || _captionText.IsDescendantOf(_caption)))
                return _captionText;
            ReleaseCaption();
            _caption = DocumentTab.FindDescendant(AdornedElement, "TabItemTextControl");
            if (_caption == null) return null;
            var text = FirstTextBlock(_caption);
            _captionText = text ?? _caption;
            _caption.SizeChanged += OnCaptionSizeChanged;
            if (text != null)
            {
                text.SizeChanged += OnCaptionSizeChanged;
                _captionOpacity = _caption.ReadLocalValue(OpacityProperty);
                _caption.Opacity = 0;
            }
            // An absolute viewbox over the text's layout box (set in DrawCaption), so the copy is drawn 1:1.
            _captionBrush = new VisualBrush(_captionText) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            return _captionText;
        }

        internal static TextBlock FirstTextBlock(DependencyObject root)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            int budget = 200;
            while (stack.Count > 0 && budget-- > 0)
            {
                var node = stack.Pop();
                if (node is TextBlock t) return t;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = n - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(node, i));
            }
            return null;
        }

        /// <summary>Shows the caption as the shell drew it again, and forgets it.</summary>
        private void ReleaseCaption()
        {
            if (_caption != null)
            {
                _caption.SizeChanged -= OnCaptionSizeChanged;
                if (_captionText != null && !ReferenceEquals(_captionText, _caption))
                {
                    _captionText.SizeChanged -= OnCaptionSizeChanged;
                    if (_captionOpacity == DependencyProperty.UnsetValue || _captionOpacity == null) _caption.ClearValue(OpacityProperty);
                    else _caption.SetValue(OpacityProperty, _captionOpacity);
                }
            }
            _caption = null;
            _captionText = null;
            _captionOpacity = null;
            _captionBrush = null;
        }

        private void OnCaptionSizeChanged(object sender, SizeChangedEventArgs e) => InvalidateVisual();

        public void SetColor(Color color)
        {
            _selectedFill = Frozen(Color.FromArgb(SelectedAlpha, color.R, color.G, color.B));
            _fill = Frozen(Color.FromArgb(FillAlpha, color.R, color.G, color.B));
            _stripe = Frozen(Color.FromRgb(color.R, color.G, color.B));
            InvalidateVisual();
        }

        public void Detach()
        {
            AdornedElement.IsVisibleChanged -= OnTabVisibleChanged;
            AdornedElement.RemoveHandler(Selector.SelectedEvent, (RoutedEventHandler)OnSelectionChanged);
            AdornedElement.RemoveHandler(Selector.UnselectedEvent, (RoutedEventHandler)OnSelectionChanged);
            ReleaseCaption();
            try
            {
                _layer.Remove(this);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("chrome-adorner-remove", "Tab color: removing the adorner failed: " + ex.Message);
            }
        }

        private void OnTabVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            if (!AdornedElement.IsVisible || size.Width <= 0 || size.Height <= 0) return;
            bool selected = IsSelected(AdornedElement);
            dc.DrawRectangle(selected ? _selectedFill : _fill, null, new Rect(size));
            if (!selected) dc.PushOpacity(InactiveOpacity);
            DrawCaption(dc);
            if (!selected) dc.Pop();
            if (selected) dc.DrawRectangle(_stripe, null, new Rect(0, 0, size.Width, Math.Min(StripeHeight, size.Height)));
        }

        private void DrawCaption(DrawingContext dc)
        {
            if (_copyFailed) return;
            try
            {
                var text = CaptionText();
                if (text == null || _captionBrush == null || !text.IsVisible) return;
                var box = new Rect(text.RenderSize);
                if (box.Width <= 0 || box.Height <= 0) return;
                // A VisualBrush draws its visual where it sits in its parent (its offset and transform included),
                // so the viewbox is the text's box in its parent's space; its own box would shift the copy by the
                // text's margin and show the title twice.
                var parent = VisualTreeHelper.GetParent(text) as Visual;
                _captionBrush.Viewbox = parent != null ? text.TransformToAncestor(parent).TransformBounds(box) : box;
                dc.DrawRectangle(_captionBrush, null, text.TransformToAncestor(AdornedElement).TransformBounds(box));
            }
            catch (Exception ex)
            {
                // Not drawn: the caption shows again, under the tint.
                _copyFailed = true;
                ReleaseCaption();
                QuillHost.LogOnce("chrome-caption", "Tab color: drawing the caption over the tint failed: " + ex.Message);
            }
        }

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    /// <summary>
    /// The tab badge (the environment's Badge): a small rounded label just before the tab's caption, which moves right to
    /// make room (its left margin grows by the badge's width, and is put back when the badge goes). Drawn above
    /// the tint (<see cref="BringToFront"/>), in the caption's font, a little smaller and bolder, and faded with the
    /// caption on a tab not showing in its group. Not hit-testable, so a click on it is a click on the tab.
    /// </summary>
    internal sealed class TabBadgeAdorner : Adorner
    {
        private const double Gap = 5;
        private const double PadX = 4;
        private const double PadY = 1;
        private readonly AdornerLayer _layer;
        private string _text;
        private Color? _color;
        private FrameworkElement _caption;
        private object _captionMargin;
        private Thickness _baseMargin;
        private double _room;
        private bool _failed;

        public TabBadgeAdorner(UIElement tab, AdornerLayer layer) : base(tab)
        {
            _layer = layer;
            IsHitTestVisible = false;
            tab.IsVisibleChanged += OnTabVisibleChanged;
            tab.AddHandler(Selector.SelectedEvent, (RoutedEventHandler)OnSelectionChanged, true);
            tab.AddHandler(Selector.UnselectedEvent, (RoutedEventHandler)OnSelectionChanged, true);
        }

        private void OnSelectionChanged(object sender, RoutedEventArgs e) => InvalidateVisual();

        public void Set(string text, Color? color)
        {
            _text = text;
            _color = color;
            if (_failed) return;
            try
            {
                MakeRoom();
            }
            catch (Exception ex)
            {
                _failed = true;
                GiveBackRoom();
                QuillHost.LogOnce("chrome-badge", "Tab badge: making room beside the caption failed: " + ex.Message);
            }
            InvalidateVisual();
        }

        /// <summary>Above every other adorner of the tab (a tint added after the badge would cover it).</summary>
        public void BringToFront()
        {
            try
            {
                _layer.Remove(this);
                _layer.Add(this);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("chrome-badge-front", "Tab badge: bringing it above the tint failed: " + ex.Message);
            }
        }

        public void Detach()
        {
            AdornedElement.IsVisibleChanged -= OnTabVisibleChanged;
            AdornedElement.RemoveHandler(Selector.SelectedEvent, (RoutedEventHandler)OnSelectionChanged);
            AdornedElement.RemoveHandler(Selector.UnselectedEvent, (RoutedEventHandler)OnSelectionChanged);
            GiveBackRoom();
            try
            {
                _layer.Remove(this);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("chrome-badge-remove", "Tab badge: removing it failed: " + ex.Message);
            }
        }

        /// <summary>The caption (found again when the tab rebuilt its template) with room on its left for the badge.</summary>
        private void MakeRoom()
        {
            if (_caption != null && !_caption.IsDescendantOf(AdornedElement))
            {
                _caption.SizeChanged -= OnCaptionSizeChanged;
                _caption = null; // gone with the old template: nothing to put back
            }
            if (_caption == null)
            {
                _caption = DocumentTab.FindDescendant(AdornedElement, "TabItemTextControl");
                if (_caption == null) return;
                _captionMargin = _caption.ReadLocalValue(FrameworkElement.MarginProperty);
                _baseMargin = _caption.Margin;
                _room = 0;
                _caption.SizeChanged += OnCaptionSizeChanged;
            }
            var text = Format();
            double room = text == null ? 0 : Math.Ceiling(text.WidthIncludingTrailingWhitespace + 2 * PadX + Gap);
            if (Math.Abs(room - _room) < 0.5) return;
            _room = room;
            _caption.Margin = new Thickness(_baseMargin.Left + room, _baseMargin.Top, _baseMargin.Right, _baseMargin.Bottom);
        }

        private void GiveBackRoom()
        {
            if (_caption == null) return;
            _caption.SizeChanged -= OnCaptionSizeChanged;
            if (_captionMargin == DependencyProperty.UnsetValue) _caption.ClearValue(FrameworkElement.MarginProperty);
            else if (_captionMargin is BindingExpressionBase binding) _caption.SetBinding(FrameworkElement.MarginProperty, binding.ParentBindingBase);
            else _caption.SetValue(FrameworkElement.MarginProperty, _captionMargin);
            _caption = null;
            _room = 0;
        }

        private void OnCaptionSizeChanged(object sender, SizeChangedEventArgs e) => InvalidateVisual();

        private void OnTabVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => InvalidateVisual();

        /// <summary>The caption's text color (the badge's, without an environment color).</summary>
        private Color CaptionColor() =>
            (_caption == null ? null : TabColorAdorner.FirstTextBlock(_caption))?.Foreground is SolidColorBrush b ? b.Color : Colors.Gray;

        private FormattedText Format(Brush foreground = null)
        {
            if (string.IsNullOrEmpty(_text) || _caption == null) return null;
            var source = TabColorAdorner.FirstTextBlock(_caption);
            var family = source?.FontFamily ?? new FontFamily("Segoe UI");
            double size = Math.Max(8, (source?.FontSize ?? 12) * 0.85);
            var typeface = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            return new FormattedText(_text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size,
                foreground ?? Brushes.Black, VisualTreeHelper.GetDpi(AdornedElement).PixelsPerDip);
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_failed || !AdornedElement.IsVisible || _caption == null || !_caption.IsVisible || _room <= 0) return;
            try
            {
                if (!_caption.IsDescendantOf(AdornedElement)) return;
                Color fill, ink;
                if (_color != null)
                {
                    fill = _color.Value;
                    ink = Tabs.TabBadgeChip.TextOn(fill);
                }
                else
                {
                    ink = CaptionColor();
                    fill = Color.FromArgb(0x40, ink.R, ink.G, ink.B);
                }
                var text = Format(Frozen(ink));
                if (text == null) return;
                var caption = _caption.TransformToAncestor(AdornedElement).TransformBounds(new Rect(_caption.RenderSize));
                double width = Math.Ceiling(text.WidthIncludingTrailingWhitespace + 2 * PadX);
                double height = Math.Ceiling(text.Height + 2 * PadY);
                var box = new Rect(Math.Round(caption.Left - Gap - width), Math.Round(caption.Top + (caption.Height - height) / 2), width, height);
                bool selected = TabColorAdorner.IsSelected(AdornedElement);
                if (!selected) dc.PushOpacity(TabColorAdorner.InactiveOpacity);
                dc.DrawRoundedRectangle(Frozen(fill), null, box, 3, 3);
                dc.DrawText(text, new Point(box.Left + PadX, box.Top + PadY));
                if (!selected) dc.Pop();
            }
            catch (Exception ex)
            {
                _failed = true;
                QuillHost.LogOnce("chrome-badge-draw", "Tab badge: drawing it failed: " + ex.Message);
            }
        }

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
