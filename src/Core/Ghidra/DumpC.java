// Part of Game Dumper: names everything that is known, then writes every chosen function as C, one file per class.
// Arguments: folder with the .tsv files (or -), output folder, number of functions per file for unnamed code
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.util.*;
import java.util.concurrent.atomic.*;
import java.util.regex.*;
import ghidra.app.decompiler.*;
import ghidra.app.decompiler.parallel.*;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.*;
import ghidra.program.model.data.*;
import ghidra.program.model.listing.*;
import ghidra.program.model.symbol.*;
import ghidra.util.task.TaskMonitor;

public class DumpC extends GhidraScript {
    static class Fn { long rva; String owner, id, name, ret, pars; boolean pick; }
    final Map<String, DataType> types = new HashMap<>();
    final Map<String, Structure> statics = new HashMap<>();
    final Map<String, String> strings = new HashMap<>();
    final CategoryPath cat = new CategoryPath("/game");
    DataTypeManager dtm; Address base; int ptr; String conv;

    void say(String kind, long a, long b) { System.out.println("@@" + kind + " " + a + " " + b); System.out.flush(); }
    List<String> read(String dir, String f) throws IOException { Path p = Paths.get(dir, f); return Files.exists(p) ? Files.readAllLines(p, StandardCharsets.UTF_8) : List.of(); }

    @Override public void run() throws Exception {
        String[] a = getScriptArgs(); String in = a[0]; Path out = Paths.get(a[1]);
        dtm = currentProgram.getDataTypeManager(); base = currentProgram.getImageBase(); ptr = currentProgram.getDefaultPointerSize();
        conv = currentProgram.getExecutableFormat().contains("Portable") && ptr == 8 ? "__fastcall" : null;
        FunctionManager fm = currentProgram.getFunctionManager(); SymbolTable st = currentProgram.getSymbolTable();
        LinkedHashMap<Address, Fn> chosen = new LinkedHashMap<>(); Map<Address, List<Fn>> same = new HashMap<>();
        boolean known = Files.exists(Paths.get(in, "functions.tsv"));
        if (known) {
            loadTypes(read(in, "types.tsv"));
            List<String> gl = read(in, "globals.tsv"); int n = 0;
            for (String l : gl) {
                String[] c = l.split("\t", -1); Address at = base.add(Long.parseLong(c[0], 16));
                try {
                    st.createLabel(at, c[2], SourceType.USER_DEFINED);
                    DataType t = c[1].equals("S") ? pointer("System_String") : c[1].equals("T") ? classPointer(c[3]) : new PointerDataType(VoidDataType.dataType, ptr, dtm);
                    clearListing(at, at.add(ptr - 1)); createData(at, t);
                } catch (Exception e) { }
                if (c[1].equals("S")) strings.put(c[2], c[3]);
                if ((++n & 1023) == 0) say("names", n, gl.size());
            }
            List<String> fs = read(in, "functions.tsv"); n = 0;
            for (String l : fs) {
                String[] c = l.split("\t", -1); Fn f = new Fn(); f.rva = Long.parseLong(c[0], 16); f.pick = c[1].equals("1"); f.owner = c[2]; f.id = c[3]; f.name = c[4]; f.ret = c[5]; f.pars = c[6];
                Address at = base.add(f.rva); List<Fn> s = same.computeIfAbsent(at, k -> new ArrayList<>(1)); s.add(f);
                if (s.size() == 1 || f.pick && !s.get(0).pick) define(fm, at, f);
                if (f.pick && !chosen.containsKey(at)) chosen.put(at, f);
                if ((++n & 1023) == 0) { say("names", n, fs.size()); if (monitor.isCancelled()) return; }
            }
        } else {
            Map<Address, String[]> virt = new HashMap<>(); for (String l : read(in, "virtuals.tsv")) { String[] c = l.split("\t", -1); virt.put(base.add(Long.parseLong(c[0], 16)), c); }
            for (Map.Entry<Address, String[]> e : virt.entrySet()) {
                Function f = fm.getFunctionAt(e.getKey()); if (f == null) f = createFunction(e.getKey(), null);
                if (f != null && f.getSymbol().getSource() == SourceType.DEFAULT) try { f.setName((e.getValue()[1] + "::virtual_" + e.getValue()[2]).replaceAll("[\\s\\x00-\\x1f]", "_"), SourceType.USER_DEFINED); } catch (Exception x) { }
            }
            for (Function f : fm.getFunctions(true)) {
                if (f.isThunk() || f.isExternal() || f.getSymbol().getSource() == SourceType.ANALYSIS && isLibrary(f) || f.getComment() != null && f.getComment().startsWith("Library Function")) continue;
                Fn x = new Fn(); x.name = f.getName(); String[] v = virt.get(f.getEntryPoint()); x.owner = v != null ? v[1] : f.getParentNamespace().isGlobal() ? null : f.getParentNamespace().getName(true); chosen.put(f.getEntryPoint(), x);
            }
        }
        Set<Address> only = null;
        if (Files.exists(Paths.get(in, "only.tsv"))) {
            only = new HashSet<>(); for (String l : read(in, "only.tsv")) if (!l.isBlank()) only.add(base.add(Long.parseLong(l.trim(), 16)));
            for (Address at : only) { if (fm.getFunctionAt(at) == null) createFunction(at, null); if (!chosen.containsKey(at)) { Fn x = new Fn(); x.name = "function"; chosen.put(at, x); } }
            // Some others go along, because the engine's own helpers are recognised by how often they appear.
            Set<Address> want = only; int[] more = { known ? 800 : 0 }; chosen.keySet().removeIf(at -> !want.contains(at) && more[0]-- <= 0);
        }
        decompile(fm, chosen, same, only, Paths.get(in, "decompiled.bin"), out, known, a.length > 2 ? Integer.parseInt(a[2]) : 400);
    }

