using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;

namespace GameDumper;

/// Images, sound, models, text and settings from Unity's data files and bundles.
public sealed class UnityAssets(Job job, string data, string version, string? managed)
{
    readonly AssetsManager _am = new() { UseTemplateFieldCache = true, UseMonoTemplateFieldCache = true, UseRefTypeManagerCache = true, UseQuickLookup = true };
    readonly BlockingCollection<Action> _work = new(Job.Threads * 2);
    readonly Dictionary<string, MemoryStream> _json = [];
    readonly Dictionary<(string, long), string> _scripts = [];
    readonly HashSet<string> _started = [];

    public void Run() { try { Read(); } finally { _am.MonoTempGenerator?.Dispose(); _others.UnloadAll(true); } } // the first holds the dump's DLLs open

    void Read()
    {
        job.Step("Finding content");
        var files = Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Where(IsContent).Select(f => new FileInfo(f)).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { job.Note("No Unity content files were found."); return; }
        using (var tpk = typeof(UnityAssets).Assembly.GetManifestResourceStream("classdata.tpk")!) _am.LoadClassPackage(tpk);
        try { _am.LoadClassDatabaseFromPackage(version); } catch (Exception e) { job.Failed("Unity version", version, e); }
        if (managed != null && job.Wants(Want.Data)) _am.MonoTempGenerator = new UnityTypes.MonoCecilTempGenerator(managed);

        if (job.Wants(Want.Data)) Index(files);
        var workers = Enumerable.Range(0, Job.Threads).Select(_ => Task.Factory.StartNew(() => { foreach (var a in _work.GetConsumingEnumerable()) a(); }, TaskCreationOptions.LongRunning)).ToArray();
        job.Step("Images, sound and data");
        long total = Math.Max(1, files.Sum(f => f.Length)), done = 0;
        foreach (var f in files)
        {
            try
            {
                if (IsBundle(f.FullName)) Bundle(f.FullName, done, f.Length, total);
                else One(_am.LoadAssetsFile(f.FullName, false), Path.GetFileName(f.FullName), done, f.Length, total);
            }
            catch (Exception e) { job.Failed("file", Path.GetRelativePath(data, f.FullName), e); }
            finally
            {
                // Dependencies stay open only as long as one file needs them.
                try { _am.UnloadAllAssetsFiles(false); _am.UnloadAllBundleFiles(); } catch { }
            }
            done += f.Length; job.Progress(done, total);
        }
        Send(); Put(0); _work.CompleteAdding();
        Task.WaitAll(workers);
        var last = _json.Select(j => (path: PathOf(j.Key), text: j.Value)).ToList(); Parallel.ForEach(last, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, j => { j.text.Write("\n]\n"u8); Append(j.path, j.text); });
        _am.UnloadAll(true);
    }

    static bool IsContent(string f)
    {
        var n = Path.GetFileName(f); var e = Path.GetExtension(f).ToLowerInvariant();
        if (e is ".ress" or ".resource" or ".dll" or ".exe" or ".dat" or ".config" or ".json" or ".xml" or ".mp4" or ".so" or ".info") return false;
        if (n.StartsWith("level") && n.Length < 9 && e == "" || e == ".assets" || n is "globalgamemanagers" or "mainData" or "data.unity3d") return true;
        var h = Bin.Head(f, 8); return h.Starts("UnityFS") || h.Starts("UnityWeb") || h.Starts("UnityRaw");
    }
    static bool IsBundle(string f) => Bin.Head(f, 5).Starts("Unity");

    // ---- scripts in other bundles ----------------------------------------------------------
    // Games with Addressables keep the names of all scripts in one bundle of its own. The others only point to it.

