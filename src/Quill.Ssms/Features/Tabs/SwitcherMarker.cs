using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell.Interop;
using Quill.Ssms.Features.Chrome;

namespace Quill.Ssms.Features.Tabs
{
    /// <summary>
    /// While Ctrl+Tab's switcher is up, an outline on SSMS's own tab of the window it would switch to, so the tab
    /// strip shows it too. One at a time; gone when the switcher closes.
    /// </summary>
    internal static class SwitcherMarker
    {
        private static Marker _marker;
        /// <summary>The tabs found during one switcher (a tab is looked for in the visual tree once).</summary>
        private static readonly Dictionary<object, FrameworkElement> Tabs = new Dictionary<object, FrameworkElement>();

        public static void Show(IVsWindowFrame frame, Color color)
        {
            try
            {
                var view = frame == null ? null : FrameProps.FrameView(frame);
                if (view == null)
                {
                    Hide();
                    return;
                }
                if (!Tabs.TryGetValue(view, out var tab) || tab == null || PresentationSource.FromVisual(tab) == null)
                {
                    tab = DocumentTab.Find(view)?.Element;
                    Tabs[view] = tab;
                }
                if (_marker != null && ReferenceEquals(_marker.AdornedElement, tab)) return;
                Hide();
                var layer = tab == null ? null : AdornerLayer.GetAdornerLayer(tab);
                if (layer == null) return;
                _marker = new Marker(tab, layer, color);
                layer.Add(_marker);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("switcher-marker", "Ctrl+Tab: marking the tab failed: " + ex.Message);
            }
        }

        /// <summary>Takes the outline away (the switcher closed).</summary>
        public static void Hide(bool forget = false)
        {
            _marker?.Detach();
            _marker = null;
            if (forget) Tabs.Clear();
        }

        private sealed class Marker : Adorner
        {
            private readonly AdornerLayer _layer;
            private readonly Pen _pen;
            private readonly Brush _fill;

            public Marker(UIElement tab, AdornerLayer layer, Color color) : base(tab)
            {
                _layer = layer;
                IsHitTestVisible = false;
                _pen = new Pen(new SolidColorBrush(color), 2);
                _pen.Freeze();
                var fill = new SolidColorBrush(Color.FromArgb(0x38, color.R, color.G, color.B));
                fill.Freeze();
                _fill = fill;
            }

            public void Detach()
            {
                try
                {
                    _layer.Remove(this);
                }
                catch (Exception)
                {
                    // Gone with its tab.
                }
            }

            protected override void OnRender(DrawingContext dc)
            {
                var size = AdornedElement.RenderSize;
                if (!AdornedElement.IsVisible || size.Width < 4 || size.Height < 4) return;
                dc.DrawRectangle(_fill, _pen, new Rect(1, 1, size.Width - 2, size.Height - 2));
            }
        }
    }
}
