namespace v2rayN.Desktop.Views;

/// <summary>Renders the existing one-second samples on the same scale as the Windows panel.</summary>
public sealed class TrafficGraph : Control
{
    public static readonly StyledProperty<double[]?> DownProperty = AvaloniaProperty.Register<TrafficGraph, double[]?>(nameof(Down));
    public static readonly StyledProperty<double[]?> UpProperty = AvaloniaProperty.Register<TrafficGraph, double[]?>(nameof(Up));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<TrafficGraph, IBrush?>(nameof(Line));
    public static readonly StyledProperty<IBrush?> GridBrushProperty = AvaloniaProperty.Register<TrafficGraph, IBrush?>(nameof(GridBrush));

    public double[]? Down { get => GetValue(DownProperty); set => SetValue(DownProperty, value); }
    public double[]? Up { get => GetValue(UpProperty); set => SetValue(UpProperty, value); }
    public IBrush? Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    static TrafficGraph() => AffectsRender<TrafficGraph>(DownProperty, UpProperty, LineProperty, GridBrushProperty);

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 4 || h < 4) return;

        var grid = new Pen(GridBrush, 1);
        for (var i = 1; i < 4; i++) context.DrawLine(grid, new(0, h * i / 4), new(w, h * i / 4));
        for (var i = 1; i < 6; i++) context.DrawLine(grid, new(w * i / 6, 0), new(w * i / 6, h));

        var max = (Down ?? []).Concat(Up ?? []).Prepend(65536d).Max() * 1.15;
        Draw(Down, Line, 1.5);
        Draw(Up, Brushes.Gray, 1);

        void Draw(double[]? values, IBrush? brush, double thickness)
        {
            if (values is not { Length: > 1 }) return;
            Point Sample(int i) => new(i * w / (values.Length - 1), h - 1 - (h - 2) * values[i] / max);
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                path.BeginFigure(Sample(0), false);
                for (var i = 1; i < values.Length; i++) path.LineTo(Sample(i));
                path.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(brush, thickness), line);
        }
    }
}
