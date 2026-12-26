using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace NetPulse.PulseModule;

internal sealed class TrafficGraph : Control
{
    private readonly TrafficWindow _window = new();
    private const double Left = 64, Top = 24, Right = 16, Bottom = 30;
    private static readonly Pen Grid = new(new SolidColorBrush(Color.Parse("#28384A")), 1);
    private static readonly Pen Download = new(new SolidColorBrush(Color.Parse("#35B8EA")), 2.4);
    private static readonly Pen Upload = new(new SolidColorBrush(Color.Parse("#39D4B3")), 2.4);
    private static readonly Pen CursorPen = new(new SolidColorBrush(Color.Parse("#9BAABD")), 1);
    private static readonly IBrush Caption = new SolidColorBrush(Color.Parse("#9BAABD"));
    private static readonly IBrush DownloadFill = new SolidColorBrush(Color.Parse("#2935B8EA"));
    private DateTimeOffset? _hoverTime;

    internal int SampleCount => _window.Count;
    internal decimal? Downloaded => _window.Downloaded;
    internal decimal? Uploaded => _window.Uploaded;
    internal double? PeakDownload => _window.PeakDownload;
    internal double? PeakUpload => _window.PeakUpload;

    public TrafficGraph()
    {
        Avalonia.Automation.AutomationProperties.SetName(this, "График измеренного входящего и исходящего трафика");
        PointerMoved += (_, e) =>
        {
            var samples = _window.Points;
            var p = e.GetPosition(this);
            double width = Bounds.Width - Left - Right;
            if (samples.Length == 0 || width < 80 || p.X < Left || p.X > Left + width ||
                p.Y < Top || p.Y > Bounds.Height - Bottom)
            {
                ClearHover();
                return;
            }
            double fraction = (p.X - Left) / width;
            var nearest = samples.MinBy(s => Math.Abs(TrafficWindow.Position(samples[0].Time, samples[^1].Time, s.Time) - fraction));
            if (_hoverTime == nearest.Time) return;
            _hoverTime = nearest.Time;
            ToolTip.SetTip(this, $"{nearest.Time.ToLocalTime():HH:mm:ss.fff}\nПриём: {TrafficDisplay.Rate(nearest.DownRate)}\nПередача: {TrafficDisplay.Rate(nearest.UpRate)}");
            InvalidateVisual();
        };
        PointerExited += (_, _) => ClearHover();
    }

    private void ClearHover()
    {
        if (_hoverTime is null) return;
        _hoverTime = null;
        ToolTip.SetTip(this, null);
        InvalidateVisual();
    }

    internal static bool CounterContinues(long previousDown, long previousUp, long down, long up) =>
        previousDown >= 0 && previousUp >= 0 && down >= previousDown && up >= previousUp;

    internal static bool IsMeasuredInterval(double seconds, bool interrupted, bool sameSource, bool monotonic) =>
        !interrupted && sameSource && monotonic && double.IsFinite(seconds) && seconds > 0 && seconds <= 5;

    public bool Add(double down, double up, long downBytes, long upBytes, DateTimeOffset time)
    {
        bool accepted = _window.Add(new TrafficPoint(time, down, up, downBytes, upBytes));
        if (_hoverTime is { } hover && !_window.Points.Any(s => s.Time == hover)) ClearHover();
        InvalidateVisual();
        return accepted;
    }

    public void Clear()
    {
        _window.Clear();
        ClearHover();
        InvalidateVisual();
    }

