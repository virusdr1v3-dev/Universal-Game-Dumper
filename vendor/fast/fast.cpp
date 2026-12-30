// The slow inner loops of Game Dumper as machine code: texture blocks to pixels, pixels to PNG, LZMA.
// Every function checks the sizes it is given and answers 0 when it can't do something; the C# code then does it itself.
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <charconv>
#include <emmintrin.h>
#include "libdeflate/libdeflate.h"
#define BCDEC_STATIC
#define BCDEC_IMPLEMENTATION
#include "bcdec/bcdec.h"
#include "texture2ddecoder/etc.h"
extern "C" {
#include "lzma/LzmaDec.h"
}
#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif
typedef uint8_t u8; typedef uint32_t u32; typedef uint64_t u64; typedef int64_t i64;

template <class T> static inline T rd(const u8 *p) { T v; memcpy(&v, p, sizeof v); return v; }
static inline u32 bgra(u32 r, u32 g, u32 b, u32 a) { return b | g << 8 | r << 16 | a << 24; }

// ---- texture blocks -------------------------------------------------------------------------

static inline void colors(const u8 *s, u32 a, u32 *c)
{
    u32 q0 = rd<uint16_t>(s), q1 = rd<uint16_t>(s + 2);
    u32 r0 = (q0 >> 8 & 0xf8) | q0 >> 13, g0 = (q0 >> 3 & 0xfc) | (q0 >> 9 & 3), b0 = (q0 << 3 & 0xf8) | (q0 >> 2 & 7);
    u32 r1 = (q1 >> 8 & 0xf8) | q1 >> 13, g1 = (q1 >> 3 & 0xfc) | (q1 >> 9 & 3), b1 = (q1 << 3 & 0xf8) | (q1 >> 2 & 7);
    c[0] = bgra(r0, g0, b0, a); c[1] = bgra(r1, g1, b1, a);
    if (q0 > q1) { c[2] = bgra((r0 * 2 + r1) / 3, (g0 * 2 + g1) / 3, (b0 * 2 + b1) / 3, a); c[3] = bgra((r0 + r1 * 2) / 3, (g0 + g1 * 2) / 3, (b0 + b1 * 2) / 3, a); }
    else { c[2] = bgra((r0 + r1) / 2, (g0 + g1) / 2, (b0 + b1) / 2, a); c[3] = bgra(0, 0, 0, a); }
}
static inline void dxt1(const u8 *s, u32 *o) { u32 c[4]; colors(s, 255, c); u32 d = rd<u32>(s + 4); for (int i = 0; i < 16; i++, d >>= 2) o[i] = c[d & 3]; }
static inline void dxt5(const u8 *s, u32 *o)
{
    u32 c[4], a[8]; colors(s + 8, 0, c); u32 x = s[0], y = s[1]; a[0] = x; a[1] = y;
    if (x > y) for (u32 i = 1; i < 7; i++) a[i + 1] = (x * (7 - i) + y * i) / 7;
    else { for (u32 i = 1; i < 5; i++) a[i + 1] = (x * (5 - i) + y * i) / 5; a[6] = 0; a[7] = 255; }
    for (int i = 0; i < 8; i++) a[i] <<= 24;
    u64 e = rd<u64>(s) >> 16; u32 d = rd<u32>(s + 12); for (int i = 0; i < 16; i++, d >>= 2, e >>= 3) o[i] = c[d & 3] | a[e & 7];
}
static inline void swap16(u32 *o) { for (int i = 0; i < 16; i++) { u32 v = o[i]; o[i] = (v & 0xff00ff00u) | (v >> 16 & 0xff) | (v & 0xff) << 16; } }
static inline void bc7(const u8 *s, u32 *o) { bcdec_bc7(s, o, 16); swap16(o); }
// These two are rounded a little differently from DXT5's alpha, as the C# decoder does it, so that both give the same pixels.
static inline void ramp(const u8 *s, u8 *o)
{
    u32 a[8], x = s[0], y = s[1]; a[0] = x; a[1] = y;
    if (x > y) for (u32 i = 1; i < 7; i++) a[i + 1] = (x * (7 - i) + y * i + 1) / 7;
    else { for (u32 i = 1; i < 5; i++) a[i + 1] = (x * (5 - i) + y * i + 1) / 5; a[6] = 0; a[7] = 255; }
    u64 e = rd<u64>(s) >> 16; for (int i = 0; i < 16; i++, e >>= 3) o[i] = (u8)a[e & 7];
}
static inline void bc4(const u8 *s, u32 *o) { u8 r[16]; ramp(s, r); for (int i = 0; i < 16; i++) o[i] = bgra(r[i], 0, 0, 255); }
static inline void bc5(const u8 *s, u32 *o) { u8 r[16], g[16]; ramp(s, r); ramp(s + 8, g); for (int i = 0; i < 16; i++) o[i] = bgra(r[i], g[i], 0, 255); }

