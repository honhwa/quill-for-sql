using System;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Quill.Core.Completion;
using Quill.Core.Settings;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.SignatureHelp
{
    /// <summary>
    /// Parameter info for one SQL editor view, driven by <see cref="SqlCommandFilter"/>:
    /// - typing "(", "," or the space after "exec name" opens it (completion.autoParameterInfo); Ctrl+Shift+Space
    ///   always does;
    /// - while it is open, every edit and caret move recomputes the call: the bold parameter follows the caret, a
    ///   different call (e.g. the outer one after ")") replaces the tooltip, leaving the call closes it;
    /// - Esc closes it and still reaches the editor (so ViEmu leaves insert mode on the same key).
    /// </summary>
    internal sealed class SignatureHelpController : IViewCommandHandler
    {
        /// <summary>"exec [@rc =] [schema.]name " with the caret right after the first space.</summary>
        private static readonly Regex ExecNameBeforeCaret = new Regex(
            @"\bexec(?:ute)?\s+(?:@\w+\s*=\s*)?(?:\[[^\]]+\]|[\w#$@]+)(?:\s*\.\s*(?:\[[^\]]+\]|[\w#$@]+))*\s$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly IWpfTextView _view;
        private readonly SqlCommandFilter _filter;
        private ISignatureHelpSession _session;
        private QuillSignature _signature;
        private bool _updateQueued;

        public SignatureHelpController(IWpfTextView view, SqlCommandFilter filter)
        {
            _view = view;
            _filter = filter;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.TextBuffer.Changed += OnTextChanged;
            _view.Closed += OnClosed;
        }

        private static CompletionSettings Settings => QuillHost.Engine.Settings.Completion;

        private static bool Enabled => !SignatureHelpFeature.Disabled && SignatureHelpFeature.Broker != null && Settings.Enabled;

        private bool Active => _session != null && !_session.IsDismissed;

        private int Caret => _view.Caret.Position.BufferPosition.Position;

        // ---------------------------------------------------------------- commands

        public bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            if (group != Guids.VSStd2K) return false;
            switch (id)
            {
                case Std2KCmd.ParamInfo:
                    if (!Enabled) return false;
                    Dismiss();
                    // Nothing of Quill's here: let the command go on (SSMS may have its own).
                    return Show(explicitRequest: true);

                case Std2KCmd.Cancel:
                    if (Active) Dismiss();
                    return false;
            }
            return false;
        }

        public void AfterTypeChar(char ch)
        {
            try
            {
                if (!Enabled)
                {
                    if (Active) Dismiss();
                    return;
                }
                if (Active)
                {
                    QueueUpdate();
                    return;
                }
                if (!Settings.AutoParameterInfo) return;
                if (ch == '(' || ch == ',' || (ch == ' ' && AfterExecName())) Show(explicitRequest: false);
            }
            catch (Exception ex)
            {
                Fail("typing", ex);
            }
        }

        public bool QueryStatus(Guid group, ref OLECMD cmd)
        {
            if (group != Guids.VSStd2K || cmd.cmdID != Std2KCmd.ParamInfo || !Enabled) return false;
            cmd.cmdf = OleCmdFlags.Supported | OleCmdFlags.Enabled;
            return true;
        }

        // ---------------------------------------------------------------- sessions

        private bool Show(bool explicitRequest)
        {
            try
            {
                var r = Compute();
                if (r == null)
                {
                    if (explicitRequest) QuillHost.SetStatus("Quill: no parameter info here");
                    return false;
                }
                return Present(r);
            }
            catch (Exception ex)
            {
                Fail("show", ex);
                return false;
            }
        }

        private SignatureHelpResult Compute()
        {
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            string text = snapshot.GetText();
            int caret = Caret;
            ICompletionMetadata md = null;
            try
            {
                md = _filter.Completion?.MetadataFor(text, caret);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("signature-metadata", "Parameter info: no database metadata (" + ex.Message + "); built-in functions only");
            }
            return QuillHost.Engine.SignatureAt(text, caret, md);
        }

        private bool Present(SignatureHelpResult r)
        {
            var broker = SignatureHelpFeature.Broker;
            if (broker == null) return false;
            var snapshot = _view.TextBuffer.CurrentSnapshot;
            int caret = Caret;
            int start = Math.Max(0, Math.Min(r.ApplicableStart, snapshot.Length));
            int end = Math.Max(start, Math.Min(Math.Max(r.ApplicableStart + r.ApplicableLength, caret), snapshot.Length));
            var span = snapshot.CreateTrackingSpan(start, end - start, SpanTrackingMode.EdgeInclusive);
            var signature = new QuillSignature(span, r.Signature, r.ActiveParameter);

            var session = broker.CreateSignatureHelpSession(_view, snapshot.CreateTrackingPoint(caret, PointTrackingMode.Positive), true);
            session.Properties.AddProperty(typeof(QuillSignature), signature);
            session.Dismissed += OnSessionDismissed;
            _session = session;
            _signature = signature;
            session.Start();
            if (session.IsDismissed)
            {
                Clear();
                return false;
            }
            if (session.SelectedSignature != signature && session.Signatures.Contains(signature)) session.SelectedSignature = signature;
            return true;
        }

        private void QueueUpdate()
        {
            if (_updateQueued) return;
            _updateQueued = true;
            _view.VisualElement.Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)Update);
        }

        /// <summary>Follows the caret: new current parameter, another call, or close.</summary>
        private void Update()
        {
            _updateQueued = false;
            try
            {
                if (!Active || _view.IsClosed) return;
                if (!Enabled)
                {
                    Dismiss();
                    return;
                }
                var r = Compute();
                if (r == null)
                {
                    Dismiss();
                    return;
                }
                var signature = _signature;
                int start = signature.ApplicableToSpan.GetStartPoint(_view.TextBuffer.CurrentSnapshot).Position;
                if (start != r.ApplicableStart || !string.Equals(r.Signature.Label, signature.Info.Label, StringComparison.Ordinal))
                {
                    Dismiss();
                    Present(r);
                    return;
                }
                signature.SetCurrent(r.ActiveParameter);
            }
            catch (Exception ex)
            {
                Fail("update", ex);
            }
        }

        private void OnSessionDismissed(object sender, EventArgs e)
        {
            if (sender is ISignatureHelpSession s) s.Dismissed -= OnSessionDismissed;
            if (ReferenceEquals(sender, _session)) Clear();
        }

        private void Dismiss()
        {
            var s = _session;
            Clear();
            if (s != null && !s.IsDismissed) s.Dismiss();
        }

        private void Clear()
        {
            _session = null;
            _signature = null;
        }

        // ---------------------------------------------------------------- events

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            if (Active) QueueUpdate();
        }

        /// <summary>Edits that leave the caret in place (Delete, undo, paste elsewhere) can change the call too.</summary>
        private void OnTextChanged(object sender, TextContentChangedEventArgs e)
        {
            if (Active) QueueUpdate();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.TextBuffer.Changed -= OnTextChanged;
            _view.Closed -= OnClosed;
            try
            {
                Dismiss();
            }
            catch (Exception ex)
            {
                Log.Write("parameter info on close: " + ex.Message);
            }
        }

        private bool AfterExecName()
        {
            var caret = _view.Caret.Position.BufferPosition;
            var line = caret.GetContainingLine();
            int length = caret.Position - line.Start.Position;
            if (length < 6) return false;
            return ExecNameBeforeCaret.IsMatch(line.Snapshot.GetText(line.Start.Position, length));
        }

        private void Fail(string what, Exception ex)
        {
            SignatureHelpFeature.Fail(what, ex);
            try
            {
                Dismiss();
            }
            catch
            {
                // Already failing; the session goes away with the view.
            }
        }
    }
}