    private static FormattedText Text(string value) => new(value, CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 12, Caption);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double width = Bounds.Width, height = Bounds.Height;
        double plotWidth = width - Left - Right, plotHeight = height - Top - Bottom;
        if (plotWidth < 80 || plotHeight < 40) return;
        var samples = _window.Points;
        if (samples.Length == 0)
        {
            // Пустая сетка не означает нулевой сетевой трафик.
            for (int i = 0; i <= 4; i++)
            {
                var y = Top + plotHeight * i / 4;
                context.DrawLine(Grid, new Point(Left, y), new Point(Left + plotWidth, y));
            }
            var empty = Text("Нет измеренных интервалов");
            context.DrawText(empty, new Point(Math.Max(0, (width - empty.Width) / 2),
                Math.Max(0, (height - empty.Height) / 2)));
            return;
        }
        double peak = samples.Max(s => Math.Max(s.DownRate, s.UpRate));
        var (scale, unit) = TrafficDisplay.RateScale(peak);
        double step = Math.Max(0.25, peak / scale / 4);
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        double normalized = step / magnitude;
        double tick = (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10) * magnitude;
        double maximum = tick * 4;
        context.DrawText(Text(unit), new Point(0, 0));
        for (int i = 0; i <= 4; i++)
        {
            double y = Top + plotHeight * i / 4;
            context.DrawLine(Grid, new Point(Left, y), new Point(Left + plotWidth, y));
            var label = Text((maximum * (4 - i) / 4).ToString("0.##", CultureInfo.CurrentCulture));
            context.DrawText(label, new Point(Math.Max(0, Left - label.Width - 7), y - label.Height / 2));
        }
        // X — фактическое время конца измеренного интервала. Не растягиваем
        // неполную выборку до выдуманных 60 секунд и не соединяем разрывы.
        double X(TrafficPoint sample) => Left + plotWidth * TrafficWindow.Position(samples[0].Time, samples[^1].Time, sample.Time);
        int tickCount = Math.Min(samples.Length - 1, Math.Clamp((int)(plotWidth / 105), 1, 5));
        double lastLabelX = double.NegativeInfinity;
        for (int i = 0; i <= tickCount; i++)
        {
            int index = tickCount == 0 ? 0 : i * (samples.Length - 1) / tickCount;
            double x = X(samples[index]);
            context.DrawLine(Grid, new Point(x, Top), new Point(x, Top + plotHeight));
            var label = Text(samples[index].Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture));
            double labelX = Math.Clamp(x - label.Width / 2, Left, Math.Max(Left, width - label.Width));
            // Оставить место для последнего замера даже на узком графике.
            if (i < tickCount && labelX + label.Width + 10 > width - label.Width) continue;
            if (labelX < lastLabelX + 8) continue;
            context.DrawText(label, new Point(labelX, Top + plotHeight + 7));
            lastLabelX = labelX + label.Width;
        }

        double Y(double value) => Top + plotHeight * (1 - value / scale / maximum);
        if (samples.Length > 1)
        {
            var area = new StreamGeometry();
            using (var fill = area.Open())
            {
                fill.BeginFigure(new Point(X(samples[0]), Top + plotHeight), true);
                foreach (var sample in samples) fill.LineTo(new Point(X(sample), Y(sample.DownRate)));
                fill.LineTo(new Point(X(samples[^1]), Top + plotHeight));
                fill.EndFigure(true);
            }
            context.DrawGeometry(DownloadFill, null, area);
        }
        for (int i = 1; i < samples.Length; i++)
        {
            context.DrawLine(Download, new Point(X(samples[i - 1]), Y(samples[i - 1].DownRate)), new Point(X(samples[i]), Y(samples[i].DownRate)));
            context.DrawLine(Upload, new Point(X(samples[i - 1]), Y(samples[i - 1].UpRate)), new Point(X(samples[i]), Y(samples[i].UpRate)));
        }
        var last = samples[^1];
        context.DrawEllipse(Download.Brush, null, new Point(X(last), Y(last.DownRate)), 3, 3);
        context.DrawEllipse(Upload.Brush, null, new Point(X(last), Y(last.UpRate)), 3, 3);
        if (_hoverTime is { } hover)
        {
            int index = Array.FindIndex(samples, s => s.Time == hover);
            if (index >= 0)
            {
                var point = samples[index];
                context.DrawLine(CursorPen, new Point(X(point), Top), new Point(X(point), Top + plotHeight));
                context.DrawEllipse(Download.Brush, null, new Point(X(point), Y(point.DownRate)), 4, 4);
                context.DrawEllipse(Upload.Brush, null, new Point(X(point), Y(point.UpRate)), 4, 4);
            }
        }
    }
}
