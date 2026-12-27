// Names the functions of a Unity (IL2CPP) game in Ghidra.
// 1. Open GameAssembly.dll in Ghidra.  2. Script Manager > run this file.  3. Choose methods.tsv beside it.
// @category Unity
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.Function;
import ghidra.program.model.symbol.SourceType;
import java.io.*;
import java.nio.charset.StandardCharsets;

public class ApplyNames extends GhidraScript {
    @Override
    public void run() throws Exception {
        File file = askFile("Choose methods.tsv", "Open");
        Address base = currentProgram.getImageBase();
        int named = 0, failed = 0;
        try (BufferedReader r = new BufferedReader(new InputStreamReader(new FileInputStream(file), StandardCharsets.UTF_8))) {
            String line;
            while ((line = r.readLine()) != null && !monitor.isCancelled()) {
                int tab = line.indexOf('\t');
                if (tab < 0) continue;
                String name = line.substring(tab + 1).replaceAll("[\\s\\x00-\\x1f]", "_");
                try {
                    Address a = base.add(Long.parseLong(line.substring(0, tab), 16));
                    Function f = getFunctionAt(a);
                    if (f == null) f = createFunction(a, name);
                    if (f != null) f.setName(name, SourceType.USER_DEFINED); else createLabel(a, name, true, SourceType.USER_DEFINED);
                    named++;
                } catch (Exception e) { failed++; }
            }
        }
        println(named + " functions named, " + failed + " could not be named.");
    }
}
