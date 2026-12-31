using System;
using System.ComponentModel.Composition;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;
using Quill.Core.Crud;
#if SSMS21
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
#else
using System.Collections.Generic;
#endif

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// The details of the table, view, procedure or function the mouse rests on in a query window: the panel the
    /// completion list shows (<see cref="ObjectToolTip"/>), as Quick Info. A name that is not an object of the
    /// window's database is left to SSMS's own tooltip.
    /// </summary>
    internal static class ObjectHover
    {
        public static bool On
        {
            get
            {
                var s = QuillHost.Engine?.Settings.Completion;
                return s != null && s.Enabled && s.HoverDetails;
            }
        }

        /// <summary>
        /// The object named at <paramref name="point"/> in the window's database; null when there is none.
        /// <paramref name="span"/> is the name's span whenever the point is in a name, an object's or not.
        /// </summary>
        public static DbObject At(ITextView view, SnapshotPoint point, out SnapshotSpan? span)
        {
            span = null;
            var engine = QuillHost.Engine;
            if (engine == null || view == null || view.IsClosed) return null;
            var line = point.GetContainingLine();
            var name = CrudTarget.NameAt(line.GetText(), point.Position - line.Start.Position, out int start, out int length, engine.Settings.Formatting.SqlVersion);
            if (name == null || length <= 0) return null;
            span = new SnapshotSpan(line.Start + start, length);
            if (string.IsNullOrEmpty(name.Name)) return null;

            SsmsConnection connection = null;
            string caption = null;
            var metadata = QueryWindowMetadata.Resolve(engine, point.Snapshot.GetText(), point.Position, ref connection, ref caption, out _, view);
            var db = metadata == null ? null : string.IsNullOrEmpty(name.Database) ? metadata.Current : metadata.GetDatabase(name.Database);
            return db?.Find(string.IsNullOrEmpty(name.Schema) ? null : name.Schema, name.Name);
        }

        /// <summary>The details panel for an object, with its copy button.</summary>
        public static UIElement Panel(DbObject o, ITextView view) =>
            ObjectToolTip.Create(o, KindOf(o.Kind), StarExpansionHint.IsDark(view), copyable: true);

        private static CompletionKind KindOf(DbObjectKind kind)
        {
            switch (kind)
            {
                case DbObjectKind.Table: return CompletionKind.Table;
                case DbObjectKind.View: return CompletionKind.View;
                case DbObjectKind.Procedure: return CompletionKind.Procedure;
                case DbObjectKind.ScalarFunction: return CompletionKind.ScalarFunction;
                case DbObjectKind.TableFunction: return CompletionKind.TableFunction;
                case DbObjectKind.Synonym: return CompletionKind.Synonym;
                case DbObjectKind.TableType: return CompletionKind.TableType;
                default: return CompletionKind.Trigger;
            }
        }
    }

    /// <summary>
    /// Keeps SSMS's one-line tooltip off the names Quill shows details for, and leaves it everywhere else (columns,
    /// variables, functions). That tooltip is SSMS's language service answering the editor's data tip request
    /// (MPF's ViewFilter.GetDataTipText), which it does only while its preferences say EnableQuickInfo. While the
    /// mouse is on an object's name that flag is false, in memory only; anywhere else it is what SSMS had.
    /// One per query window; the language service and its preferences are shared by all of them.
    /// </summary>
    internal sealed class SsmsTipGate
    {
        private static object _preferences;
        private static PropertyInfo _enableQuickInfo;
        private static bool _unavailable;
        private static bool _closed;
        private static bool _original;

        private readonly IWpfTextView _view;
        private int _version = -1;
        private int _start;
        private int _end;

        private SsmsTipGate(IWpfTextView view)
        {
            _view = view;
            _view.VisualElement.MouseMove += OnMouseMove;
            _view.VisualElement.MouseLeave += OnMouseLeave;
            _view.Closed += OnClosed;
        }

        public static void Attach(IWpfTextView view)
        {
            if (view != null && !view.IsClosed) new SsmsTipGate(view);
        }

        private void OnMouseMove(object sender, MouseEventArgs e) => Guard(() =>
        {
            if (!ObjectHover.On || !_view.HasAggregateFocus || _unavailable)
            {
                Forget();
                return;
            }
            var mouse = e.GetPosition(_view.VisualElement);
            var line = _view.TextViewLines?.GetTextViewLineContainingYCoordinate(mouse.Y + _view.ViewportTop);
            var point = line?.GetBufferPositionFromXCoordinate(mouse.X + _view.ViewportLeft);
            if (point == null)
            {
                Forget();
                return;
            }
            int at = point.Value.Position;
            int version = point.Value.Snapshot.Version.VersionNumber;
            if (version == _version && at >= _start && at < _end) return; // still on the name looked up last

            var o = ObjectHover.At(_view, point.Value, out var span);
            if (span == null)
            {
                Forget();
                return;
            }
            _version = version;
            _start = span.Value.Start.Position;
            _end = span.Value.End.Position;
            if (o != null) Close(_view);
            else Open();
        });

        private void OnMouseLeave(object sender, MouseEventArgs e) => Guard(Forget);

        private void OnClosed(object sender, EventArgs e)
        {
            _view.VisualElement.MouseMove -= OnMouseMove;
            _view.VisualElement.MouseLeave -= OnMouseLeave;
            _view.Closed -= OnClosed;
            Guard(Forget);
        }

        /// <summary>Off any name: SSMS's tooltip as it was, and the next name looked up afresh.</summary>
        private void Forget()
        {
            _version = -1;
            Open();
        }

        private static void Close(ITextView view)
        {
            if (_closed || !Find(view)) return;
            _original = (bool)_enableQuickInfo.GetValue(_preferences);
            _enableQuickInfo.SetValue(_preferences, false);
            _closed = true;
        }

        private static void Open()
        {
            if (!_closed) return;
            _closed = false;
            _enableQuickInfo.SetValue(_preferences, _original);
        }

        /// <summary>
        /// SSMS's language preferences, from the view's data tip filter (the editor keeps it in the view's properties
        /// under IVsTextViewFilter): filter.CodeWindowManager.LanguageService.Preferences. Until the window has its
        /// filter it is looked for again; a filter without that path is logged once and the tooltip left alone.
        /// </summary>
        private static bool Find(ITextView view)
        {
            if (_enableQuickInfo != null) return true;
            if (_unavailable) return false;
            object filter = null;
            foreach (var kv in view.Properties.PropertyList)
            {
                if (kv.Key is Type t && t.Name == "IVsTextViewFilter")
                {
                    filter = kv.Value;
                    break;
                }
            }
            if (filter == null) return false;

            var preferences = Prop(Prop(Prop(filter, "CodeWindowManager"), "LanguageService"), "Preferences");
            var flag = preferences?.GetType().GetProperty("EnableQuickInfo", BindingFlags.Public | BindingFlags.Instance);
            if (flag == null || flag.PropertyType != typeof(bool) || !flag.CanRead || !flag.CanWrite)
            {
                _unavailable = true;
                Log.Write($"Hover details: SSMS's tooltip switch was not found on {filter.GetType().FullName}; its tooltip may show next to Quill's");
                return false;
            }
            _preferences = preferences;
            _enableQuickInfo = flag;
            Log.Write("Hover details: SSMS's own tooltip is kept off the names Quill shows details for");
            return true;
        }

        private static object Prop(object o, string name) =>
            o?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o);

        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _unavailable = true;
                QuillHost.LogOnce("hover-gate-error", "Hover details: keeping SSMS's tooltip off failed, so it is left alone: " + ex);
            }
        }
    }