    static boolean isLibrary(Function f) { for (FunctionTag t : f.getTags()) if (t.getName().contains("LIBRARY")) return true; return false; }

    // ---- types -------------------------------------------------------------------------------

    void loadTypes(List<String> lines) throws Exception {
        List<String[]> rows = new ArrayList<>(lines.size()); for (String l : lines) rows.add(l.split("\t", -1));
        types.put("v", VoidDataType.dataType); types.put("b", BooleanDataType.dataType); types.put("c", WideChar16DataType.dataType); types.put("f4", FloatDataType.dataType); types.put("f8", DoubleDataType.dataType);
        types.put("i1", SignedByteDataType.dataType); types.put("u1", ByteDataType.dataType); types.put("i2", ShortDataType.dataType); types.put("u2", UnsignedShortDataType.dataType); types.put("i4", IntegerDataType.dataType); types.put("u4", UnsignedIntegerDataType.dataType); types.put("i8", LongLongDataType.dataType); types.put("u8", UnsignedLongLongDataType.dataType);
        types.put("p", new PointerDataType(VoidDataType.dataType, ptr, dtm));
        // First every name with its size, so that classes can point to each other; then the fields.
        for (String[] r : rows) if (r[0].equals("T")) types.put("s" + r[1], dtm.addDataType(new StructureDataType(cat, r[1], Integer.parseInt(r[2]), dtm), DataTypeConflictHandler.REPLACE_HANDLER));
        Structure cur = null, stat = null; int n = 0; String name = null;
        Map<String, Integer> size = new HashMap<>();
        for (String[] r : rows) if (r[0].equals("T")) name = r[1]; else if (r[0].equals("S")) { int e = Integer.parseInt(r[1]) + Math.max(1, type(r[2]).getLength()); if (e < 1 << 20) size.merge(name, e, Math::max); }
        for (Map.Entry<String, Integer> e : size.entrySet()) statics.put(e.getKey(), (Structure) dtm.addDataType(new StructureDataType(cat, e.getKey() + "_Statics", e.getValue(), dtm), DataTypeConflictHandler.REPLACE_HANDLER));
        for (String[] r : rows) {
            if (r[0].equals("T")) { cur = (Structure) types.get("s" + r[1]); name = r[1]; stat = statics.get(name); if (r[3].equals("0")) put(cur, 0, types.get("p"), "klass"); if ((++n & 511) == 0) say("types", n, rows.size()); continue; }
            int off = Integer.parseInt(r[1]); DataType t = type(r[2]);
            if (r[0].equals("F")) put(cur, off, t, r[3]);
            else if (stat != null) put(stat, off, t, r[3]);
        }
    }
    void put(Structure s, int off, DataType t, String name) { try { int len = Math.max(1, t.getLength()); if (off + len <= s.getLength()) s.replaceAtOffset(off, t, len, name, null); } catch (Exception e) { } }

