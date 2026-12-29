"use strict";
const $ = (q, el = document) => el.querySelector(q);
const icon = (n, cls = "") => `<svg viewBox="0 0 24 24" aria-hidden="true" class="${cls}">${ICONS[n]}</svg>`;
const fill = el => el.querySelectorAll("i[data-i]").forEach(i => i.outerHTML = icon(i.dataset.i));
const num = n => n.toLocaleString("en-US");
const size = b => b < 1024 ? b + " B" : b < 1048576 ? (b / 1024).toFixed(0) + " KB" : b < 1073741824 ? (b / 1048576).toFixed(1) + " MB" : (b / 1073741824).toFixed(1) + " GB";
const say = t => $("#live").textContent = t;
fill(document);

// ---- talking to the program ------------------------------------------------------------
const host = window.chrome?.webview ?? window.fakeHost;
let nextId = 1; const waiting = new Map();
function ask(cmd, args = {}, files) {
  return new Promise((ok, no) => {
    const id = nextId++; waiting.set(id, [ok, no]);
    files ? host.postMessageWithAdditionalObjects({ id, cmd, args }, files) : host.postMessage({ id, cmd, args });
  });
}
host.addEventListener("message", e => {
  const m = e.data;
  if (m.ev) return onEvent(m);
  const w = waiting.get(m.id); if (!w) return; waiting.delete(m.id);
  m.ok ? w[0](m.value) : w[1](Object.assign(new Error(m.error), { odd: m.odd }));
});

// ---- state -----------------------------------------------------------------------------
let games = [], now = null, out = "", free = -1, running = null; // running: {path, step, done, total, notes, began}
const main = $("#main");
const same = (a, b) => a.replace(/[\\/]+$/, "").toLowerCase() === b.replace(/[\\/]+$/, "").toLowerCase();
const engineOf = g => g.info ? [g.info.engine, g.info.version, g.info.flavour].filter(Boolean).join(" ") : g.error ? "Not recognised" : "";

async function start() {
  const s = await ask("start"); games = s.games; out = s.out; free = s.free;
  const at = p => games.find(g => same(g.path, p));
  for (const l of s.left) { const g = at(l.path); if (g) g.left = l.left; }
  if (s.work && at(s.work.path)) { now = at(s.work.path); running = { ...s.work, path: now.path, notes: [], began: Date.now() - s.work.elapsed * 1000 }; }
  list(); view();
  if (s.open) await choose(s.open);
  for (const g of games.slice()) if (!g.info && !g.error) await look(g);
}
async function look(g) {
  g.looking ??= ask("detect", { path: g.path }).then(i => { g.info = i; if (g.added) g.name = i.name; }, e => g.error = e.message).then(() => { g.looking = null; row(g); });
  await g.looking;
}

// ---- games on the left -----------------------------------------------------------------
function status(g) { return running && running.path === g.path ? "loader-circle" : g.left ? "rotate-ccw" : g.dump ? "check" : ""; }
function inner(g) {
  const st = status(g);
  const busy = running?.patch ? "being patched" : "being dumped";
  return `<span class="pic">${g.info?.icon ? `<img src="${g.info.icon}" alt="">` : icon("gamepad-2")}</span><span><b>${esc(g.name)}</b><span>${esc(engineOf(g)) || "&nbsp;"}</span></span><span class="st">${st ? icon(st, st === "loader-circle" ? "spin" : "") + `<span class="sr">${{ check: "dumped", "rotate-ccw": "not finished" }[st] ?? busy}</span>` : ""}</span>`;
}
function list() {
  const q = $("#filter").value.trim().toLowerCase(), box = $("#games");
  const shown = games.filter(g => (g.name + " " + engineOf(g)).toLowerCase().includes(q));
  box.innerHTML = "";
  for (const g of shown) {
    const b = document.createElement("button"); b.className = "game"; b.role = "option"; b.title = g.path; b.g = g; b.innerHTML = inner(g);
    b.setAttribute("aria-selected", g === now); b.onclick = () => pick(g); box.append(b);
  }
  if (!shown.length) box.innerHTML = `<p class="none">${games.length ? "No game with that name." : "No installed games were found. Add one below."}</p>`;
}
function row(g) { for (const b of $("#games").children) if (b.g === g) { b.innerHTML = inner(g); b.setAttribute("aria-selected", g === now); } }
$("#filter").oninput = list;
$("#games").onkeydown = e => {
  if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return; e.preventDefault();
  (e.key === "ArrowDown" ? document.activeElement.nextElementSibling : document.activeElement.previousElementSibling)?.focus();
};
$("#add").onclick = () => { now = null; list(); view(); };

