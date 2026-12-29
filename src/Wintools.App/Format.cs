using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Wintools.Core;

namespace Wintools;

/// <summary>Helpers for bindings.</summary>
public static class Format
{
    public static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility VisibleUnless(bool value) => VisibleIf(!value);

    public static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(p => !string.IsNullOrEmpty(p)));

    public static string Bytes(double bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        var unit = 0;
        for (; bytes >= 1000 && unit < units.Length - 1; unit++)
            bytes /= 1024;
        return $"{bytes.ToString(unit == 0 || bytes >= 100 ? "N0" : "N1")} {units[unit]}";
    }

    public static string Speed(double bytesPerSecond) => bytesPerSecond < 1 ? "0 KB/s" : $"{Bytes(Math.Max(bytesPerSecond, 103)).Replace("bytes", "B")}/s";

    /// <summary>The speed of a connection, which is counted in bits.</summary>
    public static string BitRate(long bits) => bits >= 1_000_000_000 ? $"{bits / 1e9:0.#} Gbit/s" : $"{bits / 1e6:0} Mbit/s";
}

/// <summary>The icons of programs.</summary>
public static class Icons
{
    private static readonly Dictionary<string, WriteableBitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The icon of a program, or the given symbol for something without one. It is read right away, which is quick:
    /// a card makes no room for a picture that arrives later.
    /// </summary>
    public static IconElement For(string? program, string glyph)
    {
        if (string.IsNullOrEmpty(program))
            return new FontIcon { Glyph = glyph };
        if (!Cache.TryGetValue(program, out var image))
            Cache[program] = image = Load(program);
        return image is null ? new FontIcon { Glyph = glyph } : new ImageIcon { Source = image, Width = 20, Height = 20 };
    }

    private static WriteableBitmap? Load(string program)
    {
        if (ProgramIcon.Read(program) is not { } pixels)
            return null;
        var image = new WriteableBitmap(ProgramIcon.Size, ProgramIcon.Size);
        using (var target = image.PixelBuffer.AsStream())
            target.Write(pixels);
        image.Invalidate();
        return image;
    }
}
