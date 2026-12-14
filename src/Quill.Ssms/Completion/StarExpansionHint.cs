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

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// "Press Tab to expand columns" next to the caret when it rests right after a "*" that Tab would expand
    /// (as SQL Complete shows it). Drawn in the view's own adornment layer, so it never takes focus.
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
        private readonly Func<string, int, bool> _canExpand;
        private readonly DispatcherTimer _timer;
        private IAdornmentLayer _layer;
        private UIElement _shown;
        // The last spot that was checked, so resting there does not run the expansion again.
        private int _checkedVersion = -1;
        private int _checkedCaret = -1;
        private bool _checkedResult;

        public StarExpansionHint(IWpfTextView view, Func<bool> listOpen, Func<string, int, bool> canExpand)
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

        private bool StarBeforeCaret()
        {
            if (_view.IsClosed || !_view.Selection.IsEmpty) return false;
            var caret = _view.Caret.Position.BufferPosition;
            return caret.Position > 0 && caret.Snapshot[caret.Position - 1] == '*';
        }

        private void OnTimer(object sender, EventArgs e)
        {
            _timer.Stop();
            try
            {
                if (!_view.HasAggregateFocus || _listOpen() || !StarBeforeCaret()) return;
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                int caret = _view.Caret.Position.BufferPosition.Position;
                if (snapshot.Version.VersionNumber != _checkedVersion || caret != _checkedCaret)
                {
                    _checkedResult = _canExpand(snapshot.GetText(), caret);
                    _checkedVersion = snapshot.Version.VersionNumber;
                    _checkedCaret = caret;
                }
                if (_checkedResult) Show(new SnapshotPoint(snapshot, caret));
            }
            catch (Exception ex)
            {
                Log.Error("hint", ex);
            }
        }

        private void Show(SnapshotPoint caret)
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
            text.Inlines.Add(new Run(" to expand columns"));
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
