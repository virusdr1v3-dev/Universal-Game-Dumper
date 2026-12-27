//! hldump <hlboot.dat> <output folder>
//! One .hx file per class of a HashLink program. Lines for Game Dumper: progress a b | made | failed name: reason | finished
use hlbc::{types::Type, Bytecode};
use hlbc_decompiler::{decompile_class, fmt::{type_name, FormatOptions}};
use std::{collections::HashSet, env, fs, io::BufReader, panic, path::PathBuf};

fn clean(s: &str) -> String {
    let t: String = s.chars().map(|c| if c < ' ' || "<>:\"/\\|?*".contains(c) { '_' } else { c }).collect();
    t.trim_end_matches(['.', ' ']).to_string()
}

fn run() -> Result<(), String> {
    let a: Vec<String> = env::args().collect();
    if a.len() < 3 { return Err("hldump <hlboot.dat> <output folder>".into()); }
    let mut r = BufReader::new(fs::File::open(&a[1]).map_err(|e| e.to_string())?);
    let code = Bytecode::deserialize(&mut r).map_err(|e| format!("not readable as HashLink: {e}"))?;
    println!("version {}", code.version);
    panic::set_hook(Box::new(|_| {}));
    let opts = FormatOptions::new(4);
    let mut used = HashSet::new();
    let all = code.types.len();
    for (i, t) in code.types.iter().enumerate() {
        if i % 64 == 0 { println!("progress {i} {all}"); }
        let (name, text) = match t {
            Type::Obj(obj) | Type::Struct(obj) => {
                let name = if obj.name.0 == 0 { code.strings[0].to_string() } else { obj.name(&code).to_string() };
                if name.rsplit('.').next().unwrap_or("").starts_with('$') { continue; } // the static half is part of the class itself
                let text = panic::catch_unwind(panic::AssertUnwindSafe(|| decompile_class(&code, obj).display(&code, &opts).to_string()));
                (name, text)
            }
            Type::Enum { name, constructs, .. } => {
                let name = code[*name].to_string();
                if name.is_empty() || name == "<none>" { continue; }
                let text = panic::catch_unwind(panic::AssertUnwindSafe(|| {
                    let mut s = format!("enum {name} {{\n");
                    for c in constructs {
                        s += &format!("    {}", c.name(&code));
                        if !c.params.is_empty() { s += &format!("({})", c.params.iter().map(|p| type_name(&code[*p], &code)).collect::<Vec<_>>().join(", ")); }
                        s += ";\n";
                    }
                    s + "}\n"
                }));
                (name, text)
            }
            _ => continue,
        };
        let mut path = PathBuf::from(&a[2]);
        for p in name.split('.') { path.push(clean(p)); }
        let mut file = path.to_string_lossy().to_string() + ".hx";
        let mut n = 2;
        while !used.insert(file.to_lowercase()) { file = format!("{}_{n}.hx", path.to_string_lossy()); n += 1; }
        match text {
            Ok(t) => {
                if let Some(d) = PathBuf::from(&file).parent() { let _ = fs::create_dir_all(d); }
                match fs::write(&file, t) { Ok(_) => println!("made"), Err(e) => println!("failed {name}: {e}") }
            }
            Err(e) => println!("failed {name}: {}", e.downcast_ref::<String>().cloned().or_else(|| e.downcast_ref::<&str>().map(|s| s.to_string())).unwrap_or_else(|| "it uses something the decompiler doesn't know".into()).lines().next().unwrap_or("")),
        }
    }
    println!("finished");
    Ok(())
}

fn main() {
    // Decompiling nests deeply, so it gets a big stack.
    let r = std::thread::Builder::new().stack_size(512 << 20).spawn(run).unwrap().join();
    if let Ok(Err(e)) = r { println!("error {e}"); std::process::exit(1); }
}
