using System.Buffers.Binary;
using System.IO.Compression;
using AssetsTools.NET.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace GameDumper;

/// A picture in memory, four bytes per pixel: red, green, blue, alpha.
public sealed record Pic(int W, int H, byte[] Px)
{
    public void Save(string path) => Png.Save(path, Px, W, H, false);

    /// A part of the picture. "turn" is how it was put into the sheet: 1 = turned clockwise, 2 = turned the other way, 3 = upside down. The result stands upright.
    public Pic Part(int x, int y, int w, int h, int turn = 0)
    {
        int sw = turn is 0 or 3 ? w : h, sh = turn is 0 or 3 ? h : w; if (x < 0 || y < 0 || x + sw > W || y + sh > H) { int ex = Math.Min(x + sw, W), ey = Math.Min(y + sh, H); if (x < 0 || y < 0 || ex <= x || ey <= y) throw new InvalidDataException("It lies outside the sheet."); }
        var o = new byte[checked(w * h * 4)];
        for (int j = 0; j < h; j++) for (int i = 0; i < w; i++)
        {
            int sx = turn switch { 1 => x + h - 1 - j, 2 => x + j, 3 => x + w - 1 - i, _ => x + i }, sy = turn switch { 1 => y + i, 2 => y + w - 1 - i, 3 => y + h - 1 - j, _ => y + j }; if (sx >= W || sy >= H) continue;
            int s = (sy * W + sx) * 4, d = (j * w + i) * 4; o[d] = Px[s]; o[d + 1] = Px[s + 1]; o[d + 2] = Px[s + 2]; o[d + 3] = Px[s + 3];
        }
        return new(w, h, o);
    }
    /// The same picture inside a larger, empty one.
    public Pic Within(int w, int h, int left, int top)
    {
        var o = new byte[checked(w * h * 4)];
        for (int j = Math.Max(0, -top); j < H && j + top < h; j++) { int from = Math.Max(0, -left), n = Math.Min(W, w - left) - from; if (n > 0) Buffer.BlockCopy(Px, (j * W + from) * 4, o, ((j + top) * w + left + from) * 4, n * 4); }
        return new(w, h, o);
    }
}

/// Picture files that ordinary viewers can't open: DDS, VTF, PVR, KTX, TGA and a few engines' own kinds.
public static class Textures
{
    public static readonly HashSet<string> Odd = new([".dds", ".vtf", ".pvr", ".ccz", ".ktx", ".tga", ".xyz", ".tlg", ".pcx"], StringComparer.OrdinalIgnoreCase);

    public static Pic Read(byte[] b, string ext = "")
    {
        if (b.Starts("DDS ")) return Dds(b); if (b.Starts("VTF\0")) return Vtf(b); if (b.Starts("CCZ!")) return Read(Inflate(b, 16)); if (b.Length > 2 && b[0] == 0x1F && b[1] == 0x8B) { using var g = new GZipStream(new MemoryStream(b), CompressionMode.Decompress); using var m = new MemoryStream(); g.CopyTo(m); return Read(m.ToArray(), ext); }
        if (b.Length > 52 && (U(b, 0) == 0x03525650 || U(b, 44) == 0x21525650)) return Pvr(b); if (b.Length > 64 && b[0] == 0xAB && b[1] == 'K') return Ktx(b); if (b.Starts("XYZ1")) return Xyz(b); if (b.Starts("TLG")) return Tlg.Read(b);
        if (ext.Equals(".pcx", StringComparison.OrdinalIgnoreCase)) return Pcx(b);
        return Plain(b);
    }
    /// PNG, JPEG, BMP, GIF, WebP, TGA, TIFF
    public static Pic Plain(byte[] b) { using var i = Image.Load<Rgba32>(b); var px = new byte[i.Width * i.Height * 4]; i.CopyPixelDataTo(px); return new(i.Width, i.Height, px); }

    static uint U(byte[] b, int at) => BitConverter.ToUInt32(b, at);
    static byte[] Inflate(byte[] b, int at) { using var z = new ZLibStream(new MemoryStream(b, at, b.Length - at), CompressionMode.Decompress); using var m = new MemoryStream(); z.CopyTo(m); return m.ToArray(); }
    static Pic Of(byte[] b, long at, TextureFormat f, int w, int h)
    {
        if (at >= b.Length) throw new InvalidDataException("The picture's data is missing."); var px = TextureFile.DecodeManagedData(b[(int)at..], f, w, h, false, null); if (px == null || px.Length < w * h * 4) throw new NotSupportedException($"The form {f} isn't supported."); return new(w, h, px.Length == w * h * 4 ? px : px[..(w * h * 4)]);
    }
    static Pic Masked(byte[] b, int at, int w, int h, int bits, uint r, uint g, uint bl, uint a)
    {
        var o = new byte[w * h * 4]; int n = bits / 8;
        static byte Take(uint v, uint m) { if (m == 0) return 0; int s = System.Numerics.BitOperations.TrailingZeroCount(m); uint top = m >> s; return (byte)(((v & m) >> s) * 255UL / top); }
        for (int i = 0; i < w * h; i++) { uint v = 0; for (int k = 0; k < n; k++) v |= (uint)b[at + i * n + k] << 8 * k; o[i * 4] = Take(v, r); o[i * 4 + 1] = Take(v, g); o[i * 4 + 2] = Take(v, bl); o[i * 4 + 3] = a == 0 ? (byte)255 : Take(v, a); if (g == 0 && bl == 0) o[i * 4 + 1] = o[i * 4 + 2] = o[i * 4]; }
        return new(w, h, o);
    }

