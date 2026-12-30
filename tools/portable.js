// Build only the small, checked scalar subset used by engine/main.blood.
// This is a fallback for Windows hosts where LLVM cannot run. Unknown syntax
// deliberately fails the build instead of silently switching implementations.
const fs = require("node:fs");
const source = fs.readFileSync("engine/main.blood","utf8");
let out = ["namespace RingAlarm { internal static partial class Engine {"];
let depth = 0, pending, test = false, count = 0;
const type = word => word === "i32" ? "int" : "long";
const expr = value => {
    if (!/^[a-z0-9_ (),+%/|&!=<>*-]+$/.test(value)) throw Error("Unsupported expression: " + value);
    return value;
};
for (const raw of source.split(/\r?\n/)) {
    let s = raw.trim(), m;
    if (!s || s.startsWith("//") || s === "namespace engine") continue;
    if ((m = s.match(/^@export\("(\w+)"\)$/))) { pending = m[1]; continue; }
    if ((m = s.match(/^pub fn (\w+)\((.*)\) -> (i32|i64) \{$/))) {
        if (m[1] !== pending || depth) throw Error(s);
        const args = m[2].split(", ").map(a => {
            const [,name,t] = a.match(/^(\w+): (i32|i64)$/);
            return type(t)+" "+name;
        });
        pending = null;
        out.push("static "+ type(m[3])+" "+m[1]+"("+args.join(", ")+") {");
        depth++;
    } else if (/^test ".*" \{$/.test(s)) {
        out.push("static void Case"+(count++)+"() {");
        depth++;
        test = true;
    } else if (s === "}") {
        if (--depth < 0) throw Error(s);
        if (!depth) test = false;
        out.push(s);
    } else if ((m = s.match(/^(if|while) (.+) \{( return (.+) \})?$/))) {
        out.push(m[1]+" ("+expr(m[2])+") {"+(m[4] ? " return "+expr(m[4])+"; }" : ""));
        if (!m[4]) depth++;
    } else if (test && s.startsWith("assert ")) {
        out.push('if (!('+expr(s.slice(7))+')) throw new System.Exception("'+s+'");');
    } else if ((m = s.match(/^let (\w+)(?:: (i32|i64))? = (.+)$/))) {
        out.push((m[2]?type(m[2]):"var")+" "+m[1]+" = "+expr(m[3])+";");
    } else if (/^\w+ = /.test(s)) out.push(expr(s)+";");
    else if (depth === 1 && !test) out.push("return "+expr(s)+";");
    else throw Error("Unsupported Blood statement: "+s);
}
if (depth || pending || !count) throw Error("Incomplete engine");
out.push("internal static void CheckRules(){"+Array.from({length:count},(_,i)=>"Case"+i+"();").join("")+"} } }");
fs.writeFileSync(".build/Rules.cs",out.join("\n"));