    DataType pointer(String cls) { DataType s = types.get("s" + cls); return new PointerDataType(s == null ? VoidDataType.dataType : s, ptr, dtm); }
    DataType classPointer(String cls) {
        DataType c = types.get("k" + cls);
        if (c == null) {
            Structure s = new StructureDataType(cat, (cls.isEmpty() ? "Any" : cls) + "_Class", 0x138, dtm); Structure f = statics.get(cls);
            put(s, 0x10, new PointerDataType(CharDataType.dataType, ptr, dtm), "name"); put(s, 0xB8, new PointerDataType(f == null ? VoidDataType.dataType : f, ptr, dtm), "static_fields");
            c = dtm.addDataType(s, DataTypeConflictHandler.REPLACE_HANDLER); types.put("k" + cls, c);
        }
        return new PointerDataType(c, ptr, dtm);
    }
    DataType type(String code) {
        DataType t = types.get(code); if (t != null) return t;
        char k = code.charAt(0); String rest = code.substring(1);
        if (k == 'p') t = pointer(rest);
        else if (k == '*') t = new PointerDataType(type(rest), ptr, dtm);
        else if (k == 'a') {
            DataType e = type(rest); StructureDataType s = new StructureDataType(cat, "Array_" + rest, 0, dtm);
            s.add(types.get("p"), "klass", null); s.add(types.get("p"), "monitor", null); s.add(types.get("p"), "bounds", null); s.add(UnsignedLongLongDataType.dataType, "length", null);
            if (e.getLength() > 0) s.add(new ArrayDataType(e, 65535, e.getLength()), "items", null);
            t = new PointerDataType(dtm.addDataType(s, DataTypeConflictHandler.REPLACE_HANDLER), ptr, dtm);
        } else t = Undefined8DataType.dataType;
        types.put(code, t); return t;
    }

    void define(FunctionManager fm, Address at, Fn f) {
        try {
            String n = (f.id + "$$" + f.name).replaceAll("[\\s\\x00-\\x1f]", "_"); if (n.length() > 900) n = n.substring(0, 900);
            Function g = fm.getFunctionAt(at);
            if (g == null) g = fm.createFunction(n, at, new AddressSet(at, at), SourceType.USER_DEFINED); else g.setName(n, SourceType.USER_DEFINED);
            List<ParameterImpl> ps = new ArrayList<>(); Set<String> used = new HashSet<>();
            if (!f.pars.isEmpty()) for (String p : f.pars.split("\\|")) { int s = p.indexOf(' '); String nm = p.substring(s + 1); while (!used.add(nm)) nm += "_"; ps.add(new ParameterImpl(nm, type(p.substring(0, s)), currentProgram)); }
            ps.add(new ParameterImpl("method", types.get("p"), currentProgram));
            g.updateFunction(conv, new ReturnParameterImpl(type(f.ret), currentProgram), ps, Function.FunctionUpdateType.DYNAMIC_STORAGE_FORMAL_PARAMS, true, SourceType.USER_DEFINED);
        } catch (Exception e) { }
    }

    // ---- C -----------------------------------------------------------------------------------

