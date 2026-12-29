using System.Text;

namespace GameDumper;

/// The report as text, for people who open the folder without the program.
public static class Report
{
    public static string[][] Tools() =>
    [
        ["Ghidra", GameDumper.Tools.Ghidra is { } g ? $"{GameDumper.Tools.GhidraVersion} in {g}" : "not found", GameDumper.Tools.Ghidra != null ? "yes" : "no"],
        ["Java", GameDumper.Tools.Java ?? "not found", GameDumper.Tools.Java != null ? "yes" : "no"],
        ["Python", GameDumper.Tools.Python ?? "not found", GameDumper.Tools.Python != null ? "yes" : "no"],
    ];
    public static string Sure(string c) => c switch { "sure" => "Confirmed", "likely" => "Likely", _ => "Not certain" };
    public static string State(string s) => s switch { "done" => "Done", "partly" => "Partly", "failed" => "Failed", "skipped" => "Skipped", _ => "Not chosen" };

    /// The report of a dump after a patch: the lines about the parts are written again.
    public static string Patched(string old, System.Text.Json.Nodes.JsonNode dump)
    {
        static string E(string s) => s.Replace("|", "\\|").ReplaceLineEndings(" "); var p = dump["patch"]!; var b = new StringBuilder(); var lines = old.ReplaceLineEndings("\n").Split('\n').ToList();
        void Section(string title, IEnumerable<string> body) { int i = lines.IndexOf("## " + title); if (i < 0) { i = lines.FindIndex(l => l == "## Program"); if (i < 0) i = lines.Count; } else { int e = lines.FindIndex(i + 1, l => l.StartsWith("## ")); lines.RemoveRange(i, (e < 0 ? lines.Count : e) - i); } var l = body.ToList(); if (l.Count > 0) lines.InsertRange(i, [$"## {title}", "", .. l, ""]); }
        Section("What was done", ["| Part | Result | |", "|---|---|---|", .. dump["steps"]!.AsArray().Select(s => $"| {E((string)s!["name"]!)} | {State((string)s["state"]!)} | {E((string)s["detail"]!)} |")]);
        Section("Patches", [$"{p["date"]}: {p["fixed"]} fixed, {p["bytes"]} kept as bytes, {p["left"]} still unreadable."]);
        Section("Good to know", dump["notes"]!.AsArray().Select(n => "- " + n)); return string.Join(Environment.NewLine, lines);
    }

    public static string Markdown(Game g, Job job, string path, string date, long seconds, IEnumerable<Fact> facts, List<Part> parts)
    {
        var b = new StringBuilder(); string E(string s) => s.Replace("|", "\\|").ReplaceLineEndings(" ");
        b.AppendLine($"# {g.Name}\n\n{path}  \n{date}, {seconds} s\n\n## Engine\n\n{g.Engine}{(g.Version.Length > 0 ? " " + g.Version : "")}. {Sure(g.Confidence)}.\n"); foreach (var e in g.Evidence) b.AppendLine($"- {e}"); if (g.Protection != null) b.AppendLine($"- Protected with {g.Protection}");
        b.AppendLine("\n## What was done\n\n| Part | Result | |\n|---|---|---|"); foreach (var s in job.Stages) b.AppendLine($"| {E(s.Name)} | {State(s.State)} | {E(s.Detail)} |");
        if (job.Notes.Count > 0) { b.AppendLine("\n## Good to know\n"); foreach (var n in job.Notes) b.AppendLine($"- {n}"); }
        if (facts.Any()) { b.AppendLine("\n## Program\n\n| | |\n|---|---|"); foreach (var f in facts) b.AppendLine($"| {E(f.Name)} | {E(f.Value)} |"); }
        if (parts.Count > 0) { b.AppendLine("\n## Built with\n\n| | | |\n|---|---|---|"); foreach (var p in parts) b.AppendLine($"| {E(p.Name)} | {p.Kind} | {E(p.File)} |"); }
        b.AppendLine("\n## Tools on this PC\n\n| | |\n|---|---|"); foreach (var t in Tools()) b.AppendLine($"| {t[0]} | {E(t[1])} |");
        return b.ToString();
    }
}