async function pick(g) {
  now = g; list(); view();
  if (!g.info && !g.error) { await look(g); if (now === g) view(); }
}
async function choose(path) {
  if (!path) return;
  let g = games.find(x => same(x.path, path));
  if (!g) {
    let info; try { info = await ask("detect", { path }); } catch (e) { now = null; list(); view(e.message); return; }
    g = games.find(x => info.root && same(x.path, info.root));
    if (!g) { const dump = await ask("add", { path }); g = { name: info.name, path, info, dump, added: true }; games.push(g); games.sort((a, b) => a.name.localeCompare(b.name)); }
    else g.info ??= info;
  }
  $("#filter").value = ""; await pick(g);
  [...$("#games").children].find(b => b.g === g)?.scrollIntoView({ block: "nearest" });
}

// ---- right side ------------------------------------------------------------------------
function view(problem) {
  closeDump();
  if (!now) return empty(problem);
  if (running?.path === now.path) return working();
  if (now.left) return unfinished(now);
  if (now.dump && !now.again) return dump(now);
  setup(now);
}
const note = (t, kind = "", i = "info") => `<div class="note ${kind}">${icon(i)}<span>${esc(t)}</span></div>`;

function empty(problem) {
  main.innerHTML = `<div class="empty"><img src="mark.svg" alt=""><h1>Drop a game here</h1><p>Its .exe or its folder. The DLLs and data beside it are found automatically.</p>
    ${problem ? `<div role="alert">${note(problem, "bad", "triangle-alert")}</div>` : ""}
    <div class="row"><button class="main" id="e">${icon("file")}Choose the .exe</button><button id="f">${icon("folder")}Choose the folder</button></div></div>`;
  $("#e").onclick = async () => choose(await ask("pickExe"));
  $("#f").onclick = async () => choose(await ask("pickFolder"));
}

const head = g => `<div class="head"><div class="pic">${g.info?.icon ? `<img src="${g.info.icon}" alt="">` : icon("gamepad-2")}</div><div><h1>${esc(g.name)}</h1><p>${esc(engineOf(g))}</p></div></div>`;

const SURE = { sure: "Engine confirmed", likely: "Engine likely, not confirmed", unsure: "Engine not certain" };

function setup(g) {
  if (g.error) {
    main.innerHTML = `<div class="page">${head(g)}<p class="path">${esc(g.path)}</p>${note(g.error, "bad", "triangle-alert")}<div class="go row"><button id="f">${icon("folder")}Choose another folder</button>${g.added ? `<button class="ghost" id="rm">Remove from the list</button>` : ""}</div></div>`;
    $("#f").onclick = async () => choose(await ask("pickFolder")); if ($("#rm")) $("#rm").onclick = () => forget(g); return;
  }
  if (!g.info) { main.innerHTML = `<div class="page">${head(g)}<div class="work"><p class="step">Looking at the game</p><div class="bar wait"><div></div></div></div></div>`; return; }
  const i = g.info; g.want ??= new Set(i.options.filter(o => o.on && !o.off).map(o => o.id));
  main.innerHTML = `<div class="page">${head(g)}<p class="path">${esc(g.path)}</p>
    ${i.evidence?.length ? `<details class="why"><summary>${icon("chevron-right")}${SURE[i.confidence]}</summary><ul>${i.evidence.map(e => `<li>${esc(e)}</li>`).join("")}</ul></details>` : ""}
    ${i.protection ? note(`Protected with ${i.protection}. Some of the code may not be readable.`, "warn", "triangle-alert") : ""}
    ${g.fail ? `<div role="alert">${note(g.fail, "bad", "triangle-alert")}</div>` : ""}
    <div class="parts">${i.options.map(o => `<label class="part${o.off ? " no" : ""}"><input type="checkbox" value="${o.id}" ${g.want.has(o.id) ? "checked" : ""} ${o.off ? "disabled" : ""}><span><b>${esc(o.name)}</b><span>${esc(o.off || o.about)}</span></span></label>`).join("")}</div>
    ${i.needsKey && i.unreal ? `<label class="lab"><b>AES key</b><div class="field"><input id="key" type="text" spellcheck="false" autocomplete="off" value="${esc(g.key ?? "")}" placeholder="0x…"></div><small>Some of this game's archives are encrypted. Without the key they are left out.</small></label>` : ""}
    ${i.unreal ? `<div class="save"><div><span>Mappings file (.usmap), only if the game needs one</span><code>${esc(g.map ?? "None")}</code></div><button class="small" id="map">Choose</button></div>` : ""}
    <div class="save"><div><span>Saved in${free >= 0 ? ` (${size(free)} free)` : ""}</span><code title="${esc(out)}">${esc(out)}</code></div><button class="small" id="out">Change</button></div>
    <div class="go row"><button class="main" id="go">Dump</button>${g.again ? `<button class="ghost" id="back">Back to the last dump</button>` : g.added ? `<button class="ghost" id="rm">Remove from the list</button>` : ""}</div>
    ${running ? note("Another game is being dumped. This one can start after it.") : ""}</div>`;
  const go = $("#go"), check = () => go.disabled = !g.want.size || !!running; check();
  main.querySelectorAll(".part input").forEach(c => c.onchange = () => { c.checked ? g.want.add(c.value) : g.want.delete(c.value); check(); });
  if ($("#key")) $("#key").oninput = e => g.key = e.target.value;
  if ($("#map")) $("#map").onclick = async () => { const p = await ask("pickMap"); if (p) { g.map = p; setup(g); } };
  $("#out").onclick = async () => { const r = await ask("pickOut"); if (r) { out = r.path; free = r.free; setup(g); $("#out").focus(); } };
  if ($("#back")) $("#back").onclick = () => { g.again = false; view(); };
  if ($("#rm")) $("#rm").onclick = () => forget(g);
  go.onclick = async () => {
    let keep = false;
    if (g.dump) { const a = await question("Replace the last dump?", `The new one takes its place once it's finished. ${g.dump}`, [["Keep both", "both"], ["Replace", "replace", "main"]]); if (!a) return; keep = a === "both"; }
    g.fail = null; running = { path: g.path, step: "Starting", done: 0, total: 0, notes: [], began: Date.now() };
    try { await ask("dump", { path: g.path, name: g.name, want: [...g.want], key: i.needsKey ? g.key ?? "" : "", map: i.unreal ? g.map ?? "" : "", keep }); } catch (e) { running = null; g.fail = e.message; }
    row(g); view();
  };
}

