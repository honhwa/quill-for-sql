using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// Command filter in a SQL editor's command chain.
    ///
    /// - Edit.FormatDocument / Edit.FormatSelection (VSStd2K FORMATDOCUMENT / FORMATSELECTION) are reported
    ///   enabled and handled by Quill. ViEmu implements vim's = (gg=G, ==, =ap) by selecting the lines and
    ///   executing Edit.FormatSelection, so this is what makes = format T-SQL.
    /// - ';' typed (formatting.formatOnSemicolon) and Paste (formatting.formatOnPaste) run first, then the
    ///   statement / pasted span is formatted.
    /// - Completion keys (typing, Tab, Enter, Esc, arrows, Ctrl+Space, Ctrl+J) go to the view's
    ///   <see cref="CompletionController"/> first, then to the feature handlers (<see cref="AddHandler"/>).
    /// - Everything else goes to the next target. Nothing is ever thrown out of here.
    /// </summary>
    [ComVisible(true)]
    internal sealed class SqlCommandFilter : IOleCommandTarget
    {
        private readonly IWpfTextView _view;
        private readonly CompletionController _completion;
        private readonly List<IViewCommandHandler> _handlers = new List<IViewCommandHandler>();

        public SqlCommandFilter(IWpfTextView view, string file, CompletionController completion)
        {
            _view = view;
            File = file;
            _completion = completion;
        }

        /// <summary>The next command target in the view's chain (set right after AddCommandFilter).</summary>
        internal IOleCommandTarget Next { get; set; }

        /// <summary>Document name for messages.</summary>
        internal string File { get; }

        internal ITextView View => _view;

        internal IWpfTextView WpfView => _view;

        /// <summary>The view's completion controller, or null when completion could not start.</summary>
        internal CompletionController Completion => _completion;

        /// <summary>
        /// Adds a feature's command handler (parameter info, keyword case, ...). Handlers see commands after
        /// completion has had its turn, in the order they were added.
        /// </summary>
        internal void AddHandler(IViewCommandHandler handler)
        {
            if (handler != null) _handlers.Add(handler);
        }

        public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
        {
            try
            {
                // Quill's own commands (menus while a query window has focus): answered here, because the package
                // that owns them may not be loaded yet (QuillPackage.QueryStatusCommands).
                if (pguidCmdGroup == Guids.CmdSet && prgCmds != null)
                {
                    int hr = QuillPackage.QueryStatusCommands(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
                    if (hr == HResult.S_OK) return hr;
                }
                if (prgCmds != null && _handlers.Count > 0 && HandlersQueryStatus(pguidCmdGroup, cCmds, prgCmds))
                    return HResult.S_OK;
                if (pguidCmdGroup == Guids.VSStd97 && prgCmds != null && Has(prgCmds, cCmds, Std97Cmd.GotoDefn))
                {
                    // Go To Definition is Show in Object Explorer on an object's name (Exec), and SSMS's otherwise.
                    NextQueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
                    for (int i = 0; i < cCmds && i < prgCmds.Length; i++)
                    {
                        if (prgCmds[i].cmdID == Std97Cmd.GotoDefn) prgCmds[i].cmdf = OleCmdFlags.Supported | OleCmdFlags.Enabled;
                    }
                    return HResult.S_OK;
                }
                if (pguidCmdGroup == Guids.VSStd2K && prgCmds != null && CompletionOn && IsCompletionCommand(prgCmds, cCmds))
                {
                    // Ctrl+Space / Ctrl+J are Quill's when completion is on (SSMS's own list stays out of the way).
                    NextQueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
                    for (int i = 0; i < cCmds && i < prgCmds.Length; i++)
                    {
                        if (prgCmds[i].cmdID == Std2KCmd.CompleteWord || prgCmds[i].cmdID == Std2KCmd.ShowMemberList)
                            prgCmds[i].cmdf = OleCmdFlags.Supported | OleCmdFlags.Enabled;
                    }
                    return HResult.S_OK;
                }
                if (pguidCmdGroup == Guids.VSStd2K && prgCmds != null && IsFormatCommand(prgCmds, cCmds, out bool all))
                {
                    if (!all && Next != null) Next.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
                    for (int i = 0; i < cCmds && i < prgCmds.Length; i++)
                    {
                        if (IsFormatCommand(prgCmds[i].cmdID)) prgCmds[i].cmdf = OleCmdFlags.Supported | OleCmdFlags.Enabled;
                    }
                    return HResult.S_OK;
                }
            }
            catch (Exception ex)
            {
                Log.Error("QueryStatus", ex);
            }
            return NextQueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
        }

        private static bool Has(OLECMD[] prgCmds, uint cCmds, uint id)
        {
            for (int i = 0; i < cCmds && i < prgCmds.Length; i++)
                if (prgCmds[i].cmdID == id) return true;
            return false;
        }

        /// <summary>Ctrl+Shift+T is down: the keys of Reopen Closed Tab, not Transpose Word from a menu or another binding.</summary>
        private static bool ReopenKeysDown()
        {
            try
            {
                return System.Windows.Input.Keyboard.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift) &&
                       System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.T);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
        {
            try
            {
                if (pguidCmdGroup == Guids.VSStd2K)
                {
                    // SSMS 22's editor binds Ctrl+Shift+T to Transpose Word, ahead of Quill's Reopen Closed Tab (a
                    // global binding), and its Transpose Word can loop forever. Ctrl+Shift+T reopens the last closed window.
                    if (nCmdID == Std2KCmd.TransposeWord && ReopenKeysDown())
                    {
                        if (!OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) Features.Tabs.TabsFeature.ReopenLastClosed();
                        return HResult.S_OK;
                    }
                    if (nCmdID != Std2KCmd.TypeChar && CompletionOn)
                    {
                        var group = pguidCmdGroup;
                        if (_completion.TryHandle(nCmdID, () => NextExec(ref group, nCmdID, nCmdexecopt, pvaIn, pvaOut), out int handled))
                            return handled;
                    }
                    if (nCmdID != Std2KCmd.TypeChar && HandlersExec(pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut, out int byHandler))
                        return byHandler;
                    switch (nCmdID)
                    {
                        case Std2KCmd.FormatDocument:
                            if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) return HResult.S_OK;
                            EditorFormatter.FormatDocument(_view, File);
                            return HResult.S_OK;

                        case Std2KCmd.FormatSelection:
                            if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt)) return HResult.S_OK;
                            EditorFormatter.FormatSelection(_view, File);
                            return HResult.S_OK;

                        case Std2KCmd.TypeChar:
                        {
                            char ch = TypedChar(pvaIn);
                            bool completion = CompletionOn;
                            if (completion) _completion.BeforeTypeChar(ch);
                            int hr = QuillHost.Engine.Settings.Formatting.FormatOnSemicolon && ch == ';'
                                ? ExecThenFormat(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut, pasted: false)
                                : NextExec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
                            if (completion && hr >= 0)
                            {
                                try
                                {
                                    _completion.AfterTypeChar(ch);
                                }
                                catch (Exception ex)
                                {
                                    Log.Error("completion after typing", ex);
                                }
                            }
                            if (hr >= 0) HandlersAfterTypeChar(ch);
                            return hr;
                        }

                        case Std2KCmd.Paste:
                            if (QuillHost.Engine.Settings.Formatting.FormatOnPaste)
                                return ExecThenFormat(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut, pasted: true);
                            break;
                    }
                }
                else if (HandlersExec(pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut, out int otherHandled))
                {
                    return otherHandled;
                }
                if (pguidCmdGroup == Guids.VSStd97 && nCmdID == Std97Cmd.Paste)
                {
                    if (QuillHost.Engine.Settings.Formatting.FormatOnPaste)
                        return ExecThenFormat(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut, pasted: true);
                }
                if (pguidCmdGroup == Guids.VSStd97 && nCmdID == Std97Cmd.GotoDefn)
                {
                    // VsVim's gd runs Edit.GoToDefinition with the word as its argument: one argument, the rest of the line.
                    if (OleCmdExecOpt.IsQueryParameterList(nCmdexecopt))
                    {
                        if (pvaOut != IntPtr.Zero) Marshal.GetNativeVariantForObject("$", pvaOut);
                        return HResult.S_OK;
                    }
                    if (Features.Search.ScriptObjectCommand.TryShow()) return HResult.S_OK;
                }
            }
            catch (Exception ex)
            {
                // Format commands are fully handled above; anything that fails before reaching the next target
                // falls through so the command still runs normally.
                Log.Error($"Exec {pguidCmdGroup}:{nCmdID}", ex);
                if (pguidCmdGroup == Guids.VSStd2K && IsFormatCommand(nCmdID))
                {
                    QuillHost.SetStatus("Quill: " + ex.Message);
                    return HResult.S_OK;
                }
            }
            return NextExec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
        }

        /// <summary>Lets the command (typing ';' or Paste) run, then formats what it produced.</summary>
        private int ExecThenFormat(ref Guid group, uint id, uint opt, IntPtr pvaIn, IntPtr pvaOut, bool pasted)
        {
            ITextSnapshot before = null;
            try
            {
                before = _view.TextBuffer.CurrentSnapshot;
            }
            catch (Exception ex)
            {
                Log.Error("snapshot", ex);
            }

            int hr = NextExec(ref group, id, opt, pvaIn, pvaOut);

            try
            {
                if (hr >= 0 && before != null)
                {
                    if (pasted) AfterPaste(before);
                    else AfterSemicolon(before);
                }
            }
            catch (Exception ex)
            {
                Log.Error(pasted ? "format on paste" : "format on semicolon", ex);
            }
            return hr;
        }

        private void AfterSemicolon(ITextSnapshot before)
        {
            var after = _view.TextBuffer.CurrentSnapshot;
            // Nothing inserted: e.g. ViEmu in normal mode, where ';' is a motion.
            if (after.Version.VersionNumber == before.Version.VersionNumber) return;
            int caret = _view.Caret.Position.BufferPosition.Position;
            int semicolon = caret - 1;
            if (semicolon < 0 || semicolon >= after.Length || after[semicolon] != ';') return;
            EditorFormatter.FormatCompletedStatement(_view, File, semicolon);
        }

        private void AfterPaste(ITextSnapshot before)
        {
            var after = _view.TextBuffer.CurrentSnapshot;
            if (after.Version.VersionNumber == before.Version.VersionNumber) return;

            // The pasted span is whatever differs between the two texts (common prefix / suffix trimmed).
            string a = before.GetText();
            string b = after.GetText();
            int max = Math.Min(a.Length, b.Length);
            int prefix = 0;
            while (prefix < max && a[prefix] == b[prefix]) prefix++;
            int suffix = 0;
            while (suffix < max - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
            int length = b.Length - prefix - suffix;
            if (length <= 0) return;
            EditorFormatter.FormatPasted(_view, File, prefix, length);
        }

        private static char TypedChar(IntPtr pvaIn)
        {
            if (pvaIn == IntPtr.Zero) return '\0';
            try
            {
                var value = Marshal.GetObjectForNativeVariant(pvaIn);
                if (value is char c) return c;
                if (value is ushort u) return (char)u;
                if (value is short s) return (char)s;
                if (value is int i) return (char)i;
            }
            catch (Exception ex)
            {
                Log.Write("TYPECHAR argument: " + ex.Message);
            }
            return '\0';
        }

        private bool CompletionOn => _completion != null && _completion.Enabled;

        // ---------------------------------------------------------------- feature handlers

        private bool HandlersExec(Guid group, uint id, uint opt, IntPtr pvaIn, IntPtr pvaOut, out int hr)
        {
            hr = HResult.S_OK;
            foreach (var h in _handlers)
            {
                try
                {
                    var g = group;
                    if (h.TryExec(group, id, pvaIn, () => NextExec(ref g, id, opt, pvaIn, pvaOut), out hr)) return true;
                }
                catch (Exception ex)
                {
                    Log.Error($"{h.GetType().Name}.TryExec {group}:{id}", ex);
                }
            }
            return false;
        }

        private void HandlersAfterTypeChar(char ch)
        {
            foreach (var h in _handlers)
            {
                try
                {
                    h.AfterTypeChar(ch);
                }
                catch (Exception ex)
                {
                    Log.Error($"{h.GetType().Name}.AfterTypeChar", ex);
                }
            }
        }

        /// <summary>True when every command asked about was answered by a handler.</summary>
        private bool HandlersQueryStatus(Guid group, uint count, OLECMD[] cmds)
        {
            bool all = true;
            bool any = false;
            for (int i = 0; i < count && i < cmds.Length; i++)
            {
                bool answered = false;
                foreach (var h in _handlers)
                {
                    try
                    {
                        if (h.QueryStatus(group, ref cmds[i])) { answered = true; break; }
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"{h.GetType().Name}.QueryStatus", ex);
                    }
                }
                any |= answered;
                all &= answered;
            }
            return any && all;
        }

        private static bool IsCompletionCommand(OLECMD[] cmds, uint count)
        {
            for (int i = 0; i < count && i < cmds.Length; i++)
                if (cmds[i].cmdID == Std2KCmd.CompleteWord || cmds[i].cmdID == Std2KCmd.ShowMemberList) return true;
            return false;
        }

        private static bool IsFormatCommand(uint id) => id == Std2KCmd.FormatDocument || id == Std2KCmd.FormatSelection;

        private static bool IsFormatCommand(OLECMD[] cmds, uint count, out bool all)
        {
            bool any = false;
            all = true;
            for (int i = 0; i < count && i < cmds.Length; i++)
            {
                if (IsFormatCommand(cmds[i].cmdID)) any = true;
                else all = false;
            }
            return any;
        }

        private int NextQueryStatus(ref Guid group, uint cCmds, OLECMD[] cmds, IntPtr text)
        {
            var next = Next;
            if (next == null) return HResult.OLECMDERR_E_NOTSUPPORTED;
            try
            {
                return next.QueryStatus(ref group, cCmds, cmds, text);
            }
            catch (Exception ex)
            {
                Log.Error("next QueryStatus", ex);
                return Marshal.GetHRForException(ex);
            }
        }

        private int NextExec(ref Guid group, uint id, uint opt, IntPtr pvaIn, IntPtr pvaOut)
        {
            var next = Next;
            if (next == null) return HResult.OLECMDERR_E_NOTSUPPORTED;
            try
            {
                return next.Exec(ref group, id, opt, pvaIn, pvaOut);
            }
            catch (Exception ex)
            {
                Log.Error($"next Exec {group}:{id}", ex);
                return Marshal.GetHRForException(ex);
            }
        }
    }
}