    static Pic Dds(byte[] b)
    {
        int h = (int)U(b, 12), w = (int)U(b, 16); uint flags = U(b, 80), four = U(b, 84); int at = 128;
        if ((flags & 4) != 0)
        {
            if (four == 0x30315844) // "DX10"
            {
                uint dx = U(b, 128); at = 148;
                return Of(b, at, dx switch { >= 70 and <= 72 => TextureFormat.DXT1, >= 73 and <= 75 => TextureFormat.DXT3, >= 76 and <= 78 => TextureFormat.DXT5, >= 79 and <= 81 => TextureFormat.BC4, >= 82 and <= 84 => TextureFormat.BC5, 94 or 95 or 96 => TextureFormat.BC6H, 97 or 98 or 99 => TextureFormat.BC7, 28 or 29 => TextureFormat.RGBA32, 87 or 91 => TextureFormat.BGRA32, 10 => TextureFormat.RGBAHalf, 2 => TextureFormat.RGBAFloat, 61 => TextureFormat.R8, 49 => TextureFormat.RG16, _ => throw new NotSupportedException($"DDS kind {dx} isn't supported.") }, w, h);
            }
            return Of(b, at, System.Text.Encoding.ASCII.GetString(b, 84, 4) switch { "DXT1" => TextureFormat.DXT1, "DXT2" or "DXT3" => TextureFormat.DXT3, "DXT4" or "DXT5" => TextureFormat.DXT5, "ATI1" or "BC4U" => TextureFormat.BC4, "ATI2" or "BC5U" => TextureFormat.BC5, "q\0\0\0" => TextureFormat.RGBAHalf, "t\0\0\0" => TextureFormat.RGBAFloat, var x => throw new NotSupportedException($"DDS kind {x} isn't supported.") }, w, h);
        }
        int bits = (int)U(b, 88); if (bits is not (8 or 16 or 24 or 32)) throw new NotSupportedException($"DDS with {bits} bits isn't supported.");
        if ((flags & 2) != 0 && (flags & 0x40) == 0) return Masked(b, at, w, h, bits, 0, 0, 0, U(b, 104)); return Masked(b, at, w, h, bits, U(b, 92), U(b, 96), U(b, 100), (flags & 1) != 0 ? U(b, 104) : 0);
    }

    // ---- Valve's texture format --------------------------------------------------------------

