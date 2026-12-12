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
    /// The color of the environment bar of one text view, set by <see cref="ChromeFeature"/> and shown by
    /// <see cref="EnvironmentBarMargin"/> (whichever is created first creates it, in the view's property bag).
    /// </summary>
    internal sealed class EnvironmentBarState
    {
        private Color? _color;

        public static EnvironmentBarState For(ITextView view) =>
            view.Properties.GetOrCreateSingletonProperty(typeof(EnvironmentBarState), () => new EnvironmentBarState());

        /// <summary>The bar color, or null to hide the bar.</summary>
        public Color? Color
        {
            get => _color;
            set
            {
                if (Nullable.Equals(_color, value)) return;
                _color = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler Changed;
    }

    /// <summary>
    /// A thin bar above the text in the environment's color: the fallback when the document tab cannot be colored
    /// (Tab colors > EditorBar). Created for every editable view but collapsed unless Quill gives it a color, which
    /// it only does for query windows.
    /// </summary>
    internal sealed class EnvironmentBarMargin : Border, IWpfTextViewMargin
    {
        public const string MarginName = "QuillEnvironmentBar";
        private const double BarHeight = 4;
        private readonly EnvironmentBarState _state;
        private bool _disposed;

        public EnvironmentBarMargin(IWpfTextView view)
        {
            Height = BarHeight;
            IsHitTestVisible = false;
            Focusable = false;
            Visibility = Visibility.Collapsed;
            _state = EnvironmentBarState.For(view);
            _state.Changed += OnChanged;
            Update();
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
            Visibility = Visibility.Visible;
        }

        public FrameworkElement VisualElement => this;

        public double MarginSize => Visibility == Visibility.Visible ? BarHeight : 0;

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
