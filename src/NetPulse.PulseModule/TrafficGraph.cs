using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetPulse.PulseModule;

internal sealed class TrafficGraph : Control
{
    private readonly Queue<(double Down, double Up)> _samples = new();
    private static readonly Pen Grid = new(new SolidColorBrush(Color.Parse("#4028384A")), 1);
    private static readonly Pen Download = new(new SolidColorBrush(Color.Parse("#35B8EA")), 2);
    private static readonly Pen Upload = new(new SolidColorBrush(Color.Parse("#39D4B3")), 2);
    private static readonly IBrush Caption = new SolidColorBrush(Color.Parse("#9BAABD"));
    private static readonly IBrush DownloadFill = new SolidColorBrush(Color.Parse("#2435B8EA"));

    internal static bool CounterContinues(long previousDown, long previousUp, long down, long up) =>
        previousDown >= 0 && previousUp >= 0 && down >= previousDown && up >= previousUp;

    internal static bool IsMeasuredInterval(double seconds, bool interrupted, bool sameSource, bool monotonic) =>
        !interrupted && sameSource && monotonic && double.IsFinite(seconds) && seconds > 0 && seconds <= 5;

    public void Add(double down, double up)
    {
        if (!double.IsFinite(down) || !double.IsFinite(up) || down < 0 || up < 0)
        {
            Clear();
            return;
        }
        _samples.Enqueue((down, up));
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
        if (samples.Length == 0)
        {
            var empty = Text("Нет измерений");
            context.DrawText(empty, new Point(Math.Max(0, (width - empty.Width) / 2),
                Math.Max(0, (height - empty.Height) / 2)));
            return;
        }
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
        // Horizontal coordinates represent observed intervals, not seconds.
        // Missing/hidden periods reset the series before new points arrive.
        double X(int index) => samples.Length == 1 ? left + plotWidth :
            left + plotWidth * index / (samples.Length - 1);
        int tickCount = Math.Min(samples.Length - 1, Math.Clamp((int)(plotWidth / 85), 1, 4));
        for (int i = 0; i <= tickCount; i++)
        {
            int index = tickCount == 0 ? 0 : i * (samples.Length - 1) / tickCount;
            double x = X(index);
            context.DrawLine(Grid, new Point(x, top), new Point(x, top + plotHeight));
            var label = Text(index == samples.Length - 1 ? "Последнее" : $"−{samples.Length - 1 - index} изм.");
            double labelX = Math.Clamp(x - label.Width / 2, left, Math.Max(left, width - label.Width));
            context.DrawText(label, new Point(labelX, top + plotHeight + 7));
        }
        double Y(double value) => top + plotHeight * (1 - value / scale / maximum);
        if (samples.Length > 1)
        {
            // Fill the actual contiguous sample span once; do not bridge
            // gaps or synthesize missing measurements.
            var area = new StreamGeometry();
            using (var fill = area.Open())
            {
                fill.BeginFigure(new Point(X(0), top + plotHeight), true);
                for (int i = 0; i < samples.Length; i++)
                    fill.LineTo(new Point(X(i), Y(samples[i].Down)));
                fill.LineTo(new Point(X(samples.Length - 1), top + plotHeight));
                fill.EndFigure(true);
            }
            context.DrawGeometry(DownloadFill, null, area);
        }
        for (int i = 1; i < samples.Length; i++)
        {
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