template <void F(const u8 *, u32 *), int Size> static int blocks(const u8 *s, i64 len, int w, int h, u32 *d)
{
    int bw = (w + 3) / 4, bh = (h + 3) / 4; if (len < (i64)bw * bh * Size) return 0; u32 t[16];
    for (int y = 0; y < bh; y++)
    {
        int rows = h - y * 4 < 4 ? h - y * 4 : 4; u32 *line = d + (i64)y * 4 * w;
        for (int x = 0; x < bw; x++, s += Size)
        {
            F(s, t); int n = w - x * 4;
            if (n >= 4) for (int k = 0; k < rows; k++) memcpy(line + (i64)k * w + x * 4, t + k * 4, 16);
            else for (int k = 0; k < rows; k++) memcpy(line + (i64)k * w + x * 4, t + k * 4, n * 4);
        }
    }
    return 1;
}

/// Unity's number for the format; dst is blue, green, red, alpha. 1 = done, 0 = not done here.
API int gd_decode(int format, const u8 *s, i64 len, int w, int h, u8 *dst, i64 room)
{
    if (!s || !dst || w <= 0 || h <= 0 || w > 1 << 15 || h > 1 << 15 || room < (i64)w * h * 4) return 0; u32 *d = (u32 *)dst; i64 n = (i64)w * h, b = (i64)((w + 3) / 4) * ((h + 3) / 4);
    switch (format)
    {
    case 3: if (len < n * 3) return 0; for (i64 i = 0; i < n; i++, s += 3) d[i] = bgra(s[0], s[1], s[2], 255); return 1;
    case 4: if (len < n * 4) return 0; for (i64 i = 0; i < n; i++) { u32 v = rd<u32>(s + i * 4); d[i] = (v & 0xff00ff00u) | (v >> 16 & 0xff) | (v & 0xff) << 16; } return 1;
    case 5: if (len < n * 4) return 0; for (i64 i = 0; i < n; i++) d[i] = __builtin_bswap32(rd<u32>(s + i * 4)); return 1;
    case 10: return blocks<dxt1, 8>(s, len, w, h, d);
    case 12: return blocks<dxt5, 16>(s, len, w, h, d);
    case 25: return blocks<bc7, 16>(s, len, w, h, d);
    case 26: return blocks<bc4, 8>(s, len, w, h, d);
    case 27: return blocks<bc5, 16>(s, len, w, h, d);
    case 34: return len < b * 8 ? 0 : decode_etc1(s, w, h, d);
    case 45: return len < b * 8 ? 0 : decode_etc2(s, w, h, d);
    case 47: return len < b * 16 ? 0 : decode_etc2a8(s, w, h, d);
    }
    return 0;
}

// ---- PNG ------------------------------------------------------------------------------------

static inline void be32(u8 *p, u32 v) { v = __builtin_bswap32(v); memcpy(p, &v, 4); }
static u8 *chunk(u8 *p, const char *type, i64 n) { be32(p, (u32)n); memcpy(p + 4, type, 4); be32(p + 8 + n, libdeflate_crc32(0, p + 4, n + 4)); return p + 12 + n; }

/// What a thread needs again and again: the compressor, and room for the filtered picture. Large pictures get room of their own, so that no thread sits on it.
struct Packer
{
    libdeflate_compressor *c = nullptr; u8 *keep = nullptr; static const i64 Keep = 18 << 20;
    ~Packer() { if (c) libdeflate_free_compressor(c); free(keep); }
    u8 *take(i64 n) { if (n > Keep) return (u8 *)malloc(n); if (!keep) keep = (u8 *)malloc(Keep); return keep; }
    void give(u8 *p) { if (p != keep) free(p); }
};
static thread_local Packer packer;

