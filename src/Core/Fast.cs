using System.Buffers;
using System.Runtime.InteropServices;
using AssetsTools.NET.Texture;

namespace GameDumper;

/// The slowest inner loops as machine code (vendor/fast, C++): texture blocks to pixels, pixels to PNG, LZMA.
/// Without fast.dll, or for a format it doesn't know, the C# versions do the same work and give the same pixels.
public static unsafe class Fast
{
    [DllImport("fast")] static extern int gd_version();
    [DllImport("fast")] static extern int gd_decode(int format, byte* data, long size, int w, int h, byte* to, long room);
    [DllImport("fast")] static extern long gd_png_room(int w, int h);
    [DllImport("fast")] static extern long gd_png(byte* px, long size, int line, int x, int y, int sw, int sh, int turn, int bgr, int flip, byte* to, long room);
    [DllImport("fast")] static extern long gd_texture(int format, byte* data, long size, int w, int h, byte* to, long room);
    [DllImport("fast")] static extern long gd_lines(float* v, long count, int each, int places, byte* name, byte* to, long room);
    [DllImport("fast")] static extern long gd_faces(int* v, long count, int each, int kind, byte* to, long room);
    [DllImport("fast")] static extern int gd_lzma(byte* data, long size, byte* to, long room);

    /// GAMEDUMPER_FAST=0 switches it off, to compare.
    public static readonly bool On = Environment.GetEnvironmentVariable("GAMEDUMPER_FAST") != "0" && RuntimeInformation.ProcessArchitecture == Architecture.X64 && Works();
    static bool Works() { try { return gd_version() == 3; } catch { return false; } }

    /// The pixels of a block-compressed or plain texture: blue, green, red, alpha, or red first. Null when the format isn't supported at all.
    public static byte[]? Pixels(byte[] data, TextureFormat format, int w, int h, bool bgra = true) => Native(data, format, w, h, bgra) ?? TextureFile.DecodeManagedData(data, format, w, h, bgra);
    /// The same for a texture of Unity. Those made for the Switch are stored in another order, which only the C# code knows.
    public static byte[]? Pixels(TextureFile t, ReadOnlyMemory<byte> data) => (t.m_PlatformBlob is null or { Length: 0 } ? Native(data.Span, (TextureFormat)t.m_TextureFormat, t.m_Width, t.m_Height, true) : null) ?? t.DecodeTextureRaw(MemoryMarshal.TryGetArray(data, out var a) && a.Offset == 0 && a.Count == a.Array!.Length ? a.Array : data.ToArray());

    static bool Knows(TextureFormat f) => f is TextureFormat.RGB24 or TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.DXT1 or TextureFormat.DXT5 or TextureFormat.BC7 or TextureFormat.BC4 or TextureFormat.BC5 or TextureFormat.ETC_RGB4 or TextureFormat.ETC2_RGB4 or TextureFormat.ETC2_RGBA8;
    public static bool Direct(TextureFile t) => On && t.m_PlatformBlob is not { Length: > 0 } && Knows((TextureFormat)t.m_TextureFormat);
    static byte[]? Native(ReadOnlySpan<byte> data, TextureFormat format, int w, int h, bool bgra)
    {
        if (!On || w <= 0 || h <= 0 || (long)w * h * 4 > Array.MaxLength || !bgra && format == TextureFormat.RGBA32) return null;
        if (!Knows(format)) return null;
        var o = GC.AllocateUninitializedArray<byte>(w * h * 4); fixed (byte* s = data, d = o) if (gd_decode((int)format, s, data.Length, w, h, d, o.Length) == 0) return null;
        if (!bgra) { var p = MemoryMarshal.Cast<byte, uint>(o.AsSpan()); for (int i = 0; i < p.Length; i++) { uint v = p[i]; p[i] = v & 0xFF00FF00 | v >> 16 & 0xFF | (v & 0xFF) << 16; } }
        return o;
    }

    /// Writes a part of a picture as PNG. "turn": 0 = as it is, 1 = mirrored left to right, 2 = top to bottom, 3 = both, 4 = a quarter turn. False when it has to be done in C#.
    public static bool Png(string path, byte[] px, int line, int x, int y, int w, int h, int turn, bool bgra, bool flip)
    {
        if (!On || w <= 0 || h <= 0) return false; fixed (byte* s = px) { var p = s; return Make(path, turn == 4 ? gd_png_room(h, w) : gd_png_room(w, h), (o, room) => gd_png(p, px.Length, line, x, y, w, h, turn, bgra ? 1 : 0, flip ? 1 : 0, o, room)); }
    }
    /// A Unity texture straight to its PNG file, without the whole picture in between. False when it has to go the long way.
    public static bool Png(string path, TextureFile t, ReadOnlySpan<byte> data)
    {
        int w = t.m_Width, h = t.m_Height; if (!On || w <= 0 || h <= 0 || t.m_PlatformBlob is { Length: > 0 }) return false; fixed (byte* s = data) { var p = s; int n = data.Length; return Make(path, gd_png_room(w, h), (o, room) => gd_texture(t.m_TextureFormat, p, n, w, h, o, room)); }
    }
    delegate long Maker(byte* to, long room);
    static bool Make(string path, long room, Maker make)
    {
        if (room > int.MaxValue) return false;
        var small = room <= 1 << 20 ? ArrayPool<byte>.Shared.Rent((int)room) : null; byte* big = small == null ? (byte*)NativeMemory.Alloc((nuint)room) : null;
        try
        {
            fixed (byte* sm = small)
            {
                var o = small != null ? sm : big; long n = make(o, room); if (n <= 0) return false;
                using var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 0); f.Write(new ReadOnlySpan<byte>(o, (int)n)); return true;
            }
        }
        finally { if (small != null) ArrayPool<byte>.Shared.Return(small); else NativeMemory.Free(big); }
    }

    /// One LZMA block of a Unity bundle.
    public static bool Lzma(ReadOnlySpan<byte> data, Span<byte> to) { if (!On) return false; fixed (byte* s = data, d = to) return gd_lzma(s, data.Length, d, to.Length) == 1; }

    /// Lines of an OBJ file: a name and "each" numbers with up to "places" decimal places. 0 when it has to be done in C#.
    public static int Lines(ReadOnlySpan<float> v, int each, int places, ReadOnlySpan<byte> name, Span<byte> to) { if (!On || v.Length == 0) return 0; Span<byte> n = stackalloc byte[name.Length + 1]; name.CopyTo(n); n[^1] = 0; fixed (float* p = v) fixed (byte* q = n, d = to) return (int)gd_lines(p, v.Length / each, each, places, q, d, to.Length); }
    public static int Faces(ReadOnlySpan<int> v, int each, int kind, Span<byte> to) { if (!On || v.Length == 0) return 0; fixed (int* p = v) fixed (byte* d = to) return (int)gd_faces(p, v.Length / each, each, kind, d, to.Length); }
}
