namespace NetPulse.Core;

public readonly record struct RateDecision(bool Block, long? Rate);

public static class TrafficPolicy
{
    public static TrafficPriority Priority(TrafficSettings settings, string path, bool foreground, bool downloadLeader = false)
    {
        var rule = settings.Rules.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (rule is not null) return rule.Priority;
        if (foreground && settings.Mode is TrafficMode.Automatic or TrafficMode.Gaming or TrafficMode.Work)
            return TrafficPriority.High;
        if (settings.Mode == TrafficMode.Download)
            return downloadLeader ? TrafficPriority.High : TrafficPriority.Low;
        if (!foreground && settings.Mode is TrafficMode.Gaming or TrafficMode.Economy)
            return TrafficPriority.Low;
        return TrafficPriority.Normal;
    }

    public static RateDecision Decide(TrafficSettings settings, string path, bool outbound, bool foreground = false, bool downloadLeader = false)
    {
        var rule = settings.Rules.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (rule?.Block == true) return new(true, null);
        long? rate = outbound ? rule?.UploadBytesPerSecond : rule?.DownloadBytesPerSecond;
        var priority = Priority(settings, path, foreground, downloadLeader);
        // Режимы ограничивают явно низкоприоритетные приложения.
        if (priority == TrafficPriority.Low)
            rate ??= settings.Mode switch
            {
                TrafficMode.Gaming => 128 * 1024,
                TrafficMode.Work => 512 * 1024,
                TrafficMode.Download => outbound ? 1024 * 1024 : null,
                TrafficMode.Economy => 64 * 1024,
                TrafficMode.Automatic => 1024 * 1024,
                _ => null
            };
        if (settings.Mode == TrafficMode.Economy && rule is null) rate ??= 256 * 1024;
        return new(false, rate);
    }
}

// Ограничение основано на времени монотонных часов. Один пакет допускается сразу.
public sealed class RateBucket
{
    private double _tokens, _last;
    private long _rate;
    public bool CanConsume(long rate, int bytes, double now)
    {
        if (rate <= 0 || bytes <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        double capacity = Math.Max(rate / 10.0, bytes);
        if (_rate != rate)
        {
            _rate = rate;
            _tokens = capacity;
            _last = now;
        }
        _tokens = Math.Min(capacity, _tokens + Math.Max(0, now - _last) * rate);
        _last = now;
        return _tokens >= bytes;
    }
    public void Consume(int bytes) => _tokens -= bytes;
}