    // What the engine adds around the game's own code: loading of names, class start-up, null checks. It hides the code, so it's taken out.
    static final Pattern INIT = Pattern.compile("(?m)^ *+if \\((\\w++) == '\\\\0'\\) \\{\\R(?: *+(?!\\1 = )(?:\\w++(?:\\[\\d++\\])? = [^;]++;|(?:func_0x|FUN_|thunk_)\\w++\\(&[^;]++;)\\R)++ *+\\1 = '\\\\x01';\\R *+\\}\\R");
    static final Pattern CCTOR = Pattern.compile("(?m)^ *if \\(\\*\\(int \\*\\)&(\\w+_TypeInfo)->field_0x\\w+ == 0\\) \\{\\R *(?:func_0x\\w+|FUN_\\w+|thunk_\\w+)\\((?:\\1)?\\);\\R *\\}\\R");
    static final Pattern THROW = Pattern.compile("(?m)^( *)(?:FUN_|func_0x0*)(\\w+)\\([\\w,]*\\);\\R *(\\w+) = \\(code \\*\\)swi\\(3\\);\\R *(?:\\w+ = )?\\(\\*\\3\\)\\(\\);\\R *return[^;]*;\\R");
    static final Pattern BARRIER = Pattern.compile("(?m)^ *([^=\\n]+?) = [^;]+;\\R *(?:FUN_|func_0x0*)(\\w+)\\(&?\\1(?:,[^;]+)?\\);\\R");
    static final Pattern MARK = Pattern.compile("(?m)^ *if \\((?:iRam\\w+|DAT_\\w+) != 0\\) \\{\\R *\\w+ = \\(uint\\)\\(\\(ulonglong\\)[^;]+ >> 0xc\\);\\R(?:[^\\n]*\\R){1,14}? *\\} while \\([^;]+\\);\\R *\\}\\R");
    static final Pattern NEW = Pattern.compile("= *(?:\\([^()]+\\)\\s*)?(?:func_0x0*|FUN_)(\\w+)\\(\\w+_TypeInfo\\)");
    // The engine's own functions are looked up by name the first time they're used.
    static final Pattern ICALL = Pattern.compile("(?m)^ *if \\((\\w+) == \\(code \\*\\)0x0\\) \\{\\R *\\1 = \\(code \\*\\)\\s*\\w+\\(&?(?:UNK_|DAT_|s_\\w*?_)([0-9a-f]{6,16})[^;]*\\);\\R *\\}\\R");
    static final Pattern LIT = Pattern.compile("StringLiteral_\\d+");
    static final String HEAD = "// C made from machine code by Ghidra. Names, types and texts come from the game's metadata.\n// Code that Unity adds everywhere was taken out: loading of names, class start-up and the garbage collector's marks.\n\n";

