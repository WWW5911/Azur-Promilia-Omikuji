using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace GachaKit.Screen.Windows;

/// <summary>
/// Copies a game window's client area from the screen. Reading the screen needs no elevation even when the
/// game runs elevated, but it shows whatever is on top, so a frame is taken only while the game is in front.
/// </summary>
public sealed partial class WindowCapture : IWindowCapture
{
    public ScreenImage? Capture(string processName, Func<int, int, IReadOnlyList<PixelRect>>? areas = null)
    {
        // A process that is not DPI aware sees scaled coordinates and a scaled screen, so the copy would be the
        // wrong size and place. Physical pixels are asked for on this thread only, for the length of the copy.
        var previousAwareness = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try
        {
            return CapturePhysical(processName, areas);
        }
        finally
        {
            if (previousAwareness != 0)
            {
                SetThreadDpiAwarenessContext(previousAwareness);
            }
        }
    }

    private static ScreenImage? CapturePhysical(string processName, Func<int, int, IReadOnlyList<PixelRect>>? areas)
    {
        var window = GameWindow(processName);
        if (window == 0 || GetForegroundWindow() != window || IsIconic(window) || !GetClientRect(window, out var client))
        {
            return null;
        }
        var origin = new Point();
        if (!ClientToScreen(window, ref origin) || client.Right <= 0 || client.Bottom <= 0)
        {
            return null;
        }
        var width = client.Right;
        var height = client.Bottom;
        if (areas is null)
        {
            return CopyScreen(origin.X, origin.Y, width, height) is { } whole ? new ScreenImage(width, height, whole) : null;
        }
        var bounds = new PixelRect(0, 0, width, height);
        var regions = new List<(PixelRect, byte[])>();
        foreach (var wanted in areas(width, height))
        {
            var area = Intersect(wanted, bounds);
            if (area.Width <= 0 || area.Height <= 0)
            {
                continue;
            }
            if (CopyScreen(origin.X + area.X, origin.Y + area.Y, area.Width, area.Height) is not { } pixels)
            {
                return null;
            }
            regions.Add((area, pixels));
        }
        return ScreenImage.FromRegions(width, height, regions);
    }

    private static PixelRect Intersect(PixelRect a, PixelRect b)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        return new PixelRect(left, top, Math.Max(0, Math.Min(a.Right, b.Right) - left), Math.Max(0, Math.Min(a.Bottom, b.Bottom) - top));
    }

    public async Task<ScreenImage> LoadAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return new ScreenImage((int)decoder.PixelWidth, (int)decoder.PixelHeight, data.DetachPixelData());
    }

    public async Task SaveAsync(ScreenImage image, string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var pixels = image.Copy(new PixelRect(0, 0, image.Width, image.Height));
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)image.Width, (uint)image.Height, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        using (var reader = new global::Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(bytes);
        }
        await File.WriteAllBytesAsync(full, bytes);
    }

    private static nint GameWindow(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                if (process.MainWindowHandle != 0)
                {
                    return process.MainWindowHandle;
                }
            }
        }
        return 0;
    }

    /// <summary>A rectangle of the screen as BGRA rows from the top.</summary>
    private static byte[]? CopyScreen(int left, int top, int width, int height)
    {
        var screen = GetDC(0);
        if (screen == 0)
        {
            return null;
        }
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            // Without CAPTUREBLT, which also copies layered windows and slows every copy; a game draws into its own window.
            if (!BitBlt(memory, 0, 0, width, height, screen, left, top, SourceCopy))
            {
                return null;
            }
            var info = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
            };
            var pixels = new byte[width * height * 4];
            SelectObject(memory, previous);
            if (GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, 0) != height)
            {
                return null;
            }
            return pixels;
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    private const uint SourceCopy = 0x00CC0020;
    private static readonly nint PerMonitorAwareV2 = -4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [LibraryImport("user32.dll")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint window, out Rect rect);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint window, ref Point point);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint item);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfoHeader info, uint usage);
}
