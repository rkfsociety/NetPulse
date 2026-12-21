using System.Net.NetworkInformation;

namespace NetPulse.Core;

public sealed record LatencyResult(double? AverageMs, double? JitterMs, double LossPercent);

public static class LatencyProbe
{
    public static async Task<LatencyResult> MeasureAsync(string host, CancellationToken cancellationToken)
    {
        var samples = new List<long>();
        const int count = 10;
        using var ping = new Ping();
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, TimeSpan.FromSeconds(1), cancellationToken: cancellationToken);
                if (reply.Status == IPStatus.Success) samples.Add(reply.RoundtripTime);
            }
            catch (PingException) { }
            if (i + 1 < count) await Task.Delay(1000, cancellationToken);
        }
        var differences = samples.Zip(samples.Skip(1), (a, b) => Math.Abs(b - a)).ToArray();
        return new(samples.Count > 0 ? samples.Average() : null,
            differences.Length > 0 ? differences.Average() : null, 100.0 * (count - samples.Count) / count);
    }
}
