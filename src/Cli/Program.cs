using GameDumper; using System.Text.Json;
if (args.Length < 2) { var g = Detect.Find(args[0]); Console.WriteLine(JsonSerializer.Serialize(new { g.Name, g.Engine, g.Version, Kind = g.Kind.ToString(), g.Exe, g.Data, g.Archives.Count, g.NeedsKey, g.Protection, o = string.Join(",", g.Options.Select(o => o.Id + (o.On ? "+" : "-"))) })); return; }
var last = "";
Dumper.Run(args[0], args[1], args.Length > 2 ? Enum.Parse<Want>(args[2], true) : Want.All, args.Length > 3 && args[3] != "resume" ? args[3] : null, null, o => { var s = JsonSerializer.Serialize(o); if (!s.Contains("\"progress\"")) Console.WriteLine(s); }, args.Length > 3 && args[^1] == "resume");