/// Reads again what couldn't be read, and puts it into the dump that is there.
async function patch(g) {
  if (running) return; g.fail = null; running = { path: g.path, patch: true, step: "Looking at the problems", done: 0, total: 0, notes: [], began: Date.now() };
  try { await ask("patch", { path: g.path, key: g.key ?? "", map: g.map ?? "" }); } catch (e) { running = null; g.fail = e.message; }
  row(g); view();
}

/// A dump that was cut off. What is done stays, and the rest can go on from there.
function unfinished(g) {
  const l = g.left, c = /^Ghidra: writing C/.test(l.step), pc = l.total ? ` (${Math.floor(100 * l.done / l.total)}%)` : "";
  main.innerHTML = `<div class="page report">${head(g)}<p class="path">${esc(g.path)}</p>
    <h2>Not finished</h2><p>It stopped on ${esc(l.when)}. Finished parts are kept. ${c ? "The functions that are already C are kept too." : "The part it was working on starts again."}</p>
    ${g.fail || l.error ? `<div role="alert">${note(g.fail || l.error, "bad", "triangle-alert")}</div>` : ""}
    ${l.parts.filter(p => p[1] !== "off").map(p => `<div class="res ${p[1]}">${icon(DONE[p[1]][0])}<div><b>${esc(p[0])}</b><p>${esc(p[2])}</p></div></div>`).join("")}
    <div class="res">${icon("rotate-ccw")}<div><b>${esc(l.step)}${pc}</b><p>Stopped here</p></div></div>
    <div class="go row"><button class="main" id="on">Continue</button><button class="ghost" id="over">Start over</button></div>
    ${running ? note("Another game is being dumped. This one can go on after it.") : ""}</div>`;
  $("#on").disabled = !!running;
  $("#on").onclick = async () => {
    const left = g.left; g.fail = null; g.left = null; running = { path: g.path, step: "Starting", done: 0, total: 0, notes: [], began: Date.now() };
    try { await ask("continue", { path: g.path }); } catch (e) { running = null; g.left = left; g.fail = e.message; }
    row(g); view();
  };
  $("#over").onclick = async () => {
    if (!await question("Start over?", "The unfinished files are deleted.", [["Start over", "yes", "main"]])) return;
    try { await ask("discard", { path: g.path }); g.left = g.fail = null; g.again = !!g.dump; } catch (e) { g.fail = e.message; }
    row(g); view();
  };
}
async function forget(g) { await ask("forget", { path: g.path }); games = games.filter(x => x !== g); now = null; list(); view(); }

