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
