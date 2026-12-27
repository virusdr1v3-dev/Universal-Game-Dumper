using System.Numerics;

namespace GameDumper;

/// Kirikiri's own picture format, TLG 5 and 6. The method is W.Dee's, from Kirikiri itself; this follows the libtlg-rs reader (MIT).
public static class Tlg
{
    public static Pic Read(byte[] b)
    {
        if (b.Starts("TLG0.0\0sds\x1a")) b = b[15..]; if (b.Starts("TLG5.0\0raw\x1a")) return Five(b, 11); if (b.Starts("TLG6.0\0raw\x1a")) return Six(b, 11);
        throw new NotSupportedException("This TLG picture is protected or of an unknown kind.");
    }

    static int Slide(byte[] o, int n, byte[] b, int p, int size, byte[] text, int r)
    {
        uint flags = 0; int q = 0, end = p + size;
        while (p < end)
        {
            flags >>= 1; if ((flags & 256) == 0) { flags = b[p++] | 0xFF00u; if (p >= end) break; }
            if ((flags & 1) != 0) { int m = b[p] | (b[p + 1] & 15) << 8, len = (b[p + 1] >> 4) + 3; p += 2; if (len == 18) len += b[p++]; while (len-- > 0) { byte c = text[m]; if (q < n) o[q] = c; q++; text[r] = c; r = r + 1 & 4095; m = m + 1 & 4095; } }
            else { byte c = b[p++]; if (q < n) o[q] = c; q++; text[r] = c; r = r + 1 & 4095; }
        }
        return r;
    }

    static Pic Five(byte[] b, int p)
    {
        int I() { p += 4; return BitConverter.ToInt32(b, p - 4); } int colors = b[p++], w = I(), h = I(), block = I(); if (colors is not (1 or 3 or 4)) throw new NotSupportedException($"TLG 5 with {colors} colours isn't supported.");
        int blocks = (h - 1) / block + 1; p += blocks * 4; var text = new byte[4096]; int r = 0; var o = new byte[checked(w * h * 4)]; var part = new byte[colors][]; for (int c = 0; c < colors; c++) part[c] = new byte[block * w];
        for (int y0 = 0; y0 < h; y0 += block)
        {
            for (int c = 0; c < colors; c++) { byte mark = b[p++]; int size = I(); if (mark == 0) r = Slide(part[c], part[c].Length, b, p, size, text, r); else Buffer.BlockCopy(b, p, part[c], 0, Math.Min(size, part[c].Length)); p += size; }
            for (int y = y0, k = 0; y < Math.Min(h, y0 + block); y++)
            {
                byte pb = 0, pg = 0, pr = 0, pa = 0; int d = y * w * 4, up = d - w * 4;
                for (int x = 0; x < w; x++, k++, d += 4, up += 4)
                {
                    if (colors == 1) { pb += part[0][k]; o[d] = o[d + 1] = o[d + 2] = (byte)(pb + (y > 0 ? o[up] : 0)); o[d + 3] = 255; continue; }
                    byte g = part[1][k]; pb += (byte)(part[0][k] + g); pg += g; pr += (byte)(part[2][k] + g); if (colors == 4) pa += part[3][k];
                    o[d] = (byte)(pr + (y > 0 ? o[up] : 0)); o[d + 1] = (byte)(pg + (y > 0 ? o[up + 1] : 0)); o[d + 2] = (byte)(pb + (y > 0 ? o[up + 2] : 0)); o[d + 3] = colors == 4 ? (byte)(pa + (y > 0 ? o[up + 3] : 0)) : (byte)255;
                }
            }
        }
        return new(w, h, o);
    }

    // ---- version 6 --------------------------------------------------------------------------

    static readonly byte[,] Golomb = Table();
    static byte[,] Table()
    {
        int[][] z = [[3, 7, 15, 27, 63, 108, 223, 448, 130], [3, 5, 13, 24, 51, 95, 192, 384, 257], [2, 5, 12, 21, 39, 86, 155, 320, 384], [2, 3, 9, 18, 33, 61, 129, 258, 511]]; var t = new byte[1024, 4];
        for (int n = 0; n < 4; n++) { int a = 0; for (int i = 0; i < 9; i++) for (int j = 0; j < z[n][i]; j++) t[a++, n] = (byte)i; } return t;
    }

    static void Values(uint[] px, int count, byte[] pool, bool first, int c)
    {
        int n = 3, a = 0, bit = 1, at = 0, i = 0; bool zero = (pool[0] & 1) == 0; uint Fetch() => BitConverter.ToUInt32(pool, at) >> bit; void Skip(int k) { bit += k; at += bit >> 3; bit &= 7; } uint keep = ~(0xFFu << 8 * c);
        // Counts the zeros in front of the next 1 and steps past both.
        int Zeros() { int all = 0; while (true) { uint t = Fetch() & 0xFFF; if (t != 0) { int z = BitOperations.TrailingZeroCount(t); Skip(z + 1); return all + z; } all += 12; Skip(12); } }
        while (i < count)
        {
            int z = Zeros(), run = 1 << z; run += (int)(Fetch() & (uint)(run - 1)); Skip(z);
            if (zero) while (run-- > 0 && i < count) { px[i] = first ? 0 : px[i] & keep; i++; }
            else while (run-- > 0 && i < count)
            {
                int k = Golomb[a, n], lead; if (Fetch() != 0) lead = Zeros(); else { at += 5; lead = pool[at - 1]; bit = 0; }
                int v = (lead << k) + (int)(Fetch() & (1u << k) - 1); Skip(k); int sign = (v & 1) - 1; v >>= 1; a += v; byte val = (byte)((v ^ sign) + sign + 1);
                px[i] = first ? val : px[i] & keep | (uint)val << 8 * c; i++; if (--n < 0) { a >>= 1; n = 3; }
            }
            zero = !zero;
        }
    }

