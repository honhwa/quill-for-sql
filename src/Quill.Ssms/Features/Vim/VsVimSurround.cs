using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Vim;

namespace Quill.Ssms.Features.Vim
{
    /// <summary>
    /// vim-surround on top of VsVim (SSMS 21 and later): ys{motion}{char}, yss{char}, ds{char}, cs{old}{new} and
    /// S{char} in visual mode. VsVim has no plugin API, so Quill listens to the view's IVimBuffer.KeyInputStart
    /// (raised for each key before VsVim maps or runs it) and takes the keys of a surround command: s while
    /// VsVim waits for the motion of a lone y, d or c, then the keys after it. Everything else stays VsVim's.
    ///
    /// VsVim is reached by reflection only (no reference to Vim.Core), so Quill loads the same without it:
    /// the IVimTextBuffer VsVim keeps in the text buffer's properties gives IVim, and IVim.TryGetVimBuffer the
    /// view's IVimBuffer. Any failure turns the feature off for that view and VsVim works as before.
    /// . does not repeat a surround: VsVim's repeat only knows its own commands.
    /// </summary>
    internal sealed class VsVimSurround
    {
        private readonly IWpfTextView _view;
        private VsVimApi _api;
        private object _buffer;
        private Delegate _handler;
        private bool _broken;

        private SurroundKeys _pending;
        private bool _pendingVisual;
        private int _selectionStart, _selectionEnd;

        private VsVimSurround(IWpfTextView view)
        {
            _view = view;
        }

        public static void Attach(IWpfTextView view)
        {
            if (view.Properties.ContainsProperty(typeof(VsVimSurround))) return;
            var surround = new VsVimSurround(view);
            view.Properties.AddProperty(typeof(VsVimSurround), surround);
            view.Closed += surround.OnClosed;
            if (!surround.TryHook())
            {
                // VsVim makes its buffer for a view in its own view listener, which may run after Quill's.
                view.GotAggregateFocus += surround.OnFocus;
            }
        }

        private void OnFocus(object sender, EventArgs e)
        {
            if (TryHook() || _broken) _view.GotAggregateFocus -= OnFocus;
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _view.Closed -= OnClosed;
            _view.GotAggregateFocus -= OnFocus;
            Unhook();
        }

        private bool TryHook()
        {
            if (_handler != null) return true;
            if (_broken || _view.IsClosed) return false;
            try
            {
                var api = VsVimApi.Get();
                if (api == null) return false; // VsVim is not loaded (SSMS 17-20, or not installed)
                var buffer = api.VimBufferOf(_view);
                if (buffer == null) return false;
                var method = typeof(VsVimSurround).GetMethod(nameof(OnKeyInputStart), BindingFlags.Instance | BindingFlags.NonPublic);
                var handler = Delegate.CreateDelegate(api.KeyInputStart.EventHandlerType, this, method);
                api.KeyInputStart.AddEventHandler(buffer, handler);
                _api = api;
                _buffer = buffer;
                _handler = handler;
                QuillHost.LogOnce("vsvim-surround", "VsVim found: surround (ys, cs, ds, S) is on");
                return true;
            }
            catch (Exception ex)
            {
                _broken = true;
                Log.Error("VsVim surround (hook)", ex);
                return false;
            }
        }

        private void Unhook()
        {
            try
            {
                if (_handler != null && _buffer != null) _api.KeyInputStart.RemoveEventHandler(_buffer, _handler);
            }
            catch (Exception ex)
            {
                Log.Write("VsVim surround (unhook): " + ex.Message);
            }
            _handler = null;
            _buffer = null;
            _pending = null;
        }