    readonly AssetsManager _others = new() { UseQuickLookup = true }; readonly Dictionary<string, string> _where = new(StringComparer.OrdinalIgnoreCase); readonly Dictionary<string, AssetsFileInstance?> _shared = new(StringComparer.OrdinalIgnoreCase);
    void Index(List<FileInfo> files)
    {
        var bundles = files.Where(f => IsBundle(f.FullName)).ToList(); if (bundles.Count < 2) return;
        foreach (var b in bundles) try { foreach (var n in _others.LoadBundleFile(b.FullName, false).file.GetAllFileNames()) _where.TryAdd(n, b.FullName); } catch { } finally { _others.UnloadAllBundleFiles(); }
    }
    void Scripts(AssetsFileInstance inst)
    {
        foreach (var id in inst.file.Metadata.ScriptTypes.Select(s => s.FileId).Where(i => i > 0 && i <= inst.file.Metadata.Externals.Count).Distinct())
        {
            var name = inst.file.Metadata.Externals[id - 1].PathName; if (!name.StartsWith("archive:/")) continue; name = name[(name.LastIndexOf('/') + 1)..]; var key = AssetsManager.GetFileLookupKey(name); if (_am.FileLookup.ContainsKey(key)) continue;
            if (!_shared.TryGetValue(name, out var other)) { try { if (_where.TryGetValue(name, out var at)) { var b = _others.LoadBundleFile(at, true); other = _others.LoadAssetsFileFromBundle(b, b.file.GetAllFileNames().FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)), false); } } catch (Exception e) { job.Failed("file", name, e); } _shared[name] = other; }
            if (other != null) _am.FileLookup[key] = other;
        }
    }

    void Bundle(string path, long at, long len, long total)
    {
        var bun = UnityBundle.Open(_am, path, out _bytes);
        var names = bun.file.GetAllFileNames();
        var insts = new List<AssetsFileInstance>();
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i].EndsWith(".resS") || names[i].EndsWith(".resource")) continue;
            if (!bun.file.IsAssetsFile(i)) continue;
            try { insts.Add(_am.LoadAssetsFileFromBundle(bun, i, false)); } catch (Exception e) { job.Failed("file", names[i], e); }
        }
        for (int i = 0; i < insts.Count; i++) One(insts[i], names.Count > 3 ? insts[i].name : Path.GetFileNameWithoutExtension(path), at + len * i / insts.Count, len / insts.Count, total);
        _bytes = null;
    }

    void One(AssetsFileInstance inst, string source, long at, long len, long total)
    {
        if (!inst.file.Metadata.TypeTreeEnabled && _am.ClassDatabase == null) { job.Note("This Unity version isn't in the program's list yet, so its content couldn't be read."); return; }
        if (job.Wants(Want.Data)) Scripts(inst);
        var infos = inst.file.AssetInfos; int i = 0; var cuts = new Dictionary<(AssetsFileInstance, long), List<Cut>>(); var atlases = new Dictionary<(AssetsFileInstance, long), Dictionary<string, (AssetsFileInstance file, AssetTypeValueField data)>>();
        foreach (var info in infos)
        {
            if ((++i & 63) == 0) job.Progress(at + (long)((double)len * i / infos.Count), total);
            var id = (AssetClassID)info.TypeId; if (info.TypeId < 0) id = AssetClassID.MonoBehaviour;
            try
            {
                switch (id)
                {
                    case AssetClassID.Texture2D when job.Wants(Want.Images): Texture(inst, info, source); break;
                    case AssetClassID.Sprite when job.Wants(Want.Sprites): Sprite(inst, info, cuts, atlases); break;
                    case AssetClassID.AudioClip when job.Wants(Want.Audio): Audio(inst, info); break;
                    case AssetClassID.Mesh when job.Wants(Want.Models): Mesh(inst, info, source); break;
                    case AssetClassID.TextAsset when job.Wants(Want.Data): Text(inst, info); break;
                    case AssetClassID.Font when job.Wants(Want.Data): Font(inst, info); break;
                    case AssetClassID.VideoClip when job.Wants(Want.Images): Video(inst, info); break;
                    case AssetClassID.MonoBehaviour when job.Wants(Want.Data): Behaviour(inst, info, source); break;
                }
            }
            catch (Exception e)
            {
                if (id == AssetClassID.MonoBehaviour) { Send(); Put(0); Unread(source, info.PathId, info.ByteSize, () => Raw(inst, info), ScriptOf(inst, info), e.Message, e); }
                else job.Failed(id.ToString(), $"{source} #{info.PathId}", e);
            }
        }
        foreach (var ((file, id), list) in cuts) try { CutAll(file, id, list); } catch (Exception e) { job.Failed("sprite sheet", $"{source} #{id}", e); }
    }

    // ---- sprites --------------------------------------------------------------------------

    sealed record Cut(string Name, float X, float Y, float W, float H, int Turn);

    /// A sprite is a part of a texture. Where it was put into an atlas, the atlas knows the place.
    void Sprite(AssetsFileInstance inst, AssetFileInfo info, Dictionary<(AssetsFileInstance, long), List<Cut>> cuts, Dictionary<(AssetsFileInstance, long), Dictionary<string, (AssetsFileInstance, AssetTypeValueField)>> atlases)
    {
        var f = _am.GetBaseField(inst, info); var data = f["m_RD"]; var from = inst; if (data.IsDummy) return;
        var atlas = f["m_SpriteAtlas"]; var key = f["m_RenderDataKey"];
        if (!atlas.IsDummy && !key.IsDummy && atlas["m_PathID"].AsLong != 0)
        {
            // An atlas is large, so each is read once.
            var at = (atlas["m_FileID"].AsInt == 0 ? inst : _am.GetExtAsset(inst, atlas, true).file, atlas["m_PathID"].AsLong);
            if (at.Item1 != null)
            {
                if (!atlases.TryGetValue(at!, out var map)) { atlases[at!] = map = []; var ext = _am.GetExtAsset(inst, atlas); if (ext.baseField != null) foreach (var p in ext.baseField["m_RenderDataMap"]["Array"].Children) map[Key(p["first"])] = (ext.file, p["second"]); }
                if (map.TryGetValue(Key(key), out var hit)) (from, data) = hit;
            }
        }
        var tex = data["texture"]; if (tex["m_PathID"].AsLong == 0) return; var file = tex["m_FileID"].AsInt == 0 ? from : _am.GetExtAsset(from, tex, true).file; if (file == null) return;
        var r = data["textureRect"]; uint set = data["settingsRaw"].IsDummy ? 0 : data["settingsRaw"].AsUInt; var k = (file, tex["m_PathID"].AsLong); if (!cuts.TryGetValue(k, out var l)) cuts[k] = l = [];
        l.Add(new(Named(f), r["x"].AsFloat, r["y"].AsFloat, r["width"].AsFloat, r["height"].AsFloat, (set & 1) != 0 ? (int)(set >> 2 & 15) : 0));
    }
    static string Key(AssetTypeValueField k) { var g = k["first"]; return string.Join('-', g.Children.Select(c => c.Value.AsUInt)) + ":" + k["second"].AsLong; }

    void CutAll(AssetsFileInstance file, long id, List<Cut> list)
    {
        var info = file.file.GetAssetInfo(id); if (info == null || info.TypeId != (int)AssetClassID.Texture2D) return; var f = _am.GetBaseField(file, info); var tex = TextureFile.ReadTextureFile(f); int w = tex.m_Width, h = tex.m_Height; if (w <= 0 || h <= 0) return;
        // A sprite as large as its texture is the texture; that picture is there already.
        list.RemoveAll(c => c.W >= w - 1 && c.H >= h - 1 || c.W < 1 || c.H < 1); if (list.Count == 0) return;
        var px = tex.pictureData is { Length: > 0 } ? tex.pictureData : Stream(file, tex.m_StreamData.path, (long)tex.m_StreamData.offset, tex.m_StreamData.size); if (px == null || px.Length == 0) return; var name = Named(f);
        _work.Add(() =>
        {
            try
            {
                var raw = Fast.Pixels(tex, px); if (raw == null || raw.Length < w * h * 4) return;
                // The names are given out in order; the pictures of a large sheet are then made on several threads.
                var cuts = new List<(Cut c, int x, int y, int sw, int sh, string to)>();
                foreach (var c in list)
                {
                    int x = Math.Max(0, (int)Math.Floor(c.X)), y = Math.Max(0, (int)Math.Floor(c.Y)), x2 = Math.Min(w, (int)Math.Ceiling(c.X + c.W)), y2 = Math.Min(h, (int)Math.Ceiling(c.Y + c.H)); int sw = x2 - x, sh = y2 - y;
                    if (sw > 0 && sh > 0) cuts.Add((c, x, y, sw, sh, job.PathFor($"Images/Sprites/{name}/{c.Name}.png")));
                }
                void Make((Cut c, int x, int y, int sw, int sh, string to) q)
                {
                    var (c, x, y, sw, sh, to) = q;
                    try
                    {
                        if (Fast.Png(to, raw, w, x, y, sw, sh, c.Turn is >= 1 and <= 4 ? c.Turn : 0, true, true)) { job.Count("sprites"); return; }
                        // The rows run from the bottom up here, as they do in Unity.
                        bool side = c.Turn == 4; int ow = side ? sh : sw, oh = side ? sw : sh; var o = new byte[ow * oh * 4];
                        for (int j = 0; j < oh; j++) for (int i = 0; i < ow; i++)
                        {
                            var (sx, sy) = c.Turn switch { 1 => (sw - 1 - i, j), 2 => (i, sh - 1 - j), 3 => (sw - 1 - i, sh - 1 - j), 4 => (sw - 1 - j, i), _ => (i, j) }; int s = ((y + sy) * w + x + sx) * 4, d = (j * ow + i) * 4; o[d] = raw[s]; o[d + 1] = raw[s + 1]; o[d + 2] = raw[s + 2]; o[d + 3] = raw[s + 3];
                        }
                        Png.Save(to, o, ow, oh, true, true); job.Count("sprites");
                    }
                    catch (Exception e) { job.Failed("sprite", $"{name}: {c.Name}", e); }
                }
                if (cuts.Count < 64) cuts.ForEach(Make); else Parallel.ForEach(cuts, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, Make);
            }
            catch (Exception e) { job.Failed("sprite sheet", name, e); }
        });
    }

    static string Named(AssetTypeValueField f) { var n = f["m_Name"]; var s = n.IsDummy ? "" : n.AsString; return string.IsNullOrWhiteSpace(s) ? "unnamed" : s; }

    /// The unpacked bundle that is being read. The other threads can go on with it after it was closed.
    byte[]? _bytes;
    /// Where an object's data lies that isn't in the object itself. What this gives back can be called on any thread, also later. Null when only this thread can read it.
    Func<string, long, long, ReadOnlyMemory<byte>>? Later(AssetsFileInstance inst)
    {
        if (inst.parentBundle == null) return (path, offset, size) => Loose(inst.path, path, offset, size);
        if (_bytes is not { } all) return null; var file = inst.parentBundle.file; var list = file.BlockAndDirInfo.DirectoryInfos.ToList(); long start = file.Header.GetFileDataOffset(); var at = inst.path;
        return (path, offset, size) =>
        {
            if (size <= 0 || string.IsNullOrEmpty(path)) return default; var name = path[(path.LastIndexOf('/') + 1)..]; var d = list.Find(x => x.Name == name);
            return d == null ? Loose(at, path, offset, size) : all.AsMemory(checked((int)(start + d.Offset + offset)), (int)size);
        };
    }
    byte[]? Stream(AssetsFileInstance inst, string path, long offset, long size)
    {
        if (size <= 0 || string.IsNullOrEmpty(path)) return null;
        if (inst.parentBundle != null && BundleHelper.GetDirInfo(inst.parentBundle.file, path[(path.LastIndexOf('/') + 1)..]) is { } d)
        {
            var r = inst.parentBundle.file.DataReader; r.Position = d.Offset + offset; return r.ReadBytes((int)size);
        }
        return Loose(inst.path, path, offset, size);
    }
    byte[]? Loose(string from, string path, long offset, long size)
    {
        if (size <= 0 || string.IsNullOrEmpty(path)) return null; var name = path[(path.LastIndexOf('/') + 1)..];
        foreach (var dir in new[] { Path.GetDirectoryName(from) ?? data, data, Path.Combine(data, "Resources") })
        {
            var p = Path.Combine(dir, name); if (!File.Exists(p)) continue;
            using var f = Bin.Open(p); f.Position = offset; return f.Bytes(size);
        }
        return null;
    }
    /// Fetches an object's bytes and layout here, and does the rest with its fields on another thread where that is possible.
    void Hand(AssetsFileInstance inst, AssetFileInfo info, string kind, string source, Action<AssetTypeValueField, Func<string, long, long, ReadOnlyMemory<byte>>> work)
    {
        if (Later(inst) is not { } more) { work(_am.GetBaseField(inst, info), (p, o, n) => Stream(inst, p, o, n)); return; }
        var t = _am.GetTemplateBaseField(inst, info); var raw = Raw(inst, info); bool big = inst.file.Header.Endianness; var id = info.PathId;
        _work.Add(() => { try { work(t.MakeValue(new AssetsFileReader(new MemoryStream(raw)) { BigEndian = big }, 0), more); } catch (Exception e) { job.Failed(kind, $"{source} #{id}", e); } });
    }

    void Texture(AssetsFileInstance inst, AssetFileInfo info, string source) => Hand(inst, info, "Texture2D", source, (f, more) =>
    {
        var tex = TextureFile.ReadTextureFile(f);
        if (tex.m_Width <= 0 || tex.m_Height <= 0) return;
        var px = tex.pictureData is { Length: > 0 } ? tex.pictureData : more(tex.m_StreamData.path, (long)tex.m_StreamData.offset, tex.m_StreamData.size);
        if (px.Length == 0) { if (tex.m_StreamData.size > 0) job.Failed("image", tex.m_Name + ": its data file is missing"); return; }
        var name = Named(f);
        try
        {
            string? to = null; if (Fast.Direct(tex) && Fast.Png(to = job.PathFor($"Images/{name}.png"), tex, px.Span)) { job.Count("images"); return; }
            var raw = Fast.Pixels(tex, px);
            if (raw == null || raw.Length < tex.m_Width * tex.m_Height * 4) { job.Failed("image", $"{name}: format {(TextureFormat)tex.m_TextureFormat} not supported"); return; }
            Png.Save(to ?? job.PathFor($"Images/{name}.png"), raw, tex.m_Width, tex.m_Height, true, true);
            job.Count("images");
        }
        catch (Exception e) { job.Failed("image", $"{name} ({(TextureFormat)tex.m_TextureFormat})", e); }
    });

    void Audio(AssetsFileInstance inst, AssetFileInfo info)
    {
        var f = _am.GetBaseField(inst, info); var name = Named(f);
        var r = f["m_Resource"]; byte[]? raw;
        if (!r.IsDummy) raw = Stream(inst, r["m_Source"].AsString, (long)r["m_Offset"].AsULong, (long)r["m_Size"].AsULong);
        else { var d = f["m_AudioData"]; raw = d.IsDummy ? null : d["Array"].IsDummy ? d.AsByteArray : d["Array"].AsByteArray; }
        if (raw == null || raw.Length == 0) { job.Failed("sound", name + ": no data"); return; }
        _work.Add(() => Sound.Save(job, "Audio/" + name, raw));
    }

    void Text(AssetsFileInstance inst, AssetFileInfo info)
    {
        var f = _am.GetBaseField(inst, info); var name = Named(f); var bytes = f["m_Script"].AsByteArray;
        var ext = Path.GetExtension(name) is { Length: > 1 and < 8 } ? "" : Kind(bytes);
        job.Write($"Data/Text/{name}{ext}", bytes, "text files");
    }
    static string Kind(byte[] b)
    {
        int i = b.Length > 2 && b[0] == 0xEF ? 3 : 0; while (i < b.Length && b[i] is 32 or 9 or 10 or 13) i++;
        if (i >= b.Length) return ".txt";
        for (int k = i; k < Math.Min(b.Length, 512); k++) if (b[k] < 9) return ".bytes";
        return b[i] is (byte)'{' or (byte)'[' ? ".json" : b[i] == '<' ? ".xml" : ".txt";
    }

    void Font(AssetsFileInstance inst, AssetFileInfo info)
    {
        // A font can have millions of bytes, and the layout calls each of them a field of its own. Read as one block it's done at once.
        var t = _am.GetTemplateBaseField(inst, info).Clone(); if (t.Children.Find(c => c.Name == "m_FontData")?.Children is [{ IsArray: true, Children: [_, { ValueType: AssetValueType.Int8 or AssetValueType.UInt8, Children.Count: 0, IsAligned: false }] } list]) list.ValueType = AssetValueType.ByteArray;
        var f = t.MakeValue(new AssetsFileReader(new MemoryStream(Raw(inst, info))) { BigEndian = inst.file.Header.Endianness }, 0, _am.GetRefTypeManager(inst)); var d = f["m_FontData"]; if (d.IsDummy) return;
        var a = d["Array"].IsDummy ? d : d["Array"]; byte[] b;
        if (a.Value?.ValueType == AssetValueType.ByteArray) b = a.AsByteArray; else b = a.Children.Select(c => c.Value.ValueType == AssetValueType.Int8 ? (byte)c.AsSByte : c.AsByte).ToArray();
        if (b.Length > 4) job.Write($"Data/Fonts/{Named(f)}{(b[0] == 'O' ? ".otf" : ".ttf")}", b, "fonts");
    }

    void Video(AssetsFileInstance inst, AssetFileInfo info)
    {
        var f = _am.GetBaseField(inst, info); var r = f["m_ExternalResources"]; if (r.IsDummy) return;
        var raw = Stream(inst, r["m_Source"].AsString, (long)r["m_Offset"].AsULong, (long)r["m_Size"].AsULong);
        var ext = Path.GetExtension(f["m_OriginalPath"].AsString); if (ext.Length < 2) ext = ".mp4";
        if (raw != null) job.Write($"Videos/{Named(f)}{ext}", raw, "videos");
    }

    // ---- settings and values -------------------------------------------------------------

    // Reading an object and writing it as JSON is most of the work here, and needs nothing but its bytes and its layout. So this thread only fetches those,
    // the others do the rest, a batch each, and the results are put down in the old order.

    sealed class Item { public required string Source, Class; public required long Id; public required byte[] Raw; public required AssetTypeTemplateField Layout; public required bool Big; public RefTypeManager? Refs; public int From, To; public string? Bad; public Exception? Error; }
    sealed class Batch { public readonly List<Item> Items = []; public long Size; public readonly MemoryStream Text = new(); public readonly ManualResetEventSlim Done = new(); }
    readonly Queue<Batch> _order = new(); Batch _batch = new(); readonly Dictionary<AssetTypeTemplateField, (bool plain, bool refs)> _layouts = new(ReferenceEqualityComparer.Instance);

    void Behaviour(AssetsFileInstance inst, AssetFileInfo info, string source)
    {
        if (_am.MonoTempGenerator == null && !inst.file.Metadata.TypeTreeEnabled) return;
        var t = _am.GetTemplateBaseField(inst, info); if (t == null) return; var refs = _am.GetRefTypeManager(inst); var raw = Raw(inst, info); bool big = inst.file.Header.Endianness;
        if (!_layouts.TryGetValue(t, out var l)) _layouts[t] = l = (t.Children.Count > 2 && t.Children[0].Name == "m_GameObject" && t.Children[1].Name == "m_Enabled" && t.Children[2].Name == "m_Script", HasRefs(t, 0));
        // The script is named at the same place in every object: after m_GameObject (12 bytes) and m_Enabled (4).
        string cls; if (l.plain && raw.Length >= 28 && inst.file.Header.Version >= 14) { var r = new AssetsFileReader(new MemoryStream(raw)) { BigEndian = big, Position = 16 }; int file = r.ReadInt32(); cls = Script(inst, file, r.ReadInt64()); }
        else { var p = t.MakeValue(new AssetsFileReader(new MemoryStream(raw)) { BigEndian = big }, 0, refs)["m_Script"]; cls = Script(inst, p["m_FileID"].AsInt, p["m_PathID"].AsLong); }
        var item = new Item { Source = source, Class = cls, Id = info.PathId, Raw = raw, Layout = t, Big = big, Refs = refs };
        // Layouts of referenced objects are looked up while reading, which only one thread may do.
        if (l.refs) { Send(); var alone = new Batch(); alone.Items.Add(item); _order.Enqueue(alone); Read(alone); Put(Job.Threads * 6); return; }
        _batch.Items.Add(item); _batch.Size += raw.Length; if (_batch.Items.Count >= 64 || _batch.Size >= 1 << 18) { Send(); Put(Job.Threads * 6); }
    }
    static bool HasRefs(AssetTypeTemplateField t, int depth) => depth > 60 || t.ValueType == AssetValueType.ManagedReferencesRegistry || t.Children.Any(c => HasRefs(c, depth + 1));
    static byte[] Raw(AssetsFileInstance inst, AssetFileInfo info) { lock (inst.LockReader) { var r = inst.file.Reader; r.Position = info.GetAbsoluteByteOffset(inst.file); return r.ReadBytes((int)info.ByteSize); } }

    void Send() { if (_batch.Items.Count == 0) return; var b = _batch; _batch = new(); _order.Enqueue(b); _work.Add(() => Read(b)); }
    static void Read(Batch b)
    {
        try
        {
            using var w = new Utf8JsonWriter(b.Text, new JsonWriterOptions { Encoder = Job.Json.Encoder, SkipValidation = true });
            foreach (var i in b.Items)
            {
                i.From = i.To = (int)b.Text.Length;
                try
                {
                    var f = i.Layout.MakeValue(new AssetsFileReader(new MemoryStream(i.Raw)) { BigEndian = i.Big }, 0, i.Refs);
                    // The layout comes from the code, not from the file, so it's checked: written back, it must have the same size.
                    long size = f.WriteToByteArray(i.Big).Length, real = i.Raw.Length; if (size > real || real - size > 3) { i.Bad = $"layout differs ({size} of {real} bytes)"; continue; }
                    w.WriteStartObject(); w.WriteString("file", i.Source); w.WriteNumber("id", i.Id);
                    foreach (var c in f.Children) if (c.FieldName is not ("m_GameObject" or "m_Script" or "m_Enabled")) { w.WritePropertyName(c.FieldName); Json(w, c, 0); }
                    w.WriteEndObject(); w.Flush(); i.To = (int)b.Text.Length;
                }
                catch (Exception e) { i.Error = e; }
                finally { w.Reset(); if (i.To == i.From) b.Text.SetLength(i.From); }
            }
        }
        finally { b.Done.Set(); }
    }
    /// Puts finished batches into the files' texts, and waits when more than "left" are still open.
    void Put(int left)
    {
        while (_order.TryPeek(out var b) && (b.Done.IsSet || _order.Count > left))
        {
            b.Done.Wait(); _order.Dequeue(); var text = b.Text.GetBuffer();
            foreach (var i in b.Items)
            {
                if (i.To == i.From) { Unread(i.Source, i.Id, i.Raw.Length, () => i.Raw, i.Class, i.Error?.Message ?? i.Bad ?? "", i.Error); continue; }
                Begin(i.Class).Write(text, i.From, i.To - i.From); job.Count("settings objects"); Ease(i.Class);
            }
        }
    }
    MemoryStream Begin(string key) { if (!_json.TryGetValue(key, out var m)) _json[key] = m = new(); m.Write(_started.Add(key) ? "[\n"u8 : ",\n"u8); return m; }
    void Ease(string key) { var m = _json[key]; if (m.Length > 1 << 20) Append(PathOf(key), m); }

    /// An object whose class can't be laid out. A patch keeps its bytes, so that nothing of it is lost.
    void Unread(string source, long id, long size, Func<byte[]> bytes, string cls, string why, Exception? e = null)
    {
        if (!job.KeepRaw || size > 64 << 20) { job.Failed("settings object", $"{cls} in {source} #{id}{(e == null ? ": " + why : "")}", e); return; }
        var raw = bytes(); var key = "\0" + cls;
        Begin(key).Write(JsonSerializer.SerializeToUtf8Bytes(new { file = source, id, @class = cls, why, size = raw.Length, text = Texts(raw), bytes = Convert.ToBase64String(raw) }, new JsonSerializerOptions { Encoder = Job.Json.Encoder }));
        job.KeptRaw("settings object", $"{cls} in {source} #{id}: {why}"); Ease(key);
    }
    /// Unity writes a text as its length and then its letters, so texts can be found without knowing the class.
    static List<string> Texts(byte[] b)
    {
        var l = new List<string>(); for (int i = 0; i + 4 < b.Length; i += 4) { int n = BitConverter.ToInt32(b, i); if (n < 3 || n > b.Length - i - 4) continue; string s; try { s = new UTF8Encoding(false, true).GetString(b, i + 4, n); } catch { continue; } if (s.Any(c => c < 32 && c is not ('\n' or '\r' or '\t'))) continue; l.Add(s); i += (n + 3) & ~3; } return l;
    }

    readonly Dictionary<string, string> _paths = [];
    string PathOf(string cls) => _paths.TryGetValue(cls, out var p) ? p : _paths[cls] = job.PathFor(cls[0] == '\0' ? $"Data/Unreadable/{cls[1..]}.json" : $"Data/Settings/{cls}.json");
    static void Append(string path, MemoryStream m) { using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 0); f.Write(m.GetBuffer(), 0, (int)m.Length); m.SetLength(0); if (m.Capacity > 1 << 22) m.Capacity = 0; }

    string Script(AssetsFileInstance inst, AssetTypeValueField f) { var p = f["m_Script"]; return Script(inst, p["m_FileID"].AsInt, p["m_PathID"].AsLong); }
    string Script(AssetsFileInstance inst, int file, long id)
    {
        var key = (inst.path + file, id);
        if (_scripts.TryGetValue(key, out var s)) return s;
        try
        {
            var ext = _am.GetExtAsset(inst, file, id);
            if (ext.baseField != null) { var ns = ext.baseField["m_Namespace"].AsString; s = (ns.Length > 0 ? ns + "." : "") + ext.baseField["m_ClassName"].AsString; }
        }
        catch { }
        return _scripts[key] = string.IsNullOrEmpty(s) ? "Unknown" : s;
    }

    string ScriptOf(AssetsFileInstance inst, AssetFileInfo info) { try { return Script(inst, _am.GetBaseField(inst, info, AssetReadFlags.SkipMonoBehaviourFields)); } catch { return "Unknown"; } }

    static void Json(Utf8JsonWriter w, AssetTypeValueField f, int depth)
    {
        if (depth > 60) { w.WriteNullValue(); return; }
        var v = f.Value;
        if (v != null)
        {
            switch (v.ValueType)
            {
                case AssetValueType.Bool: w.WriteBooleanValue(v.AsBool); return;
                case AssetValueType.String: w.WriteStringValue(v.AsString); return;
                case AssetValueType.Float: Num(w, v.AsFloat); return;
                case AssetValueType.Double: if (double.IsFinite(v.AsDouble)) w.WriteNumberValue(v.AsDouble); else w.WriteStringValue(v.AsDouble.ToString(CultureInfo.InvariantCulture)); return;
                case AssetValueType.UInt64: w.WriteNumberValue(v.AsULong); return;
                case AssetValueType.Int8 or AssetValueType.UInt8 or AssetValueType.Int16 or AssetValueType.UInt16 or AssetValueType.Int32 or AssetValueType.UInt32 or AssetValueType.Int64: w.WriteNumberValue(v.AsLong); return;
                case AssetValueType.ByteArray: w.WriteStringValue(Convert.ToBase64String(v.AsByteArray)); return;
                case AssetValueType.Array: w.WriteStartArray(); foreach (var c in f.Children) Json(w, c, depth + 1); w.WriteEndArray(); return;
                case AssetValueType.ManagedReferencesRegistry:
                    w.WriteStartArray();
                    foreach (var r in v.AsManagedReferencesRegistry.references) { w.WriteStartObject(); w.WriteNumber("rid", r.rid); w.WriteString("type", r.type.ClassName); w.WritePropertyName("data"); if (r.data == null) w.WriteNullValue(); else Json(w, r.data, depth + 1); w.WriteEndObject(); }
                    w.WriteEndArray(); return;
            }
        }
        if (f.Children is { Count: 1 } && f.Children[0].FieldName == "Array") { Json(w, f.Children[0], depth + 1); return; }
        w.WriteStartObject();
        foreach (var c in f.Children ?? []) { w.WritePropertyName(c.FieldName); Json(w, c, depth + 1); }
        w.WriteEndObject();
    }
    static void Num(Utf8JsonWriter w, float v) { if (float.IsFinite(v)) w.WriteNumberValue(v); else w.WriteStringValue(v.ToString(CultureInfo.InvariantCulture)); }

    // ---- models --------------------------------------------------------------------------

    static AssetTypeValueField Arr(AssetTypeValueField f) => f["Array"].IsDummy ? f : f["Array"];

    void Mesh(AssetsFileInstance inst, AssetFileInfo info, string source) { var uv = inst.file.Metadata.UnityVersion; Hand(inst, info, "Mesh", source, (f, more) => Mesh(f, more, uv)); }
    void Mesh(AssetTypeValueField f, Func<string, long, long, ReadOnlyMemory<byte>> more, string unity)
    {
        var name = Named(f);
        var vd = f["m_VertexData"]; var chans = Arr(vd["m_Channels"]).Children;
        int count = (int)vd["m_VertexCount"].AsUInt;
        if (count == 0 || chans == null || chans.Count == 0) { if (f["m_MeshCompression"].AsByte != 0) job.Failed("model", name + ": compressed mesh, not supported"); return; }
        var d = vd["m_DataSize"]; var verts = d.Value?.ValueType == AssetValueType.ByteArray ? d.AsByteArray : Arr(d).AsByteArray;
        if (verts.Length == 0) { var s = f["m_StreamData"]; if (!s.IsDummy) { var m = more(s["path"].AsString, (long)s["offset"].AsULong, s["size"].AsUInt); verts = m.ToArray(); } }
        if (verts.Length == 0) return;
        var ib = f["m_IndexBuffer"]; var idx = ib.Value?.ValueType == AssetValueType.ByteArray ? ib.AsByteArray : Arr(ib).AsByteArray;
        bool wide = !f["m_IndexFormat"].IsDummy && f["m_IndexFormat"].AsInt == 1;
        var v = new UnityVersion(unity is { Length: > 3 } && !unity.StartsWith("0.0") ? unity : version);
        bool y2018 = v.major >= 2018 , y2019 = v.major >= 2019;

        var ch = chans.Select(c => (stream: (int)c["stream"].AsByte, offset: (int)c["offset"].AsByte, format: (int)c["format"].AsByte, dim: c["dimension"].AsByte & 0xF)).ToArray();
        int Size(int fmt) => y2019 ? fmt switch { 0 or 10 or 11 => 4, 1 or 4 or 5 or 8 or 9 => 2, _ => 1 } : v.major >= 2017 ? fmt switch { 0 or 11 or 12 => 4, 1 or 5 or 6 or 9 or 10 => 2, _ => 1 } : fmt switch { 0 => 4, 1 => 2, _ => 1 };
        int streams = ch.Max(c => c.stream) + 1; var stride = new int[streams]; var start = new int[streams];
        foreach (var c in ch) if (c.dim > 0) stride[c.stream] = Math.Max(stride[c.stream], c.offset + Size(c.format) * c.dim);
        for (int s = 0, at = 0; s < streams; s++) { stride[s] = (stride[s] + 3) & ~3; start[s] = at; at = (at + stride[s] * count + 15) & ~15; }
        float Read(int c, int vert, int k)
        {
            var (s, o, fmt, _) = ch[c]; int p = start[s] + vert * stride[s] + o + k * Size(fmt);
            if (fmt == 0) return BitConverter.ToSingle(verts, p);
            if (fmt == 1) return (float)BitConverter.ToHalf(verts, p);
            var norm = y2019 ? fmt : fmt - 1;
            return norm switch { 2 => verts[p] / 255f, 3 => Math.Max((sbyte)verts[p] / 127f, -1), 4 => BitConverter.ToUInt16(verts, p) / 65535f, 5 => Math.Max(BitConverter.ToInt16(verts, p) / 32767f, -1), _ => verts[p] };
        }
        int uvc = y2018 ? 4 : 3;
        bool hasN = ch.Length > 1 && ch[1].dim >= 3, hasUv = ch.Length > uvc && ch[uvc].dim >= 2;
        if (ch[0].dim < 3) return;
        var parts = Arr(f["m_SubMeshes"]).Children.Select(sm => (topo: sm["topology"].IsDummy ? 0 : sm["topology"].AsInt, first: (int)sm["firstByte"].AsUInt, n: (int)sm["indexCount"].AsUInt, bv: sm["baseVertex"].IsDummy ? 0 : (int)sm["baseVertex"].AsLong)).ToList();
        if (!parts.Any(p => p.topo is 0 or 1 && p.n > 2 || p.topo == 2 && p.n > 3)) return;
        var sb = new Lines(); float[] Numbers(int c, int dim, bool mirror) { var o = new float[count * dim]; for (int i = 0, n = 0; i < count; i++) for (int k = 0; k < dim; k++) { var x = Read(c, i, k); o[n++] = k == 0 && mirror ? -x : x; } return o; }
        // Unity is left-handed, OBJ right-handed: x is mirrored and the triangles are turned round.
        sb.Put("v"u8, Numbers(0, 3, true), 3, 6); if (hasUv) sb.Put("vt"u8, Numbers(uvc, 2, false), 2, 6); if (hasN) sb.Put("vn"u8, Numbers(1, 3, true), 3, 4);
        int part = 0, kind = (hasUv ? 1 : 0) + (hasN ? 2 : 0);
        foreach (var (topo, first, n, bv) in parts)
        {
            sb.Put("g part"u8).Put(part++).Put("\n"u8); var list = new List<int>(Math.Max(0, n) * (topo == 1 ? 3 : 1));
            int At(int k) => (wide ? (int)BitConverter.ToUInt32(idx, first + k * 4) : BitConverter.ToUInt16(idx, first + k * 2)) + bv + 1;
            if (topo == 0) for (int k = 0; k + 2 < n; k += 3) { list.Add(At(k + 2)); list.Add(At(k + 1)); list.Add(At(k)); }
            else if (topo == 2) for (int k = 0; k + 3 < n; k += 4) { list.Add(At(k + 3)); list.Add(At(k + 2)); list.Add(At(k + 1)); list.Add(At(k)); }
            else if (topo == 1) for (int k = 0; k + 2 < n; k++) { list.Add(At(k + 2 - (k & 1))); list.Add(At(k + 1 + (k & 1))); list.Add(At(k)); }
            sb.Faces(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list), topo == 2 ? 4 : 3, kind);
        }
        using var file = new FileStream(job.PathFor($"Models/{name}.obj"), FileMode.Create, FileAccess.Write, FileShare.None, 0); file.Write(sb.Done); job.Count("models");
    }

    /// Text that goes to a file, without strings in between.
    sealed class Lines
    {
        byte[] _b = new byte[1 << 16]; int _n; public ReadOnlySpan<byte> Done => _b.AsSpan(0, _n);
        Span<byte> Room(int n) { if (_b.Length - _n < n) Array.Resize(ref _b, Math.Max(_b.Length * 2, _n + n)); return _b.AsSpan(_n); }
        public Lines Put(ReadOnlySpan<byte> t) { t.CopyTo(Room(t.Length)); _n += t.Length; return this; }
        public Lines Put(int v) { v.TryFormat(Room(16), out int n, default, CultureInfo.InvariantCulture); _n += n; return this; }
        public void Put(ReadOnlySpan<byte> name, float[] v, int each, int places)
        {
            for (int at = 0; at < v.Length;) // a few thousand lines at a time, so that little room is enough
            {
                var some = v.AsSpan(at, Math.Min(v.Length - at, each * 4096)); at += some.Length; int n = Fast.Lines(some, each, places, name, Room(some.Length / each * (name.Length + 1 + each * 48))); _n += n; if (n > 0) continue;
                var form = "0." + new string('#', places); for (int i = 0; i < some.Length; i += each) { Put(name); for (int k = 0; k < each; k++) { Put(" "u8); some[i + k].TryFormat(Room(64), out n, form, CultureInfo.InvariantCulture); _n += n; } Put("\n"u8); }
            }
        }
        public void Faces(ReadOnlySpan<int> v, int each, int kind)
        {
            while (v.Length > 0)
            {
                var some = v[..Math.Min(v.Length, each * 4096)]; v = v[some.Length..]; int n = Fast.Faces(some, each, kind, Room(some.Length / each * (2 + each * 40))); _n += n; if (n > 0) continue;
                for (int i = 0; i < some.Length; i += each) { Put("f"u8); for (int k = 0; k < each; k++) { int q = some[i + k]; Put(" "u8).Put(q); if ((kind & 1) != 0) Put("/"u8).Put(q); if ((kind & 2) != 0) Put(kind == 3 ? "/"u8 : "//"u8).Put(q); } Put("\n"u8); }
            }
        }
    }
}

