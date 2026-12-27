// Part of Game Dumper: turns off the parts of Ghidra's analysis that take hours in a big program and aren't needed for C.
import ghidra.app.script.GhidraScript;
import java.util.Map;

public class BeforeDump extends GhidraScript {
    @Override public void run() throws Exception {
        Map<String, String> all = getCurrentAnalysisOptionsAndValues(currentProgram);
        for (String s : new String[] { "Windows x86 PE RTTI Analyzer", "Decompiler Parameter ID", "Aggressive Instruction Finder" }) if (all.containsKey(s)) { setAnalysisOption(currentProgram, s, "false"); println("off: " + s); }
    }
}
