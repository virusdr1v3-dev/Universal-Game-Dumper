using System.Text;
using System.Text.RegularExpressions;

namespace GameDumper;

/// Doom's own archives (WAD): pictures with the game's palette, wall textures put together, sound, music as MIDI, and every map as a small WAD.
public static class Doom
{
    sealed record Lump(int I, string Name, long At, int Size);
    static readonly HashSet<string> MapParts = ["THINGS", "LINEDEFS", "SIDEDEFS", "VERTEXES", "SEGS", "SSECTORS", "NODES", "SECTORS", "REJECT", "BLOCKMAP", "BEHAVIOR", "SCRIPTS", "TEXTMAP", "ZNODES", "DIALOGUE", "ENDMAP", "LEAFS", "LIGHTS", "MACROS"];
    public static bool Is(string f) => Bin.Head(f, 4) is var h && (h.Starts("IWAD") || h.Starts("PWAD"));

    public static void Run(Job job, Game g)
    {
        // An add-on has no palette of its own; it uses the main game's.
        byte[]? pal = null; var wads = g.Archives.Where(Is).OrderBy(a => Bin.Head(a, 1) is [(byte)'I'] ? 0 : 1).ToList();
        foreach (var a in wads) { using var s = Bin.Open(a); if (List(s).FirstOrDefault(l => l.Name == "PLAYPAL" && l.Size >= 768) is { } p) { s.Position = p.At; pal = s.Bytes(768); break; } }
        foreach (var a in wads) try { One(job, a, wads.Count > 1 ? Path.GetFileNameWithoutExtension(a) + "/" : "", pal); } catch (Exception e) { job.Failed("archive", Path.GetFileName(a), e); }
    }

    static List<Lump> List(Stream s)
    {
        s.Position = 4; int n = s.I32(), at = s.I32(); s.Position = at; var l = new List<Lump>(); for (int i = 0; i < n; i++) { long o = s.U32(); int z = s.I32(); l.Add(new(i, Encoding.ASCII.GetString(s.Bytes(8)).Split('\0')[0].ToUpperInvariant(), o, z)); } return l;
    }

