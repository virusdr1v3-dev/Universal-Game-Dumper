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
    readonly Dictionary<string, StringBuilder> _json = [];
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
        _work.CompleteAdding();
        Task.WaitAll(workers);
        foreach (var (k, v) in _json) Flush(k, v, true);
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
        var bun = _am.LoadBundleFile(path, true);
        var names = bun.file.GetAllFileNames();
        var insts = new List<AssetsFileInstance>();
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i].EndsWith(".resS") || names[i].EndsWith(".resource")) continue;
            if (!bun.file.IsAssetsFile(i)) continue;
            try { insts.Add(_am.LoadAssetsFileFromBundle(bun, i, false)); } catch (Exception e) { job.Failed("file", names[i], e); }
        }
        for (int i = 0; i < insts.Count; i++) One(insts[i], names.Count > 3 ? insts[i].name : Path.GetFileNameWithoutExtension(path), at + len * i / insts.Count, len / insts.Count, total);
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
                    case AssetClassID.Texture2D when job.Wants(Want.Images): Texture(inst, info); break;
                    case AssetClassID.Sprite when job.Wants(Want.Sprites): Sprite(inst, info, cuts, atlases); break;
                    case AssetClassID.AudioClip when job.Wants(Want.Audio): Audio(inst, info); break;
                    case AssetClassID.Mesh when job.Wants(Want.Models): Mesh(inst, info); break;
                    case AssetClassID.TextAsset when job.Wants(Want.Data): Text(inst, info); break;
                    case AssetClassID.Font when job.Wants(Want.Data): Font(inst, info); break;
                    case AssetClassID.VideoClip when job.Wants(Want.Images): Video(inst, info); break;
                    case AssetClassID.MonoBehaviour when job.Wants(Want.Data): Behaviour(inst, info, source); break;
                }
            }
            catch (Exception e)
            {
                if (id == AssetClassID.MonoBehaviour) Unread(inst, info, source, ScriptOf(inst, info), e.Message, e);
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
                var raw = tex.DecodeTextureRaw(px); if (raw == null || raw.Length < w * h * 4) return;
                foreach (var c in list)
                    try
                    {
                        // The rows run from the bottom up here, as they do in Unity.
                        int x = Math.Max(0, (int)Math.Floor(c.X)), y = Math.Max(0, (int)Math.Floor(c.Y)), x2 = Math.Min(w, (int)Math.Ceiling(c.X + c.W)), y2 = Math.Min(h, (int)Math.Ceiling(c.Y + c.H)); int sw = x2 - x, sh = y2 - y; if (sw <= 0 || sh <= 0) continue; bool side = c.Turn == 4; int ow = side ? sh : sw, oh = side ? sw : sh; var o = new byte[ow * oh * 4];
                        for (int j = 0; j < oh; j++) for (int i = 0; i < ow; i++)
                        {
                            var (sx, sy) = c.Turn switch { 1 => (sw - 1 - i, j), 2 => (i, sh - 1 - j), 3 => (sw - 1 - i, sh - 1 - j), 4 => (sw - 1 - j, i), _ => (i, j) }; int s = ((y + sy) * w + x + sx) * 4, d = (j * ow + i) * 4; o[d] = raw[s]; o[d + 1] = raw[s + 1]; o[d + 2] = raw[s + 2]; o[d + 3] = raw[s + 3];
                        }
                        Png.Save(job.PathFor($"Images/Sprites/{name}/{c.Name}.png"), o, ow, oh, true, true); job.Count("sprites");
                    }
                    catch (Exception e) { job.Failed("sprite", $"{name}: {c.Name}", e); }
            }
            catch (Exception e) { job.Failed("sprite sheet", name, e); }
        });
    }

    static string Named(AssetTypeValueField f) { var n = f["m_Name"]; var s = n.IsDummy ? "" : n.AsString; return string.IsNullOrWhiteSpace(s) ? "unnamed" : s; }

    byte[]? Stream(AssetsFileInstance inst, string path, long offset, long size)
    {
        if (size <= 0 || string.IsNullOrEmpty(path)) return null;
        var name = path[(path.LastIndexOf('/') + 1)..];
        if (inst.parentBundle != null && BundleHelper.GetDirInfo(inst.parentBundle.file, name) is { } d)
        {
            var r = inst.parentBundle.file.DataReader; r.Position = d.Offset + offset; return r.ReadBytes((int)size);
        }
        foreach (var dir in new[] { Path.GetDirectoryName(inst.path) ?? data, data, Path.Combine(data, "Resources") })
        {
            var p = Path.Combine(dir, name); if (!File.Exists(p)) continue;
            using var f = Bin.Open(p); f.Position = offset; return f.Bytes(size);
        }
        return null;
    }

    void Texture(AssetsFileInstance inst, AssetFileInfo info)
    {
        var f = _am.GetBaseField(inst, info);
        var tex = TextureFile.ReadTextureFile(f);
        if (tex.m_Width <= 0 || tex.m_Height <= 0) return;
        var px = tex.pictureData is { Length: > 0 } ? tex.pictureData : Stream(inst, tex.m_StreamData.path, (long)tex.m_StreamData.offset, tex.m_StreamData.size);
        if (px == null || px.Length == 0) { if (tex.m_StreamData.size > 0) job.Failed("image", tex.m_Name + ": its data file is missing"); return; }
        var name = Named(f);
        _work.Add(() =>
        {
            try
            {
                var raw = tex.DecodeTextureRaw(px);
                if (raw == null || raw.Length < tex.m_Width * tex.m_Height * 4) { job.Failed("image", $"{name}: format {(TextureFormat)tex.m_TextureFormat} not supported"); return; }
                Png.Save(job.PathFor($"Images/{name}.png"), raw, tex.m_Width, tex.m_Height, true, true);
                job.Count("images");
            }
            catch (Exception e) { job.Failed("image", $"{name} ({(TextureFormat)tex.m_TextureFormat})", e); }
        });
    }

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
        var f = _am.GetBaseField(inst, info); var d = f["m_FontData"]; if (d.IsDummy) return;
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

    void Behaviour(AssetsFileInstance inst, AssetFileInfo info, string source)
    {
        if (_am.MonoTempGenerator == null && !inst.file.Metadata.TypeTreeEnabled) return;
        var f = _am.GetBaseField(inst, info);
        if (f == null) return;
        // The layout comes from the code, not from the file, so it's checked: written back, it must have the same size.
        long size = f.WriteToByteArray(inst.file.Header.Endianness).Length, real = info.ByteSize;
        if (size > real || real - size > 3) { Unread(inst, info, source, Script(inst, f), $"layout differs ({size} of {real} bytes)"); return; }
        var cls = Script(inst, f);
        if (!_json.TryGetValue(cls, out var sb)) _json[cls] = sb = new StringBuilder();
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Job.Json.Encoder, SkipValidation = true }))
        {
            w.WriteStartObject(); w.WriteString("file", source); w.WriteNumber("id", info.PathId);
            foreach (var c in f.Children) if (c.FieldName is not ("m_GameObject" or "m_Script" or "m_Enabled")) { w.WritePropertyName(c.FieldName); Json(w, c, 0); }
            w.WriteEndObject();
        }
        if (sb.Length > 0 || _started.Contains(cls)) sb.Append(",\n"); else sb.Append("[\n");
        _started.Add(cls);
        sb.Append(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
        job.Count("settings objects");
        if (sb.Length > 1 << 20) Flush(cls, sb, false);
    }

    /// An object whose class can't be laid out. A patch keeps its bytes, so that nothing of it is lost.
    void Unread(AssetsFileInstance inst, AssetFileInfo info, string source, string cls, string why, Exception? e = null)
    {
        if (!job.KeepRaw || info.ByteSize > 64 << 20) { job.Failed("settings object", $"{cls} in {source} #{info.PathId}{(e == null ? ": " + why : "")}", e); return; }
        byte[] raw; lock (inst.LockReader) { var r = inst.file.Reader; r.Position = info.GetAbsoluteByteOffset(inst.file); raw = r.ReadBytes((int)info.ByteSize); }
        var key = "\0" + cls; if (!_json.TryGetValue(key, out var sb)) _json[key] = sb = new StringBuilder();
        sb.Append(sb.Length > 0 || !_started.Add(key) ? ",\n" : "[\n").Append(JsonSerializer.Serialize(new { file = source, id = info.PathId, @class = cls, why, size = raw.Length, text = Texts(raw), bytes = Convert.ToBase64String(raw) }, new JsonSerializerOptions { Encoder = Job.Json.Encoder }));
        job.KeptRaw("settings object", $"{cls} in {source} #{info.PathId}: {why}"); if (sb.Length > 1 << 20) Flush(key, sb, false);
    }
    /// Unity writes a text as its length and then its letters, so texts can be found without knowing the class.
    static List<string> Texts(byte[] b)
    {
        var l = new List<string>(); for (int i = 0; i + 4 < b.Length; i += 4) { int n = BitConverter.ToInt32(b, i); if (n < 3 || n > b.Length - i - 4) continue; string s; try { s = new UTF8Encoding(false, true).GetString(b, i + 4, n); } catch { continue; } if (s.Any(c => c < 32 && c is not ('\n' or '\r' or '\t'))) continue; l.Add(s); i += (n + 3) & ~3; } return l;
    }

    readonly Dictionary<string, string> _paths = [];
    void Flush(string cls, StringBuilder sb, bool last)
    {
        if (!_paths.TryGetValue(cls, out var p)) _paths[cls] = p = job.PathFor(cls[0] == '\0' ? $"Data/Unreadable/{cls[1..]}.json" : $"Data/Settings/{cls}.json");
        if (last) sb.Append("\n]\n");
        File.AppendAllText(p, sb.ToString()); sb.Clear();
    }

    string Script(AssetsFileInstance inst, AssetTypeValueField f)
    {
        var p = f["m_Script"]; var key = (inst.path + p["m_FileID"].AsInt, p["m_PathID"].AsLong);
        if (_scripts.TryGetValue(key, out var s)) return s;
        try
        {
            var ext = _am.GetExtAsset(inst, p);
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

    void Mesh(AssetsFileInstance inst, AssetFileInfo info)
    {
        var f = _am.GetBaseField(inst, info); var name = Named(f);
        var vd = f["m_VertexData"]; var chans = Arr(vd["m_Channels"]).Children;
        int count = (int)vd["m_VertexCount"].AsUInt;
        if (count == 0 || chans == null || chans.Count == 0) { if (f["m_MeshCompression"].AsByte != 0) job.Failed("model", name + ": compressed mesh, not supported"); return; }
        var d = vd["m_DataSize"]; var verts = d.Value?.ValueType == AssetValueType.ByteArray ? d.AsByteArray : Arr(d).AsByteArray;
        if (verts.Length == 0) { var s = f["m_StreamData"]; if (!s.IsDummy) verts = Stream(inst, s["path"].AsString, (long)s["offset"].AsULong, s["size"].AsUInt) ?? []; }
        if (verts.Length == 0) return;
        var ib = f["m_IndexBuffer"]; var idx = ib.Value?.ValueType == AssetValueType.ByteArray ? ib.AsByteArray : Arr(ib).AsByteArray;
        bool wide = !f["m_IndexFormat"].IsDummy && f["m_IndexFormat"].AsInt == 1;
        var v = new UnityVersion(inst.file.Metadata.UnityVersion is { Length: > 3 } uv && !uv.StartsWith("0.0") ? uv : version);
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
        var sb = new StringBuilder(); var I = CultureInfo.InvariantCulture;
        // Unity is left-handed, OBJ right-handed: x is mirrored and the triangles are turned round.
        for (int i = 0; i < count; i++) sb.Append(I, $"v {-Read(0, i, 0):0.######} {Read(0, i, 1):0.######} {Read(0, i, 2):0.######}\n");
        if (hasUv) for (int i = 0; i < count; i++) sb.Append(I, $"vt {Read(uvc, i, 0):0.######} {Read(uvc, i, 1):0.######}\n");
        if (hasN) for (int i = 0; i < count; i++) sb.Append(I, $"vn {-Read(1, i, 0):0.####} {Read(1, i, 1):0.####} {Read(1, i, 2):0.####}\n");
        int part = 0; bool faces = false;
        foreach (var sm in Arr(f["m_SubMeshes"]).Children)
        {
            int topo = sm["topology"].IsDummy ? 0 : sm["topology"].AsInt, first = (int)sm["firstByte"].AsUInt, n = (int)sm["indexCount"].AsUInt, bv = sm["baseVertex"].IsDummy ? 0 : (int)sm["baseVertex"].AsLong;
            sb.Append(I, $"g part{part++}\n");
            int At(int k) => (wide ? (int)BitConverter.ToUInt32(idx, first + k * 4) : BitConverter.ToUInt16(idx, first + k * 2)) + bv + 1;
            string P(int k) { var q = At(k); return hasUv && hasN ? $"{q}/{q}/{q}" : hasUv ? $"{q}/{q}" : hasN ? $"{q}//{q}" : $"{q}"; }
            if (topo == 0) for (int k = 0; k + 2 < n; k += 3) { sb.Append("f ").Append(P(k + 2)).Append(' ').Append(P(k + 1)).Append(' ').Append(P(k)).Append('\n'); faces = true; }
            else if (topo == 2) for (int k = 0; k + 3 < n; k += 4) { sb.Append("f ").Append(P(k + 3)).Append(' ').Append(P(k + 2)).Append(' ').Append(P(k + 1)).Append(' ').Append(P(k)).Append('\n'); faces = true; }
            else if (topo == 1) for (int k = 0; k + 2 < n; k++) { sb.Append("f ").Append(P(k + 2 - (k & 1))).Append(' ').Append(P(k + 1 + (k & 1))).Append(' ').Append(P(k)).Append('\n'); faces = true; }
        }
        if (faces) job.Write($"Models/{name}.obj", sb.ToString(), "models");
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
