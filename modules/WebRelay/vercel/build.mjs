import fs from 'node:fs/promises';
import {build} from 'esbuild';
const origin='https://opsdock-example.invalid';
const supabase='https://abcdefghijklmnopqrst.supabase.co';
const config={origin,supabase,publishableKey:process.env.SUPABASE_PUBLISHABLE_KEY||'',enrollmentClient:process.env.OPSDOCK_ENROLL_CLIENT||'',chatgptCallback:process.env.OPSDOCK_CHATGPT_CALLBACK||''};
await fs.mkdir('dist',{recursive:true});
await fs.copyFile('index.html','dist/index.html');
await fs.copyFile('style.css','dist/style.css');
await build({entryPoints:['browser.mjs'],bundle:true,format:'esm',minify:true,outfile:'dist/browser.js',define:{__PUBLIC_CONFIG__:JSON.stringify(config)}});
