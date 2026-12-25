using System.Buffers;
using System.Security.Cryptography;

namespace NetPulse.Core;

/// <summary>Временный буфер одного пакета, с единственным владельцем.</summary>
public sealed class PacketBuffer : IDisposable
{
    private readonly ArrayPool<byte> _pool;
    private byte[]? _bytes;
    public int Length { get; }
    public byte[] Bytes => _bytes ?? throw new ObjectDisposedException(nameof(PacketBuffer));

    public PacketBuffer(ReadOnlySpan<byte> packet, ArrayPool<byte>? pool = null)
    {
        _pool = pool ?? ArrayPool<byte>.Shared;
        Length = packet.Length;
        _bytes = _pool.Rent(Length);
        packet.CopyTo(_bytes);
    }

    public void Dispose()
    {
        var bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is null) return;
        // Пакетные данные не должны оставаться в общем пуле после обработки.
        CryptographicOperations.ZeroMemory(bytes.AsSpan(0, Length));
        _pool.Return(bytes);
    }
}
