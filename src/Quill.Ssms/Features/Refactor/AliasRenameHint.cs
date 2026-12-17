using System;
using System.Collections.Generic;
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
    /// A rename is remembered, not a session that other edits end: after a pause, an edit that touched an alias's
    /// declaration (one with references) is kept as where the declaration starts (a tracking point) and what it
    /// read. Whenever the caret is in a remembered declaration that reads a new name, Core checks the rename again
    /// against the text as it is then (<see cref="QuillEngine.PendingAliasRename"/>): edits made elsewhere since,
    /// references typed with the old name since, and names taken since all count. So the hint comes back when the
    /// caret returns to the alias. Esc hides it until the caret leaves the name; Tab is only taken while the hint
    /// is showing; completion (list, snippets, "*" expansion) has Tab first, and the hint stays away while the
    /// completion list is open.
    /// </summary>
    internal sealed class AliasRenameHint : IViewCommandHandler
    {
        private const int MaxRemembered = 8;
        private const int MaxChanges = 4;

        /// <summary>A rename typed over a declaration: where it starts and what it read before.</summary>
        private sealed class Remembered
        {
            public ITrackingPoint Start;
            public string OldText;
        }

        private readonly IWpfTextView _view;
        private readonly SqlCommandFilter _filter;
        private readonly DispatcherTimer _timer;
        private IAdornmentLayer _layer;
        private UIElement _shown;

        private readonly List<Remembered> _remembered = new List<Remembered>();
        // Edits that touched a name, looked at after the pause: the text before each and where it was.
        private readonly List<(ITextSnapshot Before, int Start, int End)> _changes = new List<(ITextSnapshot, int, int)>();
        private ITextSnapshot _lastAfter;
        private int _lastStart, _lastEnd;
        private Remembered _dismissed;

        // What the hint shows, for the snapshot version it was made for.
        private PendingAliasRename _plan;
        private Remembered _planFor;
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
                // Hidden until the caret leaves the name (VsVim's Esc to normal mode must not lose the rename).
                if (_shown != null) _dismissed = _planFor;
                Hide();
                return false;
            }
            if (id != Std2KCmd.Tab || _shown == null || _plan == null || !_plan.Result.Success) return false;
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
                    Forget();
                    return;
                }
                if (e.Changes.Count == 1)
                {
                    var change = e.Changes[0];
                    // Typing on where the last edit was (a name being typed) needs no second look.
                    bool continuing = _changes.Count > 0 && ReferenceEquals(e.Before, _lastAfter) && change.OldPosition >= _lastStart && change.OldPosition <= _lastEnd;
                    if (!continuing && _changes.Count < MaxChanges && TouchesName(e.Before, change.OldPosition, change.OldEnd))
                        _changes.Add((e.Before, change.OldPosition, change.OldEnd));
                    _lastAfter = e.After;
                    _lastStart = change.NewPosition;
                    _lastEnd = change.NewEnd;
                }
                if (_changes.Count > 0 || _remembered.Count > 0)
                {
                    _timer.Stop();
                    _timer.Start();
                }
            }
            catch (Exception ex)
            {
                Log.Error("alias rename hint (change)", ex);
                Forget();
            }
        }

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            if (_applying || (_remembered.Count == 0 && _changes.Count == 0)) return;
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

        // ---------------------------------------------------------------- remembered renames

        private void Evaluate()
        {
            _timer.Stop();
            try
            {
                if (_view.IsClosed) return;
                if (!Enabled)
                {
                    Forget();
                    return;
                }
                var now = _view.TextBuffer.CurrentSnapshot;
                Remember(now);
                if (_remembered.Count == 0) return;

                // The remembered declaration the caret is in.
                int caret = _view.Caret.Position.BufferPosition.Position;
                Remembered at = null;
                int start = 0, length = 0;
                for (int i = _remembered.Count - 1; i >= 0 && at == null; i--)
                {
                    int s = _remembered[i].Start.GetPosition(now);
                    var line = now.GetLineFromPosition(s);
                    int n = PendingAliasRename.NameLengthAt(line.GetText(), s - line.Start);
                    if (caret >= s && caret <= s + n)
                    {
                        at = _remembered[i];
                        start = s;
                        length = n;
                    }
                }
                if (at == null)
                {
                    _dismissed = null;
                    return;
                }
                // Deleted, for a new name to be typed: wait for it.
                if (length == 0 || ReferenceEquals(at, _dismissed)) return;
                if (!_view.HasAggregateFocus || !_view.Selection.IsEmpty || ListOpen) return;

                var plan = QuillHost.Engine.PendingAliasRename(now.GetText(), start, at.OldText);
                if (plan == null)
                {
                    // The old name again, no alias there any more, or nothing left that names it.
                    _remembered.Remove(at);
                    return;
                }
                // A name still being typed ("[ord") says nothing; a name that is taken says so.
                if (!plan.Result.Success && !plan.Result.Taken) return;
                _plan = plan;
                _planFor = at;
                _planVersion = now.Version.VersionNumber;
                Show(now, plan);
            }
            catch (Exception ex)
            {
                Log.Error("alias rename hint", ex);
                Forget();
            }
        }

        /// <summary>The edits since the last pause that were made in an alias's declaration, remembered.</summary>
        private void Remember(ITextSnapshot now)
        {
            if (_changes.Count == 0) return;
            var changes = _changes.ToArray();
            _changes.Clear();
            foreach (var (before, editStart, editEnd) in changes)
            {
                string text = before.GetText();
                var alias = QuillHost.Engine.AliasDeclarationAt(text, editStart);
                if (alias == null || alias.References.Count == 0 || editStart < alias.Declaration.Start || editEnd > alias.Declaration.End) continue;
                var point = before.CreateTrackingPoint(alias.Declaration.Start, PointTrackingMode.Negative);
                int position = point.GetPosition(now);
                // Already remembered: what it read first is what the references still say.
                if (_remembered.Exists(r => r.Start.GetPosition(now) == position)) continue;
                _remembered.Add(new Remembered { Start = point, OldText = text.Substring(alias.Declaration.Start, alias.Declaration.Length) });
                if (_remembered.Count > MaxRemembered) _remembered.RemoveAt(0);
            }
        }

        private bool Apply(ITextSnapshot now)
        {
            // The plan was made for this snapshot (checked by the caller): its offsets are current.
            var edits = _plan.Result.ReferenceEdits;
            string oldName = _plan.OldName, newName = _plan.Result.NewName;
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
                        foreach (var e in edits) edit.Replace(new Microsoft.VisualStudio.Text.Span(e.Start, e.Length), e.NewText);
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
                _remembered.Remove(_planFor);
                _plan = null;
                _planFor = null;
                _planVersion = -1;
                Hide();
            }
            QuillHost.SetStatus($"Quill: renamed {oldName} to {newName} ({count} {(count == 1 ? "reference" : "references")})");
            return true;
        }

        private void Forget()
        {
            _timer.Stop();
            Hide();
            _remembered.Clear();
            _changes.Clear();
            _dismissed = null;
            _plan = null;
            _planFor = null;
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

        private void Show(ITextSnapshot now, PendingAliasRename pending)
        {
            Hide();
            var plan = pending.Result;
            if (_layer == null) _layer = _view.GetAdornmentLayer(StarExpansionHint.LayerName);
            var last = new SnapshotPoint(now, pending.Start + pending.Name.Length - 1);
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
                text.Inlines.Add(new Run(pending.OldName) { FontWeight = FontWeights.SemiBold });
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