function question(title, text, buttons) {
  const d = $("#ask");
  d.innerHTML = `<h2>${esc(title)}</h2><p>${esc(text)}</p><div class="row"><button class="ghost" value="">Cancel</button>${buttons.map(b => `<button value="${b[1]}" class="${b[2] ?? ""}">${esc(b[0])}</button>`).join("")}</div>`;
  return new Promise(r => { d.returnValue = ""; d.querySelectorAll("button").forEach(b => b.onclick = () => d.close(b.value)); d.onclose = () => r(d.returnValue); d.showModal(); d.querySelector("button:last-child").focus(); });
}

// ---- while it works --------------------------------------------------------------------
let clock;
function working() {
  const g = now;
  main.innerHTML = `<div class="page">${head(g)}<div class="work"><p class="step" id="step"></p><div class="bar" id="bar" role="progressbar" aria-label="Progress of this step"><div></div></div><div class="nums"><span id="n"></span><span id="t"></span></div></div><div id="ns"></div><div class="go"><button id="stop">${icon("square")}Stop</button></div></div>`;
  $("#stop").onclick = () => { $("#stop").disabled = true; ask("stop"); };
  clearInterval(clock); clock = setInterval(tick, 1000); tick(); progress(); notes();
}
function tick() { const t = $("#t"); if (!t || !running) return clearInterval(clock); const s = Math.floor((Date.now() - running.began) / 1000); t.textContent = `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`; }
function progress() {
  const b = $("#bar"); if (!b || !running) return; const { step, done, total } = running;
  if ($("#step").textContent !== step) { $("#step").textContent = step; say(step); }
  b.classList.toggle("wait", !total); b.firstChild.style.transform = total ? `scaleX(${Math.min(1, done / total)})` : ""; 
  const pc = Math.floor(100 * Math.min(1, done / (total || 1))); total ? b.setAttribute("aria-valuenow", pc) : b.removeAttribute("aria-valuenow"); $("#n").textContent = total ? pc + "%" : "";
}
function notes() { const n = $("#ns"); if (n && running) n.innerHTML = running.notes.map(t => note(t)).join(""); }

function onEvent(m) {
  if (m.ev === "closing") return closing();
  const g = games.find(x => same(x.path, m.path)); if (!g) return;
  if (m.ev === "work") {
    if (!running) return; const w = m.m;
    if (w.t === "step") Object.assign(running, { step: w.name, done: 0, total: 0 }); else if (w.t === "progress") Object.assign(running, { done: w.done, total: w.total }); else if (w.t === "note") { running.notes.push(w.text); if (now === g) notes(); }
    if (now === g) progress(); return;
  }
  running = null; clearInterval(clock); const p = $("#patch"); if (p) { p.disabled = false; p.title = ""; }
  if (m.ev === "done") { g.dump = m.dir; g.again = false; g.fail = null; say(m.patch ? `${g.name} is patched.` : `${g.name} is dumped.`); }
  if (m.ev === "failed") { g.fail = m.text; if (m.patch) say(m.text); }
  if (m.ev !== "done") g.left = m.left;
  row(g); if (now === g || now && !now.dump) view();
}

async function closing() {
  if ($("#ask").open) return;
  if (!running) return ask("close", { how: "keep" });
  const g = games.find(x => same(x.path, running.path));
  const how = running.patch ? await question(`${g?.name ?? "A game"} is still being patched`, "It can go on without this window. If you stop it, the dump stays as it was.", [["Stop", "stop"], ["Keep patching", "keep", "main"]]) : await question(`${g?.name ?? "A game"} is still being dumped`, "It can go on without this window. Open Game Dumper again to see how far it is. If you stop it, what is done is kept and you can continue later.", [["Stop", "stop"], ["Keep dumping", "keep", "main"]]);
  if (how) ask("close", { how });
}

// ---- a finished dump -------------------------------------------------------------------
let D = null; // the dump on screen
function closeDump() { D?.ro?.disconnect(); D = null; }

