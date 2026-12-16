using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.Text.Editor;

namespace Quill.Ssms.Features.Vim
{
    /// <summary>The VsVim members Quill uses, found once by name in the loaded Vim.Core.</summary>
    internal sealed class VsVimApi
    {
        public const int Normal = 1, VisualCharacter = 4, VisualLine = 5;
        public const int EscapeKey = 4; // VimKey.Escape
        private const int ShiftModifier = 4; // VimKeyModifiers.Shift

        private static VsVimApi _instance;
        private static Assembly _seen;

        private Type _vimTextBuffer, _vim, _vimBuffer, _normalMode, _commandRunner, _mode, _modeKind, _modeArgument;
        private PropertyInfo _vimOfTextBuffer, _modeKindOf, _normalModeOf, _bufferedKeyInputs, _commandOf, _runnerOf, _waiting;
        private PropertyInfo _keyInputOfArgs, _char, _key, _modifiers, _handled, _modeArgumentNone;
        private MethodInfo _tryGetVimBuffer, _onEnter, _switchMode;

        public EventInfo KeyInputStart { get; private set; }

        public static VsVimApi Get()
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Vim.Core");
            if (assembly == null) return null;
            if (_instance != null && ReferenceEquals(_seen, assembly)) return _instance;
            var api = new VsVimApi();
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
