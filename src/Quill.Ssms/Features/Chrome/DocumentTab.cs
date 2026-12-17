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
        private FrameworkElement _text;
        private object _textMaxWidth;
        private Action _doubleClick;
        private Action _rightClick;
        private MouseButtonEventHandler _onMouseDown;
        private MouseButtonEventHandler _onRightDown;
        private Action<ToolTip> _fillTip;
        private ToolTipEventHandler _onTipOpening;
        private ToolTip _tip;
        private readonly List<(DependencyObject Element, object Saved)> _tipOwners = new List<(DependencyObject Element, object Saved)>();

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

        /// <summary>
        /// Shows Quill's tooltip on the tab, filled by <paramref name="fill"/> each time it opens, in place of the
        /// shell's (whose look differs between SSMS versions); null gives the shell's back. The shell's tooltip lives on
        /// an element inside the tab's template: as it is about to open, that element is given Quill's instead (WPF
        /// reads the tooltip after ToolTipOpening). The tab's buttons (close, pin) keep theirs.
        /// </summary>
        public void SetToolTip(Action<ToolTip> fill)
        {
            _fillTip = fill;
            if (fill != null)
            {
                if (_onTipOpening == null)
                {
                    _onTipOpening = OnTipOpening;
                    _tab.AddHandler(FrameworkElement.ToolTipOpeningEvent, _onTipOpening);
                }
                return;
            }
            if (_onTipOpening != null) _tab.RemoveHandler(FrameworkElement.ToolTipOpeningEvent, _onTipOpening);
            _onTipOpening = null;
            foreach (var owner in _tipOwners)
            {
                if (owner.Saved == DependencyProperty.UnsetValue) owner.Element.ClearValue(FrameworkElement.ToolTipProperty);
                else if (owner.Saved is BindingExpressionBase binding) BindingOperations.SetBinding(owner.Element, FrameworkElement.ToolTipProperty, binding.ParentBindingBase);
                else owner.Element.SetValue(FrameworkElement.ToolTipProperty, owner.Saved);
            }
            _tipOwners.Clear();
            _tip = null;
        }

        private void OnTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_fillTip == null || !(e.OriginalSource is DependencyObject owner) || OnButton(owner)) return;
            try
            {
                if (_tip == null) _tip = TabToolTip.Create();
                if (!ReferenceEquals(owner.GetValue(FrameworkElement.ToolTipProperty), _tip))
                {
                    _tipOwners.Add((owner, owner.ReadLocalValue(FrameworkElement.ToolTipProperty)));
                    owner.SetValue(FrameworkElement.ToolTipProperty, _tip);
                }
                _fillTip(_tip);
            }
            catch (Exception ex)
            {
                Log.Error("Tab tooltip", ex);
            }
        }

        /// <summary>Removes everything Quill added to the tab.</summary>
        public void Reset()
        {
            SetColor(null);
            SetAdjustWidth(false);
            SetDoubleClick(null);
            SetToolTip(null);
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
    /// A translucent fill plus a solid stripe along the top of a document tab. Not hit-testable. An adorner
    /// draws above the tab, so the fill would tint the caption too and wash it out; the caption's text is drawn
    /// again on top of the fill (a live VisualBrush of its TextBlock), keeping the theme's own text color. The
    /// caption itself is made transparent meanwhile: drawn twice, the text's edges added up and it looked bold
    /// and smeared. (Its TextBlock keeps its own opacity, so the brush still shows it; the caption stays
    /// hit-testable, so its tooltip still works.)
    /// </summary>
    internal sealed class TabColorAdorner : Adorner
    {
        private const byte FillAlpha = 0x55;
        private const double StripeHeight = 3;
        private readonly AdornerLayer _layer;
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
        }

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

        private static TextBlock FirstTextBlock(DependencyObject root)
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
            _fill = Frozen(Color.FromArgb(FillAlpha, color.R, color.G, color.B));
            _stripe = Frozen(Color.FromRgb(color.R, color.G, color.B));
            InvalidateVisual();
        }

        public void Detach()
        {
            AdornedElement.IsVisibleChanged -= OnTabVisibleChanged;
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
            dc.DrawRectangle(_fill, null, new Rect(size));
            DrawCaption(dc);
            dc.DrawRectangle(_stripe, null, new Rect(0, 0, size.Width, Math.Min(StripeHeight, size.Height)));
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
}