async function dump(g) {
  const dir = g.dump, d = D = { dir, open: new Set(), kids: new Map(), flat: [], at: -1 };
  let s; try { s = await ask("openDump", { dir }); } catch { g.dump = null; row(g); return view(); }
  if (D !== d) return;
  const counts = s.counts.slice(0, 7).map(([k, v]) => `${num(v)} ${v === 1 ? one(k) : k}`).join(" · ");
  main.innerHTML = `<div class="top"><div class="t"><h1>${esc(g.name)}</h1><p title="${esc(counts)}">${esc(counts || "Nothing was found")}</p></div>
      <button class="small ghost" id="rep" aria-pressed="true">Report</button>
      ${s.canPatch ? `<button class="small" id="patch"${running ? ` disabled title="Another game is being dumped"` : ""}>${icon("wrench")}Apply patches</button>` : ""}
      <button class="small" id="again">Dump again</button><button class="small main" id="show">${icon("folder-open")}Open folder</button></div>
    <div class="split"><div class="left"><div class="field">${icon("search")}<input id="q" type="text" placeholder="Search in all files" aria-label="Search in all files" spellcheck="false"><button class="icon small" id="qx" hidden aria-label="Clear the search">${icon("x")}</button></div>
      <div class="list" id="tree" tabindex="0" role="tree" aria-label="Files"><div class="in"></div></div></div><div class="grip" id="grip"></div><div class="right" id="right"></div></div>`;
  $("#again").onclick = () => { g.again = true; view(); };
  if ($("#patch")) $("#patch").onclick = () => patch(g);
  $("#show").onclick = () => ask("show", { dir, file: "" });
  const rep = $("#rep"); rep.onclick = () => { d.file = d.line = d.shown = d.text = null; d.at = -1; d.rows?.draw(); report(s); rep.setAttribute("aria-pressed", "true"); }; report(s);
  grip(); d.rows = rows($("#tree"), 28, drawItem); d.ro = d.rows.ro;
  await load(d, ""); if (D !== d) return;
  const first = d.kids.get("").filter(k => k.dir); if (first.length === 1) { d.open.add(first[0].name); await load(d, first[0].name); }
  flat(d); keys(d);
  let timer; const q = $("#q");
  q.oninput = () => { clearTimeout(timer); $("#qx").hidden = !q.value; if (!q.value.trim()) { d.hits = null; flat(d); return; } timer = setTimeout(() => search(d, q.value.trim()), 350); };
  $("#qx").onclick = () => { q.value = ""; q.oninput(); q.focus(); };
}
const DONE = { done: ["check", "Done"], partly: ["triangle-alert", "Partly"], failed: ["x", "Failed"], skipped: ["minus", "Skipped"], off: ["minus", "Not chosen"] };
const took = n => n < 1 ? "" : n < 60 ? Math.round(n) + " s" : `${Math.floor(n / 60)} min ${Math.round(n % 60)} s`;
function report(s) {
  const part = (t, h) => h ? `<section><h2>${t}</h2>${h}</section>` : "", table = l => l?.length ? `<dl>${l.map(([a, b]) => `<div><dt>${esc(a)}</dt><dd>${esc(b)}</dd></div>`).join("")}</dl>` : "";
  const p = s.patch, fail = now?.fail;
  $("#right").innerHTML = `<div class="report" tabindex="0" aria-label="Report">
    ${fail ? `<section role="alert">${note(fail, "bad", "triangle-alert")}</section>` : ""}
    ${p ? part("Patched", `<p>${[p.fixed ? `${num(p.fixed)} fixed` : "", p.bytes ? `${num(p.bytes)} kept as bytes` : "", p.left ? `${num(p.left)} still can't be read` : ""].filter(Boolean).join(", ") || "Nothing had to be changed"}.</p>`) : ""}
    ${part(esc([s.engine, s.version].filter(Boolean).join(" ")), (s.confidence ? `<p>${SURE[s.confidence]}${s.evidence.length ? "" : "."}</p>` : "") + (s.evidence?.length ? `<ul>${s.evidence.map(e => `<li>${esc(e)}</li>`).join("")}</ul>` : ""))}
    ${part("What was done", (s.steps ?? []).map(x => `<div class="res ${x.state}">${icon(DONE[x.state][0])}<div><b>${esc(x.name)}<span class="sr">: ${DONE[x.state][1]}</span></b><p>${esc(x.detail)}</p></div><small>${took(x.seconds)}</small></div>`).join(""))}
    ${part("Good to know", s.notes.length ? `<ul>${s.notes.map(t => `<li>${esc(t)}</li>`).join("")}</ul>` : "")}
    ${part("Program", table(s.program))}
    ${part("Built with", table(s.parts?.map(p => [p[0], p[2]])))}
    ${part("Tools on this PC", table(s.tools))}</div>`;
}
const one = k => ({ classes: "class", "C++ classes": "C++ class", "code files": "code file", "data files": "data file", "text files": "text file" })[k] ?? k.replace(/s$/, "").replace(/s in/, " in").replace(/s it /, " it ");