    static Pic Vtf(byte[] b)
    {
        int minor = (int)U(b, 8), head = (int)U(b, 12); int w = BitConverter.ToUInt16(b, 16), h = BitConverter.ToUInt16(b, 18), frames = Math.Max(1, (int)BitConverter.ToUInt16(b, 24)); uint flags = U(b, 20); int form = (int)U(b, 52), mips = b[56], low = (int)U(b, 57), lw = b[61], lh = b[62]; int depth = minor >= 2 ? Math.Max(1, (int)BitConverter.ToUInt16(b, 63)) : 1;
        int faces = (flags & 0x4000) == 0 ? 1 : minor < 5 && BitConverter.ToUInt16(b, 26) != 0xFFFF ? 7 : 6; long at = head + (low < 0 || lw == 0 ? 0 : Size(low, lw, lh));
        if (minor >= 3) { int n = (int)U(b, 68); for (int i = 0; i < n; i++) { int e = 80 + i * 8; if (b[e] == 0x30 && b[e + 1] == 0 && b[e + 2] == 0) at = U(b, e + 4); } }
        for (int m = mips - 1; m > 0; m--) at += (long)Size(form, Math.Max(1, w >> m), Math.Max(1, h >> m)) * frames * faces * Math.Max(1, depth >> m);
        return form switch
        {
            0 => Of(b, at, TextureFormat.RGBA32, w, h), 1 => Masked(b, (int)at, w, h, 32, 0xFF000000, 0xFF0000, 0xFF00, 0xFF), 2 or 9 => Masked(b, (int)at, w, h, 24, 0xFF, 0xFF00, 0xFF0000, 0), 3 or 10 => Masked(b, (int)at, w, h, 24, 0xFF0000, 0xFF00, 0xFF, 0), 4 => Masked(b, (int)at, w, h, 16, 0x1F, 0x7E0, 0xF800, 0),
            5 => Masked(b, (int)at, w, h, 8, 0xFF, 0, 0, 0), 6 => Masked(b, (int)at, w, h, 16, 0xFF, 0, 0, 0xFF00), 8 => Masked(b, (int)at, w, h, 8, 0, 0, 0, 0xFF), 11 => Masked(b, (int)at, w, h, 32, 0xFF00, 0xFF0000, 0xFF000000, 0xFF), 12 => Masked(b, (int)at, w, h, 32, 0xFF0000, 0xFF00, 0xFF, 0xFF000000), 16 => Masked(b, (int)at, w, h, 32, 0xFF0000, 0xFF00, 0xFF, 0),
            13 or 20 => Of(b, at, TextureFormat.DXT1, w, h), 14 => Of(b, at, TextureFormat.DXT3, w, h), 15 => Of(b, at, TextureFormat.DXT5, w, h), 17 => Masked(b, (int)at, w, h, 16, 0xF800, 0x7E0, 0x1F, 0), 18 => Masked(b, (int)at, w, h, 16, 0x7C00, 0x3E0, 0x1F, 0), 19 => Masked(b, (int)at, w, h, 16, 0xF00, 0xF0, 0xF, 0xF000), 21 => Masked(b, (int)at, w, h, 16, 0x7C00, 0x3E0, 0x1F, 0x8000),
            22 => Masked(b, (int)at, w, h, 16, 0xFF, 0xFF00, 0, 0), 24 => Of(b, at, TextureFormat.RGBAHalf, w, h), 29 => Of(b, at, TextureFormat.RGBAFloat, w, h), 34 or 37 => Of(b, at, TextureFormat.BC5, w, h), 35 or 38 => Of(b, at, TextureFormat.BC4, w, h), 70 => Of(b, at, TextureFormat.BC7, w, h), _ => throw new NotSupportedException($"VTF kind {form} isn't supported.")
        };
    }
    static int Size(int form, int w, int h) => form switch
    {
        13 or 20 or 35 or 38 => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8, 14 or 15 or 34 or 37 or 70 => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16, 0 or 1 or 11 or 12 or 16 or 23 or 26 or 27 => w * h * 4, 2 or 3 or 9 or 10 => w * h * 3, 5 or 7 or 8 => w * h, 24 or 25 => w * h * 8, 28 => w * h * 12, 29 => w * h * 16, _ => w * h * 2
    };

    // ---- phone textures ----------------------------------------------------------------------

    static Pic Pvr(byte[] b)
    {
        if (U(b, 0) == 0x03525650)
        {
            ulong f = BitConverter.ToUInt64(b, 8); int h = (int)U(b, 24), w = (int)U(b, 28); long at = 52 + U(b, 48);
            if (f >> 32 == 0) return Of(b, at, f switch { 0 => TextureFormat.PVRTC_RGB2, 1 => TextureFormat.PVRTC_RGBA2, 2 => TextureFormat.PVRTC_RGB4, 3 => TextureFormat.PVRTC_RGBA4, 6 => TextureFormat.ETC_RGB4, 7 => TextureFormat.DXT1, 9 => TextureFormat.DXT3, 11 => TextureFormat.DXT5, 22 => TextureFormat.ETC2_RGB4, 23 => TextureFormat.ETC2_RGBA8, 24 => TextureFormat.ETC2_RGBA1, 27 => TextureFormat.ASTC_RGBA_4x4, 31 => TextureFormat.ASTC_RGBA_6x6, 34 => TextureFormat.ASTC_RGBA_8x8, _ => throw new NotSupportedException($"PVR kind {f} isn't supported.") }, w, h);
            uint chan = (uint)f, bit = (uint)(f >> 32); int bits = 0; for (int i = 0; i < 4; i++) bits += b[12 + i]; var m = new Dictionary<char, uint>(); int left = bits; bool bytes = bits >= 24; int up = 0;
            for (int i = 0; i < 4; i++) { int n = b[12 + i]; if (n == 0) continue; char c = (char)b[8 + i]; if (bytes) { m[c] = ((1u << n) - 1) << up; up += n; } else { left -= n; m[c] = ((1u << n) - 1) << left; } }
            uint Of1(char c) => m.GetValueOrDefault(c); return Masked(b, (int)at, w, h, bits, Of1('r') | Of1('l'), Of1('g'), Of1('b'), Of1('a'));
        }
        else
        {
            int head = (int)U(b, 0), h = (int)U(b, 4), w = (int)U(b, 8); int form = b[16], bits = (int)U(b, 24);
            return form switch
            {
                0x12 => Of(b, head, TextureFormat.RGBA32, w, h), 0x10 => Masked(b, head, w, h, 16, 0xF000, 0xF00, 0xF0, 0xF), 0x11 => Masked(b, head, w, h, 16, 0xF800, 0x7C0, 0x3E, 1), 0x13 => Masked(b, head, w, h, 16, 0xF800, 0x7E0, 0x1F, 0), 0x15 => Masked(b, head, w, h, 24, 0xFF, 0xFF00, 0xFF0000, 0), 0x16 => Masked(b, head, w, h, 8, 0xFF, 0, 0, 0), 0x17 => Masked(b, head, w, h, 16, 0xFF, 0, 0, 0xFF00), 0x1A => Of(b, head, TextureFormat.BGRA32, w, h),
                0x18 or 0xC => Of(b, head, TextureFormat.PVRTC_RGBA2, w, h), 0x19 or 0xD => Of(b, head, TextureFormat.PVRTC_RGBA4, w, h), 0x36 => Of(b, head, TextureFormat.ETC_RGB4, w, h), _ => throw new NotSupportedException($"PVR kind {form} isn't supported.")
            };
        }
    }