/// FMOD sound banks to files any player opens; anything already standard is kept as it is.
public static class Sound
{
    public static void Save(Job job, string stem, byte[] raw)
    {
        try
        {
            if (raw.Starts("FSB5"))
            {
                var bank = Fmod5Sharp.FsbLoader.LoadFsbFromByteArray(raw); int i = 0;
                foreach (var s in bank.Samples)
                {
                    var n = bank.Samples.Count > 1 ? $"{stem}/{s.Name ?? "sound" + i}" : stem; i++;
                    if (s.RebuildAsStandardFileFormat(out var d, out var ext) && d != null) job.Write($"{n}.{ext}", d, "sounds");
                    else job.Failed("sound", $"{n}: {bank.Header.AudioType} not supported");
                }
                return;
            }
            job.Write(stem + Ext(raw), raw, "sounds");
        }
        catch (Exception e) { job.Failed("sound", stem, e); }
    }
    public static string Ext(byte[] b) => b.Starts("OggS") ? ".ogg" : b.Starts("RIFF") ? ".wav" : b.Starts("ID3") || b.Length > 1 && b[0] == 0xFF && (b[1] & 0xE0) == 0xE0 ? ".mp3" : b.Starts("fLaC") ? ".flac" : b.Length > 8 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' ? ".m4a" : ".bin";
}
