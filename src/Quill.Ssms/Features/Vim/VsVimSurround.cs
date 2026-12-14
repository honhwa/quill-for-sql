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
        private VimApi _api;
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
                var api = VimApi.Get();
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
                    bool stillThere = _pendingVisual ? mode == VimApi.VisualCharacter || mode == VimApi.VisualLine : mode == VimApi.Normal;
                    if (!stillThere)
                    {
                        Cancel("");
                    }
                    else if (vimKey == VimApi.EscapeKey)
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
                if (mode == VimApi.Normal && ch == 's')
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
                else if ((mode == VimApi.VisualCharacter || mode == VimApi.VisualLine) && ch == 'S')
                {
                    var span = _view.Selection.StreamSelectionSpan.SnapshotSpan;
                    _selectionStart = span.Start.Position;
                    _selectionEnd = span.End.Position;
                    _api.SetHandled(e);
                    _pending = SurroundKeys.Visual(mode == VimApi.VisualLine);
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

        /// <summary>The VsVim members Quill uses, found once by name in the loaded Vim.Core.</summary>
        private sealed class VimApi
        {
            public const int Normal = 1, VisualCharacter = 4, VisualLine = 5;
            public const int EscapeKey = 4; // VimKey.Escape
            private const int ShiftModifier = 4; // VimKeyModifiers.Shift

            private static VimApi _instance;
            private static Assembly _seen;

            private Type _vimTextBuffer, _vim, _vimBuffer, _normalMode, _commandRunner, _mode, _modeKind, _modeArgument;
            private PropertyInfo _vimOfTextBuffer, _modeKindOf, _normalModeOf, _bufferedKeyInputs, _commandOf, _runnerOf, _waiting;
            private PropertyInfo _keyInputOfArgs, _char, _key, _modifiers, _handled, _modeArgumentNone;
            private MethodInfo _tryGetVimBuffer, _onEnter, _switchMode;

            public EventInfo KeyInputStart { get; private set; }

            public static VimApi Get()
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Vim.Core");
                if (assembly == null) return null;
                if (_instance != null && ReferenceEquals(_seen, assembly)) return _instance;
                var api = new VimApi();
                api.Load(assembly);
                _seen = assembly;
                _instance = api;
                return api;
            }

            private void Load(Assembly a)
            {
                Type T(string name) => a.GetType(name, throwOnError: true);
                _vimTextBuffer = T("Vim.IVimTextBuffer");
                _vim = T("Vim.IVim");
                _vimBuffer = T("Vim.IVimBuffer");
                _normalMode = T("Vim.INormalMode");
                _commandRunner = T("Vim.ICommandRunner");
                _mode = T("Vim.IMode");
                _modeKind = T("Vim.ModeKind");
                _modeArgument = T("Vim.ModeArgument");
                var keyInputArgs = T("Vim.KeyInputEventArgs");
                var startArgs = T("Vim.KeyInputStartEventArgs");
                var keyInput = T("Vim.KeyInput");

                _vimOfTextBuffer = Need(_vimTextBuffer.GetProperty("Vim"), "IVimTextBuffer.Vim");
                _tryGetVimBuffer = Need(_vim.GetMethod("TryGetVimBuffer"), "IVim.TryGetVimBuffer");
                _modeKindOf = Need(_vimBuffer.GetProperty("ModeKind"), "IVimBuffer.ModeKind");
                _normalModeOf = Need(_vimBuffer.GetProperty("NormalMode"), "IVimBuffer.NormalMode");
                _bufferedKeyInputs = Need(_vimBuffer.GetProperty("BufferedKeyInputs"), "IVimBuffer.BufferedKeyInputs");
                _switchMode = Need(_vimBuffer.GetMethod("SwitchMode", new[] { _modeKind, _modeArgument }), "IVimBuffer.SwitchMode");
                KeyInputStart = Need(_vimBuffer.GetEvent("KeyInputStart"), "IVimBuffer.KeyInputStart");
                _commandOf = Need(_normalMode.GetProperty("Command"), "INormalMode.Command");
                _runnerOf = Need(_normalMode.GetProperty("CommandRunner"), "INormalMode.CommandRunner");
                _waiting = Need(_commandRunner.GetProperty("IsWaitingForMoreInput"), "ICommandRunner.IsWaitingForMoreInput");
                _onEnter = Need(_mode.GetMethod("OnEnter", new[] { _modeArgument }), "IMode.OnEnter");
                _modeArgumentNone = Need(_modeArgument.GetProperty("None", BindingFlags.Public | BindingFlags.Static), "ModeArgument.None");
                _keyInputOfArgs = Need(keyInputArgs.GetProperty("KeyInput"), "KeyInputEventArgs.KeyInput");
                _handled = Need(startArgs.GetProperty("Handled"), "KeyInputStartEventArgs.Handled");
                _char = Need(keyInput.GetProperty("Char"), "KeyInput.Char");
                _key = Need(keyInput.GetProperty("Key"), "KeyInput.Key");
                _modifiers = Need(keyInput.GetProperty("KeyModifiers"), "KeyInput.KeyModifiers");
            }

            private static TMember Need<TMember>(TMember member, string name) where TMember : MemberInfo =>
                member ?? throw new MissingMemberException("VsVim has no " + name);

            /// <summary>The view's IVimBuffer, or null while VsVim has none for it.</summary>
            public object VimBufferOf(ITextView view)
            {
                object textBuffer = null;
                foreach (var kv in view.TextBuffer.Properties.PropertyList)
                {
                    if (kv.Value != null && _vimTextBuffer.IsInstanceOfType(kv.Value))
                    {
                        textBuffer = kv.Value;
                        break;
                    }
                }
                if (textBuffer == null) return null;
                var vim = _vimOfTextBuffer.GetValue(textBuffer);
                if (vim == null) return null;
                var args = new object[] { view, null };
                return (bool)_tryGetVimBuffer.Invoke(vim, args) ? args[1] : null;
            }

            public object KeyInputOf(EventArgs e) => _keyInputOfArgs.GetValue(e);
            public char Char(object key) => (char)_char.GetValue(key);
            public int Key(object key) => Convert.ToInt32(_key.GetValue(key));
            /// <summary>No modifier but Shift (S comes as S with Shift on some keyboards).</summary>
            public bool IsPlain(object key) => (Convert.ToInt32(_modifiers.GetValue(key)) & ~ShiftModifier) == 0;
            public void SetHandled(EventArgs e) => _handled.SetValue(e, true);
            public int ModeKind(object buffer) => Convert.ToInt32(_modeKindOf.GetValue(buffer));
            public string NormalCommand(object buffer) => _commandOf.GetValue(_normalModeOf.GetValue(buffer)) as string ?? "";
            public bool WaitingForMoreInput(object buffer) => (bool)_waiting.GetValue(_runnerOf.GetValue(_normalModeOf.GetValue(buffer)));

            public bool HasBufferedKeys(object buffer) =>
                _bufferedKeyInputs.GetValue(buffer) is IEnumerable keys && keys.GetEnumerator().MoveNext();

            /// <summary>Drops the pending y/d/c: IMode.OnEnter(None) resets normal mode (its command runner and command text).</summary>
            public void ResetNormalMode(object buffer) => _onEnter.Invoke(_normalModeOf.GetValue(buffer), new[] { _modeArgumentNone.GetValue(null) });

            public void SwitchToNormal(object buffer) =>
                _switchMode.Invoke(buffer, new[] { Enum.ToObject(_modeKind, Normal), _modeArgumentNone.GetValue(null) });
        }
    }
}
