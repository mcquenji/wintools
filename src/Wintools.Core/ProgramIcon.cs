using System.Runtime.InteropServices;

namespace Wintools.Core;

/// <summary>Reads the icon out of a program file. The thumbnails of the shell are often empty the first time.</summary>
public static partial class ProgramIcon
{
    public const int Size = 48;

    /// <summary>The icon as rows of premultiplied BGRA pixels, or null if the program has none.</summary>
    public static byte[]? Read(string program)
    {
        if (PrivateExtractIcons(program, 0, Size, Size, out var icon, out _, 1, 0) is 0 or uint.MaxValue || icon == 0)
            return null;
        var screen = CreateCompatibleDC(0);
        var header = new BitmapHeader { Length = Marshal.SizeOf<BitmapHeader>(), Width = Size, Height = -Size /* top row first */, Planes = 1, Bits = 32 };
        var bitmap = CreateDIBSection(screen, header, 0, out var data, 0, 0);
        try
        {
            if (bitmap == 0)
                return null;
            var before = SelectObject(screen, bitmap);
            const uint normal = 3;
            var isDrawn = DrawIconEx(screen, 0, 0, icon, Size, Size, 0, 0, normal);
            _ = SelectObject(screen, before);
            if (!isDrawn)
                return null;
            var pixels = new byte[Size * Size * 4];
            Marshal.Copy(data, pixels, 0, pixels.Length);
            FillOldIcon(pixels);
            return pixels;
        }
        finally
        {
            _ = DeleteObject(bitmap);
            _ = DeleteDC(screen);
            _ = DestroyIcon(icon);
        }
    }

    /// <summary>Icons from before Windows XP have no transparency values. Without any, everything drawn becomes solid.</summary>
    private static void FillOldIcon(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
                return;
        }
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if ((pixels[i] | pixels[i + 1] | pixels[i + 2]) != 0)
                pixels[i + 3] = 255;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Length, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, HorizontalResolution, VerticalResolution, UsedColors, ImportantColors;
    }

    [LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIcons(string file, int index, int width, int height, out nint icon, out uint id, uint count, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DrawIconEx(nint target, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint context);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint context);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint context, in BitmapHeader header, uint usage, out nint data, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint context, nint item);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint item);
}
