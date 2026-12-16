using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Vim;

namespace Quill.Ssms.Features.Vim
{
    /// <summary>
    /// Vim's g; and g, on top of VsVim, which has no change list: g; goes back to where the text was changed
    /// (3g; three changes back), g, forward again. Each document keeps its own list (<see cref="ChangeList{T}"/>,
    /// Vim's rules), of tracking points that move with later edits. The keys come the way surround's do: from the
    /// view's IVimBuffer.KeyInputStart, taking ; or , while VsVim waits after a g in normal mode.
    /// </summary>
    internal sealed class VsVimChangeList
    {
        private static readonly Regex PendingG = new Regex(@"^(\d*)g$");

        /// <summary>The document's list, in its text buffer's properties.</summary>
        private const string ListKey = "Quill.VsVimChangeList";

        private readonly IWpfTextView _view;
        private VsVimApi _api;
        private object _buffer;
        private Delegate _handler;
        private bool _broken;

        private VsVimChangeList(IWpfTextView view)
        {
            _view = view;
        }

        public static void Attach(IWpfTextView view)
        {
            if (view.Properties.ContainsProperty(typeof(VsVimChangeList))) return;
            Track(view.TextBuffer);
            var hook = new VsVimChangeList(view);
            view.Properties.AddProperty(typeof(VsVimChangeList), hook);
            view.Closed += hook.OnClosed;
            if (!hook.TryHook()) view.GotAggregateFocus += hook.OnFocus;
        }

        // ---------------------------------------------------------------- recording changes

        private static ChangeList<ITrackingPoint> ListOf(ITextBuffer buffer) =>
            buffer.Properties.TryGetProperty(ListKey, out ChangeList<ITrackingPoint> list) ? list : null;

        private static void Track(ITextBuffer buffer)
        {
            if (buffer.Properties.ContainsProperty(ListKey)) return;
            buffer.Properties.AddProperty(ListKey, new ChangeList<ITrackingPoint>());
            buffer.Changed += OnChanged;
        }

        private static void OnChanged(object sender, TextContentChangedEventArgs e)
        {
            try
            {
                if (e.Changes.Count == 0 || !(sender is ITextBuffer buffer)) return;
                var change = e.Changes[0];
                var snapshot = e.After;
                // Vim's mark: the last character put in, or where text was taken out.
                int at = change.NewLength > 0 ? change.NewEnd - 1 : change.NewPosition;
                at = Math.Max(0, Math.Min(at, snapshot.Length));
                var line = snapshot.GetLineFromPosition(at);
                var list = ListOf(buffer);
                if (list == null) return;
                int newestLine = -1, newestColumn = 0;
                if (list.Newest != null)
                {
                    var point = list.Newest.GetPoint(snapshot);
                    var newest = snapshot.GetLineFromPosition(point.Position);
                    newestLine = newest.LineNumber;
                    newestColumn = point.Position - newest.Start.Position;
                }
                list.Add(snapshot.CreateTrackingPoint(at, PointTrackingMode.Negative), line.LineNumber, at - line.Start.Position, newestLine, newestColumn);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("vsvim-changelist-record", "VsVim change list (recording): " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- g; and g,

        private void OnFocus(object sender, EventArgs e)
        {
            if (TryHook() || _broken) _view.GotAggregateFocus -= OnFocus;
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _view.Closed -= OnClosed;
            _view.GotAggregateFocus -= OnFocus;
            try
            {
                if (_handler != null && _buffer != null) _api.KeyInputStart.RemoveEventHandler(_buffer, _handler);
            }
            catch (Exception ex)
            {
                Log.Write("VsVim change list (unhook): " + ex.Message);
            }
            _handler = null;
            _buffer = null;
        }

        private bool TryHook()
        {
            if (_handler != null) return true;
            if (_broken || _view.IsClosed) return false;
            try
            {
                var api = VsVimApi.Get();
                if (api == null) return false;
                var buffer = api.VimBufferOf(_view);
                if (buffer == null) return false;
                var method = typeof(VsVimChangeList).GetMethod(nameof(OnKeyInputStart), BindingFlags.Instance | BindingFlags.NonPublic);
                var handler = Delegate.CreateDelegate(api.KeyInputStart.EventHandlerType, this, method);
                api.KeyInputStart.AddEventHandler(buffer, handler);
                _api = api;
                _buffer = buffer;
                _handler = handler;
                QuillHost.LogOnce("vsvim-changelist", "VsVim found: change list (g; g,) is on");
                return true;
            }
            catch (Exception ex)
            {
                _broken = true;
                Log.Error("VsVim change list (hook)", ex);
                return false;
            }
        }

        /// <summary>IVimBuffer.KeyInputStart: ; or , right after g (and maybe a count) in normal mode.</summary>
        private void OnKeyInputStart(object sender, EventArgs e)
        {
            try
            {
                if (_buffer == null || !(QuillHost.Engine?.Settings?.Vim?.ChangeList ?? true)) return;
                var key = _api.KeyInputOf(e);
                char ch = _api.Char(key);
                if ((ch != ';' && ch != ',') || !_api.IsPlain(key) || _api.ModeKind(_buffer) != VsVimApi.Normal) return;
                var pending = PendingG.Match(_api.NormalCommand(_buffer));
                if (!pending.Success || !_api.WaitingForMoreInput(_buffer) || _api.HasBufferedKeys(_buffer)) return;
                _api.SetHandled(e);
                _api.ResetNormalMode(_buffer);
                int count = pending.Groups[1].Length > 0 && int.TryParse(pending.Groups[1].Value, out int n) && n > 0 ? n : 1;
                Go(ch == ';' ? count : -count);
            }
            catch (Exception ex)
            {
                _broken = true;
                Log.Error("VsVim change list", ex);
                OnClosed(null, EventArgs.Empty);
            }
        }

        private void Go(int count)
        {
            var list = ListOf(_view.TextBuffer) ?? new ChangeList<ITrackingPoint>();
            if (!list.TryMove(count, out var entry, out string error))
            {
                QuillHost.SetStatus(error);
                return;
            }
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int at = entry.GetPosition(snapshot);
            // Normal mode stands on a character: not past the end of a line that has some.
            var line = snapshot.GetLineFromPosition(at);
            if (at >= line.End.Position && line.Length > 0) at = line.End.Position - 1;
            _view.Caret.MoveTo(new SnapshotPoint(snapshot, at));
            _view.Selection.Clear();
            _view.Caret.EnsureVisible();
            QuillHost.SetStatus("");
        }
    }
}
