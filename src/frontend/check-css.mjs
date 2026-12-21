// Fails the build when two @keyframes share a name or CSS braces are unbalanced.
import { readdirSync, readFileSync } from 'node:fs';

const dir = new URL('../EzgmHub.App/wwwroot/assets/', import.meta.url);
const seen = new Map();
let bad = 0;

for (const f of readdirSync(dir).filter((n) => n.endsWith('.css'))) {
  const css = readFileSync(new URL(f, dir), 'utf8');
  let depth = 0;
  for (let i = 0; i < css.length; i++) {
    const ch = css[i];
    if (ch === '{') depth++;
    else if (ch === '}') {
      depth--;
      if (depth < 0) {
        console.error(`unmatched closing brace in ${f}`);
        bad++;
        break;
      }
    }
  }
  if (depth !== 0) {
    console.error(`unbalanced braces in ${f} (depth=${depth})`);
    bad++;
  }
  for (const [, name] of css.matchAll(/@keyframes\s+([\w-]+)/g)) {
    if (seen.has(name)) {
      console.error(`duplicate @keyframes "${name}" (${seen.get(name)}, ${f})`);
      bad++;
    } else {
      seen.set(name, f);
    }
  }
}

if (bad) process.exit(1);
console.log(`css check: ${seen.size} @keyframes, balanced braces, no duplicates`);
