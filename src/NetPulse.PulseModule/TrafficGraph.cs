using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetPulse.PulseModule;

internal sealed class TrafficGraph : Control
{
    private readonly Queue<(double Down, double Up)> _samples = new();
    private static readonly Pen Grid = new(new SolidColorBrush(Color.Parse("#384656")), 1);
    private static readonly Pen Download = new(new SolidColorBrush(Color.Parse("#38BDF8")), 2);
    private static readonly Pen Upload = new(new SolidColorBrush(Color.Parse("#2DD4BF")), 2);

    public void Add(double down, double up)
    {
        _samples.Enqueue((down, up));
        while (_samples.Count > 60) _samples.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double width = Bounds.Width, height = Bounds.Height;
        if (width <= 0 || height <= 0) return;
        for (int i = 0; i <= 4; i++)
        {
            double y = height * i / 4;
            context.DrawLine(Grid, new Point(0, y), new Point(width, y));
        }
        var samples = _samples.ToArray();
        double max = Math.Max(1, samples.Select(s => Math.Max(s.Down, s.Up)).DefaultIfEmpty(1).Max());
        for (int i = 1; i < samples.Length; i++)
        {
            double x0 = width * (60 - samples.Length + i - 1) / 59;
            double x1 = width * (60 - samples.Length + i) / 59;
            double Y(double value) => height - value / max * (height - 4) - 2;
            context.DrawLine(Download, new Point(x0, Y(samples[i - 1].Down)), new Point(x1, Y(samples[i].Down)));
            context.DrawLine(Upload, new Point(x0, Y(samples[i - 1].Up)), new Point(x1, Y(samples[i].Up)));
        }
    }
}