        /// <summary>IVimBuffer.KeyInputStart: (object sender, KeyInputStartEventArgs e), bound by contravariance.</summary>
        private void OnKeyInputStart(object sender, EventArgs e)
        {
            try
            {
                if (_buffer == null) return;
                if (!(QuillHost.Engine?.Settings?.Vim?.Surround ?? true))
                {
                    _pending = null;
                    return;
                }
                var key = _api.KeyInputOf(e);
                char ch = _api.Char(key);
                int vimKey = _api.Key(key);
                bool plain = _api.IsPlain(key);
                int mode = _api.ModeKind(_buffer);

                if (_pending != null)
                {
                    bool stillThere = _pendingVisual ? mode == VsVimApi.VisualCharacter || mode == VsVimApi.VisualLine : mode == VsVimApi.Normal;
                    if (!stillThere)
                    {
                        Cancel("");
                    }
                    else if (vimKey == VsVimApi.EscapeKey)
                    {
                        // Normal mode: the Escape only cancels. Visual mode: VsVim also leaves the selection.
                        if (!_pendingVisual) _api.SetHandled(e);
                        Cancel("");
                        return;
                    }
                    else if (ch == '\0' || !plain || char.IsControl(ch))
                    {
                        Cancel(""); // an arrow, a Ctrl key ...: VsVim has it
                        return;
                    }
                    else
                    {
                        _api.SetHandled(e);
                        var keys = _pending;
                        var step = keys.Feed(ch);
                        if (step == SurroundStep.More)
                        {
                            QuillHost.SetStatus(keys.Typed);
                            return;
                        }
                        _pending = null;
                        if (step == SurroundStep.Ready) Run(keys);
                        else QuillHost.SetStatus("");
                        return;
                    }
                }

                if (ch == '\0' || !plain) return;
                if (mode == VsVimApi.Normal && ch == 's')
                {
                    // y, d or c alone (no count, no register) waiting for its motion: ys, ds, cs.
                    string command = _api.NormalCommand(_buffer);
                    if ((command != "y" && command != "d" && command != "c") || !_api.WaitingForMoreInput(_buffer) || _api.HasBufferedKeys(_buffer)) return;
                    _api.SetHandled(e);
                    _api.ResetNormalMode(_buffer);
                    _pending = command == "y" ? SurroundKeys.Add() : command == "d" ? SurroundKeys.Delete() : SurroundKeys.Change();
                    _pendingVisual = false;
                    QuillHost.SetStatus(_pending.Typed);
                }
                else if ((mode == VsVimApi.VisualCharacter || mode == VsVimApi.VisualLine) && ch == 'S')
                {
                    var span = _view.Selection.StreamSelectionSpan.SnapshotSpan;
                    _selectionStart = span.Start.Position;
                    _selectionEnd = span.End.Position;
                    _api.SetHandled(e);
                    _pending = SurroundKeys.Visual(mode == VsVimApi.VisualLine);
                    _pendingVisual = true;
                    QuillHost.SetStatus(_pending.Typed);
                }
            }
            catch (Exception ex)
            {
                // Off for this view: VsVim keeps every key.
                _broken = true;
                Log.Error("VsVim surround", ex);
                Unhook();
            }
        }

        private void Cancel(string status)
        {
            _pending = null;
            QuillHost.SetStatus(status);
        }

        private void Run(SurroundKeys keys)
        {
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            var text = QuillHost.Engine?.Profile?.Text;
            string indent = text == null || text.UseTabs ? "\t" : new string(' ', Math.Max(1, text.IndentSize));
            var plan = Surround.Plan(snapshot.GetText(), caret, keys, _selectionStart, _selectionEnd, indent);

            if (keys.Kind == SurroundKind.Visual) _api.SwitchToNormal(_buffer);
            if (plan == null)
            {
                QuillHost.SetStatus(keys.Kind == SurroundKind.Delete || keys.Kind == SurroundKind.Change
                    ? "Quill: no " + keys.Target + " around the caret"
                    : "");
                return;
            }

            using (var edit = _view.TextBuffer.CreateEdit())
            {
                foreach (var e in plan.Edits)
                    edit.Replace(new Span(e.Start, e.Length), e.Text);
                edit.Apply();
            }
            var after = _view.TextBuffer.CurrentSnapshot;
            _view.Caret.MoveTo(new SnapshotPoint(after, Math.Max(0, Math.Min(plan.Caret, after.Length))));
            _view.Caret.EnsureVisible();
            QuillHost.SetStatus("");
        }
    }
}