    void decompile(FunctionManager fm, Map<Address, Fn> chosen, Map<Address, List<Fn>> same, Set<Address> only, Path kept, Path out, boolean known, int perFile) throws Exception {
        List<Function> list = new ArrayList<>(chosen.size()); for (Address at : chosen.keySet()) { Function f = fm.getFunctionAt(at); if (f != null) list.add(f); }
        Map<Address, String> done = new java.util.concurrent.ConcurrentHashMap<>(); AtomicInteger n = new AtomicInteger(), bad = new AtomicInteger(); int total = list.size();
        // What an interrupted run had already turned into C.
        recall(kept, done, bad); list.removeIf(f -> done.containsKey(f.getEntryPoint())); n.set(total - list.size()); say("code", n.get(), total);
        DataOutputStream book = new DataOutputStream(new BufferedOutputStream(new FileOutputStream(kept.toFile(), true), 1 << 16));
        DecompileConfigurer cfg = d -> { DecompileOptions o = new DecompileOptions(); o.grabFromProgram(currentProgram); o.setMaxPayloadMBytes(only == null ? 64 : 512); if (only != null) o.setMaxInstructions(2000000); d.setOptions(o); d.toggleCCode(true); d.toggleSyntaxTree(false); d.setSimplificationStyle("decompile"); };
        DecompilerCallback<Void> cb = new DecompilerCallback<>(currentProgram, cfg) {
            @Override public Void process(DecompileResults r, TaskMonitor m) {
                Address at = r.getFunction().getEntryPoint();
                boolean ok = r.decompileCompleted() && r.getDecompiledFunction() != null; if (!ok && m.isCancelled()) return null;
                String c = ok ? tidy(r.getDecompiledFunction().getC(), known) : "// Couldn't be turned into C: " + String.valueOf(r.getErrorMessage()).trim() + "\n"; if (!ok) bad.incrementAndGet(); done.put(at, c);
                int k = n.incrementAndGet(); byte[] b = c.getBytes(StandardCharsets.UTF_8);
                synchronized (book) { try { book.writeLong(at.subtract(base)); book.writeBoolean(ok); book.writeInt(b.length); book.write(b); if ((k & 63) == 0) book.flush(); } catch (IOException e) { throw new RuntimeException(e); } }
                if ((k & 15) == 0 || k == total) say("code", k, total); return null;
            }
        };
        cb.setTimeout(only == null ? 45 : 900);
        try { if (!list.isEmpty()) ParallelDecompiler.decompileFunctions(cb, list, monitor); } finally { cb.dispose(); book.close(); }

        if (known) helpers(done);
        if (only != null) {
            int ok = 0; for (Address at : only) { String c = done.get(at); if (c == null) c = "// Couldn't be turned into C: there is no function here\n"; if (!c.startsWith("// Couldn't be turned into C")) ok++; Files.writeString(out.resolve(Long.toHexString(at.subtract(base)) + ".fixed"), c.strip()); }
            say("finished", ok, only.size() - ok); return;
        }
        Map<String, StringBuilder> files = new LinkedHashMap<>(); int loose = 0;
        for (Map.Entry<Address, Fn> e : chosen.entrySet()) {
            String c = done.get(e.getKey()); if (c == null) continue; Fn f = e.getValue();
            String file = f.owner != null ? f.owner.replaceAll("<.*", "").replace("::", "/").replace('.', '/').replace('+', '/').split("/<")[0] : String.format("functions/%05d", loose++ / perFile);
            if (f.owner != null) { int plus = f.owner.indexOf('+'); String top = plus < 0 ? f.owner : f.owner.substring(0, plus); file = top.replace("::", "/").replace('.', '/'); }
            StringBuilder b = files.computeIfAbsent(file, k -> new StringBuilder(known ? HEAD : ""));
            b.append("// 0x").append(Long.toHexString(e.getKey().subtract(base)).toUpperCase());
            if (known) b.append("  ").append(f.owner).append('.').append(f.name);
            b.append('\n');
            List<Fn> s = same.get(e.getKey()); if (s != null && s.size() > 1) { b.append("// The same machine code is also used by ").append(s.size() - 1).append(" other method(s)"); int q = 0; for (Fn o : s) if (o != f && q++ < 3) b.append(q == 1 ? ": " : ", ").append(o.owner).append('.').append(o.name); b.append('\n'); }
            b.append(c.strip()).append("\n\n");
        }
        for (Map.Entry<String, StringBuilder> e : files.entrySet()) {
            StringBuilder p = new StringBuilder(); for (String s : e.getKey().split("/")) { s = s.replaceAll("[<>:\"|?*\\\\\\x00-\\x1f]", "_"); if (s.isEmpty() || s.equals(".") || s.equals("..")) s = "_"; if (s.length() > 90) s = s.substring(0, 80) + "~" + Integer.toHexString(s.hashCode()); if (p.length() > 0) p.append('/'); p.append(s); }
            Path f = out.resolve(p + ".c"); Files.createDirectories(f.getParent()); Files.writeString(f, e.getValue());
        }
        say("finished", total - bad.get(), bad.get()); say("files", files.size(), 0);
    }

    void recall(Path kept, Map<Address, String> done, AtomicInteger bad) throws IOException {
        if (!Files.exists(kept)) return; long whole = 0;
        try (DataInputStream i = new DataInputStream(new BufferedInputStream(new FileInputStream(kept.toFile()), 1 << 16))) {
            long size = Files.size(kept);
            while (true) { long at = i.readLong(); boolean ok = i.readBoolean(); int len = i.readInt(); if (len < 0 || len > size - whole) break; byte[] b = new byte[len]; i.readFully(b); if (done.put(base.add(at), new String(b, StandardCharsets.UTF_8)) == null && !ok) bad.incrementAndGet(); whole += 13 + len; }
        } catch (EOFException e) { }
        try (FileOutputStream o = new FileOutputStream(kept.toFile(), true)) { o.getChannel().truncate(whole); } // the last one may have been cut off
    }