async function load(d, sub) { if (!d.kids.has(sub)) d.kids.set(sub, await ask("tree", { dir: d.dir, sub })); }
function flat(d) {
  if (D !== d) return; const o = [];
  if (d.hits) {
    const by = new Map(d.hits.names.map(n => [n, []])); for (const h of d.hits.hits) { if (!by.has(h.file)) by.set(h.file, []); by.get(h.file).push(h); }
    for (const [f, hs] of by) { o.push({ path: f, name: f, depth: 0, res: true }); for (const h of hs) o.push({ path: f, line: h.line, text: h.text, depth: 1 }); }
    if (d.hits.more) o.push({ info: "Only the first results are shown." }); if (!o.length) o.push({ info: "Nothing found." });
  } else {
    const go = (sub, depth) => { for (const k of d.kids.get(sub) ?? []) { const p = sub ? sub + "\\" + k.name : k.name; if (!sub && (k.name === "dump.json" || k.name === "report.md")) continue; o.push({ ...k, path: p, depth }); if (k.dir && d.open.has(p)) go(p, depth + 1); } };
    go("", 0);
  }
  d.flat = o; d.at = o.findIndex(x => x.path === d.file && (x.line ?? null) === (d.line ?? null)); d.rows.set(o.length);
}
const typeOf = n => { const e = n.slice(n.lastIndexOf(".") + 1).toLowerCase(); return /^(png|jpe?g|webp|gif|bmp|svg|ico|tga|hdr)$/.test(e) ? "image" : /^(ogg|wav|mp3|m4a|flac|opus)$/.test(e) ? "sound" : /^(mp4|webm|ogv)$/.test(e) ? "video" : LANG[e] && e !== "json" ? "code" : e === "json" ? "json" : "file"; };
const ICON = { image: "file-image", sound: "file-music", video: "file", code: "file-code", json: "file-braces", file: "file-text" };
function drawItem(i) {
  const x = D.flat[i], e = document.createElement("div"); e.className = "item"; e.role = "treeitem"; e.id = "i" + i;
  if (x.info) { e.innerHTML = `<span class="n" style="padding-left:10px;color:var(--dim)">${x.info}</span>`; return e; }
  if (i === D.at) { e.classList.add("on"); e.setAttribute("aria-selected", "true"); }
  e.style.paddingLeft = 8 + x.depth * 16 + "px"; e.setAttribute("aria-level", x.depth + 1);
  if (x.line != null) { e.classList.add("hit"); const q = $("#q").value.trim(), k = x.text.toLowerCase().indexOf(q.toLowerCase()); e.innerHTML = `<span class="n">${k < 0 ? esc(x.text) : esc(x.text.slice(Math.max(0, k - 14), k)) + `<mark>${esc(x.text.slice(k, k + q.length))}</mark>` + esc(x.text.slice(k + q.length))}</span><small>${num(x.line + 1)}</small>`; e.title = x.text; }
  else if (x.dir) { e.setAttribute("aria-expanded", D.open.has(x.path)); e.innerHTML = icon("chevron-right", "ch" + (D.open.has(x.path) ? " open" : "")) + icon(D.open.has(x.path) ? "folder-open" : "folder") + `<span class="n">${esc(x.name)}</span>`; }
  else { const n = x.res ? x.name.slice(x.name.lastIndexOf("\\") + 1) : x.name; e.classList.add("file"); e.title = x.path; e.innerHTML = (x.res ? "" : `<span style="width:16px"></span>`) + icon(ICON[typeOf(n)]) + `<span class="n">${esc(n)}</span>${x.size != null ? `<small>${size(x.size)}</small>` : ""}`; }
  e.onclick = () => act(i); return e;
}
async function act(i) {
  const d = D, x = d.flat[i]; if (!x || x.info) return; d.at = i;
  if (x.dir) { d.open.has(x.path) ? d.open.delete(x.path) : (await load(d, x.path), d.open.add(x.path)); d.file = x.path; d.line = null; flat(d); }
  else { d.file = x.path; d.line = x.line ?? null; d.rows.draw(); await show(d, x.path, x.line); }
}
function keys(d) {
  const t = $("#tree");
  t.onkeydown = e => {
    const x = d.flat[d.at]; let to = d.at;
    if (e.key === "ArrowDown") to++; else if (e.key === "ArrowUp") to--; else if (e.key === "Home") to = 0; else if (e.key === "End") to = d.flat.length - 1; else if (e.key === "PageDown") to += 15; else if (e.key === "PageUp") to -= 15;
    else if (e.key === "Enter" || e.key === " " || e.key === "ArrowRight" && x?.dir && !d.open.has(x.path) || e.key === "ArrowLeft" && x?.dir && d.open.has(x.path)) { e.preventDefault(); return act(d.at); }
    else if (e.key === "ArrowLeft" && x?.depth) { while (to > 0 && d.flat[to].depth >= x.depth) to--; } else return;
    e.preventDefault(); to = Math.max(0, Math.min(d.flat.length - 1, to)); d.at = to; d.file = d.flat[to].path; d.line = d.flat[to].line ?? null; d.rows.see(to); d.rows.draw(); clearTimeout(d.wait);
    if (!d.flat[to].dir && !d.flat[to].info) d.wait = setTimeout(() => D === d && show(d, d.file, d.line), 180);
  };
}
async function search(d, q) {
  if (q.length < 2) return; $("#tree .in").style.opacity = .5;
  const r = await ask("search", { dir: d.dir, q }).catch(() => null); if (D !== d) return; $("#tree .in").style.opacity = ""; if (!r || $("#q").value.trim() !== q) return;
  d.hits = r; $("#tree").scrollTop = 0; flat(d); say(`${r.names.length + r.hits.length} results`);
}
function grip() {
  const g = $("#grip"), s = $(".split"); g.onpointerdown = e => { g.setPointerCapture(e.pointerId); g.classList.add("on"); const x0 = e.clientX, w0 = $(".left").offsetWidth; g.onpointermove = m => s.style.setProperty("--tree", Math.max(200, Math.min(s.offsetWidth - 320, w0 + m.clientX - x0)) + "px"); g.onpointerup = () => { g.onpointermove = null; g.classList.remove("on"); }; };
}

