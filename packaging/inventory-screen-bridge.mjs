import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
const root = path.resolve(process.argv[2]);
const files = [];
function visit(dir) {
  for (const entry of fs.readdirSync(dir,{withFileTypes:true})) {
    const full = path.join(dir,entry.name);
    if(entry.isSymbolicLink())throw new Error('Links are not accepted');
    if(entry.isDirectory()) {visit(full);continue;}
    const relative=path.relative(root,full).split(path.sep).join('/');
    if(relative==='bundle-inventory.json')continue;
    if(!entry.isFile())throw new Error('Unsupported asset');
    const data=fs.readFileSync(full);
    files.push({Path:relative,Sha256:createHash('sha256').update(data).digest('hex'),Bytes:data.length});
  }
}
visit(root);
if(files.length<1000)throw new Error('Incomplete dependency tree');
files.sort((a,b)=>a.Path.localeCompare(b.Path,'en'));
fs.writeFileSync(path.join(root,'bundle-inventory.json'),JSON.stringify(files));
console.log('CHECKED_BRIDGE_FILES='+files.length);
