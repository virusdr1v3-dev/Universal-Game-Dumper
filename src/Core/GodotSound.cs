using System.Text;

namespace GameDumper;

/// Godot keeps imported sound inside its own binary resources (RSRC). This reads just enough of them to give back OGG and WAV.
public static class GodotSound
{
    sealed class Res(byte[] b)
    {
        readonly MemoryStream _s = new(Unpack(b)); string[] _names = []; bool _real64;
        public readonly List<Dictionary<string, object?>> Items = [];

        internal static byte[] Unpack(byte[] b)
        {
            if (!b.Starts("RSCC")) return b;
            // Compressed in blocks: mode, block size, total size, then the size of each block
            var s = new MemoryStream(b) { Position = 4 }; uint mode = s.U32(), block = s.U32(), total = s.U32(); int n = (int)(total / block) + 1;
            var sizes = new uint[n]; for (int i = 0; i < n; i++) sizes[i] = s.U32();
            var o = new MemoryStream(); using var z = new ZstdSharp.Decompressor();
            if (mode != 2) throw new NotSupportedException("Compression type not supported.");
            for (int i = 0; i < n && o.Length < total; i++) o.Write(z.Unwrap(s.Bytes(sizes[i]), (int)block));
            return o.ToArray();
        }
        string Str() => Encoding.UTF8.GetString(_s.Bytes(_s.U32())).TrimEnd('\0');
        string Name() { uint i = _s.U32(); return (i & 0x80000000) != 0 ? Encoding.UTF8.GetString(_s.Bytes(i & 0x7FFFFFFF)).TrimEnd('\0') : i < _names.Length ? _names[i] : "?" + i; }

        public Res Read()
        {
            if (b.Starts("RSRC")) _s.Position = 4; else if (!b.Starts("RSCC")) throw new InvalidDataException("Not a Godot resource.");
            if (_s.U32() != 0) throw new NotSupportedException("Big-endian resource.");
            _real64 = _s.U32() != 0; _s.Position += 12; Str(); _s.I64(); uint flags = _s.U32(); _s.I64();
            if ((flags & 8) != 0) Str(); _s.Position += 44;
            _names = new string[_s.U32()]; for (int i = 0; i < _names.Length; i++) _names[i] = Str();
            uint ext = _s.U32(); for (int i = 0; i < ext; i++) { Str(); Str(); if ((flags & 2) != 0) _s.I64(); }
            uint n = _s.U32(); var at = new long[n]; for (int i = 0; i < n; i++) { Str(); at[i] = _s.I64(); }
            foreach (var a in at) { _s.Position = a; var d = new Dictionary<string, object?> { ["*type"] = Str() }; uint k = _s.U32(); for (int i = 0; i < k; i++) { var name = Name(); d[name] = Value(); } Items.Add(d); }
            return this;
        }
        byte[] Padded(uint n) { var r = _s.Bytes(n); _s.Position += (4 - n % 4) % 4; return r; }
        object? Value()
        {
            uint t = _s.U32();
            switch (t)
            {
                case 1: return null; case 2: return _s.U32() != 0; case 3: return (long)_s.I32(); case 4: if (_real64) return BitConverter.ToDouble(_s.Bytes(8)); return (double)BitConverter.ToSingle(_s.Bytes(4)); case 5 or 44: return Str();
                case 40: return _s.I64(); case 41: return BitConverter.ToDouble(_s.Bytes(8));
                case 24: { uint k = _s.U32(); if (k == 0) return null; if (k == 1) { Str(); Str(); return null; } _s.U32(); return null; }
                case 26: { uint n = _s.U32() & 0x7FFFFFFF; var d = new List<object?>(); for (int i = 0; i < n * 2; i++) d.Add(Value()); return d; }
                case 30: { uint n = _s.U32() & 0x7FFFFFFF; var l = new List<object?>(); for (int i = 0; i < n; i++) l.Add(Value()); return l; }
                case 31: return Padded(_s.U32()); case 32: { uint n = _s.U32(); var r = new long[n]; for (int i = 0; i < n; i++) r[i] = _s.I32(); return r; } case 48: { uint n = _s.U32(); var r = new long[n]; for (int i = 0; i < n; i++) r[i] = _s.I64(); return r; }
                default: throw new NotSupportedException($"Value of type {t} is not supported.");
            }
        }
    }

