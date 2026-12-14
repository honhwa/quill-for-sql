using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Quill.Core.Completion;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Interop;

namespace Quill.Ssms.Features.Refactor
{
    /// <summary>
    /// completion.aliasRenameHint: type over a table alias where it is declared ("from Customer c" to "cu") and a
    /// hint next to it offers "Tab: rename c to cu (4 references)"; Tab renames the references Core binds to that
    /// declaration (its statement and scope only), as one undo unit.
    ///
    /// The session keeps the snapshot from before the alias was first changed. After each pause in typing the
    /// current text must still be that snapshot with only the declaration changed (anything else edited, the
    /// caret moved out of the name, or a space typed after it ends the session), and the references found in
    /// the old snapshot are mapped onto the current one. Esc ends it too. Tab is only taken while the hint is
    /// showing; completion (list, snippets, "*" expansion) has Tab first, and the hint stays away while the
    /// completion list is open.
    /// </summary>
    internal sealed class AliasRenameHint : IViewCommandHandler
    {
        private readonly IWpfTextView _view;
        private readonly SqlCommandFilter _filter;
        private readonly DispatcherTimer _timer;
        private IAdornmentLayer _layer;
        private UIElement _shown;

        // The session: the text before the alias was first changed, the first change, and the alias found there.
        private ITextSnapshot _base;
        private string _baseText;
        private int _editStart, _editEnd;
        private bool _looked;
        private AliasRename _alias;
        private string _oldText;

        // What the hint shows, for the snapshot version it was made for.
        private AliasRenameResult _plan;
        private int _planVersion = -1;
        private bool _applying;

        private AliasRenameHint(IWpfTextView view, SqlCommandFilter filter)
        {
            _view = view;
            _filter = filter;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
            _timer.Tick += (s, e) => Evaluate();
            _view.TextBuffer.Changed += OnBufferChanged;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.LayoutChanged += OnLayoutChanged;
            _view.LostAggregateFocus += OnLostFocus;
            _view.Closed += OnClosed;
        }

        /// <summary>Hooks a SQL editor view (from FeatureHub.AttachView), before keyword case so a rename's Tab never reaches it.</summary>
        public static void Attach(IWpfTextView view, SqlCommandFilter filter)
        {
            if (view == null || filter == null || view.Properties.ContainsProperty(typeof(AliasRenameHint))) return;
            var hint = new AliasRenameHint(view, filter);
            view.Properties.AddProperty(typeof(AliasRenameHint), hint);
            filter.AddHandler(hint);
        }

        private static bool Enabled => QuillHost.Engine.Settings.Completion.AliasRenameHint;

        private bool ListOpen => _filter.Completion?.ListOpen == true;

        // ---------------------------------------------------------------- IViewCommandHandler

        public bool TryExec(Guid group, uint id, IntPtr pvaIn, Func<int> next, out int hr)
        {
            hr = HResult.S_OK;
            if (group != Guids.VSStd2K) return false;
            if (id == Std2KCmd.Cancel)
            {
                if (_base != null) Drop();
                return false;
            }
            if (id != Std2KCmd.Tab || _shown == null || _plan == null || !_plan.Success) return false;
            var now = _view.TextBuffer.CurrentSnapshot;
            if (now.Version.VersionNumber != _planVersion || !_view.Selection.IsEmpty) return false;
            return Apply(now);
        }

        public void AfterTypeChar(char ch)
        {
        }

        public bool QueryStatus(Guid group, ref OLECMD cmd) => false;

