// Game Dumper: turns .pyc files into .py. Argument: a list file with "input TAB output" lines.
// Runs in QuickJS; see build.sh. Prints "ok N", "part N reason" or "bad N reason" for each line.
import * as std from 'qjs:std';
import * as os from 'qjs:os';
import depyo from './depyo.bundle.txt';
const say = t => { std.out.puts(t.replace(/[\r\n]+/g, ' ') + '\n'); std.out.flush(); };
std.evalScript(depyo);

const list = std.loadFile(scriptArgs[1]).split('\n').filter(l => l.includes('\t'));
list.forEach((l, n) => {
    const [from, to] = l.replace(/\r$/, '').split('\t');
    try {
        const f = std.open(from, 'rb'); f.seek(0, std.SEEK_END); const size = f.tell(); f.seek(0, std.SEEK_SET); const ab = new ArrayBuffer(size); f.read(ab, 0, size); f.close();
        const reader = new PycReader(Buffer.from(ab)); const obj = reader.ReadObject();
        const d = new PycDecompiler(obj); const text = d.decompile().codeFragment().toString();
        const o = std.open(to, 'wb'); o.puts(text); o.close();
        const bad = (d.errors || []).length; const holes = (text.match(/##ERROR##/g) || []).length;
        // What isn't certain also gets a listing of the exact instructions.
        if (bad + holes > 0) { const a = std.open(to + 'asm', 'wb'); a.puts(String(PycDisassembler.Disassemble(reader, obj))); a.close(); }
        if (bad + holes > 0) say(`part\t${n}\t${bad ? `${bad} instructions weren't understood, first: ${d.errors[0].opcode}` : `${holes} expressions couldn't be worked out`}`); else say(`ok\t${n}`);
    } catch (e) { say(`bad\t${n}\t${e && e.message ? e.message : e}`); }
});