    public static byte[] Unpack(byte[] b) => Res.Unpack(b);
    public static (string ext, byte[] data) Convert(byte[] b, string ext)
    {
        var r = new Res(b).Read(); var main = r.Items[^1]; long L(string k, long d) => main.TryGetValue(k, out var v) && v is long x ? x : d; bool B(string k) => main.TryGetValue(k, out var v) && v is true;
        if (ext is ".oggvorbisstr")
        {
            var seq = r.Items.First(i => i.ContainsKey("packet_data"));
            return ("ogg", Ogg(((List<object?>)seq["packet_data"]!).Select(p => ((List<object?>)p!).Select(x => (byte[])x!).ToList()).ToList(), (long[])seq["granule_positions"]!));
        }
        var data = (byte[])main["data"]!;
        if (ext is ".oggstr") return ("ogg", data);
        if (ext is ".mp3str") return ("mp3", data);
        int rate = (int)L("mix_rate", 44100), ch = B("stereo") ? 2 : 1;
        switch (L("format", 0))
        {
            case 0: { var u = new byte[data.Length]; for (int i = 0; i < u.Length; i++) u[i] = (byte)(data[i] + 128); return ("wav", Wav(u, rate, ch, 8)); }
            case 1: return ("wav", Wav(data, rate, ch, 16));
            case 2: return ("wav", Wav(Ima(data, ch), rate, ch, 16));
            default: return ("wav", Qoa(data));
        }
    }