/// Only the rows in sight exist, so a folder with 50,000 files is as quick as one with five.
function rows(box, h, draw) {
  const inn = box.firstElementChild; let n = 0, a = -1, b = -1;
  const r = {
    set(c) { n = c; inn.style.height = n * h + 8 + "px"; r.draw(); },
    draw(soft) { const s = Math.max(0, Math.floor(box.scrollTop / h) - 6), e = Math.min(n, Math.ceil((box.scrollTop + box.clientHeight) / h) + 6); if (soft && s === a && e === b) return; a = s; b = e; const f = document.createDocumentFragment(); for (let i = s; i < e; i++) { const x = draw(i); x.style.top = i * h + "px"; f.append(x); } inn.replaceChildren(f); },
    see(i) { if (i * h < box.scrollTop) box.scrollTop = i * h; else if ((i + 1) * h > box.scrollTop + box.clientHeight) box.scrollTop = (i + 1) * h - box.clientHeight + 8; },
  };
  box.addEventListener("scroll", () => r.draw(true), { passive: true }); r.ro = new ResizeObserver(() => r.draw(true)); r.ro.observe(box); return r;
}

// ---- one file --------------------------------------------------------------------------
const url = (d, p) => "https://dump.local/" + p.split("\\").map(encodeURIComponent).join("/");
async function show(d, path, line) {
  if (d.shown === path && d.text) { if (line != null) d.text.go(line); return; }
  $("#rep").setAttribute("aria-pressed", "false"); d.shown = path; d.text = null; const kind = typeOf(path), box = $("#right"), cut = path.lastIndexOf("\\") + 1;
  const bar = extra => `<div class="name"><span class="n" title="${esc(path)}"><bdi>${esc(path.slice(cut))}</bdi></span>${extra ?? ""}<button class="icon" id="where" aria-label="Show in folder" title="Show in folder">${icon("external-link")}</button></div>`;
  const wire = () => $("#where").onclick = () => ask("show", { dir: d.dir, file: path });
  if (kind === "image" && !/\.(tga|hdr)$/i.test(path)) {
    box.innerHTML = bar(`<span id="dim"></span>`) + `<div class="pix"><img alt="${esc(path.slice(cut))}"></div>`; wire(); const im = $("img", box); im.onload = () => { $("#dim").textContent = im.naturalWidth ? `${im.naturalWidth} × ${im.naturalHeight}` : ""; im.classList.toggle("tiny", im.naturalWidth < 128 && im.naturalHeight < 128); }; im.onerror = () => plain("This image can't be shown here."); im.src = url(d, path); return;
  }
  if (kind === "sound" || kind === "video") { box.innerHTML = bar() + `<div class="mid">${kind === "sound" ? icon("file-music", "big") + `<audio controls src="${url(d, path)}"></audio>` : `<video controls src="${url(d, path)}"></video>`}</div>`; wire(); return; }
  function plain(t) { box.innerHTML = bar() + `<div class="mid">${icon("file", "big")}<p>${esc(t)}</p></div>`; wire(); }
  let t; try { t = await ask("text", { dir: d.dir, file: path }); } catch (e) { return plain(e.message); }
  if (D !== d || d.shown !== path) return;
  if (!t.text) return plain(`This file isn't text. ${size(t.size)}`);
  box.innerHTML = bar(`<div class="field">${icon("search")}<input id="find" type="text" placeholder="Find in this file" aria-label="Find in this file" spellcheck="false"><button class="icon" id="up" aria-label="Previous">${icon("arrow-up")}</button><button class="icon" id="dn" aria-label="Next">${icon("arrow-down")}</button></div>`) + `<div class="code" id="code" tabindex="0"><div class="in"></div></div>`; wire();
  d.text = textView($("#code"), t, path.slice(path.lastIndexOf(".") + 1).toLowerCase()); if (line != null) d.text.go(line);
}

