using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Quill.Wpf
{
    /// <summary>
    /// A small turning arc, for a button whose work has started but shows nothing yet. Drawn in the text color
    /// around it (or <see cref="Spinner(Brush)"/>'s brush), and turning only while it is visible.
    /// </summary>
    public sealed class Spinner : Border
    {
        private const double Size = 12;
        private readonly RotateTransform _turn = new RotateTransform(0, Size / 2, Size / 2);

        public Spinner() : this(null)
        {
        }

        public Spinner(Brush brush)
        {
            Width = Height = Size;
            VerticalAlignment = VerticalAlignment.Center;
            var arc = new PathFigure { StartPoint = new Point(Size / 2, 1) };
            arc.Segments.Add(new ArcSegment(new Point(1, Size / 2), new System.Windows.Size(Size / 2 - 1, Size / 2 - 1), 0, true, SweepDirection.Clockwise, true));
            var path = new Path
            {
                Data = new PathGeometry(new[] { arc }),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = _turn,
            };
            if (brush != null) path.Stroke = brush;
            else path.SetBinding(Shape.StrokeProperty, new Binding { Source = this, Path = new PropertyPath("(0)", TextElement.ForegroundProperty) });
            Child = path;
            IsVisibleChanged += (s, e) => Turn((bool)e.NewValue);
        }

        private void Turn(bool on)
        {
            if (on) _turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            else _turn.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }
}