    static Pic Ktx(byte[] b)
    {
        if (b[5] == '2') throw new NotSupportedException("KTX 2 isn't supported."); uint form = U(b, 28); int w = (int)U(b, 36), h = (int)U(b, 40); long at = 64 + U(b, 60) + 4;
        return Of(b, at, form switch { 0x8D64 => TextureFormat.ETC_RGB4, 0x9274 or 0x9275 => TextureFormat.ETC2_RGB4, 0x9278 or 0x9279 => TextureFormat.ETC2_RGBA8, 0x9276 or 0x9277 => TextureFormat.ETC2_RGBA1, 0x83F0 or 0x83F1 => TextureFormat.DXT1, 0x83F2 => TextureFormat.DXT3, 0x83F3 => TextureFormat.DXT5, 0x8E8C => TextureFormat.BC7, 0x8C02 => TextureFormat.PVRTC_RGBA4, 0x8C03 => TextureFormat.PVRTC_RGBA2, 0x8058 or 0x1908 => TextureFormat.RGBA32, 0x93B0 => TextureFormat.ASTC_RGBA_4x4, 0x93B4 => TextureFormat.ASTC_RGBA_6x6, 0x93B7 => TextureFormat.ASTC_RGBA_8x8, _ => throw new NotSupportedException($"KTX kind 0x{form:X} isn't supported.") }, w, h);
    }

    // ---- small ones ---------------------------------------------------------------------------

    /// RPG Maker 2000 and 2003: a palette and one byte per pixel, squeezed.
    static Pic Xyz(byte[] b)
    {
        int w = BitConverter.ToUInt16(b, 4), h = BitConverter.ToUInt16(b, 6); var d = Inflate(b, 8); if (d.Length < 768 + w * h) throw new InvalidDataException("The picture is cut off."); return Indexed(d.AsSpan(768), w, h, d, false);
    }
    public static Pic Indexed(ReadOnlySpan<byte> px, int w, int h, ReadOnlySpan<byte> pal, bool clear255)
    {
        var o = new byte[w * h * 4]; for (int i = 0; i < w * h; i++) { int c = px[i]; o[i * 4] = pal[c * 3]; o[i * 4 + 1] = pal[c * 3 + 1]; o[i * 4 + 2] = pal[c * 3 + 2]; o[i * 4 + 3] = clear255 && c == 255 ? (byte)0 : (byte)255; } return new(w, h, o);
    }
    static Pic Pcx(byte[] b)
    {
        if (b.Length < 129 || b[0] != 10) throw new InvalidDataException("Not a PCX picture."); int S(int at) => BitConverter.ToInt16(b, at); int w = S(8) - S(4) + 1, h = S(10) - S(6) + 1, planes = b[65], line = S(66), bits = b[3]; if (bits != 8) throw new NotSupportedException($"PCX with {bits} bits isn't supported.");
        var row = new byte[line * planes * h]; int p = 128, q = 0; while (q < row.Length && p < b.Length) { int v = b[p++], n = 1; if (b[2] == 1 && v >= 192) { n = v & 63; v = b[p++]; } while (n-- > 0 && q < row.Length) row[q++] = (byte)v; }
        var o = new byte[w * h * 4]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int d = (y * w + x) * 4; o[d + 3] = 255; if (planes >= 3) for (int c = 0; c < 3; c++) o[d + c] = row[(y * planes + c) * line + x]; else { int c = b.Length - 768 + row[y * line + x] * 3; o[d] = b[c]; o[d + 1] = b[c + 1]; o[d + 2] = b[c + 2]; } } return new(w, h, o);
    }
}