function textView(box, t, ext) {
  const H = 20, MAX = 30_000_000, inn = box.firstElementChild, cache = new Map(), wanted = new Set(); let mark = -1;
  t.first.forEach((l, i) => cache.set(i, l)); const total = t.lines, real = total * H, tall = Math.min(real, MAX), k = real > MAX ? (real - box.clientHeight) / (MAX - box.clientHeight) : 1;
  inn.style.height = tall + 12 + "px"; box.style.setProperty("--gut", Math.max(4, String(total).length) * 8 + 32 + "px");
  async function need(s, e) { const p = Math.floor(s / 400); for (let c = p; c <= Math.floor(e / 400); c++) { if (wanted.has(c)) continue; wanted.add(c); const r = await ask("lines", { from: c * 400, count: 400 }).catch(() => null); if (!r || !box.isConnected) return; r.forEach((l, i) => cache.set(c * 400 + i, l)); if (cache.size > 40000) { cache.clear(); wanted.clear(); } draw(); } }
  function draw() {
    const top = box.scrollTop * k, s = Math.max(0, Math.floor(top / H) - 12), e = Math.min(total, Math.ceil((top + box.clientHeight) / H) + 12), f = document.createDocumentFragment(); let miss = false;
    for (let i = s; i < e; i++) { const l = cache.get(i), x = document.createElement("div"); x.className = "ln" + (i === mark ? " at" : ""); x.dataset.n = i + 1; x.style.top = i * H - top + box.scrollTop + 6 + "px"; if (l == null) miss = true; else x.innerHTML = paint(l, ext); f.append(x); }
    if (!(getSelection().type === "Range" && box.contains(getSelection().anchorNode)) || miss || box.dataset.top !== String(box.scrollTop)) inn.replaceChildren(f); box.dataset.top = box.scrollTop; if (miss) need(s, e);
  }
  box.addEventListener("scroll", () => requestAnimationFrame(draw), { passive: true }); new ResizeObserver(draw).observe(box); draw();
  const go = i => { mark = i; box.scrollTop = Math.max(0, (i * H - box.clientHeight / 2) / k); draw(); };
  const find = async back => { const q = $("#find").value; if (!q) return; const r = await ask("find", { q, from: mark < 0 ? 0 : mark + (back ? -1 : 1), back }); $("#find").parentElement.style.borderColor = r < 0 ? "var(--bad)" : ""; r < 0 ? say("Not found") : go(r); };
  $("#find").onkeydown = e => { if (e.key === "Enter") find(e.shiftKey); if (e.key === "Escape") box.focus(); }; $("#find").oninput = () => { $("#find").parentElement.style.borderColor = ""; }; $("#dn").onclick = () => find(false); $("#up").onclick = () => find(true);
  return { go };
}

// ---- keys and dropping -----------------------------------------------------------------
addEventListener("keydown", e => {
  if (!e.ctrlKey) return; const f = e.key.toLowerCase();
  if (f === "f" && ($("#find") || $("#q"))) { e.preventDefault(); const i = e.shiftKey ? $("#q") : $("#find") ?? $("#q"); i.focus(); i.select(); }
  if (f === "c" && String(getSelection())) { e.preventDefault(); ask("copy", { text: String(getSelection()) }); }
});
let inside = 0; const over = $("#drop"), carries = e => e.dataTransfer?.types.includes("Files");
addEventListener("dragenter", e => { if (carries(e)) { e.preventDefault(); inside++; over.hidden = false; } });
addEventListener("dragover", e => { if (carries(e)) { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; } });
addEventListener("dragleave", e => { if (carries(e) && --inside <= 0) { inside = 0; over.hidden = true; } });
addEventListener("drop", async e => { e.preventDefault(); inside = 0; over.hidden = true; const f = [...e.dataTransfer.files].slice(0, 1); if (f.length) choose(await ask("drop", {}, f)); });

start();
