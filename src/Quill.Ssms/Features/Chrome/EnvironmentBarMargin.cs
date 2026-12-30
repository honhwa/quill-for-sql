using System;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// The color and text of the environment bar of one text view, set by <see cref="ChromeFeature"/> and shown by
    /// <see cref="EnvironmentBarMargin"/> (whichever is created first creates it, in the view's property bag).
    /// </summary>
    internal sealed class EnvironmentBarState
    {
        public static EnvironmentBarState For(ITextView view) =>
            view.Properties.GetOrCreateSingletonProperty(typeof(EnvironmentBarState), () => new EnvironmentBarState());

        /// <summary>The bar color, or null to hide the bar.</summary>
        public Color? Color { get; private set; }

        /// <summary>What the bar says on the left (TabColors.EditorBarText), or null.</summary>
        public string Text { get; private set; }

        /// <summary>What it says on the right (what follows the template's |), or null. Neither: a thin bar.</summary>
        public string RightText { get; private set; }

        public void Set(Color? color, string text, string right = null)
        {
            if (color == null) text = right = null;
            if (Nullable.Equals(Color, color) && string.Equals(Text, text, StringComparison.Ordinal) && string.Equals(RightText, right, StringComparison.Ordinal)) return;
            Color = color;
            Text = text;
            RightText = right;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler Changed;
    }

    /// <summary>
    /// A bar above the text in the environment's color (TabColors.EditorBar), with the connection written in it
    /// (EditorBarText, on the left and, after its |, on the right; without text, a thin line). Created for every
    /// editable view but collapsed unless Quill gives it a color, which it only does for query windows.
    /// </summary>
    internal sealed class EnvironmentBarMargin : Border, IWpfTextViewMargin
    {
        public const string MarginName = "QuillEnvironmentBar";
        private const double ThinHeight = 4;
        private readonly EnvironmentBarState _state;
        private readonly TextBlock _text;
        private readonly TextBlock _right;
        private bool _disposed;

        public EnvironmentBarMargin(IWpfTextView view)
        {
            Height = ThinHeight;
            IsHitTestVisible = false;
            Focusable = false;
            Visibility = Visibility.Collapsed;
            _text = BarText();
            _right = BarText();
            _right.HorizontalAlignment = HorizontalAlignment.Right;
            // Left and right share the bar; the right side (a file name or path) takes at most 60% of it.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_right, 1);
            grid.Children.Add(_text);
            grid.Children.Add(_right);
            grid.SizeChanged += (s, e) => _right.MaxWidth = Math.Max(0, e.NewSize.Width * 0.6);
            Child = grid;
            _state = EnvironmentBarState.For(view);
            _state.Changed += OnChanged;
            Update();
        }

        private static TextBlock BarText()
        {
            var text = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(8, 2, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed,
            };
            TextOptions.SetTextFormattingMode(text, TextFormattingMode.Display);
            return text;
        }

        private void OnChanged(object sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess()) Update();
            else Dispatcher.BeginInvoke((Action)Update);
        }

        private void Update()
        {
            if (_disposed) return;
            var color = _state.Color;
            if (color == null)
            {
                Visibility = Visibility.Collapsed;
                return;
            }
            var brush = new SolidColorBrush(color.Value);
            brush.Freeze();
            Background = brush;
            var ink = Tabs.TabBadgeChip.TextOn(color.Value) == Colors.Black ? Brushes.Black : Brushes.White;
            bool Show(TextBlock block, string text)
            {
                block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
                block.Text = text ?? "";
                block.Foreground = ink;
                return !string.IsNullOrEmpty(text);
            }
            bool left = Show(_text, _state.Text), right = Show(_right, _state.RightText);
            Height = left || right ? double.NaN : ThinHeight; // as tall as the text, or a thin line
            Visibility = Visibility.Visible;
        }

        public FrameworkElement VisualElement => this;

        public double MarginSize => Visibility == Visibility.Visible ? ActualHeight : 0;

        public bool Enabled => true;

        public ITextViewMargin GetTextViewMargin(string marginName) =>
            string.Equals(marginName, MarginName, StringComparison.OrdinalIgnoreCase) ? this : null;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _state.Changed -= OnChanged;
        }
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(EnvironmentBarMargin.MarginName)]
    [MarginContainer(PredefinedMarginNames.Top)]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    internal sealed class EnvironmentBarMarginProvider : IWpfTextViewMarginProvider
    {
        public EnvironmentBarMarginProvider()
        {
            // MEF may create this before QuillTextViewListener: register first, like the listener does.
            AssemblyResolver.Register();
        }

        public IWpfTextViewMargin CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
        {
            try
            {
                return new EnvironmentBarMargin(wpfTextViewHost.TextView);
            }
            catch (Exception ex)
            {
                QuillHost.LogOnce("chrome-margin", "Environment bar margin could not be created: " + ex);
                return null;
            }
        }
    }
}