    static byte Median(byte a, byte b, byte c) { byte lo = Math.Min(a, b), hi = Math.Max(a, b); return c >= hi ? lo : c < lo ? hi : (byte)(a + b - c); }

    static Pic Six(byte[] b, int p)
    {
        int colors = b[p]; if (colors is not (1 or 3 or 4) || b[p + 1] != 0 || b[p + 2] != 0 || b[p + 3] != 0) throw new NotSupportedException("This kind of TLG 6 picture isn't supported."); p += 4; int I() { p += 4; return BitConverter.ToInt32(b, p - 4); }
        int w = I(), h = I(), most = I(), across = (w - 1) / 8 + 1, down = (h - 1) / 8 + 1, whole = w / 8, rest = w - whole * 8; var pool = new byte[most / 8 + 16]; var px = new uint[w * 8 + 1]; var filters = new byte[across * down]; var text = new byte[4096];
        for (int i = 0, q = 0; i < 32; i++) for (int j = 0; j < 16; j++) { for (int k = 0; k < 4; k++) text[q++] = (byte)i; for (int k = 0; k < 4; k++) text[q++] = (byte)j; }
        int size = I(); Slide(filters, filters.Length, b, p, size, text, 0); p += size; uint start = colors == 3 ? 0xFF000000 : 0; var prev = new uint[w]; Array.Fill(prev, start); var all = new uint[checked(w * h)];
        for (int y = 0; y < h; y += 8)
        {
            int lim = Math.Min(h, y + 8), n = (lim - y) * w;
            for (int c = 0; c < colors; c++) { uint len = (uint)I(); if (len >> 30 != 0) throw new NotSupportedException("This kind of TLG 6 picture isn't supported."); int bytes = (int)(len + 7) / 8; Array.Clear(pool); Buffer.BlockCopy(b, p, pool, 0, bytes); p += bytes; Values(px, n, pool, c == 0 && colors != 1, c); }
            for (int yy = y; yy < lim; yy++)
            {
                var cur = all.AsSpan(yy * w, w); bool right = (yy & 1) == 0; int odd = lim - yy - 1 - (yy - y), skip = (lim - y) * 8; uint left = start, corner = start;
                for (int blk = 0; blk < across; blk++)
                {
                    int bw = blk < whole ? 8 : rest, at = skip * blk + bw * (yy - y); if ((blk & 1) != 0) at += odd * bw; if (!right) at += bw - 1; int f = filters[y / 8 * across + blk];
                    for (int x = blk * 8; x < blk * 8 + bw; x++, at += right ? 1 : -1)
                    {
                        uint v = px[at]; byte B = (byte)v, G = (byte)(v >> 8), R = (byte)(v >> 16), A = (byte)(v >> 24); uint u = prev[x];
                        (B, G, R) = (f >> 1) switch
                        {
                            0 => (B, G, R), 1 => ((byte)(B + G), G, (byte)(R + G)), 2 => (B, (byte)(G + B), (byte)(R + B + G)), 3 => ((byte)(B + R + G), (byte)(G + R), R), 4 => ((byte)(B + R), (byte)(G + B + R), (byte)(R + B + R + G)), 5 => ((byte)(B + R), (byte)(G + B + R), R), 6 => ((byte)(B + G), G, R), 7 => (B, (byte)(G + B), R),
                            8 => (B, G, (byte)(R + G)), 9 => ((byte)(B + G + R + B), (byte)(G + R + B), (byte)(R + B)), 10 => ((byte)(B + R), (byte)(G + R), R), 11 => (B, (byte)(G + B), (byte)(R + B)), 12 => (B, (byte)(G + R + B), (byte)(R + B)), 13 => ((byte)(B + G), (byte)(G + R + B + G), (byte)(R + B + G)), 14 => ((byte)(B + G + R), (byte)(G + R), (byte)(R + B + G + R)), 15 => (B, (byte)(G + (B << 1)), (byte)(R + (B << 1))),
                            _ => throw new NotSupportedException($"Unknown TLG 6 filter {f}.")
                        };
                        uint o = 0; for (int c = 0; c < 4; c++)
                        {
                            byte l = (byte)(left >> 8 * c), uu = (byte)(u >> 8 * c), cc = (byte)(corner >> 8 * c), add = c switch { 0 => B, 1 => G, 2 => R, _ => A };
                            o |= (uint)(byte)(((f & 1) == 0 ? Median(l, uu, cc) : (byte)(l + uu + 1 >> 1)) + add) << 8 * c;
                        }
                        left = cur[x] = o; corner = u;
                    }
                }
                cur.CopyTo(prev);
            }
        }
        var d = new byte[w * h * 4]; for (int i = 0; i < all.Length; i++) { uint v = all[i]; if (colors == 1) { d[i * 4] = d[i * 4 + 1] = d[i * 4 + 2] = (byte)v; d[i * 4 + 3] = 255; } else { d[i * 4] = (byte)(v >> 16); d[i * 4 + 1] = (byte)(v >> 8); d[i * 4 + 2] = (byte)v; d[i * 4 + 3] = colors == 4 ? (byte)(v >> 24) : (byte)255; } }
        return new(w, h, d);
    }
}
