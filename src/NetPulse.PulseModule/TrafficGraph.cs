using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetPulse.PulseModule;

internal sealed class TrafficGraph : Control
{
    private readonly Queue<(double Down, double Up)> _samples = new();
    private static readonly Pen Grid = new(new SolidColorBrush(Color.Parse("#303B4B58")), 1);
    private static readonly Pen Download = new(new SolidColorBrush(Color.Parse("#38BDF8")), 2);
    private static readonly Pen Upload = new(new SolidColorBrush(Color.Parse("#2DD4BF")), 2);
    private static readonly IBrush Caption = new SolidColorBrush(Color.Parse("#B3B8C2"));
    private static readonly IBrush DownloadFill = new SolidColorBrush(Color.Parse("#2638BDF8"));

    public void Add(double down, double up)
    {
        _samples.Enqueue((Math.Max(0, down), Math.Max(0, up)));
        while (_samples.Count > 60) _samples.Dequeue();
        InvalidateVisual();
    }

    public void Clear()
    {
        _samples.Clear();
        InvalidateVisual();
    }

    private static FormattedText Text(string value) => new(value, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Caption);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double width = Bounds.Width, height = Bounds.Height;
        const double left = 68, top = 24, right = 12, bottom = 30;
        double plotWidth = width - left - right, plotHeight = height - top - bottom;
        if (plotWidth < 80 || plotHeight < 40) return;
        var samples = _samples.ToArray();
        double peak = samples.Select(s => Math.Max(s.Down, s.Up)).DefaultIfEmpty(0).Max();
        double scale = 1024;
        string unit = "КиБ/с";
        if (peak >= 1024 * 1024) { scale = 1024 * 1024; unit = "МиБ/с"; }
        if (peak >= 1024d * 1024 * 1024) { scale = 1024d * 1024 * 1024; unit = "ГиБ/с"; }
        double step = Math.Max(0.25, peak / scale / 4);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        double normalized = step / magnitude;
        double tick = (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10) * magnitude;
        double maximum = tick * 4;
        context.DrawText(Text(unit), new Point(0, 0));
        for (int i = 0; i <= 4; i++)
        {
            double y = top + plotHeight * i / 4;
            context.DrawLine(Grid, new Point(left, y), new Point(left + plotWidth, y));
            var label = Text((maximum * (4 - i) / 4).ToString("0.##", CultureInfo.CurrentCulture));
            context.DrawText(label, new Point(left - label.Width - 7, y - label.Height / 2));
        }
        for (int i = 0; i <= 4; i++)
        {
            double x = left + plotWidth * i / 4;
            context.DrawLine(Grid, new Point(x, top), new Point(x, top + plotHeight));
            var label = Text(i == 4 ? "Сейчас" : $"−{60 - i * 15} с");
            double labelX = Math.Clamp(x - label.Width / 2, left, Math.Max(left, width - label.Width));
            context.DrawText(label, new Point(labelX, top + plotHeight + 7));
        }
        double Y(double value) => top + plotHeight * (1 - value / scale / maximum);
        double X(int index) => left + plotWidth * (60 - samples.Length + index) / 59;
        for (int i = 1; i < samples.Length; i++)
        {
            var area = new StreamGeometry();
            using (var fill = area.Open())
            {
                fill.BeginFigure(new Point(X(i - 1), top + plotHeight), false);
                fill.LineTo(new Point(X(i - 1), Y(samples[i - 1].Down)));
                fill.LineTo(new Point(X(i), Y(samples[i].Down)));
                fill.LineTo(new Point(X(i), top + plotHeight));
                fill.EndFigure(true);
            }
            context.DrawGeometry(DownloadFill, null, area);
            context.DrawLine(Download, new Point(X(i - 1), Y(samples[i - 1].Down)), new Point(X(i), Y(samples[i].Down)));
            context.DrawLine(Upload, new Point(X(i - 1), Y(samples[i - 1].Up)), new Point(X(i), Y(samples[i].Up)));
        }
        if (samples.Length == 1)
        {
            context.DrawEllipse(Download.Brush, null, new Point(X(0), Y(samples[0].Down)), 2, 2);
            context.DrawEllipse(Upload.Brush, null, new Point(X(0), Y(samples[0].Up)), 2, 2);
        }
    }
}
