using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;

namespace ThixShred.Controls;

/// <summary>
/// The speed of a disk over the progress of its job as a small area: it fills the width from left to right like the progress bar does. A hard disk falls towards its inner tracks, a sick one has holes.
/// The numbers stand beside it; the drawing says nothing a person could not read there.
/// </summary>
internal sealed class SpeedCurve : Control
{
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<SpeedCurve, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<SpeedCurve, IBrush?>(nameof(Fill));

    private IReadOnlyList<float> _points = [];

    static SpeedCurve() => AffectsRender<SpeedCurve>(StrokeProperty, FillProperty);

    public SpeedCurve()
    {
        ClipToBounds = true;
        this.Use(StrokeProperty, "Mat.Accent").Use(FillProperty, "Mat.AccentSoftStrong");
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>Bytes per second over the progress; 0: not there yet, or nothing was measured.</summary>
    public IReadOnlyList<float> Points
    {
        get => _points;
        set
        {
            if (!ReferenceEquals(_points, value))
            {
                _points = value;
                InvalidateVisual();
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        var last = _points.Count - 1;
        while (last >= 0 && _points[last] <= 0)
        {
            last--;
        }

        if (last < 1 || size.Width < 4 || size.Height < 4)
        {
            return;
        }

        var top = _points.Max() * 1.08;
        var line = new List<Point>();
        for (var index = 0; index <= last; index++)
        {
            if (_points[index] > 0)
            {
                line.Add(new Point(size.Width * index / (_points.Count - 1), 1 + (size.Height - 2) * (1 - _points[index] / top)));
            }
        }

        if (line.Count < 2)
        {
            return;
        }

        var area = new StreamGeometry();
        using (var path = area.Open())
        {
            path.BeginFigure(new Point(line[0].X, size.Height), isFilled: true);
            line.ForEach(point => path.LineTo(point));
            path.LineTo(new Point(line[^1].X, size.Height));
            path.EndFigure(isClosed: true);
        }

        var edge = new StreamGeometry();
        using (var path = edge.Open())
        {
            path.BeginFigure(line[0], isFilled: false);
            line.Skip(1).ToList().ForEach(point => path.LineTo(point));
            path.EndFigure(isClosed: false);
        }

        context.DrawGeometry(Fill, null, area);
        context.DrawGeometry(null, new Pen(Stroke, 1.5, lineJoin: PenLineJoin.Round), edge);
    }
}