    static void One(Job job, string path, string to, byte[]? pal)
    {
        using var s = Bin.Open(path); var all = List(s); job.Step($"Content of {Path.GetFileName(path)}"); byte[] Get(Lump l) { s.Position = l.At; return s.Bytes(l.Size); } var used = new HashSet<int>(); string? zone = null; var patches = new Dictionary<string, Pic>(); bool noPal = false;
        for (int i = 0; i < all.Count; i++)
        {
            var l = all[i]; job.Progress(i + 1, all.Count); if (used.Contains(i)) continue;
            try
            {
                if (l.Name.EndsWith("_START")) { var z = l.Name[..^6].TrimEnd('1', '2', '3'); zone = z switch { "F" or "FF" => "Flats", "S" or "SS" => "Sprites", "P" or "PP" => "Patches", "TX" => "Textures", _ => zone }; continue; }
                if (l.Name.EndsWith("_END")) { if (!Regex.IsMatch(l.Name, @"\d_END$")) zone = null; continue; }
                // A map is a name, followed by its parts.
                if (i + 1 < all.Count && all[i + 1].Name is "THINGS" or "TEXTMAP" && !MapParts.Contains(l.Name))
                {
                    int e = i + 1; while (e < all.Count && MapParts.Contains(all[e].Name)) { used.Add(e); if (all[e++].Name == "ENDMAP") break; } if (!job.Wants(Want.Data)) continue;
                    using var m = new MemoryStream(); m.Write("PWAD"u8); m.Write(BitConverter.GetBytes(e - i)); m.Write(new byte[4]); var dir = new List<(int o, int z, string n)>(); for (int k = i; k < e; k++) { dir.Add(((int)m.Position, all[k].Size, all[k].Name)); m.Write(Get(all[k])); } int at = (int)m.Position; foreach (var (o, z, nm) in dir) { m.Write(BitConverter.GetBytes(o)); m.Write(BitConverter.GetBytes(z)); var nb = new byte[8]; Encoding.ASCII.GetBytes(nm.AsSpan(0, Math.Min(8, nm.Length)), nb); m.Write(nb); } m.Position = 8; m.Write(BitConverter.GetBytes(at));
                    job.Write($"Data/{to}Maps/{l.Name}.wad", m.ToArray(), "maps"); continue;
                }
                if (l.Size == 0) continue; var b = Get(l);
                if (b.Starts("MUS\x1a")) { if (job.Wants(Want.Audio)) job.Write($"Audio/{to}Music/{l.Name}.mid", Midi(b), "sounds"); continue; }
                if (b.Starts("MThd") || b.Starts("OggS") || b.Starts("ID3") || b.Starts("fLaC") || b.Starts("RIFF") || b.Starts("IMPM")) { if (job.Wants(Want.Audio)) job.Write($"Audio/{to}{(l.Name.StartsWith("D_") ? "Music/" : "")}{l.Name}{(b.Starts("MThd") ? ".mid" : b.Starts("OggS") ? ".ogg" : b.Starts("ID3") ? ".mp3" : b.Starts("fLaC") ? ".flac" : b.Starts("RIFF") ? ".wav" : ".it")}", b, "sounds"); continue; }
                if (l.Name.StartsWith("DS") && b.Length > 8 && BitConverter.ToUInt16(b) == 3) { if (job.Wants(Want.Audio)) job.Write($"Audio/{to}{l.Name[2..]}.wav", Wave(b), "sounds"); continue; }
                if (l.Name.StartsWith("DP") && b.Length > 4 && BitConverter.ToUInt16(b) == 0) continue; // the PC speaker's version of the same sound
                bool png = b.Length > 8 && b[0] == 0x89 && b[1] == 'P'; if (png || b.Starts("\xFF\xD8\xFF")) { if (job.Wants(Want.Images)) { job.Write($"Images/{to}{(zone ?? "Graphics")}/{l.Name}{(png ? ".png" : ".jpg")}", b, "images"); try { patches.TryAdd(l.Name, Textures.Plain(b)); } catch { } } continue; }
                if (zone == "Flats" && b.Length >= 4096) { if (pal == null) { noPal = true; continue; } if (job.Wants(Want.Images)) { Textures.Indexed(b, 64, b.Length is 4096 or 4160 ? 64 : b.Length / 64, pal, false).Save(job.PathFor($"Images/{to}Flats/{l.Name}.png")); job.Count("images"); } continue; }
                if (l.Name is "PLAYPAL" or "COLORMAP" or "PNAMES" or "TEXTURE1" or "TEXTURE2" or "GENMIDI" or "DMXGUS" or "DMXGUSC") continue;
                if (Patch(b, pal ?? new byte[768]) is { } pic) { if (pal == null) { noPal = true; continue; } if (job.Wants(Want.Images)) { pic.Save(job.PathFor($"Images/{to}{(zone ?? "Graphics")}/{l.Name}.png")); job.Count("images"); patches.TryAdd(l.Name, pic); } continue; }
                if (job.Wants(Want.Data)) { bool text = !b.AsSpan(0, Math.Min(b.Length, 512)).ContainsAnyInRange((byte)0, (byte)8); job.Write($"Data/{to}{l.Name}{(text ? ".txt" : ".lmp")}", b, "data files"); }
            }
            catch (Exception e) { job.Failed("lump", $"{Path.GetFileName(path)}: {l.Name}", e); }
        }
        if (noPal) job.Note($"{Path.GetFileName(path)} has no palette of its own, so its pictures couldn't be coloured. Put the main game's .wad in the same folder.");
        if (job.Wants(Want.Images) && pal != null) Walls(job, all, Get, patches, to);
    }

    /// A picture made of columns; the holes between them are see-through.
    static Pic? Patch(byte[] b, byte[] pal)
    {
        if (b.Length < 12) return null; int w = BitConverter.ToUInt16(b, 0), h = BitConverter.ToUInt16(b, 2); if (w is 0 or > 4096 || h is 0 or > 4096 || 8 + w * 4 > b.Length) return null; if (Math.Abs(BitConverter.ToInt16(b, 4)) > 4096 || Math.Abs(BitConverter.ToInt16(b, 6)) > 4096) return null;
        var o = new byte[w * h * 4];
        for (int x = 0; x < w; x++)
        {
            long p = BitConverter.ToUInt32(b, 8 + x * 4); if (p < 8 + w * 4 || p >= b.Length) return null; int top = -1;
            while (true)
            {
                if (p >= b.Length) return null; int d = b[p++]; if (d == 255) break; top = d <= top ? top + d : d; if (p >= b.Length) return null; int n = b[p]; p += 2; if (p + n > b.Length) return null;
                for (int k = 0; k < n; k++) { int y = top + k; if (y >= h) break; int q = (y * w + x) * 4, c = b[p + k] * 3; o[q] = pal[c]; o[q + 1] = pal[c + 1]; o[q + 2] = pal[c + 2]; o[q + 3] = 255; } p += n + 1;
            }
        }
        return new(w, h, o);
    }