    String tidy(String c, boolean known) {
        c = c.replace("\r\n", "\n");
        if (!known) return c;
        c = INIT.matcher(c).replaceAll("");
        Matcher m = LIT.matcher(c); StringBuilder b = new StringBuilder();
        while (m.find()) { String s = strings.get(m.group()); m.appendReplacement(b, Matcher.quoteReplacement(s == null ? m.group() : "\"" + s + "\"")); }
        c = m.appendTail(b).toString();
        c = CCTOR.matcher(c).replaceAll("");
        c = MARK.matcher(c).replaceAll("");
        Map<String, String> calls = null; m = ICALL.matcher(c); b = new StringBuilder();
        while (m.find()) { String s = text(m.group(2)); if (s == null) m.appendReplacement(b, Matcher.quoteReplacement(m.group())); else { m.appendReplacement(b, ""); if (calls == null) calls = new HashMap<>(); calls.put(m.group(1), s); } }
        if (calls != null) { c = m.appendTail(b).toString(); for (Map.Entry<String, String> e : calls.entrySet()) c = c.replace("(*" + e.getKey() + ")", e.getValue()); }
        c = c.replaceAll(",\\s*\\(void \\*\\)0x0\\)", ")").replace("((void *)0x0)", "()").replaceAll(",\\s*void \\*method\\)", ")").replace("(void *method)", "()");
        return c.replaceAll("(?m)^/\\* WARNING: Unknown calling convention.*\\R", "").replaceAll("\\)\\R *;", ");");
    }

    String text(String hex) {
        try { Address a = currentProgram.getAddressFactory().getDefaultAddressSpace().getAddress(hex); StringBuilder t = new StringBuilder(); for (int i = 0; i < 300; i++) { byte x = currentProgram.getMemory().getByte(a.add(i)); if (x == 0) break; if (x < 32 || x > 126) return null; t.append((char) x); } String s = t.toString(); int p = s.indexOf('('); return s.contains("::") ? (p < 0 ? s : s.substring(0, p)) : null; } catch (Exception e) { return null; }
    }

    /// Two helpers are only known by how they're used: the null check and the garbage collector's note after a pointer is stored.
    void helpers(Map<Address, String> done) {
        Map<String, Integer> t = new HashMap<>(), w = new HashMap<>(), o = new HashMap<>();
        for (String c : done.values()) { Matcher m = THROW.matcher(c); while (m.find()) t.merge(m.group(2), 1, Integer::sum); m = BARRIER.matcher(c); while (m.find()) w.merge(m.group(2), 1, Integer::sum); m = NEW.matcher(c); while (m.find()) o.merge(m.group(1), 1, Integer::sum); }
        String nul = most(t), bar = most(w), made = most(o); Pattern make = made == null ? null : Pattern.compile("(?:func_0x0*|FUN_)" + made + "\\(");
        Pattern drop = bar == null ? null : Pattern.compile("(?m)^ *(?:FUN_|func_0x0*)" + bar + "\\([^;]*\\);\\R");
        for (Map.Entry<Address, String> e : done.entrySet()) {
            Matcher m = THROW.matcher(e.getValue()); StringBuilder b = new StringBuilder();
            while (m.find()) m.appendReplacement(b, m.group(2).equals(nul) ? "$1throw NullReferenceException;\n" : "$1throw_$2();\n");
            String c = m.appendTail(b).toString(); if (drop != null) c = drop.matcher(c).replaceAll(""); if (make != null) c = make.matcher(c).replaceAll("new_object("); e.setValue(c);
        }
    }
    static String most(Map<String, Integer> m) { String b = null; int n = 0, all = 0; for (Map.Entry<String, Integer> e : m.entrySet()) { all += e.getValue(); if (e.getValue() > n) { n = e.getValue(); b = e.getKey(); } } return n > 20 && n * 2 > all ? b : null; }
}