        // ---------------------------------------------------------------- events

        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (_applying) return;
            try
            {
                Hide();
                if (!Enabled)
                {
                    Drop();
                    return;
                }
                if (_base == null)
                {
                    if (e.Changes.Count != 1) return;
                    var change = e.Changes[0];
                    if (!TouchesName(e.Before, change.OldPosition, change.OldEnd)) return;
                    _base = e.Before;
                    _baseText = null;
                    _editStart = change.OldPosition;
                    _editEnd = change.OldEnd;
                    _looked = false;
                    _alias = null;
                }
                _timer.Stop();
                _timer.Start();
            }
            catch (Exception ex)
            {
                Log.Error("alias rename hint (change)", ex);
                Drop();
            }
        }

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            if (_base == null || _applying) return;
            Hide();
            _timer.Stop();
            _timer.Start();
        }

        private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e)
        {
            // Scrolling or zooming moves the text under the hint: take it away and place it again.
            if (_shown == null || (e.VerticalTranslation == false && e.OldViewState.ViewportLeft == e.NewViewState.ViewportLeft && e.OldViewState.ViewportWidth == e.NewViewState.ViewportWidth && e.NewOrReformattedLines.Count == 0)) return;
            Hide();
            _timer.Stop();
            _timer.Start();
        }

        private void OnLostFocus(object sender, EventArgs e) => Hide();

        /// <summary>A cheap first look: the change is in or next to a name in the old text (an alias is one).</summary>
        private static bool TouchesName(ITextSnapshot before, int start, int end)
        {
            for (int i = Math.Max(0, start - 1); i < Math.Min(before.Length, end + 1); i++)
                if (IsNameChar(before[i])) return true;
            return false;
        }

        private static bool IsNameChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_' || ch == '@' || ch == '#' || ch == '$' || ch == '[' || ch == ']' || ch == '"';

        // ---------------------------------------------------------------- the session

        private void Evaluate()
        {
            _timer.Stop();
            try
            {
                if (_base == null || _view.IsClosed) return;
                if (!Enabled)
                {
                    Drop();
                    return;
                }
                var now = _view.TextBuffer.CurrentSnapshot;
                if (!_looked)
                {
                    _looked = true;
                    _baseText = _base.GetText();
                    var alias = QuillHost.Engine.AliasDeclarationAt(_baseText, _editStart);
                    if (alias == null || alias.References.Count == 0 || _editStart < alias.Declaration.Start || _editEnd > alias.Declaration.End)
                    {
                        Drop();
                        return;
                    }
                    _alias = alias;
                    _oldText = _baseText.Substring(alias.Declaration.Start, alias.Declaration.Length);
                }

                if (!CurrentName(now, out string name, out int start))
                {
                    Drop();
                    return;
                }
                int caret = _view.Caret.Position.BufferPosition.Position;
                if (caret < start || caret > start + name.Length)
                {
                    Drop();
                    return;
                }
                if (!_view.HasAggregateFocus || !_view.Selection.IsEmpty || ListOpen) return;
                if (name.Length == 0 || string.Equals(name, _oldText, StringComparison.Ordinal)) return;

                var plan = _alias.RenameTo(name);
                // A name still being typed ("[ord") says nothing; a name that is taken says so.
                if (!plan.Success && !plan.Taken) return;
                _plan = plan;
                _planVersion = now.Version.VersionNumber;
                Show(now, start, name, plan);
            }
            catch (Exception ex)
            {
                Log.Error("alias rename hint", ex);
                Drop();
            }
        }

        /// <summary>
        /// The declaration as it reads now, when the text is the old one with only the declaration changed (the
        /// same text before and after it) and it still looks like one name being typed.
        /// </summary>
        private bool CurrentName(ITextSnapshot now, out string name, out int start)
        {
            name = null;
            start = _alias.Declaration.Start;
            int end = _alias.Declaration.End;
            int suffix = _baseText.Length - end;
            int length = now.Length - start - suffix;
            if (length < 0) return false;
            string text = now.GetText();
            if (string.CompareOrdinal(text, 0, _baseText, 0, start) != 0) return false;
            if (string.CompareOrdinal(text, start + length, _baseText, end, suffix) != 0) return false;
            name = text.Substring(start, length);
            return LooksLikeOneName(name);
        }

        private static bool LooksLikeOneName(string name)
        {
            if (name.Length == 0) return true;
            if (name[0] == '[' || name[0] == '"') return name.IndexOf('\n') < 0 && name.IndexOf('\r') < 0;
            foreach (char ch in name)
                if (!(char.IsLetterOrDigit(ch) || ch == '_' || ch == '@' || ch == '#' || ch == '$')) return false;
            return true;
        }

        private bool Apply(ITextSnapshot now)
        {
            var edits = _plan.ReferenceEdits;
            var spans = new SnapshotSpan[edits.Count];
            for (int i = 0; i < edits.Count; i++)
            {
                var e = edits[i];
                var span = new SnapshotSpan(_base, e.Start, e.Length).TranslateTo(now, SpanTrackingMode.EdgeExclusive);
                if (span.GetText() != _baseText.Substring(e.Start, e.Length))
                {
                    Log.Write($"alias rename: reference at {e.Start} changed since the hint was made; nothing renamed");
                    Drop();
                    return false;
                }
                spans[i] = span;
            }

            string oldName = _alias.OldName, newName = _plan.NewName;
            int count = edits.Count;
            var buffer = _view.TextBuffer;
            _applying = true;
            try
            {
                var history = EditorFormatter.GetUndoHistory(buffer);
                using (var transaction = history?.CreateTransaction("Quill rename alias"))
                {
                    using (var edit = buffer.CreateEdit())
                    {
                        for (int i = 0; i < spans.Length; i++) edit.Replace(spans[i], edits[i].NewText);
                        edit.Apply();
                        if (edit.Canceled)
                        {
                            transaction?.Cancel();
                            return false;
                        }
                    }
                    transaction?.Complete();
                }
            }
            catch (Exception ex)
            {
                Log.Error("alias rename", ex);
                return false;
            }
            finally
            {
                _applying = false;
                Drop();
            }
            QuillHost.SetStatus($"Quill: renamed {oldName} to {newName} ({count} {(count == 1 ? "reference" : "references")})");
            return true;
        }

        private void Drop()
        {
            _timer.Stop();
            Hide();
            _base = null;
            _baseText = null;
            _alias = null;
            _plan = null;
            _planVersion = -1;
        }

        // ---------------------------------------------------------------- the hint

        private void Hide()
        {
            if (_shown == null) return;
            try
            {
                _layer?.RemoveAdornment(_shown);
            }
            catch (Exception ex)
            {
                Log.Error("alias rename hint hide", ex);
            }
            _shown = null;
        }

        private void Show(ITextSnapshot now, int start, string name, AliasRenameResult plan)
        {
            Hide();
            if (_layer == null) _layer = _view.GetAdornmentLayer(StarExpansionHint.LayerName);
            var last = new SnapshotPoint(now, start + name.Length - 1);
            var line = _view.GetTextViewLineContainingBufferPosition(last);
            if (line == null || line.VisibilityState != VisibilityState.FullyVisible) return;
            var bounds = line.GetCharacterBounds(last);

            bool dark = StarExpansionHint.IsDark(_view);
            var dim = new SolidColorBrush(dark ? Color.FromRgb(0xB4, 0xB4, 0xB4) : Color.FromRgb(0x5A, 0x5A, 0x5A));
            var box = new Border
            {
                Background = new SolidColorBrush(dark ? Color.FromRgb(0x42, 0x42, 0x45) : Color.FromRgb(0xF6, 0xF6, 0xF6)),
                BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(0x5A, 0x5A, 0x5E) : Color.FromRgb(0xCC, 0xCE, 0xDB)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 1, 5, 2),
                IsHitTestVisible = false,
            };
            var text = new TextBlock
            {
                Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xF1, 0xF1, 0xF1) : Color.FromRgb(0x1E, 0x1E, 0x1E)),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11.5,
            };
            if (plan.Success)
            {
                int n = plan.ReferenceEdits.Count;
                text.Inlines.Add(new Run("Tab") { FontWeight = FontWeights.Bold });
                text.Inlines.Add(new Run(": rename "));
                text.Inlines.Add(new Run(_alias.OldName) { FontWeight = FontWeights.SemiBold });
                text.Inlines.Add(new Run(" to "));
                text.Inlines.Add(new Run(plan.NewName) { FontWeight = FontWeights.SemiBold });
                text.Inlines.Add(new Run($" ({n} {(n == 1 ? "reference" : "references")})") { Foreground = dim });
            }
            else
            {
                text.Inlines.Add(new Run(plan.Error) { Foreground = dim });
            }
            box.Child = text;

            Canvas.SetLeft(box, bounds.Right + 4);
            Canvas.SetTop(box, line.TextTop + line.TextHeight * 0.55);
            _layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, null, box, null);
            _shown = box;
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            _view.TextBuffer.Changed -= OnBufferChanged;
            _view.Caret.PositionChanged -= OnCaretMoved;
            _view.LayoutChanged -= OnLayoutChanged;
            _view.LostAggregateFocus -= OnLostFocus;
            _view.Closed -= OnClosed;
        }
    }
}