static inline void swapline(u32 *c, int w)
{
    const __m128i ga = _mm_set1_epi32((int)0xff00ff00), lo = _mm_set1_epi32(0xff); int i = 0;
    for (; i + 4 <= w; i += 4) { __m128i v = _mm_loadu_si128((__m128i *)(c + i)); _mm_storeu_si128((__m128i *)(c + i), _mm_or_si128(_mm_and_si128(v, ga), _mm_or_si128(_mm_and_si128(_mm_srli_epi32(v, 16), lo), _mm_slli_epi32(_mm_and_si128(v, lo), 16)))); }
    for (; i < w; i++) { u32 v = c[i]; c[i] = (v & 0xff00ff00u) | (v >> 16 & 0xff) | (v & 0xff) << 16; }
}

/// A PNG file, line by line: write a line to line(), then call next().
struct Writer
{
    int w, h; i64 st, raw; u8 *mem = nullptr, *f, *cur, *up;
    bool start(int w_, int h_)
    {
        w = w_; h = h_; st = (i64)w * 4; raw = (st + 1) * h; if (!packer.c && !(packer.c = libdeflate_alloc_compressor(1))) return false;
        // The filtered picture, two lines, and 16 bytes in front of each line so that the pixel to the left can always be read.
        i64 pad = (st + 63) & ~15LL; mem = packer.take(raw + 32 + pad * 2); if (!mem) return false; f = mem; u8 *lines = (u8 *)(((uintptr_t)mem + raw + 15) & ~(uintptr_t)15);
        memset(lines, 0, pad * 2); cur = lines + 16; up = cur + pad; return true;
    }
    u32 *line() { return (u32 *)cur; }
    void next()
    {
        // Each line is stored as the difference to the left or to the line above, whichever is smaller.
        i64 k = 0; u64 l = 0, u = 0; __m128i ls = _mm_setzero_si128(), us = ls; const __m128i zero = ls;
        for (; k + 16 <= st; k += 16)
        {
            __m128i v = _mm_loadu_si128((__m128i *)(cur + k)), dl = _mm_sub_epi8(v, _mm_loadu_si128((__m128i *)(cur + k - 4))), du = _mm_sub_epi8(v, _mm_loadu_si128((__m128i *)(up + k)));
            ls = _mm_add_epi64(ls, _mm_sad_epu8(_mm_min_epu8(dl, _mm_sub_epi8(zero, dl)), zero)); us = _mm_add_epi64(us, _mm_sad_epu8(_mm_min_epu8(du, _mm_sub_epi8(zero, du)), zero));
        }
        u64 q[2]; _mm_storeu_si128((__m128i *)q, ls); l = q[0] + q[1]; _mm_storeu_si128((__m128i *)q, us); u = q[0] + q[1];
        for (; k < st; k++) { l += abs((int8_t)(cur[k] - cur[k - 4])); u += abs((int8_t)(cur[k] - up[k])); }
        const u8 *from = u < l ? up : cur - 4; *f++ = u < l ? 2 : 1; k = 0;
        for (; k + 16 <= st; k += 16) _mm_storeu_si128((__m128i *)(f + k), _mm_sub_epi8(_mm_loadu_si128((__m128i *)(cur + k)), _mm_loadu_si128((__m128i *)(from + k))));
        for (; k < st; k++) f[k] = (u8)(cur[k] - from[k]);
        f += st; u8 *t = cur; cur = up; up = t;
    }
    i64 finish(u8 *out, i64 room)
    {
        static const u8 head[] = {0x89, 'P', 'N', 'G', 13, 10, 26, 10}; memcpy(out, head, 8); u8 *p = out + 8;
        be32(p + 8, w); be32(p + 12, h); p[16] = 8; p[17] = 6; p[18] = p[19] = p[20] = 0; p = chunk(p, "IHDR", 13);
        size_t n = libdeflate_zlib_compress(packer.c, mem, raw, p + 8, room - (p - out) - 32); packer.give(mem); if (!n || n > 0x7fffffff) return 0;
        p = chunk(p, "IDAT", n); p = chunk(p, "IEND", 0); return p - out;
    }
};

