using System;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// "Press Tab to expand columns" next to the caret when it rests right after a "*" that Tab would expand
    /// (as SQL Complete shows it); "to bring in the definition" after an ALTER target and "to insert the
    /// parameters" after an EXEC procedure name. Drawn in the view's own adornment layer, so it never takes focus.
    /// </summary>
    internal sealed class StarExpansionHint
    {
        public const string LayerName = "QuillHint";

        [Export(typeof(AdornmentLayerDefinition))]
        [Name(LayerName)]
        [Order(After = PredefinedAdornmentLayers.Text)]
        internal static AdornmentLayerDefinition Layer = null;

        private readonly IWpfTextView _view;
        private readonly Func<bool> _listOpen;
        private readonly Func<string, int, ExpansionKind> _canExpand;
        private readonly DispatcherTimer _timer;
        private IAdornmentLayer _layer;
        private UIElement _shown;
        // The last spot that was checked, so resting there does not run the expansion again.
        private int _checkedVersion = -1;
        private int _checkedCaret = -1;
        private ExpansionKind _checkedResult;

        // "alter view|proc|procedure|function|trigger name" or "exec [@rc =] name" before the caret on its line:
        // the only places a name expands.
        private static readonly System.Text.RegularExpressions.Regex AlterLine = new System.Text.RegularExpressions.Regex(
            @"\balter\s+(proc|procedure|function|view|trigger)\s+\S+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex ExecLine = new System.Text.RegularExpressions.Regex(
            @"\bexec(ute)?\s+(@\w+\s*=\s*)?(\[[^\]]*\]|[\w@#$]+)(\s*\.\s*(\[[^\]]*\]|[\w@#$]+)){0,2}$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        public StarExpansionHint(IWpfTextView view, Func<bool> listOpen, Func<string, int, ExpansionKind> canExpand)
        {
            _view = view;
            _listOpen = listOpen;
            _canExpand = canExpand;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
            _timer.Tick += OnTimer;
            _view.Caret.PositionChanged += OnChanged;
            _view.TextBuffer.Changed += OnChanged;
            _view.LayoutChanged += OnLayoutChanged;
            _view.LostAggregateFocus += OnLostFocus;
            _view.Closed += OnClosed;
        }

        public void Hide()
        {
            _timer.Stop();
            if (_shown == null) return;
            try
            {
                _layer?.RemoveAdornment(_shown);
            }
            catch (Exception ex)
            {
                Log.Error("hint hide", ex);
            }
            _shown = null;
        }

        // The check waits for the timer: while a typed "*" is being inserted, the caret has not moved past it yet.
        private void OnChanged(object sender, EventArgs e)
        {
            Hide();
            _timer.Start();
        }

        private void OnLayoutChanged(object sender, TextViewLayoutChangedEventArgs e)
        {
            // Scrolling or zooming moves the text under a hint placed by hand: take it away and place it again.
            if (_shown == null || (e.VerticalTranslation == false && e.OldViewState.ViewportLeft == e.NewViewState.ViewportLeft && e.OldViewState.ViewportWidth == e.NewViewState.ViewportWidth && e.NewOrReformattedLines.Count == 0)) return;
            Hide();
            _timer.Start();
        }

        private void OnLostFocus(object sender, EventArgs e) => Hide();

        /// <summary>A "*", or the end of a name after ALTER VIEW (PROC, FUNCTION, TRIGGER) or EXEC on the same line.</summary>
        private bool MayExpand()
        {
            if (_view.IsClosed || !_view.Selection.IsEmpty) return false;
            var caret = _view.Caret.Position.BufferPosition;
            if (caret.Position == 0) return false;
            char before = caret.Snapshot[caret.Position - 1];
            if (before == '*') return true;
            if (!(char.IsLetterOrDigit(before) || before == '_' || before == ']' || before == '$' || before == '#' || before == '@')) return false;
            if (caret.Position < caret.Snapshot.Length && (char.IsLetterOrDigit(caret.Snapshot[caret.Position]) || caret.Snapshot[caret.Position] == '_')) return false;
            var line = caret.GetContainingLine();
            string lineText = caret.Snapshot.GetText(line.Start.Position, caret.Position - line.Start.Position);
            return AlterLine.IsMatch(lineText) || ExecLine.IsMatch(lineText);
        }

        private void OnTimer(object sender, EventArgs e)
        {
            _timer.Stop();
            try
            {
                if (!_view.HasAggregateFocus || _listOpen() || !MayExpand()) return;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int caret = _view.Caret.Position.BufferPosition.Position;
                if (snapshot.Version.VersionNumber != _checkedVersion || caret != _checkedCaret)
                {
                    _checkedResult = _canExpand(snapshot.GetText(), caret);
                    _checkedVersion = snapshot.Version.VersionNumber;
                    _checkedCaret = caret;
                }
                if (_checkedResult != ExpansionKind.None) Show(new SnapshotPoint(snapshot, caret), _checkedResult);
            }
            catch (Exception ex)
            {
                Log.Error("hint", ex);
            }
        }

        private void Show(SnapshotPoint caret, ExpansionKind kind)
        {
            if (_layer == null) _layer = _view.GetAdornmentLayer(LayerName);
            var line = _view.GetTextViewLineContainingBufferPosition(caret);
            if (line == null || line.VisibilityState != VisibilityState.FullyVisible) return;
            var bounds = line.GetCharacterBounds(new SnapshotPoint(caret.Snapshot, caret.Position - 1));

            bool dark = IsDark(_view);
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
            text.Inlines.Add(new Run("Press "));
            text.Inlines.Add(new Run("Tab") { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new Run(kind == ExpansionKind.Definition ? " to bring in the definition"
                : kind == ExpansionKind.Parameters ? " to insert the parameters"
                : " to expand columns"));
            box.Child = text;

            Canvas.SetLeft(box, bounds.Right + 4);
            Canvas.SetTop(box, line.TextTop + line.TextHeight * 0.55);
            _layer.AddAdornment(AdornmentPositioningBehavior.OwnerControlled, null, null, box, null);
            _shown = box;
        }

        /// <summary>True when the editor background is dark (SSMS's Dark theme, or dark editor colors).</summary>
        internal static bool IsDark(ITextView view) =>
            (view as IWpfTextView)?.Background is SolidColorBrush b && (0.299 * b.Color.R + 0.587 * b.Color.G + 0.114 * b.Color.B) < 128;

        private void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            _view.Caret.PositionChanged -= OnChanged;
            _view.TextBuffer.Changed -= OnChanged;
            _view.LayoutChanged -= OnLayoutChanged;
            _view.LostAggregateFocus -= OnLostFocus;
            _view.Closed -= OnClosed;
        }
    }
}