    /// Wall textures are lists of patches laid over each other.
    static void Walls(Job job, List<Lump> all, Func<Lump, byte[]> get, Dictionary<string, Pic> patches, string to)
    {
        var pn = all.LastOrDefault(l => l.Name == "PNAMES"); if (pn == null) return; var nb = get(pn); var names = Enumerable.Range(0, BitConverter.ToInt32(nb)).Select(i => Encoding.ASCII.GetString(nb, 4 + i * 8, 8).Split('\0')[0].ToUpperInvariant()).ToList();
        foreach (var l in all.Where(l => l.Name is "TEXTURE1" or "TEXTURE2"))
        {
            var b = get(l); int n = BitConverter.ToInt32(b); job.Step("Wall textures");
            for (int i = 0; i < n; i++)
            {
                string name = "?"; job.Progress(i + 1, n);
                try
                {
                    int p = BitConverter.ToInt32(b, 4 + i * 4); name = Encoding.ASCII.GetString(b, p, 8).Split('\0')[0]; int w = BitConverter.ToUInt16(b, p + 12), h = BitConverter.ToUInt16(b, p + 14), c = BitConverter.ToUInt16(b, p + 20); var o = new byte[w * h * 4]; string? missing = null;
                    for (int k = 0; k < c; k++)
                    {
                        int q = p + 22 + k * 10, ox = BitConverter.ToInt16(b, q), oy = BitConverter.ToInt16(b, q + 2); var pt = names[BitConverter.ToUInt16(b, q + 4)]; if (!patches.TryGetValue(pt, out var pic)) { missing = pt; continue; }
                        for (int y = Math.Max(0, -oy); y < pic.H && y + oy < h; y++) for (int x = Math.Max(0, -ox); x < pic.W && x + ox < w; x++) { int f = (y * pic.W + x) * 4; if (pic.Px[f + 3] == 0) continue; Buffer.BlockCopy(pic.Px, f, o, ((y + oy) * w + x + ox) * 4, 4); }
                    }
                    if (missing != null) { job.Failed("wall texture", $"{name}: its patch {missing} isn't in this file"); continue; } new Pic(w, h, o).Save(job.PathFor($"Images/{to}Textures/{name}.png")); job.Count("images");
                }
                catch (Exception e) { job.Failed("wall texture", name, e); }
            }
        }
    }

    static byte[] Wave(byte[] b)
    {
        int rate = BitConverter.ToUInt16(b, 2), n = Math.Min(BitConverter.ToInt32(b, 4), b.Length - 8); int at = 8; if (n > 32) { at += 16; n -= 32; } using var m = new MemoryStream(); using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + n + (n & 1)); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate); w.Write((short)1); w.Write((short)8); w.Write("data"u8); w.Write(n); w.Write(b, at, n); if ((n & 1) != 0) w.Write((byte)0); return m.ToArray();
    }

    static byte[] Midi(byte[] b)
    {
        int len = BitConverter.ToUInt16(b, 4), p = BitConverter.ToUInt16(b, 6), end = Math.Min(b.Length, p + len); using var t = new MemoryStream(); uint wait = 0; var vol = new byte[16]; Array.Fill(vol, (byte)100); byte[] ctl = [0, 0, 1, 7, 10, 11, 91, 93, 64, 67, 120, 123, 126, 127, 121];
        void Delay() { uint v = wait; wait = 0; var s = new Stack<byte>(); s.Push((byte)(v & 127)); while ((v >>= 7) > 0) s.Push((byte)(v & 127 | 128)); while (s.Count > 0) t.WriteByte(s.Pop()); } void Put(params byte[] x) { Delay(); t.Write(x); }
        while (p < end)
        {
            int e = b[p++]; int c = e & 15; byte ch = (byte)(c == 15 ? 9 : c >= 9 ? c + 1 : c); int kind = e >> 4 & 7; if (kind == 6) break;
            switch (kind)
            {
                case 0: Put((byte)(0x80 | ch), (byte)(b[p++] & 127), 0); break; case 1: { byte n = b[p++]; if ((n & 128) != 0) vol[c] = (byte)(b[p++] & 127); Put((byte)(0x90 | ch), (byte)(n & 127), vol[c]); break; }
                case 2: { int v = b[p++] * 64; Put((byte)(0xE0 | ch), (byte)(v & 127), (byte)(v >> 7 & 127)); break; } case 3: { int k = b[p++] & 127; if (k is >= 10 and <= 14) Put((byte)(0xB0 | ch), ctl[k], (byte)(k == 12 ? 1 : 0)); break; }
                case 4: { int k = b[p++] & 127; byte v = Math.Min(b[p++], (byte)127); if (k == 0) Put((byte)(0xC0 | ch), v); else if (k <= 9) Put((byte)(0xB0 | ch), ctl[k], v); break; }
            }
            if ((e & 128) != 0) { uint d = 0; byte x; do { x = b[p++]; d = d << 7 | (uint)(x & 127); } while ((x & 128) != 0); wait += d; }
        }
        Put(0xFF, 0x2F, 0); var body = t.ToArray(); byte[] head = [(byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6, 0, 0, 0, 1, 0, 70, (byte)'M', (byte)'T', (byte)'r', (byte)'k', (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length]; return [.. head, .. body];
    }
}