/// How much room a PNG file of this size can need.
API i64 gd_png_room(int w, int h) { i64 raw = ((i64)w * 4 + 1) * h; return raw + raw / 1000 + ((raw / 5000) + 1) * 5 + 256; }

/// A whole PNG file from a part of a picture (four bytes per pixel, "line" pixels from one row to the next). x, y, sw and sh say which part.
/// turn: 0 = as it is, 1 = mirrored left to right, 2 = mirrored top to bottom, 3 = both, 4 = a quarter turn. flip: the last row comes first in the file.
/// Returns the size of the file, 0 if it can't be made.
API i64 gd_png(const u8 *px, i64 len, int line, int x, int y, int sw, int sh, int turn, int bgr, int flip, u8 *out, i64 room)
{
    if (!px || !out || x < 0 || y < 0 || sw <= 0 || sh <= 0 || line < x + sw || turn < 0 || turn > 4 || len < ((i64)line * (y + sh - 1) + x + sw) * 4) return 0;
    int w = turn == 4 ? sh : sw, h = turn == 4 ? sw : sh; if (room < gd_png_room(w, h)) return 0; Writer o; if (!o.start(w, h)) return 0;
    const u32 *src = (const u32 *)px + (i64)y * line + x;
    for (int j0 = 0; j0 < h; j0++)
    {
        int j = flip ? h - 1 - j0 : j0; u32 *c = o.line();
        switch (turn)
        {
        case 0: memcpy(c, src + (i64)j * line, o.st); break;
        case 1: for (int i = 0; i < w; i++) c[i] = src[(i64)j * line + sw - 1 - i]; break;
        case 2: memcpy(c, src + (i64)(sh - 1 - j) * line, o.st); break;
        case 3: for (int i = 0; i < w; i++) c[i] = src[(i64)(sh - 1 - j) * line + sw - 1 - i]; break;
        case 4: for (int i = 0; i < w; i++) c[i] = src[(i64)i * line + sw - 1 - j]; break;
        }
        if (bgr) swapline(c, w); o.next();
    }
    return o.finish(out, room);
}

/// A texture straight to a PNG file, last row first as Unity has it, four rows at a time, so the whole picture is never in memory. 0 = not done here.
API i64 gd_texture(int format, const u8 *s, i64 len, int w, int h, u8 *out, i64 room)
{
    if (!s || !out || w <= 0 || h <= 0 || w > 1 << 15 || h > 1 << 15 || room < gd_png_room(w, h)) return 0;
    int rows, size; switch (format) { case 3: rows = 1; size = w * 3; break; case 4: case 5: rows = 1; size = w * 4; break; case 10: case 26: case 34: case 45: rows = 4; size = (w + 3) / 4 * 8; break; case 12: case 25: case 27: case 47: rows = 4; size = (w + 3) / 4 * 16; break; default: return 0; }
    int bands = (h + rows - 1) / rows; if (len < (i64)bands * size) return 0; u32 *t = (u32 *)malloc((i64)w * 4 * rows); if (!t) return 0; Writer o; if (!o.start(w, h)) { free(t); return 0; }
    for (int b = bands - 1; b >= 0; b--)
    {
        int n = h - b * rows < rows ? h - b * rows : rows; gd_decode(format, s + (i64)b * size, size, w, n, (u8 *)t, (i64)w * n * 4);
        for (int k = n - 1; k >= 0; k--) { memcpy(o.line(), t + (i64)k * w, o.st); swapline(o.line(), w); o.next(); }
    }
    free(t); return o.finish(out, room);
}

// ---- models ---------------------------------------------------------------------------------

