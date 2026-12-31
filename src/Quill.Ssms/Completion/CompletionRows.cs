using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.VisualStudio.Language.Intellisense;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// The rows of the editor's completion list (DefaultCompletionSessionPresenter, a WPF control: its ListBoxes
    /// hold internal CompletionView items with a public Completion property), for the hover preview and clicks.
    /// </summary>
    internal static class CompletionRows
    {
        private static readonly Dictionary<Type, PropertyInfo> CompletionProperties = new Dictionary<Type, PropertyInfo>();

        /// <summary>The list row an element under the mouse belongs to; null off the rows (scroll bar, filters).</summary>
        public static ListBoxItem RowAt(DependencyObject node, UIElement surface)
        {
            for (int depth = 0; node != null && depth < 64; depth++)
            {
                if (node is ListBoxItem row) return row;
                if (ReferenceEquals(node, surface)) return null;
                node = node is Visual || node is Visual3D
                    ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
                    : (node is ContentElement ce ? ContentOperations.GetParent(ce) : null) ?? LogicalTreeHelper.GetParent(node);
            }
            return null;
        }

        /// <summary>The completion a row shows: the item itself, or the presenter's view of it (its Completion property).</summary>
        public static Completion CompletionOf(ListBoxItem row)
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
                    QuillHost.LogOnce("hover-preview-item", "Completion list: items are " + type.FullName + ", with no Completion property");
            }
            return property?.GetValue(data) as Completion;
        }
    }

    /// <summary>
    /// A double-click on an item in the completion list chooses it, as Tab does; a single click is the editor's, which
    /// selects it and shows its details. (The editor's own double-click inserts it without Quill's handling of
    /// snippets and brackets.) Watches the presenter's surface like <see cref="CompletionHoverPreview"/>, and
    /// unhooks itself when the session is dismissed.
    /// </summary>
    internal sealed class CompletionClicks
    {
        private readonly ICompletionSession _session;
        private readonly Action<Completion> _choose;
        private IPopupIntellisensePresenter _presenter;
        private UIElement _surface;

        private CompletionClicks(ICompletionSession session, Action<Completion> choose)
        {
            _session = session;
            _choose = choose;
            _session.Dismissed += OnDismissed;
            _session.PresenterChanged += OnPresenterChanged;
            HookPresenter(_session.Presenter);
        }

        public static void Attach(ICompletionSession session, Action<Completion> choose)
        {
            if (session == null || session.IsDismissed) return;
            try
            {
                new CompletionClicks(session, choose);
            }
            catch (Exception ex)
            {
                Log.Error("completion list clicks", ex);
            }
        }

        private void HookPresenter(IIntellisensePresenter presenter)
        {
            if (_presenter != null) _presenter.SurfaceElementChanged -= OnSurfaceChanged;
            _presenter = presenter as IPopupIntellisensePresenter;
            if (_presenter != null) _presenter.SurfaceElementChanged += OnSurfaceChanged;
            HookSurface(_presenter?.SurfaceElement);
        }

        private void HookSurface(UIElement surface)
        {
            if (ReferenceEquals(surface, _surface)) return;
            _surface?.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, (System.Windows.Input.MouseButtonEventHandler)OnMouseDown);
            _surface = surface;
            _surface?.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, (System.Windows.Input.MouseButtonEventHandler)OnMouseDown, true);
        }

        private void OnPresenterChanged(object sender, EventArgs e) => Guard(() => HookPresenter(_session.Presenter));

        private void OnSurfaceChanged(object sender, EventArgs e) => Guard(() => HookSurface(_presenter?.SurfaceElement));

        private void OnDismissed(object sender, EventArgs e)
        {
            _session.Dismissed -= OnDismissed;
            _session.PresenterChanged -= OnPresenterChanged;
            HookPresenter(null);
        }

        /// <summary>A double-click on a row (not the scroll bar or the tabs under the list): that item, chosen.</summary>
        private void OnMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => Guard(() =>
        {
            if (_session.IsDismissed || e.ClickCount < 2) return;
            var row = CompletionRows.RowAt(e.OriginalSource as DependencyObject, _surface);
            var completion = row == null ? null : CompletionRows.CompletionOf(row);
            if (completion == null) return;
            e.Handled = true;
            _choose(completion);
        });

        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("completion-click-error", "Completion list click failed: " + ex);
            }
        }
    }
}
