using System.Text;
using System.Text.Json;
using UndertaleModLib;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Models;
using UndertaleModLib.Util;

namespace GameDumper;

/// GameMaker's data.win, through UndertaleModLib.
public static class GameMaker
{
    public static void Run(Job job, Game g)
    {
        job.Step("Reading data");
        UndertaleData data;
        try { using var f = Bin.Open(g.Data!); data = UndertaleIO.Read(f, (w, _) => job.Failed("data", w), _ => { }); }
        catch (Exception e) { job.Failed("data", g.Data!, e); throw new DumpException("The game's data file couldn't be read. It may be protected, or from a GameMaker version this program doesn't know yet."); }

        if (job.Wants(Want.Code))
        {
            if (data.IsYYC()) job.Note("This game was built with YYC: its scripts became machine code inside the exe, so there is no GML to read.");
            else if (data.Code != null)
            {
                job.Step("Scripts");
                var ctx = new GlobalDecompileContext(data); var settings = data.ToolInfo.DecompilerSettings;
                var list = data.Code.Where(c => c is { ParentEntry: null }).ToList(); long n = 0;
                Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, c =>
                {
                    var name = c.Name.Content;
                    try { job.Write($"Code/{name}.gml", new Underanalyzer.Decompiler.DecompileContext(ctx, c, settings).DecompileToString(), "scripts"); }
                    catch (Exception e) { job.Failed("script", name, e); }
                    job.Progress(Interlocked.Increment(ref n), list.Count);
                });
            }
        }

        if (job.Wants(Want.Images))
        {
            job.Step("Images"); long n = 0, total = (data.Sprites?.Count ?? 0) + (data.Backgrounds?.Count ?? 0);
            using var w = new TextureWorker();
            foreach (var s in data.Sprites ?? [])
            {
                if (s != null) for (int i = 0; i < s.Textures.Count; i++)
                {
                    if (s.Textures[i]?.Texture is not { } t) continue;
                    try { w.ExportAsPNG(t, job.PathFor($"Images/Sprites/{s.Name.Content}{(s.Textures.Count > 1 ? "_" + i : "")}.png"), null, true); job.Count("images"); } catch (Exception e) { job.Failed("image", s.Name.Content, e); }
                }
                job.Progress(++n, total);
            }
            foreach (var b in data.Backgrounds ?? [])
            {
                if (b?.Texture is { } t) try { w.ExportAsPNG(t, job.PathFor($"Images/Backgrounds/{b.Name.Content}.png"), null, true); job.Count("images"); } catch (Exception e) { job.Failed("image", b.Name.Content, e); }
                job.Progress(++n, total);
            }
        }

        if (job.Wants(Want.Audio) && data.Sounds != null)
        {
            job.Step("Sound"); long n = 0; var dir = Path.GetDirectoryName(g.Data!)!; var groups = new Dictionary<int, UndertaleData?>();
            foreach (var s in data.Sounds)
            {
                job.Progress(++n, data.Sounds.Count); if (s == null) continue; var name = s.Name.Content;
                try
                {
                    byte[]? raw = null;
                    if (s.GroupID > 0 && s.GroupID != data.GetBuiltinSoundGroupID())
                    {
                        if (!groups.TryGetValue(s.GroupID, out var grp))
                        {
                            var f = Path.Combine(dir, $"audiogroup{s.GroupID}.dat");
                            if (File.Exists(f)) { using var fs = Bin.Open(f); grp = UndertaleIO.Read(fs, (_, _) => { }, _ => { }); }
                            groups[s.GroupID] = grp;
                        }
                        if (grp != null && s.AudioID >= 0 && s.AudioID < grp.EmbeddedAudio.Count) raw = grp.EmbeddedAudio[s.AudioID].Data;
                    }
                    else raw = s.AudioFile?.Data;
                    if (raw == null)
                    {
                        var file = s.File?.Content ?? ""; var ext = Path.GetExtension(file).Length > 1 ? "" : ".ogg";
                        foreach (var c in new[] { file + ext, name + ".ogg" }) { var full = Path.Combine(dir, Job.CleanName(Path.GetFileName(c))); if (File.Exists(full)) { raw = File.ReadAllBytes(full); break; } }
                    }
                    if (raw != null) job.Write($"Audio/{name}{Sound.Ext(raw)}", raw, "sounds"); else job.Failed("sound", name + ": not found");
                }
                catch (Exception e) { job.Failed("sound", name, e); }
            }
        }

        if (job.Wants(Want.Data))
        {
            job.Step("Text, objects and rooms");
            job.Write("Data/strings.txt", string.Join("\n", data.Strings.Select(s => (s.Content ?? "").Replace("\r", "\\r").Replace("\n", "\\n")))); job.Count("strings", data.Strings.Count);
            var objs = (data.GameObjects ?? []).Where(o => o != null).Select(o => new { name = o.Name.Content, sprite = o.Sprite?.Name?.Content, parent = o.ParentId?.Name?.Content, visible = o.Visible, solid = o.Solid, persistent = o.Persistent, depth = o.Depth }).ToList();
            job.Write("Data/objects.json", JsonSerializer.Serialize(objs, Job.Json)); job.Count("objects", objs.Count);
            var rooms = (data.Rooms ?? []).Where(r => r != null).Select(r => new
            {
                name = r.Name.Content, width = r.Width, height = r.Height, speed = r.Speed,
                objects = (data.IsGameMaker2() ? r.Layers.Where(l => l.InstancesData != null).SelectMany(l => l.InstancesData.Instances) : r.GameObjects).Where(i => i != null).Select(i => new { name = i.ObjectDefinition?.Name?.Content, x = i.X, y = i.Y, id = i.InstanceID }).ToList()
            }).ToList();
            job.Write("Data/rooms.json", JsonSerializer.Serialize(rooms, Job.Json)); job.Count("rooms", rooms.Count);
            var i = data.GeneralInfo;
            if (i != null) job.Write("Data/info.json", JsonSerializer.Serialize(new { name = i.DisplayName?.Content, file = i.FileName?.Content, version = $"{i.Major}.{i.Minor}.{i.Release}.{i.Build}", bytecode = i.BytecodeVersion }, Job.Json));
        }
    }
}