    static byte[] Wav(byte[] d, int rate, int ch, int bits)
    {
        var m = new MemoryStream(); using var w = new BinaryWriter(m); w.Write("RIFF"u8); w.Write(36 + d.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)ch); w.Write(rate); w.Write(rate * ch * bits / 8); w.Write((short)(ch * bits / 8)); w.Write((short)bits); w.Write("data"u8); w.Write(d.Length); w.Write(d); w.Flush(); return m.ToArray();
    }

    static readonly int[] StepT = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767];
    static readonly int[] IndexT = [-1, -1, -1, -1, 2, 4, 6, 8];
    static byte[] Ima(byte[] d, int ch)
    {
        var o = new byte[d.Length * 4]; var pred = new int[ch]; var idx = new int[ch]; int n = 0;
        // Mono: low half of each byte first. Stereo: one byte of left, one of right.
        for (int i = 0; i + ch <= d.Length; i += ch) for (int half = 0; half < 2; half++) for (int c = 0; c < ch; c++)
        {
            int nib = half == 0 ? d[i + c] & 15 : d[i + c] >> 4, step = StepT[idx[c]], diff = step >> 3; if ((nib & 1) != 0) diff += step >> 2; if ((nib & 2) != 0) diff += step >> 1; if ((nib & 4) != 0) diff += step;
            pred[c] = Math.Clamp(pred[c] + ((nib & 8) != 0 ? -diff : diff), -32768, 32767); idx[c] = Math.Clamp(idx[c] + IndexT[nib & 7], 0, 88); BitConverter.TryWriteBytes(o.AsSpan(n), (short)pred[c]); n += 2;
        }
        return o;
    }

    static readonly double[] Deq = [0.75, -0.75, 2.5, -2.5, 4.5, -4.5, 7, -7];
    static byte[] Qoa(byte[] d)
    {
        ulong U64(int p) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(p)); if (!d.Starts("qoaf")) throw new NotSupportedException("Sound format not supported.");
        int p = 8, rate = 0, ch = 1; var o = new MemoryStream();
        while (p + 8 <= d.Length)
        {
            ulong h = U64(p); p += 8; ch = (int)(h >> 56); rate = (int)(h >> 32 & 0xFFFFFF); int n = (int)(h >> 16 & 0xFFFF); if (ch == 0 || n == 0) break;
            var hist = new int[ch, 4]; var w = new int[ch, 4]; for (int c = 0; c < ch; c++) { ulong a = U64(p), b = U64(p + 8); p += 16; for (int i = 0; i < 4; i++) { hist[c, i] = (short)(a >> 48 - i * 16); w[c, i] = (short)(b >> 48 - i * 16); } }
            var pcm = new short[n * ch];
            for (int s = 0; s < n; s += 20) for (int c = 0; c < ch; c++)
            {
                if (p + 8 > d.Length) break; ulong sl = U64(p); p += 8; int sf = (int)(sl >> 60); double scale = Math.Round(Math.Pow(sf + 1, 2.75)); sl <<= 4;
                for (int k = s; k < Math.Min(s + 20, n); k++, sl <<= 3)
                {
                    int pr = 0; for (int i = 0; i < 4; i++) pr += hist[c, i] * w[c, i]; pr >>= 13; double q = Deq[(int)(sl >> 61)] * scale; int r = (int)(q < 0 ? Math.Ceiling(q - 0.5) : Math.Floor(q + 0.5)), v = Math.Clamp(pr + r, -32768, 32767);
                    pcm[k * ch + c] = (short)v; int dl = r >> 4; for (int i = 0; i < 4; i++) w[c, i] += hist[c, i] < 0 ? -dl : dl; for (int i = 0; i < 3; i++) hist[c, i] = hist[c, i + 1]; hist[c, 3] = v;
                }
            }
            o.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan()));
        }
        return Wav(o.ToArray(), rate, ch, 16);
    }

    static readonly uint[] Crc = Enumerable.Range(0, 256).Select(i => { uint r = (uint)i << 24; for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? r << 1 ^ 0x04C11DB7 : r << 1; return r; }).ToArray();
    /// Godot drops Ogg's page wrapping and keeps the packets; this wraps them again.
    static byte[] Ogg(List<List<byte[]>> pages, long[] granules)
    {
        var o = new MemoryStream(); int seq = 0;
        for (int i = 0; i < pages.Count; i++)
        {
            var lace = new List<byte>(); var body = new MemoryStream();
            foreach (var pk in pages[i]) { int l = pk.Length; while (l >= 255) { lace.Add(255); l -= 255; } lace.Add((byte)l); body.Write(pk); }
            var bb = body.ToArray(); int at = 0, li = 0; bool cont = false;
            do
            {
                int n = Math.Min(255, lace.Count - li); var seg = lace.GetRange(li, n); int len = seg.Sum(x => x); bool end = li + n >= lace.Count;
                var pg = new byte[27 + n + len]; "OggS"u8.CopyTo(pg); pg[5] = (byte)((cont ? 1 : 0) | (seq == 0 ? 2 : 0) | (i == pages.Count - 1 && end ? 4 : 0)); BitConverter.TryWriteBytes(pg.AsSpan(6), end && i < granules.Length ? granules[i] : -1L); BitConverter.TryWriteBytes(pg.AsSpan(14), 1); BitConverter.TryWriteBytes(pg.AsSpan(18), seq++); pg[26] = (byte)n;
                seg.CopyTo(pg, 27); Array.Copy(bb, at, pg, 27 + n, len); uint c = 0; foreach (var x in pg) c = c << 8 ^ Crc[(c >> 24 ^ x) & 255]; BitConverter.TryWriteBytes(pg.AsSpan(22), c); o.Write(pg); at += len; li += n; cont = seg[^1] == 255;
            } while (li < lace.Count);
        }
        return o.ToArray();
    }
}