#if SSMS21
    /// <summary>SSMS 21 and 22 show Quick Info from the async sources only.</summary>
    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [Name("Quill object details")]
    [ContentType("text")]
    internal sealed class ObjectQuickInfoSourceProvider : IAsyncQuickInfoSourceProvider
    {
        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) => new ObjectQuickInfoSource(textBuffer);
    }

    internal sealed class ObjectQuickInfoSource : IAsyncQuickInfoSource
    {
        private readonly ITextBuffer _buffer;

        public ObjectQuickInfoSource(ITextBuffer buffer)
        {
            _buffer = buffer;
        }

        /// <summary>Asked on a background thread; the connection, the metadata and the panel are the UI thread's.</summary>
        public Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || !ObjectHover.On) return Task.FromResult<QuickInfoItem>(null);
            return dispatcher.InvokeAsync(() => Item(session), DispatcherPriority.Normal, cancellationToken).Task;
        }

        private QuickInfoItem Item(IAsyncQuickInfoSession session)
        {
            try
            {
                var point = session.GetTriggerPoint(_buffer.CurrentSnapshot);
                if (point == null) return null;
                var o = ObjectHover.At(session.TextView, point.Value, out var span);
                if (o == null || span == null) return null;
                var applicable = span.Value.Snapshot.CreateTrackingSpan(span.Value, SpanTrackingMode.EdgeInclusive);
                return new QuickInfoItem(applicable, ObjectHover.Panel(o, session.TextView));
            }
            catch (Exception ex)
            {
                Log.Error("hover details", ex);
                return null;
            }
        }

        public void Dispose()
        {
        }
    }
#else
    /// <summary>SSMS 17 to 20 (VS 2015 to 2017 editors) still ask the older Quick Info sources, on the UI thread.</summary>
    [Export(typeof(IQuickInfoSourceProvider))]
    [Name("Quill object details")]
    [ContentType("text")]
    internal sealed class ObjectQuickInfoSourceProvider : IQuickInfoSourceProvider
    {
        public IQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer) => new ObjectQuickInfoSource(textBuffer);
    }

    internal sealed class ObjectQuickInfoSource : IQuickInfoSource
    {
        private readonly ITextBuffer _buffer;

        public ObjectQuickInfoSource(ITextBuffer buffer)
        {
            _buffer = buffer;
        }

        public void AugmentQuickInfoSession(IQuickInfoSession session, IList<object> quickInfoContent, out ITrackingSpan applicableToSpan)
        {
            applicableToSpan = null;
            if (!ObjectHover.On) return;
            try
            {
                var point = session.GetTriggerPoint(_buffer.CurrentSnapshot);
                if (point == null) return;
                var o = ObjectHover.At(session.TextView, point.Value, out var span);
                if (o == null || span == null) return;
                quickInfoContent.Add(ObjectHover.Panel(o, session.TextView));
                applicableToSpan = span.Value.Snapshot.CreateTrackingSpan(span.Value, SpanTrackingMode.EdgeInclusive);
            }
            catch (Exception ex)
            {
                Log.Error("hover details", ex);
            }
        }

        public void Dispose()
        {
        }
    }
#endif
}
