using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace NetPulse.PulseModule;

// Shell icons are resolved on demand for visible rows and reused across refreshes.
internal static class ApplicationIcons
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPels, YPels;
        public uint ColorsUsed, ColorsImportant;
        public uint Color;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nuint SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    public static Bitmap? Get(string? path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(path)) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;
        Bitmap? icon = Read(path);
        // Bound native bitmap memory over long monitoring sessions.
        if (Cache.Count >= 256)
        {
            Cache.Clear();
        }
        Cache[path] = icon;
        return icon;
    }

    private static Bitmap? Read(string path)
    {
        if (SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100 | 1) == 0 || info.Icon == 0) return null;
        nint dc = 0, dib = 0, previous = 0;
        try
        {
            const int size = 16;
            dc = CreateCompatibleDC(0);
            var bmi = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
            if (dc == 0 || (dib = CreateDIBSection(dc, ref bmi, 0, out var bits, 0, 0)) == 0) return null;
            previous = SelectObject(dc, dib);
            Marshal.Copy(new byte[size * size * 4], 0, bits, size * size * 4);
            if (!DrawIconEx(dc, 0, 0, info.Icon, size, size, 0, 0, 3)) return null;
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, bits,
                new PixelSize(size, size), new Vector(96, 96), size * 4);
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (dib != 0) DeleteObject(dib);
            if (dc != 0) DeleteDC(dc);
            DestroyIcon(info.Icon);
        }
    }
}
