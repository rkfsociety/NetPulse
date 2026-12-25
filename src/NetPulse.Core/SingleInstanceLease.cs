using System.Security.Principal;

namespace NetPulse.Core;

/// <summary>Аренда имени на пользователя: существует, пока открыт владеющий дескриптор.</summary>
public sealed class SingleInstanceLease : IDisposable
{
    public const string AppKey = "RKFSociety.NetPulse.Singleton";
    public const string FilterKey = "RKFSociety.NetPulse.Filter.Singleton";
    private Mutex? _handle;

    private SingleInstanceLease(Mutex handle) => _handle = handle;

    /// <summary>Дескриптор без владения потоком позволяет безопасно удерживать аренду через await.</summary>
    public static SingleInstanceLease? TryAcquire(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            // В Windows ACL CurrentUserOnly не изолирует глобальное имя разных пользователей.
            key += "." + (identity.User?.Value ?? throw new InvalidOperationException("Не определён пользователь Windows."));
        }
        var handle = new Mutex(false, key, new NamedWaitHandleOptions
        {
            CurrentUserOnly = true,
            CurrentSessionOnly = false
        }, out bool created);
        if (created) return new(handle);
        handle.Dispose();
        return null;
    }

    public void Dispose() => Interlocked.Exchange(ref _handle, null)?.Dispose();
}