/// A number the way .NET writes a float with the format "0.######" (or fewer places): seven significant digits first, then the places, no zeros at the end.
static char *number(char *p, float v, int places)
{
    static const double up[] = {1, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12}; static const u64 ten[] = {1, 10, 100, 1000, 10000, 100000, 1000000, 10000000, 100000000, 1000000000};
    double a = fabs((double)v); u64 m; int k; // the value is m / 10^k
    if (a >= 1e-6 && a < 1e7)
    {
        int e = a >= 1 ? a >= 1e3 ? a >= 1e5 ? a >= 1e6 ? 6 : 5 : a >= 1e4 ? 4 : 3 : a >= 1e1 ? a >= 1e2 ? 2 : 1 : 0 : a >= 1e-3 ? a >= 1e-1 ? -1 : a >= 1e-2 ? -2 : -3 : a >= 1e-4 ? -4 : a >= 1e-5 ? -5 : -6;
        // A float has 24 bits and 10^12 has 28 that count, so the product is exact and only this rounds.
        k = 6 - e; m = (u64)llrint(a * up[k]);
    }
    else if (a == 0) { if (signbit(v)) *p++ = '-'; *p++ = '0'; return p; }
    else if (!(a <= 3.5e38)) return nullptr;
    else
    {
        char t[32]; auto r = std::to_chars(t, t + sizeof t, (float)a, std::chars_format::scientific, 6); // d.dddddde+dd
        m = t[0] - '0'; for (int i = 2; i < 8; i++) m = m * 10 + (t[i] - '0'); int e = 0; for (char *q = t + 10; q < r.ptr; q++) e = e * 10 + (*q - '0'); if (t[9] == '-') e = -e; k = 6 - e;
    }
    if (k > places) { int d = k - places; if (d > 8) m = 0; else m = (m + ten[d] / 2) / ten[d]; k = places; } // the digits that are left out were rounded once already, and .NET does the same
    if (m == 0) { if (v < 0) *p++ = '-'; *p++ = '0'; return p; }
    if (v < 0) *p++ = '-'; int zeros = 0; if (k < 0) { zeros = -k; k = 0; }
    u64 w = m / ten[k], f = m % ten[k]; p = std::to_chars(p, p + 20, w).ptr; while (zeros-- > 0) *p++ = '0';
    if (f) { *p++ = '.'; char *q = p + k; for (char *c = q; c > p;) { *--c = (char)('0' + f % 10); f /= 10; } while (q[-1] == '0') q--; p = q; }
    return p;
}
/// Lines such as "v 1 2.5 -3". Returns how many bytes were written, 0 if there isn't room or a value isn't a number.
API i64 gd_lines(const float *v, i64 count, int each, int places, const char *name, u8 *out, i64 room)
{
    int n = (int)strlen(name); if (!v || !out || count < 0 || each < 1 || places < 1 || places > 6 || room < count * (n + 1 + each * 48)) return 0; char *p = (char *)out;
    for (i64 i = 0; i < count; i++) { memcpy(p, name, n); p += n; for (int k = 0; k < each; k++) { *p++ = ' '; if (!(p = number(p, *v++, places))) return 0; } *p++ = '\n'; }
    return p - (char *)out;
}
/// Lines such as "f 1/1/1 2/2/2 3/3/3". kind: 0 = only the corner, 1 = with texture, 2 = with normal, 3 = both.
API i64 gd_faces(const int32_t *v, i64 count, int each, int kind, u8 *out, i64 room)
{
    if (!v || !out || count < 0 || each < 1 || kind < 0 || kind > 3 || room < count * (2 + each * 40)) return 0; char *p = (char *)out;
    for (i64 i = 0; i < count; i++)
    {
        *p++ = 'f';
        for (int k = 0; k < each; k++)
        {
            char t[12]; int n = (int)(std::to_chars(t, t + 12, *v++).ptr - t); *p++ = ' '; memcpy(p, t, n); p += n;
            if (kind & 1) { *p++ = '/'; memcpy(p, t, n); p += n; } if (kind & 2) { *p++ = '/'; if (!(kind & 1)) *p++ = '/'; memcpy(p, t, n); p += n; }
        }
        *p++ = '\n';
    }
    return p - (char *)out;
}

// ---- LZMA -----------------------------------------------------------------------------------

static void *take(ISzAllocPtr, size_t n) { return malloc(n); }
static void give(ISzAllocPtr, void *p) { free(p); }
/// One LZMA block as Unity stores it: five bytes of settings, then the data. The size is known from outside. 1 = done.
API int gd_lzma(const u8 *s, i64 len, u8 *d, i64 size)
{
    if (!s || !d || len < 6 || size < 0) return 0; ISzAlloc al = {take, give}; SizeT n = size, m = len - 5; ELzmaStatus st;
    SRes r = LzmaDecode(d, &n, s + 5, &m, s, 5, LZMA_FINISH_ANY, &st, &al); return r == SZ_OK && (i64)n == size;
}
API int gd_version() { return 3; }
