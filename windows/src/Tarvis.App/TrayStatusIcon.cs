using System.Runtime.InteropServices;
using Tarvis.Core;

namespace Tarvis.App;

// Native tray overlays keep their shape at small taskbar sizes. No font or
// external image dependency; every owned GDI/icon handle is released by the tray.
internal enum TrayMenuSymbol { Open, Connect, Stop, Exit }

internal static class TrayStatusIcon
{
    public static nint Create(nint original, int size, TrayIndicator state)
    {
        nint dc = 0, bitmap = 0, previous = 0, mask = 0;
        IconInfo source = default;
        try
        {
            if (!GetIconInfo(original, out source)) return 0;
            dc = CreateCompatibleDC(0); if (dc == 0) return 0;
            var info = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out nint bits, 0, 0);
            if (bitmap == 0 || bits == 0) return 0;
            previous = SelectObject(dc, bitmap);
            Marshal.Copy(new int[size * size], 0, bits, size * size);
            if (!DrawIconEx(dc, 0, 0, original, size, size, 0, 0, 3)) return 0;
            var pixels = new int[size * size]; Marshal.Copy(bits, pixels, 0, pixels.Length);
            double radius = size * .31, center = size - radius - .35;
            uint background = state switch {
                TrayIndicator.Vpn => 0xff168a45, TrayIndicator.Proxy => 0xff096bc2,
                TrayIndicator.Connecting or TrayIndicator.Attention => 0xffedac24,
                TrayIndicator.Error => 0xffc93737, _ => 0xff626b76
            };
            uint foreground = state is TrayIndicator.Connecting or TrayIndicator.Attention ? 0xff29251a : 0xffffffff;
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                // Supersample only the badge, preserving the original brand icon.
                if (x < center - radius - 1 || y < center - radius - 1) continue;
                uint originalPixel = unchecked((uint)pixels[y * size + x]);
                double a = 0, red = 0, green = 0, blue = 0;
                for (int sy = 0; sy < 4; sy++) for (int sx = 0; sx < 4; sx++)
                {
                    double dx = (x + (sx + .5) / 4 - center) / radius;
                    double dy = (y + (sy + .5) / 4 - center) / radius;
                    double distance = dx * dx + dy * dy;
                    uint color = distance > 1 ? originalPixel : distance > .77 ? 0xffffffff : Mark(dx, dy, state) ? foreground : background;
                    double alpha = (color >> 24) / 255d;
                    a += alpha; red += color >> 16 & 255; green += color >> 8 & 255; blue += color & 255;
                }
                pixels[y * size + x] = a == 0 ? 0 : unchecked((int)((uint)Math.Round(a / 16 * 255) << 24 |
                    (uint)Math.Round(red / 16) << 16 | (uint)Math.Round(green / 16) << 8 | (uint)Math.Round(blue / 16)));
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            SelectObject(dc, previous); previous = 0;
            mask = CreateBitmap(size, size, 1, 1, new byte[((size + 15) / 16 * 2) * size]);
            if (mask == 0) return 0;
            return CreateIconIndirect(new IconInfo { IsIcon = true, Color = bitmap, Mask = mask });
        }
        catch { return 0; }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (dc != 0) DeleteDC(dc);
            if (bitmap != 0) DeleteObject(bitmap);
            if (mask != 0) DeleteObject(mask);
            if (source.Color != 0) DeleteObject(source.Color);
            if (source.Mask != 0) DeleteObject(source.Mask);
        }
    }
    public static nint MenuGlyph(TrayMenuSymbol symbol, int size, bool enabled = true)
    {
        var info = new BitmapInfo { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        nint bitmap = CreateDIBSection(0, ref info, 0, out nint bits, 0, 0);
        if (bitmap == 0 || bits == 0) return 0;
        try
        {
            uint color = GetSysColor(enabled ? 7 : 17); // Native menu text / disabled text.
            uint red = color & 255, green = color >> 8 & 255, blue = color >> 16 & 255;
            var pixels = new int[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                int coverage = 0;
                for (int sy = 0; sy < 4; sy++) for (int sx = 0; sx < 4; sx++)
                    if (MenuMark((x + (sx + .5) / 4 - size / 2d) / (size * .5), (y + (sy + .5) / 4 - size / 2d) / (size * .5), symbol)) coverage++;
                uint alpha = (uint)Math.Round(coverage / 16d * 255);
                pixels[y * size + x] = unchecked((int)(alpha << 24 | red * alpha / 255 << 16 | green * alpha / 255 << 8 | blue * alpha / 255));
            }
            Marshal.Copy(pixels, 0, bits, pixels.Length); return bitmap;
        }
        catch { DeleteObject(bitmap); return 0; }
    }
    private static bool MenuMark(double x, double y, TrayMenuSymbol symbol)
    {
        const double w = .075;
        return symbol switch {
            TrayMenuSymbol.Open => Line(x,y,-.65,-.55,.65,-.55,w) || Line(x,y,-.65,-.55,-.65,.55,w) ||
                Line(x,y,-.65,.55,.65,.55,w) || Line(x,y,.65,-.55,.65,.55,w) || Line(x,y,-.65,-.2,.65,-.2,w),
            TrayMenuSymbol.Connect => Line(x,y,-.38,-.62,-.38,.62,w) || Line(x,y,-.38,-.62,.56,0,w) || Line(x,y,-.38,.62,.56,0,w),
            TrayMenuSymbol.Stop => Math.Abs(Math.Max(Math.Abs(x),Math.Abs(y)) - .48) < w,
            _ => Line(x,y,-.62,-.62,-.62,.62,w) || Line(x,y,-.62,-.62,.1,-.62,w) || Line(x,y,-.62,.62,.1,.62,w) ||
                Line(x,y,-.2,0,.68,0,w) || Line(x,y,.28,-.38,.68,0,w) || Line(x,y,.28,.38,.68,0,w)
        };
    }
    // Use the same Fluent/MDL2 glyphs as the navigation, including its Windows
    // 10 fallback. Supersampling produces an alpha bitmap for a native HMENU.
    public static nint MenuFontGlyph(string glyph, int imageSize, bool enabled)
    {
        if (glyph.Length != 1 || imageSize is < 1 or > 256) return 0;
        nint dc = 0, canvas = 0, font = 0, oldFont = 0, oldBitmap = 0, result = 0;
        try
        {
            int side = imageSize * 4;
            dc = CreateCompatibleDC(0); if (dc == 0) return 0;
            var large = new BitmapInfo { Size = 40, Width = side, Height = -side, Planes = 1, BitCount = 32 };
            canvas = CreateDIBSection(dc, ref large, 0, out nint bits, 0, 0);
            if (canvas == 0 || bits == 0) throw new InvalidOperationException();
            oldBitmap = SelectObject(dc, canvas); Marshal.Copy(new int[side * side], 0, bits, side * side);
            bool found = false;
            foreach (string face in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                nint next = CreateFont(-(int)(side * .9), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, face);
                if (next == 0) continue;
                nint previous = SelectObject(dc, next);
                if (oldFont == 0) oldFont = previous;
                if (font != 0) DeleteObject(font); font = next;
                ushort[] indices = new ushort[1];
                if (GetGlyphIndices(dc, glyph, 1, indices, 1) != uint.MaxValue && indices[0] != ushort.MaxValue) { found = true; break; }
            }
            if (!found) throw new InvalidOperationException();
            _ = SetBkMode(dc, 1); _ = SetTextColor(dc, 0xffffff);
            var rect = new FontRect { Right = side, Bottom = side };
            if (DrawText(dc, glyph, 1, ref rect, 1 | 4 | 0x20 | 0x800) == 0) throw new InvalidOperationException();
            var source = new int[side * side]; Marshal.Copy(bits, source, 0, source.Length);
            var small = new BitmapInfo { Size = 40, Width = imageSize, Height = -imageSize, Planes = 1, BitCount = 32 };
            result = CreateDIBSection(0, ref small, 0, out nint output, 0, 0);
            if (result == 0 || output == 0) throw new InvalidOperationException();
            uint color = GetSysColor(enabled ? 7 : 17), red = color & 255, green = color >> 8 & 255, blue = color >> 16 & 255;
            var pixels = new int[imageSize * imageSize];
            for (int y = 0; y < imageSize; y++) for (int x = 0; x < imageSize; x++)
            {
                int coverage = 0;
                for (int sy = 0; sy < 4; sy++) for (int sx = 0; sx < 4; sx++) coverage += source[(y * 4 + sy) * side + x * 4 + sx] & 255;
                uint alpha = (uint)((coverage + 8) / 16);
                pixels[y * imageSize + x] = unchecked((int)(alpha << 24 | red * alpha / 255 << 16 | green * alpha / 255 << 8 | blue * alpha / 255));
            }
            Marshal.Copy(pixels, 0, output, pixels.Length); return result;
        }
        catch { if (result != 0) DeleteObject(result); return 0; }
        finally
        {
            if (oldFont != 0) SelectObject(dc, oldFont); if (font != 0) DeleteObject(font);
            if (oldBitmap != 0) SelectObject(dc, oldBitmap); if (canvas != 0) DeleteObject(canvas);
            if (dc != 0) DeleteDC(dc);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct FontRect { public int Left, Top, Right, Bottom; }
    [DllImport("gdi32.dll", EntryPoint = "CreateFontW", CharSet = CharSet.Unicode)]
    private static extern nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeout, uint charset, uint output, uint clip, uint quality, uint family, string face);
    [DllImport("gdi32.dll", EntryPoint = "GetGlyphIndicesW", CharSet = CharSet.Unicode)] private static extern uint GetGlyphIndices(nint dc, string text, int count, [Out] ushort[] indices, uint flags);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("user32.dll", EntryPoint = "DrawTextW", CharSet = CharSet.Unicode)] private static extern int DrawText(nint dc, string text, int count, ref FontRect rect, uint flags);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int index);
    public static nint MenuBitmap(nint icon)
    {
        if (!GetIconInfo(icon, out var info)) return 0;
        if (info.Mask != 0) DeleteObject(info.Mask);
        return info.Color;
    }
    public static void ReleaseBitmap(nint bitmap) { if (bitmap != 0) DeleteObject(bitmap); }
    private static bool Mark(double x, double y, TrayIndicator state) => state switch {
        TrayIndicator.Vpn => Line(x,y,-.52,-.03,-.15,.36,.16) || Line(x,y,-.15,.36,.55,-.4,.16),
        TrayIndicator.Proxy => Line(x,y,-.28,-.52,-.28,.52,.13) || Line(x,y,-.28,-.5,.22,-.5,.13) ||
            Line(x,y,.22,-.5,.4,-.22,.13) || Line(x,y,.4,-.22,.22,.04,.13) || Line(x,y,.22,.04,-.28,.04,.13),
        TrayIndicator.Connecting => Circle(x+.43,y,.14) || Circle(x,y,.14) || Circle(x-.43,y,.14),
        TrayIndicator.Attention => Line(x,y,0,-.5,0,.12,.13) || Circle(x,y-.48,.14),
        TrayIndicator.Error => Line(x,y,-.37,-.37,.37,.37,.15) || Line(x,y,.37,-.37,-.37,.37,.15),
        _ => Math.Abs(x) < .36 && Math.Abs(y) < .36
    };
    private static bool Circle(double x,double y,double radius) => x*x+y*y <= radius*radius;
    private static bool Line(double x,double y,double ax,double ay,double bx,double by,double width)
    {
        double dx=bx-ax,dy=by-ay,t=Math.Clamp(((x-ax)*dx+(y-ay)*dy)/(dx*dx+dy*dy),0,1);
        return Circle(x-ax-t*dx,y-ay-t*dy,width);
    }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { [MarshalAs(UnmanagedType.Bool)] public bool IsIcon; public uint X,Y; public nint Mask,Color; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public uint Size; public int Width,Height; public ushort Planes,BitCount; public uint Compression,SizeImage; public int XPels,YPels; public uint Used,Important,Colors; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetIconInfo(nint icon,out IconInfo info);
    [DllImport("user32.dll")] private static extern nint CreateIconIndirect(in IconInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(nint dc,int x,int y,nint icon,int width,int height,uint step,nint brush,uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte[] bits);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint obj);
}
