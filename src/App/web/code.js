// Colours for one line of code. Good enough to read by; not a parser.
const WORDS = {
  cs: "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long nameof namespace new null object operator out override params partial private protected public readonly record ref return sbyte sealed set short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while yield async await",
  gd: "and as assert await break breakpoint class class_name const continue elif else enum export extends false for func if in is master match not null onready or pass preload puppet return self setget signal static super sync tool true var void when while yield",
  gml: "and break case constructor continue default delete do else enum exit false for function globalvar if mod new not or other repeat return self static switch then throw true try catch undefined until var while with xor div all noone global",
  js: "async await break case catch class const continue debugger default delete do else export extends false finally for from function get if import in instanceof let new null of return set static super switch this throw true try typeof undefined var void while with yield",
  lua: "and break do else elseif end false for function goto if in local nil not or repeat return then true until while",
  rb: "alias and begin break case class def defined do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield",
  java: "abstract assert boolean break byte case catch char class const continue default do double else enum extends final finally float for if implements import instanceof int interface long native new null package private protected public return short static strictfp super switch synchronized this throw throws transient true false try void volatile while var record",
  json: "true false null",
};
WORDS.ts = WORDS.js; WORDS.cpp = WORDS.cs + " virtual template typename auto unsigned signed union"; WORDS.rpy = WORDS.py = "and as assert break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield label menu jump call scene show hide define default init python";
const LANG = { cs: "cs", gd: "gd", gml: "gml", js: "js", mjs: "js", jsx: "js", ts: "ts", lua: "lua", hx: "js", ks: "js", tjs: "js", nut: "js", as: "js", rb: "rb", java: "java", json: "json", cpp: "cpp", h: "cpp", py: "py", rpy: "rpy", shader: "cpp", gdshader: "cpp", glsl: "cpp", hlsl: "cpp" };
const SETS = Object.fromEntries(Object.entries(WORDS).map(([k, v]) => [k, new Set(v.split(" "))]));
const esc = s => s.replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const FLOW = /^(if|else|for|foreach|while|do|switch|case|break|continue|return|try|catch|finally|throw|elif|match|when|yield|await|then|end|elsif|goto|repeat|until|with)$/;

function paint(line, ext) {
  const lang = LANG[ext];
  if (!lang || line.length > 3000) return esc(line);
  const hash = lang === "gd" || lang === "rb" || lang === "py" || lang === "rpy", words = SETS[lang];
  const re = new RegExp((hash ? "(#.*$)" : lang === "lua" ? "(--.*$)" : "(\\/\\/.*$|\\/\\*.*?\\*\\/)") + "|(\"(?:[^\"\\\\]|\\\\.)*\"?|'(?:[^'\\\\]|\\\\.)*'?" + (lang === "js" ? "|`(?:[^`\\\\]|\\\\.)*`?" : "") + ")|\\b(0x[\\da-fA-F]+|\\d[\\d_]*(?:\\.\\d+)?(?:[eE][+-]?\\d+)?[fFdLu]*)\\b|([A-Za-z_@$][\\w$]*)", "g");
  let out = "", at = 0, m;
  while ((m = re.exec(line))) {
    out += esc(line.slice(at, m.index)); at = re.lastIndex;
    const t = m[0], after = line.slice(at).trimStart();
    let c = "";
    if (m[1]) c = "c";
    else if (m[2]) c = lang === "json" && after[0] === ":" ? "v" : "s";
    else if (m[3]) c = "d";
    else if (words.has(t)) c = FLOW.test(t) ? "p" : "k";
    else if (t[0] === "@") c = "p";
    else if (after[0] === "(" || after[0] === "<" && /^<[\w, .<>\[\]]*>\(/.test(after)) c = "f";
    else if (/^[A-Z]/.test(t) && lang !== "json") c = "y";
    out += c ? `<span class="${c}">${esc(t)}</span>` : esc(t);
  }
  return out + esc(line.slice(at));
}
